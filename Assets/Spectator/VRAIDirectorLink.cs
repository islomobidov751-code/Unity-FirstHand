using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NorthStar
{
    /// <summary>
    /// Connects First Hand to the VR AI Director desktop app. It only runs when the app launched the game (the app
    /// sets VRAIDETECTOR_PIPE and VRAIDETECTOR_TOKEN); otherwise it does nothing at all and the game is unchanged.
    ///
    /// When it runs it:
    ///  - shows the control room's program camera, full-screen on black, in the game's main window (display 0),
    ///    which the app captures and streams. The headset view is untouched (spectator cameras render to textures);
    ///  - starts the dashboard in AUTO, so FirstHandDirector (or the Python AI) chooses the shot;
    ///  - hosts the app's control pipe: lock a shot, return to automatic, pick a style, change the timing; and sends
    ///    the live shot, scene and frame rate back;
    ///  - uses the persistent SpectatorSystem, and builds the cameras (SpectatorRuntimeRig) only if there is none.
    /// The pipe code (handshake, ReadLine, SameToken, one-thread serving on Windows) is the VR AI Director
    /// reference link (AutoDirector-link/VRAIDirectorLink.cs in the GameBuilder download).
    /// </summary>
    public sealed class VRAIDirectorLink : MonoBehaviour
    {
        [Serializable] private sealed class Envelope { public string type; public string token; public string kind; public string value; public float number; }
        [Serializable] private sealed class Ack { public string type = "hello_ack"; public bool accepted; }
        [Serializable] private sealed class TelemetryEnvelope { public string type = "telemetry"; public TelemetryData data; }
        [Serializable]
        private sealed class TelemetryData
        {
            public bool Connected;
            public bool Ready;
            public string Scene;
            public string Shot;
            public string Style;
            public long FrameId;
            public double ProgramFps;
            public int Width;
            public int Height;
            public string Warning;
            public string ProgramWindowTitle;
        }

        // App shot -> the First Hand camera it locks.
        private static readonly Dictionary<string, string> LockCamera = new Dictionary<string, string>
        {
            { "Wide", "TORSO_ANCHORED" },
            { "Follow", "PLAYER_STABILIZED" },
            { "Orbit", "CLOSE_BOTH_HANDS" },
            { "CloseUp", "OTS_HAND" },
        };

        // First Hand camera on air -> the app shot it is reported as.
        private static readonly Dictionary<string, string> ReportShot = new Dictionary<string, string>
        {
            { "TORSO_ANCHORED", "Wide" },
            { "PLAYER_STABILIZED", "Follow" },
            { "CLOSE_BOTH_HANDS", "Orbit" },
            { "OTS_HAND", "CloseUp" },
            { "OTS_CLOSE", "CloseUp" },
        };

        private const int ProgramWidth = 1280, ProgramHeight = 720;
        private const int PipeBufferBytes = 65536;
        private static readonly Regex NullNumber = new Regex("\"number\"\\s*:\\s*null");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VRAIDETECTOR_PIPE"))) return;
            var host = new GameObject("VRAIDirectorLink");
            DontDestroyOnLoad(host);
            host.AddComponent<VRAIDirectorLink>();
        }

        private readonly object _telemetryGate = new object();
        private readonly object _commandGate = new object();
        private readonly Queue<string> _commands = new Queue<string>();
        private string _telemetryJson;
        private string _pipeName, _token;
        private Thread _pipeThread;
        private NamedPipeServerStream _server;
        private volatile bool _stopping;
        private volatile bool _connected;

        private ControlRoomDashboard _dashboard;
        private FirstHandDirector _director;
        private AIDirectorBridge _bridge;
        private GameObject _spawned;
        private float _directorOriginal = 2f, _bridgeOriginal = 2f;
        private string _locked;               // First Hand camera the app locked, or null in AUTO
        private string _style = "Balanced";
        private float? _minShot;              // null = the scene's own value
        private float? _smoothing;            // null = each camera's own value
        private long _frameId;
        private float _fps;
        private float _nextTelemetry, _nextResolve;
        private bool _resolveNow = true;
        private float _headSince = -1f;

        private void Awake()
        {
            _pipeName = Environment.GetEnvironmentVariable("VRAIDETECTOR_PIPE");
            _token = Environment.GetEnvironmentVariable("VRAIDETECTOR_TOKEN");
            if (string.IsNullOrEmpty(_pipeName) || _token == null || _token.Length != 64) { enabled = false; return; }
            // The app captures the game window, so the program image must not wait for the window to be in front.
            Application.runInBackground = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
            _pipeThread = new Thread(PipeLoop) { IsBackground = true, Name = "VR AI Director link" };
            _pipeThread.Start();
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode) { _resolveNow = true; }

        // ---------- finding (or building) the spectator system for the current scenes ----------

        private void Resolve()
        {
            ControlRoomDashboard fromScene = SpectatorBootstrap.Instance != null ? SpectatorBootstrap.Instance.Dashboard : null, ours = null;
            foreach (var d in FindObjectsByType<ControlRoomDashboard>(FindObjectsSortMode.None))
            {
                if (d == null || !d.isActiveAndEnabled) continue;
                if (_spawned != null && d.transform.IsChildOf(_spawned.transform)) ours = d;
                else if (fromScene == null) fromScene = d;
            }
            if (fromScene != null && _spawned != null) { Destroy(_spawned); _spawned = null; ours = null; }   // the level has its own
            var dash = fromScene != null ? fromScene : ours;

            if (dash == null)
            {
                // Build our own only when the player's head has been there for half a second, so a level that is still
                // activating (and may bring its own control room) gets the chance first.
                bool head = GameObject.Find("CenterEyeAnchor") != null;
                if (!head) _headSince = -1f;
                else if (_headSince < 0f) _headSince = Time.unscaledTime;
                else if (Time.unscaledTime - _headSince >= 0.5f)
                {
                    _spawned = SpectatorRuntimeRig.Build(ProgramWidth, ProgramHeight);
                    if (_spawned != null) Debug.Log("[VRAIDirectorLink] built the spectator cameras in scene " + _spawned.scene.name);
                    dash = _spawned != null ? _spawned.GetComponentInChildren<ControlRoomDashboard>() : null;
                }
                if (dash == null) { _dashboard = null; return; }
            }

            if (dash != _dashboard)
            {
                _dashboard = dash;
                dash.ProgramOnly = true;
                dash.SetRenderSize(ProgramWidth, ProgramHeight);
                dash.Manual = _locked != null;   // AUTO unless the app has locked a shot
                if (_locked != null) dash.SelectCamera(_locked);
                ApplySmoothing();
            }

            var director = FindFirstObjectByType<FirstHandDirector>();
            if (director != _director)
            {
                _director = director;
                if (director != null) _directorOriginal = director.minShotSeconds;
                ApplyMinShot();
            }
            var bridge = FindFirstObjectByType<AIDirectorBridge>();
            if (bridge != _bridge)
            {
                _bridge = bridge;
                if (bridge != null) _bridgeOriginal = bridge.minShotSeconds;
                ApplyMinShot();
            }
        }

        private void ApplyMinShot()
        {
            if (_director != null) _director.minShotSeconds = _minShot ?? _directorOriginal;
            if (_bridge != null) _bridge.minShotSeconds = _minShot ?? _bridgeOriginal;
        }

        private void ApplySmoothing()
        {
            if (_smoothing == null) return;
            foreach (var f in FindObjectsByType<SpectatorFollowCamera>(FindObjectsSortMode.None)) f.positionSmooth = _smoothing.Value;
        }

        // ---------- main thread ----------

        private void Update()
        {
            _frameId++;
            _fps = Mathf.Lerp(_fps, 1f / Mathf.Max(Time.unscaledDeltaTime, 1e-4f), 0.1f);

            // After every scene load, and twice a second (Unity reports destroyed objects as null, so an unloaded level
            // is noticed here).
            if (_resolveNow || Time.unscaledTime >= _nextResolve)
            {
                _resolveNow = false;
                _nextResolve = Time.unscaledTime + 0.5f;
                Resolve();
            }

            ApplyCommands();
            if (Time.unscaledTime < _nextTelemetry) return;
            _nextTelemetry = Time.unscaledTime + 0.125f;

            var dash = _dashboard;
            var tex = dash != null ? dash.LiveTexture : null;
            bool ready = dash != null && tex != null && tex.IsCreated() && dash.LiveRenderFrame >= 0 && Time.frameCount - dash.LiveRenderFrame <= 30;
            string shot;
            if (!ready || !ReportShot.TryGetValue(dash.LiveCameraName, out shot)) shot = "";
            var data = new TelemetryData
            {
                Connected = _connected,
                Ready = ready,
                Scene = SceneManager.GetActiveScene().name,
                Shot = shot,
                Style = _style,
                FrameId = _frameId,
                ProgramFps = ready ? Math.Round(_fps, 1) : 0,   // the program camera renders every frame
                Width = tex != null ? tex.width : 0,
                Height = tex != null ? tex.height : 0,
                Warning = dash == null ? "Spectator cameras are not in this scene" : _locked != null ? "Manual camera" : "",
                ProgramWindowTitle = Application.productName,
            };
            var json = JsonUtility.ToJson(new TelemetryEnvelope { data = data });
            lock (_telemetryGate) _telemetryJson = json;
        }

        private void ApplyCommands()
        {
            while (true)
            {
                string line;
                lock (_commandGate) { if (_commands.Count == 0) return; line = _commands.Dequeue(); }
                Envelope command;
                try { command = JsonUtility.FromJson<Envelope>(NullNumber.Replace(line, "\"number\":-1")); }
                catch (Exception) { continue; }   // malformed JSON
                if (command == null || command.type != "command") continue;   // ping and unknown types
                switch (command.kind)
                {
                    case "LockShot":
                        string cam;
                        if (command.value != null && LockCamera.TryGetValue(command.value, out cam)) Lock(cam);
                        break;
                    case "SafeView": Lock(LockCamera["Wide"]); break;
                    case "Automatic":
                        _locked = null;
                        if (_dashboard != null) _dashboard.Manual = false;
                        break;
                    case "SetStyle":
                        if (command.value == "Balanced") { _style = "Balanced"; _minShot = null; ApplyMinShot(); }
                        else if (command.value == "Action") { _style = "Action"; _minShot = 1.2f; ApplyMinShot(); }
                        else if (command.value == "Calm") { _style = "Calm"; _minShot = 4f; ApplyMinShot(); }
                        break;
                    case "SetMinimumShotSeconds":
                        if (command.number >= 0.5f && command.number <= 30f) { _minShot = command.number; ApplyMinShot(); }
                        break;
                    case "SetSmoothing":
                        if (command.number >= 0f && command.number <= 10f) { _smoothing = command.number; ApplySmoothing(); }
                        break;
                }
            }
        }

        private void Lock(string cam)
        {
            _locked = cam;
            if (_dashboard == null) return;   // applied when the next scene's dashboard is found
            _dashboard.Manual = true;
            _dashboard.SelectCamera(cam);
        }

        // ---------- pipe thread (from the VR AI Director reference link) ----------

        private void PipeLoop()
        {
            while (!_stopping)
            {
                try
                {
                    // Real buffers (64 KB each way): with the default size 0 Windows gives the pipe almost no buffer, so a
                    // telemetry write blocks until the app reads, this thread stops draining commands, and an app that
                    // writes before it reads blocks too (both sides stuck). With room for commands, app writes never block.
                    using (var server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, PipeBufferBytes, PipeBufferBytes))
                    {
                        _server = server;
                        server.WaitForConnection();
                        if (_stopping) return;
                        using (var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, true))
                        using (var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, true) { AutoFlush = true })
                        {
                            var hello = JsonUtility.FromJson<Envelope>(ReadLine(reader) ?? "{}");
                            var accepted = hello != null && hello.type == "hello" && SameToken(hello.token, _token);
                            writer.WriteLine(JsonUtility.ToJson(new Ack { accepted = accepted }));
                            if (!accepted) { Thread.Sleep(200); continue; } // a wrong token can't make this loop spin
                            _connected = true;
                            if (Environment.OSVersion.Platform == PlatformID.Win32NT) ServeOnOneThread(server, writer);
                            else ServeOnTwoThreads(server, reader, writer);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!_stopping) Debug.LogWarning("[VRAIDirectorLink] VR AI Director link reconnecting after " + ex.GetType().Name);
                    Thread.Sleep(200);
                }
                finally { _connected = false; _server = null; }
            }
        }

        /// <summary>Windows: the pipe is opened for synchronous I/O, and Windows runs only one synchronous request at a time
        /// on it. A thread waiting in a read would hold back every telemetry write until a command arrived, so one thread
        /// does both: it reads only the bytes PeekNamedPipe says are waiting (never blocking) and writes telemetry.</summary>
        private void ServeOnOneThread(NamedPipeServerStream server, StreamWriter writer)
        {
            var bytes = new byte[4096];
            var chars = new char[4096];
            var decoder = new UTF8Encoding(false).GetDecoder();
            var line = new StringBuilder();
            string last = null;
            while (!_stopping && server.IsConnected)
            {
                uint available;
                if (!PeekNamedPipe(server.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out available, IntPtr.Zero)) break; // app disconnected
                while (available > 0)
                {
                    var read = server.Read(bytes, 0, (int)Math.Min(available, (uint)bytes.Length));
                    if (read <= 0) return;
                    available -= (uint)read;
                    var count = decoder.GetChars(bytes, 0, read, chars, 0);
                    for (var i = 0; i < count; i++)
                    {
                        if (chars[i] == '\n')
                        {
                            var text = line.ToString().TrimEnd('\r');
                            line.Length = 0;
                            lock (_commandGate) { if (_commands.Count < 32) _commands.Enqueue(text); }
                        }
                        else if (line.Length >= 4096) throw new InvalidDataException("Message too long");
                        else line.Append(chars[i]);
                    }
                }
                string telemetry;
                lock (_telemetryGate) telemetry = _telemetryJson;
                if (telemetry != null && telemetry != last) { writer.WriteLine(telemetry); last = telemetry; }
                Thread.Sleep(50);
            }
        }

        /// <summary>Other platforms (the editor on a Mac): pipes are sockets there, so reading and writing on separate
        /// threads works.</summary>
        private void ServeOnTwoThreads(NamedPipeServerStream server, StreamReader reader, StreamWriter writer)
        {
            var commandThread = new Thread(() => ReadCommands(reader, server)) { IsBackground = true, Name = "VR AI Director commands" };
            commandThread.Start();
            string last = null;
            while (!_stopping && server.IsConnected)
            {
                string telemetry;
                lock (_telemetryGate) telemetry = _telemetryJson;
                if (telemetry != null && telemetry != last) { writer.WriteLine(telemetry); last = telemetry; }
                Thread.Sleep(100);
            }
            commandThread.Join(1000);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PeekNamedPipe(SafeHandle pipe, IntPtr buffer, uint bufferSize, IntPtr bytesRead, out uint totalBytesAvailable, IntPtr bytesLeftThisMessage);

        private void ReadCommands(StreamReader reader, NamedPipeServerStream server)
        {
            try
            {
                while (!_stopping && server.IsConnected)
                {
                    var line = ReadLine(reader);
                    if (line == null) break;
                    lock (_commandGate) { if (_commands.Count < 32) _commands.Enqueue(line); }
                }
            }
            catch (Exception) { }
            finally { try { server.Dispose(); } catch (ObjectDisposedException) { } }
        }

        private static string ReadLine(TextReader reader)
        {
            var line = new StringBuilder();
            while (true)
            {
                var value = reader.Read();
                if (value < 0) return line.Length == 0 ? null : throw new InvalidDataException("Partial message");
                if (value == '\n') return line.ToString().TrimEnd('\r');
                if (line.Length >= 4096) throw new InvalidDataException("Message too long");
                line.Append((char)value);
            }
        }

        private static bool SameToken(string a, string b)
        {
            if (a == null || b == null) return false;
            var difference = a.Length ^ b.Length;
            for (var i = 0; i < Math.Min(a.Length, b.Length); i++) difference |= a[i] ^ b[i];
            return difference == 0;
        }

        private void OnDestroy()
        {
            if (!enabled && _pipeThread == null) return;
            _stopping = true;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            // A thread blocked in WaitForConnection can keep the player from quitting: connect once to release it.
            if (!_connected && _pipeName != null)
            {
                try { using (var wake = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut)) wake.Connect(100); }
                catch (Exception) { }
            }
            try { _server?.Dispose(); } catch (ObjectDisposedException) { }
        }
    }
}

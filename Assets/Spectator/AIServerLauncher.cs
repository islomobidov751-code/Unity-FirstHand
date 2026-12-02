using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace NorthStar
{
    /// <summary>
    /// Starts the Python AI director (ai/director_server.py) by itself when you press Play, and stops it when you stop.
    /// EDITOR ONLY: in a built game this component is empty. It is part of the SpectatorSystem prefab, and creates itself
    /// if that is missing.
    ///
    /// It does NOT start the AI when:
    ///   - the game was started by the VR AI Director app (environment variable VRAIDETECTOR_PIPE is set), because that app has its own director
    ///   - the environment variable FIRSTHAND_AI_AUTOSTART is set to 0
    ///   - a Python AI is already running (port 5005 is in use), for example one you started by hand
    ///   - the folder "ai" with director_server.py is not found (next to the Assets folder)
    /// If Python is missing, the game still runs: AIDirectorBridge falls back to the rule director.
    /// </summary>
    public class AIServerLauncher : MonoBehaviour
    {
#if UNITY_EDITOR
        const int AiPort = 5005;                       // must match AIDirectorBridge.aiPort and director_server.py
        static readonly string[][] Launchers =         // tried in this order until one stays running
        {
            new[] { "py", "-3" },
            new[] { "python", "" },
            new[] { "python3", "" },
        };

        static AIServerLauncher instance;
        Process proc;
        int attempt;
        float checkAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoCreate()
        {
            if (instance != null || !Allowed()) return;
            var go = new GameObject("AIServerLauncher");
            DontDestroyOnLoad(go);
            go.AddComponent<AIServerLauncher>();
        }

        static bool Allowed()
        {
            return string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VRAIDETECTOR_PIPE"))
                && Environment.GetEnvironmentVariable("FIRSTHAND_AI_AUTOSTART") != "0";
        }

        void Awake() { if (instance == null) instance = this; }

        void Start()
        {
            if (instance != this || !Allowed()) return;   // only one launcher starts the AI
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "ai"));
            string script = Path.Combine(dir, "director_server.py");
            if (!File.Exists(script)) { Debug.Log("AIServerLauncher: no ai/director_server.py found at " + dir + ". The AI is not started."); return; }
            if (PortInUse()) { Debug.Log("AIServerLauncher: an AI is already running on port " + AiPort + ". Using it."); return; }
            TryStart(dir, script);
        }

        static bool PortInUse()
        {
            UdpClient probe = null;
            try
            {
                probe = new UdpClient();
                probe.ExclusiveAddressUse = true;
                probe.Client.Bind(new IPEndPoint(IPAddress.Any, AiPort));
                return false;
            }
            catch (SocketException) { return true; }
            finally { if (probe != null) probe.Close(); }
        }

        string dirCache, scriptCache;

        void TryStart(string dir, string script)
        {
            dirCache = dir; scriptCache = script;
            while (attempt < Launchers.Length)
            {
                string[] l = Launchers[attempt++];
                try
                {
                    string args = (l[1].Length > 0 ? l[1] + " " : "") + "-u \"" + script + "\"";   // -u: unbuffered, so the log shows up at once
                    var psi = new ProcessStartInfo(l[0], args)
                    {
                        WorkingDirectory = dir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    var p = Process.Start(psi);
                    if (p == null) continue;
                    p.OutputDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) Debug.Log("[AI] " + e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) Debug.LogWarning("[AI] " + e.Data); };
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    proc = p;
                    checkAt = Time.realtimeSinceStartup + 2f;   // if it dies within 2 seconds, try the next launcher
                    Debug.Log("AIServerLauncher: started the AI with '" + l[0] + "'. It stops when you stop Play.");
                    return;
                }
                catch (Exception) { /* this launcher is not installed: try the next one */ }
            }
            Debug.LogWarning("AIServerLauncher: could not start Python (tried py, python, python3). The game runs without the AI; the rule director is used.");
        }

        void Update()
        {
            if (proc == null || checkAt <= 0f || Time.realtimeSinceStartup < checkAt) return;
            checkAt = 0f;
            bool dead = false;
            try { dead = proc.HasExited; } catch (Exception) { dead = true; }
            if (dead) { proc = null; TryStart(dirCache, scriptCache); }
        }

        void Stop()
        {
            if (proc == null) return;
            try
            {
                if (!proc.HasExited)
                {
                    // "py" starts python as a child process, so end the whole tree
                    Process.Start(new ProcessStartInfo("taskkill", "/PID " + proc.Id + " /T /F") { CreateNoWindow = true, UseShellExecute = false });
                }
            }
            catch (Exception) { }
            proc = null;
        }

        void OnApplicationQuit() { Stop(); }
        void OnDestroy() { Stop(); if (instance == this) instance = null; }
#endif
    }
}

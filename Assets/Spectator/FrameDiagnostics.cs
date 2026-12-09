using System;
using System.Globalization;
using System.IO;
using System.Text;
using Oculus.Interaction.ComprehensiveSample;
using Oculus.Interaction.Input;
using Oculus.Interaction.Locomotion;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NorthStar
{
    /// <summary>
    /// DIAGNOSTIC ONLY. Writes one CSV row per frame to Sessions/diag_<timestamp>.csv: head, hands, OVRCameraRig root and
    /// tracking space, the rig Rigidbody's velocities, the scene, each hand's pose source (ControllerHandFallback) and a
    /// marker when PlayerLocomotor handles a locomotion event. It only reads: it never moves, enables or changes anything.
    /// Starts by itself in builds and in the editor. Set the environment variable FIRSTHAND_FRAME_DIAG=0 to switch it off.
    /// TEST SWITCH: with FIRSTHAND_NO_GLOVES=1 it switches off every glove object (GloveBehaviour) after each scene load and
    /// once a second after that, to test whether the gloves cause a problem. Without that variable it changes nothing.
    /// TEST SWITCH: with FIRSTHAND_NO_EXTRA_CAMS=1 it disables the Player prefab's extra cameras Cam_OTS_Hand and
    /// Cam_Player_Stabilized after every scene load. Without that variable it changes nothing.
    /// </summary>
    [DefaultExecutionOrder(32000)]   // LateUpdate after every other script has moved things this frame
    public sealed class FrameDiagnostics : MonoBehaviour
    {
        static FrameDiagnostics instance;
        StreamWriter writer;
        readonly StringBuilder row = new StringBuilder(512);
        float nextFlush, nextFind;
        OVRCameraRig rig;
        Rigidbody rigBody;
        PlayerLocomotor[] locomotors = Array.Empty<PlayerLocomotor>();
        string pendingEvents = "";
        public string FilePath { get; private set; }

        static readonly bool NoGloves = Environment.GetEnvironmentVariable("FIRSTHAND_NO_GLOVES") == "1";
        GloveBehaviour gloveL, gloveR;
        Renderer[] rendL = Array.Empty<Renderer>(), rendR = Array.Empty<Renderer>();   // the gloves' visible meshes
        float nextGloveScan;
        bool logCameras = true;   // also for the first scene, which loads before this starts

        static readonly bool NoExtraCams = Environment.GetEnvironmentVariable("FIRSTHAND_NO_EXTRA_CAMS") == "1";
        static readonly string[] ExtraCams = { "Cam_OTS_Hand", "Cam_Player_Stabilized" };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoStart()
        {
            if (instance != null || Environment.GetEnvironmentVariable("FIRSTHAND_FRAME_DIAG") == "0") return;
            var go = new GameObject("FrameDiagnostics");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<FrameDiagnostics>();
        }

        void Awake()
        {
            try
            {
                string dir = Path.Combine(Application.persistentDataPath, "Sessions");
                Directory.CreateDirectory(dir);
                FilePath = Path.Combine(dir, "diag_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
                writer = new StreamWriter(FilePath, false, new UTF8Encoding(false), 1 << 16);
                writer.WriteLine("Time,Frame,DeltaTime,Scene,HeadPosX,HeadPosY,HeadPosZ,HeadRotX,HeadRotY,HeadRotZ," +
                    "LeftPosX,LeftPosY,LeftPosZ,RightPosX,RightPosY,RightPosZ,RigPosX,RigPosY,RigPosZ,RigRotY," +
                    "TrackPosX,TrackPosY,TrackPosZ,RigVelX,RigVelY,RigVelZ,RigAngVelX,RigAngVelY,RigAngVelZ," +
                    "LeftSource,RightSource,LocoEvent," +
                    "GloveLPosX,GloveLPosY,GloveLPosZ,GloveLScaleX,GloveLScaleY,GloveLScaleZ," +
                    "GloveRPosX,GloveRPosY,GloveRPosZ,GloveRScaleX,GloveRScaleY,GloveRScaleZ,GloveActive");
                Debug.Log("[FrameDiagnostics] writing " + FilePath + (NoGloves ? "   (FIRSTHAND_NO_GLOVES=1: gloves are switched off)" : "") +
                          (NoExtraCams ? "   (FIRSTHAND_NO_EXTRA_CAMS=1: Cam_OTS_Hand and Cam_Player_Stabilized are disabled)" : ""));
            }
            catch (Exception e) { Debug.LogWarning("[FrameDiagnostics] off: " + e.Message); writer = null; enabled = false; }
        }

        void OnEnable() { SceneManager.sceneLoaded += OnSceneLoaded; }
        void OnDisable() { SceneManager.sceneLoaded -= OnSceneLoaded; Unhook(); Flush(); }
        void OnSceneLoaded(Scene s, LoadSceneMode m)   // find the new player's rig, gloves and cameras
        {
            rig = null; nextFind = 0f; nextGloveScan = 0f; logCameras = true;
            DisableExtraCams();
        }

        /// <summary>With FIRSTHAND_NO_EXTRA_CAMS=1: disables the cameras named in ExtraCams and logs each one.</summary>
        static void DisableExtraCams()
        {
            if (!NoExtraCams) return;
            foreach (var c in FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!c.enabled || Array.IndexOf(ExtraCams, c.name) < 0) continue;
                c.enabled = false;
                Debug.Log("[FrameDiagnostics] FIRSTHAND_NO_EXTRA_CAMS: disabled camera " + PathOf(c.transform) + " in scene " + c.gameObject.scene.name);
            }
        }

        static string PathOf(Transform t)
        {
            string p = t.name;
            for (Transform a = t.parent; a != null; a = a.parent) p = a.name + "/" + p;
            return p;
        }

        /// <summary>Finds the glove objects (and, with FIRSTHAND_NO_GLOVES=1, switches active ones off). Once a second.</summary>
        void ScanGloves()
        {
            nextGloveScan = Time.unscaledTime + 1f;
            gloveL = gloveR = null;
            foreach (var g in FindObjectsByType<GloveBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (NoGloves && g.gameObject.activeSelf)
                {
                    g.gameObject.SetActive(false);
                    Debug.Log("[FrameDiagnostics] FIRSTHAND_NO_GLOVES: switched off " + g.name + " in " + g.gameObject.scene.name);
                }
                bool left = g.Hand != null ? g.Hand.Handedness == Handedness.Left : g.name.IndexOf("Left", StringComparison.OrdinalIgnoreCase) >= 0;
                if (left) { if (gloveL == null || g.gameObject.activeInHierarchy) gloveL = g; }
                else if (gloveR == null || g.gameObject.activeInHierarchy) gloveR = g;
            }
            rendL = gloveL != null ? gloveL.GetComponentsInChildren<Renderer>(true) : Array.Empty<Renderer>();
            rendR = gloveR != null ? gloveR.GetComponentsInChildren<Renderer>(true) : Array.Empty<Renderer>();
        }

        static void LogCameras()
        {
            // every camera on an active object, enabled or not; "active cameras" counts the enabled ones
            var cams = FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var sb = new StringBuilder();
            int enabledCount = 0;
            foreach (var c in cams)
            {
                if (c.enabled) enabledCount++;
                sb.Append("\n    ").Append(c.name)
                  .Append(c.targetTexture != null ? " (to texture)" : " (to screen/headset)")
                  .Append(" enabled=").Append(c.enabled ? 1 : 0)
                  .Append(" depth=").Append(c.depth.ToString(CultureInfo.InvariantCulture))
                  .Append(" stereoTargetEye=").Append(c.stereoTargetEye)
                  .Append(" path=").Append(PathOf(c.transform));
            }
            Debug.Log("[FrameDiagnostics] scene " + SceneManager.GetActiveScene().name + ": " + enabledCount + " active cameras (" + cams.Length + " on active objects):" + sb);
        }

        void Find()
        {
            nextFind = Time.unscaledTime + 0.5f;
            rig = FindAnyObjectByType<OVRCameraRig>();
            rigBody = rig != null ? rig.GetComponent<Rigidbody>() : null;
            Unhook();
            locomotors = FindObjectsByType<PlayerLocomotor>(FindObjectsSortMode.None);
            foreach (var l in locomotors) l.WhenLocomotionEventHandled += OnLocomotion;
        }

        void Unhook()
        {
            foreach (var l in locomotors) if (l != null) l.WhenLocomotionEventHandled -= OnLocomotion;
            locomotors = Array.Empty<PlayerLocomotor>();
        }

        void OnLocomotion(LocomotionEvent e, Pose delta)
        {
            pendingEvents += (pendingEvents.Length > 0 ? "|" : "") + "T=" + e.Translation + " R=" + e.Rotation;
        }

        void LateUpdate()
        {
            if (writer == null) return;
            if (rig == null && Time.unscaledTime >= nextFind) Find();
            if (Time.unscaledTime >= nextGloveScan) ScanGloves();
            if (logCameras && rig != null) { logCameras = false; DisableExtraCams(); LogCameras(); }   // once per scene, when its player exists

            Transform head = rig != null ? rig.centerEyeAnchor : (Camera.main != null ? Camera.main.transform : null);
            row.Clear();
            row.Append(F(Time.unscaledTime)).Append(',').Append(Time.frameCount).Append(',').Append(F(Time.unscaledDeltaTime))
               .Append(',').Append(SceneManager.GetActiveScene().name);
            Pos(head); Rot(head);
            Pos(rig != null ? rig.leftHandAnchor : null); Pos(rig != null ? rig.rightHandAnchor : null);
            Pos(rig != null ? rig.transform : null);
            row.Append(',').Append(rig != null ? F(rig.transform.eulerAngles.y) : "");
            Pos(rig != null ? rig.trackingSpace : null);
            Vec(rigBody != null ? rigBody.velocity : (Vector3?)null); Vec(rigBody != null ? rigBody.angularVelocity : (Vector3?)null);
            row.Append(',').Append(ControllerHandFallback.PoseSource(Handedness.Left))
               .Append(',').Append(ControllerHandFallback.PoseSource(Handedness.Right))
               .Append(',').Append(pendingEvents);
            pendingEvents = "";
            Glove(gloveL, rendL); Glove(gloveR, rendR);
            row.Append(',').Append(GloveState(gloveL, 'L')).Append(GloveState(gloveR, 'R'));
            writer.WriteLine(row.ToString());

            if (Time.unscaledTime >= nextFlush) { nextFlush = Time.unscaledTime + 1f; Flush(); }
        }

        /// <summary>Position = world-space center of the combined bounds of the glove's visible meshes (renderers that are
        /// enabled and active); empty when none is visible. Scale = the glove root's local scale.</summary>
        void Glove(GloveBehaviour g, Renderer[] renderers)
        {
            bool any = false;
            Bounds b = default;
            if (g != null)
                foreach (var r in renderers)
                {
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    if (any) b.Encapsulate(r.bounds); else { b = r.bounds; any = true; }
                }
            Vec(any ? b.center : (Vector3?)null);
            Vec(g != null ? g.transform.localScale : (Vector3?)null);
        }
        static string GloveState(GloveBehaviour g, char side)   // L1 = active, L0 = exists but off, L- = none
        {
            return side + (g == null ? "-" : g.gameObject.activeInHierarchy ? "1" : "0");
        }

        void Pos(Transform t) { Vec(t != null ? t.position : (Vector3?)null); }
        void Rot(Transform t) { Vec(t != null ? t.eulerAngles : (Vector3?)null); }
        void Vec(Vector3? v)
        {
            if (v is Vector3 p) row.Append(',').Append(F(p.x)).Append(',').Append(F(p.y)).Append(',').Append(F(p.z));
            else row.Append(",,,");
        }
        static string F(float f) { return f.ToString("F4", CultureInfo.InvariantCulture); }

        void Flush() { try { writer?.Flush(); } catch (Exception) { } }
        void OnApplicationPause(bool paused) { if (paused) Flush(); }
        void OnApplicationQuit() { Flush(); }
        void OnDestroy()
        {
            Unhook();
            try { writer?.Dispose(); } catch (Exception) { }
            writer = null;
            if (instance == this) instance = null;
        }
    }
}

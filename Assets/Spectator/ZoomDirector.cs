using System.Collections.Generic;
using UnityEngine;

namespace NorthStar
{
    /// <summary>
    /// Auto zoom for the camera that is on air.
    ///   Small object (a button, a coin, a key)  -> zoom IN
    ///   Big object (a door, a machine, a table) -> zoom OUT
    /// The size comes from HandInteractionState (the object the hand is touching or holding).
    /// When no object is touched it falls back to the old event rules (poke = in, idle = a little wider).
    /// Put it on the ControlRoom object. It eases the field of view of the on-air camera; the stream shows it too.
    /// </summary>
    public class ZoomDirector : MonoBehaviour
    {
        public FullTelemetryLogger logger;
        public HandInteractionState hands;          // found by itself if empty

        [Header("Zoom by object size")]
        public bool zoomBySize = true;
        [Tooltip("An object this small (meters, largest side) gets the full zoom IN")]
        public float smallSize = 0.20f;
        [Tooltip("An object this big (meters, largest side) gets the full zoom OUT")]
        public float bigSize = 1.00f;
        [Range(0.4f, 1f)] public float tightFactor = 0.60f;     // 0.60 = field of view becomes 60 percent (zoomed in)
        [Range(1f, 1.6f)] public float bigFactor = 1.25f;       // 1.25 = field of view becomes 125 percent (zoomed out)

        [Header("Fallback when nothing is touched")]
        [Tooltip("Camera object names that must never zoom")]
        public string[] skipCameras = { "WIDE_SCENE_FIXED", "FREE_ORBIT", "FREE_FLY" };
        [Tooltip("Events that zoom IN (name must match the Event column)")]
        public string[] tightEvents = { "INTERACT_POKE" };
        [Tooltip("Events that zoom OUT a little")]
        public string[] wideEvents = { "IDLE" };
        [Range(1f, 1.4f)] public float wideFactor = 1.10f;

        [Header("Timing")]
        public float seconds = 1.2f;            // time to ease to the new zoom
        public float holdBeforeZoom = 0.6f;     // no zoom right after a cut

        readonly Dictionary<string, Camera> cams = new Dictionary<string, Camera>();
        readonly Dictionary<string, float> baseFov = new Dictionary<string, float>();
        Camera cur; string curName = ""; float vel; double onAirSince; int eventIdx = -1; float nextScan;

        void ScanCameras()
        {
            cams.Clear();
            foreach (var c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                cams[c.name] = c;
                if (c.transform.parent != null && !cams.ContainsKey(c.transform.parent.name)) cams[c.transform.parent.name] = c;
            }
        }

        string CurrentEvent()
        {
            if (logger == null || logger.Names == null || logger.Values == null) return "";
            if (eventIdx < 0 || eventIdx >= logger.Names.Length || logger.Names[eventIdx] != "Event")
            {
                eventIdx = -1;
                for (int i = 0; i < logger.Names.Length; i++) if (logger.Names[i] == "Event") { eventIdx = i; break; }
            }
            return (eventIdx >= 0 && eventIdx < logger.Values.Length) ? (logger.Values[eventIdx] ?? "") : "";
        }

        static bool In(string[] list, string s) { foreach (var x in list) if (x == s) return true; return false; }

        // Small object -> tightFactor, big object -> bigFactor, in between -> a smooth mix
        float SizeFactor(float size)
        {
            float t = Mathf.InverseLerp(smallSize, Mathf.Max(smallSize + 0.01f, bigSize), size);
            return Mathf.Lerp(tightFactor, bigFactor, Mathf.SmoothStep(0f, 1f, t));
        }

        void LateUpdate()
        {
            if (logger == null) return;
            if (hands == null) hands = FindAnyObjectByType<HandInteractionState>();
            string air = logger.activeCamera;
            if (string.IsNullOrEmpty(air)) return;

            if (air != curName)
            {
                if (cur != null && baseFov.ContainsKey(curName)) cur.fieldOfView = baseFov[curName];   // reset the camera that left the air
                curName = air; vel = 0f; onAirSince = Time.timeAsDouble;
                if (!cams.ContainsKey(air) && Time.unscaledTime > nextScan) { ScanCameras(); nextScan = Time.unscaledTime + 2f; }
                cur = cams.ContainsKey(air) ? cams[air] : null;
                if (cur == null) { Debug.LogWarning("ZoomDirector: no Camera named " + air); return; }
                if (!baseFov.ContainsKey(air)) baseFov[air] = cur.fieldOfView;
            }
            if (cur == null || In(skipCameras, curName)) return;
            if (Time.timeAsDouble - onAirSince < holdBeforeZoom) return;

            float factor;
            if (zoomBySize && hands != null && hands.TargetObject != null && hands.TargetSize > 0f)
            {
                factor = SizeFactor(hands.TargetSize);
            }
            else
            {
                string ev = CurrentEvent();
                factor = In(tightEvents, ev) ? tightFactor : In(wideEvents, ev) ? wideFactor : 1f;
            }
            cur.fieldOfView = Mathf.SmoothDamp(cur.fieldOfView, baseFov[curName] * factor, ref vel, seconds);
        }
    }
}

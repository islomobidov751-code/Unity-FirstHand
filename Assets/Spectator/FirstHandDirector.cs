using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NorthStar
{
    /// <summary>
    /// The report's rule-based director (Section 4), for FirstHand. The event and shot type come from
    /// GameContextEvents (game context first, hand state as the fallback; see that file for the rule order),
    /// with a minimum shot time of minShotSeconds (hysteresis). It writes the chosen camera into
    /// dashboard.suggestedCamera, so the control room follows it while the dashboard is in AUTO mode
    /// (clicking a camera = MANUAL override). Outside the dashboard's aiSceneNames it always picks idleCam.
    /// It also points the hand cameras at whichever hand is active, and switches to altCam when
    /// the main over-the-shoulder camera is blocked (occlusion recovery).
    /// </summary>
    public class FirstHandDirector : MonoBehaviour
    {
        public HandInteractionState hands;
        public ControlRoomDashboard dashboard;
        public FullTelemetryLogger logger;
        public Transform head, leftHand, rightHand;

        [Header("Camera names (must match the cameras in the dashboard's view list)")]
        public string idleCam = "PLAYER_STABILIZED";
        public string pokeCam = "OTS_CLOSE";
        public string oneHandCam = "OTS_HAND";
        public string twoHandCam = "CLOSE_BOTH_HANDS";
        public string reestablishCam = "TORSO_ANCHORED";
        public string altCam = "OTS_CLOSE";

        [Header("Rules (timings of the context rules are on GameContextEvents)")]
        public GameContextEvents context;
        public float minShotSeconds = 2f;
        [Tooltip("How long the establishing shot holds after a teleport (copied into GameContextEvents.teleportHoldSeconds).")]
        public float reestablishSeconds = 10f;
        public float teleportJumpMeters = 0.75f;
        public bool useOcclusionRecovery = true;

        [Header("Testing without a headset: force an event from the Inspector while in Play Mode")]
        public DebugEvent debugEvent = DebugEvent.None;
        public enum DebugEvent { None, GRAB_ONE_HAND, GRAB_TWO_HAND, INTERACT_POKE, REESTABLISH }

        public string CurrentEvent { get; private set; }
        public string CurrentCamera { get; private set; }

        readonly Dictionary<string, SpectatorFollowCamera> cams = new Dictionary<string, SpectatorFollowCamera>();
        float lastSwitch = -999f, nextRebind;
        Vector3 prevHead;
        bool hasPrev, warnedNoCameras, rebindRequested;

        void Start()
        {
            if (context == null) context = GetComponent<GameContextEvents>();
            if (context == null) context = gameObject.AddComponent<GameContextEvents>();
            Rebind();
        }

        /// <summary>Finds the head, hands, dashboard and cameras again. References that were destroyed (a scene was
        /// unloaded) read as null in Unity, so they are looked up again; live ones are kept.</summary>
        public void Rebind()
        {
            if (hands == null) hands = FindAnyObjectByType<HandInteractionState>();
            if (dashboard == null) dashboard = FindAnyObjectByType<ControlRoomDashboard>();
            if (logger == null) logger = FindAnyObjectByType<FullTelemetryLogger>();
            if (head == null) { head = FindT("CenterEyeAnchor"); hasPrev = false; }
            if (leftHand == null) leftHand = FindT("LeftHandAnchor");
            if (rightHand == null) rightHand = FindT("RightHandAnchor");

            cams.Clear();
            GameObject root = GameObject.Find("SpectatorCameras");
            if (root != null)
                foreach (SpectatorFollowCamera f in root.GetComponentsInChildren<SpectatorFollowCamera>(true)) cams[f.name] = f;
            else if (!warnedNoCameras)
            {
                warnedNoCameras = true;
                Debug.LogWarning("FirstHandDirector: no 'SpectatorCameras' object. Run Tools > Spectator > Create FirstHand Cameras.");
            }
        }

        void OnEnable() { SceneManager.sceneLoaded += OnSceneLoaded; }
        void OnDisable() { SceneManager.sceneLoaded -= OnSceneLoaded; }
        void OnSceneLoaded(Scene s, LoadSceneMode m)
        {
            hasPrev = false;          // the scene moves the player: not a teleport (GameContextEvents shows CTX_SCENE_ENTER)
            rebindRequested = true;   // rebind in Update: the new scene's objects have all woken up by then
        }

        bool Missing()
        {
            if (hands == null || dashboard == null || head == null || leftHand == null || rightHand == null) return true;
            foreach (var kv in cams) if (kv.Value == null) return true;
            return false;
        }

        void Update()
        {
            if ((rebindRequested || Missing()) && Time.unscaledTime >= nextRebind)
            {
                rebindRequested = false;
                nextRebind = Time.unscaledTime + 1f;   // at most once a second while something is missing
                Rebind();
            }
            if (hands == null || dashboard == null) return;
            if (context == null) return;
            context.teleportHoldSeconds = reestablishSeconds;
            DetectTeleport();

            // Outside the AI scenes: always the stabilized shot (the dashboard also forces it and logs IDLE)
            if (!dashboard.AIActiveInScene)
            {
                CurrentEvent = "IDLE";
                if (CurrentCamera != idleCam) { CurrentCamera = idleCam; lastSwitch = Time.time; }
                dashboard.suggestedCamera = CurrentCamera;
                if (logger != null) logger.eventLabel = CurrentEvent;
                return;
            }

            Transform active = null;
            int grabbing = hands.GrabbingHands;
            bool anyPoke = hands.AnyPoke;
            bool forceTeleport = false;
            bool leftOnly = hands.LeftGrab && !hands.RightGrab;

            switch (debugEvent)   // test overrides (None = use the real hand data)
            {
                case DebugEvent.GRAB_ONE_HAND: grabbing = 1; break;
                case DebugEvent.GRAB_TWO_HAND: grabbing = 2; break;
                case DebugEvent.INTERACT_POKE: anyPoke = true; break;
                case DebugEvent.REESTABLISH: forceTeleport = true; break;
            }

            GameContextEvents.Shot shot;
            string ev = context.Evaluate(grabbing, anyPoke, hands.LeftRay || hands.RightRay, hands.TargetObject, forceTeleport, out shot);
            string cam = CameraFor(shot);

            // The hand the close cameras should follow
            if (shot == GameContextEvents.Shot.Close && anyPoke)
                active = (hands.LeftPoke && !hands.RightPoke) ? leftHand : rightHand;
            else if ((shot == GameContextEvents.Shot.Close || shot == GameContextEvents.Shot.Hand) && grabbing >= 1)
                active = leftOnly ? leftHand : rightHand;

            // Aim the hand cameras at the active hand
            if (active != null) { Aim(pokeCam, active); Aim(oneHandCam, active); Aim(altCam, active); }

            // Occlusion recovery: if the main shot is blocked, use the alternate side camera
            if (useOcclusionRecovery && active != null && cam == oneHandCam && Blocked(cam, active) && !Blocked(altCam, active))
                cam = altCam;

            // Hysteresis: hold each shot for at least minShotSeconds (re-establish shots may interrupt)
            bool bypass = ev == "CTX_TELEPORT" || ev == "CTX_SCENE_ENTER";
            if (string.IsNullOrEmpty(CurrentCamera) || (cam != CurrentCamera && (bypass || Time.time - lastSwitch >= minShotSeconds)))
            {
                CurrentCamera = cam;
                lastSwitch = Time.time;
            }
            CurrentEvent = ev;
            dashboard.suggestedCamera = CurrentCamera;
            if (logger != null) logger.eventLabel = ev;
        }

        void DetectTeleport()
        {
            if (head == null) return;
            Vector3 p = head.position;
            if (hasPrev && (p - prevHead).magnitude > teleportJumpMeters) context.NotifyTeleport();
            prevHead = p;
            hasPrev = true;
        }

        string CameraFor(GameContextEvents.Shot shot)
        {
            switch (shot)
            {
                case GameContextEvents.Shot.Wide: return reestablishCam;
                case GameContextEvents.Shot.BothHands: return twoHandCam;
                case GameContextEvents.Shot.Close: return pokeCam;
                case GameContextEvents.Shot.Hand: return oneHandCam;
                default: return idleCam;
            }
        }

        void Aim(string camName, Transform hand)
        {
            SpectatorFollowCamera f;
            if (hand != null && cams.TryGetValue(camName, out f)) f.target = hand;
        }

        bool Blocked(string camName, Transform subject)
        {
            SpectatorFollowCamera f;
            if (subject == null || !cams.TryGetValue(camName, out f)) return false;
            Vector3 from = f.transform.position, dir = subject.position - from;
            float d = dir.magnitude;
            if (d < 0.15f) return false;
            return Physics.Raycast(from, dir / d, d - 0.1f, ~0, QueryTriggerInteraction.Ignore);
        }

        static Transform FindT(string n) { var g = GameObject.Find(n); return g != null ? g.transform : null; }
    }
}

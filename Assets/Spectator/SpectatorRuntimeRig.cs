using UnityEngine;

namespace NorthStar
{
    /// <summary>
    /// The one list of spectator cameras and their settings. The Editor tool builds the SpectatorSystem prefab from it.
    /// VRAIDirectorLink also uses it to build a system at runtime, but only when the persistent SpectatorSystem is missing.
    /// </summary>
    public static class SpectatorRuntimeRig
    {
        public const string RootName = "SpectatorRig (VR AI Director)";
        static readonly Color Background = new Color(0.05f, 0.06f, 0.09f, 1f);   // opaque: transparent turns white in the stream

        struct Spec
        {
            public string name; public SpectatorFollowCamera.Mode mode;
            public Vector3 offset; public float fov, pos, rot, pitchFollow, headPitch;
        }

        static Spec S(string n, SpectatorFollowCamera.Mode m, float x, float y, float z, float fov, float pos, float rot, float pitchFollow, float headPitch)
        {
            return new Spec { name = n, mode = m, offset = new Vector3(x, y, z), fov = fov, pos = pos, rot = rot, pitchFollow = pitchFollow, headPitch = headPitch };
        }

        const SpectatorFollowCamera.Mode Look = SpectatorFollowCamera.Mode.LookAtTarget, Head = SpectatorFollowCamera.Mode.FollowHeadNoRoll,
            Yaw = SpectatorFollowCamera.Mode.FollowTargetYaw, Copy = SpectatorFollowCamera.Mode.CopyTarget, Orbit = SpectatorFollowCamera.Mode.Orbit;

        // DevStreet's values.
        static readonly Spec[] Active =
        {
            S("PLAYER_STABILIZED", Head, 0f, 0f, 0f, 70f, 0.15f, 8f, 1f, 0f),
            S("TORSO_ANCHORED", Head, 0f, 0.20f, -0.60f, 70f, 0.30f, 8f, 0.5f, 0f),
            S("OTS_HAND", Look, 0.35f, 0.35f, -0.70f, 60f, 0.25f, 6f, 1f, 0.4f),
            S("OTS_CLOSE", Look, 0.25f, 0.20f, -0.45f, 50f, 0.20f, 6f, 1f, 0.4f),
            S("CLOSE_BOTH_HANDS", Look, 0f, 0.35f, -0.80f, 55f, 0.25f, 6f, 1f, 0.4f),
        };

        // Kept in the prefab, switched off.
        static readonly Spec[] Unused =
        {
            S("RAW_FPV", Copy, 0f, 0f, 0f, 90f, 0.25f, 6f, 1f, 0f),
            S("CROPPED_FPV", Copy, 0f, 0f, 0f, 50f, 0.25f, 6f, 1f, 0f),
            S("OTS_HAND_ALT", Look, -0.5f, 0.4f, -0.7f, 60f, 0.25f, 6f, 1f, 0f),
            S("POSE_HANDS", Look, 0f, 0.2f, -1.1f, 65f, 0.25f, 6f, 1f, 0f),
            S("DYNAMIC_TRACKING", Look, 0.8f, 0.6f, -1.8f, 65f, 0.5f, 3f, 1f, 0f),
            S("ORBIT_TWO_HAND", Orbit, 0f, 0.35f, -0.9f, 55f, 0.25f, 6f, 1f, 0f),
            S("WIDE_FOLLOW", Yaw, 0f, 1.5f, -3f, 75f, 0.8f, 2f, 1f, 0f),
        };

        /// <summary>Points one camera at the player: the head, the hand, or the point between the hands.</summary>
        public static void Bind(SpectatorFollowCamera f, Transform head, Transform rightHand, Transform handsMidpoint)
        {
            bool onMid = f.name == "CLOSE_BOTH_HANDS" || f.name == "POSE_HANDS" || f.name == "ORBIT_TWO_HAND";
            bool onHand = f.mode == Look && !onMid;
            f.target = onMid && handsMidpoint != null ? handsMidpoint : onHand && rightHand != null ? rightHand : head;
            f.offsetFrame = f.mode == Look ? head : null;
            f.pitchSource = f.headPitchBlend > 0f ? head : null;
        }

        /// <summary>Adds SpectatorCameras, UnusedCameras and ControlRoom (without the web server) under root.</summary>
        public static ControlRoomDashboard Populate(Transform root, int width, int height)
        {
            Transform cams = Child(root, "SpectatorCameras");
            Transform mid = Child(cams, "HandsMidpoint");
            mid.gameObject.AddComponent<HandsMidpoint>();
            foreach (Spec s in Active) AddCamera(cams, s);

            Transform unused = Child(root, "UnusedCameras");
            unused.gameObject.SetActive(false);
            foreach (Spec s in Unused) AddCamera(unused, s);

            GameObject room = Child(root, "ControlRoom").gameObject;
            var hands = room.AddComponent<HandInteractionState>();
            var logger = room.AddComponent<FullTelemetryLogger>();
            logger.handsMidpoint = mid;
            logger.watchedCameras = cams.GetComponentsInChildren<Camera>(true);

            var dash = room.AddComponent<ControlRoomDashboard>();
            dash.logger = logger;
            dash.autoCollectFrom = cams;   // Views stays empty, so every camera under SpectatorCameras is collected
            dash.rtWidth = width; dash.rtHeight = height;
            dash.thumbnailFps = 2f;

            var dir = room.AddComponent<FirstHandDirector>();
            dir.hands = hands; dir.dashboard = dash; dir.logger = logger;
            dir.idleCam = "PLAYER_STABILIZED";
            dir.pokeCam = "OTS_CLOSE";
            dir.oneHandCam = "OTS_HAND";
            dir.twoHandCam = "CLOSE_BOTH_HANDS";
            dir.reestablishCam = "TORSO_ANCHORED";
            dir.altCam = "OTS_CLOSE";
            dir.reestablishSeconds = 10f;

            var bridge = room.AddComponent<AIDirectorBridge>();
            bridge.dashboard = dash; bridge.logger = logger;

            var zoom = room.AddComponent<ZoomDirector>();
            zoom.logger = logger; zoom.hands = hands;
            zoom.tightFactor = 0.7f;
            zoom.tightEvents = new[] { "CTX_PRESS" };
            return dash;
        }

        /// <summary>Runtime fallback for the app link. SpectatorBootstrap binds it to the player and keeps it alive.</summary>
        public static GameObject Build(int width, int height)
        {
            var root = new GameObject(RootName);
            root.SetActive(false);   // every Awake runs once all the fields are set
            Populate(root.transform, width, height);
            root.AddComponent<SpectatorBootstrap>();
            root.SetActive(true);
            return root;
        }

        static Transform Child(Transform parent, string name)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            return t;
        }

        static void AddCamera(Transform parent, Spec s)
        {
            GameObject go = Child(parent, s.name).gameObject;
            Camera cam = go.AddComponent<Camera>();
            cam.fieldOfView = s.fov;
            cam.nearClipPlane = 0.05f;                        // close hand shots must not be clipped
            cam.stereoTargetEye = StereoTargetEyeMask.None;   // never renders to the headset
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Background;
            cam.enabled = false;                              // the dashboard renders it into a RenderTexture

            var f = go.AddComponent<SpectatorFollowCamera>();
            f.mode = s.mode; f.offset = s.offset; f.positionSmooth = s.pos; f.rotationSpeed = s.rot;
            f.pitchFollow = s.pitchFollow; f.headPitchBlend = s.headPitch;
        }
    }
}

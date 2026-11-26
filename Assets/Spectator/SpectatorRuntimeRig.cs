using UnityEngine;
using UnityEngine.SceneManagement;

namespace NorthStar
{
    /// <summary>
    /// Builds the spectator system at runtime for scenes that do not have one (FirstLoad, MainMenu, DevHub,
    /// DevMixedReality, the intro scenes...). Only VRAIDirectorLink calls it, so normal play is unchanged.
    /// It makes the same 5 cameras as DevStreet (same names and settings as Tools > Spectator > Create FirstHand
    /// Cameras, after Reduce To 5 Cameras) plus a ControlRoom with HandInteractionState, FullTelemetryLogger,
    /// FirstHandDirector, ControlRoomDashboard and AIDirectorBridge, bound to that scene's OVRCameraRig anchors.
    /// Everything is created in the player's scene, so it is unloaded together with that scene.
    /// </summary>
    public static class SpectatorRuntimeRig
    {
        public const string RootName = "SpectatorRig (VR AI Director)";
        const string Eye = "CenterEyeAnchor", Left = "LeftHandAnchor", Right = "RightHandAnchor";

        struct Spec
        {
            public string name; public SpectatorFollowCamera.Mode mode; public bool onHand, onMid, eyeFrame;
            public Vector3 offset; public float fov, pos, rot;
        }

        static Spec S(string n, SpectatorFollowCamera.Mode m, bool onHand, bool onMid, bool eyeFrame, float x, float y, float z, float fov, float pos, float rot)
        {
            return new Spec { name = n, mode = m, onHand = onHand, onMid = onMid, eyeFrame = eyeFrame, offset = new Vector3(x, y, z), fov = fov, pos = pos, rot = rot };
        }

        // The values DevStreet and DevHaptics use.
        static readonly Spec[] Specs =
        {
            S("PLAYER_STABILIZED", SpectatorFollowCamera.Mode.FollowTargetYaw, false, false, false, 0f, 0f, 0f, 70f, 0.15f, 3f),
            S("TORSO_ANCHORED", SpectatorFollowCamera.Mode.FollowTargetYaw, false, false, false, 0f, 0.20f, -0.60f, 70f, 0.30f, 1.5f),
            S("OTS_HAND", SpectatorFollowCamera.Mode.LookAtTarget, true, false, true, 0.35f, 0.35f, -0.70f, 60f, 0.25f, 6f),
            S("OTS_CLOSE", SpectatorFollowCamera.Mode.LookAtTarget, true, false, true, 0.25f, 0.20f, -0.45f, 50f, 0.20f, 6f),
            S("CLOSE_BOTH_HANDS", SpectatorFollowCamera.Mode.LookAtTarget, false, true, true, 0f, 0.35f, -0.80f, 55f, 0.25f, 6f),
        };

        /// <summary>Returns the new root, or null when the scene has no player head (nothing to film).</summary>
        public static GameObject Build(int width, int height)
        {
            GameObject eyeGo = GameObject.Find(Eye);
            if (eyeGo == null) return null;
            Transform eye = eyeGo.transform, left = FindT(Left), right = FindT(Right);

            // Built inactive, so every Awake runs once all the fields are set.
            var root = new GameObject(RootName);
            root.SetActive(false);
            SceneManager.MoveGameObjectToScene(root, eyeGo.scene);

            var cams = new GameObject("SpectatorCameras").transform;
            cams.SetParent(root.transform, false);
            var mid = new GameObject("HandsMidpoint");
            mid.transform.SetParent(cams, false);
            var hm = mid.AddComponent<HandsMidpoint>();
            hm.leftHand = left; hm.rightHand = right;
            mid.transform.position = left != null && right != null ? (left.position + right.position) * 0.5f : eye.position;

            foreach (Spec s in Specs)
            {
                Transform target = s.onMid ? mid.transform : s.onHand ? (right != null ? right : eye) : eye;
                var go = new GameObject(s.name);
                go.transform.SetParent(cams, false);
                Camera cam = go.AddComponent<Camera>();
                cam.fieldOfView = s.fov;
                cam.nearClipPlane = 0.05f;                        // close hand shots must not be clipped
                cam.stereoTargetEye = StereoTargetEyeMask.None;   // never renders to the headset
                cam.enabled = false;                              // the dashboard renders it into a RenderTexture

                var f = go.AddComponent<SpectatorFollowCamera>();
                f.mode = s.mode; f.target = target; f.offsetFrame = s.eyeFrame ? eye : null; f.offset = s.offset;
                f.positionSmooth = s.pos; f.rotationSpeed = s.rot;
                Place(go.transform, target, s.eyeFrame ? eye : target, s);
            }

            var room = new GameObject("ControlRoom");
            room.transform.SetParent(root.transform, false);
            var hands = room.AddComponent<HandInteractionState>();
            var logger = room.AddComponent<FullTelemetryLogger>();
            logger.head = eye; logger.leftHand = left; logger.rightHand = right; logger.handsMidpoint = mid.transform;

            var dash = room.AddComponent<ControlRoomDashboard>();
            dash.logger = logger;
            dash.autoCollectFrom = cams;
            dash.rtWidth = width; dash.rtHeight = height;
            dash.thumbnailFps = 2f;

            var dir = room.AddComponent<FirstHandDirector>();
            dir.hands = hands; dir.dashboard = dash; dir.logger = logger;
            dir.head = eye; dir.leftHand = left; dir.rightHand = right;
            dir.idleCam = "PLAYER_STABILIZED";
            dir.pokeCam = "OTS_CLOSE";
            dir.oneHandCam = "OTS_HAND";
            dir.twoHandCam = "CLOSE_BOTH_HANDS";
            dir.reestablishCam = "TORSO_ANCHORED";   // the widest of the 5 cameras (the app's "Wide")
            dir.altCam = "PLAYER_STABILIZED";        // same as the levels that have the cameras
            dir.reestablishSeconds = 10f;

            var bridge = room.AddComponent<AIDirectorBridge>();
            bridge.dashboard = dash; bridge.logger = logger;

            root.SetActive(true);
            return root;
        }

        static void Place(Transform t, Transform target, Transform frame, Spec s)
        {
            Quaternion yaw = Quaternion.Euler(0f, frame.eulerAngles.y, 0f);
            t.position = target.position + yaw * s.offset;
            Vector3 dir = target.position - t.position;
            t.rotation = s.mode != SpectatorFollowCamera.Mode.FollowTargetYaw && dir.sqrMagnitude > 0.0001f
                ? Quaternion.LookRotation(dir, Vector3.up) : yaw;
        }

        static Transform FindT(string n) { var g = GameObject.Find(n); return g != null ? g.transform : null; }
    }
}

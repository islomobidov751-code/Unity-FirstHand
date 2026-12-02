using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NorthStar
{
    /// <summary>
    /// Root of the SpectatorSystem prefab. The prefab sits once in FirstLoad (the first scene) and stays alive for the
    /// whole session. After every scene load it finds the new player's head and hands and gives them to the scripts that
    /// need them. It only READS the player's rig: it never moves it or changes its tracking.
    /// </summary>
    [DefaultExecutionOrder(-1000)]   // before the children wake up, so a second copy can switch itself off first
    public sealed class SpectatorBootstrap : MonoBehaviour
    {
        public const string PrefabPath = "Assets/Spectator/SpectatorSystem.prefab";
        public static SpectatorBootstrap Instance { get; private set; }

        public ControlRoomDashboard Dashboard { get; private set; }

        // The levels where the two hand cameras were tuned by hand keep their own offsets.
        struct Tuned { public string scene, camera; public Vector3 offset; }
        static readonly Tuned[] TunedOffsets =
        {
            new Tuned { scene = "DevClocktower", camera = "OTS_HAND", offset = new Vector3(0.3f, 0.45f, -0.55f) },
            new Tuned { scene = "DevClocktower", camera = "CLOSE_BOTH_HANDS", offset = new Vector3(0f, 0.5f, -0.8f) },
            new Tuned { scene = "MainMenu", camera = "OTS_HAND", offset = new Vector3(0.3f, 0.45f, -0.55f) },
            new Tuned { scene = "MainMenu", camera = "CLOSE_BOTH_HANDS", offset = new Vector3(0f, 0.5f, -0.8f) },
        };

        Transform head, left, right;
        SpectatorFollowCamera[] cams;
        Vector3[] baseOffsets;
        bool rebind = true;
        float nextTry;

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                gameObject.SetActive(false);   // a second copy: switch off quietly before its children wake up
                Destroy(gameObject);
                return;
            }
            Instance = this;
            transform.SetParent(null);
            DontDestroyOnLoad(gameObject);

            Dashboard = GetComponentInChildren<ControlRoomDashboard>(true);
            cams = GetComponentsInChildren<SpectatorFollowCamera>(true);
            baseOffsets = new Vector3[cams.Length];
            for (int i = 0; i < cams.Length; i++) baseOffsets[i] = cams[i].offset;

            // Started by the VR AI Director app: nothing from viewers may reach the player.
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VRAIDETECTOR_PIPE")))
            {
                foreach (var b in GetComponentsInChildren<ChatBoard>(true)) b.gameObject.SetActive(false);
                foreach (var p in GetComponentsInChildren<FlyCameraPool>(true)) p.gameObject.SetActive(false);
            }
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            Instance = null;
        }

        // Runs after the new scene's Awake and before its Start, so an old copy is off before it opens any port.
        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            rebind = true;
            SwitchOffOthers<ControlRoomDashboard>();
            SwitchOffOthers<FlyCameraPool>();
            SwitchOffOthers<ChatBoard>();
            SwitchOffOthers<SpectatorFollowCamera>();
        }

        void SwitchOffOthers<T>() where T : MonoBehaviour
        {
            foreach (T c in FindObjectsByType<T>(FindObjectsSortMode.None))
                if (!c.transform.IsChildOf(transform)) c.gameObject.SetActive(false);
        }

        static bool Gone(Transform t) { return t == null || !t.gameObject.activeInHierarchy; }

        void Update()
        {
            if (!rebind && !Gone(head) && !Gone(left) && !Gone(right)) return;
            if (Time.unscaledTime < nextTry) return;
            nextTry = Time.unscaledTime + 0.25f;

            GameObject eye = GameObject.Find("CenterEyeAnchor");
            if (eye == null) return;   // no player yet (FirstLoad, or between two levels): keep looking
            rebind = false;
            Transform space = eye.transform.parent;   // TrackingSpace: read the hands of the same rig
            Bind(eye.transform, space, Hand(space, "LeftHandAnchor"), Hand(space, "RightHandAnchor"));
        }

        static Transform Hand(Transform space, string hand)
        {
            Transform t = space != null ? space.Find(hand) : null;
            if (t != null) return t;
            GameObject g = GameObject.Find(hand);
            return g != null ? g.transform : null;
        }

        void Bind(Transform newHead, Transform space, Transform l, Transform r)
        {
            bool sameRig = newHead == head && l == left && r == right;
            head = newHead; left = l; right = r;
            if (sameRig) return;

            Transform mid = null;
            foreach (var m in GetComponentsInChildren<HandsMidpoint>(true))
            {
                m.leftHand = l; m.rightHand = r;
                mid = m.transform;
                mid.position = l != null && r != null ? (l.position + r.position) * 0.5f : newHead.position;
            }
            for (int i = 0; i < cams.Length; i++)
            {
                SpectatorFollowCamera f = cams[i];
                if (f == null) continue;
                SpectatorRuntimeRig.Bind(f, newHead, r, mid);
                f.offset = baseOffsets[i];
                foreach (Tuned t in TunedOffsets)
                    if (t.camera == f.name && t.scene == newHead.gameObject.scene.name) f.offset = t.offset;
                f.Snap();
            }
            foreach (var t in GetComponentsInChildren<FullTelemetryLogger>(true))
            { t.head = newHead; t.leftHand = l; t.rightHand = r; t.trackingSpace = space; t.handsMidpoint = mid; }
            foreach (var d in GetComponentsInChildren<FirstHandDirector>(true))
            { d.head = newHead; d.leftHand = l; d.rightHand = r; d.Rebind(); }
            foreach (var h in GetComponentsInChildren<HandInteractionState>(true)) h.RequestRescan();
            foreach (var p in GetComponentsInChildren<FlyCameraPool>(true)) p.SetAnchor(newHead);
            foreach (var b in GetComponentsInChildren<ChatBoard>(true)) b.head = newHead;
            Debug.Log("[SpectatorSystem] following the player in scene " + newHead.gameObject.scene.name);
        }

#if UNITY_EDITOR
        // Pressing Play in a single level (without FirstLoad) used to work because each level had its own copy. Keep that.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void EditorFallback()
        {
            if (Instance != null || GameObject.Find("CenterEyeAnchor") == null) return;
            var prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab != null) Instantiate(prefab).name = "SpectatorSystem";
        }
#endif
    }
}

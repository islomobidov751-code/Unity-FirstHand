using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NorthStar
{
    /// <summary>
    /// Tools > Spectator > SpectatorSystem. Builds the prefab, puts it in the first scene, removes the old per-scene copies.
    /// </summary>
    public static class SpectatorSystemBuilder
    {
        const string FirstScene = "Assets/Project/Scenes/Level/FirstLoad.unity";
        static readonly string[] CopyNames = { "ControlRoom", "SpectatorCameras", "UnusedCameras", "FlyPool", "ChatBoard" };

        [MenuItem("Tools/Spectator/SpectatorSystem/1 Build prefab")]
        public static void BuildPrefab()
        {
            var root = new GameObject("SpectatorSystem");
            try
            {
                root.AddComponent<SpectatorBootstrap>();
                ControlRoomDashboard dash = SpectatorRuntimeRig.Populate(root.transform, 1280, 720);
                GameObject room = dash.gameObject;

                var flyGo = new GameObject("FlyPool");
                flyGo.transform.SetParent(root.transform, false);
                var fly = flyGo.AddComponent<FlyCameraPool>();

                var server = room.AddComponent<StreamServer>();
                server.dashboard = dash; server.logger = dash.logger; server.flyPool = fly;
                server.aiCheck = true; server.aiMock = true;   // as in the old scene copies
                room.AddComponent<AIServerLauncher>();

                var boardGo = new GameObject("ChatBoard");
                boardGo.transform.SetParent(root.transform, false);
                boardGo.AddComponent<ChatBoard>().server = server;

                PrefabUtility.SaveAsPrefabAsset(root, SpectatorBootstrap.PrefabPath);
                Debug.Log("[SpectatorSystem] built " + SpectatorBootstrap.PrefabPath);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [MenuItem("Tools/Spectator/SpectatorSystem/2 Put in FirstLoad and remove the per-scene copies")]
        public static void Install()
        {
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
            {
                Scene scene = EditorSceneManager.OpenScene(s.path, OpenSceneMode.Single);
                int removed = 0;
                foreach (GameObject go in scene.GetRootGameObjects())
                    if (IsCopy(go)) { UnityEngine.Object.DestroyImmediate(go); removed++; }

                bool added = false;
                if (s.path == FirstScene && UnityEngine.Object.FindAnyObjectByType<SpectatorBootstrap>() == null)
                {
                    PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(SpectatorBootstrap.PrefabPath), scene);
                    added = true;
                }
                if (removed == 0 && !added) continue;
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log("[SpectatorSystem] " + scene.name + ": removed " + removed + " copies" + (added ? ", added the prefab" : ""));
            }
        }

        static bool IsCopy(GameObject go)
        {
            if (Array.IndexOf(CopyNames, go.name) < 0) return false;
            return go.GetComponentInChildren<ControlRoomDashboard>(true) != null || go.GetComponentInChildren<SpectatorFollowCamera>(true) != null
                || go.GetComponentInChildren<FlyCameraPool>(true) != null || go.GetComponentInChildren<ChatBoard>(true) != null;
        }

        /// <summary>Prints what is in the prefab and in every build scene. Changes nothing.</summary>
        [MenuItem("Tools/Spectator/SpectatorSystem/3 Check")]
        public static void Check()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SpectatorBootstrap.PrefabPath);
            var dash = prefab.GetComponentInChildren<ControlRoomDashboard>(true);
            Debug.Log("[SpectatorCheck] prefab: views=" + dash.views.Count + " collectFrom=" + dash.autoCollectFrom + " logger=" + dash.logger);
            foreach (Camera c in prefab.GetComponentsInChildren<Camera>(true))
                Debug.Log("[SpectatorCheck]   " + c.transform.parent.name + "/" + c.name + " clear=" + c.clearFlags + " bg=" + c.backgroundColor + " eye=" + c.stereoTargetEye);
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
            {
                Scene scene = EditorSceneManager.OpenScene(s.path, OpenSceneMode.Single);
                var all = new List<string>();
                int bootstraps = 0;
                foreach (var mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (mb == null) continue;
                    if (mb is SpectatorBootstrap) bootstraps++;
                    if (mb.GetType().Namespace == "NorthStar" && mb.GetComponentInParent<SpectatorBootstrap>(true) == null) all.Add(mb.GetType().Name + "@" + mb.transform.root.name);
                }
                string rig = "";
                foreach (var m in UnityEngine.Object.FindObjectsByType<OVRManager>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    rig += " tracking=" + m.trackingOriginType + " rigPos=" + m.transform.position;
                Debug.Log("[SpectatorCheck] " + scene.name + ": systems=" + bootstraps + " leftover=" + all.Count + " " + string.Join(",", all) + rig);
            }
            var player = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Project/Prefabs/Player/Player.prefab");
            foreach (var m in player.GetComponentsInChildren<OVRManager>(true))
            {
                var p = new SerializedObject(m).FindProperty("_trackingOriginType");
                Debug.Log("[SpectatorCheck] Player.prefab: tracking origin=" + p.intValue + " (0 = eye level, 1 = floor level)");
            }
        }

        public static void BuildAndInstall() { BuildPrefab(); Install(); Check(); }   // for -executeMethod
    }
}

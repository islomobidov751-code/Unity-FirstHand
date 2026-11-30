using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace NorthStar
{
    /// <summary>
    /// Tools > Spectator > Cameras follow head up-down (open scene).
    /// The cameras that only turned left/right (PLAYER_STABILIZED and TORSO_ANCHORED) now also look up and down with the head.
    /// The three hand cameras (OTS_HAND, OTS_CLOSE, CLOSE_BOTH_HANDS) keep aiming at the hands, and now also tilt up and down with the head (40% blend).
    /// Run it once in each scene (DevStreet, DevClocktower, DevHaptics), then save the scene.
    /// </summary>
    public static class PlayerStabilizedFollowsHead
    {
        [MenuItem("Tools/Spectator/Cameras follow head up-down (open scene)")]
        static void Apply()
        {
            int n = 0;
            foreach (var f in Object.FindObjectsByType<SpectatorFollowCamera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                string nm = f.gameObject.name;
                Undo.RecordObject(f, "Camera follows head up-down");
                if (nm == "PLAYER_STABILIZED" || nm == "TORSO_ANCHORED")
                {
                    f.mode = SpectatorFollowCamera.Mode.FollowHeadNoRoll;
                    f.rotationSpeed = 8f;
                    f.pitchFollow = nm == "PLAYER_STABILIZED" ? 1.0f : 0.5f;   // torso: half, still the steadiest view
                }
                else if (nm == "OTS_HAND" || nm == "OTS_CLOSE" || nm == "CLOSE_BOTH_HANDS")
                {
                    var head = GameObject.Find("CenterEyeAnchor");
                    if (head == null) { Debug.LogWarning(nm + ": CenterEyeAnchor not found in the open scene, skipped."); continue; }
                    f.pitchSource = head.transform;
                    f.headPitchBlend = 0.4f;
                }
                else continue;
                EditorUtility.SetDirty(f);
                n++;
            }
            if (n > 0) EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            Debug.Log(n > 0 ? n + " camera(s) now follow the head up and down. Save the scene (Ctrl+S)."
                            : "None of the five spectator cameras with a SpectatorFollowCamera found in the open scene.");
        }
    }
}

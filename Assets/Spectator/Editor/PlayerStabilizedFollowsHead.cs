using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace NorthStar
{
    /// <summary>
    /// Tools > Spectator > PLAYER_STABILIZED follows head up/down (open scene).
    /// Switches the PLAYER_STABILIZED camera in the open scene to the FollowHeadNoRoll mode and makes it turn faster.
    /// Run it once in each scene (DevStreet, DevClocktower, DevHaptics), then save the scene.
    /// </summary>
    public static class PlayerStabilizedFollowsHead
    {
        [MenuItem("Tools/Spectator/PLAYER_STABILIZED follows head up-down (open scene)")]
        static void Apply()
        {
            int n = 0;
            foreach (var f in Object.FindObjectsByType<SpectatorFollowCamera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (f.gameObject.name != "PLAYER_STABILIZED") continue;
                Undo.RecordObject(f, "PLAYER_STABILIZED follows head");
                f.mode = SpectatorFollowCamera.Mode.FollowHeadNoRoll;
                f.rotationSpeed = 8f;
                f.pitchFollow = 1f;
                EditorUtility.SetDirty(f);
                n++;
            }
            if (n > 0) EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            Debug.Log(n > 0 ? "PLAYER_STABILIZED now follows the head up and down (" + n + " camera). Save the scene (Ctrl+S)."
                            : "No PLAYER_STABILIZED camera with a SpectatorFollowCamera found in the open scene.");
        }
    }
}

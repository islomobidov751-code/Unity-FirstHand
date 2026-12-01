using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace NorthStar
{
    /// <summary>
    /// Tools > Spectator > Fix white spectator background (open scene).
    /// Mixed-reality scenes use a transparent camera background so passthrough can show through.
    /// Spectator cameras have no passthrough, so transparent pixels become white in the web viewer.
    /// This sets Clear Flags to Solid Color with an opaque dark background on every spectator camera
    /// (and the fly camera template) in the open scene. It never touches the player's own camera.
    /// Run it in each scene, then save the scene.
    /// </summary>
    public static class FixSpectatorBackground
    {
        static readonly Color Dark = new Color(0.05f, 0.06f, 0.09f, 1f);

        [MenuItem("Tools/Spectator/Fix white spectator background (open scene)")]
        static void Apply()
        {
            int n = 0;
            foreach (var f in Object.FindObjectsByType<SpectatorFollowCamera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                n += Fix(f.GetComponent<Camera>());

            var tpl = GameObject.Find("WIDE_SCENE_FIXED");
            if (tpl != null) n += Fix(tpl.GetComponent<Camera>());

            if (n > 0) EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            Debug.Log(n > 0 ? n + " spectator camera(s) now have an opaque dark background. Save the scene (Ctrl+S)."
                            : "No spectator cameras found in the open scene.");
        }

        static int Fix(Camera c)
        {
            if (c == null) return 0;
            Undo.RecordObject(c, "Opaque spectator background");
            c.clearFlags = CameraClearFlags.SolidColor;
            c.backgroundColor = Dark;
            EditorUtility.SetDirty(c);
            return 1;
        }
    }
}

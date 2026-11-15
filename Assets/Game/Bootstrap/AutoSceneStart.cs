using UnityEditor;
using UnityEditor.SceneManagement;

[InitializeOnLoad]
public static class AutoSceneStart
{
    static AutoSceneStart()
    {
        // No automatic override.
    }

    [MenuItem("Archeus/Play Mode/Use Bootstrap Scene")]
    private static void UseBootstrap()
    {
        EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(
            "Assets/Scenes/BootstrapScene.unity"
        );
    }

    [MenuItem("Archeus/Play Mode/Use Current Scene (Tests)")]
    private static void UseCurrentScene()
    {
        EditorSceneManager.playModeStartScene = null;
    }
}

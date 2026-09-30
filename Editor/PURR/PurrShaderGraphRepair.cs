using System.Collections.Generic;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// PURR: the package's Shader Graphs imported as empty assets get imported again. When a project switches to PURR
    /// (a local package in place of URP from the registry or HDRP), Shader Graph can import URP's .shadergraph files before
    /// URP's Shader Graph targets are compiled; the graphs stay DefaultAssets (no Shader) until they are imported again, and
    /// URP's graphics settings log "Host type is not matching any asset type at Path ...AutodeskInteractive.shadergraph"
    /// every time the pipeline is created (the Autodesk Interactive shaders are one of its editor resources).
    /// </summary>
    [InitializeOnLoad]
    static class PurrShaderGraphRepair
    {
        const string k_Package = "Packages/com.unity.render-pipelines.universal";

        static PurrShaderGraphRepair()
        {
            EditorApplication.delayCall += Repair;
        }

        static void Repair()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            var broken = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("", new[] { k_Package }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".shadergraph") && !path.EndsWith(".shadersubgraph"))
                    continue;
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset == null || asset is DefaultAsset)
                    broken.Add(path);
            }
            // a few tries per editor session (a graph that can't import at all is not imported on every domain reload)
            const string k_Tries = "PURR.ShaderGraphRepair.Tries";
            if (broken.Count == 0 || SessionState.GetInt(k_Tries, 0) >= 3)
                return;
            SessionState.SetInt(k_Tries, SessionState.GetInt(k_Tries, 0) + 1);
            UnityEngine.Debug.Log($"PURR: importing {broken.Count} Shader Graphs of the package again (imported as empty assets): {string.Join(", ", broken)}");
            foreach (var path in broken)
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
    }
}

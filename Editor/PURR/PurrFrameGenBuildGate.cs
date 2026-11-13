using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// PURR: the FrameGen plugin DLLs (FrameGen/Runtime/Plugins/x86_64) go into Windows builds only where the project
    /// switched frame generation on (PurrRenderFeatures: Frame Generation) and FrameGen's runtime compiles (com.unity.ugui):
    /// FrameGenPlugin.dll loads at player start and hooks the swap chain's creation, so every other PURR player keeps the
    /// plain swap chain. The ffx loader (amd_fidelityfx_loader_dx12.dll) stays in every Windows build: the PURR FSR
    /// upscaler (PurrFsrUpscaler.dll, amd_fidelityfx_upscaler_dx12.dll in the same folder) needs it too and it hooks nothing.
    /// </summary>
    [InitializeOnLoad]
    static class PurrFrameGenBuildGate
    {
        const string k_Folder = "Packages/com.unity.render-pipelines.universal/FrameGen/Runtime/Plugins/x86_64/";
        static readonly string[] k_Files = { "FrameGenPlugin.dll", "amd_fidelityfx_framegeneration_dx12.dll" };

        static PurrFrameGenBuildGate()
        {
            // importers may not exist yet during the first import of the package
            EditorApplication.delayCall += Install;
        }

        static void Install()
        {
            foreach (var file in k_Files)
                if (AssetImporter.GetAtPath(k_Folder + file) is PluginImporter importer)
                    importer.SetIncludeInBuildDelegate(_ => Enabled);
        }

        /// <summary>Frame generation is on for the project's builds.</summary>
        internal static bool Enabled =>
            PurrRenderFeatures.Current.frameGeneration && System.Type.GetType("FrameGen.FrameGeneration, FrameGen.Runtime") != null;
    }
}

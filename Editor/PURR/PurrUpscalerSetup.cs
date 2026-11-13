using System.Linq;
using UnityEditor.Build;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// PURR upscalers: URP 17.6's upscaler framework (the URP asset's upscaler list with AMD FSR 3.1 / 4 from PURR and NVIDIA
    /// DLSS 4 from the NVIDIA module) compiles only with the scripting define ENABLE_UPSCALER_FRAMEWORK; Unity 6000.6 does
    /// not set it. Tools > PURR > Upscalers adds it to (or removes it from) the Windows standalone target.
    /// </summary>
    static class PurrUpscalerSetup
    {
        const string k_Define = "ENABLE_UPSCALER_FRAMEWORK";

        internal static bool IsEnabled(NamedBuildTarget target) =>
            PlayerSettings.GetScriptingDefineSymbols(target).Split(';').Contains(k_Define);

        internal static void SetEnabled(NamedBuildTarget target, bool enabled)
        {
            var defines = PlayerSettings.GetScriptingDefineSymbols(target).Split(';').Where(d => d.Length > 0 && d != k_Define).ToList();
            if (enabled)
                defines.Add(k_Define);
            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", defines));
        }

        [MenuItem("Tools/PURR/Upscalers/Enable FSR 3.1 - 4 and DLSS (upscaler framework)")]
        static void Enable() => SetEnabled(NamedBuildTarget.Standalone, true);

        [MenuItem("Tools/PURR/Upscalers/Enable FSR 3.1 - 4 and DLSS (upscaler framework)", true)]
        static bool EnableValidate() => !IsEnabled(NamedBuildTarget.Standalone);

        [MenuItem("Tools/PURR/Upscalers/Disable the upscaler framework")]
        static void Disable() => SetEnabled(NamedBuildTarget.Standalone, false);

        [MenuItem("Tools/PURR/Upscalers/Disable the upscaler framework", true)]
        static bool DisableValidate() => IsEnabled(NamedBuildTarget.Standalone);
    }
}

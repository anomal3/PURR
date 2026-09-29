using System.IO;
using UnityEditor;
using UnityEditor.Compilation;

namespace VGeo.Editor
{
    /// <summary>
    /// Where VGeo is installed: the VGeo folder of the PHRR package
    /// (Packages/com.unity.render-pipelines.high-definition/VGeo), or a copy under Assets.
    /// </summary>
    public static class VgPackagePaths
    {
        const string k_DefaultRoot = "Packages/com.unity.render-pipelines.high-definition/VGeo";
        static string s_AssetRoot;

        /// <summary>Project path of VGeo's root folder, e.g. "Packages/com.unity.render-pipelines.high-definition/VGeo".</summary>
        public static string AssetRoot
        {
            get
            {
                if (s_AssetRoot == null)
                {
                    string asmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("VGeo.Editor");
                    s_AssetRoot = string.IsNullOrEmpty(asmdef)
                        ? k_DefaultRoot
                        : Path.GetDirectoryName(Path.GetDirectoryName(asmdef)).Replace('\\', '/');
                }
                return s_AssetRoot;
            }
        }

        /// <summary>Absolute path of VGeo's root folder on disk.</summary>
        public static string FullRoot
        {
            get
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(AssetRoot);
                if (info == null)
                    return Path.GetFullPath(AssetRoot);
                string relative = AssetRoot.Length > info.assetPath.Length ? AssetRoot.Substring(info.assetPath.Length + 1) : "";
                return relative.Length > 0 ? Path.Combine(info.resolvedPath, relative) : info.resolvedPath;
            }
        }

        /// <summary>Include path prefix of the HLSL library for generated shaders.</summary>
        public static string ShaderLibrary => AssetRoot + "/Runtime/ShaderLibrary/";
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FrameGen.Editor
{
    // Checks the project for everything frame generation needs to work. Shown on the
    // Project Settings > Frame Generation page and logged to the console before a Windows x64 build (does not stop the build).
    public static class FrameGenProjectValidator
    {
        public enum Severity { Ok, Info, Warning, Error }

        public sealed class Issue
        {
            public Severity Severity;
            public string   Message;
            public string   FixLabel;  // null: has to be fixed manually
            public Action   Fix;
        }

        const string PluginFolder = "Packages/com.unity.render-pipelines.universal/FrameGen/Runtime/Plugins/x86_64/";
        static readonly string[] s_pluginFiles =
            { "FrameGenPlugin.dll", "amd_fidelityfx_loader_dx12.dll", "amd_fidelityfx_framegeneration_dx12.dll" };

        public static List<Issue> Validate()
        {
            var issues = new List<Issue>();

            // 1. URP (PURR): the FSR inputs (depth, motion vectors, HUD-less colour) are gathered from URP; the input
            //    capture pass requests motion vectors and the depth texture itself (ConfigureInput)
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null)
                issues.Add(new Issue { Severity = Severity.Error, Message = "The active Render Pipeline is not URP (PURR). FrameGen in PURR gathers its inputs from URP." });
            else
                issues.Add(new Issue { Severity = Severity.Ok, Message = "URP (PURR) is active: " + urp.name });

            // PURR: project toggle (without it the DLLs are not included in the build and the runtime does not start)
            issues.Add(PurrRenderFeatures.Current.frameGeneration
                ? new Issue { Severity = Severity.Ok, Message = "PURR: Frame Generation is enabled (Project Settings > Graphics > URP > PURR)" }
                : new Issue { Severity = Severity.Error,
                              Message  = "PURR: Frame Generation is disabled. The plugin DLLs are not included in the build and the runtime does not start.",
                              FixLabel = "Enable",
                              Fix      = () => PurrRenderFeatures.Current.frameGeneration = true });

            // 2. HDR output: URP composites the UI itself, so UI protection does not work (the UI gets interpolated)
            if (urp != null && PlayerSettings.allowHDRDisplaySupport)
                issues.Add(new Issue { Severity = Severity.Warning,
                                       Message  = "Player Settings > Allow HDR Display Output is enabled: with HDR output the UI is included in FSR interpolation." });

            // 3. Direct3D 12 must be first in the Windows graphics API list
            const BuildTarget win = BuildTarget.StandaloneWindows64;
            bool autoApi         = PlayerSettings.GetUseDefaultGraphicsAPIs(win);
            GraphicsDeviceType[] apis = PlayerSettings.GetGraphicsAPIs(win);
            if (!autoApi && apis.Length > 0 && apis[0] == GraphicsDeviceType.Direct3D12)
            {
                issues.Add(new Issue { Severity = Severity.Ok, Message = "Windows: Direct3D 12 is first in Graphics APIs" });
            }
            else
            {
                issues.Add(new Issue
                {
                    Severity = Severity.Error,
                    Message  = autoApi
                        ? "Windows: Graphics APIs are selected automatically. The game may start on D3D11, which has no FSR FG."
                        : "Windows: the first entry in Graphics APIs is " + (apis.Length > 0 ? apis[0].ToString() : "nothing") +
                          ", but Direct3D12 is required.",
                    FixLabel = "Move D3D12 to the top",
                    Fix = () =>
                    {
                        var list = PlayerSettings.GetGraphicsAPIs(win).Where(a => a != GraphicsDeviceType.Direct3D12).ToList();
                        list.Insert(0, GraphicsDeviceType.Direct3D12);
                        PlayerSettings.SetUseDefaultGraphicsAPIs(win, false);
                        PlayerSettings.SetGraphicsAPIs(win, list.ToArray());
                    },
                });
            }

            // 4. Plugin DLLs in the package and their import settings (Windows x64 only, not the Editor)
            foreach (string file in s_pluginFiles)
            {
                string path     = PluginFolder + file;
                var    importer = AssetImporter.GetAtPath(path) as PluginImporter;
                if (importer == null)
                {
                    issues.Add(new Issue { Severity = Severity.Error,
                                           Message  = file + " is missing from the package. Build the DLLs and run scripts/deploy_unity.ps1 " +
                                                      "(or install the package from a prebuilt .tgz)." });
                    continue;
                }
                bool win64  = importer.GetCompatibleWithPlatform(win);
                bool editor = importer.GetCompatibleWithEditor();
                if (!win64 || editor)
                    issues.Add(new Issue
                    {
                        Severity = Severity.Error,
                        Message  = file + ": import settings must be \"Windows x64 only, no Editor\" " +
                                   "(in the Editor the DLL would hook the swapchains of its windows).",
                        FixLabel = "Fix",
                        Fix = () =>
                        {
                            importer.SetCompatibleWithAnyPlatform(false);
                            importer.SetCompatibleWithEditor(false);
                            importer.SetCompatibleWithPlatform(win, true);
                            importer.SaveAndReimport();
                        },
                    });
            }
            if (issues.All(i => !i.Message.Contains(".dll")))
                issues.Add(new Issue { Severity = Severity.Ok, Message = "FrameGenPlugin.dll and the AMD FSR DLLs are present, import: Windows x64 only" });

            // 5. Active build target is Windows
            if (EditorUserBuildSettings.activeBuildTarget != win)
                issues.Add(new Issue { Severity = Severity.Info,
                                       Message  = "The current build target is " + EditorUserBuildSettings.activeBuildTarget +
                                                  ". Frame generation only works in a Windows x64 build." });

            // 6. Package settings
            issues.Add(Resources.Load<FrameGenSettings>(FrameGenSettings.ResourceName) != null
                ? new Issue { Severity = Severity.Ok, Message = "FrameGenSettings asset found" }
                : new Issue { Severity = Severity.Info, Message = "No settings asset; defaults apply (Balanced, Reflex/Anti-Lag On, auto start)." });
            return issues;
        }
    }

    // Before a Windows x64 build: the same checks, logged to the console. The build is not stopped; that is the developer's call.
    sealed class FrameGenBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.StandaloneWindows64)
                return;
            foreach (var issue in FrameGenProjectValidator.Validate())
            {
                if (issue.Severity == FrameGenProjectValidator.Severity.Error)
                    Debug.LogWarning("[FrameGen] " + issue.Message);
            }
        }
    }
}

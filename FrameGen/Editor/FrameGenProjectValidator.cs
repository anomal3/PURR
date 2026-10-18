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
    // Проверка проекта на то, без чего генерация кадров не заработает. Показывается на странице
    // Project Settings → Frame Generation и пишется в консоль перед сборкой под Windows x64 (сборку не останавливает).
    public static class FrameGenProjectValidator
    {
        public enum Severity { Ok, Info, Warning, Error }

        public sealed class Issue
        {
            public Severity Severity;
            public string   Message;
            public string   FixLabel;  // null — исправлять вручную
            public Action   Fix;
        }

        const string PluginFolder = "Packages/com.unity.render-pipelines.universal/FrameGen/Runtime/Plugins/x86_64/";
        static readonly string[] s_pluginFiles =
            { "FrameGenPlugin.dll", "amd_fidelityfx_loader_dx12.dll", "amd_fidelityfx_framegeneration_dx12.dll" };

        public static List<Issue> Validate()
        {
            var issues = new List<Issue>();

            // 1. URP (PURR): входы для FSR (глубина, векторы движения, HUD-less) собираются из URP; векторы движения
            //    и текстуру глубины проход сбора входов запрашивает сам (ConfigureInput)
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null)
                issues.Add(new Issue { Severity = Severity.Error, Message = "Активный Render Pipeline — не URP (PURR). FrameGen в PURR собирает входы из URP." });
            else
                issues.Add(new Issue { Severity = Severity.Ok, Message = "URP (PURR) активен: " + urp.name });

            // PURR: переключатель проекта (без него DLL не попадают в сборку и рантайм не поднимается)
            issues.Add(PurrRenderFeatures.Current.frameGeneration
                ? new Issue { Severity = Severity.Ok, Message = "PURR: Frame Generation включена (Project Settings → Graphics → URP → PURR)" }
                : new Issue { Severity = Severity.Error,
                              Message  = "PURR: Frame Generation выключена — DLL плагина не попадают в сборку, рантайм не запускается.",
                              FixLabel = "Включить",
                              Fix      = () => PurrRenderFeatures.Current.frameGeneration = true });

            // 2. HDR-вывод: при нём URP композитит UI сам — защита UI не работает (UI интерполируется)
            if (urp != null && PlayerSettings.allowHDRDisplaySupport)
                issues.Add(new Issue { Severity = Severity.Warning,
                                       Message  = "Player Settings → Allow HDR Display Output включён: при HDR-выводе UI попадает в интерполяцию FSR." });

            // 3. Direct3D 12 — первым в списке графических API Windows
            const BuildTarget win = BuildTarget.StandaloneWindows64;
            bool autoApi         = PlayerSettings.GetUseDefaultGraphicsAPIs(win);
            GraphicsDeviceType[] apis = PlayerSettings.GetGraphicsAPIs(win);
            if (!autoApi && apis.Length > 0 && apis[0] == GraphicsDeviceType.Direct3D12)
            {
                issues.Add(new Issue { Severity = Severity.Ok, Message = "Windows: Direct3D 12 первым в Graphics APIs" });
            }
            else
            {
                issues.Add(new Issue
                {
                    Severity = Severity.Error,
                    Message  = autoApi
                        ? "Windows: Graphics APIs выбираются автоматически — игра может запуститься на D3D11, где FSR FG нет."
                        : "Windows: первым в Graphics APIs стоит " + (apis.Length > 0 ? apis[0].ToString() : "ничего") +
                          ", а нужен Direct3D12.",
                    FixLabel = "Поставить D3D12 первым",
                    Fix = () =>
                    {
                        var list = PlayerSettings.GetGraphicsAPIs(win).Where(a => a != GraphicsDeviceType.Direct3D12).ToList();
                        list.Insert(0, GraphicsDeviceType.Direct3D12);
                        PlayerSettings.SetUseDefaultGraphicsAPIs(win, false);
                        PlayerSettings.SetGraphicsAPIs(win, list.ToArray());
                    },
                });
            }

            // 4. DLL плагина в пакете и их настройки импорта (только Windows x64, не редактор)
            foreach (string file in s_pluginFiles)
            {
                string path     = PluginFolder + file;
                var    importer = AssetImporter.GetAtPath(path) as PluginImporter;
                if (importer == null)
                {
                    issues.Add(new Issue { Severity = Severity.Error,
                                           Message  = "Нет " + file + " в пакете. Соберите DLL и выполните scripts/deploy_unity.ps1 " +
                                                      "(или установите пакет из готового .tgz)." });
                    continue;
                }
                bool win64  = importer.GetCompatibleWithPlatform(win);
                bool editor = importer.GetCompatibleWithEditor();
                if (!win64 || editor)
                    issues.Add(new Issue
                    {
                        Severity = Severity.Error,
                        Message  = file + ": настройки импорта должны быть «только Windows x64, без редактора» " +
                                   "(в редакторе DLL перехватила бы swapchain его окон).",
                        FixLabel = "Исправить",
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
                issues.Add(new Issue { Severity = Severity.Ok, Message = "FrameGenPlugin.dll и DLL AMD FSR на месте, импорт: только Windows x64" });

            // 5. Сцена сборки под Windows
            if (EditorUserBuildSettings.activeBuildTarget != win)
                issues.Add(new Issue { Severity = Severity.Info,
                                       Message  = "Текущая платформа сборки — " + EditorUserBuildSettings.activeBuildTarget +
                                                  ". Генерация кадров работает только в сборке Windows x64." });

            // 6. Настройки пакета
            issues.Add(Resources.Load<FrameGenSettings>(FrameGenSettings.ResourceName) != null
                ? new Issue { Severity = Severity.Ok, Message = "Ассет настроек FrameGenSettings найден" }
                : new Issue { Severity = Severity.Info, Message = "Ассета настроек нет — действуют значения по умолчанию (Balanced, Reflex/Anti-Lag On, автозапуск)." });
            return issues;
        }
    }

    // Перед сборкой под Windows x64: те же проверки в консоль. Сборку не останавливаем — решает разработчик.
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

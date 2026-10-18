using UnityEngine;
using UnityEngine.Scripting;

namespace FrameGen
{
    // Запуск рантайма: объект "FrameGen" (DontDestroyOnLoad) со сбором входов URP, ровным выводом и снижением
    // задержки. По умолчанию — сам после загрузки первой сцены (Project Settings → Frame Generation → Auto Initialize),
    // иначе FrameGeneration.Initialize(). Отладочный UI сам не создаётся — только FrameGenDebugUI / настройки / ключи.
    internal static class FrameGenBootstrap
    {
        static GameObject s_root;

        internal static GameObject Root => s_root;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        [Preserve]
        static void AutoInitialize()
        {
            // PURR: only where the project switched frame generation on (PurrRenderFeatures: Frame Generation)
            if (FrameGenSettings.Instance.autoInitialize && UnityEngine.Rendering.Universal.PurrRenderFeatures.Current.frameGeneration)
                EnsureRuntime();
        }

        internal static void EnsureRuntime()
        {
            if (s_root != null)
                return;
            var existing = Object.FindAnyObjectByType<FrameGenCapture>();
            if (existing != null)
            {
                s_root = existing.gameObject;  // игра добавила FrameGenCapture сама
                return;
            }

            s_root = new GameObject("FrameGen");
            Object.DontDestroyOnLoad(s_root);
            FrameGeneration.EnsureLoaded();
            s_root.AddComponent<FrameGenCapture>();

            // Отладочный UI: из настроек проекта или ключами -fg-overlay / -fg-menu (для QA-сборок)
            FrameGenSettings settings = FrameGenSettings.Instance;
            if (settings.showOverlayOnStart || FrameGenSettings.HasArg("-fg-overlay"))
                FrameGenDebugUI.OverlayVisible = true;
            if (settings.enableDebugMenu || FrameGenSettings.HasArg("-fg-menu"))
                FrameGenDebugUI.MenuEnabled = true;

            // Диагностика и A/B-замер — только по ключам командной строки
            if (FrameGenDiagnostics.Requested(out _, out _))
                AddChild<FrameGenDiagnostics>("Diagnostics");
            if (FrameGenABTest.ParsePeriod() > 0f)
            {
                AddChild<FrameGenABTest>("ABTest");
                FrameGenDebugUI.OverlayVisible = true;  // замер удобно видеть глазами
            }
        }

        internal static T AddChild<T>(string name) where T : Component
        {
            EnsureRuntime();
            var go = new GameObject(name);
            go.transform.SetParent(s_root.transform, false);
            return go.AddComponent<T>();
        }
    }

    // Отладочный UI пакета. Сам не появляется: включается кодом игры (например, из консоли разработчика или
    // скрытой настройки), в Project Settings или ключами -fg-overlay / -fg-menu.
    //   FrameGenDebugUI.OverlayVisible = true;   // оверлей: fps игры и на экране, состояние FSR, задержка, пейсинг
    //   FrameGenDebugUI.MenuEnabled    = true;   // тестовое меню: F10 — пресеты и отладка FSR, F8 — оверлей
    // Если в Project Settings включено «Debug UI In Development Builds Only», в релизной сборке вызовы игнорируются.
    public static class FrameGenDebugUI
    {
        public static bool OverlayVisible
        {
            get => FrameGenOverlay.Instance != null && FrameGenOverlay.Instance.Visible;
            set
            {
                if (value && !FrameGenSettings.DebugUiAllowed)
                    return;
                if (FrameGenOverlay.Instance == null)
                {
                    if (!value)
                        return;
                    FrameGenBootstrap.AddChild<FrameGenOverlay>("Overlay");
                }
                FrameGenOverlay.Instance.Visible = value;
            }
        }

        public static bool MenuEnabled
        {
            get => FrameGenMenu.Instance != null && FrameGenMenu.Instance.enabled;
            set
            {
                if (value && !FrameGenSettings.DebugUiAllowed)
                    return;
                if (FrameGenMenu.Instance == null)
                {
                    if (!value)
                        return;
                    FrameGenBootstrap.AddChild<FrameGenMenu>("Menu");
                }
                FrameGenMenu.Instance.SetEnabled(value);
            }
        }
    }
}

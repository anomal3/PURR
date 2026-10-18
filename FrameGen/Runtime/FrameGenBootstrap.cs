using UnityEngine;
using UnityEngine.Scripting;

namespace FrameGen
{
    // Runtime startup: a "FrameGen" object (DontDestroyOnLoad) with URP input capture, even pacing and latency
    // reduction. By default it starts itself after the first scene loads (Project Settings > Frame Generation > Auto Initialize),
    // otherwise call FrameGeneration.Initialize(). The debug UI is never created on its own: only via FrameGenDebugUI / settings / command-line arguments.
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
                s_root = existing.gameObject;  // the game added FrameGenCapture itself
                return;
            }

            s_root = new GameObject("FrameGen");
            Object.DontDestroyOnLoad(s_root);
            FrameGeneration.EnsureLoaded();
            s_root.AddComponent<FrameGenCapture>();

            // Debug UI: from the project settings or the -fg-overlay / -fg-menu arguments (for QA builds)
            FrameGenSettings settings = FrameGenSettings.Instance;
            if (settings.showOverlayOnStart || FrameGenSettings.HasArg("-fg-overlay"))
                FrameGenDebugUI.OverlayVisible = true;
            if (settings.enableDebugMenu || FrameGenSettings.HasArg("-fg-menu"))
                FrameGenDebugUI.MenuEnabled = true;

            // Diagnostics and A/B measurement: command-line arguments only
            if (FrameGenDiagnostics.Requested(out _, out _))
                AddChild<FrameGenDiagnostics>("Diagnostics");
            if (FrameGenABTest.ParsePeriod() > 0f)
            {
                AddChild<FrameGenABTest>("ABTest");
                FrameGenDebugUI.OverlayVisible = true;  // handy to watch the measurement on screen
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

    // The package's debug UI. It never appears on its own: it is enabled from game code (for example from a developer
    // console or a hidden setting), in Project Settings, or with the -fg-overlay / -fg-menu arguments.
    //   FrameGenDebugUI.OverlayVisible = true;   // overlay: game and display fps, FSR state, latency, pacing
    //   FrameGenDebugUI.MenuEnabled    = true;   // test menu: F10 for presets and FSR debugging, F8 for the overlay
    // If "Debug UI In Development Builds Only" is enabled in Project Settings, these calls are ignored in release builds.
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

using UnityEngine;

namespace FrameGen
{
    // When the -fg-* command-line arguments are allowed (preset, debugging, diagnostics)
    public enum FrameGenCommandLine
    {
        Always,                  // handy for QA and enthusiast players
        DevelopmentBuildsOnly,   // Development Builds only (and the Editor)
        Never,
    }

    // Project settings: Project Settings > Frame Generation (FSR 3.1). Stored in the
    // Resources/FrameGenSettings.asset asset (created by the settings page). Without the asset, defaults apply.
    // The player's choice (preset, latency reduction) is stored separately in PlayerPrefs; these values are only the initial ones.
    public sealed class FrameGenSettings : ScriptableObject
    {
        public const string ResourceName = "FrameGenSettings";

        [Tooltip("Start frame generation automatically after the first scene loads. Disable this if the game " +
                 "calls FrameGeneration.Initialize() itself (for example after a settings screen, or only in specific scenes).")]
        public bool autoInitialize = true;

        [Tooltip("Preset used until the player chooses one.")]
        public FrameGenPreset defaultPreset = FrameGenPreset.Balanced;

        [Tooltip("NVIDIA Reflex / AMD Anti-Lag 2 until the player chooses. Useful even without frame generation.")]
        public FrameGenLowLatency defaultLowLatency = FrameGenLowLatency.On;

        [Tooltip("Save the player's choice to PlayerPrefs. Disable this if the game stores settings itself; in that case " +
                 "apply them at startup by calling FrameGeneration.SetPreset(..., save: false).")]
        public bool savePlayerChoice = true;

        [Tooltip("Prefix for PlayerPrefs keys.")]
        public string playerPrefsPrefix = "FrameGen.";

        [Tooltip("Show the debug overlay (fps, FSR state, latency) right at startup. " +
                 "Usually off: the overlay is enabled by calling FrameGenDebugUI.OverlayVisible = true.")]
        public bool showOverlayOnStart;

        [Tooltip("F10 test menu (presets, FSR debugging) and F8 for the overlay. For QA; the game has its own settings menu.")]
        public bool enableDebugMenu;

        [Tooltip("Overlay and menu in Development Builds only (in release builds FrameGenDebugUI calls are ignored).")]
        public bool debugUiInDevelopmentBuildsOnly;

        [Tooltip("Command-line arguments -fg-preset, -fg-overlay, -fg-debug, -fg-abtest ...")]
        public FrameGenCommandLine commandLine = FrameGenCommandLine.Always;

        static FrameGenSettings s_instance;

        public static FrameGenSettings Instance
        {
            get
            {
                if (s_instance == null)
                {
                    s_instance = Resources.Load<FrameGenSettings>(ResourceName);
                    if (s_instance == null)
                        s_instance = CreateInstance<FrameGenSettings>();  // default values
                }
                return s_instance;
            }
        }

        internal static bool CommandLineAllowed
        {
            get
            {
                switch (Instance.commandLine)
                {
                    case FrameGenCommandLine.Never:                 return false;
                    case FrameGenCommandLine.DevelopmentBuildsOnly: return Debug.isDebugBuild;
                    default:                                        return true;
                }
            }
        }

        internal static bool DebugUiAllowed => !Instance.debugUiInDevelopmentBuildsOnly || Debug.isDebugBuild;

        // Command-line arguments, respecting the commandLine setting (empty array if arguments are not allowed)
        internal static string[] CommandLineArgs() =>
            CommandLineAllowed ? System.Environment.GetCommandLineArgs() : System.Array.Empty<string>();

        internal static bool HasArg(string name)
        {
            foreach (string a in CommandLineArgs())
                if (a.Equals(name, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}

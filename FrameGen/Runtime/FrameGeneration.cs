using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FrameGen
{
    // Public frame generation API for game code (settings menus, cutscenes, teleports).
    //
    //   FrameGeneration.SetPreset(FrameGenPreset.Balanced);     // from the graphics menu; saved to PlayerPrefs
    //   FrameGeneration.SetLowLatency(FrameGenLowLatency.On);   // NVIDIA Reflex / AMD Anti-Lag 2 (separate from the preset)
    //   FrameGeneration.SetCustomProfile(profile);              // "Custom": individual parameters
    //   FrameGeneration.ResetHistory();                         // camera cut: teleport, camera switch, cutscene
    //   FrameGenStatus s = FrameGeneration.GetStatus();         // for greyed-out menu items and the fps indicator
    //   FrameGeneration.Changed += OnFrameGenChanged;           // any settings change (to refresh the UI)
    //
    // By default everything starts by itself after the first scene loads (Project Settings > Frame Generation >
    // Auto Initialize). Otherwise call FrameGeneration.Initialize() when needed.
    // Only works in a Windows x64 player on D3D12; in the Editor all calls are safe and do nothing.
    public static class FrameGeneration
    {
        static FrameGenPreset     s_preset = FrameGenPreset.Balanced;
        static FrameGenProfile    s_custom = FrameGenProfile.ForPreset(FrameGenPreset.Balanced);
        static FrameGenDebug      s_debug;
        static FrameGenLowLatency s_latency = FrameGenLowLatency.On;
        static bool               s_loaded;
        static bool               s_resetRequested;

        static string PrefsPreset  => FrameGenSettings.Instance.playerPrefsPrefix + "Preset";
        static string PrefsCustom  => FrameGenSettings.Instance.playerPrefsPrefix + "Custom";
        static string PrefsLatency => FrameGenSettings.Instance.playerPrefsPrefix + "LowLatency";

        // Any settings change (preset, profile, latency, debug): refresh the game UI
        public static event Action Changed;

        // --- Startup -----------------------------------------------------------------------------

        // Starts input capture, even pacing and latency reduction (the "FrameGen" object, DontDestroyOnLoad).
        // Only needed if Auto Initialize is disabled in the project settings. Calling it again is safe.
        public static void Initialize() => FrameGenBootstrap.EnsureRuntime();

        public static bool IsInitialized => FrameGenCapture.Instance != null;

        // --- Player settings ---------------------------------------------------------------------

        public static FrameGenPreset Preset { get { EnsureLoaded(); return s_preset; } }

        // Effective parameters (user-defined for Custom, otherwise from the preset table)
        public static FrameGenProfile Profile
        {
            get
            {
                EnsureLoaded();
                return s_preset == FrameGenPreset.Custom ? s_custom : FrameGenProfile.ForPreset(s_preset);
            }
        }

        public static FrameGenProfile CustomProfile { get { EnsureLoaded(); return s_custom; } }

        // save: false means do not write to PlayerPrefs (the game stores settings itself, or a temporary change such as in a cutscene)
        public static void SetPreset(FrameGenPreset preset, bool save = true)
        {
            EnsureLoaded();
            s_preset = preset;
            if (save)
                Save();
            Apply();
        }

        // Changes the custom profile and switches to the Custom preset
        public static void SetCustomProfile(FrameGenProfile profile, bool save = true)
        {
            EnsureLoaded();
            s_custom = profile;
            s_preset = FrameGenPreset.Custom;
            if (save)
                Save();
            Apply();
        }

        // Latency reduction: NVIDIA Reflex or AMD Anti-Lag 2, depending on the GPU (see LatencyTech). On GPUs without them
        // the setting is stored but does nothing.
        public static FrameGenLowLatency LowLatency
        {
            get { EnsureLoaded(); return s_latency; }
            set => SetLowLatency(value);
        }

        public static void SetLowLatency(FrameGenLowLatency mode, bool save = true)
        {
            EnsureLoaded();
            s_latency = mode;
            if (save && FrameGenSettings.Instance.savePlayerChoice)
            {
                PlayerPrefs.SetInt(PrefsLatency, (int)mode);
                PlayerPrefs.Save();
            }
            Apply();
        }

        // FSR starts the next frame without history (otherwise an abrupt view change produces a smeared frame)
        public static void ResetHistory() => s_resetRequested = true;

        // FSR debugging (tear lines, debug view, generated frames only); not saved
        public static FrameGenDebug DebugFlags
        {
            get => s_debug;
            set { s_debug = value; Apply(); }
        }

        // --- State -------------------------------------------------------------------------------

        // Frame generation is possible: the DLL is loaded and Unity's swapchain has been replaced by the FSR proxy
        public static bool IsAvailable =>
            FrameGenNative.TryGetStats(out var s) && s.swapChainWrapped != 0;

        // FSR actually generated frames on the last frame (taking auto-disable at a low base rate into account)
        public static bool IsGenerating =>
            FrameGenNative.TryGetStats(out var s) && s.generating != 0;

        // Which latency reduction technology this GPU uses
        public static FrameGenLatencyTech LatencyTech =>
            FrameGenNative.TryGetStats(out var s) ? (FrameGenLatencyTech)s.lowLatencyTech : FrameGenLatencyTech.None;

        public static string LatencyTechName(FrameGenLatencyTech tech) => FrameGenOptions.LowLatencyFeatureName(tech);

        // Even pacing: the current base frame rate cap (0 = none) and a description for the UI
        public static float  PacingLevelFps    => FrameGenPacing.LevelFps;
        public static string PacingDescription => FrameGenPacing.Describe();

        public static FrameGenStatus GetStatus()
        {
            var st = new FrameGenStatus { UnavailableReason = UnavailableReason(out var s) };
            st.Available         = st.UnavailableReason == FrameGenUnavailableReason.None;
            st.GameFps           = FrameGenCapture.Instance != null ? FrameGenCapture.Instance.GameFps : 0f;
            st.PacingLevelFps    = FrameGenPacing.LevelFps;
            st.PacingDescription = FrameGenPacing.Describe();
            if (s.structSize == 0)
                return st;
            st.Generating    = s.generating != 0;
            st.AutoDisabled  = s.autoDisabled != 0;
            st.UiProtected   = s.hudLessActive != 0;
            st.DisplayFps    = s.presentedFps;
            st.RenderSize    = new Vector2Int((int)s.renderWidth, (int)s.renderHeight);
            st.DisplaySize   = new Vector2Int((int)s.displayWidth, (int)s.displayHeight);
            st.FsrVersion    = s.fgVersion;
            st.LatencyTech   = (FrameGenLatencyTech)s.lowLatencyTech;
            st.LatencyActive = s.reflexActive != 0 || s.antiLagActive != 0;
            st.LatencyMs     = s.latencyFrames > 0 ? s.latencyMs : 0f;
            return st;
        }

        static FrameGenUnavailableReason UnavailableReason(out FrameGenNative.Stats stats)
        {
            stats = default;
            if (Application.isEditor)
                return FrameGenUnavailableReason.Editor;
            if (Application.platform != RuntimePlatform.WindowsPlayer || IntPtr.Size != 8)
                return FrameGenUnavailableReason.UnsupportedPlatform;
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D12)
                return FrameGenUnavailableReason.NotDirect3D12;
            if (!FrameGenNative.TryGetStats(out stats))
                return FrameGenUnavailableReason.PluginNotLoaded;
            return stats.swapChainWrapped != 0 ? FrameGenUnavailableReason.None
                                               : FrameGenUnavailableReason.SwapChainNotIntercepted;
        }

        // --- Internal ----------------------------------------------------------------------------

        // A/B test: not saved
        internal static void SetLowLatencyForTest(FrameGenLowLatency value) => SetLowLatency(value, save: false);

        internal static bool ConsumeResetRequest()
        {
            bool r = s_resetRequested;
            s_resetRequested = false;
            return r;
        }

        internal static void EnsureLoaded()
        {
            if (s_loaded)
                return;
            s_loaded = true;
            FrameGenSettings settings = FrameGenSettings.Instance;
            s_preset  = settings.defaultPreset;
            s_latency = settings.defaultLowLatency;
            if (settings.savePlayerChoice)
            {
                s_preset = (FrameGenPreset)PlayerPrefs.GetInt(PrefsPreset, (int)settings.defaultPreset);
                if (!Enum.IsDefined(typeof(FrameGenPreset), s_preset))
                    s_preset = settings.defaultPreset;
                string json = PlayerPrefs.GetString(PrefsCustom, string.Empty);
                if (!string.IsNullOrEmpty(json))
                {
                    try { s_custom = JsonUtility.FromJson<FrameGenProfile>(json); }
                    catch (ArgumentException) { s_custom = FrameGenProfile.ForPreset(FrameGenPreset.Balanced); }
                }
                s_latency = (FrameGenLowLatency)PlayerPrefs.GetInt(PrefsLatency, (int)settings.defaultLowLatency);
                if (!Enum.IsDefined(typeof(FrameGenLowLatency), s_latency))
                    s_latency = settings.defaultLowLatency;
            }
            ApplyCommandLine();
        }

        // Command-line overrides (not saved; allowed in Project Settings > Command Line):
        //   -fg-preset Off|Quality|Balanced|Performance|Custom   -fg-ui on|off   -fg-async on|off
        //   -fg-pacing none|half|even   -fg-blur keep|half|off   -fg-min <fps>   -fg-latency off|on|boost (= -fg-reflex)
        //   -fg-debug TearLines,DebugView,OnlyGenerated
        static void ApplyCommandLine()
        {
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i)
            {
                string key = args[i].ToLowerInvariant(), value = args[i + 1];
                if (key == "-fg-preset" && Enum.TryParse(value, true, out FrameGenPreset preset))
                {
                    s_preset = preset;
                }
                else if (key == "-fg-ui" || key == "-fg-async" || key == "-fg-pacing" || key == "-fg-blur" || key == "-fg-min")
                {
                    // Overriding a single parameter turns it into Custom based on the selected preset
                    FrameGenProfile p = s_preset == FrameGenPreset.Custom ? s_custom : FrameGenProfile.ForPreset(s_preset);
                    bool   on = value.Equals("on", StringComparison.OrdinalIgnoreCase) || value == "1";
                    string v  = value.ToLowerInvariant();
                    if (key == "-fg-ui")
                        p.uiProtection = on;
                    else if (key == "-fg-async")
                        p.asyncCompute = on;
                    else if (key == "-fg-pacing")
                        p.baseRateCap = v == "even" ? FrameGenBaseRateCap.EvenPacing
                                      : v == "half" ? FrameGenBaseRateCap.HalfRefreshRate : FrameGenBaseRateCap.None;
                    else if (key == "-fg-blur")
                        p.motionBlur = v == "off" ? FrameGenMotionBlur.Off
                                     : v == "half" ? FrameGenMotionBlur.Half : FrameGenMotionBlur.Keep;
                    else if (float.TryParse(value, System.Globalization.NumberStyles.Float,
                                            System.Globalization.CultureInfo.InvariantCulture, out float min))
                        p.minBaseFps = min;
                    s_custom = p;
                    s_preset = FrameGenPreset.Custom;
                }
                else if ((key == "-fg-latency" || key == "-fg-reflex") &&
                         Enum.TryParse(value, true, out FrameGenLowLatency latency))
                {
                    s_latency = latency;
                }
                else if (key == "-fg-debug" && Enum.TryParse(value, true, out FrameGenDebug debug))
                {
                    s_debug = debug;
                }
            }
        }

        static void Save()
        {
            if (!FrameGenSettings.Instance.savePlayerChoice)
                return;
            PlayerPrefs.SetInt(PrefsPreset, (int)s_preset);
            PlayerPrefs.SetString(PrefsCustom, JsonUtility.ToJson(s_custom));
            PlayerPrefs.Save();
        }

        // Settings changed: pass them to the DLL and select the even pacing level again
        internal static void Apply()
        {
            EnsureLoaded();
            FrameGenPacing.Restart();
            PushNative();
            Changed?.Invoke();
        }

        // Profile + even pacing controller decisions (proxy v-sync, driver limit) -> DLL
        internal static void PushNative()
        {
            if (!FrameGenNative.Available)
                return;
            FrameGenProfile p = Profile;
            var s = new FrameGenNative.Settings
            {
                structSize           = (uint)Marshal.SizeOf<FrameGenNative.Settings>(),
                enabled              = p.enabled ? 1 : 0,
                allowAsyncWorkloads  = p.asyncCompute ? 1 : 0,
                debugFlags           = (uint)(s_debug & ~FrameGenDebug.OnlyGenerated),
                onlyPresentGenerated = (s_debug & FrameGenDebug.OnlyGenerated) != 0 ? 1 : 0,
                minBaseFps           = FrameGenPacing.EffectiveMinBaseFps(p.minBaseFps),
                presentSyncInterval  = FrameGenPacing.PresentSyncInterval,
                lowLatencyMode       = (int)s_latency,
                frameLimitFps        = FrameGenPacing.DriverLimitFps,
            };
            FrameGenNative.FgpSetSettings(ref s);
        }
    }
}

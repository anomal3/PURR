using UnityEngine;

namespace FrameGen
{
    // Even frame pacing for frame generation on a monitor without VRR (FrameGenBaseRateCap.EvenPacing / HalfRefreshRate).
    //
    // With v-sync every frame stays on screen for a whole number of monitor refreshes. If the base rate is 55 fps, FSR outputs
    // 110 frames/s, and the monitor runs at 180 Hz: 110 does not divide 180, so frames stay for 1 or 2 vblanks and motion judders
    // even though there are plenty of frames. Pacing is even when output = refresh / k, i.e. base = refresh / (2k):
    //   180 Hz: base 90 -> 180, 45 -> 90, 30 -> 60;  144 Hz: 72 -> 144, 36 -> 72;  120 Hz: 60 -> 120, 30 -> 60.
    // The controller measures which base rate the game sustains WITH generation (2.5 s uncapped), takes the highest level
    // with 3% headroom, drops one level if the game can no longer sustain it, and every 30 s (or after a scene/settings
    // change) tries a higher level. A level that would take more than 15% of the game's own frames is not used: the base stays
    // uncapped. Generated frames are guessed from real ones, and at 89 -> 45 real fps the guess is wrong over twice the
    // motion (blocks around everything that moves) and the controls lag twice as much - worse than an uneven vblank at 180 Hz.
    //
    // How the base rate is capped:
    //   - with Reflex or Anti-Lag 2: the driver limiter (NvAPI_D3D_SetSleepMode.minimumIntervalUs /
    //     AntiLag2DX12::Update maxFPS), sleeping at the start of the frame for the lowest latency; Unity's v-sync is left alone
    //     (the proxy presents on vblank anyway);
    //   - otherwise: QualitySettings.vSyncCount = 0 + Application.targetFrameRate, and the DLL forces presenting
    //     through the proxy with syncInterval 1 (without it the image tears). The game's values are restored.
    internal static class FrameGenPacing
    {
        enum Phase { Idle, Measuring, Locked }

        const float MeasureWarmUp   = 1.0f;   // FSR must generate this long in a row before measuring starts: creating
                                              // the FG context and compiling its shaders cause a ~0.5 s base rate dip
        const float MaxFrameTime    = 0.1f;   // longer frames (loading, alt-tab) are excluded from the measurement
        const float MeasureDuration = 2.5f;
        const float Headroom        = 0.97f;  // level <= measured base * 0.97
        const float MinKeptBase     = 0.85f;  // level >= 85% of that, otherwise no cap at all
        const float DropRatio       = 0.93f;  // base below level * 0.93 ...
        const int   DropWindows     = 3;      // ... for three 0.5 s windows in a row drops a level
        const float ProbeInterval   = 30f;
        const float MinLevel        = 20f;

        static Phase s_phase;
        static float s_phaseStart;
        static int   s_measureFrames;
        static float s_measureTime;
        static float s_measuredBase;
        static float s_level;        // current base rate cap, 0 = none
        static int   s_divider;      // k: output = refresh / k
        static float s_windowStart;
        static int   s_windowFrames;
        static int   s_lowWindows;
        static float s_nextProbe;
        static bool  s_fixed;        // HalfRefreshRate: the level is not auto-selected

        // What is currently applied
        static bool  s_unityCap;     // vSyncCount/targetFrameRate were changed by us
        static int   s_savedVSync;
        static int   s_savedTargetFrameRate;
        static bool  s_useDriver;    // Reflex / Anti-Lag 2 limiter
        static FrameGenLatencyTech s_tech;

        internal static float  LevelFps       => s_level;
        internal static float  MeasuredBase   => s_measuredBase;
        internal static bool   Measuring      => s_phase == Phase.Measuring;
        internal static bool   LimiterIsDriver => s_level > 0f && s_useDriver;
        internal static int    PresentSyncInterval => s_level > 0f && !s_useDriver ? 1 : 0;
        internal static float  DriverLimitFps => s_level > 0f && s_useDriver ? s_level : 0f;

        // Lower FG auto-disable threshold: if we hold the base rate at level L ourselves, base ≈ L does not mean "the game
        // cannot keep up". Otherwise a base of 44.9 with level 45 and threshold 45 would disable generation.
        internal static float EffectiveMinBaseFps(float minBaseFps) =>
            s_level > 0f && minBaseFps > 0f ? Mathf.Min(minBaseFps, s_level * 0.9f) : minBaseFps;

        internal static double RefreshRate()
        {
            double hz = Screen.currentResolution.refreshRateRatio.value;
            return hz >= 23.0 ? hz : 60.0;
        }

        internal static string Describe()
        {
            FrameGenProfile p = FrameGeneration.Profile;
            if (!p.enabled || p.baseRateCap == FrameGenBaseRateCap.None)
                return "off";
            if (s_phase == Phase.Measuring)
                return "measuring (uncapped)";
            if (s_level <= 0f)
                return "no even level close to the base " + s_measuredBase.ToString("0") + ", uncapped";
            return (s_fixed ? "half refresh " : "even ") + s_level.ToString("0.#") + " -> " + (s_level * 2f).ToString("0.#") +
                   " @" + RefreshRate().ToString("0") + " Hz, limiter " + (s_useDriver ? (s_tech == FrameGenLatencyTech.AntiLag2 ? "Anti-Lag 2" : "Reflex") : "Unity + vsync");
        }

        // Settings / scene / resolution changed: select the level again
        internal static void Restart()
        {
            if (s_phase != Phase.Idle)
                s_phase = Phase.Idle;
        }

        // Every frame (FrameGenCapture.Update)
        internal static void Tick()
        {
            FrameGenProfile p = FrameGeneration.Profile;
            bool haveStats    = FrameGenNative.TryGetStats(out var st);
            bool want         = p.enabled && p.baseRateCap != FrameGenBaseRateCap.None && haveStats &&
                                st.swapChainWrapped != 0 && st.autoDisabled == 0;
            if (!want)
            {
                if (s_phase != Phase.Idle || s_level > 0f)
                {
                    s_phase = Phase.Idle;
                    SetLevel(0f, 0);
                }
                return;
            }

            float  now     = Time.unscaledTime;
            double refresh = RefreshRate();
            if (p.baseRateCap == FrameGenBaseRateCap.HalfRefreshRate)
            {
                s_fixed = true;
                s_phase = Phase.Locked;
                if (Mathf.Abs(s_level - (float)(refresh * 0.5)) > 0.01f || s_useDriver != (st.lowLatencyTech != 0))
                    SetLevel((float)(refresh * 0.5), 1);
                return;
            }
            s_fixed = false;

            switch (s_phase)
            {
                case Phase.Idle:
                    SetLevel(0f, 0);
                    s_phase         = Phase.Measuring;
                    s_phaseStart    = now;
                    s_measureFrames = 0;
                    s_measureTime   = 0f;
                    break;

                case Phase.Measuring:
                    // Only measure the base rate WITH generation: while FSR is not generating (context being created, first frames
                    // after a scene load) the warm-up countdown restarts
                    if (st.generating == 0)
                        s_phaseStart = now;
                    if (now - s_phaseStart < MeasureWarmUp)
                        break;
                    if (Time.unscaledDeltaTime > MaxFrameTime)
                        break;
                    s_measureFrames++;
                    s_measureTime += Time.unscaledDeltaTime;
                    if (now - s_phaseStart < MeasureWarmUp + MeasureDuration)
                        break;
                    s_measuredBase = s_measureTime > 0f ? s_measureFrames / s_measureTime : 0f;
                    ChooseLevel(refresh, s_measuredBase * Headroom, p.minBaseFps);
                    s_phase        = Phase.Locked;
                    s_nextProbe    = now + ProbeInterval;
                    s_windowStart  = now;
                    s_windowFrames = 0;
                    s_lowWindows   = 0;
                    Debug.Log($"[FrameGen] pacing: base with FG {s_measuredBase:F1} fps @ {refresh:F1} Hz -> " + Describe());
                    break;

                case Phase.Locked:
                    s_windowFrames++;
                    if (now - s_windowStart >= 0.5f)
                    {
                        float fps      = s_windowFrames / (now - s_windowStart);
                        s_windowStart  = now;
                        s_windowFrames = 0;
                        s_lowWindows   = s_level > 0f && fps < s_level * DropRatio ? s_lowWindows + 1 : 0;
                        if (s_lowWindows >= DropWindows)
                        {
                            // The game can no longer sustain the level (heavy scene): drop one step, without re-measuring
                            s_lowWindows = 0;
                            float before = s_level;
                            ChooseLevel(refresh, fps * Headroom, p.minBaseFps);
                            s_nextProbe = now + ProbeInterval;
                            Debug.Log($"[FrameGen] pacing: base {fps:F1} < {before:F1}: " + Describe());
                        }
                    }
                    // Probe a higher level: remove the cap and measure again (if there is a higher level at all)
                    if (now >= s_nextProbe && (s_level <= 0f || s_divider > 1))
                        s_phase = Phase.Idle;
                    break;
            }

            // The driver limiter may have become available later (or gone away): switch the capping method
            if (s_level > 0f && s_useDriver != (st.lowLatencyTech != 0))
                SetLevel(s_level, s_divider);
        }

        // Highest level refresh / (2k) <= baseLimit; below the FG threshold (or 20 fps), or far below the base, no cap
        static void ChooseLevel(double refresh, float baseLimit, float minBaseFps)
        {
            float floor = Mathf.Max(MinLevel, minBaseFps > 0f ? minBaseFps * 0.9f : 0f);
            for (int k = 1; k <= 8; ++k)
            {
                float level = (float)(refresh / (2 * k));
                if (level < floor)
                    break;
                if (level <= baseLimit)
                {
                    if (level < baseLimit * MinKeptBase)
                        break;
                    SetLevel(level, k);
                    return;
                }
            }
            SetLevel(0f, 0);
        }

        static void SetLevel(float level, int divider)
        {
            bool haveStats = FrameGenNative.TryGetStats(out var st);
            bool driver    = haveStats && st.lowLatencyTech != 0;
            s_tech         = haveStats ? (FrameGenLatencyTech)st.lowLatencyTech : FrameGenLatencyTech.None;
            s_level     = level;
            s_divider   = divider;
            s_useDriver = driver;

            bool unityCap = level > 0f && !driver;
            if (unityCap)
            {
                if (!s_unityCap)
                {
                    s_savedVSync           = QualitySettings.vSyncCount;
                    s_savedTargetFrameRate = Application.targetFrameRate;
                    s_unityCap             = true;
                }
                // With vSyncCount > 0 Unity ignores targetFrameRate; v-sync is left to the proxy (syncInterval 1 in the DLL)
                QualitySettings.vSyncCount  = 0;
                Application.targetFrameRate = Mathf.RoundToInt(level);
            }
            else if (s_unityCap)
            {
                QualitySettings.vSyncCount  = s_savedVSync;
                Application.targetFrameRate = s_savedTargetFrameRate;
                s_unityCap                  = false;
            }
            FrameGeneration.PushNative();
        }
    }
}

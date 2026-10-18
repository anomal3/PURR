using System;

namespace FrameGen
{
    // Frame generation presets for the game's settings menu. FSR 3.1 FG has no "quality levels" like the upscaler:
    // a preset is a set of trade-offs between latency, UI cleanliness, GPU load and the acceptable base frame rate.
    public enum FrameGenPreset
    {
        Off,          // generation disabled (the proxy swapchain stays, overhead ~0)
        Quality,      // FG only at base ≥ 60, UI protected, no async compute, even pacing
        Balanced,     // FG at base ≥ 45, UI protected, generation on async compute, even pacing
        Performance,  // FG at base ≥ 30, maximum frames without a base rate cap (even only with VRR), async compute
        Custom,       // values set by the player/game (FrameGeneration.SetCustomProfile)
    }

    // Cap on the game's base frame rate while FG is enabled
    public enum FrameGenBaseRateCap
    {
        None,             // the game decides (targetFrameRate / vSync); with v-sync the output may be uneven
        HalfRefreshRate,  // base = half the monitor refresh rate => output = monitor refresh rate (needs performance headroom)
        EvenPacing,       // even pacing: base = refresh / (2k), the highest the game can sustain (180 Hz: 90/45/30),
                          // every frame stays on screen for the same number of vblanks. The level is selected automatically (FrameGenPacing)
    }

    // URP motion blur during generation: the blur is computed for the duration of a real frame, but on screen a frame lasts
    // half as long, so the "correct" blur length for x2 is half as long; in addition, blur makes it harder for FSR
    // to find motion and produces mush when the camera turns
    public enum FrameGenMotionBlur
    {
        Keep,  // as in the scene's Volume
        Half,  // intensity x0.5 (a global Volume with weight 0.5 and intensity = 0 on top of the scene)
        Off,   // disable while generating
    }

    // Latency reduction (not part of the FG preset: reducing latency is useful without generation too).
    // The DLL picks the technology by GPU: NVIDIA uses Reflex, AMD Radeon RX 5000+ uses Anti-Lag 2.
    public enum FrameGenLowLatency
    {
        Off,
        On,     // Reflex low latency mode / Anti-Lag 2
        Boost,  // Reflex: + maximum GPU clocks; Anti-Lag 2: same as On
    }

    public enum FrameGenLatencyTech
    {
        None,      // GPU without support (Intel, old driver, Editor)
        Reflex,    // NVIDIA Reflex (NVAPI)
        AntiLag2,  // AMD Anti-Lag 2 (Adrenalin driver 24.7.1+)
    }

    [Serializable]
    public struct FrameGenProfile
    {
        public bool  enabled;       // frame generation
        public bool  asyncCompute;  // generation on async compute (offloads the graphics queue; may be worse on weak GPUs)
        public bool  uiProtection;  // HUD-less: the UI is not interpolated (frame copy before uGUI), otherwise the UI smears
        public float minBaseFps;    // below this FG is disabled automatically (10% hysteresis); 0 = always on
        public FrameGenBaseRateCap baseRateCap;
        public FrameGenMotionBlur  motionBlur;

        public static FrameGenProfile ForPreset(FrameGenPreset preset)
        {
            switch (preset)
            {
                case FrameGenPreset.Quality:
                    return new FrameGenProfile { enabled = true, asyncCompute = false, uiProtection = true, minBaseFps = 60f,
                                                 baseRateCap = FrameGenBaseRateCap.EvenPacing, motionBlur = FrameGenMotionBlur.Half };
                case FrameGenPreset.Balanced:
                    return new FrameGenProfile { enabled = true, asyncCompute = true, uiProtection = true, minBaseFps = 45f,
                                                 baseRateCap = FrameGenBaseRateCap.EvenPacing, motionBlur = FrameGenMotionBlur.Half };
                case FrameGenPreset.Performance:
                    return new FrameGenProfile { enabled = true, asyncCompute = true, uiProtection = true, minBaseFps = 30f,
                                                 baseRateCap = FrameGenBaseRateCap.None, motionBlur = FrameGenMotionBlur.Half };
                default:
                    return new FrameGenProfile { enabled = false, asyncCompute = false, uiProtection = true, minBaseFps = 60f,
                                                 baseRateCap = FrameGenBaseRateCap.None };
            }
        }
    }

    // Debugging (not part of the presets): drawn by FSR itself
    [Flags]
    public enum FrameGenDebug
    {
        None          = 0,
        TearLines     = 1 << 0,  // bars at the edge show which frames are generated
        ResetIndicators = 1 << 1,
        DebugView     = 1 << 2,  // FSR debug view: vectors, depth, UI mask from HUD-less
        PacingLines   = 1 << 4,
        OnlyGenerated = 1 << 16, // present only generated frames (onlyPresentGenerated), for artefact analysis
    }
}

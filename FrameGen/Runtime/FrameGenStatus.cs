using UnityEngine;

namespace FrameGen
{
    // Why frame generation is unavailable (for a greyed-out menu item and a hint to the player)
    public enum FrameGenUnavailableReason
    {
        None,                    // available
        Editor,                  // does not work in the Editor, only in a built game
        UnsupportedPlatform,     // not Windows x64
        NotDirect3D12,           // the graphics API is not D3D12 (Player Settings > Graphics APIs: D3D12 first)
        PluginNotLoaded,         // FrameGenPlugin.dll not found or a different version
        SwapChainNotIntercepted, // the DLL is present, but Unity's swapchain was not intercepted (see FrameGenPlugin.log)
    }

    // State snapshot for the game UI: FrameGeneration.GetStatus(). Cheap, can be called every frame.
    public struct FrameGenStatus
    {
        public bool Available;
        public FrameGenUnavailableReason UnavailableReason;
        public bool Generating;          // FSR is generating frames right now
        public bool AutoDisabled;        // a preset with FG is selected, but the base rate is below the preset minimum, so generation is paused
        public bool UiProtected;         // the UI is not interpolated (HUD-less)
        public float GameFps;            // the game's real frames
        public float DisplayFps;         // frames on screen (real + generated); 0 = no data
        public Vector2Int RenderSize;    // render resolution (before upscaling)
        public Vector2Int DisplaySize;
        public string FsrVersion;        // FSR FG provider, for example "3.1.6"

        public FrameGenLatencyTech LatencyTech;  // which latency reduction technology this GPU uses
        public bool  LatencyActive;              // the driver confirmed it is enabled
        public float LatencyMs;                  // Reflex only: frame start -> end of GPU rendering; 0 = no data

        public float  PacingLevelFps;            // even pacing: base rate cap (0 = none)
        public string PacingDescription;
    }

    // Labels for the game's settings menu (in English, following AMD/NVIDIA naming guidelines; translate them in your
    // localisation system). Use the enum value names as localisation keys.
    public static class FrameGenOptions
    {
        // Presets for a dropdown (Custom, made of individual toggles, is not shown)
        public static readonly FrameGenPreset[] Presets =
            { FrameGenPreset.Off, FrameGenPreset.Quality, FrameGenPreset.Balanced, FrameGenPreset.Performance };

        public const string FeatureName = "AMD FSR 3 Frame Generation";

        public static string PresetName(FrameGenPreset preset)
        {
            switch (preset)
            {
                case FrameGenPreset.Off:         return "Off";
                case FrameGenPreset.Quality:     return "Quality";
                case FrameGenPreset.Balanced:    return "Balanced";
                case FrameGenPreset.Performance: return "Performance";
                default:                         return "Custom";
            }
        }

        public static string PresetDescription(FrameGenPreset preset)
        {
            switch (preset)
            {
                case FrameGenPreset.Off:
                    return "Frame generation disabled.";
                case FrameGenPreset.Quality:
                    return "Generates frames only at a high base frame rate (60+). Even frame pacing. Lowest artifacts.";
                case FrameGenPreset.Balanced:
                    return "Generates frames from 45 fps. Even frame pacing on displays without VRR.";
                case FrameGenPreset.Performance:
                    return "Generates frames from 30 fps, maximum frame rate. More artifacts and latency; best with G-SYNC/FreeSync.";
                default:
                    return "Custom settings.";
            }
        }

        // Latency reduction modes for the current GPU (only Reflex has Boost)
        public static FrameGenLowLatency[] LowLatencyModes(FrameGenLatencyTech tech) =>
            tech == FrameGenLatencyTech.Reflex
                ? new[] { FrameGenLowLatency.Off, FrameGenLowLatency.On, FrameGenLowLatency.Boost }
                : new[] { FrameGenLowLatency.Off, FrameGenLowLatency.On };

        // Menu item name depending on the GPU: "NVIDIA Reflex Low Latency" / "AMD Radeon Anti-Lag 2"
        public static string LowLatencyFeatureName(FrameGenLatencyTech tech)
        {
            switch (tech)
            {
                case FrameGenLatencyTech.Reflex:   return "NVIDIA Reflex Low Latency";
                case FrameGenLatencyTech.AntiLag2: return "AMD Radeon Anti-Lag 2";
                default:                           return "Low Latency";
            }
        }

        public static string LowLatencyName(FrameGenLowLatency mode, FrameGenLatencyTech tech)
        {
            switch (mode)
            {
                case FrameGenLowLatency.Off: return "Off";
                case FrameGenLowLatency.On:  return "On";
                default:                     return tech == FrameGenLatencyTech.Reflex ? "On + Boost" : "On";
            }
        }

        public static string UnavailableText(FrameGenUnavailableReason reason)
        {
            switch (reason)
            {
                case FrameGenUnavailableReason.None:                    return string.Empty;
                case FrameGenUnavailableReason.Editor:                  return "Available in the built game only.";
                case FrameGenUnavailableReason.UnsupportedPlatform:     return "Requires Windows 10/11 x64.";
                case FrameGenUnavailableReason.NotDirect3D12:           return "Requires DirectX 12.";
                case FrameGenUnavailableReason.PluginNotLoaded:         return "Frame generation plugin is missing.";
                default:                                                return "Frame generation could not start.";
            }
        }
    }
}

using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>How PURR exposes the camera (<see cref="PurrExposure"/>).</summary>
    public enum PurrExposureMode
    {
        /// <summary>No PURR exposure: URP's light units (lights, ambient and reflections as they are).</summary>
        Off,
        /// <summary>A fixed EV100.</summary>
        Fixed,
        /// <summary>From the frame's luminance histogram, adapting over time (HDRP's Automatic Histogram).</summary>
        Automatic,
    }

    /// <summary>A <see cref="VolumeParameter"/> holding a <see cref="PurrExposureMode"/>.</summary>
    [Serializable]
    public sealed class PurrExposureModeParameter : VolumeParameter<PurrExposureMode>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrExposureModeParameter(PurrExposureMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR's camera exposure - HDRP's physical light units on URP. With it on, lights are in physical units (a
    /// directional light's intensity in lux, point and spot lights in candela), the sky, ambient probe, lightmaps and
    /// reflection probes in nits, PURR/Lit's emission in nits (by its exposure weight), and the camera sees them through
    /// an EV100 like a real camera: everything is pre-exposed (multiplied by 1 / (1.2 * 2^EV100)) before it is written,
    /// as HDRP does. Unlit, UI and particles stay at display brightness. Off: URP's own units, nothing changes.
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Exposure")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrSky.png")]
    public sealed class PurrExposure : VolumeComponent
    {
        /// <summary>Off, Fixed or Automatic.</summary>
        [Tooltip("Off: URP's light units. Fixed: a set EV100. Automatic: from the frame's luminance histogram, adapting over time.")]
        public PurrExposureModeParameter mode = new PurrExposureModeParameter(PurrExposureMode.Off);

        /// <summary>The EV100 in Fixed mode (sunny day about 15, overcast 12, bright interior 7, dim interior 4).</summary>
        [Tooltip("EV100 in Fixed mode: sunny day ~15, overcast ~12, bright interior ~7, dim interior ~4.")]
        public FloatParameter fixedExposure = new FloatParameter(12f);

        /// <summary>Exposure compensation in EV (positive: brighter).</summary>
        [Tooltip("Exposure compensation in EV: positive values brighten the image.")]
        public FloatParameter compensation = new FloatParameter(0f);

        /// <summary>The lowest EV100 Automatic mode goes to (the darkest scene it still brightens).</summary>
        [Tooltip("Automatic: the lowest EV100 (darker scenes than this stay dark).")]
        public FloatParameter limitMin = new FloatParameter(1f);

        /// <summary>The highest EV100 Automatic mode goes to.</summary>
        [Tooltip("Automatic: the highest EV100.")]
        public FloatParameter limitMax = new FloatParameter(16f);

        /// <summary>Adaptation speed from a dark to a bright scene (per second).</summary>
        [Tooltip("Automatic: adaptation speed from dark to bright.")]
        public MinFloatParameter adaptationSpeedDarkToLight = new MinFloatParameter(3f, 0.001f);

        /// <summary>Adaptation speed from a bright to a dark scene (per second).</summary>
        [Tooltip("Automatic: adaptation speed from bright to dark.")]
        public MinFloatParameter adaptationSpeedLightToDark = new MinFloatParameter(1f, 0.001f);

        /// <summary>The histogram's range that is averaged, in percent (the darkest and the brightest pixels left out).</summary>
        [Tooltip("Automatic: the part of the luminance histogram averaged, in percent (darkest and brightest pixels left out).")]
        public FloatRangeParameter histogramPercentages = new FloatRangeParameter(new Vector2(40f, 90f), 0f, 100f);

        /// <summary>True when PURR exposes the camera.</summary>
        public bool IsActive() => mode.value != PurrExposureMode.Off;
    }
}

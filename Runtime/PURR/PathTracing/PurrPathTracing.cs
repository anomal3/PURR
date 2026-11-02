using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR: how the sun is found by path tracing (see <see cref="PurrPathTracing.skyImportanceSampling"/>).</summary>
    public enum PurrSkyImportanceSamplingMode
    {
        /// <summary>No sun sampling: the sun reaches a surface only where a bounce happens to meet it (noisy shadows; for comparison).</summary>
        Off,
        /// <summary>Next-event estimation: every hit takes one shadow ray towards the sun (sharp, converging shadows).</summary>
        On,
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrSkyImportanceSamplingMode"/>.</summary>
    [Serializable]
    public sealed class PurrSkyImportanceSamplingModeParameter : VolumeParameter<PurrSkyImportanceSamplingMode>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrSkyImportanceSamplingModeParameter(PurrSkyImportanceSamplingMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR: volume settings of PURR Path Tracing (HDRP's Path Tracing override on URP). One path per pixel and frame from the
    /// camera through PURR's ray tracing scene (PurrRtScene; inline ray queries, DX12 and a GPU with ray tracing): the sun
    /// and the point and spot lights by shadow rays at every hit, the sky where a ray escapes (PURR Sky), emission, and
    /// bounces cosine-sampled over the diffuse albedo of PURR/Lit materials. The samples average over frames
    /// (<see cref="PurrRecording"/> and PurrAccumulation.compute): the image converges while the camera and the lights stand
    /// still and restarts when they move. Replaces the rasterized frame (its transparent objects, particles, water, clouds and
    /// fog are not in it). Needs PURR Ray Tracing and PURR Path Tracing in the project's render features.
    /// Limitations: no denoiser; materials are Lambertian (metallic, smoothness, normal maps and the 128 x 128 base maps are not
    /// traced).
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Path Tracing")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrPathTracing : VolumeComponent
    {
        [Tooltip("Path tracing of the camera in this volume (replaces the rasterized frame).")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Samples (paths per pixel) averaged into the image; the image stops converging there and holds until the camera or the lights move. A recording's sub-frame count overrides it.")]
        public ClampedIntParameter maximumSamples = new ClampedIntParameter(64, 1, 4096);

        [Tooltip("Bounces after which Russian roulette starts to end the paths early (unbiased; less time on dark paths).")]
        public ClampedIntParameter minimumDepth = new ClampedIntParameter(2, 0, 8);

        [Tooltip("Most bounces of a path: 1 is direct light only; each further bounce adds indirect light and GPU time.")]
        public ClampedIntParameter maximumDepth = new ClampedIntParameter(4, 1, 8);

        [Tooltip("Cap on the radiance of each indirect contribution (scene units, as the image's colour before exposure), against fireflies: rare paths that hit a bright lamp or the sun's glint. Lower: fewer fireflies, darker indirect light.")]
        public MinFloatParameter maximumIntensity = new MinFloatParameter(12f, 0.01f);

        [Tooltip("On: the sun is sampled directly at every hit (shadow ray). Off: the sun is found by bounces only.")]
        public PurrSkyImportanceSamplingModeParameter skyImportanceSampling = new PurrSkyImportanceSamplingModeParameter(PurrSkyImportanceSamplingMode.On);

        /// <summary>Whether path tracing runs.</summary>
        public bool IsActive() => enable.value;
    }
}

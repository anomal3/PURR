using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Underwater: the look of the view from below a PURR Water Surface (render feature PURR Underwater). The water's
    /// colour and clarity come from the surface (scattering colour, refraction colour, absorption distance x its underwater
    /// multiplier); this component adds the touches of a camera in water - light shafts, a wobble, the caustics' strength,
    /// a darker edge. Works without a volume (the defaults). Scripts without a water surface (a game's own sea):
    /// <see cref="scriptWaterLevel"/> and <see cref="scriptStrength"/>.
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrUnderwater.png")]
    [Serializable, VolumeComponentMenu("PURR/Underwater")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrUnderwater : VolumeComponent
    {
        /// <summary>Strength of the whole underwater effect (0: off).</summary>
        [Tooltip("Strength of the whole underwater effect (0: off).")]
        public ClampedFloatParameter intensity = new ClampedFloatParameter(1f, 0f, 1f);

        /// <summary>Visibility under water relative to the surface's absorption distance.</summary>
        [Tooltip("Visibility under water: the surface's absorption distance times its Underwater multiplier times this.")]
        public ClampedFloatParameter visibility = new ClampedFloatParameter(8f, 0.1f, 30f);

        /// <summary>Exposure compensation under water (EV): the eye adapts to the dimmer light.</summary>
        [Tooltip("Exposure compensation under water (EV): the eye adapts to the dimmer light down there (with PURR's automatic exposure, 0).")]
        public ClampedFloatParameter exposure = new ClampedFloatParameter(1.5f, -4f, 6f);

        /// <summary>The image wobbles as seen through moving water.</summary>
        [Tooltip("The image wobbles as seen through moving water.")]
        public ClampedFloatParameter distortion = new ClampedFloatParameter(0.35f, 0f, 1f);

        /// <summary>Shafts of light from the surface.</summary>
        [Tooltip("Shafts of sunlight coming down from the surface.")]
        public ClampedFloatParameter lightShafts = new ClampedFloatParameter(0.5f, 0f, 2f);

        /// <summary>Strength of the caustics on what is under water.</summary>
        [Tooltip("Strength of the caustics on what is under water (High surfaces: the simulation's caustics; Mobile: procedural ones).")]
        public ClampedFloatParameter caustics = new ClampedFloatParameter(1f, 0f, 3f);

        /// <summary>Darkening towards the edges of the picture.</summary>
        [Tooltip("Darkening towards the edges of the picture.")]
        public ClampedFloatParameter vignette = new ClampedFloatParameter(0.35f, 0f, 1f);

        /// <summary>
        /// Scripts: the height (world y) of a flat sea for the underwater view when the scene has no PURR Water Surface
        /// (NaN: none). Its look is the default Ocean surface's.
        /// </summary>
        public static float scriptWaterLevel = float.NaN;

        /// <summary>Scripts: strength (0..1) of the underwater view of <see cref="scriptWaterLevel"/>.</summary>
        public static float scriptStrength = 1f;
    }
}

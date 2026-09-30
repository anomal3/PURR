using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: volume settings of PURR Contact Shadows - HDRP's contact shadows on URP: per pixel a short ray towards the main
    /// light marched through the depth buffer finds the occluders a shadow map is too coarse for (the foot of a bollard,
    /// chair legs, the gap under a door, small details of a facade). Resolved with the main light's shadow by PURR Sun
    /// Shadows (Project Settings > Graphics > URP > PURR), so forward, Forward+ and deferred lighting all get it; transparent
    /// objects keep URP's cascades. As in HDRP the light opts in: the main light's Contact Shadows (PURR) toggle
    /// (UniversalAdditionalLightData.purrContactShadows, off by default).
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Contact Shadows")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrShadows.png")]
    public sealed class PurrContactShadows : VolumeComponent
    {
        [Tooltip("Contact shadows of the main light - where its light's Contact Shadows (PURR) toggle is on (HDRP's per-light opt-in).")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Length of the ray towards the light (m) at a view depth where the distance scale does not stretch it.")]
        public ClampedFloatParameter length = new ClampedFloatParameter(0.15f, 0f, 1f);

        [Tooltip("Strength of the contact shadow (1: black where the ray hits).")]
        public ClampedFloatParameter opacity = new ClampedFloatParameter(1f, 0f, 1f);

        [Tooltip("How much the ray grows with the view depth (0: the same length everywhere; the length is at least half of it close up).")]
        public ClampedFloatParameter distanceScaleFactor = new ClampedFloatParameter(0.5f, 0f, 1f);

        [Tooltip("View distance (m) where contact shadows end.")]
        public MinFloatParameter maxDistance = new MinFloatParameter(50f, 0f);

        [Tooltip("View distance (m) where contact shadows start.")]
        public MinFloatParameter minDistance = new MinFloatParameter(0f, 0f);

        [Tooltip("Distance (m) over which they fade out before Max Distance.")]
        public MinFloatParameter fadeDistance = new MinFloatParameter(5f, 0f);

        [Tooltip("Distance (m) over which they fade in after Min Distance.")]
        public MinFloatParameter fadeInDistance = new MinFloatParameter(0f, 0f);

        [Tooltip("Pulls the ray's start towards the camera (fraction x 0.01 of the view distance): hides self-shadowing of the surface itself.")]
        public ClampedFloatParameter rayBias = new ClampedFloatParameter(0.2f, 0f, 1f);

        [Tooltip("Thickness assumed for the depth buffer's surfaces: thicker hides light leaks behind thin occluders, thinner avoids false shadows behind them.")]
        public ClampedFloatParameter thicknessScale = new ClampedFloatParameter(0.15f, 0.02f, 1f);

        [Tooltip("Depth buffer samples along the ray.")]
        public ClampedIntParameter sampleCount = new ClampedIntParameter(10, 4, 64);
    }
}

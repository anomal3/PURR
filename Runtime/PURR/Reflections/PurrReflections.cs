using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: volume settings of PURR Reflections (the HDRP fork's PHRR Reflections) - the reflection of the scene along the
    /// mirror direction of smooth surfaces: a screen trace through the depth buffer (last frame's colour), then inline ray
    /// queries against PURR's ray tracing scene where the screen has no answer (lit like PURR GI's rays), over URP's
    /// reflection probes and PURR GI's reflection. Transparent PURR/Lit surfaces with Receive Reflections (glass) trace
    /// their frontmost layer too, and depth of field sees that layer (as HDRP's transparent depth prepass). Needs DX12 and
    /// a GPU with ray tracing (forward, Forward+ and deferred - there with a depth normals prepass); elsewhere the probes stay.
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Reflections")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrReflections.png")]
    public sealed class PurrReflections : VolumeComponent
    {
        [Tooltip("Reflections of the scene from the screen and PURR's ray tracing scene (over URP's reflection probes).")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Also transparent surfaces that receive them (PURR/Lit: Receive Reflections, glass): their frontmost layer, which depth of field then sees.")]
        public BoolParameter transparent = new BoolParameter(true);

        [Tooltip("Surfaces at least this smooth trace a reflection ray (mirror direction); rougher ones keep the reflection probes and PURR GI's reflection.")]
        public ClampedFloatParameter tracedSmoothness = new ClampedFloatParameter(0.7f, 0f, 1f);

        [Tooltip("Smoothness range below the traced threshold over which traced and probe reflections blend.")]
        public ClampedFloatParameter blendRange = new ClampedFloatParameter(0.1f, 0.01f, 0.5f);

        [Tooltip("Trace the depth buffer first (exact on-screen detail and lighting from last frame's colour); rays it cannot answer go to the ray tracing scene.")]
        public BoolParameter screenTrace = new BoolParameter(true);

        [Tooltip("Iteration limit of the screen trace.")]
        public ClampedIntParameter screenTraceSteps = new ClampedIntParameter(48, 8, 256);

        [Tooltip("Thickness assumed behind the depth buffer's surfaces in the screen trace (fraction of the depth).")]
        public ClampedFloatParameter thickness = new ClampedFloatParameter(0.02f, 0.001f, 1f);

        [Tooltip("Longest reflection ray (m); beyond it the sky.")]
        public MinFloatParameter maxDistance = new MinFloatParameter(1000f, 1f);

        [Tooltip("Brightest reflected radiance, relative to the camera's exposure (1 = white before tone mapping; 0: no limit). Clamps the sun of an HDRI sky and other tiny sources that a mirror direction catches in one frame and misses in the next - glints that flicker and that TAA cannot average.")]
        public MinFloatParameter maxBrightness = new MinFloatParameter(12f, 0f);
    }
}

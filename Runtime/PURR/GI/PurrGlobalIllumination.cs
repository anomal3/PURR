using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR (P3): volume settings of PURR GI - diffuse global illumination from ray-traced probe cascades around the main
    /// camera (PurrGI). Needs DX12 and a GPU with ray tracing; elsewhere the lighting keeps URP's ambient probe / APV. PURR on URP: looked up in
    /// GlobalIllumination() (ShaderLibrary/GlobalIllumination.hlsl) for every URP Lit based shader, forward and deferred.
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Global Illumination")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrGI.png")]
    public sealed class PurrGlobalIllumination : VolumeComponent
    {
        [Tooltip("Diffuse GI of the main camera from PURR's ray-traced probes (sun bounce, sky occlusion, multi-bounce).")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Probe spacing of the finest cascade (m); each further cascade is Cascade Scale times coarser.")]
        public ClampedFloatParameter probeSpacing = new ClampedFloatParameter(1.5f, 0.25f, 8f);

        [Tooltip("Cascades of 32 x 16 x 32 probes.")]
        public ClampedIntParameter cascades = new ClampedIntParameter(3, 1, 4);

        [Tooltip("Spacing of each cascade over the previous one. 4 (1.5 / 6 / 24 m, GI out to ~380 m with 3 cascades): the default. 2 (1.5 / 3 / 6 / 12 m with 4 cascades, GI out to ~190 m): streets 25-90 m away keep their sky occlusion - closer to a path tracer outdoors (narrow streets seen from afar were lit up to 1.5 EV too bright with 4) - but after a long camera path the Bistro café's interior came out colder than when the camera starts near it (probes that do not settle: under investigation).")]
        public ClampedFloatParameter cascadeScale = new ClampedFloatParameter(4f, 2f, 4f);

        [Tooltip("Rays per probe update.")]
        public ClampedIntParameter raysPerProbe = new ClampedIntParameter(64, 16, 256);

        [Tooltip("Probes updated per frame over all cascades (half of them in the finest).")]
        public ClampedIntParameter probesPerFrame = new ClampedIntParameter(2048, 256, 32768);

        [Tooltip("Weight of the previous frames in a probe update (higher: smoother and slower to react).")]
        public ClampedFloatParameter hysteresis = new ClampedFloatParameter(0.97f, 0f, 0.995f);

        [Tooltip("Multiplier of the sky's contribution (the sky's reflection cubemap on rays that escape).")]
        public MinFloatParameter skyIntensity = new MinFloatParameter(1f, 0f);

        [Tooltip("Point and spot lights near the camera light the surfaces the probe rays hit (one shadow ray per hit): lamp light bounces off walls, floors and ceilings.")]
        public BoolParameter localLights = new BoolParameter(true);

        [Tooltip("Every probe turns its rays by a random rotation of its own (else one rotation for all the probes of a frame): the probes around a point, updated in the same frame, do not sample the same directions and share their errors. No cost. Indoors lit through a door or by lamps the indirect light still 'breathes' a few % with a still camera: more Rays Per Probe and a higher Hysteresis reduce that (the Bistro café: 128 rays / 0.98 - +0.27 ms at 1080p on an RTX 3060 - 2.6 x less than 64 / 0.97).")]
        public BoolParameter decorrelatedRays = new BoolParameter(true);

        [Tooltip("Rough reflections (and the sky reflection's occlusion) from the probes' radiance around each pixel's reflection direction. Indoors and under awnings they keep the open sky's sheen off shaded surfaces; outdoors in the open they change little. Off: ~0.7 ms less per frame at 1080p in the quarry (RTX 3060; the opaque pass and the half-resolution resolve) - the fast setting.")]
        public BoolParameter probeReflections = new BoolParameter(true);

        [Tooltip("Screen probes (Lumen-style final gather, the HDRP fork's): a probe per 16 x 16 pixel tile of the main camera traces 32 rays over its surface's hemisphere each frame, accumulated over frames and filtered; the opaque lighting's diffuse GI comes from them where they match (the world probes fill in at edges). They see what the world probes (1.5 m apart) miss: under tables, chairs against walls, the bounce under an awning. Forward / Forward+ main camera; implies GI at half resolution.")]
        public BoolParameter screenProbes = new BoolParameter(false);
    }
}

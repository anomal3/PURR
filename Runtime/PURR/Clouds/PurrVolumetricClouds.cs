using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR: how PURR Volumetric Clouds are described (HDRP's cloud control modes; Advanced: not yet).</summary>
    public enum PurrCloudControl
    {
        /// <summary>A preset (or Custom) and a few parameters, a uniform coverage.</summary>
        Simple,
        /// <summary>Your own cloud map (coverage R, rain G, type B, max height A) and properties LUT.</summary>
        Manual,
    }

    /// <summary>PURR: HDRP's presets of the Simple mode.</summary>
    public enum PurrCloudPreset
    {
        /// <summary>Smaller clouds that are spread apart.</summary>
        Sparse,
        /// <summary>Medium-sized clouds that partially cover the sky.</summary>
        Cloudy,
        /// <summary>A light layer of cloud that covers the entire sky.</summary>
        Overcast,
        /// <summary>Large dark clouds that cover most of the sky.</summary>
        Stormy,
        /// <summary>The shape parameters and curves as set.</summary>
        Custom,
    }

    /// <summary>PURR: the erosion noise (HDRP's).</summary>
    public enum PurrCloudErosionNoise
    {
        /// <summary>32^3 Worley noise.</summary>
        Worley32,
        /// <summary>32^3 Perlin noise.</summary>
        Perlin32,
    }

    /// <summary>PURR: the resolution of the clouds' shadow (HDRP's).</summary>
    public enum PurrCloudShadowResolution
    {
        /// <summary>64 x 64.</summary>
        VeryLow64 = 64,
        /// <summary>128 x 128.</summary>
        Low128 = 128,
        /// <summary>256 x 256.</summary>
        Medium256 = 256,
        /// <summary>512 x 512.</summary>
        High512 = 512,
        /// <summary>1024 x 1024.</summary>
        Ultra1024 = 1024,
    }

    /// <summary>PURR: the resolution the clouds are traced at.</summary>
    public enum PurrCloudResolution
    {
        /// <summary>One ray per 2 x 2 pixels.</summary>
        Half = 2,
        /// <summary>One ray per 4 x 4 pixels (HDRP's quarter resolution's ray count).</summary>
        Quarter = 4,
    }

    /// <summary>
    /// PURR: volume settings of PURR Volumetric Clouds - HDRP's volumetric clouds on URP: a layer of clouds around the planet
    /// (HDRP's cloud model: a coverage, a density / erosion / ambient occlusion profile over the layer's height, 3D Worley
    /// shape noise and erosion noise), ray marched at a reduced resolution and lit by the main light (multi-scattering
    /// octaves, Henyey-Greenstein phase, powder effect) and PURR Sky's ambient light, accumulated over frames and composited
    /// behind the opaque objects after the sky, before PURR Fog and the transparent objects (Project Settings > Graphics >
    /// URP > PURR: PURR Volumetric Clouds). Defaults: HDRP's (the Cloudy preset).
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrClouds.png")]
    [Serializable, VolumeComponentMenu("PURR/Volumetric Clouds")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrVolumetricClouds : VolumeComponent
    {
        [Tooltip("Volumetric clouds in this volume.")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Simple: a preset and a few parameters. Manual: your own cloud map and LUT.")]
        public PurrCloudControlParameter cloudControl = new PurrCloudControlParameter(PurrCloudControl.Simple);

        [Tooltip("The weather of the Simple mode: sets the shape parameters, curves and the layer's altitude (Custom: as set).")]
        public PurrCloudPresetParameter preset = new PurrCloudPresetParameter(PurrCloudPreset.Cloudy);

        [Tooltip("The micro erosion noise (HDRP's Simple mode Quality, Manual: Micro Erosion): finer cloud edges, a third more cost.")]
        public BoolParameter microErosion = new BoolParameter(false);

        [Tooltip("Manual: the cloud map - coverage (R), rain (G), type (B), maximum height (A) - over the sky around the camera.")]
        public TextureParameter cloudMap = new TextureParameter(null, TextureDimension.Tex2D);

        [Tooltip("Manual: the properties LUT - density (R), erosion (G), ambient occlusion (B) by cloud type (X) and height (Y). Empty: HDRP's.")]
        public TextureParameter cloudLut = new TextureParameter(null, TextureDimension.Tex2D);

        [Tooltip("Manual: tiling (x, y) of the cloud map.")]
        public Vector2Parameter cloudTiling = new Vector2Parameter(Vector2.one);

        [Tooltip("Manual: offset (x, y) of the cloud map.")]
        public Vector2Parameter cloudOffset = new Vector2Parameter(Vector2.zero);

        [Tooltip("Altitude (m) of the bottom of the cloud layer (Custom preset and Manual).")]
        public MinFloatParameter bottomAltitude = new MinFloatParameter(1200f, 0.01f);

        [Tooltip("Thickness (m) of the cloud layer (Custom preset and Manual).")]
        public MinFloatParameter altitudeRange = new MinFloatParameter(2000f, 100f);

        [Tooltip("Density (Y) over the height in the layer (X).")]
        public AnimationCurveParameter densityCurve = new AnimationCurveParameter(new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.15f, 1f), new Keyframe(1f, 0.1f)));

        [Tooltip("Erosion (Y) over the height in the layer (X).")]
        public AnimationCurveParameter erosionCurve = new AnimationCurveParameter(new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.1f, 0.9f), new Keyframe(1f, 1f)));

        [Tooltip("Ambient occlusion (Y) over the height in the layer (X).")]
        public AnimationCurveParameter ambientOcclusionCurve = new AnimationCurveParameter(new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.25f, 0.4f), new Keyframe(1f, 0f)));

        [Tooltip("Global density of the clouds.")]
        public ClampedFloatParameter densityMultiplier = new ClampedFloatParameter(0.4f, 0f, 1f);

        [Tooltip("The large noise through the coverage: higher, less coverage and smaller clouds.")]
        public ClampedFloatParameter shapeFactor = new ClampedFloatParameter(0.9f, 0f, 1f);

        [Tooltip("Size of the large noise.")]
        public MinFloatParameter shapeScale = new MinFloatParameter(5f, 0.1f);

        [Tooltip("World-space offset of the large noise.")]
        public Vector3Parameter shapeOffset = new Vector3Parameter(Vector3.zero);

        [Tooltip("The small noise on the clouds' edges: higher, more erosion.")]
        public ClampedFloatParameter erosionFactor = new ClampedFloatParameter(0.8f, 0f, 1f);

        [Tooltip("Size of the small noise.")]
        public MinFloatParameter erosionScale = new MinFloatParameter(107f, 1f);

        [Tooltip("The erosion noise.")]
        public PurrCloudErosionNoiseParameter erosionNoiseType = new PurrCloudErosionNoiseParameter(PurrCloudErosionNoise.Perlin32);

        [Tooltip("The smallest noise on the edges (Micro Erosion).")]
        public ClampedFloatParameter microErosionFactor = new ClampedFloatParameter(0.5f, 0f, 1f);

        [Tooltip("Size of the smallest noise (Micro Erosion).")]
        public MinFloatParameter microErosionScale = new MinFloatParameter(200f, 0.1f);

        [Tooltip("Tint of the clouds' scattering colour.")]
        public ColorParameter scatteringTint = new ColorParameter(Color.black, hdr: false, showAlpha: false, showEyeDropper: true);

        [Tooltip("Local scattering: higher, a more powdery look.")]
        public ClampedFloatParameter powderEffectIntensity = new ClampedFloatParameter(0.25f, 0f, 1f);

        [Tooltip("Multi-scattering inside the clouds.")]
        public ClampedFloatParameter multiScattering = new ClampedFloatParameter(0.5f, 0f, 1f);

        [Tooltip("How much the erosion darkens the ambient light (ambient occlusion).")]
        public ClampedFloatParameter erosionOcclusion = new ClampedFloatParameter(0.1f, 0f, 1f);

        [Tooltip("The ambient light (PURR Sky's) on the clouds.")]
        public ClampedFloatParameter ambientLightProbeDimmer = new ClampedFloatParameter(1f, 0f, 1f);

        [Tooltip("The main light on the clouds.")]
        public ClampedFloatParameter sunLightDimmer = new ClampedFloatParameter(1f, 0f, 1f);

        [Tooltip("Horizontal wind speed (km/h).")]
        public FloatParameter windSpeed = new FloatParameter(0f);

        [Tooltip("Wind orientation (degrees from the world's X axis).")]
        public ClampedFloatParameter windOrientation = new ClampedFloatParameter(0f, 0f, 360f);

        [Tooltip("Wind-based distortion of the clouds with altitude.")]
        public ClampedFloatParameter altitudeDistortion = new ClampedFloatParameter(0.25f, -1f, 1f);

        [Tooltip("Wind speed multiplier of the cloud map.")]
        public ClampedFloatParameter cloudMapSpeedMultiplier = new ClampedFloatParameter(0.5f, 0f, 1f);

        [Tooltip("Wind speed multiplier of the large shapes.")]
        public ClampedFloatParameter shapeSpeedMultiplier = new ClampedFloatParameter(1f, 0f, 1f);

        [Tooltip("Wind speed multiplier of the erosion.")]
        public ClampedFloatParameter erosionSpeedMultiplier = new ClampedFloatParameter(0.25f, 0f, 1f);

        [Tooltip("Vertical wind speed of the large shapes (km/h).")]
        public FloatParameter verticalShapeWindSpeed = new FloatParameter(0f);

        [Tooltip("Vertical wind speed of the erosion (km/h).")]
        public FloatParameter verticalErosionWindSpeed = new FloatParameter(0f);

        [Tooltip("Steps along the view ray: more, less noise and a longer view distance, at a cost.")]
        public ClampedIntParameter numPrimarySteps = new ClampedIntParameter(64, 16, 1024);

        [Tooltip("Steps towards the light: more, smoother lighting and self-shadowing, at a cost.")]
        public ClampedIntParameter numLightSteps = new ClampedIntParameter(6, 1, 32);

        [Tooltip("Resolution the clouds are traced at.")]
        public PurrCloudResolutionParameter resolution = new PurrCloudResolutionParameter(PurrCloudResolution.Half);

        [Tooltip("Temporal accumulation: higher, less noise, more ghosting.")]
        public ClampedFloatParameter temporalAccumulationFactor = new ClampedFloatParameter(0.95f, 0f, 1f);

        [Tooltip("HDRP's perceptual blending: the clouds' transmittance in tonemapped space of the background, so thin cloud edges in front of the sun dim it as seen instead of a hard, flickering rim (a copy of the camera colour, ~0.1 ms). 0: off, 1: on.")]
        public ClampedFloatParameter perceptualBlending = new ClampedFloatParameter(1f, 0f, 1f);

        [Tooltip("Automatic: the clouds fade in near the camera over a fraction of the layer's thickness; off: Fade In Start / Distance.")]
        public BoolParameter automaticFadeIn = new BoolParameter(true);

        [Tooltip("Distance (m) where the clouds start to appear (Automatic Fade In off).")]
        public MinFloatParameter fadeInStart = new MinFloatParameter(0f, 0f);

        [Tooltip("Distance (m) over which the clouds reach their density (Automatic Fade In off).")]
        public MinFloatParameter fadeInDistance = new MinFloatParameter(0f, 0f);

        [Tooltip("The clouds shadow the main light (PURR Sun Shadows' screen-space shadow: opaque objects, forward and deferred).")]
        public BoolParameter shadows = new BoolParameter(false);

        [Tooltip("Resolution of the clouds' shadow.")]
        public PurrCloudShadowResolutionParameter shadowResolution = new PurrCloudShadowResolutionParameter(PurrCloudShadowResolution.Medium256);

        [Tooltip("Size (m) of the area around the camera the clouds shadow; it fades out at its edge.")]
        public MinFloatParameter shadowDistance = new MinFloatParameter(8000f, 1000f);

        [Tooltip("Opacity of the clouds' shadow.")]
        public ClampedFloatParameter shadowOpacity = new ClampedFloatParameter(1f, 0f, 1f);

        /// <summary>Whether the clouds show.</summary>
        public bool IsActive() => enable.value && densityMultiplier.value > 0f;

        /// <summary>The model's parameters of a preset (HDRP's ApplyCurrentCloudPreset), or the volume's own (Custom, Manual).</summary>
        internal struct Model
        {
            public float density, shapeFactor, shapeScale, erosionFactor, erosionScale, microFactor, microScale, bottom, range;
            public AnimationCurve densityCurve, erosionCurve, aoCurve;
            public bool presetCurves;
        }

        static readonly AnimationCurve s_ErosionDefault = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.1f, 0.9f), new Keyframe(1f, 1f));
        static readonly AnimationCurve[] s_Density =
        {
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.05f, 1f), new Keyframe(0.75f, 1f), new Keyframe(1f, 0f)),
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.15f, 1f), new Keyframe(1f, 0.1f)),
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.05f, 1f), new Keyframe(0.9f, 0f), new Keyframe(1f, 0f)),
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.037f, 1f), new Keyframe(0.6f, 1f), new Keyframe(1f, 0f)),
        };
        static readonly AnimationCurve[] s_Erosion =
        {
            s_ErosionDefault, s_ErosionDefault, s_ErosionDefault,
            new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.05f, 0.8f), new Keyframe(0.2438f, 0.9498f), new Keyframe(0.5f, 1f), new Keyframe(0.93f, 0.9268f), new Keyframe(1f, 1f)),
        };
        static readonly AnimationCurve[] s_AO =
        {
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.25f, 0.5f), new Keyframe(1f, 0f)),
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.25f, 0.4f), new Keyframe(1f, 0f)),
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(1f, 0f)),
            new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.1f, 0.4f), new Keyframe(1f, 0f)),
        };

        internal Model GetModel()
        {
            var m = new Model
            {
                density = densityMultiplier.value, shapeFactor = shapeFactor.value, shapeScale = shapeScale.value,
                erosionFactor = erosionFactor.value, erosionScale = erosionScale.value,
                microFactor = microErosionFactor.value, microScale = microErosionScale.value,
                bottom = bottomAltitude.value, range = altitudeRange.value,
                densityCurve = densityCurve.value, erosionCurve = erosionCurve.value, aoCurve = ambientOcclusionCurve.value,
            };
            var p = preset.value;
            if (cloudControl.value != PurrCloudControl.Simple || p == PurrCloudPreset.Custom)
                return m;

            // HDRP's presets: (density, shape factor, erosion factor, bottom, range), the Quality mode's (micro erosion) values
            bool micro = microErosion.value;
            int i = (int)p;
            float[] density = { 0.4f, 0.4f, 0.3f, 0.35f };
            float[] shape = micro ? new[] { 0.925f, 0.875f, 0.45f, 0.825f } : new[] { 0.95f, 0.9f, 0.5f, 0.85f };
            float[] erosion = micro ? new[] { 0.85f, 0.9f, 0.7f, 0.9f } : new[] { 0.8f, 0.8f, 0.5f, 0.75f };
            float[] microF = { 0.65f, 0.65f, 0.5f, 0.6f };
            float[] bottom = { 3000f, 1200f, 1500f, 1000f };
            float[] range = { 1000f, 2000f, 2500f, 5000f };
            m.density = density[i];
            m.shapeFactor = shape[i];
            m.shapeScale = 5f;
            m.erosionFactor = erosion[i];
            m.erosionScale = micro ? 75f : 107f;
            m.microFactor = microF[i];
            m.microScale = 300f;
            m.bottom = bottom[i];
            m.range = range[i];
            m.densityCurve = s_Density[i];
            m.erosionCurve = s_Erosion[i];
            m.aoCurve = s_AO[i];
            m.presetCurves = true;
            return m;
        }
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrCloudControl"/>.</summary>
    [Serializable]
    public sealed class PurrCloudControlParameter : VolumeParameter<PurrCloudControl>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrCloudControlParameter(PurrCloudControl value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrCloudPreset"/>.</summary>
    [Serializable]
    public sealed class PurrCloudPresetParameter : VolumeParameter<PurrCloudPreset>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrCloudPresetParameter(PurrCloudPreset value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrCloudErosionNoise"/>.</summary>
    [Serializable]
    public sealed class PurrCloudErosionNoiseParameter : VolumeParameter<PurrCloudErosionNoise>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrCloudErosionNoiseParameter(PurrCloudErosionNoise value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrCloudShadowResolution"/>.</summary>
    [Serializable]
    public sealed class PurrCloudShadowResolutionParameter : VolumeParameter<PurrCloudShadowResolution>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrCloudShadowResolutionParameter(PurrCloudShadowResolution value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrCloudResolution"/>.</summary>
    [Serializable]
    public sealed class PurrCloudResolutionParameter : VolumeParameter<PurrCloudResolution>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrCloudResolutionParameter(PurrCloudResolution value, bool overrideState = false) : base(value, overrideState) { }
    }
}

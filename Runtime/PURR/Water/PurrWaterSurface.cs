using System;
using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR Water: HDRP's kinds of water surface (their simulation bands).</summary>
    public enum PurrWaterSurfaceType
    {
        /// <summary>Ocean, sea or lake: two swell bands and ripples (three FFT bands).</summary>
        Ocean,
        /// <summary>River: one agitation band and ripples, flowing with the current.</summary>
        River,
        /// <summary>Pool: ripples only.</summary>
        Pool,
    }

    /// <summary>PURR Water: the surface's geometry.</summary>
    public enum PurrWaterGeometry
    {
        /// <summary>An endless surface around the camera (oceans): rings of patches that coarsen with the distance.</summary>
        Infinite,
        /// <summary>A rectangle of the component's Size around the transform (pools, lakes).</summary>
        Quad,
        /// <summary>The Custom Mesh, placed by the transform (rivers along a path).</summary>
        CustomMesh,
    }

    /// <summary>PURR Water: the resolution of the FFT simulation (High quality) per band.</summary>
    public enum PurrWaterSimulationResolution
    {
        /// <summary>64 x 64 samples per band.</summary>
        Low64 = 64,
        /// <summary>128 x 128 samples per band (HDRP's default).</summary>
        Medium128 = 128,
        /// <summary>256 x 256 samples per band.</summary>
        High256 = 256,
    }

    static class PurrWaterConsts
    {
        internal const float k_KilometerPerHourToMeterPerSecond = 1f / 3.6f;
        internal const float k_SwellMaximumWindSpeed = 250f;
        internal const float k_SwellMinPatchSize = 250f;
        internal const float k_SwellMaxPatchSize = 5000f;
        internal const float k_SwellMinRatio = 5f;
        internal const float k_SwellMaxRatio = 50f;
        internal const float k_RipplesBandSize = 10f;
        internal const float k_RipplesMaxWindSpeed = 15f;
        internal const float k_AgitationMinPatchSize = 25f;
        internal const float k_AgitationMaxPatchSize = 150f;
        internal const float k_AgitationMaximumWindSpeed = 50f;
        internal const float k_MinScatteringAmplitude = 1f;
        internal const float k_ScatteringRange = 0.75f;
        internal const float k_EnvRoughnessWindSpeed = 30f;
        internal const float k_Choppiness = 2.25f;
    }

    /// <summary>
    /// PURR Water Surface: HDRP's water surface on URP (GameObject > Rendering > PURR Water Surface). An ocean, a river or a
    /// pool, simulated and drawn by PURR (render feature PURR Water) after the opaque objects, with its underwater view
    /// (render feature PURR Underwater). Quality High: HDRP's FFT simulation, foam, caustics, refraction, screen-space
    /// reflections. Quality Mobile: Gerstner waves and scrolling normal maps in one pass. The defaults are HDRP's.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrWater.png")]
    [AddComponentMenu("Rendering/PURR Water Surface")]
    public sealed class PurrWaterSurface : MonoBehaviour
    {
        static readonly List<PurrWaterSurface> s_Surfaces = new List<PurrWaterSurface>();

        /// <summary>The enabled water surfaces.</summary>
        public static IReadOnlyList<PurrWaterSurface> surfaces => s_Surfaces;

        [Header("General")]
        [Tooltip("Ocean, sea or lake: two swell bands and ripples. River: one agitation band and ripples. Pool: ripples only.")]
        public PurrWaterSurfaceType surfaceType = PurrWaterSurfaceType.Ocean;

        [Tooltip("Infinite: an endless surface around the camera (oceans). Quad: a rectangle of Size around the transform. Custom Mesh: the mesh below, placed by the transform.")]
        public PurrWaterGeometry geometry = PurrWaterGeometry.Infinite;

        [Tooltip("Size (m) of a Quad surface along the transform's X and Z.")]
        public Vector2 size = new Vector2(100f, 100f);

        [Tooltip("The mesh of a Custom Mesh surface (its vertices are displaced vertically by the waves).")]
        public Mesh customMesh;

        [Tooltip("Auto: the project's Water Quality (Project Settings > Graphics > PURR). Mobile: Gerstner waves, one pass, no compute. High: HDRP's FFT simulation, foam, caustics, refraction, reflections.")]
        public PurrWaterQuality quality = PurrWaterQuality.Auto;

        [Tooltip("Speed of the simulation (1: real time).")]
        public float timeMultiplier = 1f;

        [Tooltip("Size of the surface's triangles on screen (pixels) at the camera's height above the water (HDRP's Water Rendering triangle size): smaller is more detailed and slower.")]
        [Range(10f, 100f)]
        public float triangleSize = 30f;

        [Header("Simulation")]
        [Tooltip("Ocean / river: the size (m) of the largest waves' patch before it repeats (HDRP's Repetition Size).")]
        [Range(PurrWaterConsts.k_AgitationMinPatchSize, PurrWaterConsts.k_SwellMaxPatchSize)]
        public float repetitionSize = 500f;

        [Tooltip("Direction (degrees) the large waves travel to.")]
        public float largeOrientation = 0f;

        [Tooltip("Wind speed (km/h) raising the large waves: their height.")]
        [Range(0f, PurrWaterConsts.k_SwellMaximumWindSpeed)]
        public float largeWindSpeed = 30f;

        [Tooltip("How much the large waves stray from the wind's direction (0: all along it).")]
        [Range(0f, 1f)]
        public float largeChaos = 0.8f;

        [Tooltip("Amplitude of the first swell band.")]
        [Range(0f, 1f)]
        public float largeBand0Multiplier = 1f;

        [Tooltip("Amplitude of the second swell band (ocean).")]
        [Range(0f, 1f)]
        public float largeBand1Multiplier = 1f;

        [Tooltip("Speed (km/h) of the current that carries the large waves (rivers).")]
        public float largeCurrentSpeed = 0f;

        [Tooltip("Small ripples on top of the large waves (a third band).")]
        public bool ripples = true;

        [Tooltip("Wind speed (km/h) raising the ripples.")]
        [Range(0f, PurrWaterConsts.k_RipplesMaxWindSpeed)]
        public float ripplesWindSpeed = 8f;

        [Tooltip("How much the ripples stray from the wind's direction.")]
        [Range(0f, 1f)]
        public float ripplesChaos = 0.8f;

        [Tooltip("High quality: samples per band of the FFT simulation.")]
        public PurrWaterSimulationResolution simulationResolution = PurrWaterSimulationResolution.Medium128;

        [Header("Appearance")]
        [Tooltip("Smoothness of the surface near the camera.")]
        [Range(0f, 1f)]
        public float smoothness = 0.95f;

        [Tooltip("Smoothness far away (the waves too small to see roughen the reflection).")]
        [Range(0f, 1f)]
        public float farSmoothness = 0.85f;

        [Tooltip("Distance (m) where the smoothness starts to fade to the far value.")]
        public float smoothnessFadeStart = 100f;

        [Tooltip("Distance (m) over which it fades.")]
        public float smoothnessFadeDistance = 500f;

        [Tooltip("Colour that light keeps under water: the tint of what is seen through it.")]
        public Color refractionColor = new Color(0.1f, 0.5f, 0.5f);

        [Tooltip("How far (m) the refraction may shift what is seen through the surface.")]
        [Range(0f, 3.5f)]
        public float maxRefractionDistance = 0.5f;

        [Tooltip("Depth (m) at which only 2 % of the light passes: the clarity of the water.")]
        [Range(0f, 100f)]
        public float absorptionDistance = 1.5f;

        [Tooltip("Colour of the light scattered back by the water body.")]
        public Color scatteringColor = new Color(0f, 0.4f, 0.4f);

        [Tooltip("Scattering of the ambient light in the water body.")]
        [Range(0f, 1f)]
        public float ambientScattering = 0.2f;

        [Tooltip("More scattering on the wave crests.")]
        [Range(0f, 1f)]
        public float heightScattering = 0.2f;

        [Tooltip("More scattering where the waves fold.")]
        [Range(0f, 1f)]
        public float displacementScattering = 0.1f;

        [Tooltip("Light passing through the thin tips of the waves.")]
        [Range(0f, 1f)]
        public float tipScattering = 0.6f;

        [Tooltip("Light scattered in the body of the waves.")]
        [Range(0f, 1f)]
        public float bodyScattering = 0.5f;

        [Header("Foam")]
        [Tooltip("Foam where the waves fold (and along the shore, Mobile).")]
        public bool foam = true;

        [Tooltip("Amount of foam.")]
        [Range(0f, 1f)]
        public float foamAmount = 0.2f;

        [Tooltip("Smoothness of the foam.")]
        [Range(0f, 1f)]
        public float foamSmoothness = 1f;

        [Tooltip("Tiling (1/m) of the foam texture.")]
        public float foamTiling = 0.15f;

        [Tooltip("Mobile: width (m) of the foam along the shore (where the water is shallow).")]
        public float shoreFoamWidth = 0.6f;

        [Tooltip("Foam: resolution of the region the PURR Water Decals' foam accumulates in (Decal Region Size).")]
        public WaterDecalRegionResolution foamResolution = WaterDecalRegionResolution.Resolution512;

        [Tooltip("Foam: how long the decals' foam stays once injected (higher: longer).")]
        [Range(0f, 1f)]
        public float foamPersistenceMultiplier = 0.5f;

        [Header("Deformation and Decals")]
        [Tooltip("PURR Water Decals deform the surface (HDRP's Deformation): their heights are rendered into a texture of the decal region and displace the vertices.")]
        public bool deformation = false;

        [Tooltip("Resolution of the deformation texture over the decal region.")]
        public WaterDecalRegionResolution deformationRes = WaterDecalRegionResolution.Resolution512;

        [Tooltip("Size (m) of the region around the anchor where PURR Water Decals deform the surface and leave foam.")]
        public Vector2 decalRegionSize = new Vector2(200f, 200f);

        [Tooltip("The centre of the decal region. Empty: the main camera (the Scene view's camera outside Play Mode).")]
        public Transform decalRegionAnchor = null;

        [Header("Caustics")]
        [Tooltip("High quality: the light focused by the waves on what lies under the surface.")]
        public bool caustics = true;

        [Tooltip("Strength of the caustics.")]
        [Range(0f, 2f)]
        public float causticsIntensity = 0.5f;

        [Tooltip("Depth (m) over which the caustics fade in below the surface.")]
        public float causticsPlaneBlendDistance = 1f;

        [Tooltip("Distance (m) to the virtual plane the caustics are focused on: deeper water, sharper and wider patterns.")]
        public float virtualPlaneDistance = 4f;

        [Header("Underwater")]
        [Tooltip("The view from below the surface (render feature PURR Underwater; the look: the PURR/Underwater volume component).")]
        public bool underwater = true;

        [Tooltip("Quad / Custom Mesh surfaces: the depth (m) of the water body below the surface (an infinite ocean is endless).")]
        public float volumeDepth = 50f;

        [Tooltip("Under water, the visibility is the absorption distance times this.")]
        [Range(0.1f, 10f)]
        public float absorptionDistanceMultiplier = 1f;

        [Header("Mobile")]
        [Tooltip("Mobile quality: distance (m) over which the waves flatten out.")]
        public float mobileWaveFadeDistance = 400f;

        [Tooltip("Mobile quality: tiling (1/m) of the ripple normal map.")]
        public float mobileRippleTiling = 0.12f;

        [Tooltip("Mobile quality: strength of the ripple normal map.")]
        [Range(0f, 2f)]
        public float mobileRippleStrength = 0.8f;

        // simulation state (PurrWaterSystem)
        [NonSerialized] internal float simulationTime;
        [NonSerialized] internal float lastTime = -1f;
        [NonSerialized] internal int simulatedFrame = -1;
        [NonSerialized] internal int viewedFrame = -1, gpuFrame = -1; // a camera sees the surface; its GPU simulation ran
        [NonSerialized] internal PurrWaterSimulation simulation;
        [NonSerialized] internal MaterialPropertyBlock properties;

        // decal region state (PurrWaterDecalSystem)
        [NonSerialized] internal Vector2 frameRegionCenter, frameRegionSize = new Vector2(200f, 200f);
        [NonSerialized] internal PurrWaterDecalRegion decalRegion;

        /// <summary>The resolution of the decal region's textures (HDRP's WaterSurface.WaterDecalRegionResolution).</summary>
        public enum WaterDecalRegionResolution
        {
            /// <summary>256 x 256 texels over the decal region.</summary>
            [InspectorName("Low 256")]
            Resolution256 = 256,
            /// <summary>512 x 512 texels over the decal region.</summary>
            [InspectorName("Medium 512")]
            Resolution512 = 512,
            /// <summary>1024 x 1024 texels over the decal region.</summary>
            [InspectorName("High 1024")]
            Resolution1024 = 1024,
            /// <summary>2048 x 2048 texels over the decal region.</summary>
            [InspectorName("Very High 2048")]
            Resolution2048 = 2048,
        }

        /// <summary>This frame's decal region: its centre (world x, z) and size (m).</summary>
        public void GetDecalRegion(out Vector2 center, out Vector2 size)
        {
            center = frameRegionCenter;
            size = frameRegionSize;
        }

        /// <summary>The deformation texture over the decal region (R: height, m), or null without deformation.</summary>
        public Texture GetDeformationBuffer()
        {
            return deformation && decalRegion != null ? decalRegion.deformation : null;
        }

        /// <summary>The decals' foam over the decal region (R: surface foam, G: deep foam), or null without foam.</summary>
        public Texture GetFoamBuffer(out Vector2 foamArea)
        {
            foamArea = frameRegionSize;
            return foam && decalRegion != null ? decalRegion.FoamBuffer : null;
        }

        /// <summary>The surface's water level (m): the transform's height.</summary>
        public float waterLevel => transform.position.y;

        /// <summary>This frame's shader properties of the surface (ShaderLibrary/PURR/PurrWater.hlsl), or null before it was first drawn:
        /// a transparent renderer with this block (an oil film, floating leaves) can ride on the same waves.</summary>
        public MaterialPropertyBlock shaderProperties => properties;

        /// <summary>The quality the surface renders with on this platform.</summary>
        public PurrWaterQuality effectiveQuality
        {
            get
            {
                var q = quality == PurrWaterQuality.Auto ? PurrRenderFeatures.Current.waterQuality : quality;
                if (q == PurrWaterQuality.Auto)
                    q = Application.isMobilePlatform || SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3 ? PurrWaterQuality.Mobile : PurrWaterQuality.High;
                if (q == PurrWaterQuality.High && !PurrWaterSystem.HighSupported)
                    q = PurrWaterQuality.Mobile;
                return q;
            }
        }

        void OnEnable()
        {
            if (!s_Surfaces.Contains(this))
                s_Surfaces.Add(this);
        }

        void OnDisable()
        {
            s_Surfaces.Remove(this);
            simulation?.Release();
            simulation = null;
            decalRegion?.Release();
            decalRegion = null;
        }

        /// <summary>The surface's settings to HDRP's preset of a kind of water (the component's menu, GameObject > Rendering > PURR Water Surface).</summary>
        public void ApplyPreset(PurrWaterSurfaceType type)
        {
            surfaceType = type;
            timeMultiplier = 1f;
            largeOrientation = 0f;
            largeBand0Multiplier = 1f;
            largeBand1Multiplier = 1f;
            ripples = true;
            ripplesChaos = 0.8f;
            ripplesWindSpeed = 8f;
            refractionColor = new Color(0.1f, 0.5f, 0.5f);
            maxRefractionDistance = 0.5f;
            absorptionDistance = 1.5f;
            caustics = true;
            causticsIntensity = 0.5f;
            virtualPlaneDistance = 4f;
            foam = false;
            switch (type)
            {
                case PurrWaterSurfaceType.Ocean:
                    geometry = PurrWaterGeometry.Infinite;
                    repetitionSize = 500f;
                    largeWindSpeed = 30f;
                    largeChaos = 0.85f;
                    largeCurrentSpeed = 0f;
                    scatteringColor = new Color(0f, 0.4f, 0.4f);
                    ambientScattering = 0.2f;
                    heightScattering = 0.2f;
                    displacementScattering = 0.1f;
                    tipScattering = 0.6f;
                    bodyScattering = 0.5f;
                    foam = true;
                    foamTiling = 0.15f;
                    foamSmoothness = 1f;
                    foamAmount = 0.2f;
                    caustics = false;
                    break;
                case PurrWaterSurfaceType.River:
                    geometry = PurrWaterGeometry.Quad;
                    size = new Vector2(20f, 200f);
                    repetitionSize = 75f;
                    largeWindSpeed = 17.5f;
                    largeChaos = 0.9f;
                    largeCurrentSpeed = 1.5f;
                    ripplesChaos = 0.2f;
                    scatteringColor = new Color(0f, 0.4f, 0.45f);
                    ambientScattering = 0.35f;
                    heightScattering = 0.2f;
                    displacementScattering = 0.1f;
                    tipScattering = 0.6f;
                    bodyScattering = 0.5f;
                    causticsPlaneBlendDistance = 1f;
                    volumeDepth = 5f;
                    break;
                case PurrWaterSurfaceType.Pool:
                    geometry = PurrWaterGeometry.Quad;
                    size = new Vector2(10f, 20f);
                    timeMultiplier = 0.8f;
                    ripplesWindSpeed = 5f;
                    ripplesChaos = 1f;
                    refractionColor = new Color(0.2f, 0.55f, 0.55f);
                    maxRefractionDistance = 0.35f;
                    absorptionDistance = 5f;
                    scatteringColor = new Color(0f, 0.5f, 0.6f);
                    ambientScattering = 0.6f;
                    heightScattering = 0f;
                    displacementScattering = 0f;
                    bodyScattering = 0.2f;
                    tipScattering = 0.2f;
                    causticsPlaneBlendDistance = 2f;
                    volumeDepth = 3f;
                    break;
            }
        }

        #region Spectrum (HDRP's WaterSurface.Simulation.cs)

        internal int bandCount
        {
            get
            {
                switch (surfaceType)
                {
                    case PurrWaterSurfaceType.Ocean: return ripples ? 3 : 2;
                    case PurrWaterSurfaceType.River: return ripples ? 2 : 1;
                    default: return 1;
                }
            }
        }

        static float SwellSecondPatchRatio(float maxPatchSize)
        {
            float relative = (maxPatchSize - PurrWaterConsts.k_SwellMinPatchSize) / (PurrWaterConsts.k_SwellMaxPatchSize - PurrWaterConsts.k_SwellMinPatchSize);
            return Mathf.Lerp(PurrWaterConsts.k_SwellMinRatio, PurrWaterConsts.k_SwellMaxRatio, relative);
        }

        static float NormalizeAngle(float degrees)
        {
            float a = degrees % 360f;
            return a < 0f ? a + 360f : a;
        }

        internal struct Spectrum
        {
            public Vector4 patchSizes, orientations, windSpeeds, dampeners, amplitudes, currents;
        }

        internal Spectrum EvaluateSpectrum()
        {
            var s = new Spectrum();
            const float kmh = PurrWaterConsts.k_KilometerPerHourToMeterPerSecond;
            float large = NormalizeAngle(largeOrientation);
            switch (surfaceType)
            {
                case PurrWaterSurfaceType.Ocean:
                {
                    float swell = Mathf.Clamp(repetitionSize, PurrWaterConsts.k_SwellMinPatchSize, PurrWaterConsts.k_SwellMaxPatchSize);
                    s.patchSizes = new Vector4(swell, swell / SwellSecondPatchRatio(swell), PurrWaterConsts.k_RipplesBandSize, 1f);
                    s.orientations = new Vector4(large, large, large, 0f);
                    s.windSpeeds = new Vector4(largeWindSpeed * kmh, largeWindSpeed * kmh, ripplesWindSpeed * kmh, 0f);
                    s.dampeners = new Vector4(largeChaos, largeChaos, ripplesChaos, 0f);
                    s.amplitudes = new Vector4(largeBand0Multiplier, largeBand1Multiplier, 1f, 0f);
                    s.currents = new Vector4(largeCurrentSpeed * kmh, largeCurrentSpeed * kmh, largeCurrentSpeed * kmh, 0f);
                    break;
                }
                case PurrWaterSurfaceType.River:
                {
                    float agitation = Mathf.Clamp(repetitionSize, PurrWaterConsts.k_AgitationMinPatchSize, PurrWaterConsts.k_AgitationMaxPatchSize);
                    s.patchSizes = new Vector4(agitation, PurrWaterConsts.k_RipplesBandSize, 1f, 1f);
                    s.orientations = new Vector4(large, large, 0f, 0f);
                    float wind = Mathf.Min(largeWindSpeed, PurrWaterConsts.k_AgitationMaximumWindSpeed);
                    s.windSpeeds = new Vector4(wind * kmh, ripplesWindSpeed * kmh, 0f, 0f);
                    s.dampeners = new Vector4(largeChaos, ripplesChaos, 0f, 0f);
                    s.amplitudes = new Vector4(largeBand0Multiplier, ripples ? 1f : 0f, 0f, 0f);
                    s.currents = new Vector4(largeCurrentSpeed * kmh, largeCurrentSpeed * kmh, 0f, 0f);
                    break;
                }
                default:
                    s.patchSizes = new Vector4(PurrWaterConsts.k_RipplesBandSize, 1f, 1f, 1f);
                    s.orientations = new Vector4(large, 0f, 0f, 0f);
                    s.windSpeeds = new Vector4(ripplesWindSpeed * kmh, 0f, 0f, 0f);
                    s.dampeners = new Vector4(ripplesChaos, 0f, 0f, 0f);
                    s.amplitudes = new Vector4(1f, 0f, 0f, 0f);
                    s.currents = new Vector4(largeCurrentSpeed * kmh, 0f, 0f, 0f);
                    break;
            }
            return s;
        }

        /// <summary>HDRP's maximum wave height of the surface's largest band (m).</summary>
        internal float MaxWaveHeight(in Spectrum s)
        {
            float windKmh = s.windSpeeds.x / PurrWaterConsts.k_KilometerPerHourToMeterPerSecond;
            float height = PurrWaterTables.MaxAmplitude(s.patchSizes.x, windKmh) * Mathf.Max(s.amplitudes.x, 0.01f);
            if (surfaceType == PurrWaterSurfaceType.Ocean)
                height += PurrWaterTables.MaxAmplitude(s.patchSizes.y, windKmh) * s.amplitudes.y * 0.25f;
            return height;
        }

        // HDRP's automatic distance fade per band: start = factor x patch size, distance = 4 x start
        internal void Fade(in Spectrum s, out Vector4 fadeA, out Vector4 fadeB, out float maxFadeDistance)
        {
            fadeA = Vector4.zero;
            fadeB = Vector4.one;
            maxFadeDistance = 0f;
            int bands = bandCount;
            for (int i = 0; i < bands; i++)
            {
                float factor = i == 0 ? 3f : (i == 1 ? 5f : s.patchSizes.y / PurrWaterConsts.k_RipplesBandSize);
                float start = Mathf.Max(factor * s.patchSizes[i], 1f);
                // Uot: HDRP's ripple fade started at ~patch size (~55 m) - past it the water read as a flat mirror.
                // Keep the ripples to ~1 km (mips filter them at distance).
                if (i == 2) start = Mathf.Max(start, 200f);
                float distance = 4f * start;
                fadeA[i] = -1f / distance;
                fadeB[i] = 1f - start * fadeA[i];
                maxFadeDistance = Mathf.Max(maxFadeDistance, start + distance);
            }
        }

        #endregion

        #region Mobile waves

        // four Gerstner waves standing for the spectrum: the swell's peak wavelength from the wind (Pierson-Moskowitz),
        // shorter waves around it, spread by the chaos
        internal void MobileWaves(in Spectrum s, Vector4[] waves, out Vector4 steepness)
        {
            float wind = Mathf.Max(s.windSpeeds.x, 0.5f);
            float peakOmega = 0.877f * 9.81f / wind;
            float peakLength = Mathf.Clamp(2f * Mathf.PI * 9.81f / (peakOmega * peakOmega), 2f, s.patchSizes.x * 0.5f);
            if (surfaceType == PurrWaterSurfaceType.Pool)
                peakLength = Mathf.Clamp(0.4f + ripplesWindSpeed * 0.15f, 0.5f, 3f);
            float amplitude = surfaceType == PurrWaterSurfaceType.Pool
                ? 0.004f * ripplesWindSpeed
                : MaxWaveHeight(s) * 0.5f;
            float[] lengths = { 1f, 0.62f, 0.38f, 0.23f };
            float[] shares = { 0.42f, 0.27f, 0.18f, 0.13f };
            float[] angles = { 0f, 28f, -37f, 64f };
            float chaos = surfaceType == PurrWaterSurfaceType.Pool ? ripplesChaos : largeChaos;
            steepness = Vector4.zero;
            for (int i = 0; i < 4; i++)
            {
                float angle = (s.orientations.x + angles[i] * (0.3f + chaos)) * Mathf.Deg2Rad;
                float length = peakLength * lengths[i];
                float k = 2f * Mathf.PI / length;
                float a = amplitude * shares[i];
                waves[i] = new Vector4(Mathf.Cos(angle), Mathf.Sin(angle), k, a);
                steepness[i] = Mathf.Clamp01(0.55f / Mathf.Max(k * a * 4f, 1e-4f));
            }
        }

        // the Gerstner surface's height at a water-space position (CPU, the same waves as the shader)
        internal static float GerstnerHeight(Vector4[] waves, Vector4 q, float time, Vector2 target)
        {
            Vector2 p = target;
            float height = 0f;
            for (int iteration = 0; iteration < 4; iteration++)
            {
                Vector2 d = Vector2.zero;
                height = 0f;
                for (int i = 0; i < 4; i++)
                {
                    var w = waves[i];
                    float omega = Mathf.Sqrt(9.81f * w.z);
                    float f = w.z * (w.x * p.x + w.y * p.y) - omega * time;
                    d.x += q[i] * w.w * w.x * Mathf.Cos(f);
                    d.y += q[i] * w.w * w.y * Mathf.Cos(f);
                    height += w.w * Mathf.Sin(f);
                }
                p = target - d;
            }
            return height;
        }

        #endregion

        #region Height queries

        /// <summary>
        /// The water surface's height (world y, m) at a world position, as rendered - waves included: exact for Mobile
        /// quality; High quality reads the GPU simulation back (a frame or two late; the first call answers the water level).
        /// Ask every frame for floating objects. PURR Water Decals' deformation counts on High quality (the same readback);
        /// Mobile quality answers the waves without it.
        /// </summary>
        public float GetHeight(Vector3 positionWS)
        {
            Vector2 local = WorldToLocal(positionWS);
            if (effectiveQuality == PurrWaterQuality.Mobile || simulation == null)
            {
                var s = EvaluateSpectrum();
                var waves = PurrWaterSystem.s_WavesScratch;
                MobileWaves(s, waves, out var q);
                return waterLevel + GerstnerHeight(waves, q, simulationTime, local);
            }
            return waterLevel + simulation.QueryHeight(local);
        }

        /// <summary>A world position lies in the water body (under the surface, above the volume's depth, inside a Quad's size).</summary>
        public bool IsUnderwater(Vector3 positionWS)
        {
            Vector2 local = WorldToLocal(positionWS);
            if (geometry == PurrWaterGeometry.Quad && (Mathf.Abs(local.x) > size.x * 0.5f || Mathf.Abs(local.y) > size.y * 0.5f))
                return false;
            if (geometry != PurrWaterGeometry.Infinite && positionWS.y < waterLevel - volumeDepth)
                return false;
            return positionWS.y < GetHeight(positionWS);
        }

        internal Vector2 WorldToLocal(Vector3 positionWS)
        {
            Vector3 d = positionWS - transform.position;
            Vector2 right = Right(), forward = Forward();
            return new Vector2(d.x * right.x + d.z * right.y, d.x * forward.x + d.z * forward.y);
        }

        internal Vector2 Right()
        {
            Vector3 r = transform.right;
            var v = new Vector2(r.x, r.z);
            return v.sqrMagnitude > 1e-8f ? v.normalized : Vector2.right;
        }

        internal Vector2 Forward()
        {
            Vector2 r = Right();
            return new Vector2(-r.y, r.x);
        }

        #endregion

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.2f, 0.6f, 1f, 0.8f);
            Gizmos.matrix = Matrix4x4.TRS(transform.position, Quaternion.Euler(0f, transform.eulerAngles.y, 0f), Vector3.one);
            if (geometry == PurrWaterGeometry.Quad)
            {
                Gizmos.DrawWireCube(Vector3.zero, new Vector3(size.x, 0f, size.y));
                if (underwater)
                    Gizmos.DrawWireCube(new Vector3(0f, -volumeDepth * 0.5f, 0f), new Vector3(size.x, volumeDepth, size.y));
            }
            else if (geometry == PurrWaterGeometry.Infinite)
                Gizmos.DrawWireCube(Vector3.zero, new Vector3(50f, 0f, 50f));
            Gizmos.matrix = Matrix4x4.identity;
        }
#endif
    }
}

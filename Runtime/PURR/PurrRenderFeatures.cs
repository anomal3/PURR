using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR: quality presets of PURR's render features (PURR HBAO).</summary>
    public enum PurrQuality
    {
        /// <summary>Cheapest.</summary>
        Low,
        /// <summary>Between Low and High.</summary>
        Medium,
        /// <summary>The default: real-time at 1080p.</summary>
        High,
        /// <summary>Full resolution.</summary>
        Ultra,
        /// <summary>Offline shots and stills: the most samples.</summary>
        Cinematic,
    }

    /// <summary>PURR: the quality of PURR Water surfaces.</summary>
    public enum PurrWaterQuality
    {
        /// <summary>The project's setting (surfaces), or Mobile on mobile platforms and High elsewhere (the project setting).</summary>
        Auto,
        /// <summary>Cheap: a few Gerstner waves and scrolling normal maps in one forward pass, no compute shaders, no colour copy - mobile and VR.</summary>
        Mobile,
        /// <summary>HDRP's water: an FFT ocean spectrum simulated on the GPU (up to three bands), foam from the waves' folding, caustics, refraction with absorption, screen-space reflections and the scattering of light in the waves.</summary>
        High,
    }

    /// <summary>
    /// PURR: the render features of the project (Project Settings > Graphics > URP, category PURR) - which of PURR's own
    /// passes run and their project-wide settings, as the HDRP fork's PHRR render features. Volume components (PURR
    /// Exposure, PURR Global Illumination, PURR Contact Shadows, PURR HBAO) keep the per-scene settings; a feature
    /// switched off here is off whatever the volumes say.
    /// </summary>
    [Serializable]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Categorization.CategoryInfo(Name = "PURR", Order = 0)]
    [Categorization.ElementInfo(Order = 0)]
    public class PurrRenderFeatures : IRenderPipelineGraphicsSettings
    {
        #region Version
        internal enum Version : int
        {
            Initial = 0,
        }

        [SerializeField][HideInInspector]
        Version m_Version;

        /// <summary>Current version.</summary>
        public int version => (int)m_Version;
        #endregion

        bool IRenderPipelineGraphicsSettings.isAvailableInPlayerBuild => true;

        #region SerializeFields

        [SerializeField, InspectorName("PURR Ray Tracing")]
        [Tooltip("PURR's inline ray tracing scene (DXR 1.1) for PURR GI, PURR Reflections' off-screen part, Ray-Traced Shadows and Ray-Traced Ambient Occlusion. Needs Direct3D 12 (Player Settings > Graphics APIs: Direct3D12 first, then restart the editor) or Vulkan and a GPU with ray tracing (NVIDIA RTX, AMD RX 6000+, Intel Arc). Each effect is then enabled per scene by its volume component (PURR/Global Illumination, PURR/Reflections, PURR/Ray-Traced Shadows, PURR/Ray-Traced Ambient Occlusion). Off: no acceleration structure is built and every ray-traced effect is off, whatever the volumes say.")]
        bool m_RayTracing = true;

        [SerializeField, InspectorName("PURR Sun Shadows")]
        [Tooltip("The main light's shadow resolved per pixel into URP's screen-space shadow texture before the opaque lighting (forward, Forward+, deferred): the sun shadow provider's (VGeo's clipmap) and URP's cascades together, with PURR Contact Shadows where a volume enables them. Off: URP's cascades as they are, no contact shadows.")]
        bool m_SunShadows = true;

        [SerializeField, InspectorName("Sun Shadow Detail")]
        [Tooltip("Shadow texels per screen pixel of VGeo's sun clipmap (1: one): at 2 the sharp shadow reaches twice as far from the camera and the step to a coarser level happens farther away, for more cached pages and GPU time. The range is the URP asset's shadow distance.")]
        [Range(0.5f, 4f)]
        float m_SunShadowDetail = 1f;

        [SerializeField, InspectorName("Sun Shadow Level Blend")]
        [Tooltip("Smooth steps between the sun clipmap's levels (fraction of a level blended with the next coarser one; 0: off).")]
        [Range(0f, 1f)]
        float m_SunShadowLevelBlend = 0.35f;

        [SerializeField, InspectorName("PURR HBAO")]
        [Tooltip("Horizon-based ambient occlusion where a volume enables PURR HBAO, in the slot of URP's SSAO (the renderer's Screen Space Ambient Occlusion feature steps aside for those cameras).")]
        bool m_Hbao = true;

        [SerializeField, InspectorName("HBAO Quality")]
        [Tooltip("Quality of PURR HBAO for volumes whose quality is Project: Low 2 directions x 4 steps at half resolution, Medium 3 x 5, High 4 x 6, Ultra 4 x 6 at full resolution (sharper contact occlusion), Cinematic 8 x 12 at full resolution (shots and stills).")]
        PurrQuality m_HbaoQuality = PurrQuality.High;

        [SerializeField, InspectorName("PURR Reflections")]
        [Tooltip("Reflections of the scene where a volume enables PURR Reflections: smooth surfaces trace the mirror direction through the depth buffer (last frame's colour) and PURR's ray tracing scene (needs DX12 and a GPU with ray tracing); transparent surfaces that receive them (PURR/Lit: Receive Reflections, glass) trace their frontmost layer, which depth of field then sees. Off: URP's reflection probes and PURR GI's.")]
        bool m_Reflections = true;

        [SerializeField, InspectorName("PURR Anti-Flicker")]
        [Tooltip("Specular antialiasing and the firefly filter where a volume enables PURR Anti-Flicker.")]
        bool m_AntiFlicker = true;

        [SerializeField, InspectorName("Sun Angular Diameter")]
        [Tooltip("Angular diameter of the sun (degrees) for contact-hardening penumbrae of the sun clipmap (HDRP's directional light angular diameter; URP's lights have none). 0: hard shadows.")]
        [Range(0f, 5f)]
        float m_SunAngularDiameter = 0.5f;

        [SerializeField, InspectorName("PURR Sky")]
        [Tooltip("The sky (the lighting settings' skybox material) rendered into PURR's own reflection cubemap whenever it changes, mips convolved with GGX - HDRP's sky manager: the sky of PURR GI's rays, of PURR Reflections and of URP's reflection fallback. Off: the baked default reflection of Lighting > Environment, only as current as the last lighting bake (an outdated one lit the Bistro's streets with the wrong sky: their shade 1.5 EV too dark and orange).")]
        bool m_Sky = true;

        [SerializeField, InspectorName("Sky Reflection Size")]
        [Tooltip("Face size of PURR Sky's reflection cubemap (a power of two, 32 to 512). 128: as URP's default reflection.")]
        [Range(32, 512)]
        int m_SkyReflectionSize = 128;

        [SerializeField, InspectorName("Lamp Shadow Cache")]
        [Tooltip("Shadow maps of point and spot lights that stay still are drawn once and kept (the HDRP fork's PHRR shadow cache): each camera keeps its additional light shadow atlas across frames, every light keeps its place in it, and a still light's maps are neither culled nor drawn again until the light moves or changes or a shadow caster within its range appears, disappears or moves (VGeo instances, MeshRenderers; skinned meshes in range count as moving). Per light: Cache Shadows (PURR). Play Mode and players; one atlas of the URP asset's additional light shadow resolution per Game / Scene view camera. Off: every map every frame (URP).")]
        bool m_ShadowCache = true;

        [SerializeField, InspectorName("Shadow Cache Still Frames")]
        [Tooltip("Frames a light must stay unchanged before its shadow maps are cached.")]
        [Range(1, 120)]
        int m_ShadowCacheStillFrames = 8;

        [SerializeField, InspectorName("PURR TAA")]
        [Tooltip("HDRP's temporal antialiasing for cameras whose anti-aliasing is Temporal Anti-aliasing (not STP): anti-flicker (flickering sub-pixel highlights and thin geometry keep their history), history sharpening, speed rejection, a Blackman-Harris filter of the jittered samples and HDRP's sharpening - settings in the PURR/Temporal Anti-aliasing volume component (defaults: HDRP's). The camera's TAA settings keep the jitter scale and mip bias. Off: URP's TAA (the camera's quality preset).")]
        bool m_TemporalAA = true;

        [SerializeField, InspectorName("TAA Before Depth of Field")]
        [Tooltip("HDRP's order: temporal antialiasing (PURR's or URP's, not STP) before PURR Cinematic depth of field. Blurred after TAA, out-of-focus highlights keep TAA's accumulation; blurred before it (URP's order), each frame's aliased sub-pixel highlights - a metal rim, wet glints - become bokeh discs that flicker, as TAA's neighbourhood clamp cannot tell them from change. The depth of field then keeps its sample pattern still and uses the nearest depth around each pixel at silhouettes. Off: URP's order.")]
        bool m_TaaBeforeDepthOfField = true;

        [SerializeField, InspectorName("PURR Fog")]
        [Tooltip("HDRP's fog without volumetrics where a volume enables PURR Fog: exponential height fog lit by the sky's colour in the view direction (or a constant colour), over the opaque objects and the sky before the transparent ones. Off: no fog, whatever the volumes say.")]
        bool m_Fog = true;

        [SerializeField, InspectorName("PURR Volumetric Clouds")]
        [Tooltip("HDRP's volumetric clouds where a volume enables PURR Volumetric Clouds: a cloud layer around the planet, ray marched at half or quarter resolution, lit by the main light and PURR Sky, accumulated over frames, behind the opaque objects before PURR Fog and the transparent objects. Off: no clouds, whatever the volumes say.")]
        bool m_VolumetricClouds = true;

        [SerializeField, InspectorName("PURR Subsurface Scattering")]
        [Tooltip("HDRP's screen-space subsurface scattering where a volume enables PURR Subsurface Scattering: PURR/Lit materials of Material Type Subsurface Scattering have their diffuse lighting blurred with their diffusion profile (skin, wax, marble, leaves) after the opaque objects. Off: those materials render without scattering, whatever the volumes say.")]
        bool m_SubsurfaceScattering = true;

        [SerializeField, InspectorName("PURR Path Tracing")]
        [Tooltip("Path tracing where a volume enables PURR Path Tracing: one path per pixel and frame through PURR's ray tracing scene (the sun and the local lights by shadow rays, the sky, bounces over diffuse materials), averaged over frames and restarted when the camera or the lights move; it replaces the rasterized frame. Needs PURR Ray Tracing (DX12, a GPU with ray tracing). Off: no path tracing, whatever the volumes say.")]
        bool m_PathTracing = true;

        [SerializeField, InspectorName("PURR Planar Reflections")]
        [Tooltip("HDRP's planar reflection probes: a PURR Planar Reflection Probe component's mirrored camera renders the scene reflected in its plane before each Game / Scene view camera that sees its influence box, and the surfaces inside the box take that reflection (rough ones from its blurred mips). Off: the probes do nothing.")]
        bool m_PlanarReflections = true;

        [SerializeField, InspectorName("Light Radius Specular")]
        [Tooltip("Point and spot lights light specular highlights as spheres of their radius (the light's Radius / Baked Shadow Radius, Light.shapeRadius) instead of points: the specular lobe widens by the angle the sphere subtends (UE's source radius, HDRP's max smoothness). Highlights of small lamps on smooth glass and metal get the lamp's size and stop sparkling as the camera moves. Forward and Forward+; lights of radius 0 stay punctual.")]
        bool m_LightRadiusSpecular = true;

        [SerializeField, InspectorName("Specular Horizon Occlusion")]
        [Tooltip("Reflections (sky, PURR GI's, reflection probes, PURR Reflections) fade where a normal map turns them below the surface's geometric horizon (HDRP Lit's horizon occlusion; 1: HDRP's Horizon Fade default, 0: off). Without it the lower lips of a wall's normal-mapped joints mirror what lies behind the wall - bright lines on walls in the shade. Forward, Forward+ and deferred URP Lit, PURR/Lit, Shader Graph Lit, VGeo's resolves.")]
        [Range(0f, 1f)]
        float m_HorizonOcclusion = 1f;

        [SerializeField, InspectorName("Back Face Shadowing")]
        [Tooltip("Geometry facing away from a light is in its own shadow whatever its normal map says, faded out over this much of N.L below 0 (0: off). Shadow maps hold no occluder for a surface's own back face, so the normal-mapped details of a wall facing away from the sun (the upper lips of its joints) lit up in its own shade - bright lines. Main light and point / spot lights; forward, Forward+ (deferred lighting has no vertex normal).")]
        [Range(0f, 0.5f)]
        float m_BackFaceShadowing = 0.1f;

        [SerializeField, InspectorName("Multi-Bounce AO")]
        [Tooltip("The occlusion of ambient light (material AO, PURR HBAO / SSAO) on the diffuse part with HDRP's multi-bounce approximation (GTAOMultiBounce of the diffuse colour): light bounced inside an occluded crevice brightens it the more, the brighter the surface. Off: URP's plain occlusion, which darkens corners, kerbs and joints of light walls more than HDRP. Reflections keep the plain occlusion. Forward, Forward+ and deferred URP Lit, PURR/Lit, Shader Graph Lit, VGeo's resolves.")]
        bool m_MultiBounceAO = true;

        [SerializeField, InspectorName("HDRP Lit BRDF")]
        [Tooltip("The specular of HDRP's Lit shader instead of URP's approximations made for phones: the preintegrated GGX reflectance for reflections of the surroundings (URP's are up to twice too bright at grazing angles: rough paint, stone and wood get the pale sheen of plastic), GGX with height-correlated Smith and Schlick for the highlights of lights (URP's are up to 10 times too weak under a low sun), the energy rough metals lose between their microfacets, rough reflections leaning towards the normal. URP Lit, PURR/Lit, Terrain Lit, Shader Graph Lit, VGeo's resolves. Off, and always on mobile: URP's formulas.")]
        bool m_LitBrdf = true;

        [SerializeField, InspectorName("Sky Reflection Occlusion")]
        [Tooltip("Reflections of the sky dim where the baked light (Adaptive Probe Volumes, lightmaps) says less of the sky is seen: a courtyard, a hangar's gate, the shade under trees mirrored the open sky (0: off). Only the sky's share where no reflection probe reaches; the URP asset's Probe Blending must be on (without it every object has one cubemap and the sky cannot be told from a probe).")]
        [Range(0f, 1f)]
        float m_SkyReflectionOcclusion = 1f;

        [SerializeField, InspectorName("PURR Skinning")]
        [Tooltip("Skinned meshes with a PURR Skinned Mesh component are skinned by PURR's compute shader from a compact vertex format (32 bytes per vertex, sparse blend shapes, only the active ones) and drawn as a traditional mesh with per-vertex motion vectors. Off: their SkinnedMeshRenderers render as usual.")]
        bool m_Skinning = true;

        [SerializeField, InspectorName("GI Half Resolution")]
        [Tooltip("Experimental: PURR GI's probe lookup for the opaque lighting (diffuse and rough reflections) once per 2 x 2 pixels after the depth normals prepass, interpolated by depth and normal (the HDRP fork's half-resolution resolve); edges look the probes up per pixel. Forward rendering, Game and Scene view cameras. With depth priming the per-pixel lookup costs ~0.1 ms at 1080p in the Bistro (RTX 3060) - off by default, as in the HDRP fork. Without depth priming every overdrawn fragment looks the probes up (7 ms in the café's opaque pass): use Depth Priming Mode Forced on the renderer.")]
        bool m_GIHalfResolution = true;

        [SerializeField, InspectorName("Frame Generation (FSR 3.1)")]
        [Tooltip("AMD FSR 3.1 frame generation in Windows x64 / Direct3D 12 players (PURR's FrameGen folder: FrameGenPlugin.dll hooks the player's swap chain, the main camera's depth, motion vectors and HUD-less frame go to FSR, presets, even pacing, NVIDIA Reflex / AMD Anti-Lag 2; settings: Project Settings > Frame Generation). Needs com.unity.ugui. Off: the plugin DLLs stay out of builds and nothing starts. Editor: no-op.")]
        bool m_FrameGeneration = false;

        [SerializeField, InspectorName("PURR Water")]
        [Tooltip("HDRP's water surfaces: PURR Water Surface components (GameObject > Rendering > PURR Water Surface: ocean, river, pool) are simulated and drawn after the opaque objects, before the transparent ones. Off: the surfaces are not drawn.")]
        bool m_Water = true;

        [SerializeField, InspectorName("Water Quality")]
        [Tooltip("The quality of water surfaces whose Quality is Auto. Auto: Mobile on Android, iOS and Quest (and where compute shaders are missing), High elsewhere. Mobile: Gerstner waves and scrolling normal maps in one pass, no colour copy (~0.2 ms on a Quest 3 for a full-screen ocean). High: HDRP's FFT simulation, foam, caustics, refraction, screen-space reflections (~0.6-1 ms at 1080p on an RTX 3060).")]
        PurrWaterQuality m_WaterQuality = PurrWaterQuality.Auto;

        [SerializeField, InspectorName("PURR Underwater")]
        [Tooltip("The view from below the surface of a PURR Water Surface: the water's absorption and scattering along the view, caustics on what is underwater, the surface seen from below with its window of refraction, light shafts and a wobble (PURR/Underwater volume component for the look). Per pixel, so the water line cuts through the picture when the camera is half submerged. Off: no underwater effect.")]
        bool m_Underwater = true;

        [SerializeField, InspectorName("PURR Water Drops")]
        [Tooltip("Drops of water running down the lens: after the camera comes out of a PURR Water Surface, or where a PURR/Water Drops volume component (or PurrWaterDrops.intensity from a script) asks for them (rain, spray). Off: no drops.")]
        bool m_WaterDrops = true;

        [SerializeField, InspectorName("PURR Water Decals")]
        [Tooltip("HDRP's water decals: PURR Water Decal components deform the PURR Water Surfaces with Deformation on and leave foam on those with Foam on, in a region around the main camera (the surface's Decal Region Size). Off: no decal is rendered and the surfaces keep their waves only.")]
        bool m_WaterDecals = true;
        [SerializeField, InspectorName("PURR Distortion")]
        [Tooltip("HDRP's distortion: transparent materials with Distortion on (PURR/Unlit, PURR/Lit; HDRP's DistortionVectors pass) draw screen offsets and a blur amount into a distortion buffer after the transparent objects, then the camera's colour is shifted by them, blurred from its mips where the blur asks for it (heat haze, shock waves, refraction of glass). Game and Scene view cameras, no MSAA or XR. ~0.15 ms at 1080p every frame (the colour copy, its mips and the full-screen pass), even with no distortion on screen. Off: distortion materials draw nothing.")]
        bool m_Distortion = true;

        #endregion

        #region Data Accessors

        /// <summary>PURR's inline ray tracing scene (GI, reflections, RT shadows, RTAO) where the GPU supports it.</summary>
        public bool rayTracing { get => m_RayTracing; set => this.SetValueAndNotify(ref m_RayTracing, value); }

        /// <summary>PURR Water Surfaces are simulated and drawn.</summary>
        public bool water { get => m_Water; set => this.SetValueAndNotify(ref m_Water, value); }

        /// <summary>The quality of water surfaces whose Quality is Auto.</summary>
        public PurrWaterQuality waterQuality { get => m_WaterQuality; set => this.SetValueAndNotify(ref m_WaterQuality, value); }

        /// <summary>The underwater view of PURR Water Surfaces.</summary>
        public bool underwater { get => m_Underwater; set => this.SetValueAndNotify(ref m_Underwater, value); }

        /// <summary>Water drops on the lens.</summary>
        public bool waterDrops { get => m_WaterDrops; set => this.SetValueAndNotify(ref m_WaterDrops, value); }

        /// <summary>PURR Water Decals deform the water surfaces and leave foam on them.</summary>
        public bool waterDecals { get => m_WaterDecals; set => this.SetValueAndNotify(ref m_WaterDecals, value); }
        /// <summary>HDRP's distortion: the DistortionVectors pass of transparent materials applied to the camera's colour.</summary>
        public bool distortion { get => m_Distortion; set => this.SetValueAndNotify(ref m_Distortion, value); }

        /// <summary>The main light's shadow resolved per pixel (provider + cascades + contact shadows).</summary>
        public bool sunShadows { get => m_SunShadows; set => this.SetValueAndNotify(ref m_SunShadows, value); }

        /// <summary>Shadow texels per screen pixel of VGeo's sun clipmap.</summary>
        public float sunShadowDetail { get => m_SunShadowDetail; set => this.SetValueAndNotify(ref m_SunShadowDetail, Mathf.Clamp(value, 0.5f, 4f)); }

        /// <summary>Smooth steps between the sun clipmap's levels (fraction of a level).</summary>
        public float sunShadowLevelBlend { get => m_SunShadowLevelBlend; set => this.SetValueAndNotify(ref m_SunShadowLevelBlend, Mathf.Clamp01(value)); }

        /// <summary>PURR HBAO where a volume enables it.</summary>
        public bool hbao { get => m_Hbao; set => this.SetValueAndNotify(ref m_Hbao, value); }

        /// <summary>Quality of PURR HBAO for volumes whose quality is Project.</summary>
        public PurrQuality hbaoQuality { get => m_HbaoQuality; set => this.SetValueAndNotify(ref m_HbaoQuality, value); }

        /// <summary>PURR Reflections where a volume enables them.</summary>
        public bool reflections { get => m_Reflections; set => this.SetValueAndNotify(ref m_Reflections, value); }

        /// <summary>PURR Anti-Flicker where a volume enables it.</summary>
        public bool antiFlicker { get => m_AntiFlicker; set => this.SetValueAndNotify(ref m_AntiFlicker, value); }

        /// <summary>Angular diameter of the sun (degrees) for contact-hardening penumbrae.</summary>
        public float sunAngularDiameter { get => m_SunAngularDiameter; set => this.SetValueAndNotify(ref m_SunAngularDiameter, Mathf.Clamp(value, 0f, 5f)); }

        /// <summary>PURR Sky: the skybox rendered into PURR's own reflection cubemap (else the baked default reflection).</summary>
        public bool sky { get => m_Sky; set => this.SetValueAndNotify(ref m_Sky, value); }

        /// <summary>Face size of PURR Sky's reflection cubemap.</summary>
        public int skyReflectionSize { get => m_SkyReflectionSize; set => this.SetValueAndNotify(ref m_SkyReflectionSize, Mathf.Clamp(value, 32, 512)); }

        /// <summary>Cached shadow maps of still point and spot lights (PURR shadow cache).</summary>
        public bool shadowCache { get => m_ShadowCache; set => this.SetValueAndNotify(ref m_ShadowCache, value); }

        /// <summary>Frames a light must stay unchanged before its shadow maps are cached.</summary>
        public int shadowCacheStillFrames { get => m_ShadowCacheStillFrames; set => this.SetValueAndNotify(ref m_ShadowCacheStillFrames, Mathf.Clamp(value, 1, 120)); }

        /// <summary>HDRP's temporal antialiasing (PURR TAA) for cameras using TAA.</summary>
        public bool temporalAA { get => m_TemporalAA; set => this.SetValueAndNotify(ref m_TemporalAA, value); }

        /// <summary>Temporal antialiasing before PURR Cinematic depth of field (HDRP's order).</summary>
        public bool taaBeforeDepthOfField { get => m_TaaBeforeDepthOfField; set => this.SetValueAndNotify(ref m_TaaBeforeDepthOfField, value); }

        /// <summary>A/B switch of TAA Before Depth of Field for tools (the settings' setters throw in Play Mode from outside).</summary>
        public static bool taaBeforeDepthOfFieldEnabled = true;

        /// <summary>
        /// With TAA before PURR Cinematic depth of field: the history weight of the depth of field's result where the
        /// neighbourhood is out of focus (the silhouettes' band of TAA-jittered depth stops flickering); 0: off.
        /// </summary>
        public static float depthOfFieldStabilization = 0.85f;

        /// <summary>
        /// The depth of field's stabilization: how far (fraction of the colour) its history may stray from this frame's 3x3
        /// range where the blur is large (2..8 px CoC ramps it in); 0: the plain range.
        /// </summary>
        public static float depthOfFieldStabilizationMargin = 0.15f;

        /// <summary>The depth of field's stabilization: the history weight where the pixel stands still (under 0.5 px per frame).</summary>
        public static float depthOfFieldStabilizationStill = 0.95f;

        /// <summary>PURR Fog where a volume enables it.</summary>
        public bool fog { get => m_Fog; set => this.SetValueAndNotify(ref m_Fog, value); }

        /// <summary>PURR Volumetric Clouds where a volume enables them.</summary>
        public bool volumetricClouds { get => m_VolumetricClouds; set => this.SetValueAndNotify(ref m_VolumetricClouds, value); }

        /// <summary>PURR Subsurface Scattering where a volume enables it.</summary>
        public bool subsurfaceScattering { get => m_SubsurfaceScattering; set => this.SetValueAndNotify(ref m_SubsurfaceScattering, value); }

        /// <summary>PURR Path Tracing where a volume enables it.</summary>
        public bool pathTracing { get => m_PathTracing; set => this.SetValueAndNotify(ref m_PathTracing, value); }

        /// <summary>PURR Planar Reflection Probes capture and are sampled.</summary>
        public bool planarReflections { get => m_PlanarReflections; set => this.SetValueAndNotify(ref m_PlanarReflections, value); }

        /// <summary>PURR GI's lookup for the opaque lighting at half resolution.</summary>
        public bool giHalfResolution { get => m_GIHalfResolution; set => this.SetValueAndNotify(ref m_GIHalfResolution, value); }

        /// <summary>AMD FSR 3.1 frame generation in Windows D3D12 players (PURR's FrameGen folder).</summary>
        public bool frameGeneration { get => m_FrameGeneration; set => this.SetValueAndNotify(ref m_FrameGeneration, value); }

        /// <summary>PURR Skinned Mesh components skin in compute.</summary>
        public bool skinning { get => m_Skinning; set => this.SetValueAndNotify(ref m_Skinning, value); }

        /// <summary>Specular horizon occlusion strength (HDRP's Horizon Fade; 0: off).</summary>
        public float horizonOcclusion { get => m_HorizonOcclusion; set => this.SetValueAndNotify(ref m_HorizonOcclusion, Mathf.Clamp01(value)); }

        /// <summary>Back face shadowing: N.L range (below 0) over which geometry facing away from a light fades into shadow; 0 off.</summary>
        public float backFaceShadowing { get => m_BackFaceShadowing; set => this.SetValueAndNotify(ref m_BackFaceShadowing, Mathf.Clamp(value, 0f, 0.5f)); }

        /// <summary>A/B switch of Back Face Shadowing for tools (the settings' setters throw in Play Mode from outside).</summary>
        public static bool backFaceShadowingEnabled = true;

        /// <summary>A/B switch of Specular Horizon Occlusion for tools (the settings' setters throw in Play Mode from outside).</summary>
        public static bool horizonOcclusionEnabled = true;

        /// <summary>The diffuse occlusion with HDRP's multi-bounce approximation.</summary>
        public bool multiBounceAO { get => m_MultiBounceAO; set => this.SetValueAndNotify(ref m_MultiBounceAO, value); }

        /// <summary>A/B switch of Multi-Bounce AO for tools (the settings' setters throw in Play Mode from outside).</summary>
        public static bool multiBounceAOEnabled = true;

        /// <summary>HDRP Lit's specular (preintegrated GGX, Smith-GGX highlights, energy compensation) instead of URP's approximations.</summary>
        public bool litBrdf { get => m_LitBrdf; set => this.SetValueAndNotify(ref m_LitBrdf, value); }

        /// <summary>A/B switch of HDRP Lit BRDF for tools (the settings' setters throw in Play Mode from outside).</summary>
        public static bool litBrdfEnabled = true;

        /// <summary>How much reflections of the sky dim where the baked light sees less of it (0: off).</summary>
        public float skyReflectionOcclusion { get => m_SkyReflectionOcclusion; set => this.SetValueAndNotify(ref m_SkyReflectionOcclusion, Mathf.Clamp01(value)); }

        /// <summary>A/B switch of Sky Reflection Occlusion for tools (the settings' setters throw in Play Mode from outside).</summary>
        public static bool skyReflectionOcclusionEnabled = true;

        /// <summary>A/B switch of Light Radius Specular for tools (the settings' setters throw in Play Mode from outside).</summary>
        public static bool lightRadiusSpecularEnabled = true;

        /// <summary>Point and spot lights' specular from spheres of their radius.</summary>
        public bool lightRadiusSpecular { get => m_LightRadiusSpecular; set => this.SetValueAndNotify(ref m_LightRadiusSpecular, value); }

        #endregion

        static readonly PurrRenderFeatures s_Default = new PurrRenderFeatures();

        // every PURR feature off: URP's own passes (comparisons against stock URP)
        static readonly PurrRenderFeatures s_StockUrp = new PurrRenderFeatures
        {
            m_SunShadows = false, m_Hbao = false, m_Reflections = false, m_AntiFlicker = false, m_Sky = false, m_ShadowCache = false,
            m_TemporalAA = false, m_TaaBeforeDepthOfField = false, m_Fog = false, m_VolumetricClouds = false, m_SubsurfaceScattering = false, m_PlanarReflections = false, m_LightRadiusSpecular = false, m_HorizonOcclusion = 0f,
            m_BackFaceShadowing = 0f, m_MultiBounceAO = false, m_LitBrdf = false, m_SkyReflectionOcclusion = 0f, m_Skinning = false, m_GIHalfResolution = false, m_SunAngularDiameter = 0f,
            m_RayTracing = false, m_PathTracing = false, m_Water = false, m_Underwater = false, m_WaterDrops = false, m_WaterDecals = false,
            m_Distortion = false, // PURR Distortion
        };

        /// <summary>
        /// Tools and comparisons: every PURR render feature reads as off (URP's shadows, SSAO, TAA and reflection probes; no
        /// PURR fog, sky capture, skinning, shadow cache) whatever the project's settings say - not saved. PURR's volume
        /// components (GI, exposure, the depth of field's PURR Cinematic mode) are the volumes' to switch.
        /// </summary>
        public static bool stockUrp;

        /// <summary>The project's PURR render features (defaults when the pipeline's graphics settings have none yet).</summary>
        public static PurrRenderFeatures Current =>
            stockUrp ? s_StockUrp :
            GraphicsSettings.TryGetRenderPipelineSettings<PurrRenderFeatures>(out var settings) && settings != null ? settings : s_Default;
    }
}

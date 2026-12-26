using UnityEngine;

namespace VGeo
{
    /// <summary>Visualisation modes of the GPU-driven path (shown in the Scene View overlay).</summary>
    public enum VgDebugView
    {
        None = 0,
        Triangles = 1,
        Clusters = 2,
        Groups = 3,
        LodLevel = 4,
        Instances = 5,
        Materials = 6,
    }

    /// <summary>P1: how visibility-buffer cameras draw opaque lit materials (VirtualGeometrySettings.directRaster).</summary>
    public enum VgDirectRaster
    {
        /// <summary>The visibility buffer and its per-material resolve.</summary>
        Off,
        /// <summary>Large-triangle clusters through the material's own passes, dense clusters through the visibility buffer.</summary>
        Hybrid,
        /// <summary>Every cluster through the material's own passes (vertex expansion).</summary>
        All,
    }

    /// <summary>How the sun's shadow uses VGeo's clipmap (URP: PURR Sun Shadows' provider; HDRP: the PHRR fork's lighting).</summary>
    public enum VgSunClipmapMode
    {
        /// <summary>No clipmap: the pipeline's sun cascades only (URP's main light cascades).</summary>
        Off = 0,
        /// <summary>The sun's shadow comes from the clipmap (VG casters); the cascades only where no page is resident.</summary>
        Clipmap = 1,
        /// <summary>The darker of the clipmap and the pipeline's sun cascades (MeshRenderer casters stay in the cascades).
        /// Named after the HDRP fork where it began; the serialized value is unchanged.</summary>
        [InspectorName("Min With Cascades")]
        MinWithHdrp = 2,
    }

    /// <summary>Which camera-visible region keeps shadow casters alive in receiver culling (M6).</summary>
    public enum VgShadowReceiverCulling
    {
        /// <summary>Every caster inside the split's frustum is rendered.</summary>
        Off = 0,
        /// <summary>Casters must shadow some point on a camera view ray between the near plane and the opaque depth (safe for transparent receivers and volumetric fog).</summary>
        VisibleVolume = 1,
        /// <summary>Casters must shadow a visible opaque surface. Faster; shadows on transparent surfaces and in volumetric fog may miss casters.</summary>
        VisibleSurfaces = 2,
    }

    /// <summary>Which feature set the settings run with (VirtualGeometrySettings.platformProfile).</summary>
    public enum VgPlatformProfile
    {
        /// <summary>Mobile on Android / iOS / visionOS players (and in the editor while one of them is the build target), desktop elsewhere.</summary>
        Auto = 0,
        /// <summary>The settings as they are.</summary>
        Desktop = 1,
        /// <summary>The mobile profile everywhere (testing it in the editor or on desktop GPUs).</summary>
        Mobile = 2,
    }

    /// <summary>
    /// The mobile profile (Quest, Android, iOS): what replaces the desktop values there. The desktop-only features (the
    /// visibility buffer and what builds on it, the software raster, virtual shadow maps, the sun clipmap, the terrain
    /// virtual texture) are always off in it - cameras draw VG through the materials' own passes (pulled vertices or the
    /// expansion), which tiled mobile GPUs and XR handle like any mesh.
    /// </summary>
    [System.Serializable]
    public sealed class VgMobileSettings
    {
        [Tooltip("Maximum projected simplification error in pixels (mobile; XR: pixels of the eye texture). Quest 2, rock scene: 2 px 16.0 ms GPU, 3 px 12.9 ms (38 % fewer triangles, slightly more faceted without normal maps), 4 px 11.7 ms.")]
        [Range(0.25f, 16f)] public float pixelError = 3f;
        [Tooltip("Maximum projected simplification error in shadow-map texels (mobile). Quest 2, world scene: 3 -> 6 texels cut the shadow casters' triangles by a third (-1.5 ms in a heavy view).")]
        [Range(0.25f, 32f)] public float shadowTexelError = 6f;
        [Tooltip("Shadow map resolution assumed for shadow LOD selection (mobile).")]
        public int shadowResolution = 1024;
        [Tooltip("Grass density LOD start (m, mobile; 0 = off).")]
        public float densityLodStart = 12f;
        [Tooltip("Small-triangle culling (mobile: no TAA there; off automatically with MSAA).")]
        public bool smallTriangleCulling = true;
        [Tooltip("Shadow receiver culling (mobile): its compute work per split against the casters it saves.")]
        public VgShadowReceiverCulling shadowReceiverCulling = VgShadowReceiverCulling.VisibleSurfaces;
        [Tooltip("GPU page pool budget in MB (mobile).")]
        [Range(16, 2000)] public int streamingPoolMB = 192;
        [Tooltip("Upload budget per frame in MB (mobile).")]
        [Range(0.5f, 64f)] public float streamingUploadMBPerFrame = 4f;
        [Tooltip("Page loads in flight (mobile).")]
        [Range(4, 256)] public int streamingLoadsInFlight = 16;
        [Tooltip("Vertices in the per-frame expansion arena (mobile, 48 bytes each).")]
        public int arenaVertexCapacity = 1 << 20;
        [Tooltip("Indices in the per-frame expansion arena (mobile, 4 bytes each).")]
        public int arenaIndexCapacity = 6 << 20;
        [Tooltip("Visible clusters per view (mobile).")]
        public int visibleClusterCapacity = 1 << 16;
        [Tooltip("BVH node work items per view (mobile).")]
        public int nodeQueueCapacity = 1 << 18;
        [Tooltip("Group work items per view (mobile).")]
        public int groupItemCapacity = 1 << 17;
        [Tooltip("Visible shadow clusters per frame over all shadow splits (mobile).")]
        public int shadowRecordCapacity = 1 << 18;
        [Tooltip("Views (cameras, cascades, faces) per rendered frame (mobile).")]
        public int maxViewsPerFrame = 16;
        [Tooltip("Pulled material variants (mobile). Off: the expansion writes plain vertices once per view. Quest 2 (rock scene): " +
                 "pulled saves 1.9 ms of compute but its vertex decode in every pass (tiled GPUs run the vertex stage for binning " +
                 "and rendering) costs 3 ms - 1.1 ms slower per frame.")]
        public bool pulledMaterials = false;
    }

    /// <summary>
    /// Project-wide virtual geometry settings. Put an asset named "VirtualGeometrySettings" in a
    /// Resources folder to override the defaults (Assets/Create/VGeo/Settings).
    /// </summary>
    [CreateAssetMenu(menuName = "VGeo/Settings", fileName = "VirtualGeometrySettings")]
    [Icon(VgIcons.Settings)]
    public sealed class VirtualGeometrySettings : ScriptableObject
    {
        [Header("Platform")]
        [Tooltip("Auto: the mobile profile below on Android / iOS / visionOS (Quest included; in the editor while one of them is the build target), these settings elsewhere. Desktop / Mobile: that one everywhere.")]
        public VgPlatformProfile platformProfile = VgPlatformProfile.Auto;
        [Tooltip("What the mobile profile uses instead of the values below; the desktop-only features are off in it.")]
        public VgMobileSettings mobile = new VgMobileSettings();

        [Header("Quality")]
        [Tooltip("Maximum projected simplification error in pixels for camera views.")]
        [Range(0.25f, 16f)] public float pixelError = 1f;
        [Tooltip("Maximum projected simplification error in shadow-map texels.")]
        [Range(0.25f, 32f)] public float shadowTexelError = 2f;
        [Tooltip("Shadow casters are never finer than the camera needs them: the coarser of the shadow-texel LOD and the camera's pixel-error LOD. Keeps distant casters of long low-sun cascades cheap (Unity Terrain's shadows use camera LOD too).")]
        public bool shadowCameraLod = true;
        [Tooltip("M11: casters of directional shadow splits must lie in the camera's frustum extruded toward the light (like Unity's shadow caster culling). HDRP's ray tracing 'Extend Shadow Culling' (HDRP only) removes that bound from the split planes.")]
        public bool shadowCasterFrustum = true;
        [Tooltip("Cull the shadow splits of a camera (receiver culling on) in one set of dispatches instead of one sequence per split (M9 follow-up; ~17 dependent dispatches per split otherwise).")]
        public bool batchShadowCulling = true;
        [Tooltip("Shaders besides PURR/Lit, URP Lit and HDRP/Lit whose shadows may use the vertex-pulled shadow raster: opaque shaders (e.g. Shader Graphs) that do not move vertices. Alpha-tested / displaced materials are still excluded by their keywords.")]
        public string[] shadowRasterShaders = new string[0];
        [Tooltip("M10: materials whose shader has a generated VG variant (Shader Graphs and hand-written URP shaders such as URP Lit / Simple Lit / Unlit, see Tools > VGeo > Generate Shader Variants) draw every pass with vertices pulled from the page pool, with per-instance object matrices, instead of the world-space vertex expansion.")]
        public bool pulledMaterials = true;
        [Tooltip("M10: instances of transparent materials get their own draw (sorted back to front by the pipeline like MeshRenderers) up to this count; further ones share one draw per material (unsorted).")]
        public int maxSortedTransparentInstances = 256;
        [Tooltip("M11: in visibility-buffer views, Shader Graph materials with alpha clip or a vertex graph (foliage, wind) rasterise into the visibility buffer with their own pass and are shaded once per pixel by the resolve. Off = they draw through their pulled passes (depth prepass + GBuffer).")]
        public bool programmableRaster = true;
        [Tooltip("M11: the programmable raster also writes hardware barycentrics (D3D12 / Vulkan / Metal, DXC): the resolve of foliage takes them and the raster depth instead of evaluating the vertex graph's moved positions (wind) at the three corners of every pixel and intersecting them.")]
        public bool barycentricRaster = true;
        [Tooltip("M11: with barycentricRaster, the programmable raster of graphs that move vertices (wind, time) also writes each pixel's motion vector from the vertex graph at the previous frame's time and SpeedTree wind: swaying foliage gets motion vectors (TAA, motion blur) instead of camera motion only.")]
        public bool rasterMotionVectors = true;
        [Tooltip("M11: instances (pivot) within this camera distance (m) get the motion of their animated vertices; farther, wind moves foliage by less than a pixel per frame and it keeps camera / object motion (no second vertex graph evaluation).")]
        public float rasterMotionDistance = 60f;
        [Tooltip("M11 density LOD: instances flagged for it (terrain details) are thinned out beyond this distance from the camera (m): a fraction (start / distance)^exponent survives, the survivors grow to keep the covered area. 0 = off.")]
        public float densityLodStart = 25f;
        [Tooltip("M11 density LOD: 2 keeps the number of instances per screen area roughly constant (like a LOD keeps the triangle size); 3 thins faster (the default: grass shaders fade out with distance anyway).")]
        [Range(0.5f, 4f)] public float densityLodExponent = 3f;
        [Tooltip("M11 density LOD: the largest growth of a surviving instance (coverage compensation); beyond it the density falls.")]
        [Range(1f, 4f)] public float densityLodMaxScale = 2f;
        [Tooltip("M11 density LOD: part of its vanishing distance over which an instance shrinks to nothing (no popping).")]
        [Range(0.01f, 1f)] public float densityLodFade = 0.25f;
        [Tooltip("M11: SpeedTree 8 materials of instances with wind parameters (terrain trees) sway in the scene's directional WindZones (SpeedTree's wind update re-implemented; Unity's own is internal). Off = virtual geometry trees are static.")]
        public bool speedTreeWind = true;
        [Tooltip("Shadow map resolution assumed for shadow LOD selection (per cascade / face).")]
        public int shadowResolution = 2048;
        [Tooltip("Rendering layer mask of every virtual geometry draw (renderer features and passes that filter renderers by rendering layer, light layers). All layers by default; URP projects usually want their renderers' default (1).")]
        public uint renderingLayerMask = 0xFFFFFFFFu;

        [Header("Triangle culling (M-B)")]
        [Tooltip("Camera views write only the triangles of their expanded / pulled clusters that face the camera and lie in its frustum (per-triangle test in the expansion, compacted per material; Unity's com.unity.virtualmesh does the same). Fewer triangles reach the rasteriser - tiled mobile GPUs bin every one. Single-sided materials lose their back faces; vertex-animated materials (wind, vertex graphs) are never culled per triangle.")]
        public bool triangleCulling = true;
        [Tooltip("With triangle culling: also drop triangles that cover no pixel centre (they produce no fragment). Off automatically with MSAA or URP's TAA on the camera (their samples lie off the pixel centres); leave it off with other jittered anti-aliasing.")]
        public bool smallTriangleCulling = false;

        [Header("Visibility buffer (M3)")]
        [Tooltip("Main cameras rasterise VG into a visibility buffer and shade it with a per-material resolve inside the pipeline's own passes (HDRP: deferred GBuffer; URP: GBuffer in deferred renderers, the opaque pass in forward / Forward+ renderers, plus URP's depth prepasses). Off = every view uses vertex expansion.")]
        public bool visibilityBuffer = true;
        [Tooltip("Cameras per rendered frame that can use the visibility buffer (each keeps its own visible-cluster list: 16 bytes x visible cluster capacity).")]
        [Range(1, 8)] public int maxVisibilityBufferCameras = 4;
        [Tooltip("Resolve tile list capacity as a multiple of the screen's 8x8 tile count (tiles containing several materials use several entries).")]
        [Range(1, 16)] public int resolveTileListFactor = 4;
        [Tooltip("How visibility-buffer cameras draw opaque lit materials (PURR/Lit, URP Lit; HDRP/Lit in the HDRP fork - no alpha test, displacement or depth offset). Off: the visibility buffer. Hybrid: clusters whose triangles cover more than 'Direct Triangle Pixels' go through the material's own passes (URP: depth prepass + opaque / GBuffer pass; HDRP: depth prepass + GBuffer; vertex expansion), dense clusters keep the visibility buffer, whose resolve decodes the triangle again in every pixel. All: every cluster of those materials is expanded (a camera that sees no other visibility-buffer material skips the visibility buffer; occlusion culling for them only on URP, with 'Occlusion Expanded'). Alpha-clipped / vertex-animated graphs (foliage) and resolve overrides (terrain) always keep the visibility buffer.")]
        public VgDirectRaster directRaster = VgDirectRaster.Hybrid;
        [Tooltip("Hybrid direct raster: projected area per triangle (pixels, of the cluster's bounding circle) above which a cluster is drawn directly.")]
        [Range(1f, 4096f)] public float directTrianglePixels = 16f;

        [Header("Shadow pages (M13): virtual shadow maps and the page pool")]
        [Tooltip("HDRP only (the pool below serves the sun clipmap on URP too). Shadow maps of VG casters are cached in 128 x 128 pages: only pages whose casters moved, appeared or were never rendered are rasterised again, the rest is copied into HDRP's shadow atlas. Applies to every-frame lights whose splits use receiver culling and the shadow raster; alpha-tested / animated VG materials, skinned meshes and MeshRenderers still render every frame.")]
        public bool virtualShadowMaps = false; // M13: off until validated in the editor (see Milestones.md)
        [Tooltip("Physical pages of the shadow page pool (64 KB each; 2048 = 128 MB): the sun clipmap's pages (URP and HDRP) and the virtual shadow maps' (HDRP).")]
        [Range(256, 8192)] public int vsmPoolPages = 2048;
        [Tooltip("Frames a cached page may go unused before its physical page is reused.")]
        [Range(8, 1200)] public int vsmPageMaxAge = 240;
        [Tooltip("The pool grows up to this many pages when one frame needs most of it (the sun clipmap at 4K or a high shadow detail). A pool short of pages gives pages the frame does not need back after fewer frames instead of starting over.")]
        [Range(256, 8192)] public int vsmPoolMaxPages = 4096;

        [Header("Sun shadow clipmap")]
        [Tooltip("The sun's shadow from VGeo's own clipmap of cached 128 x 128 pages (levels of doubling size around the camera, texel about one pixel). URP: the main light's shadow through PURR Sun Shadows (render feature, Project Settings > Graphics > URP > PURR); HDRP: the PHRR fork's lighting. Clipmap: replaces the sun's cascades for the main camera (VG casters with plain materials and alpha-tested ones with an alpha mask; other VG materials and MeshRenderers cast no sun shadow). Min With Cascades: the darker of the clipmap and the cascades (URP's main light cascades), which then keep only what the pages cannot draw (MeshRenderers, VG materials without a mask).")]
        public VgSunClipmapMode sunShadowClipmap = VgSunClipmapMode.Off;
        [Range(1, 16)] public int sunClipmapLevels = 12;
        [Tooltip("Texels per level side (multiple of 128; the page-raster target is this size, R8).")]
        [Range(1024, 8192)] public int sunClipmapResolution = 8192;
        [Tooltip("Texel size of the finest level in metres (level k: x 2^k).")]
        [Range(0.0005f, 0.1f)] public float sunClipmapTexel0 = 0.004f;
        [Tooltip("Texels per pixel footprint: 1 = a texel about the size of a pixel, 2 = texels twice as large (4x fewer pages).")]
        [Range(0.25f, 8f)] public float sunClipmapLodBias = 1f;
        [Tooltip("Pages rendered per frame at most (the rest follow in later frames; lookups use coarser levels meanwhile).")]
        [Range(16, 4096)] public int sunClipmapPageBudget = 512;
        [Tooltip("Slope-scaled depth bias of the page raster (like a shadow map's slope bias).")]
        [Range(0f, 8f)] public float sunClipmapSlopeBias = 2f;
        [Tooltip("Constant depth bias of the lookup, in texels of the level.")]
        [Range(0f, 8f)] public float sunClipmapDepthBias = 1f;
        [Tooltip("Normal offset of the lookup, in texels of the level.")]
        [Range(0f, 8f)] public float sunClipmapNormalOffset = 1f;
        [Tooltip("Filter radius of the lookup in texels where the penumbra is narrower (its disk is 0.6 of it: about the spread of a tent this wide).")]
        [Range(0.5f, 1.5f)] public float sunClipmapFilterRadius = 1.5f;
        [Tooltip("Most taps of the lookup's disk filter (bilinear each, turned per pixel and frame for the TAA): wide penumbrae take all of them, narrow disks fewer (4 at a texel's radius). More: smoother wide penumbrae, slower sun shadows.")]
        [Range(4, 32)] public int sunClipmapFilterTaps = 12;
        [Tooltip("Part of each level's distance range (in levels) over which the lookup fades into the next coarser level: a surface the camera approaches changes level without a step in the shadow's sharpness (0.35: +0.4 ms of deferred lighting on a Bistro street view at 1080p). 0: hard switch.")]
        [Range(0f, 1f)] public float sunClipmapLevelBlend = 0f;
        [Tooltip("Contact-hardening sun shadows: the penumbra widens with the distance between caster and receiver (the sun's angular diameter: URP - PURR's Sun Angular Diameter render feature setting; HDRP - the light's angular diameter), sharp where they touch. Off: a fixed filter of about one texel.")]
        public bool sunClipmapSoftShadows = true;
        [Tooltip("Farthest caster distance (m) whose penumbra the soft shadows resolve (sets the blocker search radius).")]
        [Range(2f, 200f)] public float sunClipmapPenumbraRange = 40f;
        [Header("PURR GI (URP)")]
        [Tooltip("PURR GI: triangles of the proxy mesh each VG mesh gets in PURR GI's ray-tracing scene (the finest cut of its DAG within the budget).")]
        [Range(64, 20000), UnityEngine.Serialization.FormerlySerializedAs("phrrGIProxyTriangles")] public int purrGIProxyTriangles = 2000;
        [Header("Shadow page alpha masks")]
        [Tooltip("Alpha-tested VG casters (foliage) are drawn into the cached pages (clipmap, M13 splits) with an alpha mask of their material (PURR/Lit, URP Lit, HDRP/Lit and graphs with a recognised alpha-clip texture). Wind does not move their shadow in the pages.")]
        public bool pageAlphaMasks = true;
        [Tooltip("Texels per side of an alpha mask (one layer per texture of a texture array, full mip chain).")]
        [Range(64, 2048)] public int pageAlphaMaskSize = 512;

        [Header("Terrain virtual texture (M12, HDRP only)")]
        [Tooltip("HDRP only: URP's terrain resolve blends the layers directly. VG terrains shade from a runtime virtual texture: their blended layers (albedo, normal, smoothness, metallic, AO) are baked into cached tiles on demand and the resolve samples those instead of blending up to 8 layers per pixel every frame. Close-up detail finer than the texture keeps the direct blend.")]
        public bool terrainVirtualTexture = false; // M12: off until validated in the editor (see Milestones.md)
        [Tooltip("Texel density of the finest mip (texels per metre, rounded up to a power-of-two virtual size per terrain, at most 131072 texels).")]
        [Range(8f, 256f)] public float rvtTexelsPerMeter = 64f;
        [Tooltip("Atlas tiles per side (136 x 136 texels each, 2 x RGBA8): 24 = 576 tiles, 85 MB.")]
        [Range(8, 60)] public int rvtAtlasTiles = 24;
        [Tooltip("Tiles baked per frame at most (the top mips of every terrain are baked at once when it is registered).")]
        [Range(1, 128)] public int rvtBakesPerFrame = 16;

        [Header("Occlusion culling (M4)")]
        [Tooltip("Two-phase HZB occlusion culling for visibility-buffer cameras: clusters hidden in the previous frame's depth are skipped, then tested again against the current frame's depth, so nothing visible is ever missing.")]
        public bool occlusionCulling = true;
        [Tooltip("URP: also cull the clusters the visibility buffer does not draw (alpha-tested, transparent, Simple Lit and custom materials; Direct Raster All). Known: PURR/Lit and URP's Lit, Complex Lit, Simple Lit, Baked Lit and Unlit. Shader Graphs and custom shaders are culled only with the tag \"VGeoOccludable\" = \"True\" (sub-shader tag or Material.SetOverrideTag), for shaders without vertex animation and with ZTest LEqual; \"False\" exempts a material. Each camera uses one more of 'Max Views Per Frame'.")]
        public bool occlusionExpanded = true;
        [Tooltip("Skip occlusion culling in views where it hides too little to pay for itself (open terrain): after a few such frames the camera only tries it again every 16 frames.")]
        public bool occlusionAutoThrottle = true;
        [Tooltip("Occlusion Auto Throttle: hidden clusters (about 100 triangles each, estimated) from which occlusion culling pays for its fixed cost, two depth pyramids and the occluder depth per frame (RTX 3060 at 1080p: 0.18 ms, against about 0.05 ms per 1000 hidden clusters). A camera that culls goes on down to half of it. 0: any.")]
        [Min(0)] public int occlusionMinHiddenClusters = 3000;
        [Tooltip("Deferred instances / nodes / clusters per camera and phase (overflow is rendered, never dropped). 28 bytes per entry per camera.")]
        public int occlusionListCapacity = 1 << 17;
        [Tooltip("URP: regular opaque renderers (MeshRenderers, terrain) hide virtual geometry. Costs one more depth-only pass of them in frames with occlusion culling (HDRP: its depth prepass serves, the setting is ignored).")]
        public bool occlusionFromMeshRenderers = true;
        [Tooltip("URP: layers of the regular renderers drawn as occluders. Leave out layers of small or many objects (props, grass): large walls, buildings and terrain hide the most.")]
        public LayerMask occluderLayers = ~0;
        [Tooltip("URP: alpha-tested materials (foliage, fences) are occluders too, regular and virtual ones. They cost much and hide little.")]
        public bool occluderAlphaTested;

        [Header("Software raster (M5)")]
        [Tooltip("Visibility-buffer cameras rasterise small clusters in a compute shader (64-bit atomics, D3D12/Vulkan with DXC). Ignored where unsupported. Off by default: slower than the hardware raster in every measured scene at 1080p (quarry 7.75 -> 7.50 ms, Bistro 7.97 -> 7.87 ms).")]
        public bool softwareRaster = false;
        [Tooltip("Clusters whose projected bounding-sphere diameter is below this many pixels use the software raster.")]
        [Range(4f, 256f)] public float swRasterThreshold = 32f;

        [Header("Shadows (M6)")]
        [Tooltip("Shadow maps rasterise VG with a vertex-pulling ShadowCaster pass instead of expanding the geometry (materials whose shadow pass writes plain depth: PURR/Lit, URP Lit or HDRP/Lit without alpha test, displacement or depth offset).")]
        public bool shadowRaster = true;
        [Tooltip("Cull shadow casters whose shadows cannot reach anything the camera sees, using the camera depth of the current frame (the pipeline renders shadow maps after the depth prepass). Lights with cached shadow maps are never receiver-culled.")]
        public VgShadowReceiverCulling shadowReceiverCulling = VgShadowReceiverCulling.VisibleVolume;
        [Tooltip("Receiver footprint dilation in shadow texels (at Shadow Resolution): PCF kernels, normal bias.")]
        [Range(0f, 64f)] public float shadowReceiverMarginTexels = 8f;
        [Tooltip("Receiver footprint dilation in world units: PCSS blocker search / penumbra.")]
        [Range(0f, 8f)] public float shadowReceiverMarginWorld = 0.5f;
        [Tooltip("Depth chunks per camera view ray used to project the visible volume into light space (more = tighter, slower).")]
        [Range(4, 64)] public int shadowReceiverDepthChunks = 24;
        [Tooltip("Visible shadow clusters per frame over all shadow splits (16 bytes each).")]
        public int shadowRecordCapacity = 1 << 20;

        [Header("Streaming (M7)")]
        [Tooltip("Stream pages on demand: the GPU reports the pages its LOD cut wants, they are loaded (from the page file or memory) into a fixed pool and evicted least-recently-used. Off = every page resident.")]
        public bool streaming = true;
        [Tooltip("GPU page pool budget in MB: root pages of every registered mesh plus 128 KB streaming slots (at most 2000 MB).")]
        [Range(16, 2000)] public int streamingPoolMB = 512;
        [Tooltip("Upload budget per frame in MB (page copies into the pool).")]
        [Range(0.5f, 64f)] public float streamingUploadMBPerFrame = 8f;
        [Tooltip("Page loads in flight (each holds a 128 KB staging buffer).")]
        [Range(4, 256)] public int streamingLoadsInFlight = 64;
        [Tooltip("Distinct pages the GPU can report per rendered frame (8 bytes each in the readback).")]
        public int streamingFeedbackCapacity = 1 << 14;

        [Header("Capacities (GPU memory)")]
        [Tooltip("Vertices in the per-frame expansion arena, shared by all views (48 bytes each).")]
        public int arenaVertexCapacity = 4 << 20;
        [Tooltip("Indices in the per-frame expansion arena, shared by all views (4 bytes each).")]
        public int arenaIndexCapacity = 24 << 20;
        [Tooltip("Visible clusters per view.")]
        public int visibleClusterCapacity = 1 << 18;
        [Tooltip("BVH node work items per view.")]
        public int nodeQueueCapacity = 1 << 20;
        [Tooltip("Group work items per view.")]
        public int groupItemCapacity = 1 << 19;
        [Tooltip("Views (cameras, cascades, faces) per rendered frame.")]
        public int maxViewsPerFrame = 64;

        [Header("Debug")]
        [Tooltip("Colour-code virtual geometry in camera views (shadows keep the real materials).")]
        public VgDebugView debugView = VgDebugView.None;
        public bool disableConeCulling;
        [Tooltip("Cameras keep culling (frustum, LOD, occlusion) from where they were when this was switched on, while rendering from where they move: shows what was culled.")]
        public bool freezeCulling;
        [Tooltip("Debug: run the GPU pipeline only up to a stage. 0 = everything, 1 = instance cull, 2 = + BVH traversal, 3 = + cluster cull, 4 = + expansion (no draws).")]
        [Range(0, 4)] public int debugStopAfterStage;

        static VirtualGeometrySettings s_Active, s_Source;

        /// <summary>
        /// The settings the world runs with: the project's asset, or - with the mobile profile - a runtime copy of it with
        /// the profile applied (edits of the asset reach the copy, see OnValidate).
        /// </summary>
        public static VirtualGeometrySettings Active
        {
            get
            {
                if (s_Active == null)
                {
                    s_Source = Resources.Load<VirtualGeometrySettings>("VirtualGeometrySettings");
                    if (s_Source == null)
                    {
                        s_Source = CreateInstance<VirtualGeometrySettings>();
                        s_Source.hideFlags = HideFlags.HideAndDontSave;
                    }
                    s_Active = s_Source;
                    if (s_Source.UsesMobileProfile)
                    {
                        s_Active = Instantiate(s_Source);
                        s_Active.name = s_Source.name + " (mobile)";
                        s_Active.hideFlags = HideFlags.HideAndDontSave;
                        s_Active.ApplyMobileProfile();
                    }
                }
                return s_Active;
            }
            set => s_Active = s_Source = value;
        }

        /// <summary>The mobile profile was applied to these settings (they are the runtime copy).</summary>
        public bool MobileProfileApplied { get; private set; }

        /// <summary>The platform runs the mobile profile (Auto: Android / iOS / visionOS; in the editor their build targets).</summary>
        public static bool IsMobilePlatform
        {
            get
            {
#if UNITY_EDITOR
                var target = UnityEditor.EditorUserBuildSettings.activeBuildTarget;
                return target == UnityEditor.BuildTarget.Android || target == UnityEditor.BuildTarget.iOS || target == UnityEditor.BuildTarget.VisionOS;
#else
                return Application.isMobilePlatform || Application.platform == RuntimePlatform.VisionOS;
#endif
            }
        }

        /// <summary>These settings resolve to the mobile profile on this platform.</summary>
        public bool UsesMobileProfile => platformProfile == VgPlatformProfile.Mobile || (platformProfile == VgPlatformProfile.Auto && IsMobilePlatform);

        void ApplyMobileProfile()
        {
            var m = mobile ?? new VgMobileSettings();
            // desktop-only features: the visibility buffer (and the raster modes, occlusion lists and direct raster that
            // belong to it), the software raster (64-bit atomics), cached shadow pages, the terrain virtual texture
            visibilityBuffer = false;
            softwareRaster = false;
            programmableRaster = false;
            barycentricRaster = false;
            rasterMotionVectors = false;
            virtualShadowMaps = false;
            sunShadowClipmap = VgSunClipmapMode.Off;
            pageAlphaMasks = false;
            terrainVirtualTexture = false;
            pixelError = m.pixelError;
            shadowTexelError = m.shadowTexelError;
            shadowResolution = m.shadowResolution;
            densityLodStart = m.densityLodStart;
            smallTriangleCulling = m.smallTriangleCulling;
            shadowReceiverCulling = m.shadowReceiverCulling;
            streamingPoolMB = m.streamingPoolMB;
            streamingUploadMBPerFrame = m.streamingUploadMBPerFrame;
            streamingLoadsInFlight = m.streamingLoadsInFlight;
            arenaVertexCapacity = m.arenaVertexCapacity;
            arenaIndexCapacity = m.arenaIndexCapacity;
            visibleClusterCapacity = m.visibleClusterCapacity;
            nodeQueueCapacity = m.nodeQueueCapacity;
            groupItemCapacity = m.groupItemCapacity;
            shadowRecordCapacity = m.shadowRecordCapacity;
            maxViewsPerFrame = m.maxViewsPerFrame;
            pulledMaterials = m.pulledMaterials;
            MobileProfileApplied = true;
        }

        void OnValidate()
        {
            // the asset edited while the world runs a mobile copy of it: the copy follows (the world keeps its reference)
            if (this != s_Source || s_Active == null || s_Active == this)
                return;
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(this), s_Active);
            s_Active.MobileProfileApplied = false;
            if (UsesMobileProfile)
                s_Active.ApplyMobileProfile();
        }
    }
}

using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Grass: procedural grass over a whole terrain (or a flat area), the simple take on Time Ghost's scattered grass.
    /// Nothing is stored per blade: every frame each camera's blades are generated on the GPU from a world-anchored lattice
    /// (PurrGrassGenerate.compute) - only the chunks inside the draw distance and the camera's frustum, thinned with the
    /// distance (far chunks walk a coarser lattice, each blade fades out on its own) - and drawn without meshes by
    /// Graphics.RenderPrimitivesIndirect (PurrGrass.shader: near blades with several segments, far blades as triangles).
    /// Where grass grows: the density mask (paint it in the editor, PurrGrassEditor, or at runtime with PaintMask), terrain
    /// layers, terrain holes and PurrGrassCutter volumes. PurrGrassInteractor objects press it down
    /// (PurrGrassInteraction), it stands up again over the recovery time.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/PURR Grass")]
    public sealed class PurrGrass : MonoBehaviour
    {
        const int k_ChunkCells = 64;
        const int k_MaxLevel = 4;
        const int k_MaxChunks = 8192;
        const int k_MaxCutters = 64;
        const int k_BladeStride = 32;

        [Tooltip("The terrain the grass grows on (empty: this object's terrain; none: a flat area of Area Size at this object's height).")]
        public Terrain terrain;
        [Tooltip("The flat area without a terrain, centred on this object (metres).")]
        public Vector2 areaSize = new Vector2(100f, 100f);

        [Header("Density")]
        [Tooltip("The distance between blades near the camera (metres). 0.1 = 100 blades per square metre.")]
        [Range(0.04f, 1f)] public float spacing = 0.1f;
        [Tooltip("How far a blade moves off its lattice point (1: anywhere in its cell).")]
        [Range(0f, 1f)] public float jitter = 0.9f;
        [Tooltip("Where grass grows over the area (red channel, 0 none .. 1 full). Paint it in the inspector or with PaintMask.")]
        public Texture2D densityMask;
        [Tooltip("Grass only on these terrain layers (the first eight).")]
        public int terrainLayers = -1;
        [Tooltip("The weight of the chosen terrain layers where grass reaches full density.")]
        [Range(0.01f, 1f)] public float terrainLayerThreshold = 0.5f;
        [Tooltip("No grass in the terrain's holes.")]
        public bool terrainHoles = true;
        public int seed;

        [Header("Blades")]
        public Vector2 heightRange = new Vector2(0.25f, 0.6f);
        public Vector2 widthRange = new Vector2(0.035f, 0.065f);
        [Tooltip("How much a blade leans and curves forward.")]
        [Range(0f, 1.5f)] public float curvature = 0.35f;
        [ColorUsage(false)] public Color baseColor = new Color(0.10f, 0.20f, 0.04f);
        [ColorUsage(false)] public Color tipColor = new Color(0.38f, 0.52f, 0.14f);
        [ColorUsage(false)] public Color dryColor = new Color(0.55f, 0.48f, 0.26f);
        [Tooltip("How much of the area is dry grass (large patches).")]
        [Range(0f, 1f)] public float dryAmount = 0.2f;
        [Tooltip("The size of the dry patches (metres).")]
        public float dryPatchSize = 18f;
        [Range(0f, 1f)] public float colorVariation = 0.3f;
        [Tooltip("Multiplies the colour over the area (for example the terrain's colour).")]
        public Texture2D colorMap;
        [Range(0f, 1f)] public float translucency = 0.5f;
        [Range(0f, 1f)] public float smoothness = 0.25f;
        [Range(0f, 1f)] public float rootOcclusion = 0.5f;
        [Tooltip("Shading normal towards the ground's normal (softer, more uniform lighting).")]
        [Range(0f, 1f)] public float groundNormal = 0.35f;

        [Header("Distance")]
        public float drawDistance = 80f;
        [Tooltip("Full density up to this distance, thinner beyond.")]
        public float thinStart = 12f;
        [Tooltip("How fast the density falls off with the distance (1: four times thinner each doubling of the distance).")]
        [Range(0f, 1.5f)] public float thinning = 0.85f;
        [Tooltip("Blades further than this are drawn as single triangles.")]
        public float lodDistance = 20f;
        [Tooltip("Wider blades where the grass is thinner, so it keeps covering the ground.")]
        [Range(0f, 1f)] public float widthCompensation = 1f;
        [Range(1, 7)] public int nearSegments = 4;

        [Header("Wind")]
        [Tooltip("The direction the wind blows to (degrees around Y, 0 = +X).")]
        public float windDirection = 30f;
        [Range(0f, 2f)] public float windStrength = 0.35f;
        public float windSpeed = 3f;
        [Tooltip("The size of the gusts (metres).")]
        public float gustSize = 14f;
        [Range(0f, 1f)] public float sway = 0.08f;
        public float swayFrequency = 2.2f;

        [Header("Interaction")]
        [Tooltip("PurrGrassInteractor objects press the grass down.")]
        public bool interaction = true;
        [Range(0f, 1f)] public float interactionStrength = 1f;
        [Tooltip("The time pressed grass takes to stand up again (seconds). Shared by all PURR Grass.")]
        public float recoveryTime = 6f;
        [Tooltip("The size of the interaction map around the camera (metres). Shared by all PURR Grass.")]
        public float interactionArea = 48f;
        [Tooltip("The interaction map's resolution. Shared by all PURR Grass.")]
        public int interactionResolution = 512;

        [Header("Rendering")]
        public ShadowCastingMode castShadows = ShadowCastingMode.Off;
        public bool receiveShadows = true;
        [Tooltip("Blades per camera and LOD to start with (32 bytes each). The buffers grow by themselves (up to 4M) when the " +
                 "grass in view needs more - before, the blades past the capacity were dropped in GPU thread order and the " +
                 "grass showed bare stripes along the terrain's contours.")]
        public int maxBlades = 262144;

        static readonly List<PurrGrass> s_Instances = new List<PurrGrass>();
        /// <summary>The enabled PURR Grass components.</summary>
        public static IReadOnlyList<PurrGrass> instances => s_Instances;

        sealed class CameraData
        {
            public GraphicsBuffer nearBlades;
            public GraphicsBuffer farBlades;
            public GraphicsBuffer args;
            public int capacity;
            public int lastFrame;
            /// <summary>Capacity the last frame's counters asked for (0: maxBlades is enough).</summary>
            public int wanted;
        }

        const int k_MaxCapacity = 1 << 22;

        readonly Dictionary<Camera, CameraData> m_Cameras = new Dictionary<Camera, CameraData>();
        readonly List<Camera> m_Stale = new List<Camera>();
        readonly Plane[] m_Planes = new Plane[6];
        readonly Vector4[] m_PlaneVectors = new Vector4[6];
        struct Chunk { public int x, z, step, pad; }
        readonly Chunk[] m_Chunks = new Chunk[k_MaxChunks];
        readonly Vector4[] m_CutterData = new Vector4[k_MaxCutters * 6];
        GraphicsBuffer m_ChunkBuffer;
        GraphicsBuffer m_CutterBuffer;
        Material m_Material;
        MaterialPropertyBlock m_NearProps;
        MaterialPropertyBlock m_FarProps;
        CommandBuffer m_Cmd;
        Texture2D m_RuntimeMask;

        static ComputeShader s_Compute;
        static int s_KernelClear = -1, s_KernelGenerate, s_KernelFinalize;
        static bool s_Hooked;

        static class Ids
        {
            public static readonly int NearBlades = Shader.PropertyToID("_NearBlades");
            public static readonly int FarBlades = Shader.PropertyToID("_FarBlades");
            public static readonly int Counters = Shader.PropertyToID("_Counters");
            public static readonly int Args = Shader.PropertyToID("_Args");
            public static readonly int Chunks = Shader.PropertyToID("_Chunks");
            public static readonly int Cutters = Shader.PropertyToID("_Cutters");
            public static readonly int CutterCount = Shader.PropertyToID("_CutterCount");
            public static readonly int Area = Shader.PropertyToID("_Area");
            public static readonly int Lattice = Shader.PropertyToID("_Lattice");
            public static readonly int CameraPosition = Shader.PropertyToID("_CameraPosition");
            public static readonly int Lod = Shader.PropertyToID("_Lod");
            public static readonly int Blade = Shader.PropertyToID("_Blade");
            public static readonly int FrustumPlanes = Shader.PropertyToID("_FrustumPlanes");
            public static readonly int Height = Shader.PropertyToID("_Height");
            public static readonly int HeightmapSize = Shader.PropertyToID("_HeightmapSize");
            public static readonly int Filters = Shader.PropertyToID("_Filters");
            public static readonly int LayerWeights0 = Shader.PropertyToID("_LayerWeights0");
            public static readonly int LayerWeights1 = Shader.PropertyToID("_LayerWeights1");
            public static readonly int Capacity = Shader.PropertyToID("_Capacity");
            public static readonly int Heightmap = Shader.PropertyToID("_Heightmap");
            public static readonly int Holes = Shader.PropertyToID("_Holes");
            public static readonly int Mask = Shader.PropertyToID("_Mask");
            public static readonly int Splat0 = Shader.PropertyToID("_Splat0");
            public static readonly int Splat1 = Shader.PropertyToID("_Splat1");

            public static readonly int Blades = Shader.PropertyToID("_PurrGrassBlades");
            public static readonly int Shape = Shader.PropertyToID("_PurrGrassShape");
            public static readonly int Wind = Shader.PropertyToID("_PurrGrassWind");
            public static readonly int Wind2 = Shader.PropertyToID("_PurrGrassWind2");
            public static readonly int BaseColor = Shader.PropertyToID("_PurrGrassBaseColor");
            public static readonly int TipColor = Shader.PropertyToID("_PurrGrassTipColor");
            public static readonly int DryColor = Shader.PropertyToID("_PurrGrassDryColor");
            public static readonly int Surface = Shader.PropertyToID("_PurrGrassSurface");
            public static readonly int Dry = Shader.PropertyToID("_PurrGrassDry");
            public static readonly int GrassArea = Shader.PropertyToID("_PurrGrassArea");
            public static readonly int ColorMap = Shader.PropertyToID("_PurrGrassColorMap");
        }

        GraphicsBuffer m_Counters;

        /// <summary>The terrain in use (the assigned one, else this object's).</summary>
        public Terrain activeTerrain => terrain != null ? terrain : GetComponent<Terrain>();

        /// <summary>The grass area in world XZ: origin (x, z) and size (x, z).</summary>
        public Rect area
        {
            get
            {
                var t = activeTerrain;
                if (t != null && t.terrainData != null)
                {
                    Vector3 p = t.GetPosition();
                    Vector3 s = t.terrainData.size;
                    return new Rect(p.x, p.z, s.x, s.z);
                }
                Vector3 c = transform.position;
                return new Rect(c.x - areaSize.x * 0.5f, c.z - areaSize.y * 0.5f, areaSize.x, areaSize.y);
            }
        }

        /// <summary>The density mask actually sampled (a runtime copy once PaintMask changed it in play mode).</summary>
        public Texture2D activeMask => m_RuntimeMask != null ? m_RuntimeMask : densityMask;

        void OnEnable()
        {
            s_Instances.Add(this);
            if (!s_Hooked)
            {
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
                s_Hooked = true;
            }
        }

        void OnDisable()
        {
            s_Instances.Remove(this);
            ReleaseResources();
            if (s_Instances.Count == 0 && s_Hooked)
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                s_Hooked = false;
                PurrGrassInteraction.Release();
            }
        }

        void OnDestroy()
        {
            if (m_RuntimeMask != null)
                CoreUtils.Destroy(m_RuntimeMask);
            m_RuntimeMask = null;
        }

        void ReleaseResources()
        {
            foreach (var data in m_Cameras.Values)
                ReleaseCamera(data);
            m_Cameras.Clear();
            m_ChunkBuffer?.Release();
            m_ChunkBuffer = null;
            m_CutterBuffer?.Release();
            m_CutterBuffer = null;
            m_Counters?.Release();
            m_Counters = null;
            m_Cmd?.Release();
            m_Cmd = null;
            if (m_Material != null)
                CoreUtils.Destroy(m_Material);
            m_Material = null;
        }

        static void ReleaseCamera(CameraData data)
        {
            data.nearBlades?.Release();
            data.farBlades?.Release();
            data.args?.Release();
        }

        static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType == CameraType.Preview || camera.cameraType == CameraType.Reflection)
                return;
            PurrGrassInteraction.Update(camera);
            for (int i = 0; i < s_Instances.Count; i++)
                s_Instances[i].Render(camera);
        }

        bool EnsureResources()
        {
            if (!SystemInfo.supportsComputeShaders)
                return false;
            if (s_Compute == null)
            {
                s_Compute = Resources.Load<ComputeShader>("PurrGrass/PurrGrassGenerate");
                if (s_Compute == null)
                    return false;
                s_KernelClear = s_Compute.FindKernel("PurrGrassClear");
                s_KernelGenerate = s_Compute.FindKernel("PurrGrassGenerate");
                s_KernelFinalize = s_Compute.FindKernel("PurrGrassFinalize");
            }
            if (m_Material == null)
            {
                var shader = Resources.Load<Shader>("PurrGrass/PurrGrass");
                if (shader == null || !shader.isSupported)
                    return false;
                m_Material = CoreUtils.CreateEngineMaterial(shader);
                m_Material.enableInstancing = false;
            }
            m_NearProps ??= new MaterialPropertyBlock();
            m_FarProps ??= new MaterialPropertyBlock();
            m_Cmd ??= new CommandBuffer { name = "PURR Grass" };
            m_ChunkBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_MaxChunks, 16);
            m_CutterBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_MaxCutters * 6, 16);
            m_Counters ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 4);
            return true;
        }

        CameraData GetCameraData(Camera camera)
        {
            if (!m_Cameras.TryGetValue(camera, out var data))
            {
                data = new CameraData();
                m_Cameras.Add(camera, data);
            }
            int capacity = Mathf.Clamp(Mathf.Max(maxBlades, data.wanted), 1024, k_MaxCapacity);
            if (data.capacity != capacity || data.args == null)
            {
                ReleaseCamera(data);
                data.capacity = capacity;
                data.nearBlades = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, k_BladeStride);
                data.farBlades = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, k_BladeStride);
                data.args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured, 2, GraphicsBuffer.IndirectDrawArgs.size);
            }
            data.lastFrame = Time.frameCount;

            // Cameras gone or unused for a while
            if ((Time.frameCount & 63) == 0)
            {
                m_Stale.Clear();
                foreach (var pair in m_Cameras)
                {
                    if (pair.Key == null || Time.frameCount - pair.Value.lastFrame > 300)
                        m_Stale.Add(pair.Key);
                }
                foreach (var stale in m_Stale)
                {
                    ReleaseCamera(m_Cameras[stale]);
                    m_Cameras.Remove(stale);
                }
            }
            return data;
        }

        float LodAt(float distance)
        {
            float start = Mathf.Max(thinStart, 0.5f);
            return thinning * Mathf.Log(Mathf.Max(distance, start) / start, 2f);
        }

        int BuildChunks(Camera camera, Rect rect, float minY, float maxY)
        {
            float s = Mathf.Max(spacing, 0.01f);
            float chunkSize = s * k_ChunkCells;
            Vector3 cam = camera.transform.position;
            float range = Mathf.Min(drawDistance, camera.farClipPlane);

            float xMin = Mathf.Max(rect.xMin, cam.x - range);
            float xMax = Mathf.Min(rect.xMax, cam.x + range);
            float zMin = Mathf.Max(rect.yMin, cam.z - range);
            float zMax = Mathf.Min(rect.yMax, cam.z + range);
            if (xMin >= xMax || zMin >= zMax)
                return 0;

            // The jitter moves blades up to half a cell: a cell of margin around the chunks
            int cx0 = Mathf.FloorToInt((xMin - s) / chunkSize);
            int cx1 = Mathf.FloorToInt((xMax + s) / chunkSize);
            int cz0 = Mathf.FloorToInt((zMin - s) / chunkSize);
            int cz1 = Mathf.FloorToInt((zMax + s) / chunkSize);

            int count = 0;
            var bounds = new Bounds();
            for (int cz = cz0; cz <= cz1; cz++)
            {
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    float x0 = cx * chunkSize - s, x1 = (cx + 1) * chunkSize + s;
                    float z0 = cz * chunkSize - s, z1 = (cz + 1) * chunkSize + s;
                    float dx = Mathf.Max(0f, Mathf.Max(x0 - cam.x, cam.x - x1));
                    float dz = Mathf.Max(0f, Mathf.Max(z0 - cam.z, cam.z - z1));
                    float distance = Mathf.Sqrt(dx * dx + dz * dz);
                    if (distance > range)
                        continue;
                    // The closest a blade of the chunk can be in 3D (the generator thins by the 3D distance)
                    float dy = Mathf.Max(0f, Mathf.Max(cam.y - maxY, minY - cam.y));
                    float distance3D = Mathf.Sqrt(distance * distance + dy * dy);
                    bounds.SetMinMax(new Vector3(x0, minY, z0), new Vector3(x1, maxY, z1));
                    if (!GeometryUtility.TestPlanesAABB(m_Planes, bounds))
                        continue;
                    float lod = LodAt(distance3D);
                    if (lod >= k_MaxLevel + 1 || distance3D > range)
                        continue;
                    int step = Mathf.Clamp(Mathf.FloorToInt(lod), 0, k_MaxLevel);
                    m_Chunks[count++] = new Chunk { x = cx, z = cz, step = step };
                    if (count == k_MaxChunks)
                        return count;
                }
            }
            return count;
        }

        int GatherCutters(Rect rect)
        {
            int count = 0;
            var cutters = PurrGrassCutter.cutters;
            for (int i = 0; i < cutters.Count && count < k_MaxCutters; i++)
            {
                var cutter = cutters[i];
                if (cutter.strength <= 0f || !cutter.Affects(this))
                    continue;
                Transform t = cutter.transform;
                Vector3 scale = t.lossyScale;
                Vector3 half = Vector3.Scale(cutter.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z))) * 0.5f;
                float reach = Mathf.Max(half.x, half.z) + cutter.softEdge;
                Vector3 p = t.position;
                if (p.x + reach < rect.xMin || p.x - reach > rect.xMax || p.z + reach < rect.yMin || p.z - reach > rect.yMax)
                    continue;
                Matrix4x4 worldToLocal = Matrix4x4.TRS(p, t.rotation, Vector3.one).inverse;
                if (cutter.shape == PurrGrassCutter.Shape.Cylinder)
                {
                    worldToLocal = Matrix4x4.Translate(-p);
                    half.x = Mathf.Max(half.x, half.z);
                }
                int o = count * 6;
                m_CutterData[o + 0] = worldToLocal.GetColumn(0);
                m_CutterData[o + 1] = worldToLocal.GetColumn(1);
                m_CutterData[o + 2] = worldToLocal.GetColumn(2);
                m_CutterData[o + 3] = worldToLocal.GetColumn(3);
                m_CutterData[o + 4] = new Vector4(half.x, half.y, half.z, Mathf.Max(cutter.softEdge, 0f));
                m_CutterData[o + 5] = new Vector4(cutter.shape == PurrGrassCutter.Shape.Cylinder ? 1f : 0f, Mathf.Clamp01(cutter.strength), 0f, 0f);
                count++;
            }
            return count;
        }

        void Render(Camera camera)
        {
            if (!isActiveAndEnabled || (camera.cullingMask & (1 << gameObject.layer)) == 0)
                return;
            if (!EnsureResources())
                return;

            Rect rect = area;
            if (rect.width <= 0f || rect.height <= 0f)
                return;

            Terrain t = activeTerrain;
            TerrainData td = t != null ? t.terrainData : null;
            float groundY = td != null ? t.GetPosition().y : transform.position.y;
            float heightExtent = td != null ? td.size.y : 0f;
            float maxBladeHeight = Mathf.Max(heightRange.x, heightRange.y);
            float minY = groundY - 0.5f;
            float maxY = groundY + heightExtent + maxBladeHeight + 0.5f;
            if (td != null)
            {
                Bounds tb = td.bounds;
                minY = groundY + tb.min.y - 0.5f;
                maxY = groundY + tb.max.y + maxBladeHeight + 0.5f;
            }

            GeometryUtility.CalculateFrustumPlanes(camera, m_Planes);
            // Shadow casters just outside the view still cast into it: push the side planes out a little
            float margin = castShadows != ShadowCastingMode.Off ? 4f : 0.5f;
            for (int i = 0; i < 6; i++)
            {
                var plane = m_Planes[i];
                m_PlaneVectors[i] = new Vector4(plane.normal.x, plane.normal.y, plane.normal.z, plane.distance + (i < 4 ? margin : 0f));
            }

            int chunkCount = BuildChunks(camera, rect, minY, maxY);
            if (chunkCount == 0)
                return;

            CameraData data = GetCameraData(camera);
            var cs = s_Compute;
            var cmd = m_Cmd;
            cmd.Clear();

            cmd.SetBufferData(m_ChunkBuffer, m_Chunks, 0, 0, chunkCount);
            int cutterCount = GatherCutters(rect);
            if (cutterCount > 0)
                cmd.SetBufferData(m_CutterBuffer, m_CutterData, 0, 0, cutterCount * 6);

            Vector3 camPos = camera.transform.position;
            float range = Mathf.Min(drawDistance, camera.farClipPlane);
            cmd.SetComputeVectorParam(cs, Ids.Area, new Vector4(rect.x, rect.y, rect.width, rect.height));
            cmd.SetComputeVectorParam(cs, Ids.Lattice, new Vector4(Mathf.Max(spacing, 0.01f), jitter, seed, 0f));
            cmd.SetComputeVectorParam(cs, Ids.CameraPosition, new Vector4(camPos.x, camPos.y, camPos.z, range));
            cmd.SetComputeVectorParam(cs, Ids.Lod, new Vector4(Mathf.Max(thinStart, 0.5f), thinning, lodDistance, widthCompensation));
            cmd.SetComputeVectorParam(cs, Ids.Blade, new Vector4(Mathf.Min(heightRange.x, heightRange.y), maxBladeHeight,
                Mathf.Min(widthRange.x, widthRange.y), Mathf.Max(widthRange.x, widthRange.y)));
            cmd.SetComputeVectorArrayParam(cs, Ids.FrustumPlanes, m_PlaneVectors);
            cmd.SetComputeIntParam(cs, Ids.CutterCount, cutterCount);
            cmd.SetComputeIntParams(cs, Ids.Capacity, data.capacity, data.capacity, Mathf.Clamp(nearSegments, 1, 7), 1);

            // Ground: the terrain's heightmap, holes and splat maps
            Texture heightmap = Texture2D.blackTexture;
            Texture holes = Texture2D.whiteTexture;
            Texture splat0 = Texture2D.blackTexture, splat1 = Texture2D.blackTexture;
            Vector4 heightParams = new Vector4(groundY, 0f, 0f, 0f);
            Vector4 heightmapSize = Vector4.one;
            Vector4 layerWeights0 = Vector4.zero, layerWeights1 = Vector4.zero;
            bool useLayers = false, useHoles = false;
            if (td != null)
            {
                if (td.heightmapTexture != null)
                {
                    heightmap = td.heightmapTexture;
                    int res = td.heightmapResolution;
                    heightParams.y = td.size.y * (65535f / 32766f);
                    heightParams.z = 1f;
                    heightmapSize = new Vector4(res, 1f / res, td.size.x / (res - 1), td.size.z / (res - 1));
                }
                if (terrainHoles && td.holesTexture != null)
                {
                    holes = td.holesTexture;
                    useHoles = true;
                }
                var splats = td.alphamapTextures;
                int layerCount = td.alphamapLayers;
                if (terrainLayers != -1 && splats != null && splats.Length > 0 && layerCount > 0)
                {
                    useLayers = true;
                    splat0 = splats[0];
                    if (splats.Length > 1)
                        splat1 = splats[1];
                    for (int i = 0; i < Mathf.Min(layerCount, 8); i++)
                    {
                        float w = (terrainLayers & (1 << i)) != 0 ? 1f : 0f;
                        if (i < 4)
                            layerWeights0[i] = w;
                        else
                            layerWeights1[i - 4] = w;
                    }
                }
            }
            Texture2D mask = activeMask;
            cmd.SetComputeVectorParam(cs, Ids.Height, heightParams);
            cmd.SetComputeVectorParam(cs, Ids.HeightmapSize, heightmapSize);
            cmd.SetComputeVectorParam(cs, Ids.Filters, new Vector4(mask != null ? 1f : 0f, useHoles ? 1f : 0f, useLayers ? 1f : 0f, terrainLayerThreshold));
            cmd.SetComputeVectorParam(cs, Ids.LayerWeights0, layerWeights0);
            cmd.SetComputeVectorParam(cs, Ids.LayerWeights1, layerWeights1);

            int k = s_KernelGenerate;
            cmd.SetComputeTextureParam(cs, k, Ids.Heightmap, heightmap);
            cmd.SetComputeTextureParam(cs, k, Ids.Holes, holes);
            cmd.SetComputeTextureParam(cs, k, Ids.Mask, mask != null ? mask : Texture2D.whiteTexture);
            cmd.SetComputeTextureParam(cs, k, Ids.Splat0, splat0);
            cmd.SetComputeTextureParam(cs, k, Ids.Splat1, splat1);
            cmd.SetComputeBufferParam(cs, k, Ids.Chunks, m_ChunkBuffer);
            cmd.SetComputeBufferParam(cs, k, Ids.Cutters, m_CutterBuffer);
            cmd.SetComputeBufferParam(cs, k, Ids.NearBlades, data.nearBlades);
            cmd.SetComputeBufferParam(cs, k, Ids.FarBlades, data.farBlades);
            cmd.SetComputeBufferParam(cs, k, Ids.Counters, m_Counters);

            cmd.SetComputeBufferParam(cs, s_KernelClear, Ids.Counters, m_Counters);
            cmd.DispatchCompute(cs, s_KernelClear, 1, 1, 1);
            cmd.DispatchCompute(cs, k, chunkCount, 1, 1);
            cmd.SetComputeBufferParam(cs, s_KernelFinalize, Ids.Counters, m_Counters);
            cmd.SetComputeBufferParam(cs, s_KernelFinalize, Ids.Args, data.args);
            cmd.DispatchCompute(cs, s_KernelFinalize, 1, 1, 1);
            // How many blades the view really had: past the capacity they were dropped (in GPU thread order - bare
            // stripes along the terrain's contours), so the next frames get bigger buffers. Never shrinks while alive.
            if (SystemInfo.supportsAsyncGPUReadback && data.capacity < k_MaxCapacity)
            {
                var target = data;
                cmd.RequestAsyncReadback(m_Counters, request =>
                {
                    if (request.hasError || target.args == null) return;
                    var counters = request.GetData<uint>();
                    long needed = System.Math.Max(counters[0], counters[1]);
                    if (needed <= target.capacity) return;
                    target.wanted = Mathf.Min(Mathf.NextPowerOfTwo((int)System.Math.Min(needed + needed / 4, k_MaxCapacity)), k_MaxCapacity);
                });
            }
            Graphics.ExecuteCommandBuffer(cmd);

            // Draw
            SetDrawProperties(m_NearProps, data.nearBlades, Mathf.Clamp(nearSegments, 1, 7), rect);
            SetDrawProperties(m_FarProps, data.farBlades, 1, rect);
            var bounds = new Bounds();
            bounds.SetMinMax(new Vector3(rect.xMin, minY, rect.yMin), new Vector3(rect.xMax, maxY, rect.yMax));
            var rp = new RenderParams(m_Material)
            {
                camera = camera,
                worldBounds = bounds,
                layer = gameObject.layer,
                shadowCastingMode = castShadows,
                receiveShadows = receiveShadows,
                motionVectorMode = MotionVectorGenerationMode.Object,
                lightProbeUsage = LightProbeUsage.BlendProbes,
                reflectionProbeUsage = ReflectionProbeUsage.BlendProbes,
                matProps = m_NearProps,
            };
            Graphics.RenderPrimitivesIndirect(rp, MeshTopology.Triangles, data.args, 1, 0);
            rp.matProps = m_FarProps;
            Graphics.RenderPrimitivesIndirect(rp, MeshTopology.Triangles, data.args, 1, 1);
        }

        void SetDrawProperties(MaterialPropertyBlock props, GraphicsBuffer blades, int segments, Rect rect)
        {
            float angle = windDirection * Mathf.Deg2Rad;
            props.SetBuffer(Ids.Blades, blades);
            props.SetVector(Ids.Shape, new Vector4(curvature, segments, interaction ? interactionStrength : 0f, groundNormal));
            props.SetVector(Ids.Wind, new Vector4(Mathf.Cos(angle), Mathf.Sin(angle), windStrength, windSpeed));
            props.SetVector(Ids.Wind2, new Vector4(1f / Mathf.Max(gustSize, 0.1f), sway, swayFrequency, 0f));
            props.SetVector(Ids.BaseColor, baseColor.linear);
            props.SetVector(Ids.TipColor, tipColor.linear);
            props.SetVector(Ids.DryColor, dryColor.linear);
            props.SetVector(Ids.Surface, new Vector4(translucency, smoothness, rootOcclusion, dryAmount));
            props.SetVector(Ids.Dry, new Vector4(1f / Mathf.Max(dryPatchSize, 0.1f), colorVariation, colorMap != null ? 1f : 0f, 0f));
            props.SetVector(Ids.GrassArea, new Vector4(rect.x, rect.y, 1f / rect.width, 1f / rect.height));
            props.SetTexture(Ids.ColorMap, colorMap != null ? colorMap : Texture2D.whiteTexture);
        }

        /// <summary>
        /// Paints the density mask: value 0 removes the grass, 1 grows it back, around a world position (radius in metres,
        /// hardness 0 soft .. 1 hard edge, opacity per call). Without a mask a white one (the mask resolution) is made. In
        /// play mode the asset is left alone - a copy is painted. The mask must be readable (Read/Write in its import settings;
        /// masks made by the PURR Grass inspector are).
        /// </summary>
        public bool PaintMask(Vector3 worldPosition, float radius, float value, float hardness = 0.5f, float opacity = 1f, int newMaskResolution = 1024)
        {
            Texture2D mask = activeMask;
            if (mask == null)
            {
                mask = CreateMask(newMaskResolution);
                if (Application.isPlaying)
                    m_RuntimeMask = mask;
                else
                    densityMask = mask;
            }
            else if (Application.isPlaying && m_RuntimeMask == null)
            {
                if (!mask.isReadable)
                    return false;
                m_RuntimeMask = Instantiate(mask);
                m_RuntimeMask.name = mask.name + " (runtime)";
                mask = m_RuntimeMask;
            }
            if (!mask.isReadable)
                return false;
            Rect rect = area;
            Vector2 uv = new Vector2((worldPosition.x - rect.x) / rect.width, (worldPosition.z - rect.y) / rect.height);
            Vector2 radiusUV = new Vector2(radius / rect.width, radius / rect.height);
            PaintTexture(mask, uv, radiusUV, value, hardness, opacity);
            return true;
        }

        /// <summary>A white R8 density mask (readable).</summary>
        public static Texture2D CreateMask(int resolution)
        {
            resolution = Mathf.Clamp(resolution, 16, 8192);
            var mask = new Texture2D(resolution, resolution, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
            {
                name = "PURR Grass Mask",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            var pixels = new Color32[resolution * resolution];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(255, 255, 255, 255);
            mask.SetPixels32(pixels);
            mask.Apply(false);
            return mask;
        }

        /// <summary>Paints the red channel of a readable texture around a UV position.</summary>
        public static void PaintTexture(Texture2D texture, Vector2 uv, Vector2 radiusUV, float value, float hardness, float opacity)
        {
            int w = texture.width, h = texture.height;
            float rx = Mathf.Max(radiusUV.x * w, 0.5f), ry = Mathf.Max(radiusUV.y * h, 0.5f);
            float cx = uv.x * w - 0.5f, cy = uv.y * h - 0.5f;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(cx - rx), 0, w - 1), x1 = Mathf.Clamp(Mathf.CeilToInt(cx + rx), 0, w - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(cy - ry), 0, h - 1), y1 = Mathf.Clamp(Mathf.CeilToInt(cy + ry), 0, h - 1);
            if (x1 < x0 || y1 < y0 || cx + rx < 0f || cy + ry < 0f || cx - rx > w || cy - ry > h)
                return;
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            Color[] block = texture.GetPixels(x0, y0, bw, bh);
            float inner = Mathf.Clamp01(hardness);
            value = Mathf.Clamp01(value);
            for (int y = 0; y < bh; y++)
            {
                for (int x = 0; x < bw; x++)
                {
                    float dx = (x0 + x - cx) / rx, dy = (y0 + y - cy) / ry;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    if (d >= 1f)
                        continue;
                    float falloff = inner >= 1f ? 1f : Mathf.Clamp01((1f - d) / (1f - inner));
                    float a = falloff * falloff * (3f - 2f * falloff) * Mathf.Clamp01(opacity);
                    ref Color c = ref block[y * bw + x];
                    c.r = Mathf.Lerp(c.r, value, a);
                    c.g = c.b = c.r;
                }
            }
            texture.SetPixels(x0, y0, bw, bh, block);
            texture.Apply(false);
        }

        /// <summary>Drops the runtime copy of the mask (back to the asset's).</summary>
        public void ResetRuntimeMask()
        {
            if (m_RuntimeMask != null)
                CoreUtils.Destroy(m_RuntimeMask);
            m_RuntimeMask = null;
        }

        void OnDrawGizmosSelected()
        {
            Rect rect = area;
            Terrain t = activeTerrain;
            float y = t != null ? t.GetPosition().y : transform.position.y;
            Gizmos.color = new Color(0.4f, 0.9f, 0.3f, 0.8f);
            Gizmos.DrawWireCube(new Vector3(rect.center.x, y, rect.center.y), new Vector3(rect.width, 0f, rect.height));
        }
    }
}

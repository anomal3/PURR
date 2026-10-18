using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR ray tracing scene: the geometry PURR's inline ray queries trace (PURR GI's probe rays, reflections), with the
    /// surface data a hit needs (PurrRtScene.hlsl) - per vertex the normal and uv0, per geometry (one sub-mesh with one
    /// material) its offsets, material and flags, per material the base colour (a slice of a texture array of the base maps
    /// at 128 x 128 with mips), the emission and the alpha test. Geometry providers fill it (VGeo's proxies, PURR's
    /// MeshRenderer provider); it is rebuilt when a provider's version changes. Inline ray queries need no shader binding
    /// table: the ray-tracing pipeline wrote a hit group record per instance and sub-mesh at every DispatchRays (3.5 ms of
    /// main thread per frame on the Bistro for PURR GI's three dispatches).
    /// </summary>
    public static class PurrRtScene
    {
        /// <summary>Adds geometry to the scene.</summary>
        public interface IGeometryProvider
        {
            /// <summary>Changes whenever the provider's geometry changes: the scene is rebuilt then.</summary>
            int Version { get; }

            /// <summary>Adds the provider's materials, geometry and instances.</summary>
            void AddGeometry(Builder builder);
        }

        [Flags]
        public enum GeometryFlags
        {
            None = 0,
            /// <summary>Back faces are surfaces too (foliage, thin sheets): hits report them as front faces.</summary>
            DoubleSided = 1,
            /// <summary>The material's base map alpha is tested (the geometry is traced as non-opaque).</summary>
            AlphaTest = 2,
            /// <summary>
            /// A simplified stand-in of a rendered surface (VGeo's proxies): shadow rays (PurrRtOccluded) that start under it
            /// leave through its back faces - those rays skip the back faces of single-sided proxies.
            /// </summary>
            Proxy = 4,
        }

        internal const int k_AlbedoSize = 128;
        const int k_MaterialStride = 4; // float4s per material

        static readonly List<IGeometryProvider> s_Providers = new List<IGeometryProvider>();
        static readonly List<int> s_BuiltVersions = new List<int>();
        static RayTracingAccelerationStructure s_Rtas;
        static GraphicsBuffer s_Vertices, s_Indices, s_Geometries, s_Instances, s_Materials;
        static RenderTexture s_Albedo;
        static Material s_InstanceMaterial;
        static bool s_Registered;
        static bool s_HasInstances;
        static readonly HashSet<Mesh> s_BuiltMeshes = new HashSet<Mesh>(); // meshes of the acceleration structure's instances
        static int s_BuildCount;

        // per-mesh vertex data and sub-mesh indices, kept across rebuilds
        sealed class MeshData
        {
            public uint[] vertices;   // 3 per vertex: octahedral normal (2 x snorm16), uv0.x, uv0.y (float bits)
            public int[][] indices;   // per sub-mesh, vertex indices of the mesh (base vertex applied); null: not triangles
        }

        static readonly Dictionary<Mesh, MeshData> s_MeshData = new Dictionary<Mesh, MeshData>();
        static readonly HashSet<Mesh> s_Unreadable = new HashSet<Mesh>();

        static class Ids
        {
            public static readonly int Scene = Shader.PropertyToID("_PurrRtScene");
            public static readonly int Vertices = Shader.PropertyToID("_PurrRtVertices");
            public static readonly int Indices = Shader.PropertyToID("_PurrRtIndices");
            public static readonly int Geometries = Shader.PropertyToID("_PurrRtGeometries");
            public static readonly int Instances = Shader.PropertyToID("_PurrRtInstances");
            public static readonly int Materials = Shader.PropertyToID("_PurrRtMaterials");
            public static readonly int Albedo = Shader.PropertyToID("_PurrRtAlbedo");
        }

        /// <summary>Inline ray tracing available (DX12 / Vulkan and a GPU with DXR 1.1) and the render feature PURR Ray Tracing on.</summary>
        public static bool Supported => HardwareSupported && PurrRenderFeatures.Current.rayTracing;

        /// <summary>The device can trace inline rays (DX12 / Vulkan and a GPU with DXR 1.1), whatever the render features say.</summary>
        public static bool HardwareSupported => SystemInfo.supportsRayTracing && SystemInfo.supportsInlineRayTracing;

        /// <summary>Diagnostics of the last build: instances, geometries, materials, textures, triangles, vertices.</summary>
        public static (int instances, int geometries, int materials, int textures, long triangles, long vertices) Stats { get; private set; }

        /// <summary>Milliseconds the last build took on the CPU (providers, data, acceleration structure call).</summary>
        public static double LastBuildMs { get; private set; }

        /// <summary>Builds so far (tests: a rebuild happened).</summary>
        public static int BuildCount => s_BuildCount;

        /// <summary>
        /// Triangles of meshes new to the acceleration structure (their bottom-level structures are built) per rebuild: the
        /// rest join in the following rebuilds. The quarry's first build (184 VGeo proxies, 4.7 M triangles, 9334 instances)
        /// in one frame, then PURR GI's first rays, hung the GPU of players (DEVICE_HUNG) and of the editor.
        /// </summary>
        public static int newTrianglesPerBuild = 1000000;

        /// <summary>The last build left meshes out (newTrianglesPerBuild): further builds follow until every mesh is in.</summary>
        public static bool WarmingUp { get; private set; }

        // meshes that were in a built acceleration structure (their bottom-level structures exist)
        static readonly HashSet<Mesh> s_WarmMeshes = new HashSet<Mesh>();

        public static void Register(IGeometryProvider provider)
        {
            if (provider != null && !s_Providers.Contains(provider))
                s_Providers.Add(provider);
        }

        public static void Unregister(IGeometryProvider provider)
        {
            s_Providers.Remove(provider);
        }

        static int s_Renders, s_RequestedAt = int.MinValue / 2;
        static bool s_FrameHooked;

        // GPU data a rebuild replaced stays alive for a few context renders and at least a second: commands recorded before
        // the rebuild (scheduled with ScriptableRenderContext.ExecuteCommandBuffer, submitted later) still bind it, and the GPU
        // runs a frame or two behind - rays of the previous frame may still traverse the old acceleration structure. Rebuilding
        // it in place (ClearInstances / AddInstances / Build) released the old instances' data under those rays and hung the
        // GPU after large scene changes (VGeo -> MeshRenderers, scene reloads).
        struct Retired
        {
            public GraphicsBuffer buffer;
            public RenderTexture texture;
            public RayTracingAccelerationStructure rtas;
            // the meshes a retired structure was built from, referenced until it is released: Resources.UnloadUnusedAssets
            // (entering Play Mode right after a scene opened, the next scene's load) destroyed meshes no one referenced any
            // more - and their bottom-level structures - under the retired structure and the frames in flight tracing it.
            // D3D12 debug layer then: "Resources in state D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE cannot be
            // transitioned", the command list failed to close, the device was lost (Bistro <-> quarry Play Mode entries:
            // 3 of ~30 before, none of 50 after; tools/hang_repro.py with -force-d3d12-debug)
            public Mesh[] meshes;
            public Object obj; // a provider's mesh the structures may reference: destroyed after them
            public int until;
            public double untilTime;
        }

        static readonly List<Retired> s_Retired = new List<Retired>();

        /// <summary>
        /// Asks for the scene to be kept up to date: it is rebuilt at the start of the following context renders
        /// (RenderPipelineManager.beginContextRendering, before PURR GI and the cameras record), never while commands that
        /// bind it are being recorded. Consumers check <see cref="Ready"/> after the request.
        /// </summary>
        public static void Request()
        {
            s_RequestedAt = s_Renders;
            EnsureHooked();
        }

        /// <summary>
        /// The scene exists, has instances and can be bound (no rebuild). An acceleration structure without instances is
        /// never traced: a frame between a scene unload and the providers' next poll (VGeo instances gone, MeshRenderers not
        /// seen yet) left one empty, and rays into it hung the GPU.
        /// </summary>
        public static bool Ready => Supported && s_Rtas != null && s_Vertices != null && s_Albedo != null && s_HasInstances && s_Renders >= s_ReadyAt;

        // a build inside the frame is recorded into the context (the pipeline's own ordering and barriers, like HDRP's
        // CommandBuffer.BuildRayTracingAccelerationStructure) and traced from the second context render after it on
        static int s_ReadyAt;

        /// <summary>Registers the scene's per-frame upkeep; PURR GI calls it before registering its own update.</summary>
        internal static void EnsureHooked()
        {
            if (s_FrameHooked)
                return;
            s_FrameHooked = true;
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
        }

        static void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            ++s_Renders;
            ReleaseRetired(false);
            // a mesh of the built scene was destroyed (scene unload, a provider's proxy): its GPU data goes with it, so the
            // scene is rebuilt before anything traces it again
            foreach (var m in s_BuiltMeshes)
                if (m == null)
                {
                    s_BuiltVersions.Clear();
                    break;
                }
            if (s_Renders - s_RequestedAt <= 8)
            {
                try
                {
                    Prepare(context);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    s_RequestedAt = int.MinValue / 2;
                }
            }
        }

        static void Retire(GraphicsBuffer buffer, RenderTexture texture = null, RayTracingAccelerationStructure rtas = null, Mesh[] meshes = null)
        {
            if (buffer != null || texture != null || rtas != null)
                s_Retired.Add(new Retired { buffer = buffer, texture = texture, rtas = rtas, meshes = meshes, until = s_Renders + 8, untilTime = Now + 1.0 });
        }

        // the current structure's meshes (see Retired.meshes), taken when it is retired
        static Mesh[] BuiltMeshesSnapshot()
        {
            var meshes = new Mesh[s_BuiltMeshes.Count];
            s_BuiltMeshes.CopyTo(meshes);
            return meshes;
        }

        static void Retire(RenderTexture texture) => Retire(null, texture);

        /// <summary>
        /// Stops tracing the current scene until the next rebuild: its acceleration structure is released later, like one a
        /// rebuild replaced. Called before the objects it was built from go away at once - entering or leaving Play Mode
        /// (the scene is reset from its backup), closing a scene, a provider releasing its meshes.
        /// </summary>
        public static void Suspend()
        {
            if (s_Rtas != null)
            {
                Retire(null, null, s_Rtas, BuiltMeshesSnapshot());
                s_Rtas = null;
            }
            s_BuiltMeshes.Clear();
            s_HasInstances = false;
            s_BuiltVersions.Clear();
        }

        /// <summary>
        /// Destroys a provider's mesh after the acceleration structures that may reference it (the scene is suspended first):
        /// destroying it at once released its GPU data while rays of frames in flight could still traverse it.
        /// </summary>
        public static void DestroyAfterScene(Object obj)
        {
            if (obj == null)
                return;
#if UNITY_EDITOR
            if (s_Reloading)
            {
                CoreUtils.Destroy(obj); // the scripts reload: nothing renders any more, and the retired list would be lost
                return;
            }
#endif
            Suspend();
            s_Retired.Add(new Retired { obj = obj, until = s_Renders + 8, untilTime = Now + 1.0 });
        }

        // a monotonic clock: Time.realtimeSinceStartup starts again at 0 when the editor enters Play Mode, so data retired
        // before it waited for minutes, and every Play Mode entry / exit left VGeo's proxy meshes, the old acceleration
        // structure and its buffers behind (Bistro: ~0.5 GB of video memory per cycle until D3D12 lost its device)
        static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

        static void ReleaseRetired(bool all)
        {
            double now = Now;
            // acceleration structures first, then the data and the meshes they were built from
            for (int pass = 0; pass < 2; ++pass)
                for (int i = s_Retired.Count - 1; i >= 0; --i)
                {
                    var r = s_Retired[i];
                    if (!all && (s_Renders < r.until || now < r.untilTime))
                        continue;
                    if ((pass == 0) != (r.rtas != null))
                        continue;
                    r.rtas?.Dispose();
                    r.buffer?.Release();
                    if (r.texture != null)
                    {
                        r.texture.Release();
                        CoreUtils.Destroy(r.texture);
                    }
                    if (r.obj != null)
                        CoreUtils.Destroy(r.obj);
                    s_Retired.RemoveAt(i);
                }
        }

#if UNITY_EDITOR
        // entering / leaving Play Mode resets the scene from its backup and a closing scene destroys its objects: nothing may
        // trace the structure built from them from then on (the editor lost its D3D12 device entering Play Mode now and then:
        // a barrier on a resource in the acceleration-structure state)
        [UnityEditor.InitializeOnLoadMethod]
        static void HookEditor()
        {
            UnityEditor.EditorApplication.playModeStateChanged += state =>
            {
                if (state == UnityEditor.PlayModeStateChange.ExitingEditMode || state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
                    Suspend();
            };
            UnityEditor.SceneManagement.EditorSceneManager.sceneClosing += (scene, removing) => Suspend();
            // a script reload loses the static references: the acceleration structure, its buffers, the albedo array and
            // everything retired (VGeo's ~2200 GI proxy meshes of the Bistro, HideAndDontSave) stayed in video memory -
            // ~0.45 GB per reload until D3D12 lost its device after a day of edits
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += () =>
            {
                s_Reloading = true;
                Release();
            };
        }

        static bool s_Reloading;
#endif

        /// <summary>
        /// The scene, rebuilt when a provider changed; false without inline ray tracing. PURR's MeshRenderer provider is
        /// registered on the first use. Only for code outside the frame's rendering (tests, debug views): frame consumers
        /// use <see cref="Request"/> / <see cref="Ready"/>.
        /// </summary>
        public static bool Prepare() => Prepare(null);

        static bool Prepare(ScriptableRenderContext? context)
        {
            if (!Supported)
                return false;
            if (!s_Registered)
            {
                s_Registered = true;
                Register(PurrRtMeshRenderers.Instance);
            }
            bool dirty = s_Rtas == null || s_BuiltVersions.Count != s_Providers.Count;
            for (int i = 0; !dirty && i < s_Providers.Count; ++i)
                dirty = s_BuiltVersions[i] != s_Providers[i].Version;
            if (dirty)
                Rebuild(context);
            return Ready;
        }

        /// <summary>Binds the scene (acceleration structure, buffers, albedo array) to a compute kernel.</summary>
        public static void Bind(CommandBuffer cmd, ComputeShader shader, int kernel)
        {
            cmd.SetRayTracingAccelerationStructure(shader, kernel, Ids.Scene, s_Rtas);
            cmd.SetComputeBufferParam(shader, kernel, Ids.Vertices, s_Vertices);
            cmd.SetComputeBufferParam(shader, kernel, Ids.Indices, s_Indices);
            cmd.SetComputeBufferParam(shader, kernel, Ids.Geometries, s_Geometries);
            cmd.SetComputeBufferParam(shader, kernel, Ids.Instances, s_Instances);
            cmd.SetComputeBufferParam(shader, kernel, Ids.Materials, s_Materials);
            cmd.SetComputeTextureParam(shader, kernel, Ids.Albedo, s_Albedo);
        }

        /// <summary>Marks every provider's geometry stale (the next Prepare rebuilds).</summary>
        public static void Invalidate() => s_BuiltVersions.Clear();

        /// <summary>Releases the scene's GPU data (kept: providers and the per-mesh data).</summary>
        public static void Release()
        {
            ReleaseRetired(true);
            s_Rtas?.Dispose();
            s_Rtas = null;
            foreach (var b in new[] { s_Vertices, s_Indices, s_Geometries, s_Instances, s_Materials })
                b?.Release();
            s_Vertices = s_Indices = s_Geometries = s_Instances = s_Materials = null;
            s_HasInstances = false;
            s_WarmMeshes.Clear();
            if (s_Albedo != null)
            {
                s_Albedo.Release();
                CoreUtils.Destroy(s_Albedo);
                s_Albedo = null;
            }
            s_BuiltVersions.Clear();
        }

        static void Rebuild(ScriptableRenderContext? context)
        {
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            // per-mesh data of destroyed meshes goes (a destroyed UnityEngine.Object compares equal to null)
            List<Mesh> gone = null;
            foreach (var m in s_MeshData.Keys)
                if (m == null)
                    (gone ??= new List<Mesh>()).Add(m);
            if (gone != null)
                foreach (var m in gone)
                    s_MeshData.Remove(m);

            var builder = new Builder();
            s_BuiltVersions.Clear();
            foreach (var p in s_Providers)
            {
                s_BuiltVersions.Add(p.Version);
                try
                {
                    p.AddGeometry(builder);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            // a new acceleration structure per build, the previous one retired (see Retired)
            var rtas = new RayTracingAccelerationStructure(new RayTracingAccelerationStructure.Settings
            {
                managementMode = RayTracingAccelerationStructure.ManagementMode.Manual,
                rayTracingModeMask = RayTracingAccelerationStructure.RayTracingModeMask.Everything,
                layerMask = -1,
            });
            if (s_InstanceMaterial == null)
            {
                // the acceleration structure wants a material per instance; inline queries never run it
                var shader = Shader.Find("Hidden/PURR/GIHit");
                if (shader != null)
                    s_InstanceMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, name = "PURR RT instance" };
            }
            var instanceTable = new List<uint>();
            var previousMeshes = BuiltMeshesSnapshot(); // kept with the structure this build replaces (Retired.meshes)
            s_BuiltMeshes.Clear();
            s_WarmMeshes.RemoveWhere(m => m == null);
            var newMeshes = new HashSet<Mesh>();
            long newTriangles = 0;
            bool deferred = false;
            foreach (var g in builder.m_Groups)
            {
                var geo = builder.m_Geometries[g.geometry];
                // a mesh new to the structure: its bottom-level build counts against this build's budget (at least one
                // mesh per build, whatever its size)
                if (!s_WarmMeshes.Contains(geo.mesh) && !newMeshes.Contains(geo.mesh))
                {
                    long meshTriangles = 0;
                    for (int s = 0; s < geo.mesh.subMeshCount; ++s)
                        meshTriangles += geo.mesh.GetIndexCount(s) / 3;
                    if (newTriangles > 0 && newTriangles + meshTriangles > newTrianglesPerBuild)
                    {
                        deferred = true;
                        continue;
                    }
                    newTriangles += meshTriangles;
                    newMeshes.Add(geo.mesh);
                }
                bool opaque = (geo.flags & GeometryFlags.AlphaTest) == 0;
                var config = new RayTracingMeshInstanceConfig
                {
                    mesh = geo.mesh,
                    subMeshIndex = (uint)geo.subMesh,
                    subMeshFlags = opaque ? RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly : RayTracingSubMeshFlags.Enabled,
                    material = s_InstanceMaterial,
                    // no triangle culling: P4 had it on every single-sided instance for the reflection rays and the editor's
                    // GPU hung after large scene changes; 17.4.26 had it on VGeo's proxies for the shadow rays and the GPU hung
                    // entering Play Mode in the Bistro (PurrRtOccluded skips the proxies' back faces in the shader instead)
                    enableTriangleCulling = false,
                    mask = 0xFF,
                };
                if (rtas.AddInstances(in config, g.matrices, g.count, 0, (uint)instanceTable.Count) == 0)
                    continue;
                s_BuiltMeshes.Add(geo.mesh);
                for (int i = 0; i < g.count; ++i)
                    instanceTable.Add((uint)g.geometry);
            }
            if (context.HasValue)
            {
                var cmd = CommandBufferPool.Get("PURR RT scene build");
                cmd.BuildRayTracingAccelerationStructure(rtas);
                context.Value.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
                s_ReadyAt = s_Renders + 2;
            }
            else
            {
                rtas.Build(); // outside the frame (tests, debug views): traced right away
                s_ReadyAt = s_Renders;
            }
            Retire(null, null, s_Rtas, previousMeshes);
            s_Rtas = rtas;

            Upload(ref s_Vertices, builder.m_Vertices, builder.m_VertexCount * 3, 12, "PURR RT vertices");
            Upload(ref s_Indices, builder.m_Indices, builder.m_IndexCount, 4, "PURR RT indices");
            var geometries = new uint[Mathf.Max(1, builder.m_Geometries.Count) * 4];
            for (int i = 0; i < builder.m_Geometries.Count; ++i)
            {
                var g = builder.m_Geometries[i];
                geometries[i * 4 + 0] = (uint)g.firstVertex;
                geometries[i * 4 + 1] = (uint)g.firstIndex;
                geometries[i * 4 + 2] = (uint)g.material;
                geometries[i * 4 + 3] = (uint)g.flags;
            }
            Upload(ref s_Geometries, geometries, geometries.Length, 16, "PURR RT geometries");
            s_HasInstances = instanceTable.Count > 0;
            if (instanceTable.Count == 0)
                instanceTable.Add(0);
            Upload(ref s_Instances, instanceTable.ToArray(), instanceTable.Count, 4, "PURR RT instances");
            if (builder.m_Materials.Count == 0)
                builder.AddMaterial(null, Color.white, new Vector4(1f, 1f, 0f, 0f), -1f, Color.black, null);
            var materials = builder.m_Materials.ToArray();
            Retire(s_Materials);
            s_Materials = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(materials.Length), 16) { name = "PURR RT materials" };
            s_Materials.SetData(materials);
            BuildAlbedo(builder.m_Textures);

            long tris = 0;
            foreach (var g in builder.m_Groups)
                tris += (long)builder.m_Geometries[g.geometry].indexCount / 3 * g.count;
            Stats = (instanceTable.Count, builder.m_Geometries.Count, builder.m_Materials.Count / k_MaterialStride, builder.m_Textures.Count, tris, builder.m_VertexCount);
            s_BuildCount++;
            LastBuildMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            s_WarmMeshes.UnionWith(newMeshes);
            // meshes left out: the next Prepare builds again (the deferred ones join while the others are warm)
            WarmingUp = deferred;
            if (deferred)
                s_BuiltVersions.Clear();
        }

        static void Upload(ref GraphicsBuffer buffer, Array data, int count, int stride, string name)
        {
            int elements = Mathf.Max(1, count * 4 / stride);
            Retire(buffer); // new data in a new buffer (see Retired)
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(elements, 1), stride) { name = name };
            if (count > 0)
                buffer.SetData(data, 0, 0, count); // count: elements of the managed array (uint)
        }

        // base maps (slice 0 white) at 128 x 128 with mips; the blit's derivatives pick the source mip, so large maps are filtered
        static void BuildAlbedo(List<Texture> textures)
        {
            int slices = textures.Count + 1;
            // a new array per build as well (see Retired); the blits below fill it
            {
                Retire(s_Albedo);
                s_Albedo = new RenderTexture(new RenderTextureDescriptor(k_AlbedoSize, k_AlbedoSize, GraphicsFormat.R8G8B8A8_SRGB, 0)
                {
                    dimension = TextureDimension.Tex2DArray,
                    volumeDepth = slices,
                    useMipMap = true,
                    autoGenerateMips = false,
                    msaaSamples = 1,
                })
                {
                    name = "PURR RT albedo",
                    hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Trilinear,
                };
                s_Albedo.Create();
            }
            Graphics.Blit(Texture2D.whiteTexture, s_Albedo, 0, 0);
            for (int i = 0; i < textures.Count; ++i)
                Graphics.Blit(textures[i] != null ? textures[i] : Texture2D.whiteTexture, s_Albedo, 0, i + 1);
            s_Albedo.GenerateMips();
        }

        internal struct GeometryRecord
        {
            public Mesh mesh;
            public int subMesh, firstVertex, firstIndex, indexCount, material;
            public GeometryFlags flags;
        }

        internal struct InstanceGroup
        {
            public int geometry, count;
            public Matrix4x4[] matrices;
        }

        /// <summary>Collects materials, geometry and instances of the providers during a rebuild.</summary>
        public sealed class Builder
        {
            internal readonly List<Vector4> m_Materials = new List<Vector4>();
            internal readonly List<Texture> m_Textures = new List<Texture>();
            internal readonly List<GeometryRecord> m_Geometries = new List<GeometryRecord>();
            internal readonly List<InstanceGroup> m_Groups = new List<InstanceGroup>();
            internal uint[] m_Vertices = new uint[3 * 65536];
            internal int m_VertexCount;
            internal uint[] m_Indices = new uint[3 * 65536];
            internal int m_IndexCount;
            readonly Dictionary<Texture, int> m_Slices = new Dictionary<Texture, int>();
            readonly Dictionary<Material, int> m_MaterialIds = new Dictionary<Material, int>();
            readonly Dictionary<(Mesh, int, int, GeometryFlags), int> m_GeometryIds = new Dictionary<(Mesh, int, int, GeometryFlags), int>();
            readonly Dictionary<Mesh, int> m_FirstVertex = new Dictionary<Mesh, int>();
            readonly Dictionary<(Mesh, int), (int first, int count)> m_SubMeshIndices = new Dictionary<(Mesh, int), (int, int)>();

            internal Builder() { }

            /// <summary>True for materials that let light through (transparent surface type or queue): providers skip them.</summary>
            public static bool IsTransparent(Material m) =>
                m != null && ((m.HasProperty("_SurfaceType") && m.GetFloat("_SurfaceType") > 0.5f) || m.renderQueue > (int)RenderQueue.GeometryLast);

            /// <summary>Flags of a material: double-sided (HDRP's _DoubleSidedEnable, Cull Off) and alpha test.</summary>
            public static GeometryFlags FlagsOf(Material m)
            {
                var f = GeometryFlags.None;
                if (m == null)
                    return f;
                if ((m.HasProperty("_DoubleSidedEnable") && m.GetFloat("_DoubleSidedEnable") > 0.5f) || (m.HasProperty("_CullMode") && m.GetFloat("_CullMode") < 0.5f))
                    f |= GeometryFlags.DoubleSided;
                if (m.IsKeywordEnabled("_ALPHATEST_ON") || (m.HasProperty("_AlphaCutoffEnable") && m.GetFloat("_AlphaCutoffEnable") > 0.5f))
                    f |= GeometryFlags.AlphaTest;
                return f;
            }

            /// <summary>
            /// A material from an HDRP material: base colour map and colour (HDRP/Lit, Shader Graphs by the usual property
            /// names), alpha cutoff, emissive colour and map.
            /// </summary>
            public int AddMaterial(Material m)
            {
                if (m != null && m_MaterialIds.TryGetValue(m, out int id))
                    return id;
                Texture map = null;
                var color = Color.white;
                var st = new Vector4(1f, 1f, 0f, 0f);
                float cutoff = -1f;
                var emission = Color.black;
                Texture emissionMap = null;
                if (m != null)
                {
                    if (m.HasProperty("_BaseColorMap"))
                    {
                        map = m.GetTexture("_BaseColorMap");
                        var scale = m.GetTextureScale("_BaseColorMap");
                        var offset = m.GetTextureOffset("_BaseColorMap");
                        st = new Vector4(scale.x, scale.y, offset.x, offset.y);
                    }
                    if (map == null)
                        map = GraphTexture(m, s_BaseMapNames);
                    if (m.HasProperty("_BaseColor"))
                        color = m.GetColor("_BaseColor");
                    else if (m.HasProperty("_Color"))
                        color = m.GetColor("_Color");
                    if ((FlagsOf(m) & GeometryFlags.AlphaTest) != 0)
                        cutoff = m.HasProperty("_AlphaCutoff") ? m.GetFloat("_AlphaCutoff") : GraphFloat(m, s_CutoffNames, 0.5f);
                    if (m.HasProperty("_EmissiveColor"))
                    {
                        emission = m.GetColor("_EmissiveColor"); // HDRP keeps it linear (x intensity)
                        if (m.HasProperty("_EmissiveColorMap"))
                            emissionMap = m.GetTexture("_EmissiveColorMap");
                    }
                }
                id = AddMaterial(map, color, st, cutoff, emission, emissionMap);
                if (m != null)
                    m_MaterialIds[m] = id;
                return id;
            }

            /// <summary>
            /// A material: base map (sRGB) x base colour (gamma-space colour as authored), map scale / offset, alpha cutoff
            /// (below 0: none), linear emission x emission map.
            /// </summary>
            public int AddMaterial(Texture baseMap, Color baseColor, Vector4 st, float alphaCutoff, Color emission, Texture emissionMap)
            {
                int id = m_Materials.Count / k_MaterialStride;
                var lin = baseColor.linear;
                m_Materials.Add(new Vector4(lin.r, lin.g, lin.b, Slice(baseMap)));
                m_Materials.Add(st);
                bool emits = emission.maxColorComponent > 0f;
                m_Materials.Add(new Vector4(emission.r, emission.g, emission.b, emits && emissionMap != null ? Slice(emissionMap) : -1f));
                m_Materials.Add(new Vector4(alphaCutoff, baseColor.a, 0f, 0f));
                return id;
            }

            int Slice(Texture t)
            {
                if (t == null)
                    return 0;
                if (!m_Slices.TryGetValue(t, out int s))
                {
                    m_Textures.Add(t);
                    s = m_Textures.Count; // slice 0: white
                    m_Slices[t] = s;
                }
                return s;
            }

            /// <summary>
            /// One sub-mesh of a mesh with a material (<see cref="AddMaterial(Material)"/>); -1 when the mesh's data cannot
            /// be read (players need Read/Write enabled; the editor reads every mesh).
            /// </summary>
            public int AddGeometry(Mesh mesh, int subMesh, int material, GeometryFlags flags)
            {
                if (mesh == null || subMesh < 0 || subMesh >= mesh.subMeshCount)
                    return -1;
                if (m_GeometryIds.TryGetValue((mesh, subMesh, material, flags), out int id))
                    return id;
                var data = GetMeshData(mesh);
                if (data == null || data.indices[subMesh] == null || data.indices[subMesh].Length < 3)
                    return -1;
                if (!m_FirstVertex.TryGetValue(mesh, out int firstVertex))
                {
                    firstVertex = m_VertexCount;
                    Append(ref m_Vertices, m_VertexCount * 3, data.vertices, data.vertices.Length);
                    m_VertexCount += data.vertices.Length / 3;
                    m_FirstVertex[mesh] = firstVertex;
                }
                if (!m_SubMeshIndices.TryGetValue((mesh, subMesh), out var range))
                {
                    var src = data.indices[subMesh];
                    EnsureCapacity(ref m_Indices, m_IndexCount + src.Length);
                    for (int i = 0; i < src.Length; ++i)
                        m_Indices[m_IndexCount + i] = (uint)src[i];
                    range = (m_IndexCount, src.Length);
                    m_IndexCount += src.Length;
                    m_SubMeshIndices[(mesh, subMesh)] = range;
                }
                id = m_Geometries.Count;
                m_Geometries.Add(new GeometryRecord
                {
                    mesh = mesh, subMesh = subMesh, firstVertex = firstVertex, firstIndex = range.first, indexCount = range.count,
                    material = material, flags = flags,
                });
                m_GeometryIds[(mesh, subMesh, material, flags)] = id;
                return id;
            }

            /// <summary>Instances of a geometry (object-to-world matrices; the array is kept until the build ends).</summary>
            public void AddInstances(int geometry, Matrix4x4[] matrices, int count)
            {
                if (geometry < 0 || geometry >= m_Geometries.Count || matrices == null || count <= 0)
                    return;
                m_Groups.Add(new InstanceGroup { geometry = geometry, matrices = matrices, count = Mathf.Min(count, matrices.Length) });
            }

            static void Append(ref uint[] dst, int at, uint[] src, int count)
            {
                EnsureCapacity(ref dst, at + count);
                Array.Copy(src, 0, dst, at, count);
            }

            static void EnsureCapacity(ref uint[] a, int n)
            {
                if (a.Length < n)
                    Array.Resize(ref a, Mathf.NextPowerOfTwo(n));
            }
        }

        static MeshData GetMeshData(Mesh mesh)
        {
            if (s_MeshData.TryGetValue(mesh, out var d))
                return d;
            if (s_Unreadable.Contains(mesh))
                return null;
            try
            {
                using var array = Mesh.AcquireReadOnlyMeshData(mesh);
                var md = array[0];
                int n = md.vertexCount;
                var normals = new NativeArray<Vector3>(n, Allocator.Temp);
                var uvs = new NativeArray<Vector2>(n, Allocator.Temp);
                if (md.HasVertexAttribute(VertexAttribute.Normal))
                    md.GetNormals(normals);
                else
                    for (int i = 0; i < n; ++i)
                        normals[i] = Vector3.up;
                if (md.HasVertexAttribute(VertexAttribute.TexCoord0))
                    md.GetUVs(0, uvs);
                d = new MeshData { vertices = new uint[n * 3], indices = new int[md.subMeshCount][] };
                for (int i = 0; i < n; ++i)
                {
                    d.vertices[i * 3 + 0] = PackNormal(normals[i]);
                    d.vertices[i * 3 + 1] = FloatBits(uvs[i].x);
                    d.vertices[i * 3 + 2] = FloatBits(uvs[i].y);
                }
                normals.Dispose();
                uvs.Dispose();
                for (int s = 0; s < md.subMeshCount; ++s)
                {
                    var desc = md.GetSubMesh(s);
                    if (desc.topology != MeshTopology.Triangles || desc.indexCount < 3)
                        continue;
                    var idx = new NativeArray<int>(desc.indexCount, Allocator.Temp);
                    md.GetIndices(idx, s, true);
                    d.indices[s] = idx.ToArray();
                    idx.Dispose();
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"PURR RT: mesh '{mesh.name}' cannot be read ({e.Message}); it is left out of the ray tracing scene (enable Read/Write).");
                s_Unreadable.Add(mesh);
                return null;
            }
            s_MeshData[mesh] = d;
            return d;
        }

        static uint FloatBits(float f) => (uint)BitConverter.SingleToInt32Bits(f);

        // octahedral normal, two snorm16 (x low, y high): PurrRtScene.hlsl PurrRtDecodeNormal
        static uint PackNormal(Vector3 n)
        {
            float l1 = Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z);
            if (l1 < 1e-20f)
                return 0x7FFFu << 16; // (0, 1): any direction
            n /= l1;
            float ox = n.x, oy = n.y;
            if (n.z < 0f)
            {
                ox = (1f - Mathf.Abs(n.y)) * (n.x >= 0f ? 1f : -1f);
                oy = (1f - Mathf.Abs(n.x)) * (n.y >= 0f ? 1f : -1f);
            }
            uint x = (uint)(Mathf.Clamp(Mathf.RoundToInt(ox * 32767f), -32767, 32767) & 0xFFFF);
            uint y = (uint)(Mathf.Clamp(Mathf.RoundToInt(oy * 32767f), -32767, 32767) & 0xFFFF);
            return x | (y << 16);
        }

        static readonly string[] s_BaseMapNames = { "Base Map", "_MainTex", "_BaseColorMap", "_BaseMap", "Base Color Map", "Albedo", "_AlbedoMap" };
        static readonly string[] s_CutoffNames = { "Alpha Clip Threshold", "_AlphaClipThreshold", "_AlphaCutoff", "_Cutoff", "Alpha Cutoff" };

        // a graph's texture / float by display or reference name (first name in the list wins)
        static Texture GraphTexture(Material m, string[] names)
        {
            var shader = m.shader;
            Texture best = null;
            int bestRank = int.MaxValue;
            for (int i = 0; i < shader.GetPropertyCount(); ++i)
            {
                if (shader.GetPropertyType(i) != ShaderPropertyType.Texture || shader.GetPropertyTextureDimension(i) != TextureDimension.Tex2D)
                    continue;
                int rank = Rank(shader.GetPropertyDescription(i), shader.GetPropertyName(i), names);
                if (rank >= bestRank)
                    continue;
                var t = m.GetTexture(shader.GetPropertyName(i));
                if (t != null)
                {
                    bestRank = rank;
                    best = t;
                }
            }
            return best;
        }

        static float GraphFloat(Material m, string[] names, float fallback)
        {
            var shader = m.shader;
            int bestRank = int.MaxValue;
            float value = fallback;
            for (int i = 0; i < shader.GetPropertyCount(); ++i)
            {
                var type = shader.GetPropertyType(i);
                if (type != ShaderPropertyType.Float && type != ShaderPropertyType.Range)
                    continue;
                int rank = Rank(shader.GetPropertyDescription(i), shader.GetPropertyName(i), names);
                if (rank < bestRank)
                {
                    bestRank = rank;
                    value = m.GetFloat(shader.GetPropertyName(i));
                }
            }
            return value;
        }

        static int Rank(string display, string reference, string[] names)
        {
            for (int k = 0; k < names.Length; ++k)
                if (string.Equals(display, names[k], StringComparison.OrdinalIgnoreCase) || string.Equals(reference, names[k], StringComparison.OrdinalIgnoreCase))
                    return k;
            return int.MaxValue;
        }
    }
}

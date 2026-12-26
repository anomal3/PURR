using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine.Jobs;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Skinning: the SkinnedMeshRenderer on this object skinned by PURR's compute shader from a compact vertex format and
    /// drawn as a traditional mesh by a MeshRenderer of its own (no meshlets: without cluster culling they gain nothing, and
    /// culling clusters of a mesh that bones and blend shapes deform arbitrarily is brittle). Rest vertices take 32 bytes
    /// (Unity's skinned vertex with its skin data ~80), blend shapes only the vertices they move (16 bytes each) and only
    /// the shapes with a weight run; the draw mesh carries each vertex's motion since the last frame (URP's precomputed
    /// velocity: motion vectors for TAA and motion blur). The animation keeps driving the SkinnedMeshRenderer's bones and
    /// blend shape weights; the SkinnedMeshRenderer itself no longer renders or skins. Once per frame, before the cameras
    /// render, one Burst job computes every instance's bone matrices into one buffer and one command buffer skins them all
    /// (per instance on the main thread: its blend shape weights only).
    /// Project Settings > Graphics > URP > PURR: PURR Skinning (off: the SkinnedMeshRenderer renders again).
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SkinnedMeshRenderer))]
    [AddComponentMenu("Rendering/PURR Skinned Mesh")]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrSkinnedMesh.png")]
    public sealed class PurrSkinnedMesh : MonoBehaviour
    {
        [Tooltip("Skin the mesh also while no camera (or shadow) sees it.")]
        public bool updateWhenOffscreen;

        [Tooltip("The vertices' motion for URP's motion vectors (the materials' precomputed velocity): TAA and motion blur follow the deformation.")]
        public bool motionVectors = true;

        /// <summary>Vertex bytes of the compact rest format.</summary>
        public const int RestStride = 32;
        /// <summary>Vertex bytes of the draw mesh's dynamic stream (position, normal, tangent, motion; the uv in a static stream).</summary>
        public const int OutputStride = 36;

        static class Ids
        {
            public static readonly int Rest = Shader.PropertyToID("_PurrSkinRest");
            public static readonly int Bones = Shader.PropertyToID("_PurrSkinBones");
            public static readonly int Shapes = Shader.PropertyToID("_PurrSkinShapes");
            public static readonly int Active = Shader.PropertyToID("_PurrSkinActive");
            public static readonly int Accum = Shader.PropertyToID("_PurrSkinAccum");
            public static readonly int Out = Shader.PropertyToID("_PurrSkinOut");
            public static readonly int PrevBones = Shader.PropertyToID("_PurrSkinPrevBones");
            public static readonly int BoundsMin = Shader.PropertyToID("_PurrSkinBoundsMin");
            public static readonly int BoundsSize = Shader.PropertyToID("_PurrSkinBoundsSize");
            public static readonly int Params = Shader.PropertyToID("_PurrSkinParams");
            public static readonly int BoneOffset = Shader.PropertyToID("_PurrSkinBoneOffset");
        }

        // every built instance's bones in one list: the job's transforms, their bind poses, the rows it writes (3 per bone)
        // and the buffer they go to - rebuilt when an instance is built or released
        static TransformAccessArray s_BoneAccess;
        static NativeArray<float4x4> s_BindPoses;
        static NativeArray<float4> s_Rows;
        static GraphicsBuffer s_BoneBuffer, s_PrevBoneBuffer; // this frame's rows and the last frame's (swapped every frame)
        static bool s_PrevBonesValid;
        static bool s_BonesDirty = true;
        static int s_DispatchFrame = -1;
        static bool s_Hooked;
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Skinning");

        [BurstCompile]
        struct BoneJob : IJobParallelForTransform
        {
            [ReadOnly] public NativeArray<float4x4> bindPoses;
            [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<float4> rows;

            public void Execute(int index, TransformAccess t)
            {
                float4x4 m = math.mul((float4x4)t.localToWorldMatrix, bindPoses[index]);
                rows[index * 3] = new float4(m.c0.x, m.c1.x, m.c2.x, m.c3.x);
                rows[index * 3 + 1] = new float4(m.c0.y, m.c1.y, m.c2.y, m.c3.y);
                rows[index * 3 + 2] = new float4(m.c0.z, m.c1.z, m.c2.z, m.c3.z);
            }
        }

        static ComputeShader s_Shader;
        static int s_KBlend = -1, s_KSkin = -1;
        static readonly List<PurrSkinnedMesh> s_Active = new List<PurrSkinnedMesh>();
        static readonly HashSet<Mesh> s_WarnedUnbaked = new HashSet<Mesh>();

        /// <summary>Diagnostics: no bone job, no dispatch (the meshes keep their last pose) - the cost of the rest.</summary>
        public static bool debugSkipDispatch;

        /// <summary>Diagnostics: the dispatches run but skin nothing - their overhead alone.</summary>
        public static bool debugEmptyKernel;

        /// <summary>Skinned meshes PURR skinned this frame (diagnostics).</summary>
        public static int SkinnedThisFrame { get; private set; }
        /// <summary>Vertices PURR skinned this frame (diagnostics).</summary>
        public static int VerticesThisFrame { get; private set; }

        SkinnedMeshRenderer m_Source;
        Mesh m_SourceMesh;
        GameObject m_Draw;
        MeshRenderer m_Renderer;
        Mesh m_Output;
        GraphicsBuffer m_Rest, m_Shapes, m_Active, m_Accum;
        GraphicsBuffer m_OutputBuffer;
        Material[] m_Materials;
        Transform[] m_BoneTransforms;
        Matrix4x4[] m_BindPoses;
        int m_BoneOffset;
        int m_Vertices;
        Vector3 m_BoundsMin, m_BoundsSize;
        // blend shapes: per shape its first entry and entry count (the last frame's)
        int[] m_ShapeFirst, m_ShapeCount;
        float[] m_ShapeFrameWeight;
        Vector4[] m_ActiveData;
        int m_ActiveShapes, m_ActiveEntries;
        bool m_Valid, m_ResetMotion = true, m_SkinThisFrame;

        /// <summary>The MeshRenderer that draws the skinned mesh (null while PURR Skinning is off).</summary>
        public MeshRenderer DrawRenderer => m_Renderer;

        /// <summary>Whether PURR skins this mesh (the render feature on, the mesh built).</summary>
        public bool Active => m_Valid && isActiveAndEnabled;

        void OnEnable()
        {
            m_Source = GetComponent<SkinnedMeshRenderer>();
            s_Active.Add(this);
            if (!s_Hooked)
            {
                s_Hooked = true;
                RenderPipelineManager.beginContextRendering += DispatchAll;
            }
        }

        void OnDisable()
        {
            s_Active.Remove(this);
            Release();
            if (s_Active.Count == 0)
                ReleaseShared();
        }

        // the last instance gone: the shared bone list and buffer
        static void ReleaseShared()
        {
            if (s_BoneAccess.isCreated)
                s_BoneAccess.Dispose();
            if (s_BindPoses.IsCreated)
                s_BindPoses.Dispose();
            if (s_Rows.IsCreated)
                s_Rows.Dispose();
            s_BoneBuffer?.Release();
            s_PrevBoneBuffer?.Release();
            s_BoneBuffer = s_PrevBoneBuffer = null;
            s_BonesDirty = true;
        }

        void Release()
        {
            if (m_Source != null)
                m_Source.forceRenderingOff = false;
            if (m_Draw != null)
                CoreUtils.Destroy(m_Draw);
            m_Draw = null;
            m_Renderer = null;
            if (m_Output != null)
                CoreUtils.Destroy(m_Output);
            m_Output = null;
            if (m_Materials != null)
                foreach (var m in m_Materials)
                    if (m != null)
                        CoreUtils.Destroy(m);
            m_Materials = null;
            m_OutputBuffer?.Dispose();
            m_OutputBuffer = null;
            foreach (var b in new[] { m_Rest, m_Shapes, m_Active, m_Accum })
                b?.Release();
            m_Rest = m_Shapes = m_Active = m_Accum = null;
            if (m_Valid)
                s_BonesDirty = true;
            m_Valid = false;
            m_SkinThisFrame = false;
            m_SourceMesh = null;
        }

        static bool Supported()
        {
            if (!SystemInfo.supportsComputeShaders)
                return false;
            if (s_Shader == null)
            {
                s_Shader = Resources.Load<ComputeShader>("PurrSkinning");
                if (s_Shader == null)
                    return false;
                s_KBlend = s_Shader.FindKernel("BlendShapes");
                s_KSkin = s_Shader.FindKernel("Skin");
            }
            return true;
        }

        static uint Unorm16(float v) => (uint)Mathf.Clamp(Mathf.RoundToInt(v * 65535f), 0, 65535);
        static uint Snorm16(float v) => (uint)Mathf.Clamp(Mathf.RoundToInt(v * 32767f) + 32767, 0, 65534);
        static uint Unorm8(float v) => (uint)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        static Vector2 OctEncode(Vector3 n)
        {
            n /= Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z) + 1e-12f;
            var e = new Vector2(n.x, n.y);
            if (n.z < 0f)
                e = new Vector2((1f - Mathf.Abs(n.y)) * (n.x >= 0f ? 1f : -1f), (1f - Mathf.Abs(n.x)) * (n.y >= 0f ? 1f : -1f));
            return e;
        }

        /// <summary>
        /// The compact format of a skinned mesh, baked on the CPU once: in the Editor when the component is added or validated
        /// (Edit Mode reads meshes without Read/Write), at run time when the mesh is readable.
        /// </summary>
        [System.Serializable]
        public sealed class BakedData
        {
            public Mesh mesh;
            public int vertices;
            public bool hasSkin;
            public Vector3 boundsMin, boundsSize;
            public uint[] rest;                 // 8 per vertex
            public uint[] shapeEntries;         // 4 per moved vertex
            public int[] shapeFirst, shapeCount;
            public float[] shapeFrameWeight;
            public int[] indices;
            public int[] subMeshStart, subMeshIndexCount, subMeshTopology;
            public Matrix4x4[] bindPoses;

            public bool ValidFor(Mesh m) => m != null && mesh == m && vertices == m.vertexCount && rest != null && rest.Length == vertices * 8;
        }

        [SerializeField, HideInInspector]
        BakedData m_Baked;

        /// <summary>The baked compact data (null until baked).</summary>
        public BakedData Baked => m_Baked;

        /// <summary>Bakes the compact format of the SkinnedMeshRenderer's mesh (Edit Mode, or a readable mesh).</summary>
        public bool Bake()
        {
            var smr = GetComponent<SkinnedMeshRenderer>();
            var data = smr != null ? Bake(smr.sharedMesh, smr.bones.Length > 0) : null;
            if (data != null)
                m_Baked = data;
            return data != null;
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            if (!Application.isPlaying)
            {
                var smr = GetComponent<SkinnedMeshRenderer>();
                if (smr != null && (m_Baked == null || !m_Baked.ValidFor(smr.sharedMesh)))
                    Bake();
            }
        }
#endif

        static BakedData Bake(Mesh mesh, bool hasBones)
        {
            if (mesh == null)
                return null;
            try
            {
                return BakeUnchecked(mesh, hasBones);
            }
            catch (System.InvalidOperationException)
            {
                return null; // no Read/Write at run time: bake it in the Editor
            }
        }

        static BakedData BakeUnchecked(Mesh mesh, bool hasBones)
        {
            var d = new BakedData { mesh = mesh, vertices = mesh.vertexCount };
            int count = d.vertices;
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var tangents = new Vector4[count];
            var uvs = new Vector2[count];
            bool hasNormals, hasTangents, hasUV;
            using (var data = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                var md = data[0];
                using (var tmp3 = new NativeArray<Vector3>(count, Allocator.Temp))
                {
                    md.GetVertices(tmp3);
                    tmp3.CopyTo(positions);
                    hasNormals = md.HasVertexAttribute(VertexAttribute.Normal);
                    if (hasNormals)
                    {
                        md.GetNormals(tmp3);
                        tmp3.CopyTo(normals);
                    }
                }
                hasTangents = md.HasVertexAttribute(VertexAttribute.Tangent);
                if (hasTangents)
                    using (var tmp4 = new NativeArray<Vector4>(count, Allocator.Temp))
                    {
                        md.GetTangents(tmp4);
                        tmp4.CopyTo(tangents);
                    }
                hasUV = md.HasVertexAttribute(VertexAttribute.TexCoord0);
                if (hasUV)
                    using (var tmp2 = new NativeArray<Vector2>(count, Allocator.Temp))
                    {
                        md.GetUVs(0, tmp2);
                        tmp2.CopyTo(uvs);
                    }
                // indices of every submesh, one index buffer
                d.subMeshStart = new int[md.subMeshCount];
                d.subMeshIndexCount = new int[md.subMeshCount];
                d.subMeshTopology = new int[md.subMeshCount];
                var indices = new List<int>();
                for (int s = 0; s < md.subMeshCount; ++s)
                {
                    var sm = md.GetSubMesh(s);
                    using (var idx = new NativeArray<int>(sm.indexCount, Allocator.Temp))
                    {
                        md.GetIndices(idx, s, true);
                        d.subMeshStart[s] = indices.Count;
                        d.subMeshIndexCount[s] = sm.indexCount;
                        d.subMeshTopology[s] = (int)sm.topology;
                        indices.AddRange(idx);
                    }
                }
                d.indices = indices.ToArray();
            }
            // the 4 strongest influences per vertex (BoneWeight1 lists are sorted by weight)
            var weights = new BoneWeight[count];
            var perVertex = mesh.GetBonesPerVertex();
            var all = mesh.GetAllBoneWeights();
            d.hasSkin = hasBones && perVertex.Length == count;
            if (d.hasSkin)
            {
                int k = 0;
                for (int v = 0; v < count; ++v)
                {
                    int n = perVertex[v];
                    var w = new BoneWeight();
                    if (n > 0) { w.boneIndex0 = all[k].boneIndex; w.weight0 = all[k].weight; }
                    if (n > 1) { w.boneIndex1 = all[k + 1].boneIndex; w.weight1 = all[k + 1].weight; }
                    if (n > 2) { w.boneIndex2 = all[k + 2].boneIndex; w.weight2 = all[k + 2].weight; }
                    if (n > 3) { w.boneIndex3 = all[k + 3].boneIndex; w.weight3 = all[k + 3].weight; }
                    weights[v] = w;
                    k += n;
                }
                d.bindPoses = mesh.bindposes;
            }
            var b = mesh.bounds;
            d.boundsMin = b.min;
            d.boundsSize = Vector3.Max(b.size, Vector3.one * 1e-4f);

            var rest = new uint[count * 8];
            var inv = new Vector3(1f / d.boundsSize.x, 1f / d.boundsSize.y, 1f / d.boundsSize.z);
            for (int v = 0; v < count; ++v)
            {
                var q = Vector3.Scale(positions[v] - d.boundsMin, inv);
                var uv = hasUV ? uvs[v] : Vector2.zero;
                var n = OctEncode(hasNormals ? normals[v] : Vector3.up);
                var t4 = hasTangents ? tangents[v] : new Vector4(1f, 0f, 0f, 1f);
                var t = OctEncode(new Vector3(t4.x, t4.y, t4.z));
                uint ty = Snorm16(t.y) & ~1u | (t4.w < 0f ? 1u : 0u);
                var w = d.hasSkin ? weights[v] : new BoneWeight { weight0 = 1f };
                int o = v * 8;
                rest[o] = Unorm16(q.x) | Unorm16(q.y) << 16;
                rest[o + 1] = Unorm16(q.z) | (uint)Mathf.FloatToHalf(uv.x) << 16;
                rest[o + 2] = Mathf.FloatToHalf(uv.y) | Snorm16(n.x) << 16;
                rest[o + 3] = Snorm16(n.y) | Snorm16(t.x) << 16;
                rest[o + 4] = ty | Unorm8(w.weight0) << 16 | Unorm8(w.weight1) << 24;
                rest[o + 5] = Unorm8(w.weight2) | Unorm8(w.weight3) << 8 | (uint)w.boneIndex0 << 16;
                rest[o + 6] = (uint)w.boneIndex1 | (uint)w.boneIndex2 << 16;
                rest[o + 7] = (uint)w.boneIndex3;
            }
            d.rest = rest;

            // blend shapes: the vertices each one moves (its last frame), 16 bytes per vertex
            int shapes = mesh.blendShapeCount;
            d.shapeFirst = new int[shapes];
            d.shapeCount = new int[shapes];
            d.shapeFrameWeight = new float[shapes];
            var entries = new List<uint>();
            if (shapes > 0)
            {
                var dv = new Vector3[count];
                var dn = new Vector3[count];
                for (int s = 0; s < shapes; ++s)
                {
                    int frame = mesh.GetBlendShapeFrameCount(s) - 1;
                    d.shapeFrameWeight[s] = Mathf.Max(mesh.GetBlendShapeFrameWeight(s, frame), 1e-3f);
                    mesh.GetBlendShapeFrameVertices(s, frame, dv, dn, null);
                    d.shapeFirst[s] = entries.Count / 4;
                    for (int v = 0; v < count; ++v)
                    {
                        if (dv[v].sqrMagnitude < 1e-12f && dn[v].sqrMagnitude < 1e-10f)
                            continue;
                        entries.Add((uint)v);
                        entries.Add(Mathf.FloatToHalf(dv[v].x) | (uint)Mathf.FloatToHalf(dv[v].y) << 16);
                        entries.Add(Mathf.FloatToHalf(dv[v].z) | (uint)Mathf.FloatToHalf(dn[v].x) << 16);
                        entries.Add(Mathf.FloatToHalf(dn[v].y) | (uint)Mathf.FloatToHalf(dn[v].z) << 16);
                    }
                    d.shapeCount[s] = entries.Count / 4 - d.shapeFirst[s];
                }
            }
            d.shapeEntries = entries.ToArray();
            return d;
        }

        // the GPU side of the baked data and the draw mesh (the source's indices and submeshes over a vertex buffer the
        // compute shader writes)
        bool Build()
        {
            Release();
            var mesh = m_Source.sharedMesh;
            if (mesh == null || !Supported())
                return false;
            var d = m_Baked != null && m_Baked.ValidFor(mesh) ? m_Baked : Bake(mesh, m_Source.bones.Length > 0);
            if (d == null)
            {
                if (s_WarnedUnbaked.Add(mesh))
                    Debug.LogWarning($"PURR Skinned Mesh on {name}: '{mesh.name}' is not baked and has no Read/Write - add the component in Edit Mode (it bakes then) or enable Read/Write.", this);
                return false;
            }
            m_Baked = d;
            m_SourceMesh = mesh;
            m_Vertices = d.vertices;
            m_BoundsMin = d.boundsMin;
            m_BoundsSize = d.boundsSize;
            m_Rest = new GraphicsBuffer(GraphicsBuffer.Target.Raw, d.rest.Length, 4) { name = "PURR skinning rest" };
            m_Rest.SetData(d.rest);

            // bones (a rigid mesh without bones: one bone, its transform)
            bool skin = d.hasSkin && m_Source.bones.Length > 0;
            m_BoneTransforms = skin ? m_Source.bones : new[] { transform };
            m_BindPoses = skin ? d.bindPoses : new[] { Matrix4x4.identity };
            for (int i = 0; i < m_BoneTransforms.Length; ++i)
                if (m_BoneTransforms[i] == null)
                    m_BoneTransforms[i] = transform; // a missing bone: the object's transform
            s_BonesDirty = true;

            int shapes = d.shapeCount.Length;
            m_ShapeFirst = d.shapeFirst;
            m_ShapeCount = d.shapeCount;
            m_ShapeFrameWeight = d.shapeFrameWeight;
            int entryCount = Mathf.Max(1, d.shapeEntries.Length / 4);
            m_Shapes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, entryCount, 16) { name = "PURR skinning blend shapes" };
            if (d.shapeEntries.Length > 0)
                m_Shapes.SetData(d.shapeEntries);
            m_ActiveData = new Vector4[Mathf.Max(1, shapes)];
            m_Active = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_ActiveData.Length, 16) { name = "PURR skinning active shapes" };
            m_Accum = new GraphicsBuffer(GraphicsBuffer.Target.Structured, shapes > 0 ? m_Vertices * 3 : 3, 4) { name = "PURR skinning shape deltas" };
            m_Accum.SetData(new int[shapes > 0 ? m_Vertices * 3 : 3]);
            // the draw mesh: the source's topology over a dynamic vertex stream the compute shader writes and a static one
            // with the uv (the rest vertices' halves)
            m_Output = new Mesh { name = mesh.name + " (PURR skinned)", hideFlags = HideFlags.HideAndDontSave };
            m_Output.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            m_Output.SetVertexBufferParams(m_Vertices,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm16, 4, 0),
                new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.SNorm16, 4, 0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2, 1),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord5, VertexAttributeFormat.Float16, 4, 0));
            var uv = new uint[m_Vertices];
            for (int v = 0; v < m_Vertices; ++v)
                uv[v] = (d.rest[v * 8 + 1] >> 16) | (d.rest[v * 8 + 2] << 16);
            m_Output.SetVertexBufferData(uv, 0, 0, m_Vertices, 1, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            m_Output.SetIndexBufferParams(d.indices.Length, IndexFormat.UInt32);
            m_Output.SetIndexBufferData(d.indices, 0, 0, d.indices.Length, MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds);
            m_Output.subMeshCount = d.subMeshStart.Length;
            for (int s = 0; s < d.subMeshStart.Length; ++s)
                m_Output.SetSubMesh(s, new SubMeshDescriptor(d.subMeshStart[s], d.subMeshIndexCount[s], (MeshTopology)d.subMeshTopology[s]),
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            m_Output.bounds = m_Source.bounds;
            m_OutputBuffer = m_Output.GetVertexBuffer(0);

            // the draw object: world space (identity), the source renderer's settings; material copies with precomputed velocity
            m_Draw = new GameObject(name + " (PURR skinned)") { hideFlags = HideFlags.HideAndDontSave, layer = gameObject.layer };
            m_Draw.AddComponent<MeshFilter>().sharedMesh = m_Output;
            m_Renderer = m_Draw.AddComponent<MeshRenderer>();
            var src = m_Source.sharedMaterials;
            m_Materials = new Material[src.Length];
            for (int i = 0; i < src.Length; ++i)
            {
                if (src[i] == null)
                    continue;
                var m = new Material(src[i]) { name = src[i].name + " (PURR skinned)", hideFlags = HideFlags.HideAndDontSave };
                if (motionVectors && m.HasProperty("_AddPrecomputedVelocity"))
                {
                    m.SetFloat("_AddPrecomputedVelocity", 1f);
                    m.EnableKeyword("_ADD_PRECOMPUTED_VELOCITY");
                    // the draw object itself never moves (world space vertices): the pass has to be on for its velocity
                    m.SetShaderPassEnabled("MotionVectors", true);
                }
                m_Materials[i] = m;
            }
            m_Renderer.sharedMaterials = m_Materials;
            m_Renderer.shadowCastingMode = m_Source.shadowCastingMode;
            m_Renderer.receiveShadows = m_Source.receiveShadows;
            m_Renderer.renderingLayerMask = m_Source.renderingLayerMask;
            m_Renderer.lightProbeUsage = m_Source.lightProbeUsage;
            m_Renderer.reflectionProbeUsage = m_Source.reflectionProbeUsage;
            m_Renderer.probeAnchor = m_Source.probeAnchor != null ? m_Source.probeAnchor : (m_Source.rootBone != null ? m_Source.rootBone : transform);
            m_Renderer.motionVectorGenerationMode = motionVectors ? MotionVectorGenerationMode.Object : MotionVectorGenerationMode.Camera;
            m_Renderer.rayTracingMode = UnityEngine.Experimental.Rendering.RayTracingMode.DynamicGeometry;
            m_Valid = true;
            m_ResetMotion = true;
            return true;
        }

        // the bone list of all built instances (their offsets into it) for the job
        static void RebuildBones()
        {
            s_BonesDirty = false;
            if (s_BoneAccess.isCreated)
                s_BoneAccess.Dispose();
            if (s_BindPoses.IsCreated)
                s_BindPoses.Dispose();
            if (s_Rows.IsCreated)
                s_Rows.Dispose();
            int total = 0;
            foreach (var s in s_Active)
                if (s.m_Valid)
                    total += s.m_BoneTransforms.Length;
            var transforms = new Transform[total];
            s_BindPoses = new NativeArray<float4x4>(Mathf.Max(total, 1), Allocator.Persistent);
            s_Rows = new NativeArray<float4>(Mathf.Max(total, 1) * 3, Allocator.Persistent);
            int offset = 0;
            foreach (var s in s_Active)
            {
                if (!s.m_Valid)
                    continue;
                s.m_BoneOffset = offset;
                for (int i = 0; i < s.m_BoneTransforms.Length; ++i)
                {
                    transforms[offset + i] = s.m_BoneTransforms[i];
                    s_BindPoses[offset + i] = s.m_BindPoses[Mathf.Min(i, s.m_BindPoses.Length - 1)];
                }
                offset += s.m_BoneTransforms.Length;
            }
            s_BoneAccess = new TransformAccessArray(transforms);
            if (s_BoneBuffer == null || s_BoneBuffer.count < s_Rows.Length)
            {
                s_BoneBuffer?.Release();
                s_PrevBoneBuffer?.Release();
                s_BoneBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(s_Rows.Length), 16) { name = "PURR skinning bones" };
                s_PrevBoneBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, s_BoneBuffer.count, 16) { name = "PURR skinning bones" };
            }
            s_PrevBonesValid = false; // the offsets moved: no motion this frame
        }

        // once per frame before the cameras: every instance's bones by one job into one buffer, one command buffer skins all
        static void DispatchAll(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (s_DispatchFrame == Time.frameCount || !Application.isPlaying)
                return;
            s_DispatchFrame = Time.frameCount;
            bool any = false;
            foreach (var s in s_Active)
                any |= s.m_Valid && s.m_SkinThisFrame;
            if (!any)
                return;
            if (s_BonesDirty || !s_BoneAccess.isCreated)
                RebuildBones();
            if (s_BoneAccess.length == 0 || debugSkipDispatch)
                return;
            new BoneJob { bindPoses = s_BindPoses, rows = s_Rows }.Schedule(s_BoneAccess).Complete();
            (s_BoneBuffer, s_PrevBoneBuffer) = (s_PrevBoneBuffer, s_BoneBuffer); // last frame's rows stay for the motion
            s_BoneBuffer.SetData(s_Rows, 0, 0, s_BoneAccess.length * 3);
            bool prevValid = s_PrevBonesValid;
            s_PrevBonesValid = true;

            var cmd = CommandBufferPool.Get();
            int skinned = 0, vertices = 0;
            using (new ProfilingScope(cmd, s_Sampler))
            {
                foreach (var s in s_Active)
                {
                    if (!s.m_Valid || !s.m_SkinThisFrame)
                        continue;
                    s.Record(cmd, prevValid);
                    s.m_SkinThisFrame = false;
                    skinned++;
                    vertices += s.m_Vertices;
                }
            }
            // into the context before its cameras (the profiler sees its GPU time)
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
            SkinnedThisFrame = skinned;
            VerticesThisFrame = vertices;
        }

        void LateUpdate()
        {
            bool on = PurrRenderFeatures.Current.skinning && m_Source != null;
            if (!on)
            {
                if (m_Valid)
                    Release();
                return;
            }
            if (!m_Valid || m_SourceMesh != m_Source.sharedMesh)
            {
                if (!Build())
                {
                    if (m_Source != null)
                        m_Source.forceRenderingOff = false;
                    return;
                }
            }
            m_Source.forceRenderingOff = true;
            m_Draw.SetActive(m_Source.enabled && m_Source.gameObject.activeInHierarchy);
            var bounds = m_Source.bounds;
            m_Output.bounds = bounds;
            // skip when nothing saw it last frame (the renderer's visibility includes shadow views)
            if (!updateWhenOffscreen && !m_Renderer.isVisible && !m_ResetMotion)
            {
                m_ResetMotion = true; // no motion across the frames it was not skinned
                return;
            }
            Prepare(); // skinned with the others before the cameras render (DispatchAll)
            PurrShadowCache.NotifyCastersChanged(bounds); // lamps' cached shadow maps see it move
        }

        // the blend shapes with a weight this frame (the job does the bones)
        void Prepare()
        {
            int active = 0, entries = 0;
            for (int s = 0; s < m_ShapeCount.Length; ++s)
            {
                float w = m_Source.GetBlendShapeWeight(s);
                if (Mathf.Abs(w) < 1e-3f || m_ShapeCount[s] == 0)
                    continue;
                m_ActiveData[active++] = new Vector4(
                    System.BitConverter.Int32BitsToSingle(m_ShapeFirst[s]), System.BitConverter.Int32BitsToSingle(m_ShapeCount[s]),
                    w / m_ShapeFrameWeight[s], System.BitConverter.Int32BitsToSingle(entries));
                entries += m_ShapeCount[s];
            }
            if (active > 0)
                m_Active.SetData(m_ActiveData, 0, 0, active);
            m_ActiveShapes = active;
            m_ActiveEntries = entries;
            m_SkinThisFrame = true;
        }

        void Record(CommandBuffer cmd, bool prevBonesValid)
        {
            var cs = s_Shader;
            int active = m_ActiveShapes, entries = m_ActiveEntries;
            uint flags = (active > 0 ? 1u : 0u) | (m_ResetMotion || !prevBonesValid ? 2u : 0u) | (motionVectors ? 0u : 4u) | (debugEmptyKernel ? 8u : 0u);
            cmd.SetComputeIntParams(cs, Ids.Params, m_Vertices, active, entries, (int)flags);
            cmd.SetComputeIntParam(cs, Ids.BoneOffset, m_BoneOffset);
            cmd.SetComputeVectorParam(cs, Ids.BoundsMin, m_BoundsMin);
            cmd.SetComputeVectorParam(cs, Ids.BoundsSize, m_BoundsSize);
            if (active > 0)
            {
                cmd.SetComputeBufferParam(cs, s_KBlend, Ids.Shapes, m_Shapes);
                cmd.SetComputeBufferParam(cs, s_KBlend, Ids.Active, m_Active);
                cmd.SetComputeBufferParam(cs, s_KBlend, Ids.Accum, m_Accum);
                cmd.DispatchCompute(cs, s_KBlend, (entries + 63) / 64, 1, 1);
            }
            cmd.SetComputeBufferParam(cs, s_KSkin, Ids.Rest, m_Rest);
            cmd.SetComputeBufferParam(cs, s_KSkin, Ids.Bones, s_BoneBuffer);
            cmd.SetComputeBufferParam(cs, s_KSkin, Ids.Accum, m_Accum);
            cmd.SetComputeBufferParam(cs, s_KSkin, Ids.Out, m_OutputBuffer);
            cmd.SetComputeBufferParam(cs, s_KSkin, Ids.PrevBones, s_PrevBoneBuffer);
            cmd.DispatchCompute(cs, s_KSkin, (m_Vertices + 63) / 64, 1, 1);
            m_ResetMotion = false;
        }
    }
}

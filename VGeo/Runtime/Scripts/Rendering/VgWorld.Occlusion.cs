using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
#if VGEO_HDRP
using UnityEngine.Rendering.HighDefinition;
#endif

namespace VGeo
{
    /// <summary>Per-camera HZB of the last frame's complete opaque depth (M4).</summary>
    sealed class OcclusionHistory
    {
        public GraphicsBuffer hzb;
        public int width0, height0, levels;   // HZB level-0 size (power of two) and level count
        public int screenWidth, screenHeight; // pixels of the depth it was built from
        public Matrix4x4 viewProj;            // world -> clip of that frame (unjittered)
        public bool valid;
        // occlusionAutoThrottle: the camera's frames (cullings), counted here because edit-mode renders share a frame count
        public int tick, builtTick;
        public int idle;                      // measured frames in a row whose phase 1 hid next to nothing
        public int probeTick;                 // idle: the tick occlusion is tried again
    }

    // M4: two-phase HZB occlusion culling for visibility-buffer cameras.
    //
    //   frame N culling (phase 1)   test vs camera history HZB (frame N-1), defer occluded items
    //   visibility pass             depth of the frame's occluders and the phase-1 raster
    //                               → VG.CullPhase2: VG.BuildHZB (that depth, scratch buffer), deferred items vs
    //                               it → phase-2 raster + phase-2 expansion (nothing deferred: empty dispatches)
    //   after the opaque depth      VG.BuildHZB of the full opaque depth → camera history
    //
    // Deferred lists live per camera region (like the visible records) because every camera is
    // culled before any of them renders.
    //
    // Expanded bins (URP, occlusionExpanded): every material the visibility buffer does not draw is written to the
    // arena at culling time and drawn by the pipeline's own passes, after the visibility pass. Phase 2 expands what it
    // recovers of them into draw args of its own view slot (SubView.phase2Slot1), which a second set of indirect draws
    // reads, and the visibility pass draws the depth of the phase-1 expansion first: near walls are large-triangle
    // clusters of the hybrid direct raster, without them phase 2 brought back all they hide.
    //
    // Views that hide too little to pay for it (occlusionAutoThrottle, occlusionMinHiddenClusters) skip all of it but a try
    // every k_OcclusionProbeInterval frames: the culling statistics of the camera's last measured frames decide.
    public sealed unsafe partial class VgWorld
    {
        /// <summary>GPU/CPU sampler around every HZB build ("VG.BuildHZB").</summary>
        public static readonly CustomSampler HzbSampler = CustomSampler.Create("VG.BuildHZB", true);
        /// <summary>GPU/CPU sampler around the phase-2 re-test of deferred work ("VG.CullPhase2").</summary>
        public static readonly CustomSampler Phase2Sampler = CustomSampler.Create("VG.CullPhase2", true);

        const int k_PhaseStateStride = 16;
        const int k_DispatchDeferredNodesOffset = 24 * 4;
        const int k_DispatchDeferredClustersOffset = 28 * 4;
        // phase 2's indirect dispatches: byte offsets inside the view slot of m_RasterArgs (VgCull.compute R_*)
        const int k_Phase2Gate = 24 * 4;
        const int k_Phase2Instances = 28 * 4;
        const int k_Phase2HzbDepth = 32 * 4;
        const int k_Phase2HzbDown = 36 * 4;
        const int k_Phase2HzbDownCount = 3;
        const int k_Phase2ExpandGate = 48 * 4;
        const int k_Phase2ExpandBins = 52 * 4;

        const int k_OcclusionIdleFrames = 8;     // measured frames without gain before a camera's occlusion idles
        const int k_OcclusionProbeInterval = 16; // cullings between two tries while it idles

        ComputeShader m_HzbCs;
        int k_HzbFromDepth, k_HzbDownsample;
        GraphicsBuffer m_PhaseState, m_OccInstances, m_OccNodes, m_OccClusters, m_HzbDummy;
        int m_OccCapacity;
        readonly OcclusionHistory m_Scratch = new OcclusionHistory();
        readonly Dictionary<Camera, OcclusionHistory> m_History = new Dictionary<Camera, OcclusionHistory>();
        GraphicsBuffer m_BoundHzb;

        static class OccIds
        {
            public static readonly int Depth = Shader.PropertyToID("_VgDepth");
            public static readonly int HzbOut = Shader.PropertyToID("VG_HzbOut");
            public static readonly int HzbSize = Shader.PropertyToID("_HzbSize");
            public static readonly int HzbLevel = Shader.PropertyToID("_HzbLevel");
            public static readonly int HzbParams = Shader.PropertyToID("_HzbParams");
        }

        static int PhaseStateBase(int region) => region * k_PhaseStateStride;

        void InitOcclusion()
        {
            m_OccCapacity = Mathf.Max(1024, m_Settings.occlusionListCapacity);
            int regions = m_VisRegionCount;
            m_PhaseState = new GraphicsBuffer(GraphicsBuffer.Target.Structured, (1 + regions) * k_PhaseStateStride, 4);
            m_PhaseState.SetData(new uint[(1 + regions) * k_PhaseStateStride]);
            m_OccInstances = new GraphicsBuffer(GraphicsBuffer.Target.Structured, regions * m_OccCapacity, 4);
            m_OccNodes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, regions * m_OccCapacity, 8);
            m_OccClusters = new GraphicsBuffer(GraphicsBuffer.Target.Structured, regions * m_OccCapacity, 16);
            m_HzbDummy = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            m_BoundHzb = m_HzbDummy;
            m_HzbCs = Resources.Load<ComputeShader>("VGeo/VgHzb");
            if (!HasKernels(m_HzbCs, "FromDepth", "Downsample"))
                m_HzbCs = null; // occlusion culling disabled
            if (m_HzbCs != null)
            {
                k_HzbFromDepth = m_HzbCs.FindKernel("FromDepth");
                k_HzbDownsample = m_HzbCs.FindKernel("Downsample");
            }
        }

        void DisposeOcclusion()
        {
            foreach (var b in new[] { m_PhaseState, m_OccInstances, m_OccNodes, m_OccClusters, m_HzbDummy, m_Scratch.hzb })
                b?.Dispose();
            m_PhaseState = m_OccInstances = m_OccNodes = m_OccClusters = m_HzbDummy = m_Scratch.hzb = null;
            foreach (var h in m_History.Values)
                h.hzb?.Dispose();
            m_History.Clear();
        }

        // ---------------------------------------------------------------------------------------
        // Eligibility: phase 1 may only defer what phase 2 can draw. Clusters: their bin (VG_BIN_OCCLUDABLE). Instances and
        // BVH nodes, which hold clusters of any of the instance's bins: all of them.

        bool AllBinsOccludable(int binBase, int slots)
        {
            for (int s = 0; s < slots; ++s)
            {
                int bin = (int)m_InstanceBins[binBase + s];
                if (bin < 0)
                    continue; // an undrawn submesh (beyond the renderer's materials)
                if (bin >= m_BinFlags.Count || (m_BinFlags[bin] & BinFlagOccludable) == 0)
                    return false;
            }
            return true;
        }

        // Resolve bins: phase 2 rasterises them (not the M11 programmable ones, drawn from the culling-time lists only).
        // Expanded bins: phase 2 expands them (occlusionExpanded, URP: HDRP's depth prepass is drawn before phase 2) unless
        // their material can show what lies behind the depth or draw outside the cluster's bounds (HiddenByDepth).
        bool BinOccludable(bool depthTested, uint flags)
        {
            if ((flags & BinFlagProgrammable) != 0)
                return false;
            if ((flags & BinFlagResolve) != 0)
                return true;
#if VGEO_URP
            return m_Settings.occlusionExpanded && UrpActive && (flags & BinFlagVertexAnimated) == 0 && depthTested;
#else
            return false;
#endif
        }

        static readonly string[] s_ZTestProperties = { "_ZTest", "_ZTestTransparent", "_ZTestMode" };
        static readonly HashSet<string> s_DepthTestedShaders = new HashSet<string>
        {
            "PURR/Lit", "Universal Render Pipeline/Lit", "Universal Render Pipeline/Complex Lit",
            "Universal Render Pipeline/Simple Lit", "Universal Render Pipeline/Baked Lit", "Universal Render Pipeline/Unlit",
        };

        // True when the material draws nothing but the mesh's own surface and leaves no pixel behind the opaque depth. The
        // depth test and the vertex stage of a Shader Graph or custom shader cannot be read from a material: only the shaders
        // above are known, any other says so by the tag "VGeoOccludable" = "True" (sub-shader tag or
        // Material.SetOverrideTag). "False" exempts a material of the known shaders.
        static bool HiddenByDepth(Material m)
        {
            if (m == null || m.shader == null)
                return false;
            string tag = m.GetTag("VGeoOccludable", false, "");
            if (string.Equals(tag, "False", System.StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.Equals(tag, "True", System.StringComparison.OrdinalIgnoreCase) && !s_DepthTestedShaders.Contains(m.shader.name))
                return false;
            if (m.IsKeywordEnabled("_VERTEX_DISPLACEMENT") || m.IsKeywordEnabled("_TESSELLATION_DISPLACEMENT") || m.IsKeywordEnabled("_TESSELLATION_PHONG"))
                return false;
            // PURR/Lit: a distortion that ignores the depth
            if (m.HasProperty("_DistortionEnable") && m.GetFloat("_DistortionEnable") > 0.5f && m.HasProperty("_DistortionDepthTest") && m.GetFloat("_DistortionDepthTest") < 0.5f)
                return false;
            foreach (var name in s_ZTestProperties)
                if (m.HasProperty(name))
                {
                    var test = (CompareFunction)Mathf.RoundToInt(m.GetFloat(name));
                    if (test != CompareFunction.LessEqual && test != CompareFunction.Equal)
                        return false; // (Less: fails against its own depth, drawn ahead as an occluder)
                }
            return true;
        }

        void RefreshOccludableFlags()
        {
            for (int i = 0; i < m_InstanceHighWater; ++i)
            {
                int slots = m_InstanceMaterialCount[i];
                if (slots == 0)
                    continue;
                ref var inst = ref m_Instances[i];
                uint flags = AllBinsOccludable((int)inst.materialBase, slots) ? inst.flags | VgInstanceGpu.FlagOccludable : inst.flags & ~VgInstanceGpu.FlagOccludable;
                if (flags != inst.flags)
                {
                    inst.flags = flags;
                    MarkDirty(i);
                }
            }
        }

        // ---------------------------------------------------------------------------------------
        // Culling-time configuration

        void ConfigureOcclusion(ref SubView sv)
        {
            sv.occlusion = m_Settings.occlusionCulling && sv.visRegion > 0 && m_HzbCs != null && sv.camera != null;
            sv.occHistory = null;
            sv.occPhase1 = false;
            sv.occBuildHistory = sv.occlusion;
            if (!sv.occlusion || !m_History.TryGetValue(sv.camera, out var history) || !history.valid)
                return;
            history.tick++;
            if (m_Settings.occlusionAutoThrottle && !m_Settings.freezeCulling && history.idle >= k_OcclusionIdleFrames && history.tick < history.probeTick)
            {
                sv.occBuildHistory = false;
                return;
            }
            // not built for a while (idle, frozen, the camera could not run the passes): this frame only builds it. A try of an
            // idle camera is that frame and the ones that use the history until they are measured
            if (history.tick - history.builtTick > 2)
                return;
            sv.occHistory = history;
            sv.occPhase1 = true;
        }

        // the cameras whose phase 1 the frame's statistics measure (OnEndContextRendering), null = none
        (int slot, OcclusionHistory history)[] MeasuredOcclusion()
        {
            int count = 0;
            foreach (var entry in m_VisCameras.Values)
                if (entry.view.occPhase1 && !entry.view.frozen)
                    count++;
            if (count == 0)
                return null;
            var result = new (int, OcclusionHistory)[count];
            foreach (var entry in m_VisCameras.Values)
                if (entry.view.occPhase1 && !entry.view.frozen)
                {
                    var history = entry.view.occHistory;
                    history.probeTick = history.tick + k_OcclusionProbeInterval;
                    result[--count] = (entry.slot, history);
                }
            return result;
        }

        // clusters phase 1 hid: the deferred ones and an estimate for the deferred instances and BVH nodes (CountHidden),
        // less what phase 2 brought back
        static long HiddenClusters(NativeArray<uint> stats, int o)
        {
            return stats[o + 15] != 0 ? 0 : System.Math.Max(0L, (long)stats[o + 9] + stats[o + 14] - stats[o + 10]);
        }

        // Worth the two HZB builds and the occluder depth? A camera that culls goes on down to half the threshold.
        void MeasureOcclusion(OcclusionHistory history, NativeArray<uint> stats, int o)
        {
            long wanted = Mathf.Max(1, m_Settings.occlusionMinHiddenClusters);
            if (HiddenClusters(stats, o) >= (history.idle < k_OcclusionIdleFrames ? (wanted + 1) / 2 : wanted))
                history.idle = 0;
            else if (history.idle < k_OcclusionIdleFrames)
                history.idle++;
        }

        void SetOcclusionConstants(CommandBuffer cmd, in SubView v, int phase, OcclusionHistory hzb)
        {
            int region = Mathf.Max(0, v.visRegion);
            int listBase = Mathf.Max(0, region - 1) * m_OccCapacity;
            if (phase == 0 || hzb == null || hzb.hzb == null)
            {
                cmd.SetComputeIntParams(m_Cull, Ids.OccConfig, 0, PhaseStateBase(region), listBase, m_OccCapacity);
                cmd.SetComputeIntParams(m_Cull, Ids.OccHzb, 1, 1, 1, SystemInfo.usesReversedZBuffer ? 1 : 0);
                m_BoundHzb = m_HzbDummy;
                return;
            }
            cmd.SetComputeIntParams(m_Cull, Ids.OccConfig, phase, PhaseStateBase(region), listBase, m_OccCapacity);
            cmd.SetComputeIntParams(m_Cull, Ids.OccHzb, hzb.width0, hzb.height0, hzb.levels, SystemInfo.usesReversedZBuffer ? 1 : 0);
            cmd.SetComputeMatrixParam(m_Cull, Ids.OccViewProj, hzb.viewProj);
            cmd.SetComputeVectorParam(m_Cull, Ids.OccScreen, new Vector4(hzb.screenWidth, hzb.screenHeight, 0, 0));
            m_BoundHzb = hzb.hzb;
        }

        void BindOcclusion(CommandBuffer cmd, int kernel)
        {
            cmd.SetComputeBufferParam(m_Cull, kernel, Ids.Hzb, m_BoundHzb ?? m_HzbDummy);
            cmd.SetComputeBufferParam(m_Cull, kernel, Ids.PhaseState, m_PhaseState);
            cmd.SetComputeBufferParam(m_Cull, kernel, Ids.OccludedInstances, m_OccInstances);
            cmd.SetComputeBufferParam(m_Cull, kernel, Ids.OccludedNodes, m_OccNodes);
            cmd.SetComputeBufferParam(m_Cull, kernel, Ids.OccludedClusters, m_OccClusters);
        }

        /// <summary>World → clip matrix HDRP rasterises with (render-to-texture flip, no TAA jitter).</summary>
        static Matrix4x4 CameraViewProj(Camera camera)
        {
            return GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix;
        }

        // ---------------------------------------------------------------------------------------
        // HZB

        static void EnsureHzb(OcclusionHistory h, int screenWidth, int screenHeight)
        {
            int w0 = Mathf.NextPowerOfTwo(Mathf.Max(1, (screenWidth + 1) / 2));
            int h0 = Mathf.NextPowerOfTwo(Mathf.Max(1, (screenHeight + 1) / 2));
            int levels = 1;
            int total = 0;
            for (int w = w0, hh = h0; ; ++levels)
            {
                total += w * hh;
                if (w == 1 && hh == 1)
                    break;
                w = Mathf.Max(1, w / 2);
                hh = Mathf.Max(1, hh / 2);
            }
            if (h.hzb == null || h.hzb.count < total)
            {
                h.hzb?.Dispose();
                h.hzb = new GraphicsBuffer(GraphicsBuffer.Target.Structured, total, 4);
            }
            h.width0 = w0;
            h.height0 = h0;
            h.levels = levels;
            h.screenWidth = screenWidth;
            h.screenHeight = screenHeight;
        }

        // indirectArgs >= 0: byte offset of the view slot in m_RasterArgs whose BeginPhase2 wrote the group counts
        void BuildHzb(CommandBuffer cmd, RenderTargetIdentifier depth, OcclusionHistory h, int indirectArgs = -1)
        {
            cmd.BeginSample(HzbSampler);
            bool reversed = SystemInfo.usesReversedZBuffer;
            cmd.SetComputeVectorParam(m_HzbCs, OccIds.HzbParams, new Vector4(reversed ? 0f : 1f, reversed ? 1f : 0f, 0, 0));
            cmd.SetComputeIntParams(m_HzbCs, OccIds.HzbSize, h.width0, h.height0, h.screenWidth, h.screenHeight);
            cmd.SetComputeTextureParam(m_HzbCs, k_HzbFromDepth, OccIds.Depth, depth, 0, RenderTextureSubElement.Depth);
            cmd.SetComputeBufferParam(m_HzbCs, k_HzbFromDepth, OccIds.HzbOut, h.hzb);
            cmd.SetComputeIntParams(m_HzbCs, OccIds.HzbLevel, 0, h.levels, 0, 0);
            if (indirectArgs >= 0)
                cmd.DispatchCompute(m_HzbCs, k_HzbFromDepth, m_RasterArgs, (uint)(indirectArgs + k_Phase2HzbDepth));
            else
                cmd.DispatchCompute(m_HzbCs, k_HzbFromDepth, (h.width0 + 15) / 16, (h.height0 + 15) / 16, 1);

            // each dispatch writes the next 4 levels (16x16 groups, groupshared reduction)
            cmd.SetComputeBufferParam(m_HzbCs, k_HzbDownsample, OccIds.HzbOut, h.hzb);
            for (int level = 4, pass = 0; level + 1 < h.levels && pass < k_Phase2HzbDownCount; level += 4, ++pass)
            {
                int srcW = Mathf.Max(1, h.width0 >> level), srcH = Mathf.Max(1, h.height0 >> level);
                cmd.SetComputeIntParams(m_HzbCs, OccIds.HzbLevel, level, h.levels, 0, 0);
                if (indirectArgs >= 0)
                    cmd.DispatchCompute(m_HzbCs, k_HzbDownsample, m_RasterArgs, (uint)(indirectArgs + k_Phase2HzbDown + 16 * pass));
                else
                    cmd.DispatchCompute(m_HzbCs, k_HzbDownsample, (srcW + 15) / 16, (srcH + 15) / 16, 1);
            }
            cmd.EndSample(HzbSampler);
        }

        // ---------------------------------------------------------------------------------------
        // Phase 2 (inside the visibility pass, after the phase-1 raster; `depth` holds the frame's occluders so far)

        void RecordPhase2(CommandBuffer cmd, RenderTargetIdentifier depth, in SubView v, int slot, int width, int height)
        {
            EnsureHzb(m_Scratch, width, height);
            m_Scratch.viewProj = CameraViewProj(v.camera);
            m_Scratch.valid = true;

            cmd.BeginSample(Phase2Sampler);
            SetViewConstants(cmd, v, slot, 0);
            SetOcclusionConstants(cmd, v, 2, m_Scratch);
            foreach (int k in m_Phase2Kernels ??= new[] { k_BeginPhase2, k_CullDeferredInstances, k_SeedDeferredNodes, k_PrepareNodes, k_TraverseNodes, k_PrepareClusters, k_CullClusters, k_CullDeferredClusters, k_FinishPhase2 })
                BindAll(cmd, k);
            // BeginPhase2 writes the group counts of all that follows (nothing deferred: none)
            int args = slot * k_RasterArgsStride * 4;
            cmd.DispatchCompute(m_Cull, k_BeginPhase2, 1, 1, 1);
            BuildHzb(cmd, depth, m_Scratch, args);
            cmd.DispatchCompute(m_Cull, k_CullDeferredInstances, m_RasterArgs, (uint)(args + k_Phase2Instances));
            cmd.DispatchCompute(m_Cull, k_SeedDeferredNodes, m_Counters, k_DispatchDeferredNodesOffset);
            DispatchTraversal(cmd, slot, 0, args + k_Phase2Gate);
            cmd.DispatchCompute(m_Cull, k_PrepareClusters, m_RasterArgs, (uint)(args + k_Phase2Gate));
            cmd.DispatchCompute(m_Cull, k_CullClusters, m_Counters, k_DispatchClustersOffset);
            cmd.DispatchCompute(m_Cull, k_CullDeferredClusters, m_Counters, k_DispatchDeferredClustersOffset);
            cmd.DispatchCompute(m_Cull, k_FinishPhase2, 1, 1, 1);
            if (v.phase2Slot1 > 0)
            {
                // the recovered clusters of expanded bins, with the draw args (and statistics) of the phase-2 slot
                int expandSlot = v.phase2Slot1 - 1;
                foreach (int k in m_Phase2ExpandKernels ??= new[] { k_AllocateBins, k_PrepareExpand, k_Expand, k_FinishExpand })
                    BindAll(cmd, k);
                cmd.SetComputeIntParams(m_Cull, Ids.Counts, m_InstanceHighWater, m_BinCapacity, expandSlot * m_BinCapacity, m_NodeQueue0.count);
                cmd.SetComputeIntParams(m_Cull, Ids.Iteration, 0, expandSlot, 0, DebugExpandMode);
                cmd.DispatchCompute(m_Cull, k_AllocateBins, m_RasterArgs, (uint)(args + k_Phase2ExpandGate));
                cmd.DispatchCompute(m_Cull, k_PrepareExpand, m_RasterArgs, (uint)(args + k_Phase2ExpandGate));
                cmd.DispatchCompute(m_Cull, k_Expand, m_Counters, k_DispatchExpandOffset);
                cmd.DispatchCompute(m_Cull, k_FinishExpand, m_RasterArgs, (uint)(args + k_Phase2ExpandBins));
            }
            cmd.EndSample(Phase2Sampler);
        }

        int[] m_Phase2Kernels, m_Phase2ExpandKernels;

#if VGEO_HDRP
        /// <summary>PHRR's after-depth pass: next frame's phase-1 HZB.</summary>
        internal void RenderOcclusionHistory(in PhrrVirtualGeometry.Context ctx)
        {
            var camera = ctx.hdCamera.camera;
            if (!m_VisCameras.TryGetValue(camera, out var entry) || !entry.view.occBuildHistory || entry.view.frozen)
                return;
            if (!m_History.TryGetValue(camera, out var history))
                m_History[camera] = history = new OcclusionHistory();
            EnsureHzb(history, ctx.hdCamera.actualWidth, ctx.hdCamera.actualHeight);
            history.viewProj = CameraViewProj(camera);
            BuildHzb(ctx.cmd, ctx.cameraDepthBuffer, history);
            history.valid = true;
            history.builtTick = history.tick;
        }
#endif

        /// <summary>
        /// Debug/tests: synchronous readback of the occlusion counters of the camera's last frame:
        /// (deferred instances + nodes + clusters in phase 1, clusters made visible again in phase 2).
        /// Returns (-1, -1) when the camera did not use two-phase occlusion.
        /// </summary>
        public (int deferred, int recovered) DebugReadOcclusion(Camera camera)
        {
            if (camera == null || !m_VisCameras.TryGetValue(camera, out var entry) || !entry.view.occlusion)
                return (-1, -1);
            var data = new uint[k_PhaseStateStride];
            m_PhaseState.GetData(data, 0, PhaseStateBase(entry.view.visRegion), k_PhaseStateStride);
            if (!entry.view.occPhase1)
                return (0, 0);
            // P_PHASE2_LIST (7..9), P_PHASE2_EXPANDED (11): the entries phase 2 added to the raster and expansion lists
            return ((int)(data[0] + data[1] + data[2]), (int)(data[7] + data[8] + data[9] + data[11]));
        }

        void PruneOcclusionHistory()
        {
            m_DeadCameras.Clear();
            foreach (var cam in m_History.Keys)
                if (cam == null)
                    m_DeadCameras.Add(cam);
            foreach (var cam in m_DeadCameras)
            {
                m_History[cam].hzb?.Dispose();
                m_History.Remove(cam);
            }
        }
    }
}

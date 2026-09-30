using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
#if VGEO_HDRP
using UnityEngine.Rendering.HighDefinition;
#endif
#if VGEO_URP
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
#endif

namespace VGeo
{
    // M13b (prototype): the sun's shadow from VGeo's own clipmap of cached pages (VgSunClipmap.hlsl,
    // VgVsm.compute ClipmapRequest / MarkRequested, Milestones.md M13b).
    //
    //   levels       orthographic views along the sun with a fixed basis, texel t0 * 2^k, res x res texels
    //                around the camera on a world-fixed texel grid (window = integer texel offset): camera
    //                motion scrolls the page tables and keeps every page still inside. Each level is an M13
    //                cache entry (fixed slots k_SunFirstEntry..): pool, LRU release, invalidation of moved
    //                casters and the dirty pyramid come from M13.
    //   per frame    (AfterOpaqueDepthAndNormal of the clipmap camera) release -> request pages from the
    //                camera depth (level by pixel footprint) -> mark coarse to fine within the page budget
    //                -> clear dirty pages -> dirty pyramids -> batched culling of the levels (shadow-raster
    //                bins over dirty pages, texel LOD) -> page raster -> globals for the HDRP patch
    //   PHRR         GetDirectionalShadowAttenuation samples the clipmap (PhrrSunShadow.hlsl includes
    //                VgSunClipmap.hlsl); in Clipmap mode PHRR skips the sun's cascades for the clipmap camera.
    //   PURR         the clipmap is PURR's sun shadow provider (PurrSunShadow): its pass runs right before PURR Sun
    //                Shadows resolves the main light's shadow per pixel with URP's cascades (after the depth prepass or
    //                the GBuffer); in Clipmap mode VGeo draws nothing into URP's cascades for the clipmap camera.
    public sealed partial class VgWorld
    {
        /// <summary>GPU/CPU sampler around the clipmap upkeep (release, request, mark, clear, dirty pyramids).</summary>
        public static readonly CustomSampler SunClipmapSampler = CustomSampler.Create("VG.SunClipmap", true);
        /// <summary>GPU/CPU sampler around the raster of the clipmap's dirty pages.</summary>
        public static readonly CustomSampler SunClipmapRasterSampler = CustomSampler.Create("VG.SunClipmapRaster", true);

        const int k_SunMaxLevels = 16;
        const int k_SunFirstEntry = k_VsmMaxEntries - k_SunMaxLevels; // fixed M13 entry slots of the levels
        const float k_SunDepthScale = 1f / 4096f; // device depth per metre: d = -dot(sun forward, p) * s + 0.5

        int k_ClipRequest = -1, k_MarkRequested = -1;
        Vector3 m_SunForward, m_SunRight, m_SunUp;
        int m_SunRes, m_SunLevels;
        float m_SunTexel0, m_SunSlopeBias;
        Light m_SunLight;
        int m_SunLightFrame = -1;
        readonly System.Collections.Generic.List<(SubView view, int slot)> m_SunViews = new System.Collections.Generic.List<(SubView, int)>();

        /// <summary>Tests / tools: the camera that gets the sun clipmap instead of Camera.main (null: Camera.main).</summary>
        public static Camera SunClipmapCamera { get; set; }

        /// <summary>M13b diagnostics: what the last clipmap frame did (or why it did not run).</summary>
        public string LastSunClipmapDecision { get; private set; }

        static class SunIds
        {
            public static readonly int Entries = Shader.PropertyToID("_VGeoSunEntries");
            public static readonly int Pages = Shader.PropertyToID("_VGeoSunPages");
            public static readonly int Pool = Shader.PropertyToID("_VGeoSunPool");
            public static readonly int Params = Shader.PropertyToID("_VGeoSunParams");
            public static readonly int Camera = Shader.PropertyToID("_VGeoSunCamera");
            public static readonly int Forward = Shader.PropertyToID("_VGeoSunForward");
            public static readonly int Bias = Shader.PropertyToID("_VGeoSunBias");
            public static readonly int InvViewProj = Shader.PropertyToID("_ClipInvViewProj");
            public static readonly int Screen = Shader.PropertyToID("_ClipScreen");
            public static readonly int Reach = Shader.PropertyToID("_ClipReach");
            public static readonly int Soft = Shader.PropertyToID("_VGeoSunSoft");
            public static readonly int Filter = Shader.PropertyToID("_VGeoSunFilter");
        }

        void InitSunClipmap(ComputeShader cs)
        {
            if (HasKernels(cs, "ClipmapRequest", "MarkRequested"))
            {
                k_ClipRequest = cs.FindKernel("ClipmapRequest");
                k_MarkRequested = cs.FindKernel("MarkRequested");
            }
        }

        // the sun: the brightest enabled directional light with shadows (looked up once per frame)
        Light SunLight()
        {
            if (m_SunLightFrame == Time.frameCount && m_SunLight != null)
                return m_SunLight;
            m_SunLightFrame = Time.frameCount;
            var sun = RenderSettings.sun;
            if (sun == null || !sun.isActiveAndEnabled || sun.type != LightType.Directional || sun.shadows == LightShadows.None)
            {
                sun = null;
                foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))
                    if (l.type == LightType.Directional && l.shadows != LightShadows.None && (sun == null || l.intensity > sun.intensity))
                        sun = l;
            }
            m_SunLight = sun;
            return sun;
        }

#if VGEO_HDRP
        /// <summary>
        /// PHRR's after-depth pass (after the deferred shadow splits): upkeep, culling and
        /// raster of the sun clipmap for the clipmap camera, and the globals the HDRP patch reads. Other
        /// cameras switch the patch's lookup off (HDRP's cascades).
        /// </summary>
        internal void RenderSunClipmap(in PhrrVirtualGeometry.Context ctx)
        {
            m_SunShadowDistance = UnityEngine.Rendering.HighDefinition.PhrrRenderFeatures.Current.sunShadowDistance;
            RenderSunClipmap(ctx.cmd, ctx.hdCamera.camera, ctx.hdCamera.actualWidth, ctx.hdCamera.actualHeight, ctx.cameraDepthBuffer);
        }

        // the render features of the pipeline (HDRP: PHRR's)
        static float SunFeatureDetail => UnityEngine.Rendering.HighDefinition.PhrrRenderFeatures.Current.sunShadowDetail;
        static float SunFeatureLevelBlend => UnityEngine.Rendering.HighDefinition.PhrrRenderFeatures.Current.sunShadowLevelBlend;
#elif VGEO_URP
        // the render features of the pipeline (URP: PURR's)
        static float SunFeatureDetail => PurrRenderFeatures.Current.sunShadowDetail;
        static float SunFeatureLevelBlend => PurrRenderFeatures.Current.sunShadowLevelBlend;
#endif

#if VGEO_HDRP || VGEO_URP
        // the sun's shadow range of the camera being rendered (m; 0: VGeo's levels): HDRP - PHRR's render features, URP - the
        // camera's shadow distance (URP asset)
        float m_SunShadowDistance;

        /// <summary>
        /// Upkeep, culling and raster of the sun clipmap for the clipmap camera, and the lookup's globals (PHRR's after-depth
        /// pass on HDRP, PURR's sun shadow provider pass on URP). Other cameras switch the lookup off. `depth`: the camera's
        /// complete opaque depth (width x height). False: no clipmap this frame (lookup off).
        /// </summary>
        bool RenderSunClipmap(CommandBuffer cmd, Camera camera, int width, int height, RTHandle depth)
        {
            if (m_SunClipmapFailed)
            {
                cmd.SetGlobalVector(SunIds.Params, Vector4.zero);
                return false;
            }
            try
            {
                return RecordSunClipmap(cmd, camera, width, height, depth);
            }
            catch (System.Exception ex)
            {
                // prototype: an exception must not leave half a frame of clipmap work (UAV bindings,
                // raster state) behind every frame - off until the world is recreated
                m_SunClipmapFailed = true;
                LastSunClipmapDecision = "failed: " + ex.Message;
                Debug.LogException(ex);
                if (m_SunOpenSampler != null)
                    cmd.EndSample(m_SunOpenSampler); // unbalanced GPU samples break the render graph
                m_SunOpenSampler = null;
                cmd.ClearRandomWriteTargets();
                cmd.SetGlobalVector(SunIds.Params, Vector4.zero);
                return false;
            }
        }

        // levels of the sun clipmap: VGeo's setting, capped to the range the pipeline's sun shadow distance asks for (level k
        // covers res / 2 x texel0 x 2^k around the camera)
        int SunLevels
        {
            get
            {
                int levels = Mathf.Clamp(m_Settings.sunClipmapLevels, 1, k_SunMaxLevels);
                float distance = m_SunShadowDistance;
                if (distance > 0f)
                {
                    int res = Mathf.Clamp(m_Settings.sunClipmapResolution / k_VsmPage * k_VsmPage, 1024, 8192);
                    float first = 0.5f * res * Mathf.Max(1e-4f, m_Settings.sunClipmapTexel0);
                    int needed = Mathf.CeilToInt(Mathf.Log(Mathf.Max(distance / first, 1f), 2f)) + 1;
                    levels = Mathf.Clamp(needed, 1, levels);
                }
                return levels;
            }
        }

        bool m_SunClipmapFailed;
        CustomSampler m_SunOpenSampler;

        // first global texel of a level's window: the page boundary nearest to `centre - res / 2` (centre = the camera's
        // global texel), so the window holds whole pages
        static int SunWindowOrigin(double centre, int res)
        {
            double origin = centre - res / 2;
            return (int)System.Math.Floor(origin / k_VsmPage + 0.5) * k_VsmPage;
        }

        bool RecordSunClipmap(CommandBuffer cmd, Camera camera, int width, int height, RTHandle depth)
        {
            string why = SunClipmapBlocker(camera);
            if (why != null)
            {
                LastSunClipmapDecision = why;
                cmd.SetGlobalVector(SunIds.Params, Vector4.zero);
                return false;
            }
            var sun = m_SunLight;
            int levels = SunLevels;
            int res = Mathf.Clamp(m_Settings.sunClipmapResolution / k_VsmPage * k_VsmPage, 1024, 8192);
            float texel0 = Mathf.Max(1e-4f, m_Settings.sunClipmapTexel0);
            int W = res / k_VsmPage + 1;
            var t = sun.transform;
            Vector3 f = t.forward, r = t.right, u = t.up;

            // a new basis, layout or bias: every level starts over
            bool resetAll = res != m_SunRes || levels != m_SunLevels || texel0 != m_SunTexel0 || m_Settings.sunClipmapSlopeBias != m_SunSlopeBias ||
                            Vector3.Dot(f, m_SunForward) < 0.999999f || Vector3.Dot(r, m_SunRight) < 0.999999f;
            if (resetAll)
            {
                m_SunForward = f;
                m_SunRight = r;
                m_SunUp = u;
                m_SunRes = res;
                m_SunLevels = levels;
                m_SunTexel0 = texel0;
                m_SunSlopeBias = m_Settings.sunClipmapSlopeBias;
            }
            f = m_SunForward;
            r = m_SunRight;
            u = m_SunUp;
            var camPos = camera.transform.position;

            cmd.BeginSample(m_SunOpenSampler = SunClipmapSampler);
            // levels: matrices, windows, tables
            for (int k = 0; k < levels; ++k)
            {
                var e = SunEntry(k, camera);
                double q = 1.0 / (texel0 * (1 << k)); // texels per metre
                // PHRR: windows on whole pages. The page raster covers the window only: a page across its edge was drawn
                // in part, cached as valid and read once the window had scrolled over the rest - no shadow there until the
                // page was drawn again (4K / shadow detail 2 read level 0 up to its edge: the café's chairs and the Vespa
                // lost their shadows and got them back with a pop)
                int wx = SunWindowOrigin(Vector3.Dot(r, camPos) * q, res);
                int wy = SunWindowOrigin(-Vector3.Dot(u, camPos) * q, res);
                bool far = System.Math.Abs(wx) / k_VsmPage > 30000 || System.Math.Abs(wy) / k_VsmPage > 30000;
                float sx = (float)(2.0 * q / res);
                var vp = Matrix4x4.zero;
                vp.SetRow(0, new Vector4(r.x * sx, r.y * sx, r.z * sx, -2f * wx / res - 1f));
                vp.SetRow(1, new Vector4(u.x * sx, u.y * sx, u.z * sx, 1f + 2f * wy / res));
                vp.SetRow(2, new Vector4(-f.x * k_SunDepthScale, -f.y * k_SunDepthScale, -f.z * k_SunDepthScale, 0.5f));
                vp.SetRow(3, new Vector4(0f, 0f, 0f, 1f));
                var cull = vp; // GL-style depth for the receiver / dirty-pyramid test: grows away from the sun
                cull.SetRow(2, new Vector4(f.x * k_SunDepthScale, f.y * k_SunDepthScale, f.z * k_SunDepthScale, 0f));

                e.reset = (resetAll || far || !e.hasAnchor) && e.tableBase >= 0;
                e.hasAnchor = !far;
                e.lastCulled = m_VsmFrame;
                e.res = res;
                e.ortho = true;
                e.zClip = false;
                e.slopeBias = m_Settings.sunClipmapSlopeBias;
                e.renderVP = vp;
                e.anchorVP = vp; // row 2 = the stored depth (the same for every frame)
                e.cullVP = cull;
                e.window = new Vector2Int(wx, wy);
                e.frac = Vector2.zero;
                e.depthA = 1f;
                e.depthB = 0f;
                e.projScale = sx;
                e.W = W;
                e.resolved = true;
                if (e.reset)
                {
                    WriteVsmEntry(e);
                    cmd.SetBufferData(m_VsmEntries, m_VsmEntryData, e.index * k_VsmEntryFloats, e.index * k_VsmEntryFloats, k_VsmEntryFloats);
                    DispatchVsmRelease(cmd, e);
                    if (e.tableW != W)
                    {
                        m_VsmTables.Free(e.tableBase, e.tableW * e.tableW);
                        e.tableBase = -1;
                    }
                }
                e.reset = false;
                if (e.tableBase < 0)
                {
                    e.tableW = W;
                    e.tableBase = m_VsmTables.Allocate(W * W);
                    if (e.tableBase < 0)
                    {
                        GrowVsmTables(cmd, m_VsmTables.Capacity + W * W);
                        e.tableBase = m_VsmTables.Allocate(W * W);
                    }
                    cmd.SetBufferData(m_VsmPages, EmptyVsmSlots(W * W), 0, e.tableBase * 4, W * W * 4);
                }
                WriteVsmEntry(e);
            }
            cmd.SetBufferData(m_VsmEntries, m_VsmEntryData, k_SunFirstEntry * k_VsmEntryFloats, k_SunFirstEntry * k_VsmEntryFloats, levels * k_VsmEntryFloats);

            // globals of the lookup (also read by ClipmapRequest)
            float tanHalf = Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            // the pipeline's render features: shadow texels per screen pixel (the level of a pixel's footprint / detail)
            float footprint = 2f * tanHalf / Mathf.Max(1, height) * m_Settings.sunClipmapLodBias / Mathf.Max(0.25f, SunFeatureDetail);
            var prm = new Vector4((float)EffectiveSunMode, levels, k_SunFirstEntry, texel0);
            var cam = new Vector4(camPos.x, camPos.y, camPos.z, footprint);
            var fwd = camera.transform.forward;
            var forward = new Vector4(fwd.x, fwd.y, fwd.z, m_Settings.sunClipmapNormalOffset);
            var bias = new Vector4(m_Settings.sunClipmapDepthBias, m_Settings.sunClipmapFilterRadius, k_SunDepthScale,
                Mathf.Clamp01(Mathf.Max(m_Settings.sunClipmapLevelBlend, SunFeatureLevelBlend)));
            var soft = SunSoftParams(levels, texel0);
            soft.w = 1f / m_VsmPool.height; // the lookup's gathers (VgSunKeys2x2)

            // counters, release (LRU, scrolled slots), requests from the camera depth
            for (int k = 0; k < levels; ++k)
                PutVsmBatch(k, k_SunFirstEntry + k, k);
            SetVsmBatch(cmd, levels, k_VsmRelease);
            cmd.SetComputeBufferParam(m_VsmCs, k_VsmBegin, VsmIds.Counters, m_VsmCounters);
            cmd.DispatchCompute(m_VsmCs, k_VsmBegin, (16 + k_VsmMaxEntries + 63) / 64, 1, 1);
            DispatchVsmRelease(cmd, levels, W);

            var proj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
            cmd.SetComputeMatrixParam(m_VsmCs, SunIds.InvViewProj, (proj * camera.worldToCameraMatrix).inverse);
            cmd.SetComputeIntParams(m_VsmCs, SunIds.Screen, width, height, SystemInfo.usesReversedZBuffer ? 1 : 0, m_Settings.sunClipmapPageBudget);
            // pages around a pixel's texel: the filter disk (VG_SUN_DISK_MAX 4 texels) + its bilinear taps + the normal offset
            cmd.SetComputeVectorParam(m_VsmCs, SunIds.Reach, new Vector4(4f + 1f + m_Settings.sunClipmapNormalOffset + 0.5f, 0f, 0f, 0f));
            cmd.SetComputeVectorParam(m_VsmCs, SunIds.Params, prm);
            cmd.SetComputeVectorParam(m_VsmCs, SunIds.Camera, cam);
            cmd.SetComputeVectorParam(m_VsmCs, SunIds.Forward, forward);
            cmd.SetComputeVectorParam(m_VsmCs, SunIds.Bias, bias);
            cmd.SetComputeVectorParam(m_VsmCs, SunIds.Soft, soft);
            cmd.SetComputeIntParams(m_VsmCs, VsmIds.Params, levels, m_VsmFrame, 0, m_VsmPoolPages);
            SetDepthTextureParam(cmd, m_VsmCs, k_ClipRequest, OccIds.Depth, depth);
            cmd.SetComputeBufferParam(m_VsmCs, k_ClipRequest, VsmIds.Entries, m_VsmEntries);
            cmd.SetComputeBufferParam(m_VsmCs, k_ClipRequest, SunIds.Entries, m_VsmEntries);
            cmd.SetComputeBufferParam(m_VsmCs, k_ClipRequest, VsmIds.Pages, m_VsmPages);
            cmd.DispatchCompute(m_VsmCs, k_ClipRequest, (width + 7) / 8, (height + 7) / 8, 1);

            // mark coarse to fine: the page budget goes to the coarse levels first
            foreach (var b in new[] { (VsmIds.Entries, m_VsmEntries), (VsmIds.Pages, m_VsmPages), (VsmIds.Free, m_VsmFree), (VsmIds.Counters, m_VsmCounters), (VsmIds.Dirty, m_VsmDirty) })
                cmd.SetComputeBufferParam(m_VsmCs, k_MarkRequested, b.Item1, b.Item2);
            for (int k = levels - 1; k >= 0; --k)
            {
                PutVsmBatch(0, k_SunFirstEntry + k, k);
                SetVsmBatch(cmd, 1, k_MarkRequested);
                cmd.DispatchCompute(m_VsmCs, k_MarkRequested, (W + 7) / 8, (W + 7) / 8, 1);
            }
            for (int k = 0; k < levels; ++k)
                PutVsmBatch(k, k_SunFirstEntry + k, k);
            SetVsmBatch(cmd, levels, k_VsmFinalize, k_VsmDirty);
            cmd.SetComputeBufferParam(m_VsmCs, k_VsmFinalize, VsmIds.Counters, m_VsmCounters);
            cmd.SetComputeBufferParam(m_VsmCs, k_VsmFinalize, VsmIds.Args, m_VsmArgs);
            cmd.DispatchCompute(m_VsmCs, k_VsmFinalize, 1, 1, 1);
            cmd.SetComputeBufferParam(m_VsmCs, k_VsmClear, VsmIds.Dirty, m_VsmDirty);
            cmd.SetComputeTextureParam(m_VsmCs, k_VsmClear, VsmIds.Pool, m_VsmPool);
            cmd.DispatchCompute(m_VsmCs, k_VsmClear, m_VsmArgs, 0);

            // dirty pyramids -> culling keeps casters over dirty pages only
            var rcv = m_Receivers;
            cmd.SetComputeIntParams(m_VsmCs, VsmIds.Pyramid, m_ReceiverTexels, 0, rcv.width0, rcv.levels);
            cmd.SetComputeBufferParam(m_VsmCs, k_VsmDirty, VsmIds.Entries, m_VsmEntries);
            cmd.SetComputeBufferParam(m_VsmCs, k_VsmDirty, VsmIds.Pages, m_VsmPages);
            cmd.SetComputeBufferParam(m_VsmCs, k_VsmDirty, VsmIds.HzbOut, m_VsmHzb);
            cmd.DispatchCompute(m_VsmCs, k_VsmDirty, (rcv.width0 + 7) / 8, (rcv.width0 + 7) / 8, levels);
            BuildPyramidLevels(cmd, m_VsmHzb, levels);
            cmd.EndSample(SunClipmapSampler);
            m_SunOpenSampler = null;

            // culling: one view slot per level, batched like HDRP's splits
            int firstSlot = m_ViewSlotsUsed;
            m_ViewSlotsUsed += levels;
            m_SunViews.Clear();
            for (int k = 0; k < levels; ++k)
            {
                var e = m_VsmSlots[k_SunFirstEntry + k];
                float tk = texel0 * (1 << k);
                var v = new SubView
                {
                    planes = new Vector4[16],
                    planeCount = 4,
                    basePlaneCount = 4,
                    position = camPos,
                    near = 0.01f,
                    lodA = 1f / (tk * Mathf.Max(0.25f, m_Settings.shadowTexelError)),
                    flags = k_ViewFlagShadow | k_ViewFlagNoCone | k_ViewFlagOnlyRaster,
                    splitMask = 1,
                    name = $"Sun clipmap {k}",
                    camera = camera,
                    lodFadeSlot = -1,
                    shadowRaster = true,
                    receiverCulling = true,
                    lightViewProj = e.cullVP,
                    receiverBatchIndex = k,
                };
                float x0 = e.window.x * tk, x1 = (e.window.x + res) * tk, y0 = e.window.y * tk, y1 = (e.window.y + res) * tk;
                v.planes[0] = new Vector4(r.x, r.y, r.z, -x0);   // dot(r, p) >= x0
                v.planes[1] = new Vector4(-r.x, -r.y, -r.z, x1); // dot(r, p) <= x1
                v.planes[2] = new Vector4(u.x, u.y, u.z, y1);    // dot(u, p) >= -y1 (rows grow along -u)
                v.planes[3] = new Vector4(-u.x, -u.y, -u.z, -y0); // dot(u, p) <= -y0
                m_ViewNames.Add(v.name);
                m_SunViews.Add((v, firstSlot + k));
            }
            m_HzbOverride = m_VsmHzb;
            for (int s = 0; s < m_SunViews.Count; s += k_MaxBatchSplits)
            {
                int n = Mathf.Min(k_MaxBatchSplits, m_SunViews.Count - s);
                if (n > 1)
                    RecordBatch(cmd, m_SunViews, s, n);
                else
                    RecordView(cmd, m_SunViews[s].view, m_SunViews[s].slot);
            }
            m_HzbOverride = null;

            // raster of the dirty pages
            EnsureVsmDummy(res);
            cmd.BeginSample(m_SunOpenSampler = SunClipmapRasterSampler);
            BindPageAlpha(cmd);
            cmd.SetRenderTarget(m_VsmDummy);
            cmd.SetRandomWriteTarget(1, m_VsmPool);
            cmd.SetViewport(new Rect(0, 0, res, res));
            foreach (var (view, slot) in m_SunViews)
            {
                for (int list = 0; list < 2; ++list)
                {
                    if (!m_AnyPageBin[list])
                        continue;
                    m_VsmProps.Clear();
                    m_VsmProps.SetInteger(VsmIds.Draw, slot * 2 + list);
                    m_VsmProps.SetInteger(VsmIds.Entry, k_SunFirstEntry + view.receiverBatchIndex);
                    cmd.DrawProceduralIndirect(Matrix4x4.identity, m_VsmRasterMaterials[2 + list], 0, MeshTopology.Triangles, m_RasterArgs,
                        (slot * k_RasterArgsStride + list * 8) * 4, m_VsmProps);
                }
                m_VsmRasterSlots.Add(slot);
            }
            cmd.ClearRandomWriteTargets();
            cmd.EndSample(SunClipmapRasterSampler);
            m_SunOpenSampler = null;
            RequestVsmStats(cmd);

            // lookup globals for the HDRP patch
            cmd.SetGlobalBuffer(SunIds.Entries, m_VsmEntries);
            cmd.SetGlobalBuffer(SunIds.Pages, m_VsmPages);
            cmd.SetGlobalTexture(SunIds.Pool, m_VsmPool);
            cmd.SetGlobalVector(SunIds.Params, prm);
            cmd.SetGlobalVector(SunIds.Camera, cam);
            cmd.SetGlobalVector(SunIds.Forward, forward);
            cmd.SetGlobalVector(SunIds.Bias, bias);
            cmd.SetGlobalVector(SunIds.Soft, soft);
            int taps = Mathf.Clamp(m_Settings.sunClipmapFilterTaps, 4, 32);
            cmd.SetGlobalVector(SunIds.Filter, new Vector4(taps, 1f / taps, 0f, 0f));
            LastSunClipmapDecision = $"{levels} levels of {res}, texel {texel0 * 1000f:F1} mm .. {texel0 * (1 << (levels - 1)):F2} m, camera {camera.name}, {EffectiveSunMode}{(resetAll ? ", reset" : "")}";
            return true;
        }

        // a camera depth texture for a compute shader: its depth plane when it is a depth-stencil texture (HDRP's buffer, URP's
        // depth attachment / prepass target), else the texture itself (URP's depth copy in a color format)
        static void SetDepthTextureParam(CommandBuffer cmd, ComputeShader cs, int kernel, int id, RTHandle depth)
        {
            var rt = depth.rt;
            if (rt == null || rt.graphicsFormat == GraphicsFormat.None)
                cmd.SetComputeTextureParam(cs, kernel, id, depth, 0, RenderTextureSubElement.Depth);
            else
                cmd.SetComputeTextureParam(cs, kernel, id, depth);
        }

        // PHRR P3: contact-hardening penumbra (VgSunClipmap.hlsl VgSunSoft): x tan of the sun's angular radius (its HDRP
        // light's angular diameter), y blocker search radius (m) = penumbra half width of the farthest caster, z the level
        // whose texel is half of it (4 x 4 taps cover the radius); zero when off
        Vector4 SunSoftParams(int levels, float texel0)
        {
            if (!m_Settings.sunClipmapSoftShadows || m_SunLight == null)
                return Vector4.zero;
            float angle = 0.53f;
#if VGEO_HDRP
            var hd = m_SunLight.GetComponent<HDAdditionalLightData>();
            if (hd != null)
                angle = hd.angularDiameter;
#elif VGEO_URP
            angle = PurrRenderFeatures.Current.sunAngularDiameter; // URP's lights have no angular diameter
#endif
            float tanHalf = Mathf.Tan(0.5f * Mathf.Max(angle, 0f) * Mathf.Deg2Rad);
            if (tanHalf <= 0f)
                return Vector4.zero;
            float radius = tanHalf * m_Settings.sunClipmapPenumbraRange;
            float level = Mathf.Clamp(Mathf.Ceil(Mathf.Log(Mathf.Max(radius * 0.5f / texel0, 1e-6f), 2f)), 0f, levels - 1);
            return new Vector4(tanHalf, radius, level, 0f);
        }

        // true while the pipeline reads the clipmap (HDRP: PHRR's PhrrSunShadow; URP: PURR's sun shadow provider)
        bool m_SunProviderRegistered;

#if VGEO_HDRP
        // PHRR (P2): in Clipmap mode the clipmap replaces the sun's cascades for the clipmap camera - PHRR then clears
        // the cascade atlas without drawing casters (PhrrSunShadow).
        System.Func<Camera, bool> m_PhrrProvider;

        /// <summary>True: VGeo is part of PHRR (kept for callers from the time VGeo also ran on stock HDRP).</summary>
        public static bool IsPhrr => true;

        void PhrrRegister()
        {
            PurrGIRegister();
            m_PhrrProvider = SunReplacesCascades;
            PhrrSunShadow.replacesCascades = m_PhrrProvider;
            m_SunProviderRegistered = true;
        }

        void PhrrUnregister()
        {
            PurrGIUnregister();
            if (m_PhrrProvider != null && ReferenceEquals(PhrrSunShadow.replacesCascades, m_PhrrProvider))
                PhrrSunShadow.replacesCascades = null;
            m_PhrrProvider = null;
            m_SunProviderRegistered = false;
        }

        static bool SunPipelineReadsClipmap(Camera camera) => true;
#elif VGEO_URP
        VgPurrSunProvider m_PurrSunProvider;
        static readonly ProfilingSampler s_UrpSunSampler = new ProfilingSampler("VGeo Sun Clipmap");

        void PurrSunRegister()
        {
            m_PurrSunProvider = new VgPurrSunProvider(this);
            PurrSunShadow.provider = m_PurrSunProvider;
            m_SunProviderRegistered = true;
        }

        void PurrSunUnregister()
        {
            if (m_PurrSunProvider != null && ReferenceEquals(PurrSunShadow.provider, m_PurrSunProvider))
                PurrSunShadow.provider = null;
            m_PurrSunProvider = null;
            m_SunProviderRegistered = false;
        }

        // PURR resolves the sun's shadow for the camera (its pass runs where main light shadows do; see PurrPasses)
        static bool SunPipelineReadsClipmap(Camera camera) =>
            PurrRenderFeatures.Current.sunShadows && camera.cameraType != CameraType.Preview && camera.cameraType != CameraType.Reflection &&
            UniversalRenderPipeline.asset != null && UniversalRenderPipeline.asset.supportsMainLightShadows;

        /// <summary>URP: VGeo's sun clipmap as PURR's sun shadow provider (PurrSunShadow.IProvider).</summary>
        sealed class VgPurrSunProvider : PurrSunShadow.IProvider
        {
            readonly VgWorld m_World;
            public VgPurrSunProvider(VgWorld world) { m_World = world; }
            public bool IsActive(Camera camera) => m_World.m_Valid && !m_World.m_SunClipmapFailed && m_World.SunClipmapBlocker(camera) == null;
            public bool RecordSunShadow(RenderGraph renderGraph, ContextContainer frameData, TextureHandle depth) => m_World.RecordUrpSunClipmap(renderGraph, frameData, depth);
        }

        sealed class UrpSunData
        {
            public VgWorld world;
            public Camera camera;
            public TextureHandle depth;
            public int width, height;
            public float distance;
        }

        // PURR's sun shadow pass: the clipmap's pass of the camera, right before the resolve (the camera's complete depth)
        bool RecordUrpSunClipmap(RenderGraph renderGraph, ContextContainer frameData, TextureHandle depth)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var camera = cameraData.camera;
            string why = m_SunClipmapFailed ? "failed earlier" : SunClipmapBlocker(camera);
            if (why != null)
            {
                LastSunClipmapDecision = why;
                return false;
            }
            var depthDesc = renderGraph.GetTextureDesc(depth);
            using (var builder = renderGraph.AddUnsafePass<UrpSunData>("VGeo Sun Clipmap", out var data, s_UrpSunSampler))
            {
                data.world = this;
                data.camera = camera;
                data.depth = depth;
                data.width = Mathf.Min(cameraData.cameraTargetDescriptor.width, depthDesc.width);
                data.height = Mathf.Min(cameraData.cameraTargetDescriptor.height, depthDesc.height);
                data.distance = cameraData.maxShadowDistance;
                builder.UseTexture(depth, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((UrpSunData d, UnsafeGraphContext ctx) =>
                {
                    d.world.SetUrpTextureKeywords(true);
                    d.world.m_SunShadowDistance = d.distance;
                    d.world.RenderSunClipmap(CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd), d.camera, d.width, d.height, d.depth);
                });
            }
            return true;
        }
#endif

        // asked when the pipeline records (HDRP) or culls (URP) the camera's shadows, before this frame's clipmap pass runs:
        // the same conditions the pass checks, so the prediction holds (an exception in the pass turns the clipmap off)
        bool SunReplacesCascades(Camera camera) =>
            m_Valid && !m_SunClipmapFailed && m_SunProviderRegistered && EffectiveSunMode == VgSunClipmapMode.Clipmap &&
            SunClipmapBlocker(camera) == null && SunPipelineReadsClipmap(camera);

        /// <summary>
        /// PHRR P1: the sun-shadow mode in effect. MinWithHdrp with nothing for the cascades to draw - no opaque VG bin the
        /// pages cannot draw, no other shadow-casting renderer (MeshRenderer, skinned, billboard, Unity terrain) in the
        /// loaded scenes - works as Clipmap: the cascades would stay empty and their second lookup in the lighting only cost
        /// time. Transparent VG bins do not keep the cascades (glass lets the sun through).
        /// </summary>
        public VgSunClipmapMode EffectiveSunMode =>
            m_Settings.sunShadowClipmap == VgSunClipmapMode.MinWithHdrp && !AnyOpaqueBinOutsidePages() && !OtherSunCasters()
                ? VgSunClipmapMode.Clipmap : m_Settings.sunShadowClipmap;

        double m_SunCasterPoll = double.MinValue;
        bool m_OtherSunCasters;

        // any shadow-casting renderer that is not virtual geometry (polled twice a second)
        bool OtherSunCasters()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now - m_SunCasterPoll < 0.5 && now >= m_SunCasterPoll)
                return m_OtherSunCasters;
            m_SunCasterPoll = now;
            bool any = false;
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer || r is BillboardRenderer) || !r.enabled ||
                    r.shadowCastingMode == ShadowCastingMode.Off || !r.gameObject.activeInHierarchy)
                    continue;
                any = true;
                break;
            }
            if (!any)
                foreach (var t in Terrain.activeTerrains)
                    if (t != null && t.isActiveAndEnabled && (t.drawHeightmap || t.drawTreesAndFoliage) && t.shadowCastingMode != ShadowCastingMode.Off)
                    {
                        any = true;
                        break;
                    }
            m_OtherSunCasters = any;
            return any;
        }

        // an opaque live bin the cached pages cannot draw (billboards, displaced materials without a mask)
        bool AnyOpaqueBinOutsidePages()
        {
            for (int b = 0; b < m_BinFlags.Count; ++b)
                if (m_BinRefCount[b] > 0 && (m_BinFlags[b] & (BinFlagShadow | BinFlagPageAlpha)) == 0 && !IsTransparent(m_BinMaterials[b]))
                    return true;
            return false;
        }

        // BRG light view of the sun whose cascades the pipeline gets from the clipmap for the owning camera: nothing to
        // cull or draw
        bool SunSkipsView(in BatchCullingContext ctx)
        {
            if (!m_SunProviderRegistered || m_CullOwner == null)
                return false;
#pragma warning disable 618
            var light = Resources.InstanceIDToObject(ctx.viewID.GetInstanceID()) as Light;
#pragma warning restore 618
            return light != null && light == SunLight() && SunReplacesCascades(m_CullOwner);
        }

        // MinWithHdrp: the sun's cascades keep only what the clipmap does not draw (bins without the shadow raster:
        // alpha-tested and animated foliage; MeshRenderers are never VGeo's), the lighting takes the darker of both
        bool SunSplitsSkipRaster(in BatchCullingContext ctx)
        {
            if (EffectiveSunMode != VgSunClipmapMode.MinWithHdrp || m_SunClipmapFailed || m_CullOwner == null || !m_SunProviderRegistered)
                return false;
#pragma warning disable 618
            var light = Resources.InstanceIDToObject(ctx.viewID.GetInstanceID()) as Light;
#pragma warning restore 618
            return light != null && light == SunLight() && SunClipmapBlocker(m_CullOwner) == null && SunPipelineReadsClipmap(m_CullOwner);
        }

        // a live bin the cached pages cannot draw (MinWithHdrp keeps it in the sun's cascades): billboards, transparent or
        // displaced materials without a mask
        bool AnyBinOutsidePages()
        {
            for (int b = 0; b < m_BinFlags.Count; ++b)
                if (m_BinRefCount[b] > 0 && (m_BinFlags[b] & (BinFlagShadow | BinFlagPageAlpha)) == 0)
                    return true;
            return false;
        }

        // null = the clipmap runs for this camera, else why not
        // SunClipmapCamera, else Camera.main; in Edit Mode also the Scene view's camera (else it got HDRP's cascades: coarse
        // shadows up close). Its window takes the fine levels' pages from the game camera's while both repaint - not in
        // Play Mode, where the game camera's cache must hold.
        static bool IsSunClipmapCamera(Camera camera)
        {
            if (camera == null)
                return false;
            if (camera == (SunClipmapCamera != null ? SunClipmapCamera : Camera.main))
                return true;
            return !Application.isPlaying && camera.cameraType == CameraType.SceneView;
        }

        string SunClipmapBlocker(Camera camera)
        {
            if (m_Settings.sunShadowClipmap == VgSunClipmapMode.Off)
                return "off in settings";
            if (!m_VsmSupported || k_ClipRequest < 0 || m_RcvCs == null)
                return "shaders missing";
            if (!IsSunClipmapCamera(camera))
                return "not the clipmap camera (Camera.main)";
            if (camera.orthographic)
                return "orthographic camera";
            if (!(m_AnyPageBin[0] || m_AnyPageBin[1]))
                return "no bins the pages can draw";
            if (SunLight() == null)
                return "no directional light with shadows";
            if (m_ViewSlotsUsed + SunLevels > Mathf.Max(1, m_Settings.maxViewsPerFrame))
                return "view slots exhausted (raise maxViewsPerFrame)";
            if (!EnsureVsmResources())
                return "page pool unavailable";
            return null;
        }

        // the level's fixed M13 entry slot (an M13 split entry that took it is dropped first)
        VsmEntry SunEntry(int level, Camera camera)
        {
            int index = k_SunFirstEntry + level;
            var e = m_VsmSlots[index];
            if (e != null && e.lightId == -1)
                return e;
            if (e != null)
            {
                if (e.tableBase >= 0)
                {
                    e.reset = true;
                    WriteVsmEntry(e);
                    m_Cmd.Clear();
                    m_Cmd.SetBufferData(m_VsmEntries, m_VsmEntryData, e.index * k_VsmEntryFloats, e.index * k_VsmEntryFloats, k_VsmEntryFloats);
                    DispatchVsmRelease(m_Cmd, e);
                    Graphics.ExecuteCommandBuffer(m_Cmd);
                    m_Cmd.Clear();
                    m_VsmTables.Free(e.tableBase, e.tableW * e.tableW);
                }
                m_VsmLookup.Remove((e.lightId, e.split, e.camera));
            }
            e = new VsmEntry { index = index, lightId = -1, split = level, camera = camera };
            m_VsmSlots[index] = e;
            return e;
        }
#endif
    }
}

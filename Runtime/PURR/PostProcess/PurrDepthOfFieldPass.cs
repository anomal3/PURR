using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: the cinematic depth of field of the HDRP fork (PHRR Cinematic) - the Depth Of Field override's mode PURR
    /// Cinematic (Shaders/PURR/Resources/PurrDepthOfField.compute). Half-resolution gather from a prefiltered pyramid (no
    /// ring / band artifacts), separate foreground and background layers, bokeh shaped by the aperture's blades, blur radii
    /// of a real lens (URP's Bokeh mode stops at 14 pixels). After PURR TAA by default (render feature TAA Before Depth of
    /// Field, HDRP's order): the result then keeps a history of its own where it is out of focus (kernel Stabilize,
    /// PurrRenderFeatures.depthOfFieldStabilization) - the depth stays TAA-jittered and the silhouettes' band flickered;
    /// before TAA its accumulation resolves the silhouettes and the rotating sample pattern.
    /// Focus: HDRP's focus modes (DepthOfField.focusMode) - Physical Camera (thin lens, focus distance from the camera or
    /// the volume: focusDistanceMode) or Manual Ranges (near / far focus planes, HDRP's KMainManual); quality presets.
    /// </summary>
    internal sealed class PurrDepthOfFieldPass : PostProcessPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Depth of Field");
        static readonly ProfilingSampler s_SetupSampler = new ProfilingSampler("PURR DoF Setup");
        static readonly ProfilingSampler s_GatherSampler = new ProfilingSampler("PURR DoF Gather");
        static readonly ProfilingSampler s_CombineSampler = new ProfilingSampler("PURR DoF Combine");

        static readonly int s_LensId = Shader.PropertyToID("_PurrDofLens");
        static readonly int s_ManualId = Shader.PropertyToID("_PurrDofManual");
        static readonly int s_LimitsId =Shader.PropertyToID("_PurrDofLimits");
        static readonly int s_ViewportId = Shader.PropertyToID("_PurrDofViewport");
        static readonly int s_HalfSizeId = Shader.PropertyToID("_PurrDofHalfSize");
        static readonly int s_SamplingId = Shader.PropertyToID("_PurrDofSampling");
        static readonly int s_ApertureId = Shader.PropertyToID("_PurrDofAperture");
        static readonly int s_ReduceId = Shader.PropertyToID("_PurrDofReduce");
        static readonly int s_ZId = Shader.PropertyToID("_PurrDofZ");
        static readonly int s_InputId = Shader.PropertyToID("_PurrDofInput");
        static readonly int s_DepthId = Shader.PropertyToID("_PurrDofDepth");
        static readonly int s_PyramidId = Shader.PropertyToID("_PurrDofPyramid");
        static readonly int s_SrcId = Shader.PropertyToID("_PurrDofSrc");
        static readonly int s_TilesId = Shader.PropertyToID("_PurrDofTiles");
        static readonly int s_BgId = Shader.PropertyToID("_PurrDofBg");
        static readonly int s_FgId = Shader.PropertyToID("_PurrDofFg");
        static readonly int s_OutId = Shader.PropertyToID("_PurrDofOut");
        static readonly int s_Out2Id = Shader.PropertyToID("_PurrDofOut2");
        static readonly int s_TilesOutId = Shader.PropertyToID("_PurrDofTilesOut");
        static readonly int s_OutputId = Shader.PropertyToID("_PurrDofOutput");
        static readonly int s_ResultId = Shader.PropertyToID("_PurrDofResult");
        static readonly int s_HistoryId = Shader.PropertyToID("_PurrDofHistory");
        static readonly int s_HistoryOutId = Shader.PropertyToID("_PurrDofHistoryOut");
        static readonly int s_MotionId = Shader.PropertyToID("_PurrDofMotion");
        static readonly int s_StabilizeId = Shader.PropertyToID("_PurrDofStabilize");

        // per camera: the stabilized result of the last frame and the one being written (ping-pong)
        sealed class History
        {
            public RTHandle a, b;
            public bool aIsCurrent, valid;
            public Vector2Int size;

            public void Release()
            {
                a?.Release();
                b?.Release();
                a = b = null;
            }
        }

        static readonly System.Collections.Generic.Dictionary<Camera, History> s_Histories = new System.Collections.Generic.Dictionary<Camera, History>();
        static readonly System.Collections.Generic.List<Camera> s_Dead = new System.Collections.Generic.List<Camera>();

        ComputeShader m_Shader;
        int m_KSetup, m_KReduce, m_KTiles, m_KDilate, m_KGather, m_KFilter, m_KCombine, m_KStabilize;
        bool m_Temporal, m_Stabilize;
        uint m_Frame;

        class PassData
        {
            public ComputeShader cs;
            public int kSetup, kReduce, kTiles, kDilate, kGather, kFilter, kCombine, kStabilize;
            public Vector4 lens, manual, limits, viewport, halfSize, sampling, aperture, zParams, stabilize;
            public Vector2Int size, half, tiles;
            public TextureHandle source, depth, destination;
            public TextureHandle pyramid, tileMax, tileDilated, bg, fg, bgFiltered, fgFiltered;
            public TextureHandle[] levels = new TextureHandle[3];
            public bool stabilizeOn;
            public TextureHandle combined, motion, historyPrev, historyCurr;
        }

        public PurrDepthOfFieldPass()
        {
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing - 1;
            profilingSampler = s_Sampler;
        }

        public override void Dispose()
        {
            m_Shader = null;
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
        }

        /// <param name="temporal">TAA runs after the depth of field: the sample pattern rotates every frame and the
        /// composite uses each pixel's own (jittered) depth; TAA resolves both.</param>
        /// <param name="stabilize">TAA ran before the depth of field: the result gets a history of its own where it is out
        /// of focus (kernel Stabilize).</param>
        public void Setup(bool temporal, bool stabilize = false)
        {
            m_Temporal = temporal;
            m_Stabilize = stabilize;
        }

        static History HistoryFor(Camera camera, Vector2Int size)
        {
            s_Dead.Clear();
            foreach (var kv in s_Histories)
                if (kv.Key == null)
                    s_Dead.Add(kv.Key);
            foreach (var c in s_Dead)
            {
                s_Histories[c].Release();
                s_Histories.Remove(c);
            }
            if (!s_Histories.TryGetValue(camera, out var h))
                s_Histories[camera] = h = new History();
            if (h.a == null || h.size != size)
            {
                h.Release();
                h.a = RTHandles.Alloc(size.x, size.y, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true,
                    filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "PURR DoF History A " + camera.name);
                h.b = RTHandles.Alloc(size.x, size.y, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true,
                    filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "PURR DoF History B " + camera.name);
                h.size = size;
                h.valid = false;
            }
            return h;
        }

        bool LoadShader()
        {
            if (m_Shader != null)
                return true;
            m_Shader = Resources.Load<ComputeShader>("PurrDepthOfField");
            if (m_Shader == null)
                return false;
            m_KSetup = m_Shader.FindKernel("Setup");
            m_KReduce = m_Shader.FindKernel("Reduce");
            m_KTiles = m_Shader.FindKernel("Tiles");
            m_KDilate = m_Shader.FindKernel("Dilate");
            m_KGather = m_Shader.FindKernel("Gather");
            m_KFilter = m_Shader.FindKernel("Filter");
            m_KCombine = m_Shader.FindKernel("Combine");
            m_KStabilize = m_Shader.FindKernel("Stabilize");
            return true;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var camera = cameraData.camera;
            if (!LoadShader() || camera.orthographic || cameraData.xr.enabled || !resourceData.cameraDepthTexture.IsValid())
                return;
            var dof = volumeStack.GetComponent<DepthOfField>();

            var source = resourceData.cameraColor;
            var srcDesc = source.GetDescriptor(renderGraph);
            var size = new Vector2Int(srcDesc.width, srcDesc.height);

            // thin lens (Potmesil & Chakravarty 1981): CoC(z) = CoC(infinity) * (1 - focus / z), in pixels
            bool physical = dof.physicalCamera.value && camera.usePhysicalProperties;
            float focus, focalLength, fNumber, blades, roundness, sensorScale;
            if (physical)
            {
                // PURR: HDRP's focusDistanceMode - the camera's focus distance or the volume's with the camera's lens
                focus = dof.focusDistanceMode.value == FocusDistanceMode.Camera ? camera.focusDistance : dof.focusDistance.value;
                focalLength = camera.focalLength;
                fNumber = camera.aperture;
                var sensor = camera.sensorSize;
                float sx = size.x / sensor.x, sy = size.y / sensor.y;
                switch (camera.gateFit)
                {
                    case Camera.GateFitMode.Horizontal: sensorScale = sx; break;
                    case Camera.GateFitMode.Fill: sensorScale = Mathf.Max(sx, sy); break;
                    case Camera.GateFitMode.Overscan: sensorScale = Mathf.Min(sx, sy); break;
                    default: sensorScale = sy; break;
                }
                // blades: round up to curvature.x, the full polygon from curvature.y on (HDRP's physical camera semantics)
                blades = camera.bladeCount;
                var curvature = camera.curvature;
                roundness = 1f - Mathf.Clamp01((fNumber - curvature.x) / Mathf.Max(curvature.y - curvature.x, 1e-4f));
            }
            else
            {
                focus = dof.focusDistance.value;
                focalLength = dof.focalLength.value;
                fNumber = dof.aperture.value;
                sensorScale = size.y / 24f; // URP's Bokeh mode: a 24 mm film height
                blades = dof.bladeCount.value;
                roundness = dof.bladeCurvature.value;
            }
            float f = focalLength / 1000f;              // m
            float diameter = focalLength / fNumber;     // mm
            var lens = new Vector4(0.5f * sensorScale * diameter * f / Mathf.Max(focus - f, 1e-4f), focus, 0f, 0f);

            float radiusScale = Mathf.Min(size.x / 1920f, size.y / 1080f);
            float maxFar = dof.IsFarLayerActive() ? dof.resolvedFarMaxBlur * radiusScale : 0f;
            float maxNear = dof.IsNearLayerActive() ? dof.resolvedNearMaxBlur * radiusScale : 0f;

            // PURR: HDRP's Manual Ranges (DepthOfFieldCoC.compute KMainManual): the CoC grows linearly between the planes up
            // to the max blur radii; the planes ordered as HDRP orders them
            var manual = Vector4.zero;
            if (dof.focusMode.value == DepthOfFieldFocusMode.Manual)
            {
                float nearEnd = dof.nearFocusEnd.value;
                float nearStart = Mathf.Min(dof.nearFocusStart.value, nearEnd);
                float farStart = Mathf.Max(dof.farFocusStart.value, nearEnd);
                float farEnd = Mathf.Max(dof.farFocusEnd.value, farStart);
                // far = saturate(z * x + y), near = saturate(z * z' + w); the ranges at least 1e-5 m (HDRP) - as a
                // difference, far planes of hundreds of metres lose a 1e-5 offset to float precision
                float farScale = 1f / Mathf.Max(farEnd - farStart, 1e-5f);
                float nearScale = -1f / Mathf.Max(nearEnd - nearStart, 1e-5f);
                manual = new Vector4(farScale, -farStart * farScale, nearScale, -nearEnd * nearScale);
                lens.z = 1f;
                lens.w = dof.limitManualRangeNearBlur.value && nearEnd > 0f ? 1f / (nearEnd * nearEnd) : 0f;
            }

            float near = camera.nearClipPlane, far = camera.farClipPlane;
            // _ZBufferParams: linear eye depth = 1 / (z * d + w)
            Vector4 zParams = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);

            var half = new Vector2Int((size.x + 1) >> 1, (size.y + 1) >> 1);
            var tiles = new Vector2Int((half.x + 7) >> 3, (half.y + 7) >> 3);
            uint frame = m_Temporal ? m_Frame++ : 0u;

            // the result in the camera colour's format where compute shaders can write it
            var dstDesc = srcDesc;
            dstDesc.name = "_PurrDofTarget";
            dstDesc.enableRandomWrite = true;
            dstDesc.msaaSamples = MSAASamples.None;
            dstDesc.clearBuffer = false;
            if (!SystemInfo.IsFormatSupported(dstDesc.format, GraphicsFormatUsage.LoadStore))
                dstDesc.format = GraphicsFormat.R16G16B16A16_SFloat;
            var destination = renderGraph.CreateTexture(dstDesc);

            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Depth of Field", out var data, s_Sampler))
            {
                data.cs = m_Shader;
                data.kSetup = m_KSetup;
                data.kReduce = m_KReduce;
                data.kTiles = m_KTiles;
                data.kDilate = m_KDilate;
                data.kGather = m_KGather;
                data.kFilter = m_KFilter;
                data.kCombine = m_KCombine;
                data.kStabilize = m_KStabilize;
                data.size = size;
                data.half = half;
                data.tiles = tiles;
                data.lens = lens;
                data.manual = manual;
                data.limits = new Vector4(maxFar, maxNear, dof.resolvedHighQualityFiltering ? 1f : 0f, m_Temporal ? 1f : 0f);
                data.viewport = new Vector4(size.x, size.y, tiles.x, tiles.y);
                data.halfSize = new Vector4(half.x, half.y, 1f / half.x, 1f / half.y);
                data.sampling = new Vector4(dof.resolvedFarSampleCount, dof.resolvedNearSampleCount, 3f, 0.5f * maxNear);
                data.aperture = new Vector4(blades, roundness, dof.bladeRotation.value * Mathf.Deg2Rad, m_Temporal ? (frame % 64u * 0.618034f) % 1f : 0f);
                data.zParams = zParams;

                data.source = source;
                builder.UseTexture(source, AccessFlags.Read);
                // PURR Reflections' transparent receivers (glass) in the depth, as HDRP's transparent depth prepass
                var reflections = frameData.Contains<PurrReflectionsFrameData>() ? frameData.Get<PurrReflectionsFrameData>() : null;
                data.depth = reflections != null && reflections.combinedDepth.IsValid() ? reflections.combinedDepth : resourceData.cameraDepthTexture;
                builder.UseTexture(data.depth, AccessFlags.Read);
                data.destination = destination;
                builder.UseTexture(destination, AccessFlags.Write);

                data.pyramid = builder.CreateTransientTexture(new TextureDesc(half.x, half.y)
                { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, useMipMap = true, autoGenerateMips = false, name = "PURR DoF Pyramid" });
                for (int l = 1; l <= 3; ++l)
                    data.levels[l - 1] = builder.CreateTransientTexture(new TextureDesc(Mathf.Max(1, half.x >> l), Mathf.Max(1, half.y >> l))
                    { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR DoF Level" });
                data.tileMax = builder.CreateTransientTexture(new TextureDesc(tiles.x, tiles.y)
                { format = GraphicsFormat.R16G16_SFloat, enableRandomWrite = true, name = "PURR DoF Tiles" });
                data.tileDilated = builder.CreateTransientTexture(new TextureDesc(tiles.x, tiles.y)
                { format = GraphicsFormat.R16G16_SFloat, enableRandomWrite = true, name = "PURR DoF Dilated Tiles" });
                var layer = new TextureDesc(half.x, half.y) { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR DoF Layer" };
                data.bg = builder.CreateTransientTexture(layer);
                data.fg = builder.CreateTransientTexture(layer);
                data.bgFiltered = builder.CreateTransientTexture(layer);
                data.fgFiltered = builder.CreateTransientTexture(layer);

                // after TAA: Combine into a transient, Stabilize blends it with the camera's history into the destination
                float stabilizeWeight = Mathf.Clamp(PurrRenderFeatures.depthOfFieldStabilization, 0f, 0.98f);
                data.stabilizeOn = m_Stabilize && stabilizeWeight > 0f && resourceData.motionVectorColor.IsValid();
                if (data.stabilizeOn)
                {
                    var history = HistoryFor(camera, size);
                    data.stabilize = new Vector4(stabilizeWeight, history.valid ? 1f : 0f, Mathf.Max(0f, PurrRenderFeatures.depthOfFieldStabilizationMargin),
                        Mathf.Clamp(PurrRenderFeatures.depthOfFieldStabilizationStill, 0f, 0.98f));
                    data.historyPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.a : history.b);
                    data.historyCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.b : history.a);
                    history.aIsCurrent = !history.aIsCurrent;
                    history.valid = true;
                    builder.UseTexture(data.historyPrev, AccessFlags.Read);
                    builder.UseTexture(data.historyCurr, AccessFlags.Write);
                    data.motion = resourceData.motionVectorColor;
                    builder.UseTexture(data.motion, AccessFlags.Read);
                    var combinedDesc = new TextureDesc(size.x, size.y)
                    { format = dstDesc.format, enableRandomWrite = true, name = "PURR DoF Combined" };
                    data.combined = builder.CreateTransientTexture(combinedDesc);
                }

                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) => Execute(d, CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd)));
            }

            resourceData.cameraColor = destination;
        }

        static void Execute(PassData d, CommandBuffer cmd)
        {
            var cs = d.cs;
            cmd.SetComputeVectorParam(cs, s_LensId, d.lens);
            cmd.SetComputeVectorParam(cs, s_ManualId, d.manual);
            cmd.SetComputeVectorParam(cs, s_LimitsId, d.limits);
            cmd.SetComputeVectorParam(cs, s_ViewportId, d.viewport);
            cmd.SetComputeVectorParam(cs, s_HalfSizeId, d.halfSize);
            cmd.SetComputeVectorParam(cs, s_SamplingId, d.sampling);
            cmd.SetComputeVectorParam(cs, s_ApertureId, d.aperture);
            cmd.SetComputeVectorParam(cs, s_ZId, d.zParams);
            int hx = (d.half.x + 7) / 8, hy = (d.half.y + 7) / 8;

            using (new ProfilingScope(cmd, s_SetupSampler))
            {
                // colour + CoC at half resolution (pyramid mip 0), mips 1-3, CoC tiles
                cmd.SetComputeTextureParam(cs, d.kSetup, s_InputId, d.source);
                cmd.SetComputeTextureParam(cs, d.kSetup, s_DepthId, d.depth);
                cmd.SetComputeTextureParam(cs, d.kSetup, s_OutId, d.pyramid, 0);
                cmd.DispatchCompute(cs, d.kSetup, hx, hy, 1);

                var input = d.half;
                for (int l = 1; l <= 3; ++l)
                {
                    var output = new Vector2Int(Mathf.Max(1, d.half.x >> l), Mathf.Max(1, d.half.y >> l));
                    cmd.SetComputeVectorParam(cs, s_ReduceId, new Vector4(output.x, output.y, input.x, input.y));
                    cmd.SetComputeTextureParam(cs, d.kReduce, s_SrcId, l == 1 ? d.pyramid : d.levels[l - 2]);
                    cmd.SetComputeTextureParam(cs, d.kReduce, s_OutId, d.levels[l - 1]);
                    cmd.DispatchCompute(cs, d.kReduce, (output.x + 7) / 8, (output.y + 7) / 8, 1);
                    cmd.CopyTexture(d.levels[l - 1], 0, 0, d.pyramid, 0, l);
                    input = output;
                }

                cmd.SetComputeTextureParam(cs, d.kTiles, s_PyramidId, d.pyramid);
                cmd.SetComputeTextureParam(cs, d.kTiles, s_TilesOutId, d.tileMax);
                cmd.DispatchCompute(cs, d.kTiles, d.tiles.x, d.tiles.y, 1);
                cmd.SetComputeTextureParam(cs, d.kDilate, s_TilesId, d.tileMax);
                cmd.SetComputeTextureParam(cs, d.kDilate, s_TilesOutId, d.tileDilated);
                cmd.DispatchCompute(cs, d.kDilate, (d.tiles.x + 7) / 8, (d.tiles.y + 7) / 8, 1);
            }

            using (new ProfilingScope(cmd, s_GatherSampler))
            {
                cmd.SetComputeTextureParam(cs, d.kGather, s_PyramidId, d.pyramid);
                cmd.SetComputeTextureParam(cs, d.kGather, s_TilesId, d.tileDilated);
                cmd.SetComputeTextureParam(cs, d.kGather, s_OutId, d.bg);
                cmd.SetComputeTextureParam(cs, d.kGather, s_Out2Id, d.fg);
                cmd.DispatchCompute(cs, d.kGather, hx, hy, 1);

                cmd.SetComputeTextureParam(cs, d.kFilter, s_BgId, d.bg);
                cmd.SetComputeTextureParam(cs, d.kFilter, s_FgId, d.fg);
                cmd.SetComputeTextureParam(cs, d.kFilter, s_OutId, d.bgFiltered);
                cmd.SetComputeTextureParam(cs, d.kFilter, s_Out2Id, d.fgFiltered);
                cmd.DispatchCompute(cs, d.kFilter, hx, hy, 1);
            }

            using (new ProfilingScope(cmd, s_CombineSampler))
            {
                cmd.SetComputeTextureParam(cs, d.kCombine, s_InputId, d.source);
                cmd.SetComputeTextureParam(cs, d.kCombine, s_DepthId, d.depth);
                cmd.SetComputeTextureParam(cs, d.kCombine, s_BgId, d.bgFiltered);
                cmd.SetComputeTextureParam(cs, d.kCombine, s_FgId, d.fgFiltered);
                cmd.SetComputeTextureParam(cs, d.kCombine, s_OutputId, d.stabilizeOn ? d.combined : d.destination);
                cmd.DispatchCompute(cs, d.kCombine, (d.size.x + 7) / 8, (d.size.y + 7) / 8, 1);

                if (d.stabilizeOn)
                {
                    cmd.SetComputeVectorParam(cs, s_StabilizeId, d.stabilize);
                    cmd.SetComputeTextureParam(cs, d.kStabilize, s_DepthId, d.depth);
                    cmd.SetComputeTextureParam(cs, d.kStabilize, s_ResultId, d.combined);
                    cmd.SetComputeTextureParam(cs, d.kStabilize, s_HistoryId, d.historyPrev);
                    cmd.SetComputeTextureParam(cs, d.kStabilize, s_MotionId, d.motion);
                    cmd.SetComputeTextureParam(cs, d.kStabilize, s_OutputId, d.destination);
                    cmd.SetComputeTextureParam(cs, d.kStabilize, s_HistoryOutId, d.historyCurr);
                    cmd.DispatchCompute(cs, d.kStabilize, (d.size.x + 7) / 8, (d.size.y + 7) / 8, 1);
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: volume settings of PURR Ray-Traced Ambient Occlusion - HDRP's RTAO on URP: per pixel, cosine-distributed rays over
    /// the surface's hemisphere through PURR's ray tracing scene, occluded within the radius, accumulated over frames and
    /// filtered, in the slot of URP's SSAO (_ScreenSpaceOcclusionTexture) - instead of PURR HBAO and URP's SSAO where it runs:
    /// the occlusion of what the screen does not show (behind and off screen) too. Needs DX12 and a GPU with ray tracing.
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrRayTracing.png")]
    [Serializable, VolumeComponentMenu("PURR/Ray-Traced Ambient Occlusion")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrRtao : VolumeComponent
    {
        [Tooltip("Ray-traced ambient occlusion in this volume (instead of PURR HBAO / URP's SSAO).")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Strength of the occlusion (the visibility is raised to this power).")]
        public ClampedFloatParameter intensity = new ClampedFloatParameter(1f, 0f, 4f);

        [Tooltip("How much the occlusion also darkens direct light (as PURR HBAO's).")]
        public ClampedFloatParameter directLightingStrength = new ClampedFloatParameter(0.2f, 0f, 1f);

        [Tooltip("Ray length (m): occluders farther than this do not count.")]
        public ClampedFloatParameter radius = new ClampedFloatParameter(1f, 0.05f, 10f);

        [Tooltip("Rays per pixel and frame.")]
        public ClampedIntParameter rayCount = new ClampedIntParameter(2, 1, 16);

        [Tooltip("Offset (m per metre of distance, plus 1 m) of the rays' start along the surface normal.")]
        public ClampedFloatParameter normalBias = new ClampedFloatParameter(0.005f, 0f, 0.05f);

        [Tooltip("The previous frames' share (temporal accumulation).")]
        public ClampedFloatParameter temporalAccumulation = new ClampedFloatParameter(0.9f, 0f, 0.98f);

        [Tooltip("Rays for every pixel. Off (HDRP's default): for one pixel of each 2 x 2 block (a quarter of the rays), brought back to every pixel by depth (joint bilateral upsampling).")]
        public BoolParameter fullResolution = new BoolParameter(false);

        /// <summary>Whether it runs.</summary>
        public bool IsActive() => enable.value && intensity.value > 0f;
    }

    /// <summary>PURR Ray-Traced Ambient Occlusion's pass (see <see cref="PurrRtao"/>), PurrRtShadows.compute's AO kernels.</summary>
    sealed class PurrRtaoPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Ray-Traced Ambient Occlusion");
        static readonly int s_SsaoTextureId = Shader.PropertyToID("_ScreenSpaceOcclusionTexture");
        static readonly int s_AmbientOcclusionParamId = Shader.PropertyToID("_AmbientOcclusionParam");

        static class Ids
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrRtsDepth");
            public static readonly int Normals = Shader.PropertyToID("_PurrRtsNormals");
            public static readonly int Input = Shader.PropertyToID("_PurrRtsInput");
            public static readonly int History = Shader.PropertyToID("_PurrRtsHistory");
            public static readonly int Output = Shader.PropertyToID("_PurrRtsOutput");
            public static readonly int Final = Shader.PropertyToID("_PurrRtsFinal");
            public static readonly int Size = Shader.PropertyToID("_PurrRtsSize");
            public static readonly int Full = Shader.PropertyToID("_PurrRtsFull");
            public static readonly int Blur = Shader.PropertyToID("_PurrRtsBlur");
            public static readonly int Proj = Shader.PropertyToID("_PurrRtsProj");
            public static readonly int Z = Shader.PropertyToID("_PurrRtsZ");
            public static readonly int Camera = Shader.PropertyToID("_PurrRtsCamera");
            public static readonly int ViewToWorld = Shader.PropertyToID("_PurrRtsViewToWorld");
            public static readonly int Reproject = Shader.PropertyToID("_PurrRtsReproject");
            public static readonly int Params = Shader.PropertyToID("_PurrRtsParams");
            public static readonly int Ao = Shader.PropertyToID("_PurrRtsAo");
        }

        sealed class History
        {
            public RTHandle a, b;
            public bool aIsCurrent, valid;
            public Matrix4x4 prevViewProj;
            public int width, height, frame;

            public void Release()
            {
                a?.Release();
                b?.Release();
                a = b = null;
            }
        }

        static readonly Dictionary<Camera, History> s_Histories = new Dictionary<Camera, History>();
        static readonly List<Camera> s_Dead = new List<Camera>();

        ComputeShader m_Shader;
        int m_KTrace, m_KTemporal, m_KBlur, m_KFinal, m_KUpsample;
        PurrRtao m_Settings;

        public PurrRtaoPass()
        {
            profilingSampler = s_Sampler;
        }

        internal bool Setup(ComputeShader shader, PurrRtao settings)
        {
            if (shader == null)
                return false;
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_KTrace = shader.FindKernel("TraceAO");
                m_KTemporal = shader.FindKernel("Temporal");
                m_KBlur = shader.FindKernel("Blur");
                m_KFinal = shader.FindKernel("FinalAO");
                m_KUpsample = shader.FindKernel("Upsample");
            }
            m_Settings = settings;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
            return true;
        }

        internal static void Cleanup()
        {
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
        }

        static History HistoryFor(Camera camera, int width, int height)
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
            if (h.a == null || h.width != width || h.height != height)
            {
                h.Release();
                h.a = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, filterMode: FilterMode.Bilinear, name: "PURR RTAO History A " + camera.name);
                h.b = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, filterMode: FilterMode.Bilinear, name: "PURR RTAO History B " + camera.name);
                h.width = width;
                h.height = height;
                h.valid = false;
            }
            return h;
        }

        class PassData
        {
            public ComputeShader cs;
            public int kTrace, kTemporal, kBlur, kFinal, kUpsample, width, height, traceWidth, traceHeight;
            public bool half;
            public TextureHandle depth, normals, historyPrev, historyCurr, temp, temp2, full, final;
            public Vector4 size, fullSize, proj, z, camera, parameters, ao;
            public Matrix4x4 viewToWorld, reproject;
        }

        class GlobalsData
        {
            public float directLightingStrength;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            TextureHandle depth = resourceData.cameraDepthTexture, normals = resourceData.cameraNormalsTexture;
            var s = m_Settings;
            PurrRtScene.Request();
            if (m_Shader == null || s == null || !depth.IsValid() || !normals.IsValid() || !PurrRtScene.Ready)
                return;
            var camera = cameraData.camera;
            int w = cameraData.cameraTargetDescriptor.width, h = cameraData.cameraTargetDescriptor.height;
            // half resolution: the trace, history and filter on a w/2 x h/2 grid (HistoryFor's size), then upsampled
            bool half = !s.fullResolution.value;
            int tw = half ? (w + 1) / 2 : w, th = half ? (h + 1) / 2 : h;
            var history = HistoryFor(camera, tw, th);

            var proj = camera.projectionMatrix;
            var view = camera.worldToCameraMatrix;
            var cameraPos = camera.transform.position;
            var reproject = history.prevViewProj * Matrix4x4.Translate(cameraPos);
            bool historyOk = history.valid;
            history.prevViewProj = proj * view;
            history.valid = true;
            int frame = history.frame = (history.frame + 1) & 1023;
            float near = camera.nearClipPlane, far = camera.farClipPlane;
            Vector4 zParams = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);

            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Ray-Traced Ambient Occlusion", out var data, s_Sampler))
            {
                data.cs = m_Shader;
                data.kTrace = m_KTrace;
                data.kTemporal = m_KTemporal;
                data.kBlur = m_KBlur;
                data.kFinal = m_KFinal;
                data.kUpsample = m_KUpsample;
                data.width = w;
                data.height = h;
                data.traceWidth = tw;
                data.traceHeight = th;
                data.half = half;
                data.size = new Vector4(tw, th, frame, s.rayCount.value);
                data.fullSize = new Vector4(w, h, half ? 2f : 1f, 0f);
                data.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / Mathf.Abs(proj.m11), far, 0f);
                data.z = zParams;
                data.camera = new Vector4(cameraPos.x, cameraPos.y, cameraPos.z, s.radius.value);
                data.viewToWorld = camera.cameraToWorldMatrix;
                data.reproject = reproject;
                data.parameters = new Vector4(historyOk ? s.temporalAccumulation.value : 0f, 0f, 8f, s.normalBias.value);
                data.ao = new Vector4(s.radius.value, s.intensity.value, 0f, 0f);
                data.depth = depth;
                data.normals = normals;
                data.historyPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.a : history.b);
                data.historyCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.b : history.a);
                history.aIsCurrent = !history.aIsCurrent;
                var desc = new TextureDesc(tw, th) { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR RTAO Temp" };
                data.temp = builder.CreateTransientTexture(desc);
                desc.name = "PURR RTAO Temp 2";
                data.temp2 = builder.CreateTransientTexture(desc);
                if (half)
                    data.full = builder.CreateTransientTexture(new TextureDesc(w, h) { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR RTAO Full" });
                var finalFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.LoadStore) ? GraphicsFormat.R8_UNorm : GraphicsFormat.R16_SFloat;
                data.final = renderGraph.CreateTexture(new TextureDesc(w, h) { format = finalFormat, enableRandomWrite = true, filterMode = FilterMode.Bilinear, name = "_ScreenSpaceOcclusionTexture" });
                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(normals, AccessFlags.Read);
                builder.UseTexture(data.historyPrev, AccessFlags.Read);
                builder.UseTexture(data.historyCurr, AccessFlags.ReadWrite);
                builder.UseTexture(data.final, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(data.final, s_SsaoTextureId);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                resourceData.ssaoTexture = data.final;
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.cs;
                    cmd.SetComputeVectorParam(cs, Ids.Size, d.size);
                    cmd.SetComputeVectorParam(cs, Ids.Full, d.fullSize);
                    cmd.SetComputeVectorParam(cs, Ids.Blur, Vector4.zero); // the shadows' penumbra-aware blur off (the same shader)
                    cmd.SetComputeVectorParam(cs, Ids.Proj, d.proj);
                    cmd.SetComputeVectorParam(cs, Ids.Z, d.z);
                    cmd.SetComputeVectorParam(cs, Ids.Camera, d.camera);
                    cmd.SetComputeMatrixParam(cs, Ids.ViewToWorld, d.viewToWorld);
                    cmd.SetComputeMatrixParam(cs, Ids.Reproject, d.reproject);
                    cmd.SetComputeVectorParam(cs, Ids.Params, d.parameters);
                    cmd.SetComputeVectorParam(cs, Ids.Ao, d.ao);
                    int gx = (d.traceWidth + 7) / 8, gy = (d.traceHeight + 7) / 8;

                    // trace -> temporal (the history) -> blur x -> blur y (-> upsampled to every pixel) -> visibility ^ intensity
                    PurrRtScene.Bind(cmd, cs, d.kTrace);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Depth, (RTHandle)d.depth);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Normals, (RTHandle)d.normals);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Output, (RTHandle)d.temp);
                    cmd.DispatchCompute(cs, d.kTrace, gx, gy, 1);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.Input, (RTHandle)d.temp);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.History, (RTHandle)d.historyPrev);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.Output, (RTHandle)d.historyCurr);
                    cmd.DispatchCompute(cs, d.kTemporal, gx, gy, 1);
                    cmd.SetComputeVectorParam(cs, Ids.Params, new Vector4(d.parameters.x, 0f, d.parameters.z, d.parameters.w));
                    cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Input, (RTHandle)d.historyCurr);
                    cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Output, (RTHandle)d.temp);
                    cmd.DispatchCompute(cs, d.kBlur, gx, gy, 1);
                    cmd.SetComputeVectorParam(cs, Ids.Params, new Vector4(d.parameters.x, 1f, d.parameters.z, d.parameters.w));
                    cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Input, (RTHandle)d.temp);
                    cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Output, (RTHandle)d.temp2);
                    cmd.DispatchCompute(cs, d.kBlur, gx, gy, 1);
                    if (d.half)
                    {
                        cmd.SetComputeTextureParam(cs, d.kUpsample, Ids.Depth, (RTHandle)d.depth);
                        cmd.SetComputeTextureParam(cs, d.kUpsample, Ids.Input, (RTHandle)d.temp2);
                        cmd.SetComputeTextureParam(cs, d.kUpsample, Ids.Output, (RTHandle)d.full);
                        cmd.DispatchCompute(cs, d.kUpsample, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                    }
                    // FinalAO runs on every pixel (its bounds: _PurrRtsSize)
                    cmd.SetComputeVectorParam(cs, Ids.Size, new Vector4(d.width, d.height, d.size.z, d.size.w));
                    cmd.SetComputeTextureParam(cs, d.kFinal, Ids.Input, d.half ? (RTHandle)d.full : (RTHandle)d.temp2);
                    cmd.SetComputeTextureParam(cs, d.kFinal, Ids.Final, (RTHandle)d.final);
                    cmd.DispatchCompute(cs, d.kFinal, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                });
            }

            // the lighting samples it as URP's SSAO texture (as PURR HBAO)
            using (var builder = renderGraph.AddUnsafePass<GlobalsData>("PURR RTAO Globals", out var g, s_Sampler))
            {
                g.directLightingStrength = s.directLightingStrength.value;
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (GlobalsData d, UnsafeGraphContext ctx) =>
                {
                    ctx.cmd.SetKeyword(ShaderGlobalKeywords.ScreenSpaceOcclusion, true);
                    ctx.cmd.SetGlobalVector(s_AmbientOcclusionParamId, new Vector4(1f, 0f, 0f, d.directLightingStrength));
                });
            }
        }

        public override void OnCameraCleanup(CommandBuffer cmd)
        {
            cmd.SetKeyword(ShaderGlobalKeywords.ScreenSpaceOcclusion, false);
        }
    }
}

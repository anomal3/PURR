using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR HBAO's quality: the project's (PURR render features), a preset, or the volume's own sample settings.</summary>
    public enum PurrHbaoQualityMode
    {
        /// <summary>The project's quality (Project Settings > Graphics > URP > PURR).</summary>
        Project,
        /// <summary>2 directions x 4 steps, half resolution.</summary>
        Low,
        /// <summary>3 directions x 5 steps, half resolution.</summary>
        Medium,
        /// <summary>4 directions x 6 steps, half resolution.</summary>
        High,
        /// <summary>4 directions x 6 steps, full resolution.</summary>
        Ultra,
        /// <summary>8 directions x 12 steps, full resolution (shots).</summary>
        Cinematic,
        /// <summary>The volume's own settings below.</summary>
        Custom,
    }

    /// <summary>A <see cref="PurrHbaoQualityMode"/> volume parameter.</summary>
    [Serializable]
    public sealed class PurrHbaoQualityParameter : VolumeParameter<PurrHbaoQualityMode>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrHbaoQualityParameter(PurrHbaoQualityMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR: volume settings of PURR HBAO - the HDRP fork's horizon-based ambient occlusion (own implementation after
    /// L. Bavoil, M. Sainz, R. Dimitrov, "Image-Space Horizon-Based Ambient Occlusion", SIGGRAPH 2008 talk: per pixel, the
    /// highest horizon above the surface's tangent plane in several screen directions, attenuated with the distance) in the
    /// slot of URP's SSAO: URP's lighting darkens indirect light (PURR GI, the sky, reflections) with it, and the direct light
    /// by the Direct Lighting Strength. Filtered by PURR itself (bilateral blur, temporal accumulation, depth-aware upsample).
    /// Where it is on, the renderer's Screen Space Ambient Occlusion feature steps aside.
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/HBAO")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrShadows.png")]
    public sealed class PurrHbao : VolumeComponent
    {
        [Tooltip("Horizon-based ambient occlusion instead of URP's screen-space ambient occlusion.")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Samples and resolution: the project's quality (Project Settings > Graphics > URP > PURR), a preset, or Custom (the settings below).")]
        public PurrHbaoQualityParameter quality = new PurrHbaoQualityParameter(PurrHbaoQualityMode.Project);

        [Tooltip("Strength of the occlusion (the visibility is raised to this power).")]
        public ClampedFloatParameter intensity = new ClampedFloatParameter(1.25f, 0f, 4f);

        [Tooltip("How much the occlusion also darkens direct light (0: indirect light only, as in UE5 / HDRP; 1: the whole lit image, like an HBAO post effect).")]
        public ClampedFloatParameter directLightingStrength = new ClampedFloatParameter(0.2f, 0f, 1f);

        [Tooltip("World-space radius of the occlusion (m): occluders farther than this from the pixel do not count.")]
        public ClampedFloatParameter radius = new ClampedFloatParameter(1f, 0.05f, 5f);

        [Tooltip("Custom quality: largest radius on screen (pixels at 1080p; scaled with the resolution): keeps the cost bounded close to the camera.")]
        public ClampedIntParameter maxRadiusInPixels = new ClampedIntParameter(128, 16, 512);

        [Tooltip("Custom quality: screen directions per pixel and frame (rotated per pixel and per frame; the temporal filter accumulates them).")]
        public ClampedIntParameter directionCount = new ClampedIntParameter(4, 1, 8);

        [Tooltip("Custom quality: samples per direction.")]
        public ClampedIntParameter stepCount = new ClampedIntParameter(6, 2, 16);

        [Tooltip("Horizon angle ignored above the tangent plane (degrees): hides the facets of coarse geometry.")]
        public ClampedFloatParameter angleBias = new ClampedFloatParameter(8f, 0f, 40f);

        [Tooltip("Custom quality: full resolution (sharper contact occlusion); off: half resolution with a depth-aware upsample.")]
        public BoolParameter fullResolution = new BoolParameter(false);

        [Tooltip("Accumulate over frames (the history reprojected with the camera's motion).")]
        public BoolParameter temporalAccumulation = new BoolParameter(true);

        [Tooltip("Depth sharpness of the spatial filter (higher: keeps more detail across depth edges).")]
        public ClampedFloatParameter blurSharpness = new ClampedFloatParameter(0.1f, 0f, 1f);
    }

    /// <summary>PURR HBAO's pass (Shaders/PURR/Resources/PurrHbao.compute): the result is URP's SSAO texture.</summary>
    sealed class PurrHbaoPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR HBAO");
        static readonly int s_SsaoTextureId = Shader.PropertyToID("_ScreenSpaceOcclusionTexture");
        static readonly int s_AmbientOcclusionParamId = Shader.PropertyToID("_AmbientOcclusionParam");
        static readonly int s_DepthId = Shader.PropertyToID("_PurrHbaoDepth");
        static readonly int s_InputId = Shader.PropertyToID("_PurrHbaoInput");
        static readonly int s_HistoryId = Shader.PropertyToID("_PurrHbaoHistory");
        static readonly int s_OutputId = Shader.PropertyToID("_PurrHbaoOutput");
        static readonly int s_FinalId = Shader.PropertyToID("_PurrHbaoFinal");
        static readonly int s_SizeId = Shader.PropertyToID("_PurrHbaoSize");
        static readonly int s_ProjId = Shader.PropertyToID("_PurrHbaoProj");
        static readonly int s_ZId = Shader.PropertyToID("_PurrHbaoZ");
        static readonly int s_Params0Id = Shader.PropertyToID("_PurrHbaoParams0");
        static readonly int s_Params1Id = Shader.PropertyToID("_PurrHbaoParams1");
        static readonly int s_Params2Id = Shader.PropertyToID("_PurrHbaoParams2");
        static readonly int s_ReprojectId = Shader.PropertyToID("_PurrHbaoReproject");

        struct Samples
        {
            public int directions, steps, maxRadiusInPixels;
            public bool fullResolution;
        }

        // per camera: the accumulated history (ping-pong) and the previous frame's camera
        sealed class History
        {
            public RTHandle a, b;
            public bool aIsCurrent, valid;
            public Matrix4x4 prevProj, prevWorldToCamera;
            public uint frame;
            public int width, height;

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
        LocalKeyword m_HalfResKeyword;
        int m_KHbao, m_KBlur, m_KTemporal, m_KFinal;
        PurrHbao m_Settings;

        public PurrHbaoPass()
        {
            profilingSampler = s_Sampler;
        }

        internal bool Setup(ComputeShader shader, PurrHbao settings)
        {
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_HalfResKeyword = new LocalKeyword(shader, "PURR_HBAO_HALF_RES");
                m_KHbao = shader.FindKernel("Hbao");
                m_KBlur = shader.FindKernel("Blur");
                m_KTemporal = shader.FindKernel("Temporal");
                m_KFinal = shader.FindKernel("Final");
            }
            m_Settings = settings;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            return true;
        }

        static Samples QualitySamples(PurrHbao s)
        {
            var mode = s.quality.value;
            if (mode == PurrHbaoQualityMode.Custom)
                return new Samples { directions = s.directionCount.value, steps = s.stepCount.value, maxRadiusInPixels = s.maxRadiusInPixels.value, fullResolution = s.fullResolution.value };
            var q = mode == PurrHbaoQualityMode.Project ? PurrRenderFeatures.Current.hbaoQuality : (PurrQuality)((int)mode - 1);
            switch (q)
            {
                case PurrQuality.Low: return new Samples { directions = 2, steps = 4, maxRadiusInPixels = 64, fullResolution = false };
                case PurrQuality.Medium: return new Samples { directions = 3, steps = 5, maxRadiusInPixels = 96, fullResolution = false };
                case PurrQuality.Ultra: return new Samples { directions = 4, steps = 6, maxRadiusInPixels = 128, fullResolution = true };
                case PurrQuality.Cinematic: return new Samples { directions = 8, steps = 12, maxRadiusInPixels = 256, fullResolution = true };
                default: return new Samples { directions = 4, steps = 6, maxRadiusInPixels = 128, fullResolution = false };
            }
        }

        History HistoryFor(Camera camera, int width, int height)
        {
            if (!s_Histories.TryGetValue(camera, out var h))
                s_Histories[camera] = h = new History();
            if (h.a == null || h.width != width || h.height != height)
            {
                h.Release();
                h.a = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16_SFloat, enableRandomWrite: true, filterMode: FilterMode.Bilinear, name: "PURR HBAO History A " + camera.name);
                h.b = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16_SFloat, enableRandomWrite: true, filterMode: FilterMode.Bilinear, name: "PURR HBAO History B " + camera.name);
                h.width = width;
                h.height = height;
                h.valid = false;
            }
            return h;
        }

        internal static void Cleanup()
        {
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
        }

        static void PruneHistories()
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
        }

        class PassData
        {
            public ComputeShader cs;
            public LocalKeyword halfRes;
            public bool half;
            public int kHbao, kBlur, kTemporal, kFinal;
            public TextureHandle depth, a, b, historyPrev, historyCurr, final;
            public Vector4 size, proj, z, params0, params1, params2;
            public Matrix4x4 reproject;
            public float blurSharpness;
            public int runW, runH, fullW, fullH;
        }

        class GlobalsData
        {
            public float directLightingStrength;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            if (m_Shader == null || m_Settings == null || !depth.IsValid())
                return;
            var camera = cameraData.camera;
            var s = m_Settings;
            var samples = QualitySamples(s);
            int fullW = cameraData.cameraTargetDescriptor.width, fullH = cameraData.cameraTargetDescriptor.height;
            bool half = !samples.fullResolution;
            int runW = half ? (fullW + 1) / 2 : fullW, runH = half ? (fullH + 1) / 2 : fullH;

            PruneHistories();
            var history = HistoryFor(camera, runW, runH);
            bool temporal = s.temporalAccumulation.value;

            // the camera: view-space reconstruction (x / y per NDC unit at depth 1) and the reprojection into the previous frame
            var proj = camera.projectionMatrix; // unjittered, OpenGL convention (the texture's rows are bottom-up)
            var worldToCamera = camera.worldToCameraMatrix;
            var flipZ = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)); // PURR HBAO's view space: z forward
            var reproject = history.prevProj * history.prevWorldToCamera * worldToCamera.inverse * flipZ;
            bool historyOk = temporal && history.valid && !camera.orthographic;
            history.prevProj = proj;
            history.prevWorldToCamera = worldToCamera;
            history.valid = true;
            uint frame = temporal ? history.frame++ : 0u;

            float near = camera.nearClipPlane, far = camera.farClipPlane;
            // _ZBufferParams: linear eye depth = 1 / (z * d + w)
            Vector4 zParams = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);

            float focal = Mathf.Abs(proj.m11);
            float maxRadius = samples.maxRadiusInPixels * runH / 1080f;
            float sinBias = Mathf.Sin(s.angleBias.value * Mathf.Deg2Rad);
            float radius = s.radius.value;

            using (var builder = renderGraph.AddComputePass<PassData>("PURR HBAO", out var data, s_Sampler))
            {
                data.cs = m_Shader;
                data.halfRes = m_HalfResKeyword;
                data.half = half;
                data.kHbao = m_KHbao;
                data.kBlur = m_KBlur;
                data.kTemporal = m_KTemporal;
                data.kFinal = m_KFinal;
                data.runW = runW;
                data.runH = runH;
                data.fullW = fullW;
                data.fullH = fullH;
                data.size = new Vector4(runW, runH, fullW, fullH);
                data.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / focal, 0.5f * runH * focal, maxRadius);
                data.z = zParams;
                data.params0 = new Vector4(radius, 1f / (radius * radius), sinBias, 1f / Mathf.Max(1f - sinBias, 1e-3f));
                // per-frame rotation and step offset (golden-ratio sequences): the temporal filter accumulates the pattern
                data.params1 = new Vector4(samples.directions, samples.steps, (frame * 0.618034f) % 1f, (frame * 0.754878f) % 1f);
                data.blurSharpness = Mathf.Lerp(2f, 40f, s.blurSharpness.value);
                data.params2 = new Vector4(0f, data.blurSharpness, historyOk ? 0.9f : 0f, s.intensity.value);
                data.reproject = reproject;

                var runDesc = new TextureDesc(runW, runH) { format = GraphicsFormat.R16G16_SFloat, enableRandomWrite = true, name = "PURR HBAO A" };
                data.a = renderGraph.CreateTexture(runDesc);
                runDesc.name = "PURR HBAO B";
                data.b = renderGraph.CreateTexture(runDesc);
                var finalFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.LoadStore) ? GraphicsFormat.R8_UNorm : GraphicsFormat.R16_SFloat;
                data.final = renderGraph.CreateTexture(new TextureDesc(fullW, fullH) { format = finalFormat, enableRandomWrite = true, filterMode = FilterMode.Bilinear, name = "_ScreenSpaceOcclusionTexture" });
                data.historyPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.a : history.b);
                data.historyCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.b : history.a);
                history.aIsCurrent = !history.aIsCurrent;
                data.depth = depth;

                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(data.a, AccessFlags.ReadWrite);
                builder.UseTexture(data.b, AccessFlags.ReadWrite);
                builder.UseTexture(data.historyPrev, AccessFlags.Read);
                builder.UseTexture(data.historyCurr, AccessFlags.Write);
                builder.UseTexture(data.final, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(data.final, s_SsaoTextureId);
                builder.AllowGlobalStateModification(true); // the compute shader's resolution keyword
                builder.AllowPassCulling(false);
                resourceData.ssaoTexture = data.final;
                builder.SetRenderFunc(static (PassData d, ComputeGraphContext ctx) =>
                {
                    var cmd = ctx.cmd;
                    var cs = d.cs;
                    cmd.SetKeyword(cs, d.halfRes, d.half);
                    cmd.SetComputeVectorParam(cs, s_SizeId, d.size);
                    cmd.SetComputeVectorParam(cs, s_ProjId, d.proj);
                    cmd.SetComputeVectorParam(cs, s_ZId, d.z);
                    cmd.SetComputeVectorParam(cs, s_Params0Id, d.params0);
                    cmd.SetComputeVectorParam(cs, s_Params1Id, d.params1);
                    cmd.SetComputeMatrixParam(cs, s_ReprojectId, d.reproject);
                    int gx = (d.runW + 7) / 8, gy = (d.runH + 7) / 8;

                    cmd.SetComputeTextureParam(cs, d.kHbao, s_DepthId, d.depth);
                    cmd.SetComputeTextureParam(cs, d.kHbao, s_OutputId, d.a);
                    cmd.DispatchCompute(cs, d.kHbao, gx, gy, 1);

                    // bilateral blur x (a -> b), y (b -> a)
                    cmd.SetComputeVectorParam(cs, s_Params2Id, new Vector4(0f, d.params2.y, d.params2.z, d.params2.w));
                    cmd.SetComputeTextureParam(cs, d.kBlur, s_InputId, d.a);
                    cmd.SetComputeTextureParam(cs, d.kBlur, s_OutputId, d.b);
                    cmd.DispatchCompute(cs, d.kBlur, gx, gy, 1);
                    cmd.SetComputeVectorParam(cs, s_Params2Id, new Vector4(1f, d.params2.y, d.params2.z, d.params2.w));
                    cmd.SetComputeTextureParam(cs, d.kBlur, s_InputId, d.b);
                    cmd.SetComputeTextureParam(cs, d.kBlur, s_OutputId, d.a);
                    cmd.DispatchCompute(cs, d.kBlur, gx, gy, 1);

                    // temporal (a + previous history -> current history)
                    cmd.SetComputeTextureParam(cs, d.kTemporal, s_InputId, d.a);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, s_HistoryId, d.historyPrev);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, s_OutputId, d.historyCurr);
                    cmd.DispatchCompute(cs, d.kTemporal, gx, gy, 1);

                    // full resolution
                    cmd.SetComputeTextureParam(cs, d.kFinal, s_DepthId, d.depth);
                    cmd.SetComputeTextureParam(cs, d.kFinal, s_InputId, d.historyCurr);
                    cmd.SetComputeTextureParam(cs, d.kFinal, s_FinalId, d.final);
                    cmd.DispatchCompute(cs, d.kFinal, (d.fullW + 7) / 8, (d.fullH + 7) / 8, 1);
                });
            }

            // the lighting samples it as URP's SSAO texture
            using (var builder = renderGraph.AddUnsafePass<GlobalsData>("PURR HBAO Globals", out var g, s_Sampler))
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

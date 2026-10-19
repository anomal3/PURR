using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR: how PURR Ray-Traced Shadows combine with URP's shadow cascades (and VGeo's sun clipmap).</summary>
    public enum PurrRtShadowMode
    {
        /// <summary>The ray-traced shadow alone (HDRP's ray-traced directional shadow).</summary>
        Replace,
        /// <summary>The darker of the ray-traced shadow and the shadow maps.</summary>
        Combine,
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrRtShadowMode"/>.</summary>
    [Serializable]
    public sealed class PurrRtShadowModeParameter : VolumeParameter<PurrRtShadowMode>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrRtShadowModeParameter(PurrRtShadowMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR: volume settings of PURR Ray-Traced Shadows - HDRP's ray-traced directional shadow on URP: per pixel, rays
    /// towards the sun through PURR's ray tracing scene (the scene of PURR GI and PURR Reflections) within the cone of the
    /// sun's angular diameter (Project Settings > Graphics > URP > PURR: Sun Angular Diameter), accumulated over frames and
    /// filtered, in PURR Sun Shadows' screen-space shadow: exact shadows at any distance, contact-hardening penumbrae, no
    /// shadow acne or peter-panning. Opaque objects (forward, Forward+, deferred); transparent ones keep the shadow maps. Needs
    /// DX12 and a GPU with ray tracing.
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrRayTracing.png")]
    [Serializable, VolumeComponentMenu("PURR/Ray-Traced Shadows")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrRtShadows : VolumeComponent
    {
        [Tooltip("Ray-traced shadows of the main light in this volume.")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Replace: the ray-traced shadow alone. Combine: the darker of it and the shadow maps (URP's cascades, VGeo's sun clipmap).")]
        public PurrRtShadowModeParameter mode = new PurrRtShadowModeParameter(PurrRtShadowMode.Replace);

        [Tooltip("Rays per pixel and frame (soft shadows): more, less noise before the denoiser, at a cost.")]
        public ClampedIntParameter rayCount = new ClampedIntParameter(1, 1, 8);

        [Tooltip("Longest shadow ray (m).")]
        public MinFloatParameter maxDistance = new MinFloatParameter(500f, 1f);

        [Tooltip("Offset (m per metre of distance, plus 1 m) of the rays' start along the surface normal.")]
        public ClampedFloatParameter normalBias = new ClampedFloatParameter(0.01f, 0f, 0.1f);

        [Tooltip("Soft shadows: the previous frames' share (temporal accumulation).")]
        public ClampedFloatParameter temporalAccumulation = new ClampedFloatParameter(0.9f, 0f, 0.98f);

        [Tooltip("Soft shadows: the bilateral filter after the accumulation.")]
        public BoolParameter denoise = new BoolParameter(true);

        [Tooltip("Rays for every pixel. Off: for one pixel of each 2 x 2 block (a quarter of the rays), brought back to every pixel by depth (joint bilateral upsampling).")]
        public BoolParameter fullResolution = new BoolParameter(false);

        /// <summary>Whether the shadows run.</summary>
        public bool IsActive() => enable.value;
    }

    /// <summary>PURR Ray-Traced Shadows' pass, before PURR Sun Shadows' resolve (see <see cref="PurrRtShadows"/>).</summary>
    sealed class PurrRtShadowsPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Ray-Traced Shadows");

        static class Ids
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrRtsDepth");
            public static readonly int Normals = Shader.PropertyToID("_PurrRtsNormals");
            public static readonly int Input = Shader.PropertyToID("_PurrRtsInput");
            public static readonly int History = Shader.PropertyToID("_PurrRtsHistory");
            public static readonly int Output = Shader.PropertyToID("_PurrRtsOutput");
            public static readonly int Size = Shader.PropertyToID("_PurrRtsSize");
            public static readonly int Full = Shader.PropertyToID("_PurrRtsFull");
            public static readonly int Blur = Shader.PropertyToID("_PurrRtsBlur");
            public static readonly int Proj = Shader.PropertyToID("_PurrRtsProj");
            public static readonly int Z = Shader.PropertyToID("_PurrRtsZ");
            public static readonly int Camera = Shader.PropertyToID("_PurrRtsCamera");
            public static readonly int ViewToWorld = Shader.PropertyToID("_PurrRtsViewToWorld");
            public static readonly int Reproject = Shader.PropertyToID("_PurrRtsReproject");
            public static readonly int Sun = Shader.PropertyToID("_PurrRtsSun");
            public static readonly int Params = Shader.PropertyToID("_PurrRtsParams");
            // PURR Sun Shadows' resolve
            public static readonly int Texture = Shader.PropertyToID("_PurrRtShadowTexture");
            public static readonly int Mode = Shader.PropertyToID("_PurrRtShadowMode");
        }

        sealed class History
        {
            public RTHandle a, b, final, temp, full; // full: the upsampled result (half resolution only)
            public bool aIsCurrent, valid;
            public Matrix4x4 prevViewProj;
            public int width, height, traceWidth, traceHeight, frame;

            public void Release()
            {
                a?.Release();
                b?.Release();
                final?.Release();
                temp?.Release();
                full?.Release();
                a = b = final = temp = full = null;
            }
        }

        static readonly Dictionary<Camera, History> s_Histories = new Dictionary<Camera, History>();
        static readonly List<Camera> s_Dead = new List<Camera>();

        /// <summary>The ray-traced shadow of the camera being rendered, for PURR Sun Shadows' resolve.</summary>
        internal struct Result
        {
            public bool active;
            public RTHandle texture;
            public float mode; // 1: replace, 2: combine
        }
        internal static Result current;

        ComputeShader m_Shader;
        int m_KTrace, m_KTemporal, m_KBlur, m_KUpsample;
        PurrRtShadows m_Settings;

        public PurrRtShadowsPass()
        {
            profilingSampler = s_Sampler;
        }

        internal bool Setup(ComputeShader shader, PurrRtShadows settings)
        {
            if (shader == null)
                return false;
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_KTrace = shader.FindKernel("Trace");
                m_KTemporal = shader.FindKernel("Temporal");
                m_KBlur = shader.FindKernel("Blur");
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
            current = default;
        }

        static RTHandle Alloc(int w, int h, string name) =>
            RTHandles.Alloc(w, h, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, filterMode: FilterMode.Bilinear,
                wrapMode: TextureWrapMode.Clamp, name: name);

        // width x height: the camera's; traceWidth x traceHeight: the traced grid's (half resolution: half of it)
        static History HistoryFor(Camera camera, int width, int height, int traceWidth, int traceHeight)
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
            if (h.a == null || h.width != width || h.height != height || h.traceWidth != traceWidth || h.traceHeight != traceHeight)
            {
                h.Release();
                h.a = Alloc(traceWidth, traceHeight, "PURR RT Shadows History A " + camera.name);
                h.b = Alloc(traceWidth, traceHeight, "PURR RT Shadows History B " + camera.name);
                h.final = Alloc(traceWidth, traceHeight, "PURR RT Shadows " + camera.name);
                h.temp = Alloc(traceWidth, traceHeight, "PURR RT Shadows Temp " + camera.name);
                if (traceWidth != width || traceHeight != height)
                    h.full = Alloc(width, height, "PURR RT Shadows Full " + camera.name);
                h.width = width;
                h.height = height;
                h.traceWidth = traceWidth;
                h.traceHeight = traceHeight;
                h.valid = false;
            }
            return h;
        }

        class PassData
        {
            public ComputeShader cs;
            public int kTrace, kTemporal, kBlur, kUpsample, width, height, traceWidth, traceHeight;
            public bool soft, denoise, half;
            public TextureHandle depth, normals, historyPrev, historyCurr, final, temp, full;
            public Vector4 size, fullSize, proj, z, camera, sun, parameters;
            public Matrix4x4 viewToWorld, reproject;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            current = default;
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var lightData = frameData.Get<UniversalLightData>();
            TextureHandle depth = resourceData.cameraDepthTexture, normals = resourceData.cameraNormalsTexture;
            var s = m_Settings;
            PurrRtScene.Request();
            if (m_Shader == null || s == null || !depth.IsValid() || !normals.IsValid() || !PurrRtScene.Ready || lightData.mainLightIndex < 0)
                return;
            var camera = cameraData.camera;
            int w = cameraData.cameraTargetDescriptor.width, h = cameraData.cameraTargetDescriptor.height;
            bool half = !s.fullResolution.value;
            int tw = half ? (w + 1) / 2 : w, th = half ? (h + 1) / 2 : h;
            var history = HistoryFor(camera, w, h, tw, th);

            float angularDiameter = PurrRenderFeatures.Current.sunAngularDiameter;
            bool soft = angularDiameter > 0f;
            var proj = camera.projectionMatrix;
            var view = camera.worldToCameraMatrix;
            var cameraPos = camera.transform.position;
            var reproject = history.prevViewProj * Matrix4x4.Translate(cameraPos);
            bool historyOk = history.valid && soft;
            history.prevViewProj = proj * view;
            history.valid = true;
            int frame = history.frame = (history.frame + 1) & 1023;
            float near = camera.nearClipPlane, far = camera.farClipPlane;
            Vector4 zParams = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);
            var sunDir = -(Vector3)lightData.visibleLights[lightData.mainLightIndex].localToWorldMatrix.GetColumn(2);

            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Ray-Traced Shadows", out var data, s_Sampler))
            {
                data.cs = m_Shader;
                data.kTrace = m_KTrace;
                data.kTemporal = m_KTemporal;
                data.kBlur = m_KBlur;
                data.kUpsample = m_KUpsample;
                data.width = w;
                data.height = h;
                data.traceWidth = tw;
                data.traceHeight = th;
                data.soft = soft;
                data.denoise = soft && s.denoise.value;
                data.half = half;
                data.size = new Vector4(tw, th, frame, soft ? s.rayCount.value : 1);
                data.fullSize = new Vector4(w, h, half ? 2f : 1f, 0f);
                data.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / Mathf.Abs(proj.m11), far, Mathf.Tan(angularDiameter * 0.5f * Mathf.Deg2Rad));
                data.z = zParams;
                data.camera = new Vector4(cameraPos.x, cameraPos.y, cameraPos.z, s.maxDistance.value);
                data.viewToWorld = camera.cameraToWorldMatrix;
                data.reproject = reproject;
                data.sun = sunDir;
                data.parameters = new Vector4(historyOk ? s.temporalAccumulation.value : 0f, 0f, 8f, s.normalBias.value);
                data.depth = depth;
                data.normals = normals;
                data.historyPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.a : history.b);
                data.historyCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.b : history.a);
                history.aIsCurrent = !history.aIsCurrent;
                data.final = renderGraph.ImportTexture(history.final);
                data.temp = renderGraph.ImportTexture(history.temp);
                if (half)
                {
                    data.full = renderGraph.ImportTexture(history.full);
                    builder.UseTexture(data.full, AccessFlags.Write);
                }
                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(normals, AccessFlags.Read);
                builder.UseTexture(data.historyPrev, AccessFlags.Read);
                builder.UseTexture(data.historyCurr, AccessFlags.ReadWrite);
                builder.UseTexture(data.final, AccessFlags.ReadWrite);
                builder.UseTexture(data.temp, AccessFlags.ReadWrite);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.cs;
                    cmd.SetComputeVectorParam(cs, Ids.Size, d.size);
                    cmd.SetComputeVectorParam(cs, Ids.Full, d.fullSize);
                    cmd.SetComputeVectorParam(cs, Ids.Blur, new Vector4(1f, 0f, 0f, 0f)); // penumbra-aware
                    cmd.SetComputeVectorParam(cs, Ids.Proj, d.proj);
                    cmd.SetComputeVectorParam(cs, Ids.Z, d.z);
                    cmd.SetComputeVectorParam(cs, Ids.Camera, d.camera);
                    cmd.SetComputeMatrixParam(cs, Ids.ViewToWorld, d.viewToWorld);
                    cmd.SetComputeMatrixParam(cs, Ids.Reproject, d.reproject);
                    cmd.SetComputeVectorParam(cs, Ids.Sun, d.sun);
                    cmd.SetComputeVectorParam(cs, Ids.Params, d.parameters);
                    int gx = (d.traceWidth + 7) / 8, gy = (d.traceHeight + 7) / 8;

                    // hard shadows: the trace is the result; soft: trace -> temporal (the history) -> blur x -> blur y;
                    // half resolution: then upsampled to every pixel
                    PurrRtScene.Bind(cmd, cs, d.kTrace);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Depth, (RTHandle)d.depth);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Normals, (RTHandle)d.normals);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Output, d.soft ? (RTHandle)d.temp : (RTHandle)d.final);
                    cmd.DispatchCompute(cs, d.kTrace, gx, gy, 1);
                    if (d.soft)
                    {
                        cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.Input, (RTHandle)d.temp);
                        cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.History, (RTHandle)d.historyPrev);
                        cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.Output, d.denoise ? (RTHandle)d.historyCurr : (RTHandle)d.final);
                        cmd.DispatchCompute(cs, d.kTemporal, gx, gy, 1);
                        if (!d.denoise)
                            cmd.CopyTexture((RTHandle)d.final, (RTHandle)d.historyCurr);
                        else
                        {
                            cmd.SetComputeVectorParam(cs, Ids.Params, new Vector4(d.parameters.x, 0f, d.parameters.z, d.parameters.w));
                            cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Input, (RTHandle)d.historyCurr);
                            cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Output, (RTHandle)d.temp);
                            cmd.DispatchCompute(cs, d.kBlur, gx, gy, 1);
                            cmd.SetComputeVectorParam(cs, Ids.Params, new Vector4(d.parameters.x, 1f, d.parameters.z, d.parameters.w));
                            cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Input, (RTHandle)d.temp);
                            cmd.SetComputeTextureParam(cs, d.kBlur, Ids.Output, (RTHandle)d.final);
                            cmd.DispatchCompute(cs, d.kBlur, gx, gy, 1);
                        }
                    }
                    if (d.half)
                    {
                        cmd.SetComputeTextureParam(cs, d.kUpsample, Ids.Depth, (RTHandle)d.depth);
                        cmd.SetComputeTextureParam(cs, d.kUpsample, Ids.Input, (RTHandle)d.final);
                        cmd.SetComputeTextureParam(cs, d.kUpsample, Ids.Output, (RTHandle)d.full);
                        cmd.DispatchCompute(cs, d.kUpsample, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                    }
                });
            }

            current = new Result
            {
                active = true,
                texture = half ? history.full : history.final,
                mode = s.mode.value == PurrRtShadowMode.Replace ? 1f : 2f,
            };
        }

        /// <summary>Binds the camera's ray-traced shadow for PURR Sun Shadows' resolve (or switches it off).</summary>
        internal static void Bind(CommandBuffer cmd, in Result r)
        {
            cmd.SetGlobalFloat(Ids.Mode, r.active ? r.mode : 0f);
            if (r.active)
                cmd.SetGlobalTexture(Ids.Texture, r.texture);
        }
    }
}

using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR Reflections' textures of the camera's frame shared by its passes (and depth of field).</summary>
    internal sealed class PurrReflectionsFrameData : ContextItem
    {
        /// <summary>The opaque depth pyramid (atlas, PurrReflections.compute).</summary>
        public TextureHandle pyramid;
        /// <summary>The nearer of the opaque depth and the transparent receivers' (glass) depth: depth of field's depth.</summary>
        public TextureHandle combinedDepth;

        public override void Reset()
        {
            pyramid = TextureHandle.nullHandle;
            combinedDepth = TextureHandle.nullHandle;
        }
    }

    /// <summary>
    /// PURR Reflections (volume component PurrReflections, Shaders/PURR/Resources/PurrReflections.compute): the traced
    /// reflection of opaque pixels right after the depth normals prepass, of the transparent receivers (glass) before the
    /// transparent pass, and the colour history the next frame's screen trace reads (before post-processing).
    /// </summary>
    internal static class PurrReflectionsSystem
    {
        internal static ComputeShader shader;
        internal static int kPyramidCopy, kPyramidReduce, kReflect, kReflectTransparent, kHistory;

        /// <summary>Diagnostics: 1 no screen trace, 2 no scene ray, 4 no shadow ray, 8 no GI at hits, 32 traced pixels red, 64 unlit hits / blue misses, 128 x 20; 256: copies of the transparent receivers' textures (debugTextures).</summary>
        public static int debug;

        /// <summary>Diagnostics (debug 256): what the passes recorded for the last game camera frame.</summary>
        public static string debugState = "";

        /// <summary>Diagnostics (debug 256): debugState of the last 600 game camera frames.</summary>
        public static readonly Queue<string> debugLog = new Queue<string>();

        internal static void DebugFrameDone()
        {
            if ((debug & 256) == 0)
                return;
            debugLog.Enqueue(debugState);
            while (debugLog.Count > 600)
                debugLog.Dequeue();
        }

        /// <summary>Diagnostics (debug 256): the last frame's transparent receivers' normals, depth and traced reflection.</summary>
        public static RenderTexture[] debugTextures = new RenderTexture[3];

        internal static RenderTexture DebugTexture(int i, int width, int height, GraphicsFormat format)
        {
            var rt = debugTextures[i];
            if (rt == null || rt.width != width || rt.height != height || rt.graphicsFormat != format)
            {
                if (rt != null)
                    rt.Release();
                rt = debugTextures[i] = new RenderTexture(width, height, 0, format) { name = "PURR Reflections debug " + i, hideFlags = HideFlags.HideAndDontSave };
                rt.Create();
            }
            return rt;
        }

        internal static class Ids
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrReflDepth");
            public static readonly int Normals = Shader.PropertyToID("_PurrReflNormals");
            public static readonly int SurfaceDepth = Shader.PropertyToID("_PurrReflSurfaceDepth");
            public static readonly int Pyramid = Shader.PropertyToID("_PurrReflPyramid");
            public static readonly int PyramidRead = Shader.PropertyToID("_PurrReflPyramidRead");
            public static readonly int PyramidLevel = Shader.PropertyToID("_PurrReflPyramidLevel");
            public static readonly int PyramidMips = Shader.PropertyToID("_PurrReflPyramidMips");
            public static readonly int History = Shader.PropertyToID("_PurrReflHistory");
            public static readonly int HistoryOut = Shader.PropertyToID("_PurrReflHistoryOut");
            public static readonly int Source = Shader.PropertyToID("_PurrReflSource");
            public static readonly int Sky = Shader.PropertyToID("_PurrReflSky");
            public static readonly int SkyHdr = Shader.PropertyToID("_PurrReflSkyHDR");
            public static readonly int Ambient = Shader.PropertyToID("_PurrReflAmbient");
            public static readonly int Output = Shader.PropertyToID("_PurrReflOutput");
            public static readonly int CombinedDepth = Shader.PropertyToID("_PurrReflCombinedDepth");
            public static readonly int Size = Shader.PropertyToID("_PurrReflSize");
            public static readonly int Params0 = Shader.PropertyToID("_PurrReflParams0");
            public static readonly int Params1 = Shader.PropertyToID("_PurrReflParams1");
            public static readonly int Params2 = Shader.PropertyToID("_PurrReflParams2");
            public static readonly int Exposure = Shader.PropertyToID("_PurrReflExposure");
            public static readonly int SunDir = Shader.PropertyToID("_PurrReflSunDir");
            public static readonly int SunRadiance = Shader.PropertyToID("_PurrReflSunRadiance");
            public static readonly int ViewProj = Shader.PropertyToID("_PurrReflViewProj");
            public static readonly int InvViewProj = Shader.PropertyToID("_PurrReflInvViewProj");
            public static readonly int PrevViewProj = Shader.PropertyToID("_PurrReflPrevViewProj");
            public static readonly int Camera = Shader.PropertyToID("_PurrReflCamera");
            public static readonly int Debug = Shader.PropertyToID("_PurrReflDebug");
            // the lighting's globals (ShaderLibrary/PURR/PurrReflections.hlsl, PurrAntiFlicker.hlsl)
            public static readonly int ReflectionTexture = Shader.PropertyToID("_PurrReflectionTexture");
            public static readonly int ReflectionTransparentTexture = Shader.PropertyToID("_PurrReflectionTransparentTexture");
            public static readonly int ReflectionTransparentDepth = Shader.PropertyToID("_PurrReflectionTransparentDepth");
            public static readonly int ReflParams = Shader.PropertyToID("_PurrReflParams");
            public static readonly int SpecularAA = Shader.PropertyToID("_PurrSpecularAA");
        }

        // the colour history of a camera: last frame's colour before post-processing (physical radiance) with mips
        internal sealed class History
        {
            public RTHandle color;
            public Matrix4x4 viewProj;
            public int width, height, mips;
            public bool valid;
        }

        static readonly Dictionary<Camera, History> s_Histories = new Dictionary<Camera, History>();
        static readonly List<Camera> s_Dead = new List<Camera>();
        static GraphicsBuffer s_Ambient;

        internal static bool Load()
        {
            if (shader != null)
                return true;
            if (!SystemInfo.supportsComputeShaders || !PurrRtScene.Supported)
                return false;
            shader = Resources.Load<ComputeShader>("PurrReflections");
            if (shader == null)
                return false;
            kPyramidCopy = shader.FindKernel("PyramidCopy");
            kPyramidReduce = shader.FindKernel("PyramidReduce");
            kReflect = shader.FindKernel("Reflect");
            kReflectTransparent = shader.FindKernel("ReflectTransparent");
            kHistory = shader.FindKernel("History");
            return true;
        }

        /// <summary>
        /// The camera's PURR Reflections when they run for it (game and scene view cameras), else null. Deferred: the opaque
        /// pass's normals input before the GBuffer makes URP draw a depth normals prepass (normal + smoothness), the trace
        /// runs before the GBuffer and its GlobalIllumination() - where URP's deferred path evaluates the reflections - reads it.
        /// </summary>
        internal static PurrReflections SettingsFor(ref RenderingData renderingData, UniversalRenderer renderer)
        {
            var camera = renderingData.cameraData.camera;
            if (!PurrRenderFeatures.Current.reflections || camera.orthographic)
                return null;
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)
                return null;
            if (renderingData.cameraData.renderType != CameraRenderType.Base || renderingData.cameraData.xr.enabled)
                return null;
            var settings = VolumeManager.instance.stack?.GetComponent<PurrReflections>();
            if (settings == null || !settings.enable.value)
                return null;
            return Load() ? settings : null;
        }

        internal static History HistoryFor(Camera camera, int width, int height)
        {
            if (!s_Histories.TryGetValue(camera, out var h))
                s_Histories[camera] = h = new History();
            if (h.color == null || h.width != width || h.height != height)
            {
                h.color?.Release();
                h.mips = Mathf.Min(8, Mathf.FloorToInt(Mathf.Log(Mathf.Max(width, height), 2f)) + 1);
                h.color = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true,
                    useMipMap: true, autoGenerateMips: false, filterMode: FilterMode.Trilinear, wrapMode: TextureWrapMode.Clamp,
                    name: "PURR Reflections History " + camera.name);
                h.width = width;
                h.height = height;
                h.valid = false;
            }
            return h;
        }

        /// <summary>Histories of destroyed cameras released.</summary>
        internal static void Prune()
        {
            s_Dead.Clear();
            foreach (var kv in s_Histories)
                if (kv.Key == null)
                    s_Dead.Add(kv.Key);
            foreach (var c in s_Dead)
            {
                s_Histories[c].color?.Release();
                s_Histories.Remove(c);
            }
        }

        internal static void Cleanup()
        {
            foreach (var h in s_Histories.Values)
                h.color?.Release();
            s_Histories.Clear();
            s_Ambient?.Release();
            s_Ambient = null;
            for (int i = 0; i < debugTextures.Length; ++i)
            {
                if (debugTextures[i] != null)
                    CoreUtils.Destroy(debugTextures[i]);
                debugTextures[i] = null;
            }
            shader = null;
        }

#if UNITY_EDITOR
        // a script reload loses the static references: the histories' video memory goes first (PURR GI's lesson)
        [UnityEditor.InitializeOnLoadMethod]
        static void HookReload()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
        }
#endif

        internal static GraphicsBuffer AmbientBuffer()
        {
            s_Ambient ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 7, 16) { name = "PURR Reflections ambient probe" };
            return s_Ambient;
        }

        /// <summary>This frame's view-projection of the camera (jittered: the depth buffer's), as the GPU renders into a texture.</summary>
        internal static Matrix4x4 ViewProjection(UniversalCameraData cameraData) =>
            cameraData.GetGPUProjectionMatrix(true) * cameraData.GetViewMatrix();

        /// <summary>Mip offsets and sizes of the depth pyramid atlas (HDRP's layout): mip 0 at the origin, mip 1 below it, the rest to its right.</summary>
        internal static int PyramidLayout(int width, int height, Vector4[] mips, out Vector2Int atlasSize)
        {
            int count = 0;
            int w = width, h = height;
            int x = 0, y = 0;
            atlasSize = new Vector2Int(width, height);
            while (count < mips.Length)
            {
                mips[count++] = new Vector4(x, y, w, h);
                if (w == 1 && h == 1)
                    break;
                if (count == 1)
                {
                    x = 0;
                    y = height;
                }
                else
                    x += w;
                w = Mathf.Max(1, (w + 1) >> 1);
                h = Mathf.Max(1, (h + 1) >> 1);
                atlasSize.y = Mathf.Max(atlasSize.y, y + h);
                atlasSize.x = Mathf.Max(atlasSize.x, x + w);
            }
            return count;
        }

        // ---- the trace's parameters, shared by the opaque and the transparent pass

        internal sealed class TraceData
        {
            public ComputeShader cs;
            public int kernel;
            public int width, height, debug, pyramidMips;
            public Vector4 params0, params1, params2, exposure, sunDir, sunRadiance, skyHdr, camera;
            public Matrix4x4 viewProj, invViewProj, prevViewProj;
            public readonly Vector4[] mips = new Vector4[16];
            public Texture sky;
            public GraphicsBuffer ambient;
            public TextureHandle depth, normals, surfaceDepth, pyramid, history, output, combinedDepth;
            // the pyramid is built by this pass (the opaque one)
            public bool buildPyramid;
            public int kCopy, kReduce;
        }

        internal static void FillTrace(TraceData d, PurrReflections s, UniversalCameraData cameraData, History history, bool historyValid)
        {
            var camera = cameraData.camera;
            d.cs = shader;
            d.width = cameraData.cameraTargetDescriptor.width;
            d.height = cameraData.cameraTargetDescriptor.height;
            d.debug = debug;
            float n = camera.nearClipPlane, f = camera.farClipPlane;
            float thickness = s.thickness.value;
            float thicknessScale = 1f / (1f + thickness);
            bool screen = s.screenTrace.value && historyValid;
            d.params0 = new Vector4(s.tracedSmoothness.value, s.blendRange.value, s.maxDistance.value, s.maxBrightness.value);
            d.params1 = new Vector4(thicknessScale, -n / (f - n) * (thickness * thicknessScale), screen ? s.screenTraceSteps.value : 0f, 1f / 0.1f);
            float pixelAngle = 2f * Mathf.Tan(0.5f * Mathf.Deg2Rad * camera.fieldOfView) / Mathf.Max(1, d.height);
            d.pyramidMips = PyramidLayout(d.width, d.height, d.mips, out _);
            d.params2 = new Vector4(history.mips - 1, d.pyramidMips - 1, pixelAngle, screen ? 1f : 0f);
            d.exposure = new Vector4(PurrExposureSystem.CurrentMultiplier, 1f / Mathf.Max(PurrExposureSystem.CurrentMultiplier, 1e-12f), 0f, 0f);
            PurrGI.SunParameters(out d.sunDir, out d.sunRadiance);
            d.sky = PurrSky.Texture != null ? PurrSky.Texture : CoreUtils.blackCubeTexture;
            d.skyHdr = PurrSky.Texture != null ? PurrSky.HDRDecodeValues : new Vector4(1f, 1f, 0f, 0f);
            var pos = camera.transform.position;
            d.camera = new Vector4(pos.x, pos.y, pos.z, 0f);
            d.viewProj = ViewProjection(cameraData);
            d.invViewProj = d.viewProj.inverse;
            d.prevViewProj = history.valid ? history.viewProj : d.viewProj;
            d.ambient = AmbientBuffer();
        }

        internal static void ExecuteTrace(TraceData d, CommandBuffer cmd, Vector3 cameraPosition)
        {
            var cs = d.cs;
            cmd.SetComputeVectorArrayParam(cs, Ids.PyramidMips, d.mips);
            cmd.SetComputeVectorParam(cs, Ids.Size, new Vector4(d.width, d.height, 1f / d.width, 1f / d.height));
            if (d.buildPyramid)
            {
                cmd.SetComputeTextureParam(cs, d.kCopy, Ids.Depth, d.depth);
                cmd.SetComputeTextureParam(cs, d.kCopy, Ids.Pyramid, d.pyramid);
                cmd.DispatchCompute(cs, d.kCopy, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                cmd.SetComputeTextureParam(cs, d.kReduce, Ids.Pyramid, d.pyramid);
                for (int level = 1; level < d.pyramidMips; ++level)
                {
                    cmd.SetComputeIntParam(cs, Ids.PyramidLevel, level);
                    var m = d.mips[level];
                    cmd.DispatchCompute(cs, d.kReduce, ((int)m.z + 7) / 8, ((int)m.w + 7) / 8, 1);
                }
            }

            int k = d.kernel;
            cmd.SetBufferData(d.ambient, PurrGI.PackAmbientProbe(RenderSettings.ambientProbe));
            PurrRtScene.Bind(cmd, cs, k);
            PurrRtLights.Update(cmd, cameraPosition, true);
            PurrRtLights.Bind(cmd, cs, k);
            cmd.SetComputeTextureParam(cs, k, Ids.Depth, d.depth);
            cmd.SetComputeTextureParam(cs, k, Ids.Normals, d.normals);
            cmd.SetComputeTextureParam(cs, k, Ids.SurfaceDepth, d.surfaceDepth);
            cmd.SetComputeTextureParam(cs, k, Ids.PyramidRead, d.pyramid);
            cmd.SetComputeTextureParam(cs, k, Ids.History, d.history);
            cmd.SetComputeTextureParam(cs, k, Ids.Sky, d.sky);
            cmd.SetComputeBufferParam(cs, k, Ids.Ambient, d.ambient);
            cmd.SetComputeTextureParam(cs, k, Ids.Output, d.output);
            if (d.combinedDepth.IsValid())
                cmd.SetComputeTextureParam(cs, k, Ids.CombinedDepth, d.combinedDepth);
            cmd.SetComputeVectorParam(cs, Ids.Params0, d.params0);
            cmd.SetComputeVectorParam(cs, Ids.Params1, d.params1);
            cmd.SetComputeVectorParam(cs, Ids.Params2, d.params2);
            cmd.SetComputeVectorParam(cs, Ids.Exposure, d.exposure);
            cmd.SetComputeVectorParam(cs, Ids.SunDir, d.sunDir);
            cmd.SetComputeVectorParam(cs, Ids.SunRadiance, d.sunRadiance);
            cmd.SetComputeVectorParam(cs, Ids.SkyHdr, d.skyHdr);
            cmd.SetComputeVectorParam(cs, Ids.Camera, d.camera);
            cmd.SetComputeMatrixParam(cs, Ids.ViewProj, d.viewProj);
            cmd.SetComputeMatrixParam(cs, Ids.InvViewProj, d.invViewProj);
            cmd.SetComputeMatrixParam(cs, Ids.PrevViewProj, d.prevViewProj);
            cmd.SetComputeIntParam(cs, Ids.Debug, d.debug);
            // PURR GI at the hits: the lookup's cascade arrays bound explicitly (global vector arrays do not reach compute
            // shaders - the hits' indirect light read zeros: reflected shade was lit by the sun and lights only)
            PurrGI.BindLookup(cmd, cs, k);
            cmd.DispatchCompute(cs, k, (d.width + 7) / 8, (d.height + 7) / 8, 1);
        }
    }

    /// <summary>
    /// PURR: the per-camera globals of PURR's lighting at the start of every camera - PURR Anti-Flicker's specular
    /// antialiasing (_PurrSpecularAA) and PURR Reflections off (_PurrReflParams; its passes switch them on for their camera),
    /// so reflection probes and other cameras never read another camera's settings or textures.
    /// </summary>
    internal sealed class PurrGlobalsPass : ScriptableRenderPass
    {
        static readonly int s_HorizonFadeId = Shader.PropertyToID("_PurrHorizonFade");
        static readonly int s_BackFaceShadowId = Shader.PropertyToID("_PurrBackFaceShadow");
        static readonly int s_MultiBounceAOId = Shader.PropertyToID("_PurrMultiBounceAO");
        static readonly int s_LitParamsId = Shader.PropertyToID("_PurrLitParams");
        Vector4 m_LitParams;
        Vector4 m_SpecularAA;
        Vector4 m_ReflParams;
        float m_HorizonFade, m_BackFaceShadow, m_MultiBounceAO;

        public PurrGlobalsPass()
        {
            profilingSampler = new ProfilingSampler("PURR Globals");
            renderPassEvent = RenderPassEvent.BeforeRenderingPrePasses;
        }

        public void Setup(PurrAntiFlicker antiFlicker, PurrMicroShadowing microShadowing, int width, int height)
        {
            bool aa = antiFlicker != null && antiFlicker.specularAA.value;
            m_SpecularAA = aa ? new Vector4(antiFlicker.screenSpaceVariance.value, antiFlicker.threshold.value, 0f, 0f) : Vector4.zero;
            m_ReflParams = new Vector4(0f, 0f, width, height);
            m_HorizonFade = PurrRenderFeatures.horizonOcclusionEnabled ? PurrRenderFeatures.Current.horizonOcclusion : 0f;
            m_BackFaceShadow = PurrRenderFeatures.backFaceShadowingEnabled ? PurrRenderFeatures.Current.backFaceShadowing : 0f;
            m_MultiBounceAO = PurrRenderFeatures.multiBounceAOEnabled && PurrRenderFeatures.Current.multiBounceAO ? 1f : 0f;
            m_LitParams = new Vector4(
                PurrRenderFeatures.litBrdfEnabled && PurrRenderFeatures.Current.litBrdf ? 1f : 0f,
                microShadowing != null && microShadowing.enable.value && !PurrRenderFeatures.stockUrp ? microShadowing.opacity.value : 0f,
                PurrRenderFeatures.skyReflectionOcclusionEnabled ? PurrRenderFeatures.Current.skyReflectionOcclusion : 0f, 0f);
        }

        class PassData
        {
            public Vector4 specularAA, reflParams, litParams;
            public float horizonFade, backFaceShadow, multiBounceAO;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            using (var builder = renderGraph.AddUnsafePass<PassData>(passName, out var data, profilingSampler))
            {
                data.specularAA = m_SpecularAA;
                data.reflParams = m_ReflParams;
                data.horizonFade = m_HorizonFade;
                data.backFaceShadow = m_BackFaceShadow;
                data.multiBounceAO = m_MultiBounceAO;
                data.litParams = m_LitParams;
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    cmd.SetGlobalVector(PurrReflectionsSystem.Ids.SpecularAA, d.specularAA);
                    cmd.SetGlobalVector(PurrReflectionsSystem.Ids.ReflParams, d.reflParams);
                    cmd.SetGlobalFloat(s_HorizonFadeId, d.horizonFade);
                    cmd.SetGlobalFloat(s_BackFaceShadowId, d.backFaceShadow);
                    cmd.SetGlobalFloat(s_MultiBounceAOId, d.multiBounceAO);
                    cmd.SetGlobalVector(s_LitParamsId, d.litParams);
                    PurrGIScreenPass.SetOff(cmd); // PURR GI at half resolution: on where its pass runs for the camera
                    PurrFogPass.SetOff(cmd); // PURR Fog on transparent surfaces: where its pass runs for the camera
                });
            }
        }
    }

    /// <summary>PURR Reflections of the opaque pixels: depth pyramid and trace after the depth normals prepass.</summary>
    internal sealed class PurrReflectionsOpaquePass : ScriptableRenderPass
    {
        PurrReflections m_Settings;

        public PurrReflectionsOpaquePass()
        {
            profilingSampler = new ProfilingSampler("PURR Reflections");
            renderPassEvent = RenderPassEvent.AfterRenderingPrePasses + 3;
        }

        public void Setup(PurrReflections settings)
        {
            m_Settings = settings;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
        }

        class PassData
        {
            public PurrReflectionsSystem.TraceData trace = new PurrReflectionsSystem.TraceData();
            public Vector3 cameraPosition;
            public Vector4 reflParams;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            TextureHandle depth = resourceData.cameraDepthTexture, normals = resourceData.cameraNormalsTexture;
            // the scene is (re)built at the start of the next frames, never inside a render; until it is ready the probes stay
            PurrRtScene.Request();
            if (cameraData.camera.cameraType == CameraType.Game && (PurrReflectionsSystem.debug & 256) != 0)
                PurrReflectionsSystem.debugState = $"frame {Time.frameCount}: opaque settings {m_Settings != null} depth {depth.IsValid()} normals {normals.IsValid()} rt {PurrRtScene.Ready}";
            if (m_Settings == null || !depth.IsValid() || !normals.IsValid() || !PurrRtScene.Ready)
                return;
            var camera = cameraData.camera;
            int width = cameraData.cameraTargetDescriptor.width, height = cameraData.cameraTargetDescriptor.height;
            var history = PurrReflectionsSystem.HistoryFor(camera, width, height);

            var frame = frameData.GetOrCreate<PurrReflectionsFrameData>();
            using (var builder = renderGraph.AddUnsafePass<PassData>(passName, out var data, profilingSampler))
            {
                var t = data.trace;
                PurrReflectionsSystem.FillTrace(t, m_Settings, cameraData, history, history.valid);
                t.kernel = PurrReflectionsSystem.kReflect;
                t.kCopy = PurrReflectionsSystem.kPyramidCopy;
                t.kReduce = PurrReflectionsSystem.kPyramidReduce;
                t.buildPyramid = true;
                PurrReflectionsSystem.PyramidLayout(width, height, t.mips, out var atlas);
                frame.pyramid = renderGraph.CreateTexture(new TextureDesc(atlas.x, atlas.y)
                { format = GraphicsFormat.R32_SFloat, enableRandomWrite = true, name = "PURR Reflections Depth Pyramid" });
                t.pyramid = frame.pyramid;
                builder.UseTexture(t.pyramid, AccessFlags.ReadWrite);
                t.depth = depth;
                t.surfaceDepth = depth;
                builder.UseTexture(depth, AccessFlags.Read);
                t.normals = normals;
                builder.UseTexture(normals, AccessFlags.Read);
                t.history = renderGraph.ImportTexture(history.color);
                builder.UseTexture(t.history, AccessFlags.Read);
                t.output = renderGraph.CreateTexture(new TextureDesc(width, height)
                { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "_PurrReflectionTexture" });
                builder.UseTexture(t.output, AccessFlags.Write);
                t.combinedDepth = TextureHandle.nullHandle;
                data.cameraPosition = camera.transform.position;
                data.reflParams = new Vector4(1f, 0f, width, height);

                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(t.output, PurrReflectionsSystem.Ids.ReflectionTexture);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    PurrReflectionsSystem.ExecuteTrace(d.trace, cmd, d.cameraPosition);
                    cmd.SetGlobalVector(PurrReflectionsSystem.Ids.ReflParams, d.reflParams);
                });
            }
        }
    }

    /// <summary>
    /// PURR Reflections of the transparent receivers (glass) before the transparent pass: their prepass (PURR/Lit's pass
    /// PurrTransparentReflections: normal + smoothness and device depth of the frontmost receiver, own depth buffer), then
    /// the trace; also the depth of field's depth with the glass in it.
    /// </summary>
    internal sealed class PurrReflectionsTransparentPass : ScriptableRenderPass
    {
        static readonly ShaderTagId s_Tag = new ShaderTagId("PurrTransparentReflections");
        PurrReflections m_Settings;

        public PurrReflectionsTransparentPass()
        {
            profilingSampler = new ProfilingSampler("PURR Reflections (transparent)");
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        public void Setup(PurrReflections settings)
        {
            m_Settings = settings;
        }

        class PrepassData
        {
            public RendererListHandle list;
        }

        class PassData
        {
            public PurrReflectionsSystem.TraceData trace = new PurrReflectionsSystem.TraceData();
            public Vector3 cameraPosition;
            public Vector4 reflParams;
            public bool debugCopy;
            public RenderTexture[] debugTargets;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var renderingData = frameData.Get<UniversalRenderingData>();
            var lightData = frameData.Get<UniversalLightData>();
            bool game = cameraData.camera.cameraType == CameraType.Game && (PurrReflectionsSystem.debug & 256) != 0;
            if (game)
                PurrReflectionsSystem.debugState += $"; transparent settings {m_Settings != null} on {m_Settings != null && m_Settings.transparent.value} frame data {frameData.Contains<PurrReflectionsFrameData>()}";
            if (m_Settings == null || !m_Settings.transparent.value || !PurrRtScene.Ready || !frameData.Contains<PurrReflectionsFrameData>())
                return;
            var frame = frameData.Get<PurrReflectionsFrameData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            if (game)
                PurrReflectionsSystem.debugState += $" pyramid {frame.pyramid.IsValid()} depth {depth.IsValid()}";
            if (!frame.pyramid.IsValid() || !depth.IsValid())
                return;
            var camera = cameraData.camera;
            int width = cameraData.cameraTargetDescriptor.width, height = cameraData.cameraTargetDescriptor.height;
            var history = PurrReflectionsSystem.HistoryFor(camera, width, height);

            // the receivers' prepass
            var normals = renderGraph.CreateTexture(new TextureDesc(width, height)
            { format = GraphicsFormat.R16G16B16A16_SFloat, name = "PURR Transparent Normals", clearBuffer = true, clearColor = Color.clear });
            var surfaceDepth = renderGraph.CreateTexture(new TextureDesc(width, height)
            { format = GraphicsFormat.R32_SFloat, name = "PURR Transparent Depth", clearBuffer = true, clearColor = Color.clear });
            // a depth buffer of its own (the frontmost receiver wins; the shader clips receivers behind the opaque depth): the
            // camera's depth stays as it is - the transparent pass drew nothing where a receiver had written it (its forward
            // vertex shader's depth did not match the depth normals vertex shader's bit for bit)
            var ownDepth = renderGraph.CreateTexture(new TextureDesc(width, height)
            { format = GraphicsFormat.D32_SFloat, name = "PURR Transparent Reflections Depth", clearBuffer = true });
            using (var builder = renderGraph.AddRasterRenderPass<PrepassData>("PURR Transparent Reflections Prepass", out var data, profilingSampler))
            {
                var drawing = RenderingUtils.CreateDrawingSettings(s_Tag, renderingData, cameraData, lightData, SortingCriteria.CommonOpaque);
                var filtering = new FilteringSettings(RenderQueueRange.transparent);
                var param = new RendererListParams(renderingData.cullResults, drawing, filtering);
                data.list = renderGraph.CreateRendererList(param);
                builder.UseRendererList(data.list);
                builder.SetRenderAttachment(normals, 0, AccessFlags.Write);
                builder.SetRenderAttachment(surfaceDepth, 1, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(ownDepth, AccessFlags.Write);
                builder.UseTexture(depth, AccessFlags.Read); // _CameraDepthTexture: the opaque depth the receivers are clipped against
                builder.UseAllGlobalTextures(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PrepassData d, RasterGraphContext ctx) => ctx.cmd.DrawRendererList(d.list));
            }

            // the trace (and depth of field's depth)
            frame.combinedDepth = renderGraph.CreateTexture(new TextureDesc(width, height)
            { format = GraphicsFormat.R32_SFloat, enableRandomWrite = true, name = "PURR Depth With Glass" });
            using (var builder = renderGraph.AddUnsafePass<PassData>(passName, out var data, profilingSampler))
            {
                var t = data.trace;
                PurrReflectionsSystem.FillTrace(t, m_Settings, cameraData, history, history.valid);
                t.kernel = PurrReflectionsSystem.kReflectTransparent;
                t.buildPyramid = false;
                t.pyramid = frame.pyramid;
                builder.UseTexture(t.pyramid, AccessFlags.Read);
                t.depth = depth;
                builder.UseTexture(depth, AccessFlags.Read);
                t.normals = normals;
                builder.UseTexture(normals, AccessFlags.Read);
                t.surfaceDepth = surfaceDepth;
                builder.UseTexture(surfaceDepth, AccessFlags.Read);
                t.history = renderGraph.ImportTexture(history.color);
                builder.UseTexture(t.history, AccessFlags.Read);
                t.output = renderGraph.CreateTexture(new TextureDesc(width, height)
                { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "_PurrReflectionTransparentTexture" });
                builder.UseTexture(t.output, AccessFlags.Write);
                t.combinedDepth = frame.combinedDepth;
                builder.UseTexture(t.combinedDepth, AccessFlags.Write);
                data.cameraPosition = camera.transform.position;
                data.reflParams = new Vector4(1f, 1f, width, height);
                data.debugCopy = game;
                if (data.debugCopy)
                {
                    data.debugTargets = new[]
                    {
                        PurrReflectionsSystem.DebugTexture(0, width, height, GraphicsFormat.R16G16B16A16_SFloat),
                        PurrReflectionsSystem.DebugTexture(1, width, height, GraphicsFormat.R32_SFloat),
                        PurrReflectionsSystem.DebugTexture(2, width, height, GraphicsFormat.R16G16B16A16_SFloat),
                    };
                }

                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(t.output, PurrReflectionsSystem.Ids.ReflectionTransparentTexture);
                builder.SetGlobalTextureAfterPass(surfaceDepth, PurrReflectionsSystem.Ids.ReflectionTransparentDepth);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    PurrReflectionsSystem.ExecuteTrace(d.trace, cmd, d.cameraPosition);
                    cmd.SetGlobalVector(PurrReflectionsSystem.Ids.ReflParams, d.reflParams);
                    if (d.debugCopy)
                    {
                        cmd.CopyTexture(d.trace.normals, d.debugTargets[0]);
                        cmd.CopyTexture(d.trace.surfaceDepth, d.debugTargets[1]);
                        cmd.CopyTexture(d.trace.output, d.debugTargets[2]);
                    }
                });
                if (game)
                    PurrReflectionsSystem.debugState += " recorded";
            }
        }
    }

    /// <summary>PURR Reflections: the camera's colour before post-processing into its history (the next frame's screen trace).</summary>
    internal sealed class PurrReflectionsHistoryPass : ScriptableRenderPass
    {
        public PurrReflectionsHistoryPass()
        {
            profilingSampler = new ProfilingSampler("PURR Reflections History");
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
        }

        class PassData
        {
            public ComputeShader cs;
            public int kernel, width, height;
            public Vector4 exposure, reflParams;
            public TextureHandle source, history;
            public RTHandle historyRT;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var source = resourceData.cameraColor;
            if (!source.IsValid() || PurrReflectionsSystem.shader == null)
                return;
            var camera = cameraData.camera;
            int width = cameraData.cameraTargetDescriptor.width, height = cameraData.cameraTargetDescriptor.height;
            var history = PurrReflectionsSystem.HistoryFor(camera, width, height);
            using (var builder = renderGraph.AddUnsafePass<PassData>(passName, out var data, profilingSampler))
            {
                data.cs = PurrReflectionsSystem.shader;
                data.kernel = PurrReflectionsSystem.kHistory;
                data.width = width;
                data.height = height;
                float m = PurrExposureSystem.CurrentMultiplier;
                data.exposure = new Vector4(m, 1f / Mathf.Max(m, 1e-12f), 0f, 0f);
                data.reflParams = new Vector4(0f, 0f, width, height);
                data.source = source;
                builder.UseTexture(source, AccessFlags.Read);
                data.historyRT = history.color;
                data.history = renderGraph.ImportTexture(history.color);
                builder.UseTexture(data.history, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.cs;
                    cmd.SetComputeVectorParam(cs, PurrReflectionsSystem.Ids.Size, new Vector4(d.width, d.height, 1f / d.width, 1f / d.height));
                    cmd.SetComputeVectorParam(cs, PurrReflectionsSystem.Ids.Exposure, d.exposure);
                    cmd.SetComputeTextureParam(cs, d.kernel, PurrReflectionsSystem.Ids.Source, d.source);
                    cmd.SetComputeTextureParam(cs, d.kernel, PurrReflectionsSystem.Ids.HistoryOut, d.history, 0);
                    cmd.DispatchCompute(cs, d.kernel, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                    cmd.GenerateMips(d.historyRT.rt);
                    // the lighting's reflection textures were this camera's only
                    cmd.SetGlobalVector(PurrReflectionsSystem.Ids.ReflParams, d.reflParams);
                });
            }
            history.viewProj = PurrReflectionsSystem.ViewProjection(cameraData);
            history.valid = true;
            if (camera.cameraType == CameraType.Game)
                PurrReflectionsSystem.DebugFrameDone();
        }
    }
}

using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: PURR GI at half resolution (Shaders/PURR/Resources/PurrGI/PurrGIScreen.compute, the HDRP fork's PhrrGIScreen) -
    /// the probe lookup of the opaque lighting (diffuse irradiance and the rough reflection's radiance) once per 2 x 2 pixels
    /// after the depth normals prepass; the opaque lighting interpolates it by depth and normal (PurrGIScreen.hlsl) and looks
    /// the probes up itself where it does not match. The per-pixel lookup cost ~7 ms of the café's forward opaque pass at
    /// 1080p (RTX 3060, Vespa shot: every overdrawn fragment looked 2 x 8 probes up in two cascades).
    /// With PURR GI Screen Probes (Shaders/PURR/Resources/PurrGI/PurrGIScreenProbes.compute, the volume's Screen Probes) the
    /// main camera's probes are traced and filtered first and the resolve takes its diffuse from them.
    /// </summary>
    internal sealed class PurrGIScreenPass : ScriptableRenderPass
    {
        static readonly int s_DiffuseId = Shader.PropertyToID("_PurrGIScreenDiffuse");
        static readonly int s_ReflectionId = Shader.PropertyToID("_PurrGIScreenRefl");
        static readonly int s_NormalId = Shader.PropertyToID("_PurrGIScreenNormal");
        static readonly int s_ParamsId = Shader.PropertyToID("_PurrGIScreenParams");
        static readonly int s_DiffuseRWId = Shader.PropertyToID("_PurrGIScreenDiffuseRW");
        static readonly int s_ReflectionRWId = Shader.PropertyToID("_PurrGIScreenReflRW");
        static readonly int s_NormalRWId = Shader.PropertyToID("_PurrGIScreenNormalRW");
        static readonly int s_DepthId = Shader.PropertyToID("_PurrGIScreenDepth");
        static readonly int s_NormalsId = Shader.PropertyToID("_PurrGIScreenNormals");
        static readonly int s_SizeId = Shader.PropertyToID("_PurrGIScreenSize");
        static readonly int s_InvViewProjId = Shader.PropertyToID("_PurrGIScreenInvViewProj");
        static readonly int s_CameraId = Shader.PropertyToID("_PurrGIScreenCamera");
        static readonly int s_ViewZId = Shader.PropertyToID("_PurrGIScreenViewZ");

        static class SP
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrSPDepth");
            public static readonly int Normals = Shader.PropertyToID("_PurrSPNormals");
            public static readonly int GeoPrev = Shader.PropertyToID("_PurrSPGeoPrev");
            public static readonly int NormalPrev = Shader.PropertyToID("_PurrSPNormalPrev");
            public static readonly int ShPrev = Shader.PropertyToID("_PurrSPShPrev");
            public static readonly int GeoRW = Shader.PropertyToID("_PurrSPGeoRW");
            public static readonly int NormalRW = Shader.PropertyToID("_PurrSPNormalRW");
            public static readonly int ShRW = Shader.PropertyToID("_PurrSPShRW");
            public static readonly int Geo = Shader.PropertyToID("_PurrSPGeo");
            public static readonly int Normal = Shader.PropertyToID("_PurrSPNormal");
            public static readonly int Sh = Shader.PropertyToID("_PurrSPSh");
            public static readonly int ShFilteredRW = Shader.PropertyToID("_PurrSPShFilteredRW");
            public static readonly int Size = Shader.PropertyToID("_PurrSPSize");
            public static readonly int InvViewProj = Shader.PropertyToID("_PurrSPInvViewProj");
            public static readonly int PrevViewProj = Shader.PropertyToID("_PurrSPPrevViewProj");
            public static readonly int Camera = Shader.PropertyToID("_PurrSPCamera");
            public static readonly int ViewZ = Shader.PropertyToID("_PurrSPViewZ");
            public static readonly int Grid = Shader.PropertyToID("_PurrSPGrid");
            public static readonly int Jitter = Shader.PropertyToID("_PurrSPJitter");
            public static readonly int Trace = Shader.PropertyToID("_PurrSPTrace");
            public static readonly int Resolve = Shader.PropertyToID("_PurrSPResolve");
        }

        /// <summary>Screen probe tuning (tools): x the brightest ray over the probe's mean radiance, y 1 = the world probes'
        /// rough reflections dimmed by the screen probes' occlusion, z 1 = the spatial filter compares the probes' hit distances.</summary>
        internal static Vector4 screenProbeTuning = new Vector4(8f, 1f, 1f, 0f);

        /// <summary>Debug view: the opaque lighting's GI green where the half-resolution resolve stood for the pixel, red where
        /// it looked the probes up per pixel.</summary>
        public static bool debugMatch;

        /// <summary>Diagnostics: screen probe traces dispatched since the start.</summary>
        internal static int ScreenProbeDispatches { get; private set; }

        // a probe per tile of 16 x 16 pixels at 1080p, larger tiles above it (1440p: 20, 4K: 32) - about 8 000 probes at any
        // resolution
        static int Tile(int height) => Mathf.Clamp(Mathf.RoundToInt(16f * height / 1080f / 4f) * 4, 16, 32);

        // the screen probes of this frame and the last one (index s_Current: this frame's), the filtered SH the resolve reads
        static readonly RTHandle[] s_Geo = new RTHandle[2], s_Normal = new RTHandle[2], s_Sh = new RTHandle[2];
        static RTHandle s_ShFiltered;
        static int s_Current, s_Frame, s_LastFrame = -1;
        static Vector2Int s_GridSize;
        static Camera s_Camera;
        static Matrix4x4 s_PrevViewProj;

        ComputeShader m_Shader, m_ProbeShader;
        int m_Kernel, m_KTrace = -1, m_KFilter = -1;

        public PurrGIScreenPass()
        {
            profilingSampler = new ProfilingSampler("PURR GI Half Resolution");
            renderPassEvent = RenderPassEvent.AfterRenderingPrePasses + 4;
        }

        internal void Setup(ComputeShader shader, ComputeShader probeShader)
        {
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_Kernel = shader.FindKernel("PurrGIScreenResolve");
            }
            if (m_ProbeShader != probeShader)
            {
                m_ProbeShader = probeShader;
                m_KTrace = probeShader != null ? probeShader.FindKernel("ScreenProbeTrace") : -1;
                m_KFilter = probeShader != null ? probeShader.FindKernel("ScreenProbeFilter") : -1;
            }
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
        }

#if UNITY_EDITOR
        // a script reload loses the static references to the probe textures
        [UnityEditor.InitializeOnLoadMethod]
        static void HookReload() => UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ReleaseProbes;
#endif

        // the probe textures for a grid of `grid` probes; false: new (no history)
        static bool EnsureProbes(Vector2Int grid)
        {
            if (s_Geo[0] != null && s_GridSize == grid)
                return true;
            ReleaseProbes();
            for (int i = 0; i < 2; ++i)
            {
                s_Geo[i] = RTHandles.Alloc(grid.x, grid.y, colorFormat: GraphicsFormat.R32G32B32A32_SFloat, enableRandomWrite: true, name: "PURR GI Screen Probes Geometry " + i);
                s_Normal[i] = RTHandles.Alloc(grid.x, grid.y, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, name: "PURR GI Screen Probes Normal " + i);
                s_Sh[i] = RTHandles.Alloc(grid.x * 3, grid.y, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, name: "PURR GI Screen Probes SH " + i);
            }
            s_ShFiltered = RTHandles.Alloc(grid.x * 3, grid.y, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, name: "PURR GI Screen Probes SH Filtered");
            s_GridSize = grid;
            return false;
        }

        internal static void ReleaseProbes()
        {
            for (int i = 0; i < 2; ++i)
            {
                RTHandles.Release(s_Geo[i]);
                RTHandles.Release(s_Normal[i]);
                RTHandles.Release(s_Sh[i]);
                s_Geo[i] = s_Normal[i] = s_Sh[i] = null;
            }
            RTHandles.Release(s_ShFiltered);
            s_ShFiltered = null;
        }

        /// <summary>The resolve off for the camera about to render (PurrGlobalsPass: every camera starts without it).</summary>
        internal static void SetOff(CommandBuffer cmd)
        {
            cmd.SetGlobalVector(s_ParamsId, Vector4.zero);
            cmd.SetGlobalTexture(s_DiffuseId, Texture2D.blackTexture);
            cmd.SetGlobalTexture(s_ReflectionId, Texture2D.blackTexture);
            cmd.SetGlobalTexture(s_NormalId, Texture2D.blackTexture);
        }

        class PassData
        {
            public ComputeShader shader;
            public int kernel, halfWidth, halfHeight;
            public Vector4 size, camera, viewZ, parameters;
            public Matrix4x4 invViewProj;
            public TextureHandle depth, normals, diffuse, reflection, normal;
            // screen probes
            public bool probes;
            public ComputeShader probeShader;
            public int kTrace, kFilter;
            public Vector2Int grid;
            public Vector4 spSize, gridParams, jitter, trace, resolve;
            public Matrix4x4 prevViewProj;
            public RTHandle geoPrev, normalPrev, shPrev, geo, normalCur, sh, shFiltered;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            TextureHandle depth = resourceData.cameraDepthTexture, normals = resourceData.cameraNormalsTexture;
            if (m_Shader == null || !depth.IsValid() || !normals.IsValid() || !PurrGI.LookupActive)
                return;

            var desc = cameraData.cameraTargetDescriptor;
            int width = desc.width, height = desc.height;
            int halfW = (width + 1) / 2, halfH = (height + 1) / 2;
            // an unsafe pass: the probes' textures are the GI system's own (not render graph resources)
            using (var builder = renderGraph.AddUnsafePass<PassData>(passName, out var data, profilingSampler))
            {
                data.shader = m_Shader;
                data.kernel = m_Kernel;
                data.halfWidth = halfW;
                data.halfHeight = halfH;
                data.size = new Vector4(width, height, halfW, halfH);
                data.parameters = new Vector4(1f, halfW - 1, halfH - 1, debugMatch ? 1f : 0f);
                var view = cameraData.GetViewMatrix();
                data.invViewProj = PurrReflectionsSystem.ViewProjection(cameraData).inverse;
                var pos = cameraData.camera.transform.position;
                data.camera = new Vector4(pos.x, pos.y, pos.z, 0f);
                data.viewZ = new Vector4(view.m20, view.m21, view.m22, view.m23);
                data.depth = depth;
                data.normals = normals;
                SetupProbes(data, cameraData, width, height);
                data.diffuse = renderGraph.CreateTexture(new TextureDesc(halfW, halfH)
                    { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR GI Half Resolution Diffuse" });
                data.reflection = renderGraph.CreateTexture(new TextureDesc(halfW, halfH)
                    { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR GI Half Resolution Reflection" });
                data.normal = renderGraph.CreateTexture(new TextureDesc(halfW, halfH)
                    { format = GraphicsFormat.R8G8_UNorm, enableRandomWrite = true, name = "PURR GI Half Resolution Normal" });
                builder.UseTexture(data.depth, AccessFlags.Read);
                builder.UseTexture(data.normals, AccessFlags.Read);
                builder.UseTexture(data.diffuse, AccessFlags.Write);
                builder.UseTexture(data.reflection, AccessFlags.Write);
                builder.UseTexture(data.normal, AccessFlags.Write);
                builder.AllowPassCulling(false); // its results reach the lighting through globals only
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(data.diffuse, s_DiffuseId);
                builder.SetGlobalTextureAfterPass(data.reflection, s_ReflectionId);
                builder.SetGlobalTextureAfterPass(data.normal, s_NormalId);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    bool probes = d.probes && TraceProbes(cmd, d);
                    var cs = d.shader;
                    int k = d.kernel;
                    // without screen probes the resolve still declares their textures: black ones (x = 0 skips them)
                    cmd.SetComputeVectorParam(cs, SP.Grid, d.gridParams);
                    cmd.SetComputeVectorParam(cs, SP.Resolve, probes ? d.resolve : Vector4.zero);
                    cmd.SetComputeTextureParam(cs, k, SP.Geo, probes ? (RenderTargetIdentifier)d.geo : Texture2D.blackTexture);
                    cmd.SetComputeTextureParam(cs, k, SP.Normal, probes ? (RenderTargetIdentifier)d.normalCur : Texture2D.blackTexture);
                    cmd.SetComputeTextureParam(cs, k, SP.Sh, probes ? (RenderTargetIdentifier)d.shFiltered : Texture2D.blackTexture);
                    cmd.SetComputeVectorParam(cs, s_SizeId, d.size);
                    cmd.SetComputeMatrixParam(cs, s_InvViewProjId, d.invViewProj);
                    cmd.SetComputeVectorParam(cs, s_CameraId, d.camera);
                    cmd.SetComputeVectorParam(cs, s_ViewZId, d.viewZ);
                    cmd.SetComputeTextureParam(cs, k, s_DepthId, d.depth);
                    cmd.SetComputeTextureParam(cs, k, s_NormalsId, d.normals);
                    cmd.SetComputeTextureParam(cs, k, s_DiffuseRWId, d.diffuse);
                    cmd.SetComputeTextureParam(cs, k, s_ReflectionRWId, d.reflection);
                    cmd.SetComputeTextureParam(cs, k, s_NormalRWId, d.normal);
                    if (!PurrGI.BindLookup(cmd, cs, k))
                        return;
                    cmd.DispatchCompute(cs, k, (d.halfWidth + 7) / 8, (d.halfHeight + 7) / 8, 1);
                    PurrGI.HalfResolutionDispatches++;
                    cmd.SetGlobalVector(s_ParamsId, d.parameters);
                });
            }
        }
    
        // the main camera's screen probes this frame (PurrGI's volume: Screen Probes): grid, history, parameters
        void SetupProbes(PassData d, UniversalCameraData cameraData, int width, int height)
        {
            var camera = cameraData.camera;
            d.probes = m_ProbeShader != null && m_KTrace >= 0 && PurrGI.Probes.screenProbes && camera == Camera.main && PurrRtScene.Ready &&
                       cameraData.cameraType == CameraType.Game && !cameraData.xr.enabled;
            int tile = Tile(height);
            d.grid = new Vector2Int((width + tile - 1) / tile, (height + tile - 1) / tile);
            d.gridParams = new Vector4(d.grid.x, d.grid.y, tile, screenProbeTuning.z);
            if (!d.probes)
                return;
            bool history = EnsureProbes(d.grid);
            // history only for the next frame of the same camera (a skipped frame, a cut to another camera: start over)
            history &= s_Camera == camera && s_LastFrame == Time.frameCount - 1;
            if (s_LastFrame != Time.frameCount)
            {
                s_Current ^= 1;
                s_Frame++;
            }
            s_LastFrame = Time.frameCount;
            s_Camera = camera;
            int cur = s_Current, prev = cur ^ 1;
            d.probeShader = m_ProbeShader;
            d.kTrace = m_KTrace;
            d.kFilter = m_KFilter;
            d.spSize = new Vector4(width, height, 0f, 0f);
            // the probe's pixel: the tile's centre every frame (a jittered one landed on a chair leg one frame and the floor
            // the next - both lost their history, and thin geometry flickered)
            d.jitter = new Vector4(tile / 2, tile / 2, s_Frame & 0xFFFF, history ? 1f : 0f);
            d.trace = new Vector4(0.05f, 0.05f, screenProbeTuning.x, 0.03f);
            d.resolve = new Vector4(1f, screenProbeTuning.y, 0f, 0f);
            var viewProj = PurrReflectionsSystem.ViewProjection(cameraData);
            d.prevViewProj = history ? s_PrevViewProj : viewProj;
            s_PrevViewProj = viewProj;
            d.geoPrev = s_Geo[prev];
            d.normalPrev = s_Normal[prev];
            d.shPrev = s_Sh[prev];
            d.geo = s_Geo[cur];
            d.normalCur = s_Normal[cur];
            d.sh = s_Sh[cur];
            d.shFiltered = s_ShFiltered;
        }

        static bool TraceProbes(CommandBuffer cmd, PassData d)
        {
            var cs = d.probeShader;
            int k = d.kTrace;
            if (!PurrGI.BindHitShading(cmd, cs, k))
                return false;
            cmd.SetComputeTextureParam(cs, k, SP.Depth, d.depth);
            cmd.SetComputeTextureParam(cs, k, SP.Normals, d.normals);
            cmd.SetComputeTextureParam(cs, k, SP.GeoPrev, d.geoPrev);
            cmd.SetComputeTextureParam(cs, k, SP.NormalPrev, d.normalPrev);
            cmd.SetComputeTextureParam(cs, k, SP.ShPrev, d.shPrev);
            cmd.SetComputeTextureParam(cs, k, SP.GeoRW, d.geo);
            cmd.SetComputeTextureParam(cs, k, SP.NormalRW, d.normalCur);
            cmd.SetComputeTextureParam(cs, k, SP.ShRW, d.sh);
            cmd.SetComputeVectorParam(cs, SP.Size, d.spSize);
            cmd.SetComputeMatrixParam(cs, SP.InvViewProj, d.invViewProj);
            cmd.SetComputeMatrixParam(cs, SP.PrevViewProj, d.prevViewProj);
            cmd.SetComputeVectorParam(cs, SP.Camera, d.camera);
            cmd.SetComputeVectorParam(cs, SP.ViewZ, d.viewZ);
            cmd.SetComputeVectorParam(cs, SP.Grid, d.gridParams);
            cmd.SetComputeVectorParam(cs, SP.Jitter, d.jitter);
            cmd.SetComputeVectorParam(cs, SP.Trace, d.trace);
            cmd.DispatchCompute(cs, k, d.grid.x, d.grid.y, 1);
            int kf = d.kFilter;
            cmd.SetComputeTextureParam(cs, kf, SP.Geo, d.geo);
            cmd.SetComputeTextureParam(cs, kf, SP.Normal, d.normalCur);
            cmd.SetComputeTextureParam(cs, kf, SP.Sh, d.sh);
            cmd.SetComputeTextureParam(cs, kf, SP.ShFilteredRW, d.shFiltered);
            cmd.DispatchCompute(cs, kf, (d.grid.x + 7) / 8, (d.grid.y + 7) / 8, 1);
            ScreenProbeDispatches++;
            return true;
        }
    }
}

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

        ComputeShader m_Shader;
        int m_Kernel;

        public PurrGIScreenPass()
        {
            profilingSampler = new ProfilingSampler("PURR GI Half Resolution");
            renderPassEvent = RenderPassEvent.AfterRenderingPrePasses + 4;
        }

        internal void Setup(ComputeShader shader)
        {
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_Kernel = shader.FindKernel("PurrGIScreenResolve");
            }
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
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
                data.parameters = new Vector4(1f, halfW - 1, halfH - 1, 0f);
                var view = cameraData.GetViewMatrix();
                data.invViewProj = PurrReflectionsSystem.ViewProjection(cameraData).inverse;
                var pos = cameraData.camera.transform.position;
                data.camera = new Vector4(pos.x, pos.y, pos.z, 0f);
                data.viewZ = new Vector4(view.m20, view.m21, view.m22, view.m23);
                data.depth = depth;
                data.normals = normals;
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
                    var cs = d.shader;
                    int k = d.kernel;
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
    }
}

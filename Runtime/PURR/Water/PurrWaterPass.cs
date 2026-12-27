using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Water: the water surfaces of a camera, after the opaque objects, PURR Volumetric Clouds and PURR Fog, before
    /// the transparent objects (HDRP renders water there too). Once a frame the High-quality surfaces' simulations run
    /// (FFT, normals, foam, caustics, height queries); High surfaces refract a copy of the camera colour (the camera's
    /// opaque texture under MSAA) and reflect what stands above the water plane through screen-space planar reflections
    /// (PurrWaterSSPR.compute). The surfaces write depth: transparent objects behind the water are hidden by it. Water out of
    /// view or behind the scenery (PurrWaterVisibility) is neither simulated nor reflected.
    /// </summary>
    sealed class PurrWaterPass : ScriptableRenderPass
    {
        static readonly int s_SceneColorId = Shader.PropertyToID("_PurrWaterSceneColor");
        static readonly int s_SceneColorTexelId = Shader.PropertyToID("_PurrWaterSceneColor_TexelSize");
        static readonly int s_FrameId = Shader.PropertyToID("_PurrWaterFrame");
        static readonly int s_HasDepthId = Shader.PropertyToID("_PurrWaterHasDepth");
        static readonly int s_PlanarId = Shader.PropertyToID("_PurrWaterPlanar");
        static readonly int s_PlanarParamsId = Shader.PropertyToID("_PurrWaterPlanarParams");

        static class SsprIds
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrSSPRDepth");
            public static readonly int Source = Shader.PropertyToID("_PurrSSPRSource");
            public static readonly int Hash = Shader.PropertyToID("_PurrSSPRHash");
            public static readonly int Result = Shader.PropertyToID("_PurrSSPRResult");
            public static readonly int ResultRead = Shader.PropertyToID("_PurrSSPRResultRead");
            public static readonly int Filled = Shader.PropertyToID("_PurrSSPRFilled");
            public static readonly int Size = Shader.PropertyToID("_PurrSSPRSize");
            public static readonly int Plane = Shader.PropertyToID("_PurrSSPRPlane");
            public static readonly int ViewProj = Shader.PropertyToID("_PurrSSPRViewProj");
            public static readonly int InvViewProj = Shader.PropertyToID("_PurrSSPRInvViewProj");
        }

        static ComputeShader s_SsprShader;
        static readonly ProfilingSampler s_SsprSampler = new ProfilingSampler("PURR Water Reflections");
        static readonly ProfilingSampler s_SimulationSampler = new ProfilingSampler("PURR Water Update");

        readonly List<PurrWaterSystem.Draw> m_Draws = new List<PurrWaterSystem.Draw>();
        readonly List<PurrWaterSurface> m_Viewed = new List<PurrWaterSurface>(); // High surfaces in the frustum
        bool m_AnyHigh;
        bool m_Msaa;
        bool m_Testable, m_Hidden; // PurrWaterVisibility
        float m_ReflectionPlane;

        /// <summary>The camera's closest surface whose water body the camera may be in (PurrUnderwaterPass), or null.</summary>
        internal PurrWaterSurface underwaterSurface { get; private set; }

        /// <summary>Screen-space reflection march steps of High surfaces where planar reflections are off (0: none).</summary>
        internal static int reflectionSteps = 0;

        /// <summary>Screen-space planar reflections of High surfaces.</summary>
        internal static bool planarReflections = true;

        public PurrWaterPass()
        {
            profilingSampler = new ProfilingSampler("PURR Water");
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        /// <summary>Collects the camera's water draws; false: nothing to draw or simulate.</summary>
        internal bool Setup(ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            PurrWaterSystem.CollectDraws(cameraData.camera, m_Draws, m_Viewed, out m_AnyHigh, out bool anyMobile, out var underwater, out m_ReflectionPlane);
            underwaterSurface = underwater;
            m_Testable = underwater == null && PurrWaterVisibility.Supported(cameraData, m_Viewed);
            m_Hidden = m_Testable && PurrWaterVisibility.Hidden(cameraData.camera, m_Viewed.Count);
            if (!m_Hidden)
                foreach (var s in m_Viewed)
                    s.viewedFrame = Time.frameCount;
            if (underwater != null)
                underwater.viewedFrame = Time.frameCount;
            m_Msaa = cameraData.cameraTargetDescriptor.msaaSamples > 1;
            var input = ScriptableRenderPassInput.Depth;
            if (m_AnyHigh && m_Msaa)
                input |= ScriptableRenderPassInput.Color;
            ConfigureInput(input);
            return m_Draws.Count > 0 || PurrWaterSurface.surfaces.Count > 0;
        }

        class SimulationData
        {
        }

        class SsprData
        {
            public ComputeShader cs;
            public TextureHandle depth, source, raw, filled;
            public BufferHandle hash;
            public Vector4 size, plane;
            public Matrix4x4 viewProj, invViewProj;
        }

        class DrawData
        {
            public List<PurrWaterSystem.Draw> draws;
            public TextureHandle sceneColor, planar;
            public Vector4 sceneColorTexel;
            public Vector4 frame, planarParams;
            public float hasDepth;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();

            // the simulations, once a frame each (the first camera that sees the surface)
            if (PurrWaterSystem.NeedsUpdate())
            {
                using (var builder = renderGraph.AddUnsafePass<SimulationData>("PURR Water Update", out _, s_SimulationSampler))
                {
                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (SimulationData d, UnsafeGraphContext ctx) =>
                        PurrWaterSystem.Simulate(CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd)));
                }
            }

            if (m_Draws.Count == 0 || !resourceData.activeColorTexture.IsValid() || !resourceData.activeDepthTexture.IsValid())
                return;

            int width = Mathf.Max(1, cameraData.cameraTargetDescriptor.width), height = Mathf.Max(1, cameraData.cameraTargetDescriptor.height);
            bool hasDepth = resourceData.cameraDepthTexture.IsValid();

            if ((m_AnyHigh && planarReflections || m_Testable) && s_SsprShader == null && SystemInfo.supportsComputeShaders)
                s_SsprShader = Resources.Load<ComputeShader>("PurrWater/PurrWaterSSPR");
            if (m_Testable && hasDepth)
                PurrWaterVisibility.Record(renderGraph, cameraData, resourceData.cameraDepthTexture, s_SsprShader, m_Viewed, width, height);

            // the scene colour for the refraction of High surfaces (black where there is none)
            TextureHandle sceneColor = renderGraph.defaultResources.blackTexture;
            bool copied = false;
            if (m_AnyHigh)
            {
                if (!m_Msaa && !resourceData.isActiveTargetBackBuffer)
                {
                    var desc = renderGraph.GetTextureDesc(resourceData.activeColorTexture);
                    desc.name = "_PurrWaterSceneColor";
                    desc.clearBuffer = false;
                    desc.msaaSamples = MSAASamples.None;
                    desc.depthBufferBits = DepthBits.None;
                    sceneColor = renderGraph.CreateTexture(desc);
                    renderGraph.AddBlitPass(resourceData.activeColorTexture, sceneColor, Vector2.one, Vector2.zero, passName: "PURR Water Copy Colour");
                    copied = true;
                }
                else if (resourceData.cameraOpaqueTexture.IsValid())
                {
                    sceneColor = resourceData.cameraOpaqueTexture;
                    copied = true;
                }
            }

            // screen-space planar reflections of the water plane
            TextureHandle planar = renderGraph.defaultResources.blackTexture;
            bool hasPlanar = false;
            bool mirrored = PurrPlanarReflections.Covers(m_ReflectionPlane, cameraData.camera); // by a planar reflection probe
            if (m_AnyHigh && planarReflections && !m_Hidden && !mirrored && copied && hasDepth && !float.IsNaN(m_ReflectionPlane) && SystemInfo.supportsComputeShaders)
            {
                if (s_SsprShader != null)
                {
                    var desc = new TextureDesc(width, height)
                    {
                        colorFormat = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp, name = "_PurrWaterPlanarRaw", clearBuffer = false,
                    };
                    var raw = renderGraph.CreateTexture(desc);
                    desc.name = "_PurrWaterPlanar";
                    planar = renderGraph.CreateTexture(desc);
                    var hash = renderGraph.CreateBuffer(new BufferDesc(width * height, 4, GraphicsBuffer.Target.Structured) { name = "PURR Water Planar Hash" });
                    using (var builder = renderGraph.AddComputePass<SsprData>("PURR Water Reflections", out var d, s_SsprSampler))
                    {
                        d.cs = s_SsprShader;
                        d.depth = resourceData.cameraDepthTexture;
                        d.source = sceneColor;
                        d.raw = raw;
                        d.filled = planar;
                        d.hash = hash;
                        d.size = new Vector4(width, height, 1f / width, 1f / height);
                        d.plane = new Vector4(m_ReflectionPlane, 12f, 0f, 0f);
                        d.viewProj = cameraData.GetGPUProjectionMatrix(true) * cameraData.GetViewMatrix();
                        d.invViewProj = d.viewProj.inverse;
                        builder.UseTexture(d.depth, AccessFlags.Read);
                        builder.UseTexture(d.source, AccessFlags.Read);
                        builder.UseTexture(raw, AccessFlags.ReadWrite);
                        builder.UseTexture(planar, AccessFlags.Write);
                        builder.UseBuffer(hash, AccessFlags.ReadWrite);
                        builder.SetRenderFunc(static (SsprData d, ComputeGraphContext ctx) =>
                        {
                            var cmd = ctx.cmd;
                            var cs = d.cs;
                            cmd.SetComputeVectorParam(cs, SsprIds.Size, d.size);
                            cmd.SetComputeVectorParam(cs, SsprIds.Plane, d.plane);
                            cmd.SetComputeMatrixParam(cs, SsprIds.ViewProj, d.viewProj);
                            cmd.SetComputeMatrixParam(cs, SsprIds.InvViewProj, d.invViewProj);
                            int gx = ((int)d.size.x + 7) / 8, gy = ((int)d.size.y + 7) / 8;
                            int clear = cs.FindKernel("Clear"), hashKernel = cs.FindKernel("Hash"), resolve = cs.FindKernel("Resolve"), fill = cs.FindKernel("Fill");
                            cmd.SetComputeBufferParam(cs, clear, SsprIds.Hash, d.hash);
                            cmd.SetComputeTextureParam(cs, clear, SsprIds.Result, d.raw);
                            cmd.DispatchCompute(cs, clear, gx, gy, 1);
                            cmd.SetComputeBufferParam(cs, hashKernel, SsprIds.Hash, d.hash);
                            cmd.SetComputeTextureParam(cs, hashKernel, SsprIds.Depth, d.depth);
                            cmd.DispatchCompute(cs, hashKernel, gx, gy, 1);
                            cmd.SetComputeBufferParam(cs, resolve, SsprIds.Hash, d.hash);
                            cmd.SetComputeTextureParam(cs, resolve, SsprIds.Depth, d.depth);
                            cmd.SetComputeTextureParam(cs, resolve, SsprIds.Source, d.source);
                            cmd.SetComputeTextureParam(cs, resolve, SsprIds.Result, d.raw);
                            cmd.DispatchCompute(cs, resolve, gx, gy, 1);
                            cmd.SetComputeBufferParam(cs, fill, SsprIds.Hash, d.hash);
                            cmd.SetComputeTextureParam(cs, fill, SsprIds.ResultRead, d.raw);
                            cmd.SetComputeTextureParam(cs, fill, SsprIds.Filled, d.filled);
                            cmd.DispatchCompute(cs, fill, gx, gy, 1);
                        });
                    }
                    hasPlanar = true;
                }
            }

            using (var builder = renderGraph.AddRasterRenderPass<DrawData>(passName, out var data, profilingSampler))
            {
                data.draws = m_Draws;
                data.sceneColor = sceneColor;
                builder.UseTexture(sceneColor, AccessFlags.Read);
                data.sceneColorTexel = new Vector4(1f / width, 1f / height, width, height);
                data.planar = planar;
                builder.UseTexture(planar, AccessFlags.Read);
                data.planarParams = new Vector4(hasPlanar ? 1f : 0f, 3f, hasPlanar ? m_ReflectionPlane : 0f, 0f);
                if (hasDepth)
                    builder.UseTexture(resourceData.cameraDepthTexture, AccessFlags.Read);
                data.hasDepth = hasDepth ? 1f : 0f;
                data.frame = new Vector4(PurrSunShadow.providerBound ? 1f : 0f, hasDepth && !hasPlanar && !mirrored ? reflectionSteps : 0, 150f, 0.6f);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.ReadWrite);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (DrawData d, RasterGraphContext ctx) =>
                {
                    var cmd = ctx.cmd;
                    cmd.SetGlobalTexture(s_SceneColorId, d.sceneColor);
                    cmd.SetGlobalVector(s_SceneColorTexelId, d.sceneColorTexel);
                    cmd.SetGlobalTexture(s_PlanarId, d.planar);
                    cmd.SetGlobalVector(s_PlanarParamsId, d.planarParams);
                    cmd.SetGlobalVector(s_FrameId, d.frame);
                    cmd.SetGlobalFloat(s_HasDepthId, d.hasDepth);
                    foreach (var draw in d.draws)
                        cmd.DrawMesh(draw.mesh, draw.matrix, draw.material, 0, draw.pass, draw.properties);
                });
            }
        }

        internal static void Cleanup()
        {
            PurrWaterVisibility.Cleanup();
            s_SsprShader = null;
            PurrWaterSystem.Cleanup();
        }
    }
}

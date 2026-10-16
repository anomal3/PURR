using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Fog: the fog over the camera's opaque objects and sky, blended into the camera colour before the transparent
    /// objects (HDRP's opaque atmospheric scattering pass; <see cref="PurrFog"/>); its parameters stay set for the transparent
    /// objects, which fog themselves (ShaderLibrary/PURR/PurrFog.hlsl).
    /// </summary>
    sealed class PurrFogPass : ScriptableRenderPass
    {
        static readonly int s_Params0Id = Shader.PropertyToID("_PurrFogParams0");
        static readonly int s_Params1Id = Shader.PropertyToID("_PurrFogParams1");
        static readonly int s_ColorId = Shader.PropertyToID("_PurrFogColor");

        Material m_Material;
        PurrFog m_Settings;

        public PurrFogPass()
        {
            profilingSampler = new ProfilingSampler("PURR Fog");
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        public void Setup(Material material, PurrFog settings)
        {
            m_Material = material;
            m_Settings = settings;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        /// <summary>No fog for the camera about to render (PurrGlobalsPass: transparent surfaces fog themselves where the pass
        /// runs).</summary>
        internal static void SetOff(CommandBuffer cmd)
        {
            cmd.SetGlobalVector(s_Params0Id, Vector4.zero);
            PurrVolumetricFogPass.Bind(cmd, default);
        }

        class PassData
        {
            public Material material;
            public Vector4 params0, params1, color;
            public PurrVolumetricFogPass.Result volumetric;
            public TextureHandle volumetricTexture;
        }

        // HDRP: exp(-d / H) = 0.001 at the layer's depth d
        static float ScaleHeightFromLayerDepth(float d) => d * 0.144765f;

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            if (m_Material == null || m_Settings == null || !depth.IsValid() || !resourceData.activeColorTexture.IsValid())
                return;

            var s = m_Settings;
            float extinction = 1f / Mathf.Max(s.meanFreePath.value, 1f);
            float scaleHeight = ScaleHeightFromLayerDepth(Mathf.Max(0.01f, s.maximumHeight.value - s.baseHeight.value));
            bool skyColor = s.colorMode.value == PurrFogColorMode.SkyColor;
            Color c = skyColor ? s.tint.value : s.color.value;

            using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var data, profilingSampler))
            {
                data.material = m_Material;
                data.params0 = new Vector4(extinction, s.baseHeight.value, 1f / scaleHeight, scaleHeight);
                float mipRange = Mathf.Max(s.mipFogFar.value - s.mipFogNear.value, 1e-3f);
                data.params1 = new Vector4(s.maxFogDistance.value, s.mipFogNear.value, 1f / mipRange, s.mipFogMaxMip.value);
                data.color = new Vector4(c.r, c.g, c.b, skyColor ? 1f : 0f);
                data.volumetric = PurrVolumetricFogPass.current; // this camera's (its pass recorded first, or none)
                if (data.volumetric.active)
                {
                    data.volumetricTexture = renderGraph.ImportTexture(data.volumetric.texture);
                    builder.UseTexture(data.volumetricTexture, AccessFlags.Read);
                }
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.UseTexture(depth, AccessFlags.Read);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                {
                    ctx.cmd.SetGlobalVector(s_Params0Id, d.params0);
                    ctx.cmd.SetGlobalVector(s_Params1Id, d.params1);
                    ctx.cmd.SetGlobalVector(s_ColorId, d.color);
                    PurrVolumetricFogPass.Bind(ctx.cmd, d.volumetric, d.volumetricTexture);
                    Blitter.BlitTexture(ctx.cmd, new Vector4(1f, 1f, 0f, 0f), d.material, 0);
                });
            }
        }
    }
}

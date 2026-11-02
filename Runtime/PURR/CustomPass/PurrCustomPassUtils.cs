using UnityEngine.Rendering.RendererUtils;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR Custom Pass: helpers for <see cref="PurrCustomPass"/>.Execute (HDRP's CustomPassUtils, the common part).</summary>
    public static class PurrCustomPassUtils
    {
        /// <summary>URP's forward shader passes (lit, unlit) and the cross-pipeline unlit pass.</summary>
        public static readonly ShaderTagId[] litForwardTags =
        {
            new ShaderTagId("UniversalForward"),
            new ShaderTagId("UniversalForwardOnly"),
            new ShaderTagId("SRPDefaultUnlit"),
        };

        /// <summary>URP's depth-only shader pass.</summary>
        public static readonly ShaderTagId[] depthTags =
        {
            new ShaderTagId("DepthOnly"),
        };

        static readonly RenderQueueRange k_OpaqueNoAlphaTest = new RenderQueueRange(1000, 2449);
        static readonly RenderQueueRange k_OpaqueAlphaTest = new RenderQueueRange(2450, 2500);
        static readonly RenderQueueRange k_AllOpaque = new RenderQueueRange(1000, 2500);
        static readonly RenderQueueRange k_AfterPostProcessOpaque = new RenderQueueRange(2501, 2510);
        static readonly RenderQueueRange k_PreRefraction = new RenderQueueRange(2650, 2850);
        static readonly RenderQueueRange k_Transparent = new RenderQueueRange(2900, 3100);
        static readonly RenderQueueRange k_LowTransparent = new RenderQueueRange(3300, 3500);
        static readonly RenderQueueRange k_AllTransparent = new RenderQueueRange(2650, 3100);
        static readonly RenderQueueRange k_AllTransparentWithLowRes = new RenderQueueRange(2650, 3500);
        static readonly RenderQueueRange k_AfterPostProcessTransparent = new RenderQueueRange(3600, 3800);
        static readonly RenderQueueRange k_Overlay = new RenderQueueRange(4000, 5000);
        static readonly RenderQueueRange k_All = new RenderQueueRange(0, 5000);

        /// <summary>The render queue range of a render queue type (HDRP's ranges).</summary>
        public static RenderQueueRange GetRenderQueueRangeFromRenderQueueType(PurrCustomPass.RenderQueueType type)
        {
            switch (type)
            {
                case PurrCustomPass.RenderQueueType.OpaqueNoAlphaTest: return k_OpaqueNoAlphaTest;
                case PurrCustomPass.RenderQueueType.OpaqueAlphaTest: return k_OpaqueAlphaTest;
                case PurrCustomPass.RenderQueueType.AllOpaque: return k_AllOpaque;
                case PurrCustomPass.RenderQueueType.AfterPostProcessOpaque: return k_AfterPostProcessOpaque;
                case PurrCustomPass.RenderQueueType.PreRefraction: return k_PreRefraction;
                case PurrCustomPass.RenderQueueType.Transparent: return k_Transparent;
                case PurrCustomPass.RenderQueueType.LowTransparent: return k_LowTransparent;
                case PurrCustomPass.RenderQueueType.AllTransparent: return k_AllTransparent;
                case PurrCustomPass.RenderQueueType.AllTransparentWithLowRes: return k_AllTransparentWithLowRes;
                case PurrCustomPass.RenderQueueType.AfterPostProcessTransparent: return k_AfterPostProcessTransparent;
                case PurrCustomPass.RenderQueueType.Overlay: return k_Overlay;
                case PurrCustomPass.RenderQueueType.All:
                default: return k_All;
            }
        }

        /// <summary>
        /// Draws the camera's visible renderers of the layers into the bound target (URP's forward passes, or the override material).
        /// </summary>
        /// <param name="ctx">The custom pass context.</param>
        /// <param name="layerMask">The layers drawn.</param>
        /// <param name="renderQueueFilter">The render queues drawn.</param>
        /// <param name="overrideMaterial">A material replacing the renderers' (optional).</param>
        /// <param name="overrideMaterialIndex">The override material's pass.</param>
        /// <param name="overrideRenderState">Render states overridden (depth, stencil, blend).</param>
        /// <param name="sorting">How the renderers are sorted.</param>
        /// <param name="renderingLayerMask">The rendering layers drawn.</param>
        public static void DrawRenderers(in PurrCustomPassContext ctx, LayerMask layerMask, PurrCustomPass.RenderQueueType renderQueueFilter = PurrCustomPass.RenderQueueType.All,
            Material overrideMaterial = null, int overrideMaterialIndex = 0, RenderStateBlock overrideRenderState = default(RenderStateBlock),
            SortingCriteria sorting = SortingCriteria.CommonOpaque, uint renderingLayerMask = uint.MaxValue)
            => DrawRenderers(ctx, litForwardTags, layerMask, renderQueueFilter, overrideMaterial, overrideMaterialIndex, overrideRenderState, sorting, renderingLayerMask);

        /// <summary>Draws the camera's visible renderers of the layers with these shader passes into the bound target.</summary>
        public static void DrawRenderers(in PurrCustomPassContext ctx, ShaderTagId[] shaderTags, LayerMask layerMask,
            PurrCustomPass.RenderQueueType renderQueueFilter = PurrCustomPass.RenderQueueType.All, Material overrideMaterial = null, int overrideMaterialIndex = 0,
            RenderStateBlock overrideRenderState = default(RenderStateBlock), SortingCriteria sorting = SortingCriteria.CommonOpaque, uint renderingLayerMask = uint.MaxValue)
        {
            var desc = new RendererListDesc(shaderTags, ctx.cullingResults, ctx.camera)
            {
                rendererConfiguration = DefaultPerObjectData,
                renderQueueRange = GetRenderQueueRangeFromRenderQueueType(renderQueueFilter),
                sortingCriteria = sorting,
                overrideMaterial = overrideMaterial,
                overrideMaterialPassIndex = overrideMaterialIndex,
                excludeObjectMotionVectors = false,
                renderingLayerMask = renderingLayerMask,
                layerMask = layerMask,
                stateBlock = overrideRenderState,
            };
            DrawRendererList(ctx, desc);
        }

        /// <summary>The per-object data URP's forward passes use (light probes, lightmaps, reflection probes, shadow mask, light indices).</summary>
        public const PerObjectData DefaultPerObjectData = PerObjectData.LightProbe | PerObjectData.LightProbeProxyVolume | PerObjectData.Lightmaps |
            PerObjectData.ReflectionProbes | PerObjectData.OcclusionProbe | PerObjectData.ShadowMask | PerObjectData.LightData | PerObjectData.LightIndices;

        /// <summary>Draws a renderer list description with the frame's render context.</summary>
        public static void DrawRendererList(in PurrCustomPassContext ctx, RendererListDesc desc)
        {
            var renderContext = ctx.renderContext;
            CoreUtils.DrawRendererList(ctx.cmd, renderContext.CreateRendererList(desc));
        }

        /// <summary>
        /// Draws a full-screen triangle with a material into the bound target (or into <paramref name="colorBuffer"/> when given).
        /// The material's shader makes the triangle from SV_VertexID (URP's Blit.hlsl Vert, Fullscreen Shader Graph).
        /// </summary>
        /// <param name="ctx">The custom pass context.</param>
        /// <param name="material">The material.</param>
        /// <param name="shaderPassId">The material's pass.</param>
        /// <param name="properties">Optional property block (ctx.propertyBlock is a temporary one).</param>
        /// <param name="colorBuffer">Optional target bound first.</param>
        /// <param name="depthBuffer">Optional depth bound with it.</param>
        public static void FullScreenPass(in PurrCustomPassContext ctx, Material material, int shaderPassId = 0, MaterialPropertyBlock properties = null,
            RTHandle colorBuffer = null, RTHandle depthBuffer = null)
        {
            if (material == null)
                return;
            if (colorBuffer != null)
            {
                if (depthBuffer != null)
                    CoreUtils.SetRenderTarget(ctx.cmd, colorBuffer, depthBuffer);
                else
                    CoreUtils.SetRenderTarget(ctx.cmd, colorBuffer);
            }
            CoreUtils.DrawFullScreen(ctx.cmd, material, properties, shaderPassId);
        }

        /// <summary>Clears the custom color (to <paramref name="clearColor"/>) and depth buffers.</summary>
        public static void ClearCustomBuffers(in PurrCustomPassContext ctx, Color clearColor = default)
        {
            if (ctx.customColorBuffer != null)
                CoreUtils.SetRenderTarget(ctx.cmd, ctx.customColorBuffer.Value, ClearFlag.Color, clearColor);
            if (ctx.customDepthBuffer != null)
                CoreUtils.SetRenderTarget(ctx.cmd, ctx.customDepthBuffer.Value, ClearFlag.DepthStencil, Color.clear);
        }

        /// <summary>Copies a texture into another (bilinear, scaled to the destination; mips 0).</summary>
        public static void Copy(in PurrCustomPassContext ctx, RTHandle source, RTHandle destination)
        {
            if (source == null || destination == null)
                return;
            Blitter.BlitCameraTexture(ctx.cmd, source, destination);
        }
    }
}

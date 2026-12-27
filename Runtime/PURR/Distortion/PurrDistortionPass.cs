using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Distortion: HDRP's distortion after the transparent objects, before post-processing
    /// (HDRenderPipeline.RenderGraph.cs: AccumulateDistortion, RenderDistortion). The transparent renderers' passes tagged
    /// "DistortionVectors" (PURR/Unlit, PURR/Lit with Distortion on; HDRP's ShaderPassDistortion) add their screen offsets
    /// (pixels) and blur into an RGBA16F distortion buffer - x, y the offset, z "a distortion source", w the blur -
    /// with their own depth test against the opaque depth (_CameraDepthTexture); the camera's colour is then copied
    /// with mips (HDRP's rough distortion color pyramid; box-filtered mips here) and written back shifted by the offsets,
    /// from the mip the blur asks for (PurrApplyDistortion.shader, HDRP's ApplyDistortion.shader). A camera with nothing that
    /// distorts in view gets none of it.
    /// </summary>
    sealed class PurrDistortionPass : ScriptableRenderPass
    {
        static readonly ShaderTagId s_Tag = new ShaderTagId("DistortionVectors");
        static readonly int s_BufferId = Shader.PropertyToID("_PurrDistortionBuffer");
        static readonly int s_ColorId = Shader.PropertyToID("_PurrDistortionColor");
        static readonly int s_SizeId = Shader.PropertyToID("_PurrDistortionSize");
        static readonly int s_ParamsId = Shader.PropertyToID("_PurrDistortionParams");
        static readonly ProfilingSampler s_AccumulateSampler = new ProfilingSampler("PURR Accumulate Distortion");
        static readonly ProfilingSampler s_PyramidSampler = new ProfilingSampler("PURR Distortion Color Pyramid");

        static PurrDistortionPass s_Pass;
        static Material s_Material;

        /// <summary>
        /// A/B switch for tools: the distortion buffer is drawn but not applied (the settings' setters throw in Play Mode
        /// from outside).
        /// </summary>
        public static bool applyEnabled = true;

        public PurrDistortionPass()
        {
            profilingSampler = new ProfilingSampler("PURR Apply Distortion");
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
        }

        // PurrPasses.AddRenderPasses: Game and Scene view cameras (not XR), where the render feature is on
        internal static void AddTo(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            if (!PurrRenderFeatures.Current.distortion)
                return;
            ref var cameraData = ref renderingData.cameraData;
            var type = cameraData.cameraType;
            if ((type != CameraType.Game && type != CameraType.SceneView) || cameraData.xr.enabled || cameraData.cameraTargetDescriptor.msaaSamples > 1)
                return;
            if (s_Material == null)
            {
                var shader = Resources.Load<Shader>("PurrApplyDistortion");
                if (shader == null || !shader.isSupported)
                    return;
                s_Material = CoreUtils.CreateEngineMaterial(shader);
            }
            if (!AnythingDistorts(cameraData.camera, ref renderingData))
                return;
            s_Pass ??= new PurrDistortionPass();
            s_Pass.ConfigureInput(ScriptableRenderPassInput.Depth); // _CameraDepthTexture: the distortion's depth test
            renderer.EnqueuePass(s_Pass);
        }

        static readonly List<RendererList> s_Lists = new List<RendererList>(1);

        /// <summary>A/B switch for tools: off, the passes run for every camera.</summary>
        internal static bool skipEmpty = true;

        // the culled transparent renderers have a DistortionVectors pass switched on (the engine's own filtering of the list)
        static bool AnythingDistorts(Camera camera, ref RenderingData renderingData)
        {
            if (!skipEmpty)
                return true;
            var context = PurrPasses.renderContext;
            var drawing = new DrawingSettings(s_Tag, new SortingSettings(camera));
            var filtering = new FilteringSettings(RenderQueueRange.transparent, camera.cullingMask);
            var parameters = new RendererListParams(renderingData.cullResults, drawing, filtering);
            var list = context.CreateRendererList(ref parameters);
            if (!list.isValid)
                return true;
            s_Lists.Clear();
            s_Lists.Add(list);
            context.PrepareRendererListsAsync(s_Lists);
            return context.QueryRendererListStatus(list) != RendererListStatus.kRendererListEmpty;
        }

        internal static void Cleanup()
        {
            CoreUtils.Destroy(s_Material);
            s_Material = null;
            s_Pass = null;
        }

        class AccumulateData
        {
            public RendererListHandle list;
        }

        class PyramidData
        {
            public TextureHandle source, pyramid;
        }

        class ApplyData
        {
            public Material material;
            public TextureHandle buffer, pyramid;
            public Vector4 size, parameters;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var renderingData = frameData.Get<UniversalRenderingData>();
            var lightData = frameData.Get<UniversalLightData>();
            if (s_Material == null || resourceData.isActiveTargetBackBuffer || cameraData.cameraTargetDescriptor.msaaSamples > 1)
                return;
            TextureHandle color = resourceData.activeColorTexture;
            TextureHandle depth = resourceData.cameraDepthTexture;
            if (!color.IsValid() || !depth.IsValid())
                return;
            var colorDesc = renderGraph.GetTextureDesc(color);
            int width = colorDesc.width, height = colorDesc.height;
            if (width <= 0 || height <= 0)
                return;

            // HDRP's AccumulateDistortion: the DistortionVectors passes of the transparent renderers (their blend states:
            // Add, Multiply, Replace) into a cleared buffer; the depth test is the material's own (_DistortionDepthTest)
            var buffer = renderGraph.CreateTexture(new TextureDesc(width, height)
            {
                format = GraphicsFormat.R16G16B16A16_SFloat, // HDRP's Builtin.GetDistortionBufferFormat()
                clearBuffer = true,
                clearColor = Color.clear,
                name = "PURR Distortion",
            });
            using (var builder = renderGraph.AddRasterRenderPass<AccumulateData>("PURR Accumulate Distortion", out var data, s_AccumulateSampler))
            {
                var drawing = RenderingUtils.CreateDrawingSettings(s_Tag, renderingData, cameraData, lightData, SortingCriteria.CommonTransparent);
                var filtering = new FilteringSettings(RenderQueueRange.transparent, cameraData.camera.cullingMask);
                data.list = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawing, filtering));
                builder.UseRendererList(data.list);
                builder.SetRenderAttachment(buffer, 0, AccessFlags.Write);
                builder.UseTexture(depth, AccessFlags.Read); // _CameraDepthTexture
                builder.UseAllGlobalTextures(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (AccumulateData d, RasterGraphContext ctx) => ctx.cmd.DrawRendererList(d.list));
            }
            if (!applyEnabled)
                return;

            // HDRP's rough distortion colour pyramid: the camera's colour with its mips (box-filtered by GenerateMips)
            int mipCount = 1 + Mathf.FloorToInt(Mathf.Log(Mathf.Max(width, height), 2f));
            var pyramid = renderGraph.CreateTexture(new TextureDesc(width, height)
            {
                format = colorDesc.format,
                useMipMap = true,
                autoGenerateMips = false,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = false,
                name = "PURR Distortion Color Pyramid",
            });
            using (var builder = renderGraph.AddUnsafePass<PyramidData>("PURR Distortion Color Pyramid", out var data, s_PyramidSampler))
            {
                data.source = color;
                data.pyramid = pyramid;
                builder.UseTexture(color, AccessFlags.Read);
                builder.UseTexture(pyramid, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PyramidData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    Blitter.BlitCameraTexture(cmd, d.source, d.pyramid);
                    cmd.GenerateMips((RenderTexture)d.pyramid);
                });
            }

            // HDRP's ApplyDistortion: the colour shifted by the buffer's offsets, from the pyramid's mips, written back
            using (var builder = renderGraph.AddRasterRenderPass<ApplyData>(passName, out var data, profilingSampler))
            {
                data.material = s_Material;
                data.buffer = buffer;
                data.pyramid = pyramid;
                data.size = new Vector4(width, height, 1f / width, 1f / height);
                data.parameters = new Vector4(mipCount, 0f, 0f, 0f);
                builder.UseTexture(buffer, AccessFlags.Read);
                builder.UseTexture(pyramid, AccessFlags.Read);
                builder.SetRenderAttachment(color, 0, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (ApplyData d, RasterGraphContext ctx) =>
                {
                    ctx.cmd.SetGlobalTexture(s_BufferId, d.buffer);
                    ctx.cmd.SetGlobalTexture(s_ColorId, d.pyramid);
                    ctx.cmd.SetGlobalVector(s_SizeId, d.size);
                    ctx.cmd.SetGlobalVector(s_ParamsId, d.parameters);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 0, MeshTopology.Triangles, 3, 1);
                });
            }
        }
    }
}

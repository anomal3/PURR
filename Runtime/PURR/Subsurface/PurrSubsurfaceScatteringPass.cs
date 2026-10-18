using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Subsurface Scattering's passes (see <see cref="PurrSubsurfaceScattering"/>) after the opaque objects: PURR/Lit's
    /// pass PurrSubsurface draws the SSS materials' diffuse irradiance and profile over the forward pass's depth (ZTest
    /// Equal), PurrSubsurfaceScattering.compute blurs it with each pixel's diffusion profile into colour + post-scatter albedo
    /// x (blurred - unblurred), Hidden/PURR/SubsurfaceComposite writes that back into the camera colour at the SSS pixels.
    /// The forward pass's colour stays as it is where nothing scatters - the materials render the same without the volume.
    /// </summary>
    sealed class PurrSubsurfaceScatteringPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Subsurface Scattering");
        static readonly ProfilingSampler s_DrawSampler = new ProfilingSampler("PURR Subsurface Irradiance");
        static readonly ProfilingSampler s_CompositeSampler = new ProfilingSampler("PURR Subsurface Composite");
        static readonly ShaderTagId s_Tag = new ShaderTagId("PurrSubsurface");

        internal static class Ids
        {
            public static readonly int ShapeParams = Shader.PropertyToID("_PurrSssShapeParams");
            public static readonly int ScaleParams = Shader.PropertyToID("_PurrSssScaleParams");
            public static readonly int BorderAndHash = Shader.PropertyToID("_PurrSssBorderAndHash");
            public static readonly int Globals = Shader.PropertyToID("_PurrSssGlobals");
            public static readonly int Irradiance = Shader.PropertyToID("_PurrSssIrradiance");
            public static readonly int Profile = Shader.PropertyToID("_PurrSssProfile");
            public static readonly int Depth = Shader.PropertyToID("_PurrSssDepth");
            public static readonly int Color = Shader.PropertyToID("_PurrSssColor");
            public static readonly int Output = Shader.PropertyToID("_PurrSssOutput");
            public static readonly int Size = Shader.PropertyToID("_PurrSssSize");
            public static readonly int Z = Shader.PropertyToID("_PurrSssZ");
        }

        const int k_ProfileCount = 16;
        static readonly Vector4[] s_Shape = new Vector4[k_ProfileCount];
        static readonly Vector4[] s_Scale = new Vector4[k_ProfileCount];
        static readonly Vector4[] s_BorderAndHash = new Vector4[k_ProfileCount];

        /// <summary>Debug: 1 shows the irradiance at the SSS pixels, 3 removes their diffuse part.</summary>
        public static int debugView;

        ComputeShader m_Shader;
        Material m_Material;
        PurrSubsurfaceScattering m_Settings;
        int m_Kernel = -1;
        int m_Frame;

        public PurrSubsurfaceScatteringPass()
        {
            profilingSampler = s_Sampler;
            renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
        }

        public bool Setup(ComputeShader shader, Material material, PurrSubsurfaceScattering settings)
        {
            if (shader == null || material == null)
                return false;
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_Kernel = shader.FindKernel("Scatter");
            }
            m_Material = material;
            m_Settings = settings;
            return true;
        }

        /// <summary>
        /// The profile tables as globals for the camera about to render (before its opaque objects: PURR/Lit's transmission
        /// reads them in the forward pass) - the volume's profiles whether or not its scattering is enabled; neutral without.
        /// </summary>
        internal static void SetGlobals(PurrSubsurfaceScattering settings)
        {
            var globals = FillProfiles(settings);
            Shader.SetGlobalVectorArray(Ids.ShapeParams, s_Shape);
            Shader.SetGlobalVectorArray(Ids.ScaleParams, s_Scale);
            Shader.SetGlobalVectorArray(Ids.BorderAndHash, s_BorderAndHash);
            Shader.SetGlobalVector(Ids.Globals, globals);
        }

        // the volume's profiles into the shaders' tables (index 0: neutral); x of the globals: the table's length
        static Vector4 FillProfiles(PurrSubsurfaceScattering settings)
        {
            s_Shape[0] = new Vector4(16777216f, 16777216f, 16777216f, 0f);
            s_Scale[0] = new Vector4(1f, 0f, 0f, 1f);
            s_BorderAndHash[0] = Vector4.zero;
            int count = 1;
            uint postScatter = 0;
            uint thick = 0;
            var list = settings != null ? settings.diffusionProfiles.value : null;
            if (list != null)
                for (int i = 0; i < list.Length && count < k_ProfileCount; i++)
                {
                    var p = list[i];
                    if (p == null)
                        continue;
                    if (p.hash == 0 || p.shapeParams == Vector4.zero)
                        p.Validate();
                    s_Shape[count] = p.shapeParams;
                    s_Scale[count] = p.scaleParams;
                    var tint = p.transmissionTint;
                    s_BorderAndHash[count] = new Vector4(tint.r * 0.25f, tint.g * 0.25f, tint.b * 0.25f, p.hashAsFloat); // HDRP: premultiplied by 1/4
                    if (p.texturingMode == PurrDiffusionProfile.TexturingMode.PostScatter)
                        postScatter |= 1u << count;
                    if (p.transmissionMode == PurrDiffusionProfile.TransmissionMode.Regular)
                        thick |= 1u << (16 + count);
                    count++;
                }
            for (int i = count; i < k_ProfileCount; i++)
            {
                s_Shape[i] = s_Shape[0];
                s_Scale[i] = s_Scale[0];
                s_BorderAndHash[i] = Vector4.zero;
            }
            return new Vector4(count, System.BitConverter.Int32BitsToSingle((int)(postScatter | thick)), settings != null ? settings.sampleBudget.value : 0, debugView == 3 ? 3f : 1f);
        }

        class DrawData
        {
            public RendererListHandle list;
            public Vector4 globals;
        }

        class ScatterData
        {
            public ComputeShader cs;
            public int kernel;
            public TextureHandle irradiance, profile, depth, color, output;
            public Vector4 size, z, globals;
            public int width, height;
        }

        class CompositeData
        {
            public Material material;
            public TextureHandle irradiance, output;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var renderingData = frameData.Get<UniversalRenderingData>();
            var lightData = frameData.Get<UniversalLightData>();
            var color = resourceData.activeColorTexture;
            var depth = resourceData.activeDepthTexture;
            if (m_Settings == null || !color.IsValid() || !depth.IsValid())
                return;
            var camera = cameraData.camera;
            int width = cameraData.cameraTargetDescriptor.width, height = cameraData.cameraTargetDescriptor.height;

            var irradiance = renderGraph.CreateTexture(new TextureDesc(width, height)
            { format = GraphicsFormat.R16G16B16A16_SFloat, name = "PURR SSS Irradiance" });
            var profile = renderGraph.CreateTexture(new TextureDesc(width, height)
            { format = GraphicsFormat.R8G8B8A8_UNorm, name = "PURR SSS Profile", clearBuffer = false });

            // the SSS materials' irradiance over the forward pass's depth
            using (var builder = renderGraph.AddRasterRenderPass<DrawData>("PURR Subsurface Irradiance", out var data, s_DrawSampler))
            {
                var drawing = RenderingUtils.CreateDrawingSettings(s_Tag, renderingData, cameraData, lightData, SortingCriteria.OptimizeStateChanges);
                var filtering = new FilteringSettings(RenderQueueRange.opaque, cameraData.camera.cullingMask);
                data.list = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawing, filtering));
                data.globals = FillProfiles(m_Settings);
                builder.UseRendererList(data.list);
                builder.SetRenderAttachment(irradiance, 0, AccessFlags.Write);
                builder.SetRenderAttachment(profile, 1, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(depth, AccessFlags.Read);
                builder.UseAllGlobalTextures(true); // the forward lighting's inputs: screen-space shadows, AO, PURR GI ...
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (DrawData d, RasterGraphContext ctx) =>
                {
                    ctx.cmd.SetGlobalVectorArray(Ids.ShapeParams, s_Shape);
                    ctx.cmd.SetGlobalVectorArray(Ids.ScaleParams, s_Scale);
                    ctx.cmd.SetGlobalVectorArray(Ids.BorderAndHash, s_BorderAndHash);
                    ctx.cmd.SetGlobalVector(Ids.Globals, d.globals);
                    ctx.cmd.ClearRenderTarget(RTClearFlags.Color, Color.clear, 1f, 0); // irradiance 0: no SSS material
                    ctx.cmd.DrawRendererList(d.list);
                });
            }

            // the blur
            var output = renderGraph.CreateTexture(new TextureDesc(width, height)
            { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR SSS Output" });
            using (var builder = renderGraph.AddComputePass<ScatterData>("PURR Subsurface Scattering", out var data, s_Sampler))
            {
                float near = camera.nearClipPlane, far = camera.farClipPlane;
                data.z = SystemInfo.usesReversedZBuffer
                    ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                    : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);
                var proj = camera.projectionMatrix;
                m_Frame = (m_Frame + 1) & 0xFFFF;
                data.size = new Vector4(width, height, 2f / (Mathf.Abs(proj.m11) * height), m_Frame);
                data.cs = m_Shader;
                data.kernel = m_Kernel;
                data.globals = FillProfiles(m_Settings);
                data.irradiance = irradiance;
                data.profile = profile;
                data.depth = depth;
                data.color = color;
                data.output = output;
                data.width = width;
                data.height = height;
                builder.UseTexture(irradiance, AccessFlags.Read);
                builder.UseTexture(profile, AccessFlags.Read);
                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(color, AccessFlags.Read);
                builder.UseTexture(output, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (ScatterData d, ComputeGraphContext ctx) =>
                {
                    var cmd = ctx.cmd;
                    cmd.SetComputeVectorParam(d.cs, Ids.Size, d.size);
                    cmd.SetComputeVectorParam(d.cs, Ids.Z, d.z);
                    // compute shaders do not see the global arrays: the profiles once more
                    cmd.SetComputeVectorArrayParam(d.cs, Ids.ShapeParams, s_Shape);
                    cmd.SetComputeVectorArrayParam(d.cs, Ids.ScaleParams, s_Scale);
                    cmd.SetComputeVectorArrayParam(d.cs, Ids.BorderAndHash, s_BorderAndHash);
                    cmd.SetComputeVectorParam(d.cs, Ids.Globals, d.globals);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.Irradiance, d.irradiance);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.Profile, d.profile);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.Depth, d.depth);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.Color, d.color);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.Output, d.output);
                    cmd.DispatchCompute(d.cs, d.kernel, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                });
            }

            // the SSS pixels' new colour
            using (var builder = renderGraph.AddRasterRenderPass<CompositeData>("PURR Subsurface Composite", out var data, s_CompositeSampler))
            {
                data.material = m_Material;
                data.irradiance = irradiance;
                data.output = output;
                builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite); // the other pixels stay
                builder.UseTexture(irradiance, AccessFlags.Read);
                builder.UseTexture(output, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (CompositeData d, RasterGraphContext ctx) =>
                {
                    d.material.SetTexture(Ids.Irradiance, d.irradiance);
                    d.material.SetTexture(Ids.Output, d.output);
                    d.material.SetFloat("_PurrSssDebug", debugView == 1 ? 1f : 0f);
                    Blitter.BlitTexture(ctx.cmd, new Vector4(1f, 1f, 0f, 0f), d.material, 0);
                });
            }
        }
    }
}

using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: the firefly filter of PURR Anti-Flicker (Shaders/PURR/Resources/PurrAntiFlicker.compute) - the first
    /// post-processing pass, before depth of field and TAA: pixels far brighter than all of their neighbours are clamped.
    /// </summary>
    internal sealed class PurrFireflyPass : PostProcessPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Firefly Filter");
        static readonly int s_SourceId = Shader.PropertyToID("_PurrAFSource");
        static readonly int s_OutputId = Shader.PropertyToID("_PurrAFOutput");
        static readonly int s_SizeId = Shader.PropertyToID("_PurrAFSize");
        static readonly int s_FireflyId = Shader.PropertyToID("_PurrAFFirefly");

        ComputeShader m_Shader;
        int m_Kernel;

        class PassData
        {
            public ComputeShader cs;
            public int kernel;
            public Vector2Int size;
            public Vector4 firefly;
            public TextureHandle source, destination;
        }

        public PurrFireflyPass()
        {
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing - 1;
            profilingSampler = s_Sampler;
        }

        public override void Dispose()
        {
            m_Shader = null;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var settings = PurrAntiFlicker.For(volumeStack, cameraData.camera);
            if (settings == null || !settings.fireflyFilter.value || cameraData.xr.enabled || !SystemInfo.supportsComputeShaders)
                return;
            if (m_Shader == null)
            {
                m_Shader = Resources.Load<ComputeShader>("PurrAntiFlicker");
                if (m_Shader == null)
                    return;
                m_Kernel = m_Shader.FindKernel("Firefly");
            }

            var source = resourceData.cameraColor;
            var desc = source.GetDescriptor(renderGraph);
            desc.name = "_PurrFireflyTarget";
            desc.enableRandomWrite = true;
            desc.msaaSamples = MSAASamples.None;
            desc.clearBuffer = false;
            if (!SystemInfo.IsFormatSupported(desc.format, GraphicsFormatUsage.LoadStore))
                desc.format = GraphicsFormat.R16G16B16A16_SFloat;
            var destination = renderGraph.CreateTexture(desc);

            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Firefly Filter", out var data, s_Sampler))
            {
                data.cs = m_Shader;
                data.kernel = m_Kernel;
                data.size = new Vector2Int(desc.width, desc.height);
                data.firefly = new Vector4(settings.fireflyRatio.value, settings.fireflyFloor.value, 0f, 0f);
                data.source = source;
                builder.UseTexture(source, AccessFlags.Read);
                data.destination = destination;
                builder.UseTexture(destination, AccessFlags.Write);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, s_SourceId, d.source);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, s_OutputId, d.destination);
                    cmd.SetComputeVectorParam(d.cs, s_SizeId, new Vector4(d.size.x, d.size.y, 0f, 0f));
                    cmd.SetComputeVectorParam(d.cs, s_FireflyId, d.firefly);
                    cmd.DispatchCompute(d.cs, d.kernel, (d.size.x + 7) / 8, (d.size.y + 7) / 8, 1);
                });
            }
            resourceData.cameraColor = destination;
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Custom Pass: enqueues a render pass per injection point that has passes for the camera (PurrPasses.AddRenderPasses),
    /// and owns the custom color / depth buffers.
    /// </summary>
    internal static class PurrCustomPassSystem
    {
        static readonly PurrCustomPassInjectionPoint[] k_InjectionPoints =
        {
            PurrCustomPassInjectionPoint.BeforeRendering,
            PurrCustomPassInjectionPoint.AfterOpaqueDepthAndNormal,
            PurrCustomPassInjectionPoint.AfterOpaqueColor,
            PurrCustomPassInjectionPoint.AfterOpaqueAndSky,
            PurrCustomPassInjectionPoint.BeforePreRefraction,
            PurrCustomPassInjectionPoint.BeforeTransparent,
            PurrCustomPassInjectionPoint.BeforePostProcess,
            PurrCustomPassInjectionPoint.AfterPostProcess,
        };

        static readonly PurrCustomPassRenderPass[] s_Passes = new PurrCustomPassRenderPass[k_InjectionPoints.Length];
        static readonly List<PurrCustomPassVolume> s_Volumes = new List<PurrCustomPassVolume>();

        static bool s_Hooked;
        static ScriptableRenderContext s_RenderContext;
        static bool s_HasRenderContext;

        static RTHandle s_CustomColor, s_CustomDepth;
        static Lazy<RTHandle> s_CustomColorLazy, s_CustomDepthLazy;
        static Vector2Int s_CustomSize;

        internal static readonly int s_CustomColorTextureId = Shader.PropertyToID("_CustomColorTexture");
        internal static readonly int s_CustomDepthTextureId = Shader.PropertyToID("_CustomDepthTexture");

        /// <summary>The frame's render context: URP's render graph passes do not get it, the custom passes do (CreateRendererList).</summary>
        internal static ScriptableRenderContext renderContext => s_RenderContext;

        internal static void EnsureHooks()
        {
            if (s_Hooked)
                return;
            s_Hooked = true;
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            RenderPipelineManager.endContextRendering += OnEndContextRendering;
        }

        static void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            s_RenderContext = context;
            s_HasRenderContext = true;
        }

        static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            s_RenderContext = context;
            s_HasRenderContext = true;
        }

        static void OnEndContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            s_HasRenderContext = false;
        }

        /// <summary>Enqueues the passes of the injection points with custom passes for the camera being set up.</summary>
        internal static void AddRenderPasses(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            var camera = cameraData.camera;
            if (camera == null || cameraData.cameraType == CameraType.Preview)
                return;
            EnsureHooks();
            if (!s_HasRenderContext)
                return; // the first frame after the hooks, or a camera rendered outside URP's Render: no render context
            bool baseCamera = cameraData.renderType == CameraRenderType.Base;
            PurrCustomPassVolume.Update(camera, baseCamera);
            for (int i = 0; i < k_InjectionPoints.Length; i++)
            {
                var point = k_InjectionPoints[i];
                s_Passes[i] ??= new PurrCustomPassRenderPass(point);
                var pass = s_Passes[i];
                pass.passes.Clear();
                pass.owners.Clear();
                var inputs = point == PurrCustomPassInjectionPoint.AfterOpaqueDepthAndNormal
                    ? ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal
                    : ScriptableRenderPassInput.None;

                // HDRP's order: the global passes, then the volumes (priority)
                if (baseCamera)
                    foreach (var (customPass, _) in PurrCustomPassVolume.GetGlobalCustomPasses(point))
                        if (customPass != null && customPass.WillBeExecuted(camera))
                        {
                            pass.passes.Add(customPass);
                            pass.owners.Add(null);
                            inputs |= customPass.requiredInputs;
                        }
                PurrCustomPassVolume.GetActivePassVolumes(point, s_Volumes);
                foreach (var volume in s_Volumes)
                    foreach (var customPass in volume.customPasses)
                        if (customPass != null && customPass.WillBeExecuted(camera))
                        {
                            pass.passes.Add(customPass);
                            pass.owners.Add(volume);
                            inputs |= customPass.requiredInputs;
                        }
                if (pass.passes.Count == 0)
                    continue;
                pass.renderPassEvent = point.ToRenderPassEvent(renderer.usesDeferredLighting);
                pass.ConfigureInput(inputs);
                renderer.EnqueuePass(pass);
            }
            s_Volumes.Clear();
        }

        /// <summary>The custom buffers' lazy handles for a camera target size (allocated when a pass first uses them).</summary>
        internal static void GetCustomBuffers(int width, int height, out Lazy<RTHandle> color, out Lazy<RTHandle> depth)
        {
            var size = new Vector2Int(Mathf.Max(1, width), Mathf.Max(1, height));
            if (s_CustomColorLazy == null || s_CustomSize != size)
            {
                s_CustomSize = size;
                s_CustomColorLazy = new Lazy<RTHandle>(() =>
                {
                    var desc = new RenderTextureDescriptor(size.x, size.y, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.None) { msaaSamples = 1 };
                    RenderingUtils.ReAllocateHandleIfNeeded(ref s_CustomColor, desc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_PurrCustomPassColor");
                    return s_CustomColor;
                });
                s_CustomDepthLazy = new Lazy<RTHandle>(() =>
                {
                    var desc = new RenderTextureDescriptor(size.x, size.y, GraphicsFormat.None, CoreUtils.GetDefaultDepthStencilFormat()) { msaaSamples = 1 };
                    RenderingUtils.ReAllocateHandleIfNeeded(ref s_CustomDepth, desc, FilterMode.Point, TextureWrapMode.Clamp, name: "_PurrCustomPassDepth");
                    return s_CustomDepth;
                });
            }
            color = s_CustomColorLazy;
            depth = s_CustomDepthLazy;
        }

        /// <summary>Releases the custom buffers and cleans up every custom pass (PurrPasses.Cleanup: URP disposed).</summary>
        internal static void Cleanup()
        {
            PurrCustomPassVolume.CleanupAll();
            s_CustomColor?.Release();
            s_CustomColor = null;
            s_CustomDepth?.Release();
            s_CustomDepth = null;
            s_CustomColorLazy = null;
            s_CustomDepthLazy = null;
            for (int i = 0; i < s_Passes.Length; i++)
                s_Passes[i] = null;
        }
    }

    /// <summary>PURR Custom Pass: one injection point's custom passes for a camera, each a render graph unsafe pass.</summary>
    sealed class PurrCustomPassRenderPass : ScriptableRenderPass
    {
        readonly PurrCustomPassInjectionPoint m_InjectionPoint;
        internal readonly List<PurrCustomPass> passes = new List<PurrCustomPass>();
        internal readonly List<PurrCustomPassVolume> owners = new List<PurrCustomPassVolume>();

        sealed class PassData
        {
            public PurrCustomPass pass;
            public PurrCustomPassVolume owner;
            public PurrCustomPassInjectionPoint injectionPoint;
            public ScriptableRenderContext renderContext;
            public Camera camera;
            public UniversalCameraData cameraData;
            public CullingResults cullingResults;
            public TextureHandle color, depth, normal, motion;
            public Lazy<RTHandle> customColor, customDepth;
        }

        public PurrCustomPassRenderPass(PurrCustomPassInjectionPoint injectionPoint)
        {
            m_InjectionPoint = injectionPoint;
            profilingSampler = new ProfilingSampler("PURR Custom Pass " + injectionPoint);
            renderPassEvent = injectionPoint.ToRenderPassEvent();
            // the frame's color stays an intermediate texture (not the back buffer) for the passes to read and write
            requiresIntermediateTexture = true;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var renderingData = frameData.Get<UniversalRenderingData>();
            if (passes.Count == 0 || resourceData.isActiveTargetBackBuffer)
                return;
            TextureHandle color = resourceData.activeColorTexture;
            if (!color.IsValid())
                return;
            var colorDesc = renderGraph.GetTextureDesc(color);

            // the camera depth only where it matches the color (after post-processing: upscaling, MSAA resolved)
            TextureHandle depth = resourceData.activeDepthID == UniversalResourceData.ActiveID.BackBuffer ? TextureHandle.nullHandle : resourceData.activeDepthTexture;
            if (depth.IsValid())
            {
                var depthDesc = renderGraph.GetTextureDesc(depth);
                if (depthDesc.msaaSamples != colorDesc.msaaSamples ||
                    (depthDesc.sizeMode == TextureSizeMode.Explicit && colorDesc.sizeMode == TextureSizeMode.Explicit &&
                     (depthDesc.width != colorDesc.width || depthDesc.height != colorDesc.height)))
                    depth = TextureHandle.nullHandle;
            }

            // normals and motion vectors only where URP has rendered them
            bool normalsWritten = m_InjectionPoint != PurrCustomPassInjectionPoint.BeforeRendering && m_InjectionPoint != PurrCustomPassInjectionPoint.AfterPostProcess;
            TextureHandle normal = normalsWritten ? resourceData.cameraNormalsTexture : TextureHandle.nullHandle;
            TextureHandle motion = m_InjectionPoint == PurrCustomPassInjectionPoint.BeforePostProcess ? resourceData.motionVectorColor : TextureHandle.nullHandle;

            int width = colorDesc.sizeMode == TextureSizeMode.Explicit ? colorDesc.width : cameraData.cameraTargetDescriptor.width;
            int height = colorDesc.sizeMode == TextureSizeMode.Explicit ? colorDesc.height : cameraData.cameraTargetDescriptor.height;
            PurrCustomPassSystem.GetCustomBuffers(width, height, out var customColor, out var customDepth);

            for (int i = 0; i < passes.Count; i++)
            {
                var customPass = passes[i];
                using (var builder = renderGraph.AddUnsafePass<PassData>(string.IsNullOrEmpty(customPass.name) ? "Custom Pass" : customPass.name,
                           out var data, customPass.profilingSampler))
                {
                    data.pass = customPass;
                    data.owner = owners[i];
                    data.injectionPoint = m_InjectionPoint;
                    data.renderContext = PurrCustomPassSystem.renderContext;
                    data.camera = cameraData.camera;
                    data.cameraData = cameraData;
                    data.cullingResults = renderingData.cullResults;
                    data.customColor = customColor;
                    data.customDepth = customDepth;
                    data.color = color;
                    builder.UseTexture(color, AccessFlags.ReadWrite);
                    data.depth = depth;
                    if (depth.IsValid())
                        builder.UseTexture(depth, AccessFlags.ReadWrite);
                    data.normal = normal;
                    if (normal.IsValid())
                        builder.UseTexture(normal, AccessFlags.Read);
                    data.motion = motion;
                    if (motion.IsValid())
                        builder.UseTexture(motion, AccessFlags.Read);
                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (PassData d, UnsafeGraphContext context) =>
                    {
                        var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                        if (d.customColor.IsValueCreated)
                            cmd.SetGlobalTexture(PurrCustomPassSystem.s_CustomColorTextureId, d.customColor.Value);
                        if (d.customDepth.IsValueCreated)
                            cmd.SetGlobalTexture(PurrCustomPassSystem.s_CustomDepthTextureId, d.customDepth.Value);
                        var ctx = new PurrCustomPassContext(d.renderContext, cmd, d.camera, d.cameraData, d.cullingResults, d.cullingResults,
                            d.color, d.depth, d.normal, d.motion, d.customColor, d.customDepth,
                            context.renderGraphPool.GetTempMaterialPropertyBlock(), d.injectionPoint);
                        d.pass.owner = d.owner;
                        d.pass.currentInjectionPoint = d.injectionPoint;
                        try
                        {
                            d.pass.ExecuteInternal(ctx);
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                        }
                    });
                }
            }
        }
    }
}

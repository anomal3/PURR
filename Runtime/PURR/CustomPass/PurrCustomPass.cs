using System;
using System.Collections.Generic;
using UnityEngine.Serialization;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Custom Pass: HDRP's CustomPass on URP - a piece of rendering that runs at a <see cref="PurrCustomPassInjectionPoint"/>
    /// of the frame, listed in a <see cref="PurrCustomPassVolume"/> (or registered globally). Derive from it, override
    /// <see cref="Execute(PurrCustomPassContext)"/> (and <see cref="Setup"/> / <see cref="Cleanup"/> for your resources);
    /// <see cref="PurrCustomPassContext.cmd"/> records into the frame (a render graph unsafe pass), the camera's buffers are in the context.
    /// </summary>
    [Serializable]
    public abstract class PurrCustomPass
    {
        /// <summary>Name of the pass (profiler, render graph viewer, inspector).</summary>
        public string name
        {
            get => m_Name;
            set
            {
                m_Name = value;
                m_ProfilingSampler = new ProfilingSampler(m_Name);
            }
        }
        [SerializeField, FormerlySerializedAs("name")]
        string m_Name = "Custom Pass";

        internal ProfilingSampler profilingSampler => m_ProfilingSampler ??= new ProfilingSampler(string.IsNullOrEmpty(m_Name) ? "Custom Pass" : m_Name);
        ProfilingSampler m_ProfilingSampler;

        /// <summary>Whether the pass runs.</summary>
        public bool enabled = true;

        /// <summary>Color buffer bound before <see cref="Execute(PurrCustomPassContext)"/> (camera, custom or none).</summary>
        public TargetBuffer targetColorBuffer;

        /// <summary>Depth buffer bound before <see cref="Execute(PurrCustomPassContext)"/> (camera, custom or none). The camera's is
        /// not bound where it does not match the color (after post-processing with upscaling, MSAA).</summary>
        public TargetBuffer targetDepthBuffer;

        /// <summary>Clear applied when the target buffers are bound.</summary>
        public ClearFlag clearFlags;

        [SerializeField]
        internal bool passFoldout;

        [NonSerialized] bool m_IsSetup;
        [NonSerialized] internal PurrCustomPassVolume owner;
        [NonSerialized] internal PurrCustomPassInjectionPoint currentInjectionPoint;

        /// <summary>Target buffers of a pass.</summary>
        public enum TargetBuffer
        {
            /// <summary>The camera's color / depth.</summary>
            Camera,
            /// <summary>PURR's custom color / depth buffers (<see cref="PurrCustomPassContext.customColorBuffer"/>).</summary>
            Custom,
            /// <summary>Nothing bound.</summary>
            None,
        }

        /// <summary>Render queue filters (HDRP's, with HDRP's queue ranges; URP's opaque 2000-2500 and transparent 3000 fall inside).</summary>
        public enum RenderQueueType
        {
            /// <summary>Opaque objects without alpha test (queues 1000-2449).</summary>
            OpaqueNoAlphaTest = 0,
            /// <summary>Opaque objects with alpha test (2450-2500).</summary>
            OpaqueAlphaTest = 1,
            /// <summary>All opaque objects (1000-2500).</summary>
            AllOpaque = 2,
            /// <summary>HDRP's after post-process opaque queues (2501-2510).</summary>
            AfterPostProcessOpaque = 3,
            /// <summary>HDRP's pre-refraction transparent queues (2650-2850).</summary>
            PreRefraction = 4,
            /// <summary>Transparent queues (2900-3100).</summary>
            Transparent = 5,
            /// <summary>HDRP's low resolution transparent queues (3300-3500).</summary>
            LowTransparent = 6,
            /// <summary>All transparent objects (2650-3100).</summary>
            AllTransparent = 7,
            /// <summary>All transparent objects with HDRP's low resolution ones (2650-3500).</summary>
            AllTransparentWithLowRes = 8,
            /// <summary>HDRP's after post-process transparent queues (3600-3800).</summary>
            AfterPostProcessTransparent = 9,
            /// <summary>Overlay (4000-5000).</summary>
            Overlay = 11,
            /// <summary>Everything (0-5000).</summary>
            All = 10,
        }

        /// <summary>Fade of the owning volume (0 outside its fade radius, 1 inside its colliders or global).</summary>
        protected float fadeValue => owner == null ? 1f : owner.fadeValue;

        /// <summary>The injection point the pass runs at.</summary>
        protected PurrCustomPassInjectionPoint injectionPoint => owner == null ? currentInjectionPoint : owner.injectionPoint;

        /// <summary>Whether the pass runs for Scene view cameras.</summary>
        protected virtual bool executeInSceneView => true;

        /// <summary>PURR: URP inputs the pass needs (Depth, Normal, Color, Motion) - URP renders them for the camera
        /// (<see cref="PurrCustomPassContext.cameraNormalBuffer"/> needs Normal outside AfterOpaqueDepthAndNormal).</summary>
        protected internal virtual ScriptableRenderPassInput requiredInputs => ScriptableRenderPassInput.None;

        internal bool WillBeExecuted(Camera camera)
        {
            if (!enabled)
                return false;
            if (camera.cameraType == CameraType.SceneView && !executeInSceneView)
                return false;
            return true;
        }

        /// <summary>Called once before the pass's first <see cref="Execute(PurrCustomPassContext)"/> (allocate resources here).</summary>
        /// <param name="renderContext">The render context of the frame.</param>
        /// <param name="cmd">The command buffer of the frame.</param>
        protected virtual void Setup(ScriptableRenderContext renderContext, CommandBuffer cmd) { }

        /// <summary>Called when the pass renders for a camera.</summary>
        /// <param name="ctx">Command buffer, camera, buffers and culling results.</param>
        protected virtual void Execute(PurrCustomPassContext ctx) { }

        /// <summary>Called when the volume is disabled or URP is disposed (release resources here).</summary>
        protected virtual void Cleanup() { }

        /// <summary>Materials shown at the bottom of the volume's inspector.</summary>
        public virtual IEnumerable<Material> RegisterMaterialForInspector() { yield break; }

        /// <summary>The render queue range of a render queue type (for RendererListDesc / DrawRenderers).</summary>
        protected RenderQueueRange GetRenderQueueRange(RenderQueueType type) => PurrCustomPassUtils.GetRenderQueueRangeFromRenderQueueType(type);

        /// <summary>Binds the targets of the inspector (targetColorBuffer, targetDepthBuffer, clearFlags) - again, after you changed them in Execute.</summary>
        protected void SetRenderTargetAuto(CommandBuffer cmd) => SetCustomPassTarget(cmd, m_Ctx);

        [NonSerialized] PurrCustomPassContext m_Ctx;

        internal void ExecuteInternal(in PurrCustomPassContext ctx)
        {
            m_Ctx = ctx;
            if (!m_IsSetup)
            {
                Setup(ctx.renderContext, ctx.cmd);
                m_IsSetup = true;
            }
            SetCustomPassTarget(ctx.cmd, ctx);
            Execute(ctx);
            m_Ctx = default;
        }

        void SetCustomPassTarget(CommandBuffer cmd, in PurrCustomPassContext ctx)
        {
            if (cmd == null)
                return;
            RTHandle color = targetColorBuffer == TargetBuffer.Custom ? ctx.customColorBuffer?.Value
                : targetColorBuffer == TargetBuffer.Camera ? ctx.cameraColorBuffer : null;
            RTHandle depth = targetDepthBuffer == TargetBuffer.Custom ? ctx.customDepthBuffer?.Value
                : targetDepthBuffer == TargetBuffer.Camera ? ctx.cameraDepthBuffer : null;
            if (color == null && depth == null)
                return;
            if (color != null && depth == null)
                CoreUtils.SetRenderTarget(cmd, color, clearFlags);
            else if (color == null)
                CoreUtils.SetRenderTarget(cmd, depth, clearFlags);
            else
            {
                if (color.isMSAAEnabled != depth.isMSAAEnabled)
                    Debug.LogError($"PURR Custom Pass '{name}': color and depth buffers' MSAA differ, no rendering will occur.");
                CoreUtils.SetRenderTarget(cmd, color, depth, clearFlags);
            }
        }

        // PURR: no finalizer calling Cleanup as HDRP's (Cleanup destroys Unity objects, which the finalizer thread cannot)
        internal void CleanupPassInternal()
        {
            if (!m_IsSetup)
                return;
            m_IsSetup = false;
            Cleanup();
        }

        /// <summary>A full-screen pass with a material (HDRP's CustomPass.CreateFullScreenPass).</summary>
        public static PurrFullScreenCustomPass CreateFullScreenPass(Material fullScreenMaterial, TargetBuffer targetColorBuffer = TargetBuffer.Camera,
            TargetBuffer targetDepthBuffer = TargetBuffer.Camera)
        {
            return new PurrFullScreenCustomPass
            {
                name = "FullScreen Pass",
                targetColorBuffer = targetColorBuffer,
                targetDepthBuffer = targetDepthBuffer,
                fullscreenPassMaterial = fullScreenMaterial,
            };
        }

        /// <summary>A pass drawing the renderers of layers (HDRP's CustomPass.CreateDrawRenderersPass).</summary>
        public static PurrDrawRenderersCustomPass CreateDrawRenderersPass(RenderQueueType queue, LayerMask mask,
            Material overrideMaterial, string overrideMaterialPassName = "", SortingCriteria sorting = SortingCriteria.CommonOpaque,
            ClearFlag clearFlags = ClearFlag.None, TargetBuffer targetColorBuffer = TargetBuffer.Camera,
            TargetBuffer targetDepthBuffer = TargetBuffer.Camera)
        {
            return new PurrDrawRenderersCustomPass
            {
                name = "DrawRenderers Pass",
                renderQueueType = queue,
                layerMask = mask,
                overrideMode = overrideMaterial != null ? PurrDrawRenderersCustomPass.OverrideMaterialMode.Material : PurrDrawRenderersCustomPass.OverrideMaterialMode.None,
                overrideMaterial = overrideMaterial,
                overrideMaterialPassName = overrideMaterialPassName,
                sortingCriteria = sorting,
                clearFlags = clearFlags,
                targetColorBuffer = targetColorBuffer,
                targetDepthBuffer = targetDepthBuffer,
            };
        }
    }
}

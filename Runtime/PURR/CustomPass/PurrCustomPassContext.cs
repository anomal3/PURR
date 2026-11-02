using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Custom Pass: what a <see cref="PurrCustomPass"/> renders with (HDRP's CustomPassContext). Valid only inside
    /// <see cref="PurrCustomPass"/>.Execute: the buffers are the render graph's textures of this pass.
    /// HDRP's <c>ctx.hdCamera.camera</c> is <see cref="camera"/>.
    /// </summary>
    public struct PurrCustomPassContext
    {
        /// <summary>The render context of the frame (CreateRendererList, as HDRP's custom passes use it).</summary>
        public readonly ScriptableRenderContext renderContext;

        /// <summary>The command buffer the pass records into (the render graph unsafe pass's native command buffer).</summary>
        public readonly CommandBuffer cmd;

        /// <summary>The camera being rendered (HDRP: <c>hdCamera.camera</c>).</summary>
        public readonly Camera camera;

        /// <summary>URP's data of the camera being rendered (matrices, target descriptor, ...).</summary>
        public readonly UniversalCameraData cameraData;

        /// <summary>The culling results the pass draws from (the camera's).</summary>
        public CullingResults cullingResults;

        /// <summary>The camera's culling results.</summary>
        public readonly CullingResults cameraCullingResults;

        /// <summary>The camera's color (URP's active color texture; after post-processing the post-processed frame).</summary>
        public readonly RTHandle cameraColorBuffer;

        /// <summary>The camera's depth attachment; null where it does not match the color (after post-processing with upscaling, MSAA).</summary>
        public readonly RTHandle cameraDepthBuffer;

        /// <summary>URP's normals texture (_CameraNormalsTexture); null where URP does not render it for the camera
        /// (requested at AfterOpaqueDepthAndNormal or by <see cref="PurrCustomPass"/>.requiredInputs; never after post-processing).</summary>
        public readonly RTHandle cameraNormalBuffer;

        /// <summary>URP's motion vectors where the camera renders them, otherwise null.</summary>
        public readonly RTHandle cameraMotionVectorsBuffer;

        /// <summary>PURR's custom color buffer (camera size, R8G8B8A8, allocated on first use; global _CustomColorTexture).</summary>
        public readonly Lazy<RTHandle> customColorBuffer;

        /// <summary>PURR's custom depth buffer (camera size, depth-stencil, allocated on first use; global _CustomDepthTexture).</summary>
        public readonly Lazy<RTHandle> customDepthBuffer;

        /// <summary>A temporary material property block, cleared, for this pass.</summary>
        public readonly MaterialPropertyBlock propertyBlock;

        /// <summary>The injection point the pass runs at.</summary>
        public readonly PurrCustomPassInjectionPoint injectionPoint;

        internal PurrCustomPassContext(ScriptableRenderContext renderContext, CommandBuffer cmd, Camera camera, UniversalCameraData cameraData,
            CullingResults cullingResults, CullingResults cameraCullingResults,
            RTHandle cameraColorBuffer, RTHandle cameraDepthBuffer, RTHandle cameraNormalBuffer, RTHandle cameraMotionVectorsBuffer,
            Lazy<RTHandle> customColorBuffer, Lazy<RTHandle> customDepthBuffer, MaterialPropertyBlock propertyBlock,
            PurrCustomPassInjectionPoint injectionPoint)
        {
            this.renderContext = renderContext;
            this.cmd = cmd;
            this.camera = camera;
            this.cameraData = cameraData;
            this.cullingResults = cullingResults;
            this.cameraCullingResults = cameraCullingResults;
            this.cameraColorBuffer = cameraColorBuffer;
            this.cameraDepthBuffer = cameraDepthBuffer;
            this.cameraNormalBuffer = cameraNormalBuffer;
            this.cameraMotionVectorsBuffer = cameraMotionVectorsBuffer;
            this.customColorBuffer = customColorBuffer;
            this.customDepthBuffer = customDepthBuffer;
            this.propertyBlock = propertyBlock;
            this.injectionPoint = injectionPoint;
        }
    }
}

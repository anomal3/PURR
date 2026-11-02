namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Custom Pass: where in URP's frame a <see cref="PurrCustomPassVolume"/>'s passes run (HDRP's
    /// CustomPassInjectionPoint, same names and serialized values).
    /// </summary>
    public enum PurrCustomPassInjectionPoint
    {
        // the values are HDRP's (serialized); ordered by their place in the frame for the inspector's popup

        /// <summary>Before the depth prepass and the opaque objects (URP: BeforeRenderingPrePasses).</summary>
        BeforeRendering = 0,
        /// <summary>After the opaque depth and normals (URP: after the depth / depth-normals prepass, deferred: after the G-buffer).
        /// The volume asks URP for the normals texture (<see cref="PurrCustomPassContext.cameraNormalBuffer"/>).</summary>
        AfterOpaqueDepthAndNormal = 5,
        /// <summary>After the opaque objects are lit, before the sky (URP: AfterRenderingOpaques).</summary>
        AfterOpaqueColor = 7,
        /// <summary>After the opaque objects and the sky (URP: AfterRenderingSkybox).</summary>
        AfterOpaqueAndSky = 6,
        /// <summary>Before URP's opaque texture copy (HDRP: before the refraction's color pyramid; URP: AfterRenderingSkybox, after AfterOpaqueAndSky).</summary>
        BeforePreRefraction = 4,
        /// <summary>After the opaque texture copy, before the transparent objects (URP: BeforeRenderingTransparents).</summary>
        BeforeTransparent = 1,
        /// <summary>After the transparent objects, before post-processing (URP: BeforeRenderingPostProcessing).</summary>
        BeforePostProcess = 2,
        /// <summary>After post-processing (URP: AfterRenderingPostProcessing). The color is the post-processed (upscaled) frame;
        /// the camera depth only where it has the same size and samples.</summary>
        AfterPostProcess = 3,
    }

    /// <summary>PURR Custom Pass: injection point to URP's render pass event.</summary>
    public static class PurrCustomPassInjectionPointExtensions
    {
        /// <summary>The URP render pass event a PURR Custom Pass injection point runs at.</summary>
        /// <param name="injectionPoint">The injection point.</param>
        /// <param name="deferred">Whether the renderer uses deferred lighting (AfterOpaqueDepthAndNormal follows the G-buffer).</param>
        public static RenderPassEvent ToRenderPassEvent(this PurrCustomPassInjectionPoint injectionPoint, bool deferred = false)
        {
            switch (injectionPoint)
            {
                case PurrCustomPassInjectionPoint.BeforeRendering: return RenderPassEvent.BeforeRenderingPrePasses;
                // after PURR's own passes at the same event (+1 sun shadows, contact shadows, +2 HBAO)
                case PurrCustomPassInjectionPoint.AfterOpaqueDepthAndNormal:
                    return deferred ? RenderPassEvent.AfterRenderingGbuffer + 3 : RenderPassEvent.AfterRenderingPrePasses + 3;
                case PurrCustomPassInjectionPoint.AfterOpaqueColor: return RenderPassEvent.AfterRenderingOpaques;
                case PurrCustomPassInjectionPoint.AfterOpaqueAndSky: return RenderPassEvent.AfterRenderingSkybox + 1;
                case PurrCustomPassInjectionPoint.BeforePreRefraction: return RenderPassEvent.AfterRenderingSkybox + 2;
                case PurrCustomPassInjectionPoint.BeforeTransparent: return RenderPassEvent.BeforeRenderingTransparents;
                case PurrCustomPassInjectionPoint.BeforePostProcess: return RenderPassEvent.BeforeRenderingPostProcessing;
                case PurrCustomPassInjectionPoint.AfterPostProcess:
                default: return RenderPassEvent.AfterRenderingPostProcessing;
            }
        }
    }
}

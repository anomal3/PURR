using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: volume settings of PURR TAA - HDRP's temporal antialiasing on URP (Project Settings > Graphics > URP > PURR:
    /// PURR TAA), for cameras whose anti-aliasing is Temporal Anti-aliasing (not STP). The settings of HDRP's camera; the
    /// camera's own TAA settings keep the jitter scale and mip bias. Defaults: HDRP's, except the sharpening (0, HDRP 0.5)
    /// and anti-flicker (0.75, HDRP 0.5): URP runs TAA after depth of field, where HDRP's sharpening multiplied the
    /// sub-pixel sparkle of foliage and highlights (the Bistro café's clips: 2-3 x fewer sparkles than URP's TAA with these,
    /// more than URP's in the street with HDRP's).
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Temporal Anti-aliasing")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrCat.png")]
    public sealed class PurrTemporalAntiAliasing : VolumeComponent
    {
        [Tooltip("Sharpening of the result (HDRP's TAA sharpen strength, low quality mode; HDRP's default 0.5 multiplies sub-pixel sparkle after URP's depth of field): 0 off.")]
        public ClampedFloatParameter sharpenStrength = new ClampedFloatParameter(0f, 0f, 2f);

        [Tooltip("Sharpening of the history's bicubic resampling (HDRP's history sharpening): higher keeps moving detail sharper, at the risk of ringing. 0: bilinear history.")]
        public ClampedFloatParameter historySharpening = new ClampedFloatParameter(0.35f, 0f, 1f);

        [Tooltip("How long flickering pixels keep their history (HDRP's anti-flicker): the history's clip box widens where the temporal contrast is high - sub-pixel highlights and thin geometry stop flickering; 1 keeps the most, at the risk of ghosting (trails in a rack focus). HDRP's default 0.5.")]
        public ClampedFloatParameter antiFlicker = new ClampedFloatParameter(0.75f, 0f, 1f);

        [Tooltip("Drops the history where a pixel's motion changed since the last frame (HDRP's speed rejection): less ghosting behind moving objects, more aliasing there. 0: off.")]
        public ClampedFloatParameter speedRejection = new ClampedFloatParameter(0f, 0f, 1f);

        [Tooltip("Keeps the sharpened history within its samples (HDRP's anti-ringing): no dark outlines with strong history sharpening.")]
        public BoolParameter antiRinging = new BoolParameter(false);

        [Tooltip("Weight of the history (HDRP's base blend factor): higher antialiases more, lower ghosts less.")]
        public ClampedFloatParameter baseBlendFactor = new ClampedFloatParameter(0.875f, 0.6f, 0.95f);
    }
}

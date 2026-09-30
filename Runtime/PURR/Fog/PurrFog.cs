using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR: the colour of PURR Fog (HDRP's fog colour modes).</summary>
    public enum PurrFogColorMode
    {
        /// <summary>A constant colour.</summary>
        ConstantColor,
        /// <summary>The sky's colour in the view direction, blurred more close by (Uncharted 4's mip sky fog), times the tint.</summary>
        SkyColor,
    }

    /// <summary>
    /// PURR: volume settings of PURR Fog - HDRP's fog without volumetrics on URP: exponential height fog of a mean free path
    /// (homogeneous below Base Height, thinning to 0.1 % at Maximum Height), lit by the sky's colour in the view direction
    /// (the GGX-filtered sky cubemap, more blurred close by) or a constant colour, over the opaque objects and the sky before
    /// the transparent ones (Project Settings > Graphics > URP > PURR: PURR Fog). Transparent objects are not fogged themselves.
    /// Defaults: HDRP's.
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Fog")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrFog : VolumeComponent
    {
        [Tooltip("Fog in this volume.")]
        public BoolParameter enabled = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Distance (m) at which the fog's density has absorbed 63 % of the light (at and below Base Height): lower is thicker.")]
        public MinFloatParameter meanFreePath = new MinFloatParameter(400f, 1f);

        [Tooltip("Height (m) below which the fog has its full density.")]
        public FloatParameter baseHeight = new FloatParameter(0f);

        [Tooltip("Height (m) where the fog's density has fallen to 0.1 % of its base density.")]
        public FloatParameter maximumHeight = new FloatParameter(50f);

        [Tooltip("Distance (m) of the sky for the fog (HDRP's max fog distance): the fog in front of the sky.")]
        public MinFloatParameter maxFogDistance = new MinFloatParameter(5000f, 0f);

        [Tooltip("The fog's colour: the sky's (HDRP's default) or a constant one.")]
        public PurrFogColorModeParameter colorMode = new PurrFogColorModeParameter(PurrFogColorMode.SkyColor);

        [Tooltip("The constant fog colour (Color Mode: Constant Color).")]
        public ColorParameter color = new ColorParameter(Color.grey, hdr: true, showAlpha: false, showEyeDropper: true);

        [Tooltip("Tint of the sky's colour (Color Mode: Sky Color).")]
        public ColorParameter tint = new ColorParameter(Color.white, hdr: true, showAlpha: false, showEyeDropper: true);

        [Tooltip("How sharp the sky colour gets far away: 0 the blurriest mip everywhere, 1 the sharpest at Mip Fog Far.")]
        public ClampedFloatParameter mipFogMaxMip = new ClampedFloatParameter(0.5f, 0f, 1f);

        [Tooltip("Distance (m) where the sky colour starts to sharpen.")]
        public MinFloatParameter mipFogNear = new MinFloatParameter(0f, 0f);

        [Tooltip("Distance (m) where the sky colour is at its sharpest.")]
        public MinFloatParameter mipFogFar = new MinFloatParameter(1000f, 0f);

        /// <summary>Whether the fog shows.</summary>
        public bool IsActive() => enabled.value && meanFreePath.value < 1e6f;
    }

    /// <summary>A <see cref="VolumeParameter"/> of <see cref="PurrFogColorMode"/>.</summary>
    [Serializable]
    public sealed class PurrFogColorModeParameter : VolumeParameter<PurrFogColorMode>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrFogColorModeParameter(PurrFogColorMode value, bool overrideState = false) : base(value, overrideState) { }
    }
}

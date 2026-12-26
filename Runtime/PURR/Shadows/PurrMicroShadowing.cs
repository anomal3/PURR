using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: HDRP's micro shadows - the material's ambient occlusion map read as the opening of a cone around the normal:
    /// where the main light comes in outside of it, the crevice is in its own shadow. Seams, rivets, bolts and mortar joints
    /// keep their depth in full sun, where the occlusion map alone does nothing (it only dims ambient light). Costs a few
    /// instructions; materials without an occlusion map are not touched. Forward and Forward+, not on mobile.
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Micro Shadowing")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrShadows.png")]
    public sealed class PurrMicroShadowing : VolumeComponent
    {
        [Tooltip("The main light's shadow from the materials' ambient occlusion maps.")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Strength of the shadow (1: as HDRP's default).")]
        public ClampedFloatParameter opacity = new ClampedFloatParameter(1f, 0f, 1f);
    }
}

using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>A volume parameter holding a list of PURR diffusion profiles (not interpolated).</summary>
    [Serializable]
    public sealed class PurrDiffusionProfileListParameter : VolumeParameter<PurrDiffusionProfile[]>
    {
        /// <summary>Creates the parameter.</summary>
        public PurrDiffusionProfileListParameter(PurrDiffusionProfile[] value, bool overrideState = false)
            : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR: volume settings of PURR Subsurface Scattering - HDRP's screen-space subsurface scattering on URP: PURR/Lit
    /// materials of Material Type Subsurface Scattering have their diffuse lighting blurred with the Normalized Burley
    /// profile of their <see cref="PurrDiffusionProfile"/> (skin, wax, marble, leaves), which this volume lists (HDRP's
    /// Diffusion Profile List). Forward, Forward+ and deferred; Game and Scene view cameras without MSAA.
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrSubsurface.png")]
    [Serializable, VolumeComponentMenu("PURR/Subsurface Scattering")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrSubsurfaceScattering : VolumeComponent
    {
        /// <summary>Most profiles a volume lists (index 0 is the neutral profile).</summary>
        public const int MaxProfiles = 15;

        [Tooltip("Subsurface scattering in this volume.")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("The diffusion profiles the materials use (up to 15); a material whose profile is not listed renders without scattering.")]
        public PurrDiffusionProfileListParameter diffusionProfiles = new PurrDiffusionProfileListParameter(Array.Empty<PurrDiffusionProfile>());

        [Tooltip("Most samples per pixel (HDRP's sample budget: Low 20, Medium 40, High 80). A pixel takes one sample per 4 pixels of its blur's area, up to this.")]
        public ClampedIntParameter sampleBudget = new ClampedIntParameter(40, 1, 200);

        /// <summary>Whether it runs.</summary>
        public bool IsActive() => enable.value && diffusionProfiles.value != null && diffusionProfiles.value.Length > 0;
    }
}

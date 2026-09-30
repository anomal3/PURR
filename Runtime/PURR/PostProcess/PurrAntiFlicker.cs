using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: volume settings of PURR Anti-Flicker (the HDRP fork's PHRR Anti-Flicker) - glints and fireflies that TAA
    /// cannot resolve. Specular antialiasing widens the specular lobe where the shading normal varies between neighbouring
    /// pixels (curved rims of glasses, thin bottle necks, chrome trims, bumpy normal maps) in the forward and GBuffer passes
    /// of URP Lit and PURR/Lit (VGeo's resolve runs the same passes). The firefly filter clamps pixels far brighter than
    /// all of their neighbours before depth of field and TAA spread them over bokeh discs and frames.
    /// </summary>
    [Serializable, VolumeComponentMenu("PURR/Anti-Flicker")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrCat.png")]
    public sealed class PurrAntiFlicker : VolumeComponent
    {
        [Tooltip("Specular antialiasing and the firefly filter below.")]
        public BoolParameter enable = new BoolParameter(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Widen the specular lobe where the normal varies between neighbouring pixels (Kaplanyan et al. 2016, projected-space NDF filtering of Tokuyoshi and Kaplanyan 2021): sub-pixel highlights on curved and bumpy glossy surfaces stop flickering.")]
        public BoolParameter specularAA = new BoolParameter(true);

        [Tooltip("Screen-space variance of the pixel footprint (the filter kernel's width; 0.25 = a Gaussian of half a pixel).")]
        public ClampedFloatParameter screenSpaceVariance = new ClampedFloatParameter(0.15f, 0f, 1f);

        [Tooltip("Largest roughness the filter may add (roughness, not perceptual roughness).")]
        public ClampedFloatParameter threshold = new ClampedFloatParameter(0.25f, 0f, 1f);

        [Tooltip("Clamp fireflies - pixels brighter than all of their eight neighbours by the ratio below - before depth of field and TAA.")]
        public BoolParameter fireflyFilter = new BoolParameter(true);

        [Tooltip("A pixel may be at most this many times brighter than its brightest neighbour (plus the floor below).")]
        public ClampedFloatParameter fireflyRatio = new ClampedFloatParameter(3f, 1.25f, 16f);

        [Tooltip("Brightness (1 = white before tone mapping) a pixel may always keep above the ratio's limit.")]
        public ClampedFloatParameter fireflyFloor = new ClampedFloatParameter(0.5f, 0f, 8f);

        /// <summary>The settings of the camera's volume stack when PURR Anti-Flicker runs for it (game and scene view cameras), else null.</summary>
        internal static PurrAntiFlicker For(VolumeStack stack, Camera camera)
        {
            if (!PurrRenderFeatures.Current.antiFlicker || camera == null)
                return null;
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)
                return null;
            var settings = stack?.GetComponent<PurrAntiFlicker>();
            return settings != null && settings.enable.value ? settings : null;
        }
    }
}

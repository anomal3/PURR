using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Focusing modes for the depth of field effect.
    /// </summary>
    public enum DepthOfFieldMode
    {
        /// <summary>
        /// Disables depth of field.
        /// </summary>
        Off,

        /// <summary>
        /// Use this for faster but non physical depth of field.
        /// </summary>
        Gaussian, // Non physical, fast, small radius, far blur only

        /// <summary>
        /// Use this for a more realistic but slower depth of field.
        /// </summary>
        Bokeh,

        /// <summary>
        /// PURR: the HDRP fork's cinematic depth of field - a thin lens (the camera's physical properties or the Bokeh
        /// parameters), separate foreground and background layers gathered from a prefiltered pyramid, large blur radii.
        /// </summary>
        PurrCinematic,
    }

    /// <summary>
    /// PURR: how PURR Cinematic depth of field sets the focus (HDRP's DepthOfField.focusMode without Off - the override's
    /// <see cref="DepthOfField.mode"/> switches the effect off).
    /// </summary>
    public enum DepthOfFieldFocusMode
    {
        /// <summary>
        /// A thin lens: focus distance, aperture and focal length (the camera's physical properties or the volume's).
        /// </summary>
        [InspectorName("Physical Camera")]
        UsePhysicalCamera,

        /// <summary>
        /// Four distances from the camera: the near blur fades out from Near Focus Start to Near Focus End, the far blur
        /// grows from Far Focus Start to its maximum at Far Focus End.
        /// </summary>
        [InspectorName("Manual Ranges")]
        Manual,
    }

    /// <summary>
    /// PURR: where PURR Cinematic depth of field reads the focus distance of its physical lens (HDRP's FocusDistanceMode).
    /// </summary>
    public enum FocusDistanceMode
    {
        /// <summary>
        /// The Depth Of Field override's Focus Distance.
        /// </summary>
        Volume,

        /// <summary>
        /// The physical camera's focus distance (when the override uses the camera's physical properties).
        /// </summary>
        Camera,
    }

    /// <summary>
    /// PURR: quality preset of PURR Cinematic depth of field (HDRP's quality levels of the depth of field; Custom: the
    /// override's own sample counts, maximum blur radii and filtering).
    /// </summary>
    public enum DepthOfFieldQuality
    {
        /// <summary>Few samples, small radii, no high quality filtering.</summary>
        Low,
        /// <summary>HDRP's default level.</summary>
        Medium,
        /// <summary>More samples, larger radii.</summary>
        High,
        /// <summary>The override's Near / Far Sample Count, Near / Far Max Blur and High Quality Filtering.</summary>
        Custom,
    }

    /// <summary>
    /// A volume component that holds settings for the Depth Of Field effect.
    /// </summary>
    /// <remarks>
    /// You can add <see cref="VolumeComponent"/> to a <see cref="VolumeProfile"/> in the Editor to apply a Depth Of Field post-processing effect.
    /// </remarks>
    /// <example>
    /// <para>This sample code shows how settings can be retrieved and modified in runtime:</para>
    /// <code>
    /// using System;
    /// using UnityEngine;
    /// using UnityEngine.Rendering;
    /// using UnityEngine.Rendering.Universal;
    ///
    /// public class ModifyVolumeComponent : MonoBehaviour
    /// {
    ///     [SerializeField] VolumeProfile volumeProfile;
    ///     [SerializeField] VolumeSettings volumeSettings;
    ///
    ///     private bool m_HasRetrievedVolumeComponent;
    ///     private DepthOfField m_VolumeComponent;
    ///
    ///     [Serializable]
    ///     private struct VolumeSettings
    ///     {
    ///         public bool active;
    ///         public DepthOfFieldModeParameter mode;
    ///         public MinFloatParameter gaussianStart;
    ///         public MinFloatParameter gaussianEnd;
    ///         public ClampedFloatParameter gaussianMaxRadius;
    ///         public BoolParameter highQualitySampling;
    ///         public MinFloatParameter focusDistance;
    ///         public ClampedFloatParameter aperture;
    ///         public ClampedFloatParameter focalLength;
    ///         public ClampedIntParameter bladeCount;
    ///         public ClampedFloatParameter bladeCurvature;
    ///         public ClampedFloatParameter bladeRotation;
    ///
    ///
    ///         public void SetVolumeComponentSettings(ref DepthOfField volumeComponent)
    ///         {
    ///             volumeComponent.active = active;
    ///             volumeComponent.mode = mode;
    ///             volumeComponent.gaussianStart = gaussianStart;
    ///             volumeComponent.gaussianEnd = gaussianEnd;
    ///             volumeComponent.gaussianMaxRadius = gaussianMaxRadius;
    ///             volumeComponent.highQualitySampling = highQualitySampling;
    ///             volumeComponent.focusDistance = focusDistance;
    ///             volumeComponent.aperture = aperture;
    ///             volumeComponent.focalLength = focalLength;
    ///             volumeComponent.bladeCount = bladeCount;
    ///             volumeComponent.bladeCurvature = bladeCurvature;
    ///             volumeComponent.bladeRotation = bladeRotation;
    ///         }
    ///
    ///         public void GetVolumeComponentSettings(ref DepthOfField volumeComponent)
    ///         {
    ///             active = volumeComponent.active;
    ///             mode = volumeComponent.mode;
    ///             gaussianStart = volumeComponent.gaussianStart;
    ///             gaussianEnd = volumeComponent.gaussianEnd;
    ///             gaussianMaxRadius = volumeComponent.gaussianMaxRadius;
    ///             highQualitySampling = volumeComponent.highQualitySampling;
    ///             focusDistance = volumeComponent.focusDistance;
    ///             aperture = volumeComponent.aperture;
    ///             focalLength = volumeComponent.focalLength;
    ///             bladeCount = volumeComponent.bladeCount;
    ///             bladeCurvature = volumeComponent.bladeCurvature;
    ///             bladeRotation = volumeComponent.bladeRotation;
    ///         }
    ///     }
    ///
    ///     private void Start()
    ///     {
    ///         m_HasRetrievedVolumeComponent = GetVolumeComponent(in volumeProfile, ref m_VolumeComponent);
    ///         if (m_HasRetrievedVolumeComponent)
    ///             volumeSettings.GetVolumeComponentSettings(ref m_VolumeComponent);
    ///     }
    ///
    ///     private void Update()
    ///     {
    ///         if (!m_HasRetrievedVolumeComponent)
    ///             return;
    ///
    ///         volumeSettings.SetVolumeComponentSettings(ref m_VolumeComponent);
    ///     }
    ///
    ///     private static bool GetVolumeComponent(in VolumeProfile volumeProfile, ref DepthOfField volumeComponent)
    ///     {
    ///         if (volumeComponent != null)
    ///             return true;
    ///
    ///         if (volumeProfile == null)
    ///         {
    ///             Debug.LogError("ModifyVolumeComponent.GetVolumeComponent():\nvolumeProfile has not been assigned.");
    ///             return false;
    ///         }
    ///
    ///         volumeProfile.TryGet(out DepthOfField component);
    ///         if (component == null)
    ///         {
    ///             Debug.LogError($"ModifyVolumeComponent.GetVolumeComponent():\nMissing component in the \"{volumeProfile.name}\" VolumeProfile ");
    ///             return false;
    ///         }
    ///
    ///         volumeComponent = component;
    ///         return true;
    ///     }
    /// }
    /// </code>
    /// </example>
    /// <seealso cref="VolumeProfile"/>
    /// <seealso cref="VolumeComponent"/>
    /// <seealso cref="IPostProcessComponent"/>
    /// <seealso cref="VolumeParameter{T}"/>
    /// <seealso cref="DepthOfFieldModeParameter"/>
    /// <seealso cref="MinFloatParameter"/>
    /// <seealso cref="ClampedFloatParameter"/>
    /// <seealso cref="BoolParameter"/>
    /// <seealso cref="ClampedIntParameter"/>
    [Serializable, VolumeComponentMenu("Post-processing/Depth Of Field")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [URPHelpURL("urp/depth-of-field-volume-override-reference")]
    public sealed class DepthOfField : VolumeComponent, IPostProcessComponent
    {
        /// <summary>
        /// Use this to select Focusing modes for the depth of field effect.
        /// </summary>
        [Tooltip("Use \"Gaussian\" for a faster but non physical depth of field; \"Bokeh\" for a more realistic but slower depth of field.")]
        public DepthOfFieldModeParameter mode = new DepthOfFieldModeParameter(DepthOfFieldMode.Off);

        /// <summary>
        /// The distance at which the blurring will start.
        /// </summary>
        [Tooltip("The distance at which the blurring will start.")]
        public MinFloatParameter gaussianStart = new MinFloatParameter(10f, 0f);

        /// <summary>
        /// The distance at which the blurring will reach its maximum radius.
        /// </summary>
        [Tooltip("The distance at which the blurring will reach its maximum radius.")]
        public MinFloatParameter gaussianEnd = new MinFloatParameter(30f, 0f);

        /// <summary>
        /// The maximum radius of the gaussian blur. Values above 1 may show under-sampling artifacts.
        /// </summary>
        [Tooltip("The maximum radius of the gaussian blur. Values above 1 may show under-sampling artifacts.")]
        public ClampedFloatParameter gaussianMaxRadius = new ClampedFloatParameter(1f, 0.5f, 1.5f);

        /// <summary>
        /// Use higher quality sampling to reduce flickering and improve the overall blur smoothness.
        /// </summary>
        [Tooltip("Use higher quality sampling to reduce flickering and improve the overall blur smoothness.")]
        public BoolParameter highQualitySampling = new BoolParameter(false);

        /// <summary>
        /// The distance to the point of focus.
        /// </summary>
        [Tooltip("The distance to the point of focus.")]
        public MinFloatParameter focusDistance = new MinFloatParameter(10f, 0.1f);

        /// <summary>
        /// The ratio of aperture (known as f-stop or f-number). The smaller the value is, the shallower the depth of field is.
        /// </summary>
        [Tooltip("The ratio of aperture (known as f-stop or f-number). The smaller the value is, the shallower the depth of field is.")]
        public ClampedFloatParameter aperture = new ClampedFloatParameter(5.6f, 1f, 32f);

        /// <summary>
        /// The distance between the lens and the film. The larger the value is, the shallower the depth of field is.
        /// </summary>
        [Tooltip("The distance between the lens and the film. The larger the value is, the shallower the depth of field is.")]
        public ClampedFloatParameter focalLength = new ClampedFloatParameter(50f, 1f, 300f);

        /// <summary>
        /// The number of aperture blades.
        /// </summary>
        [Tooltip("The number of aperture blades.")]
        public ClampedIntParameter bladeCount = new ClampedIntParameter(5, 3, 9);

        /// <summary>
        /// The curvature of aperture blades. The smaller the value is, the more visible aperture blades are. A value of 1 will make the bokeh perfectly circular.
        /// </summary>
        [Tooltip("The curvature of aperture blades. The smaller the value is, the more visible aperture blades are. A value of 1 will make the bokeh perfectly circular.")]
        public ClampedFloatParameter bladeCurvature = new ClampedFloatParameter(1f, 0f, 1f);

        /// <summary>
        /// The rotation of aperture blades in degrees.
        /// </summary>
        [Tooltip("The rotation of aperture blades in degrees.")]
        public ClampedFloatParameter bladeRotation = new ClampedFloatParameter(0f, -180f, 180f);

        // PURR: PURR Cinematic's parameters

        /// <summary>
        /// PURR Cinematic: the lens (focus distance, aperture, focal length, blades) from the camera's physical properties
        /// when the camera uses them (Cinemachine's physical lens, a focus puller's script); otherwise the parameters above.
        /// </summary>
        [Tooltip("PURR Cinematic: the lens (focus distance, aperture, focal length, blade count and curvature) from the camera's physical properties when the camera uses them; otherwise the Focus Distance, Focal Length, Aperture and blades above.")]
        public BoolParameter physicalCamera = new BoolParameter(true);

        /// <summary>
        /// PURR Cinematic: largest blur radius behind the focus (pixels at 1080p; scales with the resolution).
        /// </summary>
        [Tooltip("PURR Cinematic: largest blur radius behind the focus, in pixels at 1080p (scales with the resolution).")]
        public ClampedFloatParameter farMaxBlur = new ClampedFloatParameter(64f, 0f, 128f);

        /// <summary>
        /// PURR Cinematic: largest blur radius in front of the focus (pixels at 1080p; scales with the resolution).
        /// </summary>
        [Tooltip("PURR Cinematic: largest blur radius in front of the focus, in pixels at 1080p (scales with the resolution).")]
        public ClampedFloatParameter nearMaxBlur = new ClampedFloatParameter(32f, 0f, 64f);

        /// <summary>
        /// PURR Cinematic: samples of the background blur per pixel (half resolution).
        /// </summary>
        [Tooltip("PURR Cinematic: samples of the background blur per pixel (half resolution).")]
        public ClampedIntParameter farSampleCount = new ClampedIntParameter(48, 16, 64);

        /// <summary>
        /// PURR Cinematic: samples of the foreground blur per pixel (half resolution).
        /// </summary>
        [Tooltip("PURR Cinematic: samples of the foreground blur per pixel (half resolution).")]
        public ClampedIntParameter nearSampleCount = new ClampedIntParameter(36, 16, 48);

        // PURR: HDRP's focus modes for PURR Cinematic (focusMode, focusDistanceMode, the manual ranges, quality)

        /// <summary>
        /// PURR Cinematic: how the focus is set - a physical lens, or four distances (HDRP's Manual Ranges).
        /// </summary>
        [Tooltip("PURR Cinematic: Physical Camera - a thin lens (focus distance, aperture, focal length); Manual Ranges - the near blur fades out between Near Focus Start and End, the far blur grows between Far Focus Start and End (HDRP's focus modes).")]
        public DepthOfFieldFocusModeParameter focusMode = new DepthOfFieldFocusModeParameter(DepthOfFieldFocusMode.UsePhysicalCamera);

        /// <summary>
        /// PURR Cinematic, Physical Camera: where the focus distance comes from when the lens is the camera's (Physical
        /// Camera on and the camera uses physical properties). Camera: the camera's focus distance; Volume: Focus Distance
        /// of this override with the camera's aperture and focal length. Without the camera's lens always the volume's.
        /// </summary>
        [Tooltip("PURR Cinematic, Physical Camera: where the focus distance comes from when the lens is the camera's. Camera: the camera's focus distance; Volume: this override's Focus Distance (with the camera's aperture and focal length).")]
        public FocusDistanceModeParameter focusDistanceMode = new FocusDistanceModeParameter(FocusDistanceMode.Camera);

        /// <summary>
        /// PURR Cinematic, Manual Ranges: the distance from the camera where the near blur is the strongest (and closer).
        /// </summary>
        [Tooltip("PURR Cinematic, Manual Ranges: the distance from the camera at which the near field blur begins to decrease in intensity.")]
        public MinFloatParameter nearFocusStart = new MinFloatParameter(0f, 0f);

        /// <summary>
        /// PURR Cinematic, Manual Ranges: the distance from the camera where the near field stops blurring.
        /// </summary>
        [Tooltip("PURR Cinematic, Manual Ranges: the distance from the camera at which the near field does not blur anymore. 0: no near blur.")]
        public MinFloatParameter nearFocusEnd = new MinFloatParameter(4f, 0f);

        /// <summary>
        /// PURR Cinematic, Manual Ranges: the distance from the camera where the far field starts blurring.
        /// </summary>
        [Tooltip("PURR Cinematic, Manual Ranges: the distance from the camera at which the far field starts blurring.")]
        public MinFloatParameter farFocusStart = new MinFloatParameter(10f, 0f);

        /// <summary>
        /// PURR Cinematic, Manual Ranges: the distance from the camera where the far blur reaches Far Max Blur.
        /// </summary>
        [Tooltip("PURR Cinematic, Manual Ranges: the distance from the camera at which the far field blur reaches its maximum radius.")]
        public MinFloatParameter farFocusEnd = new MinFloatParameter(20f, 0f);

        /// <summary>
        /// PURR Cinematic, Manual Ranges: the near blur fades towards the camera (1 - depth / nearFocusEnd^2), as HDRP's
        /// option of the same name (a fixed sample count makes very close objects look less blurred).
        /// </summary>
        [Tooltip("PURR Cinematic, Manual Ranges: weakens the near blur with the depth (1 - depth / Near Focus End squared), as HDRP's Limit Manual Range Near Blur.")]
        public BoolParameter limitManualRangeNearBlur = new BoolParameter(false);

        /// <summary>
        /// PURR Cinematic: bicubic upsampling of the half-resolution foreground and the median postfilter of the background
        /// (HDRP: bicubic instead of bilinear filtering).
        /// </summary>
        [Tooltip("PURR Cinematic: bicubic upsampling of the half-resolution foreground blur and a median filter of the background blur. Off: bilinear, no median (cheaper).")]
        public BoolParameter highQualityFiltering = new BoolParameter(true);

        /// <summary>
        /// PURR Cinematic: quality preset (HDRP's Low / Medium / High); Custom uses Near / Far Sample Count, Near / Far Max
        /// Blur and High Quality Filtering of this override.
        /// </summary>
        [Tooltip("PURR Cinematic: Low / Medium / High set the sample counts, the maximum blur radii and the filtering (HDRP's quality levels); Custom uses this override's values.")]
        public DepthOfFieldQualityParameter quality = new DepthOfFieldQualityParameter(DepthOfFieldQuality.Custom);

        // HDRP's quality levels in PURR's units: radii in full-resolution pixels at 1080p (HDRP's radius x 2), samples per
        // pixel (HDRP's count per axis squared, within PURR's ranges)
        static readonly int[] s_QualityNearSamples = { 16, 24, 48 };
        static readonly int[] s_QualityFarSamples = { 16, 48, 64 };
        static readonly float[] s_QualityNearMaxBlur = { 4f, 8f, 14f };
        static readonly float[] s_QualityFarMaxBlur = { 10f, 16f, 26f };
        static readonly bool[] s_QualityHighQualityFiltering = { false, true, true };

        int QualityIndex => quality.value == DepthOfFieldQuality.Custom ? -1 : Mathf.Clamp((int)quality.value, 0, 2);

        /// <summary>PURR Cinematic: the near blur's samples per pixel after the quality preset.</summary>
        public int resolvedNearSampleCount => QualityIndex < 0 ? nearSampleCount.value : s_QualityNearSamples[QualityIndex];

        /// <summary>PURR Cinematic: the far blur's samples per pixel after the quality preset.</summary>
        public int resolvedFarSampleCount => QualityIndex < 0 ? farSampleCount.value : s_QualityFarSamples[QualityIndex];

        /// <summary>PURR Cinematic: the near blur's maximum radius (pixels at 1080p) after the quality preset.</summary>
        public float resolvedNearMaxBlur => QualityIndex < 0 ? nearMaxBlur.value : s_QualityNearMaxBlur[QualityIndex];

        /// <summary>PURR Cinematic: the far blur's maximum radius (pixels at 1080p) after the quality preset.</summary>
        public float resolvedFarMaxBlur => QualityIndex < 0 ? farMaxBlur.value : s_QualityFarMaxBlur[QualityIndex];

        /// <summary>PURR Cinematic: high quality filtering after the quality preset.</summary>
        public bool resolvedHighQualityFiltering => QualityIndex < 0 ? highQualityFiltering.value : s_QualityHighQualityFiltering[QualityIndex];

        /// <summary>
        /// PURR Cinematic: the near field blur is active and visible (HDRP's IsNearLayerActive; the near range matters
        /// only with Manual Ranges).
        /// </summary>
        /// <returns><c>true</c> if the near field blurs.</returns>
        public bool IsNearLayerActive() => resolvedNearMaxBlur > 0f && (focusMode.value != DepthOfFieldFocusMode.Manual || nearFocusEnd.value > 0f);

        /// <summary>
        /// PURR Cinematic: the far field blur is active and visible (HDRP's IsFarLayerActive).
        /// </summary>
        /// <returns><c>true</c> if the far field blurs.</returns>
        public bool IsFarLayerActive() => resolvedFarMaxBlur > 0f;

        /// <summary>
        /// Tells if the post process needs to be rendered or not.
        /// </summary>
        /// <returns><c>true</c> if the effect should be rendered, <c>false</c> otherwise.</returns>
        public bool IsActive()
        {
            if (mode.value == DepthOfFieldMode.Off || SystemInfo.graphicsShaderLevel < 35)
                return false;

            // PURR: PURR Cinematic without a near or far blur does nothing (HDRP's IsActive)
            if (mode.value == DepthOfFieldMode.PurrCinematic)
                return IsNearLayerActive() || IsFarLayerActive();

            return mode.value != DepthOfFieldMode.Gaussian || SystemInfo.supportedRenderTargetCount > 1;
        }

        /// <summary>
        /// Tells if the post process can run the effect on-tile or if it needs a full pass.
        /// </summary>
        /// <returns><c>true</c> if it can run on-tile, <c>false</c> otherwise.</returns>
        [Obsolete("Unused. #from(2023.1)")]
        public bool IsTileCompatible() => false;
    }

    /// <summary>
    /// A <see cref="VolumeParameter"/> that holds a <see cref="DepthOfFieldMode"/> value.
    /// </summary>
    [Serializable]
    public sealed class DepthOfFieldModeParameter : VolumeParameter<DepthOfFieldMode>
    {
        /// <summary>
        /// Creates a new <see cref="DepthOfFieldModeParameter"/> instance.
        /// </summary>
        /// <param name="value">The initial value to store in the parameter.</param>
        /// <param name="overrideState">The initial override state for the parameter.</param>
        public DepthOfFieldModeParameter(DepthOfFieldMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR: a <see cref="VolumeParameter"/> that holds a <see cref="DepthOfFieldFocusMode"/> value.
    /// </summary>
    [Serializable]
    public sealed class DepthOfFieldFocusModeParameter : VolumeParameter<DepthOfFieldFocusMode>
    {
        /// <summary>
        /// Creates a new <see cref="DepthOfFieldFocusModeParameter"/> instance.
        /// </summary>
        /// <param name="value">The initial value to store in the parameter.</param>
        /// <param name="overrideState">The initial override state for the parameter.</param>
        public DepthOfFieldFocusModeParameter(DepthOfFieldFocusMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR: a <see cref="VolumeParameter"/> that holds a <see cref="FocusDistanceMode"/> value.
    /// </summary>
    [Serializable]
    public sealed class FocusDistanceModeParameter : VolumeParameter<FocusDistanceMode>
    {
        /// <summary>
        /// Creates a new <see cref="FocusDistanceModeParameter"/> instance.
        /// </summary>
        /// <param name="value">The initial value to store in the parameter.</param>
        /// <param name="overrideState">The initial override state for the parameter.</param>
        public FocusDistanceModeParameter(FocusDistanceMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// PURR: a <see cref="VolumeParameter"/> that holds a <see cref="DepthOfFieldQuality"/> value.
    /// </summary>
    [Serializable]
    public sealed class DepthOfFieldQualityParameter : VolumeParameter<DepthOfFieldQuality>
    {
        /// <summary>
        /// Creates a new <see cref="DepthOfFieldQualityParameter"/> instance.
        /// </summary>
        /// <param name="value">The initial value to store in the parameter.</param>
        /// <param name="overrideState">The initial override state for the parameter.</param>
        public DepthOfFieldQualityParameter(DepthOfFieldQuality value, bool overrideState = false) : base(value, overrideState) { }
    }
}

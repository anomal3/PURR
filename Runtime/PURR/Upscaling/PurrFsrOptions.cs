#if ENABLE_UPSCALER_FRAMEWORK
using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR FSR: the render resolution against the display resolution (AMD's quality modes).</summary>
    public enum PurrFsrQuality
    {
        /// <summary>1x: anti-aliasing only (FSR's NativeAA).</summary>
        NativeAA = 0,
        /// <summary>1.5x per axis.</summary>
        Quality = 1,
        /// <summary>1.7x per axis.</summary>
        Balanced = 2,
        /// <summary>2x per axis.</summary>
        Performance = 3,
        /// <summary>3x per axis.</summary>
        UltraPerformance = 4,
    }

    /// <summary>PURR FSR: which FSR the SDK runs.</summary>
    public enum PurrFsrVersion
    {
        /// <summary>FSR 4 where the loader offers it on an AMD GPU, FSR 3.1 on NVIDIA and Intel.</summary>
        Automatic = 0,
        /// <summary>FSR 3.1 (analytic, every DX12 GPU).</summary>
        FSR3 = 1,
        /// <summary>FSR 4 (machine learning, AMD RDNA 4); falls back to the default where it is missing.</summary>
        FSR4 = 2,
    }

    /// <summary>Options of the PURR FSR upscaler (AMD FidelityFX Super Resolution 3.1 / 4).</summary>
    [Serializable]
    public class PurrFsrOptions : UpscalerOptions
    {
        [SerializeField, Tooltip("The render resolution: Quality 1.5x, Balanced 1.7x, Performance 2x, Ultra Performance 3x smaller per axis; Native AA renders at the display resolution.")]
        PurrFsrQuality m_Quality = PurrFsrQuality.Quality;

        [SerializeField, Tooltip("Which FSR: Automatic runs FSR 4 on AMD GPUs that have it (RDNA 4) and FSR 3.1 elsewhere.")]
        PurrFsrVersion m_Version = PurrFsrVersion.Automatic;

        [SerializeField, Tooltip("FSR's sharpening pass (RCAS).")]
        bool m_EnableSharpening = true;

        [SerializeField, Range(0f, 1f), Tooltip("0 no extra sharpening .. 1 the most.")]
        float m_Sharpness = 0.5f;

        /// <summary>The quality mode (the render resolution).</summary>
        public PurrFsrQuality quality { get => m_Quality; set => m_Quality = value; }
        /// <summary>FSR 3.1, FSR 4 or automatic.</summary>
        public PurrFsrVersion version { get => m_Version; set => m_Version = value; }
        /// <summary>Whether the sharpening pass runs.</summary>
        public bool enableSharpening { get => m_EnableSharpening; set => m_EnableSharpening = value; }
        /// <summary>The sharpening strength.</summary>
        public float sharpness { get => m_Sharpness; set => m_Sharpness = Mathf.Clamp01(value); }
    }
}
#endif

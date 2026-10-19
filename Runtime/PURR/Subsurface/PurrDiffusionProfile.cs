using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: a diffusion profile of PURR Subsurface Scattering - HDRP's Diffusion Profile (DiffusionProfileSettings): how far
    /// light scatters under the surface per colour channel (Normalized Burley profile), the albedo's texturing mode, the
    /// world's scale. PURR/Lit materials of Material Type Subsurface Scattering reference it by <see cref="hash"/>; a
    /// PURR/Subsurface Scattering volume lists the profiles in use (up to 15).
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrSubsurface.png")]
    [CreateAssetMenu(fileName = "DiffusionProfile", menuName = "Rendering/PURR Diffusion Profile", order = 450)]
    public sealed class PurrDiffusionProfile : ScriptableObject
    {
        /// <summary>When the albedo is applied (HDRP's texturing modes).</summary>
        public enum TexturingMode
        {
            /// <summary>sqrt(albedo) before and after the scattering: softer.</summary>
            [InspectorName("Pre and Post-Scatter")]
            PreAndPostScatter = 0,
            /// <summary>The albedo after the scattering: the albedo texture's detail stays sharp.</summary>
            [InspectorName("Post-Scatter")]
            PostScatter = 1,
        }

        [Tooltip("How far light scatters under the surface per colour channel (HDRP's Scattering Distance; red scatters farthest in skin).")]
        [ColorUsage(false, false)]
        public Color scatteringDistance = new Color(0.7568628f, 0.32156864f, 0.20000002f);

        [Tooltip("Scales the scattering distance (mm).")]
        [Min(0f)]
        public float scatteringDistanceMultiplier = 1f;

        [Tooltip("When the albedo is applied: before and after the scattering (softer) or after it (sharp albedo detail).")]
        public TexturingMode texturingMode = TexturingMode.PreAndPostScatter;

        /// <summary>How light passes through (HDRP's transmission modes).</summary>
        public enum TransmissionMode
        {
            /// <summary>Geometrically thick objects: the transmitted light is not shadowed (HDRP measures the thickness in the shadow map; PURR uses the material's).</summary>
            [InspectorName("Thick Object")]
            Regular = 0,
            /// <summary>Thin, double-sided geometry (leaves, paper): the light's shadow at the surface applies.</summary>
            [InspectorName("Thin Object")]
            ThinObject = 1,
        }

        [Tooltip("Transmission: thin double-sided geometry (leaves, paper; the light's shadow applies) or thick objects (ears, noses; no shadow on the transmitted light).")]
        public TransmissionMode transmissionMode = TransmissionMode.ThinObject;

        [Tooltip("Size of a world unit in meters (the scattering distance is in mm).")]
        [Min(0.001f)]
        public float worldScale = 1f;

        [Tooltip("Transmission: thickness range (mm) the materials' thickness 0..1 maps to.")]
        public Vector2 thicknessRemap = new Vector2(0f, 5f);

        [Tooltip("Transmission: tint of the light that passes through thin parts.")]
        [ColorUsage(false, true)]
        public Color transmissionTint = Color.white;

        [Tooltip("Unique identifier the materials store (_DiffusionProfileHash); set when the asset is created.")]
        [SerializeField] uint m_Hash;

        /// <summary>The identifier PURR/Lit materials store in _DiffusionProfileHash.</summary>
        public uint hash => m_Hash;

        /// <summary>RGB: S = 1 / D (shape), A: max scattering distance.</summary>
        internal Vector4 shapeParams { get; private set; }

        /// <summary>X: meters per unit, Y: filter radius (mm), ZW: thickness remap start, range.</summary>
        internal Vector4 scaleParams { get; private set; }

        /// <summary>Radius of the scattering filter (mm): 99.7 % of the profile's energy (HDRP's Max Radius).</summary>
        public float maximumRadius => scaleParams.y;

        void OnEnable() => Validate();

        void OnValidate() => Validate();

        /// <summary>Recomputes the kernel (shape and filter radius) from the settings.</summary>
        public void Validate()
        {
            thicknessRemap.y = Mathf.Max(thicknessRemap.y, 0f);
            thicknessRemap.x = Mathf.Clamp(thicknessRemap.x, 0f, thicknessRemap.y);
            worldScale = Mathf.Max(worldScale, 0.001f);
            if (m_Hash == 0)
                m_Hash = NewHash();

            // HDRP's UpdateKernel (Approximate Reflectance Profiles for Efficient Subsurface Scattering, Pixar)
            Vector3 sd = scatteringDistanceMultiplier * (Vector3)(Vector4)scatteringDistance;
            var s = new Vector3(Mathf.Min(16777216f, 1f / sd.x), Mathf.Min(16777216f, 1f / sd.y), Mathf.Min(16777216f, 1f / sd.z));
            float maxScatteringDistance = Mathf.Max(sd.x, sd.y, sd.z);
            // the radius holding 99.7 % of the profile's energy
            float filterRadius = SampleBurleyDiffusionProfile(0.997f, maxScatteringDistance);
            shapeParams = new Vector4(s.x, s.y, s.z, maxScatteringDistance);
            scaleParams = new Vector4(worldScale, filterRadius, thicknessRemap.x, thicknessRemap.y - thicknessRemap.x);
        }

        // HDRP's SampleBurleyDiffusionProfile (https://zero-radiance.github.io/post/sampling-diffusion/)
        static float SampleBurleyDiffusionProfile(float u, float rcpS)
        {
            u = 1 - u;
            float g = 1 + (4 * u) * (2 * u + Mathf.Sqrt(1 + (4 * u) * u));
            float n = Mathf.Pow(g, -1.0f / 3.0f);
            float p = (g * n) * n;
            float c = 1 + p + n;
            float x = 3 * Mathf.Log(c / (4 * u));
            return x * rcpS;
        }

        // a float that survives as a shader float: exponent 1 (2..4), 23 random mantissa bits - never 0, NaN or denormal
        static uint NewHash()
        {
            var bytes = Guid.NewGuid().ToByteArray();
            uint h = BitConverter.ToUInt32(bytes, 0) ^ BitConverter.ToUInt32(bytes, 4) ^ BitConverter.ToUInt32(bytes, 8) ^ BitConverter.ToUInt32(bytes, 12);
            return (h & 0x007FFFFFu) | 0x40000000u;
        }

        /// <summary>The hash as the float a material stores in _DiffusionProfileHash.</summary>
        public float hashAsFloat => BitConverter.Int32BitsToSingle((int)m_Hash);
    }
}

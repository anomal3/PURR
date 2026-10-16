using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Sky: the sky (the lighting settings' skybox material) rendered into PURR's own reflection cubemap whenever it
    /// changes, its mips convolved with GGX for URP's roughness-to-mip mapping - HDRP's sky manager on URP. PURR GI's rays
    /// that escape, PURR Reflections' misses and URP's reflection fallback (_GlossyEnvironmentCubeMap) read it instead of
    /// the baked default reflection (Lighting > Environment), which is only as current as the last lighting bake: the
    /// Bistro's was a grey sky at a fifth of the HDRI's radiance - PURR GI lit the streets' shade 1.5 EV too dark and
    /// orange (bounce light without the sky), the path tracer and the HDRP fork blue-grey. Physical units (the skybox
    /// unexposed, as reflection probes hold it); the ambient probe stays Unity's (RenderSettings.ambientProbe).
    /// </summary>
    public static class PurrSky
    {
        static class Ids
        {
            public static readonly int Source = Shader.PropertyToID("_PurrSkySource");
            public static readonly int Target = Shader.PropertyToID("_PurrSkyTarget");
            public static readonly int Params = Shader.PropertyToID("_PurrSkyParams");
            public static readonly int Exposure = Shader.PropertyToID("_PurrExposureParams");
            public static readonly int Sun = Shader.PropertyToID("_PurrSkySun");
            public static readonly int SunColor = Shader.PropertyToID("_PurrSkySunColor");
            public static readonly int Capture = Shader.PropertyToID("_PurrSkyCapture");
        }

        static RenderTexture s_Capture;   // the skybox drawn into the faces, box-filtered mips (the convolution's source)
        static RenderTexture s_Convolved; // the convolution's output: a 2D array of the 6 faces (a compute shader writes no cube)
        static RenderTexture s_Reflection; // GGX-convolved mips: the sky's reflection cubemap (copied from s_Convolved)
        static ComputeShader s_Shader;
        static int s_Kernel = -1;
        static Mesh s_Cube;
        static Hash128 s_Hash;
        static bool s_Valid;
        static int s_Renders;

        /// <summary>The sky's reflection cubemap in physical units: PURR's capture when it has one, else the baked default reflection.</summary>
        public static Texture Texture => s_Valid && s_Reflection != null && s_Reflection.IsCreated() ? s_Reflection : ReflectionProbe.defaultTexture;

        /// <summary>HDR decode values of <see cref="Texture"/> (DecodeHDREnvironment).</summary>
        public static Vector4 HDRDecodeValues => s_Valid && s_Reflection != null && s_Reflection.IsCreated()
            ? new Vector4(1f, 1f, 0f, 0f) : ReflectionProbe.defaultTextureHDRDecodeValues;

        /// <summary>True while <see cref="Texture"/> is PURR's capture.</summary>
        public static bool Active => s_Valid && s_Reflection != null && s_Reflection.IsCreated();

        /// <summary>How many times the sky was rendered (tests, diagnostics).</summary>
        public static int RenderCount => s_Renders;

        /// <summary>Render the sky again with the next frame (a skybox whose inputs the change detection does not see).</summary>
        public static void Invalidate() => s_Hash = default;

        // PURR/Skybox Physical's atmosphere for the sun's transmittance (read once per frame; enabled: its Attenuate Sun Light)
        struct Atmosphere
        {
            public bool enabled;
            public Vector3 rayleigh;   // 1/m
            public float rayleighHeight, mieExtinction, mieHeight, altitude;
            public Vector3 ozone;      // 1/m
        }

        static Atmosphere s_Atmosphere;
        static readonly int s_AttenuateSunId = Shader.PropertyToID("_AttenuateSun");

        static void ReadAtmosphere(Material sky)
        {
            s_Atmosphere.enabled = false;
            if (sky == null || sky.shader == null || sky.shader.name != "PURR/Skybox Physical" ||
                !sky.HasProperty(s_AttenuateSunId) || sky.GetFloat(s_AttenuateSunId) < 0.5f)
                return;
            Vector4 r = sky.GetVector("_RayleighScattering"), o = sky.GetVector("_OzoneAbsorption");
            s_Atmosphere.rayleigh = new Vector3(r.x, r.y, r.z) * 1e-6f;
            s_Atmosphere.rayleighHeight = Mathf.Max(sky.GetFloat("_RayleighHeight"), 1f);
            s_Atmosphere.mieExtinction = (sky.GetFloat("_MieScattering") + sky.GetFloat("_MieAbsorption")) * 1e-6f;
            s_Atmosphere.mieHeight = Mathf.Max(sky.GetFloat("_MieHeight"), 1f);
            s_Atmosphere.ozone = new Vector3(o.x, o.y, o.z) * 1e-6f;
            s_Atmosphere.altitude = Mathf.Max(sky.GetFloat("_Altitude"), 1f);
            s_Atmosphere.enabled = true;
        }

        const float k_GroundRadius = 6360000f;

        // Schüler's Chapman function approximation (PurrSkyboxPhysical.shader's ChapmanDepth)
        static float ChapmanDepth(float X, float h, float coschi)
        {
            float c = Mathf.Sqrt(X + h);
            if (coschi >= 0f)
                return c / (c * coschi + 1f) * Mathf.Exp(-h);
            float x0 = Mathf.Sqrt(1f - coschi * coschi) * (X + h);
            float c0 = Mathf.Sqrt(x0);
            return 2f * c0 * Mathf.Exp(X - x0) - c / (1f - c * coschi) * Mathf.Exp(-h);
        }

        /// <summary>
        /// The sky's transmittance towards a light at the scene (HDRP: a directional light that affects the physically based
        /// sky is attenuated by it): white unless the skybox is PURR/Skybox Physical with Attenuate Sun Light. The
        /// atmosphere reddens a low sun - the same light as the sky's own (the directional light's intensity and colour
        /// are the sun's at the top of the atmosphere).
        /// </summary>
        public static Vector3 SunTransmittance(Vector3 towardsLight)
        {
            var a = s_Atmosphere;
            if (!a.enabled || towardsLight.sqrMagnitude < 1e-8f)
                return Vector3.one;
            float mu = towardsLight.normalized.y;
            float r = k_GroundRadius + a.altitude;
            if (mu < 0f && r * r * (1f - mu * mu) < k_GroundRadius * k_GroundRadius)
                return Vector3.zero; // below the horizon
            float h = a.altitude;
            float dR = a.rayleighHeight * ChapmanDepth(k_GroundRadius / a.rayleighHeight, h / a.rayleighHeight, mu);
            float dM = a.mieHeight * ChapmanDepth(k_GroundRadius / a.mieHeight, h / a.mieHeight, mu);
            float dO = 15000f / Mathf.Sqrt(mu * mu + 0.01f);
            return new Vector3(
                Mathf.Exp(-(a.rayleigh.x * dR + a.mieExtinction * dM + a.ozone.x * dO)),
                Mathf.Exp(-(a.rayleigh.y * dR + a.mieExtinction * dM + a.ozone.y * dO)),
                Mathf.Exp(-(a.rayleigh.z * dR + a.mieExtinction * dM + a.ozone.z * dO)));
        }

        // what the sky's picture depends on: the material and its properties, the sun (procedural skies), the size
        static Hash128 SkyHash(Material sky, int size)
        {
            var h = new Hash128();
            h.Append(sky.GetInstanceID());
            h.Append(sky.ComputeCRC());
            h.Append(size);
            PurrClouds.AppendSkyHash(ref h); // PURR Volumetric Clouds over the sky
            var sun = RenderSettings.sun;
            if (sun != null && sun.isActiveAndEnabled)
            {
                var f = sun.transform.forward;
                h.Append(f.x);
                h.Append(f.y);
                h.Append(f.z);
                h.Append(sun.intensity);
                var c = sun.color;
                h.Append(c.r);
                h.Append(c.g);
                h.Append(c.b);
            }
            return h;
        }

        static RenderTexture CreateCube(string name, int size, bool faceArray)
        {
            var rt = new RenderTexture(size, size, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.None)
            {
                name = name,
                dimension = faceArray ? TextureDimension.Tex2DArray : TextureDimension.Cube,
                volumeDepth = faceArray ? 6 : 1,
                useMipMap = true,
                autoGenerateMips = false,
                enableRandomWrite = faceArray,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

        static Mesh CubeMesh()
        {
            if (s_Cube != null)
                return s_Cube;
            s_Cube = new Mesh { name = "PURR Sky cube", hideFlags = HideFlags.HideAndDontSave };
            s_Cube.vertices = new[]
            {
                new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(1, 1, -1), new Vector3(-1, 1, -1),
                new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(1, 1, 1), new Vector3(-1, 1, 1),
            };
            s_Cube.triangles = new[]
            {
                0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                3, 6, 2, 3, 7, 6, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
            };
            s_Cube.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            return s_Cube;
        }

        /// <summary>
        /// Called by the pipeline once per frame before the cameras (and before PURR GI updates its probes): renders the
        /// sky again when it changed.
        /// </summary>
        internal static void Update(ScriptableRenderContext context)
        {
            // the sun for procedural skies (PURR/Skybox Physical): towards it, its illuminance (lux) x colour at the top of
            // the atmosphere (the sky attenuates it itself)
            ReadAtmosphere(RenderSettings.skybox);
            PurrGI.SunParameters(out var towardsSun, out var sunRadiance, false);
            Shader.SetGlobalVector(Ids.Sun, new Vector4(towardsSun.x, towardsSun.y, towardsSun.z, towardsSun.sqrMagnitude > 0f ? 1f : 0f));
            Shader.SetGlobalVector(Ids.SunColor, sunRadiance * Mathf.PI);
            Shader.SetGlobalFloat(Ids.Capture, 0f);

            var sky = RenderSettings.skybox;
            if (!PurrRenderFeatures.Current.sky || sky == null || !SystemInfo.supportsComputeShaders)
            {
                s_Valid = false;
                return;
            }
            int size = Mathf.ClosestPowerOfTwo(Mathf.Clamp(PurrRenderFeatures.Current.skyReflectionSize, 32, 512));
            var hash = SkyHash(sky, size);
            if (s_Valid && hash == s_Hash && s_Reflection != null && s_Reflection.IsCreated() && s_Capture != null && s_Capture.IsCreated())
                return;

            if (s_Shader == null)
            {
                s_Shader = Resources.Load<ComputeShader>("PurrSky");
                if (s_Shader == null)
                    return;
                s_Kernel = s_Shader.FindKernel("Convolve");
            }
            if (s_Capture == null || s_Capture.width != size || !s_Capture.IsCreated())
            {
                Release();
                s_Capture = CreateCube("PURR Sky capture", size, false);
                s_Convolved = CreateCube("PURR Sky convolution", size, true);
                s_Reflection = CreateCube("PURR Sky reflection", size, false);
            }

            var cmd = CommandBufferPool.Get("PURR Sky");
            // the skybox unexposed: physical units as the reflection probes (PURR/Skybox HDRI multiplies by the exposure)
            cmd.SetGlobalVector(Ids.Exposure, new Vector4(1f, 1f, 0f, 0f));
            cmd.SetGlobalFloat(Ids.Capture, 1f); // procedural skies leave the sun's disk out (the directional light is the sun)
            var proj = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(90f, 1f, 0.1f, 10f), true);
            var mesh = CubeMesh();
            for (int face = 0; face < 6; ++face)
            {
                var lookAt = Matrix4x4.LookAt(Vector3.zero, CoreUtils.lookAtList[face], CoreUtils.upVectorList[face]);
                var worldToView = lookAt * Matrix4x4.Scale(new Vector3(1f, 1f, -1f));
                cmd.SetRenderTarget(s_Capture, 0, (CubemapFace)face);
                cmd.ClearRenderTarget(false, true, Color.black);
                cmd.SetViewProjectionMatrices(worldToView, proj);
                cmd.DrawMesh(mesh, Matrix4x4.identity, sky, 0, 0);
            }
            cmd.SetGlobalFloat(Ids.Capture, 0f);
            // PURR Volumetric Clouds over the skybox (the convolution's array as the scratch: it is written again below)
            PurrClouds.RenderIntoSky(cmd, s_Capture, s_Convolved, size);
            cmd.GenerateMips(s_Capture);

            // GGX convolution per mip (URP's PerceptualRoughnessToMipmapLevel: mip = r (1.7 - 0.7 r) x 6)
            cmd.SetComputeTextureParam(s_Shader, s_Kernel, Ids.Source, s_Capture);
            int mips = s_Reflection.mipmapCount;
            for (int mip = 0; mip < mips; ++mip)
            {
                int mipSize = Mathf.Max(1, size >> mip);
                float m = Mathf.Min(mip, 6) / 6f;
                float roughness = Mathf.Clamp01((1.7f - Mathf.Sqrt(Mathf.Max(0f, 2.89f - 2.8f * m))) / 1.4f);
                cmd.SetComputeVectorParam(s_Shader, Ids.Params, new Vector4(mipSize, roughness, size, s_Capture.mipmapCount));
                cmd.SetComputeTextureParam(s_Shader, s_Kernel, Ids.Target, s_Convolved, mip);
                cmd.DispatchCompute(s_Shader, s_Kernel, (mipSize + 7) / 8, (mipSize + 7) / 8, 6);
                for (int face = 0; face < 6; ++face)
                    cmd.CopyTexture(s_Convolved, face, mip, s_Reflection, face, mip);
            }
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
            s_Hash = hash;
            s_Valid = true;
            ++s_Renders;
        }

        /// <summary>Releases the cubemaps (pipeline disposal).</summary>
        internal static void Release()
        {
            if (s_Capture != null)
            {
                s_Capture.Release();
                CoreUtils.Destroy(s_Capture);
                s_Capture = null;
            }
            if (s_Convolved != null)
            {
                s_Convolved.Release();
                CoreUtils.Destroy(s_Convolved);
                s_Convolved = null;
            }
            if (s_Reflection != null)
            {
                s_Reflection.Release();
                CoreUtils.Destroy(s_Reflection);
                s_Reflection = null;
            }
            s_Valid = false;
            s_Hash = default;
        }
    }
}

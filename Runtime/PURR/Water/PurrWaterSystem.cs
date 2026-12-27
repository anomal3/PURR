using System.Collections.Generic;
using Unity.Collections;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR Water: one High-quality surface's GPU simulation (HDRP's WaterSimulationResources) and height queries.</summary>
    sealed class PurrWaterSimulation
    {
        internal const int k_MaxQueries = 64;

        public int resolution, bands;
        public bool foam;
        public RenderTexture h0, displacement, additional, caustics;
        public bool spectrumValid;
        public PurrWaterSurface.Spectrum spectrum;
        public MaterialPropertyBlock causticsProperties;

        GraphicsBuffer m_Queries, m_Results;
        readonly List<Vector4> m_Requests = new List<Vector4>(k_MaxQueries);
        readonly Vector4[] m_RequestArray = new Vector4[k_MaxQueries];
        readonly Vector2[] m_ResultPositions = new Vector2[k_MaxQueries];
        readonly float[] m_ResultHeights = new float[k_MaxQueries];
        int m_ResultCount;
        bool m_ReadbackPending;
        Vector2[] m_PendingPositions = new Vector2[k_MaxQueries];
        int m_PendingCount;

        public bool Matches(int res, int bandCount, bool withCaustics) =>
            resolution == res && bands == bandCount && displacement != null && displacement.IsCreated() && (caustics != null) == withCaustics;

        static RenderTexture Array(int res, int slices, GraphicsFormat format, bool mips, string name)
        {
            var desc = new RenderTextureDescriptor(res, res, format, GraphicsFormat.None)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = slices,
                enableRandomWrite = true,
                useMipMap = mips,
                autoGenerateMips = false,
                msaaSamples = 1,
            };
            var rt = new RenderTexture(desc) { name = name, wrapMode = TextureWrapMode.Repeat, filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            rt.Create();
            return rt;
        }

        public void Allocate(int res, int bandCount, bool withCaustics)
        {
            Release();
            resolution = res;
            bands = bandCount;
            h0 = Array(res, bandCount, GraphicsFormat.R16G16_SFloat, false, "PURR Water Phillips Spectrum");
            displacement = Array(res, bandCount, GraphicsFormat.R16G16B16A16_SFloat, false, "PURR Water Displacement");
            additional = Array(res, bandCount, GraphicsFormat.R16G16B16A16_SFloat, true, "PURR Water Normals and Foam");
            if (withCaustics)
            {
                var desc = new RenderTextureDescriptor(256, 256, GraphicsFormat.R16_SFloat, GraphicsFormat.None) { useMipMap = true, autoGenerateMips = false, msaaSamples = 1 };
                caustics = new RenderTexture(desc) { name = "PURR Water Caustics", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
                caustics.Create();
            }
            m_Queries = new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_MaxQueries, 16);
            m_Results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_MaxQueries, 16);
            spectrumValid = false;
        }

        public void Release()
        {
            CoreUtils.Destroy(h0);
            CoreUtils.Destroy(displacement);
            CoreUtils.Destroy(additional);
            CoreUtils.Destroy(caustics);
            h0 = displacement = additional = caustics = null;
            m_Queries?.Release();
            m_Results?.Release();
            m_Queries = m_Results = null;
            m_ReadbackPending = false;
        }

        /// <summary>The surface's displacement height at a water-space position from the last readback (0 until one
        /// arrives); the position is queried again on the GPU this frame.</summary>
        public float QueryHeight(Vector2 local)
        {
            AddRequest(local);
            int best = -1;
            float bestDistance = 1f;
            for (int i = 0; i < m_ResultCount; i++)
            {
                float d = (m_ResultPositions[i] - local).sqrMagnitude;
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }
            return best >= 0 ? m_ResultHeights[best] : 0f;
        }

        public void AddRequest(Vector2 local)
        {
            for (int i = 0; i < m_Requests.Count; i++)
            {
                var r = m_Requests[i];
                if ((r.x - local.x) * (r.x - local.x) + (r.y - local.y) * (r.y - local.y) < 0.0625f)
                    return;
            }
            if (m_Requests.Count < k_MaxQueries)
                m_Requests.Add(new Vector4(local.x, local.y, 0f, 0f));
        }

        public bool hasRequests => m_Requests.Count > 0;

        /// <summary>Dispatches this frame's queries and reads them back (no new request while one is in flight).</summary>
        public void DispatchQueries(CommandBuffer cmd, ComputeShader cs, int kernel)
        {
            if (m_Requests.Count == 0 || m_ReadbackPending || m_Queries == null || !SystemInfo.supportsAsyncGPUReadback)
            {
                if (!m_ReadbackPending)
                    m_Requests.Clear();
                return;
            }
            int count = m_Requests.Count;
            for (int i = 0; i < count; i++)
            {
                m_RequestArray[i] = m_Requests[i];
                m_PendingPositions[i] = new Vector2(m_Requests[i].x, m_Requests[i].y);
            }
            m_PendingCount = count;
            m_Requests.Clear();
            cmd.SetBufferData(m_Queries, m_RequestArray, 0, 0, count);
            cmd.SetComputeIntParam(cs, PurrWaterSystem.Ids.QueryCount, count);
            cmd.SetComputeBufferParam(cs, kernel, PurrWaterSystem.Ids.Queries, m_Queries);
            cmd.SetComputeBufferParam(cs, kernel, PurrWaterSystem.Ids.QueryResults, m_Results);
            cmd.SetComputeTextureParam(cs, kernel, PurrWaterSystem.Ids.DisplacementBuffer, displacement);
            cmd.DispatchCompute(cs, kernel, 1, 1, 1);
            m_ReadbackPending = true;
            var results = m_Results;
            cmd.RequestAsyncReadback(m_Results, count * 16, 0, request =>
            {
                m_ReadbackPending = false;
                if (request.hasError || results != m_Results)
                    return;
                var data = request.GetData<Vector4>();
                int n = Mathf.Min(m_PendingCount, data.Length);
                for (int i = 0; i < n; i++)
                {
                    m_ResultPositions[i] = m_PendingPositions[i];
                    m_ResultHeights[i] = data[i].x;
                }
                m_ResultCount = n;
            });
        }
    }

    /// <summary>
    /// PURR Water: the water surfaces' shared resources (shaders, the grid meshes, the foam texture, Mobile's normal map),
    /// the simulation of the High-quality surfaces once a frame (HDRP's UpdateGPUWaterSimulation, its caustics) and the
    /// patches each camera draws (HDRP's instanced quads: a centre grid and rings that double in size, snapped to the
    /// camera).
    /// </summary>
    static class PurrWaterSystem
    {
        internal static class Ids
        {
            public static readonly int BandResolution = Shader.PropertyToID("_PurrWaterBandResolution");
            public static readonly int InvPatchSize = Shader.PropertyToID("_PurrWaterInvPatchSize");
            public static readonly int WindSpeed = Shader.PropertyToID("_PurrWaterWindSpeed");
            public static readonly int DirDampener = Shader.PropertyToID("_PurrWaterDirDampener");
            public static readonly int BandOrientation = Shader.PropertyToID("_PurrWaterBandOrientation");
            public static readonly int Amplitude = Shader.PropertyToID("_PurrWaterAmplitude");
            public static readonly int Time = Shader.PropertyToID("_PurrWaterTime");
            public static readonly int BandCount = Shader.PropertyToID("_PurrWaterBandCount");
            public static readonly int BandOffset = Shader.PropertyToID("_PurrWaterBandOffset");
            public static readonly int QueryCount = Shader.PropertyToID("_PurrWaterQueryCount");
            public static readonly int Queries = Shader.PropertyToID("_PurrWaterQueries");
            public static readonly int QueryResults = Shader.PropertyToID("_PurrWaterQueryResults");
            public static readonly int H0RW = Shader.PropertyToID("_H0BufferRW");
            public static readonly int H0 = Shader.PropertyToID("_H0Buffer");
            public static readonly int HtRealRW = Shader.PropertyToID("_HtRealBufferRW");
            public static readonly int HtImaginaryRW = Shader.PropertyToID("_HtImaginaryBufferRW");
            public static readonly int FFTReal = Shader.PropertyToID("_FFTRealBuffer");
            public static readonly int FFTImaginary = Shader.PropertyToID("_FFTImaginaryBuffer");
            public static readonly int FFTRealRW = Shader.PropertyToID("_FFTRealBufferRW");
            public static readonly int FFTImaginaryRW = Shader.PropertyToID("_FFTImaginaryBufferRW");
            public static readonly int DisplacementBuffer = Shader.PropertyToID("_WaterDisplacementBuffer");
            public static readonly int AdditionalRW = Shader.PropertyToID("_WaterAdditionalDataBufferRW");

            public static readonly int CausticsResolution = Shader.PropertyToID("_PurrCausticsResolution");
            public static readonly int CausticsPlane = Shader.PropertyToID("_PurrCausticsPlane");
            public static readonly int CausticsRegionSize = Shader.PropertyToID("_PurrCausticsRegionSize");
            public static readonly int CausticsMip = Shader.PropertyToID("_PurrCausticsMip");
            public static readonly int CausticsBand = Shader.PropertyToID("_PurrCausticsBand");

            public static readonly int Origin = Shader.PropertyToID("_PurrWaterOrigin");
            public static readonly int Axes = Shader.PropertyToID("_PurrWaterAxes");
            public static readonly int Extent = Shader.PropertyToID("_PurrWaterExtent");
            public static readonly int Band0 = Shader.PropertyToID("_PurrWaterBand0");
            public static readonly int Band1 = Shader.PropertyToID("_PurrWaterBand1");
            public static readonly int Band2 = Shader.PropertyToID("_PurrWaterBand2");
            public static readonly int FadeA = Shader.PropertyToID("_PurrWaterFadeA");
            public static readonly int FadeB = Shader.PropertyToID("_PurrWaterFadeB");
            public static readonly int Sim = Shader.PropertyToID("_PurrWaterSim");
            public static readonly int Orientation = Shader.PropertyToID("_PurrWaterOrientation");
            public static readonly int Foam = Shader.PropertyToID("_PurrWaterFoam");
            public static readonly int Scattering = Shader.PropertyToID("_PurrWaterScattering");
            public static readonly int Scattering2 = Shader.PropertyToID("_PurrWaterScattering2");
            public static readonly int Extinction = Shader.PropertyToID("_PurrWaterExtinction");
            public static readonly int Smoothness = Shader.PropertyToID("_PurrWaterSmoothness");
            public static readonly int Caustics = Shader.PropertyToID("_PurrWaterCaustics");
            public static readonly int Waves = Shader.PropertyToID("_PurrWaterWaves");
            public static readonly int WaveQ = Shader.PropertyToID("_PurrWaterWaveQ");
            public static readonly int Detail = Shader.PropertyToID("_PurrWaterDetail");
            public static readonly int Displacement = Shader.PropertyToID("_PurrWaterDisplacement");
            public static readonly int Additional = Shader.PropertyToID("_PurrWaterAdditional");
            public static readonly int CausticsTexture = Shader.PropertyToID("_PurrWaterCausticsTexture");
            public static readonly int FoamTexture = Shader.PropertyToID("_PurrWaterFoamTexture");
            public static readonly int NormalMap = Shader.PropertyToID("_PurrWaterNormalMap");
            public static readonly int Mobile = Shader.PropertyToID("_PurrWaterMobile");

            // PURR Water Decals
            public static readonly int DecalRegion = Shader.PropertyToID("_PurrWaterDecalRegion");
            public static readonly int DecalParams = Shader.PropertyToID("_PurrWaterDecalParams");
            public static readonly int Deformation = Shader.PropertyToID("_PurrWaterDeformation");
            public static readonly int DeformationSG = Shader.PropertyToID("_PurrWaterDeformationSG");
            public static readonly int FoamRegion = Shader.PropertyToID("_PurrWaterFoamRegion");
            public static readonly int QueryFrame = Shader.PropertyToID("_PurrWaterQueryFrame");
        }

        static ComputeShader s_SimulationCS, s_FFTCS;
        static Material s_HighMaterial, s_MobileMaterial, s_CausticsMaterial;
        static Texture2D s_FoamTexture;
        static RenderTexture s_NormalMap;
        static Mesh[] s_HighMeshes, s_MobileMeshes; // grid, ring, outer ring
        static RenderTexture s_HtR, s_HtI, s_RowR, s_RowI;
        static int s_ScratchResolution;
        static bool s_LoadFailed;
        internal static readonly Vector4[] s_WavesScratch = new Vector4[4];
        static readonly Vector4[] s_BandOffsets = new Vector4[3];
        static readonly SphericalHarmonicsL2[] s_AmbientProbe = new SphericalHarmonicsL2[1];

        internal const int k_HighMeshResolution = 128;
        internal const int k_MobileMeshResolution = 32;

        /// <summary>The High quality can run (compute shaders, the simulation's shaders).</summary>
        internal static bool HighSupported
        {
            get
            {
                if (!SystemInfo.supportsComputeShaders || SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3)
                    return false;
                LoadHigh();
                return s_SimulationCS != null && s_FFTCS != null && s_HighMaterial != null;
            }
        }

        static void LoadHigh()
        {
            if (s_SimulationCS != null || s_LoadFailed)
                return;
            s_SimulationCS = Resources.Load<ComputeShader>("PurrWater/PurrWaterSimulation");
            s_FFTCS = Resources.Load<ComputeShader>("PurrWater/PurrWaterFFT");
            var high = Resources.Load<Shader>("PurrWater/PurrWater");
            var caustics = Resources.Load<Shader>("PurrWater/PurrWaterCaustics");
            if (high != null && high.isSupported)
                s_HighMaterial = CoreUtils.CreateEngineMaterial(high);
            if (caustics != null && caustics.isSupported)
                s_CausticsMaterial = CoreUtils.CreateEngineMaterial(caustics);
            s_LoadFailed = s_SimulationCS == null || s_FFTCS == null || s_HighMaterial == null;
        }

        static bool LoadCommon()
        {
            if (s_FoamTexture == null)
                s_FoamTexture = Resources.Load<Texture2D>("PurrWater/PurrWaterFoam");
            if (s_MobileMaterial == null)
            {
                var mobile = Resources.Load<Shader>("PurrWater/PurrWaterMobile");
                if (mobile == null || !mobile.isSupported)
                    return false;
                s_MobileMaterial = CoreUtils.CreateEngineMaterial(mobile);
            }
            return true;
        }

        internal static Material MobileMaterial => s_MobileMaterial;
        internal static Texture FoamTexture => s_FoamTexture;

        internal static void Cleanup()
        {
            CoreUtils.Destroy(s_HighMaterial);
            CoreUtils.Destroy(s_MobileMaterial);
            CoreUtils.Destroy(s_CausticsMaterial);
            s_HighMaterial = s_MobileMaterial = s_CausticsMaterial = null;
            CoreUtils.Destroy(s_NormalMap);
            s_NormalMap = null;
            ReleaseScratch();
            DestroyMeshes(ref s_HighMeshes);
            DestroyMeshes(ref s_MobileMeshes);
            s_SimulationCS = s_FFTCS = null;
            s_LoadFailed = false;
            s_DecalFrame = -1;
            PurrWaterDecalSystem.Cleanup();
            foreach (var s in PurrWaterSurface.surfaces)
            {
                s.gpuFrame = -1;
                s.simulation?.Release();
                s.simulation = null;
            }
        }

        static void DestroyMeshes(ref Mesh[] meshes)
        {
            if (meshes == null)
                return;
            foreach (var m in meshes)
                CoreUtils.Destroy(m);
            meshes = null;
        }

        static void ReleaseScratch()
        {
            CoreUtils.Destroy(s_HtR);
            CoreUtils.Destroy(s_HtI);
            CoreUtils.Destroy(s_RowR);
            CoreUtils.Destroy(s_RowI);
            s_HtR = s_HtI = s_RowR = s_RowI = null;
            s_ScratchResolution = 0;
        }

        static RenderTexture Scratch(int res, string name)
        {
            var desc = new RenderTextureDescriptor(res, res, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.None)
            {
                dimension = TextureDimension.Tex2DArray, volumeDepth = 3, enableRandomWrite = true, msaaSamples = 1,
            };
            var rt = new RenderTexture(desc) { name = name, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
            rt.Create();
            return rt;
        }

        #region Time and properties

        /// <summary>Advances a surface's simulation time once a frame (HDRP: game time in Play Mode, real time in the editor).</summary>
        static void UpdateTime(PurrWaterSurface s)
        {
            int frame = UnityEngine.Time.frameCount;
            if (s.simulatedFrame == frame)
                return;
            s.simulatedFrame = frame;
            float now = Application.isPlaying ? UnityEngine.Time.time : (float)UnityEngine.Time.realtimeSinceStartupAsDouble;
            if (s.lastTime < 0f)
                s.lastTime = now;
            float delta = now - s.lastTime;
            s.lastTime = now;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPaused)
                delta = 0f;
            else if (!Application.isPlaying)
                delta = Mathf.Min(delta, 0.033f);
#endif
            s.simulationTime += Mathf.Max(delta, 0f) * s.timeMultiplier;
        }

        static Vector4 Linear(Color c) => new Vector4(c.linear.r, c.linear.g, c.linear.b, 0f);

        /// <summary>A surface's shader properties for its quality (the per-surface constants of PurrWater.hlsl).</summary>
        internal static void SetProperties(PurrWaterSurface s, PurrWaterQuality quality, MaterialPropertyBlock mpb, out float maxWaveHeight, out float maxFadeDistance)
        {
            var spectrum = s.EvaluateSpectrum();
            int bands = s.bandCount;
            maxWaveHeight = s.MaxWaveHeight(spectrum);
            // the ambient probe for SampleSH (DrawMesh / DrawProcedural have no renderer to take light probes from)
            s_AmbientProbe[0] = RenderSettings.ambientProbe;
            mpb.CopySHCoefficientArraysFrom(s_AmbientProbe);
            s.Fade(spectrum, out var fadeA, out var fadeB, out maxFadeDistance);
            Vector3 position = s.transform.position;
            Vector2 right = s.Right(), forward = s.Forward();
            float mode = s.geometry == PurrWaterGeometry.Infinite ? 0f : (s.geometry == PurrWaterGeometry.Quad ? 1f : 2f);
            mpb.SetVector(Ids.Origin, new Vector4(position.x, position.y, position.z, mode));
            mpb.SetVector(Ids.Axes, new Vector4(right.x, right.y, forward.x, forward.y));
            float halfX = s.geometry == PurrWaterGeometry.Quad ? s.size.x * 0.5f : 1e7f;
            float halfZ = s.geometry == PurrWaterGeometry.Quad ? s.size.y * 0.5f : 1e7f;
            float depth = s.geometry == PurrWaterGeometry.Infinite ? 1e7f : s.volumeDepth;
            mpb.SetVector(Ids.Extent, new Vector4(halfX, halfZ, depth, 1f));

            for (int b = 0; b < 3; b++)
            {
                float inv = 1f / Mathf.Max(spectrum.patchSizes[b], 1e-3f);
                float orientation = spectrum.orientations[b] * Mathf.Deg2Rad;
                float scroll = spectrum.currents[b] * s.simulationTime * inv;
                var band = new Vector4(inv, Mathf.Cos(orientation) * scroll, Mathf.Sin(orientation) * scroll, b < bands ? spectrum.amplitudes[b] : 0f);
                mpb.SetVector(b == 0 ? Ids.Band0 : (b == 1 ? Ids.Band1 : Ids.Band2), band);
                s_BandOffsets[b] = new Vector4(band.y, band.z, 0f, 0f);
            }
            mpb.SetVector(Ids.FadeA, fadeA);
            mpb.SetVector(Ids.FadeB, fadeB);
            int resolution = (int)s.simulationResolution;
            // PURR Water Decals: the region's deformation and foam (black where there are none); the deformation raises
            // the bounds (patches' culling, the underwater tests) - not the scattering
            float deformationHeight = PurrWaterDecalSystem.MaxDeformation(s);
            var region = s.decalRegion;
            bool deformation = region != null && region.deformationActive;
            bool decalFoam = region != null && region.foamActive && region.FoamBuffer != null;
            mpb.SetVector(Ids.DecalRegion, new Vector4(s.frameRegionCenter.x, s.frameRegionCenter.y, 1f / Mathf.Max(s.frameRegionSize.x, 1e-3f), 1f / Mathf.Max(s.frameRegionSize.y, 1e-3f)));
            mpb.SetVector(Ids.DecalParams, new Vector4(deformation ? 1f : 0f, decalFoam ? 1f : 0f, deformationHeight, 0f));
            mpb.SetTexture(Ids.Deformation, deformation ? (Texture)region.deformation : Texture2D.blackTexture);
            mpb.SetTexture(Ids.DeformationSG, deformation ? (Texture)region.deformationSG : Texture2D.blackTexture);
            mpb.SetTexture(Ids.FoamRegion, decalFoam ? (Texture)region.FoamBuffer : Texture2D.blackTexture);
            mpb.SetVector(Ids.Sim, new Vector4(bands, resolution, s.simulationTime, maxWaveHeight + deformationHeight));

            float scatteringWaveHeight = Mathf.Max(maxWaveHeight * PurrWaterConsts.k_ScatteringRange, PurrWaterConsts.k_MinScatteringAmplitude);
            float foamAmount = bands == 3 ? 12f * Mathf.Pow(0.8f + s.foamAmount * 0.28f, 0.25f)
                : bands == 2 ? 8f * Mathf.Pow(0.72f + s.foamAmount * 0.28f, 0.25f)
                : 4f * Mathf.Pow(0.72f + s.foamAmount * 0.28f, 0.25f);
            // HDRP's simulation foam wind curve: none below 20 % of the swell's maximum wind speed, all above 30 %
            float windRatio = spectrum.windSpeeds.x / (PurrWaterConsts.k_SwellMaximumWindSpeed * PurrWaterConsts.k_KilometerPerHourToMeterPerSecond);
            float foamIntensity = s.foam ? Mathf.Clamp01((windRatio - 0.2f) / 0.1f) : 0f;
            if (quality == PurrWaterQuality.Mobile)
            {
                foamAmount = Mathf.Lerp(0.55f, 0.95f, s.foamAmount); // Jacobian threshold of the Gerstner waves
                foamIntensity = s.foam ? 1f : 0f;
            }
            mpb.SetVector(Ids.Orientation, new Vector4(spectrum.orientations.x * Mathf.Deg2Rad, scatteringWaveHeight, foamAmount, foamIntensity));
            mpb.SetVector(Ids.Foam, new Vector4(s.foamTiling, 0f, s.foamSmoothness, 1f));
            mpb.SetVector(Ids.Scattering, Linear(s.scatteringColor) + new Vector4(0f, 0f, 0f, s.ambientScattering));
            mpb.SetVector(Ids.Scattering2, new Vector4(s.heightScattering, s.displacementScattering, s.tipScattering, s.bodyScattering));
            Color rc = s.refractionColor.linear;
            Vector3 extinction = (-Mathf.Log(0.02f) / Mathf.Max(s.absorptionDistance, 1e-3f)) *
                                 new Vector3(Mathf.Max(1f - rc.r, 0.01f), Mathf.Max(1f - rc.g, 0.01f), Mathf.Max(1f - rc.b, 0.01f));
            mpb.SetVector(Ids.Extinction, new Vector4(extinction.x, extinction.y, extinction.z, Mathf.Min(s.absorptionDistance, s.maxRefractionDistance)));
            mpb.SetVector(Ids.Smoothness, new Vector4(s.smoothness, s.farSmoothness, s.smoothnessFadeStart, 1f / Mathf.Max(s.smoothnessFadeDistance, 1e-3f)));
            float envRoughness = s.surfaceType == PurrWaterSurfaceType.Pool ? 0f : Mathf.Lerp(0f, 0.15f, Mathf.Clamp01(s.largeWindSpeed / PurrWaterConsts.k_EnvRoughnessWindSpeed));
            int causticsBand = Mathf.Min(s.surfaceType == PurrWaterSurfaceType.Ocean ? 2 : 1, bands - 1);
            bool caustics = quality == PurrWaterQuality.High && s.caustics && s.simulation != null && s.simulation.caustics != null;
            mpb.SetVector(Ids.Caustics, new Vector4(caustics ? s.causticsIntensity : 0f, 1f / Mathf.Max(spectrum.patchSizes[causticsBand], 1e-3f), s.causticsPlaneBlendDistance, envRoughness));
            if (s_FoamTexture != null)
                mpb.SetTexture(Ids.FoamTexture, s_FoamTexture);

            if (quality == PurrWaterQuality.High && s.simulation != null)
            {
                mpb.SetTexture(Ids.Displacement, s.simulation.displacement);
                mpb.SetTexture(Ids.Additional, s.simulation.additional);
                mpb.SetTexture(Ids.CausticsTexture, caustics ? (Texture)s.simulation.caustics : Texture2D.blackTexture);
            }
            else
            {
                s.MobileWaves(spectrum, s_WavesScratch, out var steepness);
                mpb.SetVectorArray(Ids.Waves, s_WavesScratch);
                mpb.SetVector(Ids.WaveQ, steepness);
                float tiling = Mathf.Max(s.mobileRippleTiling, 1e-3f);
                mpb.SetVector(Ids.Detail, new Vector4(tiling, tiling * 2.37f, 0.6f + spectrum.windSpeeds.x * 0.05f, s.mobileRippleStrength));
                mpb.SetVector(Ids.Mobile, new Vector4(0f, s.shoreFoamWidth, s.mobileWaveFadeDistance, Mathf.Lerp(0.55f, 0.95f, s.foamAmount)));
                if (s_NormalMap != null)
                    mpb.SetTexture(Ids.NormalMap, s_NormalMap);
            }
            maxWaveHeight += deformationHeight;
        }

        #endregion

        #region Simulation

        static int s_DecalFrame = -1;

        // a High surface's GPU simulation: once a frame, for a camera that sees it, for height queries (floating objects), or
        // to have one at all
        static bool NeedsSimulation(PurrWaterSurface s, int frame) =>
            s.gpuFrame != frame && (s.simulation == null || s.simulation.displacement == null || s.viewedFrame == frame || s.simulation.hasRequests);

        /// <summary>Advances the surfaces' time; true: Simulate has something to do for this camera (surfaces nobody sees
        /// keep their time running, not their simulation).</summary>
        internal static bool NeedsUpdate()
        {
            if (!LoadCommon())
                return false;
            int frame = UnityEngine.Time.frameCount;
            bool needed = s_NormalMap == null || (s_DecalFrame != frame && PurrWaterDecalSystem.active);
            foreach (var s in PurrWaterSurface.surfaces)
            {
                if (s == null || !s.isActiveAndEnabled)
                    continue;
                UpdateTime(s);
                needed |= s.effectiveQuality == PurrWaterQuality.High ? NeedsSimulation(s, frame) : s.simulation != null;
            }
            return needed;
        }

        /// <summary>Runs the simulations of the High-quality surfaces that need it this frame (and Mobile's normal map bake once).</summary>
        internal static void Simulate(CommandBuffer cmd)
        {
            if (!LoadCommon())
                return;
            int frame = UnityEngine.Time.frameCount;
            if (s_NormalMap == null)
            {
                var desc = new RenderTextureDescriptor(256, 256, GraphicsFormat.R16G16_SFloat, GraphicsFormat.None) { useMipMap = true, autoGenerateMips = false, msaaSamples = 1 };
                s_NormalMap = new RenderTexture(desc) { name = "PURR Water Ripples", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave };
                s_NormalMap.Create();
                cmd.SetRenderTarget(s_NormalMap, 0);
                cmd.DrawProcedural(Matrix4x4.identity, s_MobileMaterial, 1, MeshTopology.Triangles, 3, 1);
                cmd.GenerateMips(s_NormalMap);
            }
            // PURR Water Decals: the atlas, the regions' deformation and foam (before the height queries read them)
            if (s_DecalFrame != frame)
            {
                s_DecalFrame = frame;
                PurrWaterDecalSystem.Render(cmd);
            }
            foreach (var s in PurrWaterSurface.surfaces)
            {
                if (s == null || !s.isActiveAndEnabled)
                    continue;
                UpdateTime(s);
                if (s.effectiveQuality != PurrWaterQuality.High)
                {
                    if (s.simulation != null)
                    {
                        s.simulation.Release();
                        s.simulation = null;
                    }
                    continue;
                }
                if (!NeedsSimulation(s, frame))
                    continue;
                s.gpuFrame = frame;
                SimulateHigh(cmd, s);
            }
        }

        static void SimulateHigh(CommandBuffer cmd, PurrWaterSurface s)
        {
            int res = (int)s.simulationResolution;
            int bands = s.bandCount;
            bool withCaustics = s.caustics && s_CausticsMaterial != null;
            s.simulation ??= new PurrWaterSimulation();
            var sim = s.simulation;
            if (!sim.Matches(res, bands, withCaustics))
                sim.Allocate(res, bands, withCaustics);
            if (s_ScratchResolution != res)
            {
                ReleaseScratch();
                s_HtR = Scratch(res, "PURR Water Ht Real");
                s_HtI = Scratch(res, "PURR Water Ht Imaginary");
                s_RowR = Scratch(res, "PURR Water FFT Row Real");
                s_RowI = Scratch(res, "PURR Water FFT Row Imaginary");
                s_ScratchResolution = res;
            }

            var spectrum = s.EvaluateSpectrum();
            if (!SameSpectrum(sim.spectrum, spectrum))
            {
                sim.spectrum = spectrum;
                sim.spectrumValid = false;
            }

            var cs = s_SimulationCS;
            using (new ProfilingScope(cmd, Profiling.Simulation))
            {
                cmd.SetComputeIntParam(cs, Ids.BandResolution, res);
                var inv = new Vector4(1f / spectrum.patchSizes.x, 1f / spectrum.patchSizes.y, 1f / spectrum.patchSizes.z, 1f);
                cmd.SetComputeVectorParam(cs, Ids.InvPatchSize, inv);
                cmd.SetComputeVectorParam(cs, Ids.WindSpeed, spectrum.windSpeeds);
                cmd.SetComputeVectorParam(cs, Ids.DirDampener, spectrum.dampeners);
                cmd.SetComputeVectorParam(cs, Ids.BandOrientation, spectrum.orientations * Mathf.Deg2Rad);
                cmd.SetComputeVectorParam(cs, Ids.Amplitude, spectrum.amplitudes);
                cmd.SetComputeFloatParam(cs, Ids.Time, s.simulationTime);
                int tiles = res / 8;
                if (!sim.spectrumValid)
                {
                    int k = cs.FindKernel("InitializePhillipsSpectrum");
                    cmd.SetComputeTextureParam(cs, k, Ids.H0RW, sim.h0);
                    cmd.DispatchCompute(cs, k, tiles, tiles, bands);
                    sim.spectrumValid = true;
                }
                int dispersion = cs.FindKernel("EvaluateDispersion");
                cmd.SetComputeTextureParam(cs, dispersion, Ids.H0, sim.h0);
                cmd.SetComputeTextureParam(cs, dispersion, Ids.HtRealRW, s_HtR);
                cmd.SetComputeTextureParam(cs, dispersion, Ids.HtImaginaryRW, s_HtI);
                cmd.DispatchCompute(cs, dispersion, tiles, tiles, bands);

                var fft = s_FFTCS;
                int row = fft.FindKernel("RowPassTi_" + res);
                int col = fft.FindKernel("ColPassTi_" + res);
                cmd.SetComputeTextureParam(fft, row, Ids.FFTReal, s_HtR);
                cmd.SetComputeTextureParam(fft, row, Ids.FFTImaginary, s_HtI);
                cmd.SetComputeTextureParam(fft, row, Ids.FFTRealRW, s_RowR);
                cmd.SetComputeTextureParam(fft, row, Ids.FFTImaginaryRW, s_RowI);
                cmd.DispatchCompute(fft, row, 1, res, bands);
                cmd.SetComputeTextureParam(fft, col, Ids.FFTReal, s_RowR);
                cmd.SetComputeTextureParam(fft, col, Ids.FFTImaginary, s_RowI);
                cmd.SetComputeTextureParam(fft, col, Ids.FFTRealRW, sim.displacement);
                cmd.SetComputeTextureParam(fft, col, Ids.FFTImaginaryRW, s_HtI);
                cmd.DispatchCompute(fft, col, 1, res, bands);

                int normals = cs.FindKernel("EvaluateNormals");
                cmd.SetComputeTextureParam(cs, normals, Ids.DisplacementBuffer, sim.displacement);
                cmd.SetComputeTextureParam(cs, normals, Ids.AdditionalRW, sim.additional, 0);
                cmd.DispatchCompute(cs, normals, tiles, tiles, bands);
                cmd.GenerateMips(sim.additional);

                // height queries (the camera's water level, scripts)
                for (int b = 0; b < 3; b++)
                {
                    float scroll = spectrum.currents[b] * s.simulationTime * inv[b];
                    float orientation = spectrum.orientations[b] * Mathf.Deg2Rad;
                    s_BandOffsets[b] = new Vector4(Mathf.Cos(orientation) * scroll, Mathf.Sin(orientation) * scroll, 0f, 0f);
                }
                cmd.SetComputeIntParam(cs, Ids.BandCount, bands);
                cmd.SetComputeVectorArrayParam(cs, Ids.BandOffset, s_BandOffsets);
                // PURR Water Decals: the deformation counts in the heights
                int heights = cs.FindKernel("EvaluateHeights");
                var region = s.decalRegion;
                bool deformation = region != null && region.deformationActive;
                Vector3 origin = s.transform.position;
                Vector2 right = s.Right(), forward = s.Forward();
                cmd.SetComputeVectorParam(cs, Ids.QueryFrame, new Vector4(origin.x, origin.z, deformation ? 1f : 0f, 0f));
                cmd.SetComputeVectorParam(cs, Ids.Axes, new Vector4(right.x, right.y, forward.x, forward.y));
                cmd.SetComputeVectorParam(cs, Ids.DecalRegion, new Vector4(s.frameRegionCenter.x, s.frameRegionCenter.y, 1f / Mathf.Max(s.frameRegionSize.x, 1e-3f), 1f / Mathf.Max(s.frameRegionSize.y, 1e-3f)));
                cmd.SetComputeTextureParam(cs, heights, Ids.Deformation, deformation ? (Texture)region.deformation : Texture2D.blackTexture);
                sim.DispatchQueries(cmd, cs, heights);
            }

            if (sim.caustics != null)
            {
                using (new ProfilingScope(cmd, Profiling.Caustics))
                {
                    int causticsBand = Mathf.Min(s.surfaceType == PurrWaterSurfaceType.Ocean ? 2 : 1, bands - 1);
                    const int quads = 256;
                    var mpb = sim.causticsProperties ??= new MaterialPropertyBlock();
                    mpb.SetTexture(Ids.Additional, sim.additional);
                    mpb.SetInt(Ids.CausticsResolution, quads);
                    mpb.SetFloat(Ids.CausticsPlane, s.virtualPlaneDistance);
                    mpb.SetFloat(Ids.CausticsRegionSize, spectrum.patchSizes[causticsBand]);
                    mpb.SetFloat(Ids.CausticsMip, Mathf.Max(0f, Mathf.Log(res / 64f, 2f)));
                    mpb.SetInt(Ids.CausticsBand, causticsBand);
                    cmd.SetRenderTarget(sim.caustics);
                    cmd.ClearRenderTarget(false, true, Color.black);
                    cmd.DrawProcedural(Matrix4x4.identity, s_CausticsMaterial, 0, MeshTopology.Triangles, quads * quads * 6, 1, mpb);
                    cmd.GenerateMips(sim.caustics);
                }
            }
        }

        static bool SameSpectrum(in PurrWaterSurface.Spectrum a, in PurrWaterSurface.Spectrum b) =>
            a.patchSizes == b.patchSizes && a.orientations == b.orientations && a.windSpeeds == b.windSpeeds && a.dampeners == b.dampeners;

        static class Profiling
        {
            public static readonly ProfilingSampler Simulation = new ProfilingSampler("PURR Water Simulation");
            public static readonly ProfilingSampler Caustics = new ProfilingSampler("PURR Water Caustics");
        }

        #endregion

        #region Geometry

        internal struct Draw
        {
            public Mesh mesh;
            public Matrix4x4 matrix;
            public Material material;
            public int pass;
            public MaterialPropertyBlock properties;
        }

        static Mesh[] Meshes(int resolution)
        {
            ref var meshes = ref resolution == k_HighMeshResolution ? ref s_HighMeshes : ref s_MobileMeshes;
            if (meshes == null || meshes[0] == null)
            {
                BuildGridMeshes(resolution, out var grid, out var ring, out var ringLow);
                meshes = new[] { grid, ring, ringLow };
            }
            return meshes;
        }

        // HDRP's BuildGridMeshes (HDRenderPipeline.WaterSystem.Utilities.cs): the centre grid [-0.5, 0.5]^2, the ring
        // strip that four rotations turn into the ring between 0.5 and 1 (its inner edge matches the finer grid), and the
        // flat outer ring out to 1000
        static void BuildGridMeshes(int meshResolution, out Mesh grid, out Mesh ring, out Mesh ringLow)
        {
            int i, y, ti, vi;
            var vertices = new Vector3[(meshResolution + 1) * (meshResolution + 1)];
            for (i = 0, y = 0; y <= meshResolution; y++)
                for (int x = 0; x <= meshResolution; x++, i++)
                    vertices[i] = new Vector3(x / (float)meshResolution - 0.5f, 0f, y / (float)meshResolution - 0.5f);
            var triangles = new int[meshResolution * meshResolution * 6];
            for (ti = 0, vi = 0, y = 0; y < meshResolution; y++, vi++)
            {
                for (int x = 0; x < meshResolution; x++, ti += 6, vi++)
                {
                    triangles[ti] = vi;
                    triangles[ti + 3] = triangles[ti + 2] = vi + 1;
                    triangles[ti + 4] = triangles[ti + 1] = vi + meshResolution + 1;
                    triangles[ti + 5] = vi + meshResolution + 2;
                }
            }
            grid = NewMesh("PURR Water Grid", vertices, triangles);

            int resX = meshResolution - meshResolution / 4, resY = meshResolution / 4 - 1;
            int subdivStart = meshResolution / 4, subdivCount = meshResolution;
            int quadCount = 2 * ((meshResolution - meshResolution / 4) * (meshResolution / 4 - 1) + meshResolution / 4);
            int triCount = quadCount + 3 * meshResolution / 2;
            float offsetX = meshResolution / 4, scale = 2f / meshResolution;
            vertices = new Vector3[(resY + 1) * (resX + 1) + (subdivStart + subdivCount + 1)];
            for (i = 0, y = 0; y <= resY; y++)
                for (int x = 0; x <= resX; x++, i++)
                    vertices[i] = new Vector3((x - offsetX) * scale - 0.5f, 0f, (y - resY - 1) * scale - 0.5f);
            for (int x = 0; x <= subdivStart; x++, i++)
                vertices[i] = new Vector3((x - offsetX) * scale - 0.5f, 0f, -0.5f);
            for (int x = 1; x <= subdivCount; x++, i++)
                vertices[i] = new Vector3(x * scale * 0.5f - 0.5f, 0f, -0.5f);
            triangles = new int[triCount * 3];
            for (ti = 0, vi = 0, y = 0; y < resY; y++, vi++)
            {
                for (int x = 0; x < resX; x++, ti += 6, vi++)
                {
                    triangles[ti] = vi;
                    triangles[ti + 1] = vi + resX + 1;
                    triangles[ti + 2] = vi + 1;
                    triangles[ti + 3] = vi + 1;
                    triangles[ti + 4] = vi + resX + 1;
                    triangles[ti + 5] = vi + resX + 2;
                }
            }
            for (int x = 0; x < subdivStart; x++, ti += 6, vi++)
            {
                triangles[ti] = vi;
                triangles[ti + 1] = vi + resX + 1;
                triangles[ti + 2] = vi + 1;
                triangles[ti + 3] = vi + 1;
                triangles[ti + 4] = vi + resX + 1;
                triangles[ti + 5] = vi + resX + 2;
            }
            for (int x = 0; x < subdivCount / 2; x++, ti += 9, vi++)
            {
                triangles[ti] = vi;
                triangles[ti + 1] = vi + resX + x + 1;
                triangles[ti + 2] = vi + resX + x + 2;
                triangles[ti + 3] = vi;
                triangles[ti + 4] = vi + resX + x + 2;
                triangles[ti + 5] = vi + 1;
                triangles[ti + 6] = vi + 1;
                triangles[ti + 7] = vi + resX + x + 2;
                triangles[ti + 8] = vi + resX + x + 3;
            }
            ring = NewMesh("PURR Water Ring", vertices, triangles);

            const float close = 0.999f, far = 1000f;
            var low = new[]
            {
                new Vector3(-1f, 0f, 1f) * close, new Vector3(1f, 0f, 1f) * close, new Vector3(-1f, 0f, -1f) * close, new Vector3(1f, 0f, -1f) * close,
                new Vector3(-1f, 0f, 1f) * far, new Vector3(1f, 0f, 1f) * far, new Vector3(-1f, 0f, -1f) * far, new Vector3(1f, 0f, -1f) * far,
            };
            ringLow = NewMesh("PURR Water Outer Ring", low, new[] { 0, 4, 1, 1, 4, 5, 1, 5, 3, 3, 5, 7, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4 });
        }

        static Mesh NewMesh(string name, Vector3[] vertices, int[] triangles)
        {
            var mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
            if (vertices.Length > 65000)
                mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(2e4f, 2e4f, 2e4f)); // placed by the draw's matrix; culled per patch
            mesh.UploadMeshData(true);
            return mesh;
        }

        static readonly Plane[] s_Planes = new Plane[6];

        /// <summary>The draws of the water surfaces in a camera's frustum, and the High ones among those surfaces.</summary>
        internal static void CollectDraws(Camera camera, List<Draw> draws, List<PurrWaterSurface> viewed, out bool anyHigh, out bool anyMobile, out PurrWaterSurface underwaterSurface, out float reflectionPlane)
        {
            draws.Clear();
            viewed.Clear();
            anyHigh = anyMobile = false;
            underwaterSurface = null;
            reflectionPlane = float.NaN;
            if (!LoadCommon())
                return;
            GeometryUtility.CalculateFrustumPlanes(camera, s_Planes);
            float lowestInView = LowestPointInView(camera);
            Vector3 cameraPosition = camera.transform.position;
            float bestUnderwater = float.MaxValue;
            float bestReflectionScore = -1f;
            foreach (var s in PurrWaterSurface.surfaces)
            {
                if (s == null || !s.isActiveAndEnabled)
                    continue;
                var quality = s.effectiveQuality;
                if (quality == PurrWaterQuality.High && (s.simulation == null || s.simulation.displacement == null))
                    continue; // not simulated yet (its first frame)
                var material = quality == PurrWaterQuality.High ? s_HighMaterial : s_MobileMaterial;
                if (material == null)
                    continue;
                s.properties ??= new MaterialPropertyBlock();
                SetProperties(s, quality, s.properties, out float maxWaveHeight, out float maxFadeDistance);
                // the camera near or below the surface: its underwater view (the closest one)
                float level = s.waterLevel;
                if (s.underwater && cameraPosition.y < level + maxWaveHeight * 1.5f + camera.nearClipPlane + 0.5f)
                {
                    Vector2 local = s.WorldToLocal(cameraPosition);
                    bool inside = s.geometry == PurrWaterGeometry.Infinite ||
                                  (s.geometry == PurrWaterGeometry.Quad && Mathf.Abs(local.x) <= s.size.x * 0.5f + 1f && Mathf.Abs(local.y) <= s.size.y * 0.5f + 1f) ||
                                  (s.geometry == PurrWaterGeometry.CustomMesh && s.customMesh != null && WorldBounds(s.transform.localToWorldMatrix, s.customMesh.bounds).Contains(new Vector3(cameraPosition.x, level, cameraPosition.z)));
                    if (inside && (s.geometry == PurrWaterGeometry.Infinite || cameraPosition.y > level - s.volumeDepth - 1f))
                    {
                        float d = Mathf.Abs(cameraPosition.y - level);
                        if (d < bestUnderwater)
                        {
                            bestUnderwater = d;
                            underwaterSurface = s;
                        }
                    }
                }

                int before = draws.Count;
                if (s.geometry == PurrWaterGeometry.CustomMesh)
                {
                    if (s.customMesh != null && InView(s, maxWaveHeight))
                        draws.Add(new Draw { mesh = s.customMesh, matrix = s.transform.localToWorldMatrix, material = material, pass = 0, properties = s.properties });
                }
                else if (lowestInView < level + maxWaveHeight + 1f) // (looking up: no surface, no reflections of it)
                    AddPatches(s, camera, quality, material, maxWaveHeight, maxFadeDistance, draws);
                if (draws.Count > before)
                {
                    anyHigh |= quality == PurrWaterQuality.High;
                    anyMobile |= quality != PurrWaterQuality.High;
                    if (quality == PurrWaterQuality.High)
                        viewed.Add(s);
                }
                // the planar reflections' plane: the visible High surface below the camera that covers the most of the
                // view (an infinite one; else the largest area over the squared distance)
                if (quality == PurrWaterQuality.High && draws.Count > before && cameraPosition.y > level + 0.1f)
                {
                    float score = float.MaxValue;
                    if (s.geometry == PurrWaterGeometry.Quad)
                    {
                        Vector2 local = s.WorldToLocal(cameraPosition);
                        Vector2 half = s.size * 0.5f;
                        Vector2 nearest = new Vector2(Mathf.Clamp(local.x, -half.x, half.x), Mathf.Clamp(local.y, -half.y, half.y));
                        float d2 = (nearest - local).sqrMagnitude + (cameraPosition.y - level) * (cameraPosition.y - level);
                        score = s.size.x * s.size.y / Mathf.Max(d2, 1f);
                    }
                    else if (s.geometry == PurrWaterGeometry.CustomMesh && s.customMesh != null)
                    {
                        var b = WorldBounds(s.transform.localToWorldMatrix, s.customMesh.bounds);
                        score = b.size.x * b.size.z / Mathf.Max(b.SqrDistance(cameraPosition), 1f);
                    }
                    if (score > bestReflectionScore)
                    {
                        bestReflectionScore = score;
                        reflectionPlane = level;
                    }
                }
            }
        }

        // height of the view frustum's lowest corner
        static float LowestPointInView(Camera camera)
        {
            var clipToWorld = camera.cullingMatrix.inverse;
            float lowest = float.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                var p = clipToWorld * new Vector4((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f, 1f);
                if (!(p.w > 0f)) // no far plane to speak of: everything may be in view
                    return float.MinValue;
                lowest = Mathf.Min(lowest, p.y / p.w);
            }
            return lowest;
        }

        static bool InView(PurrWaterSurface s, float maxWaveHeight)
        {
            var b = WorldBounds(s.transform.localToWorldMatrix, s.customMesh.bounds);
            b.Expand(2f * maxWaveHeight * Mathf.Max(1f, PurrWaterConsts.k_Choppiness));
            return GeometryUtility.TestPlanesAABB(s_Planes, b);
        }

        internal static Bounds WorldBounds(Matrix4x4 m, Bounds b)
        {
            Vector3 center = m.MultiplyPoint3x4(b.center);
            Vector3 e = b.extents;
            Vector3 extents = new Vector3(
                Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
                Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
                Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);
            // the water body below the surface counts too
            return new Bounds(center, extents * 2f + new Vector3(2f, 2f, 2f));
        }

        static void AddPatches(PurrWaterSurface s, Camera camera, PurrWaterQuality quality, Material material, float maxWaveHeight, float maxFadeDistance, List<Draw> draws)
        {
            int resolution = quality == PurrWaterQuality.High ? k_HighMeshResolution : k_MobileMeshResolution;
            var meshes = Meshes(resolution);
            Vector3 cameraPosition = camera.transform.position;
            float level = s.waterLevel;
            float maxWaveDisplacement = maxWaveHeight * PurrWaterConsts.k_Choppiness;

            // HDRP: the grid's size keeps the triangles' size on screen at the camera's height
            float distance = maxWaveDisplacement + Mathf.Abs(cameraPosition.y - level);
            float pixelsPerMetre = camera.orthographic
                ? camera.pixelHeight / (2f * camera.orthographicSize)
                : Mathf.Abs(camera.projectionMatrix.m00) * 0.5f * camera.pixelWidth / Mathf.Max(distance, 0.05f);
            float vertexSpace = Mathf.Clamp(pixelsPerMetre / resolution, 1e-4f, 1f);
            float gridSize = (1 << Mathf.Clamp((int)Mathf.Log(1f / vertexSpace, 2f), 0, 16)) * s.triangleSize * (quality == PurrWaterQuality.High ? 1f : 0.5f);

            Vector2 cameraLocal = s.WorldToLocal(cameraPosition);
            float cameraStep = (1 << 5) * gridSize / resolution;
            Vector2 patchOffset = new Vector2(Mathf.Round(cameraLocal.x / cameraStep) * cameraStep, Mathf.Round(cameraLocal.y / cameraStep) * cameraStep);
            Vector2 half = new Vector2(s.size.x * 0.5f, s.size.y * 0.5f);
            bool finite = s.geometry == PurrWaterGeometry.Quad;
            if (finite)
                patchOffset = new Vector2(Mathf.Clamp(patchOffset.x, -half.x, half.x), Mathf.Clamp(patchOffset.y, -half.y, half.y));

            float reach;
            if (finite)
            {
                // the farthest corner of the quad from the patches' centre
                reach = Mathf.Max(Mathf.Abs(patchOffset.x) + half.x, Mathf.Abs(patchOffset.y) + half.y) * 1.42f;
            }
            else
                reach = Mathf.Max(maxFadeDistance, camera.farClipPlane * 0.25f);
            int maxLod = Mathf.Clamp(Mathf.CeilToInt(Mathf.Log(Mathf.Max(reach, gridSize) / gridSize, 2f)) + 1, 1, 12);

            Vector2 right = s.Right(), forward = s.Forward();
            Vector3 origin = s.transform.position;
            Matrix4x4 waterToWorld = new Matrix4x4(
                new Vector4(right.x, 0f, right.y, 0f),
                new Vector4(0f, 1f, 0f, 0f),
                new Vector4(forward.x, 0f, forward.y, 0f),
                new Vector4(origin.x, origin.y, origin.z, 1f));

            // centre grid
            AddPatch(meshes[0], waterToWorld, new Vector2(1f, 0f), gridSize, patchOffset, new Vector2(0f, 0f), new Vector2(0.5f, 0.5f), s, finite, half, maxWaveHeight, maxWaveDisplacement, material, draws);
            // rings: id = rotation, scale = 2^level (HDRP's ComputePatchBounds)
            for (int patch = 0; patch < maxLod * 4; patch++)
            {
                int id = patch % 4;
                float scale = 1 << (patch >> 2);
                Vector2 rotation = id == 0 ? new Vector2(scale, 0f) : id == 1 ? new Vector2(0f, -scale) : id == 2 ? new Vector2(-scale, 0f) : new Vector2(0f, scale);
                Vector2 c = new Vector2(-0.25f, -0.75f);
                Vector2 center = c.x * rotation + c.y * new Vector2(-rotation.y, rotation.x);
                Vector2 extent = 0.75f * new Vector2(Mathf.Abs(rotation.x), Mathf.Abs(rotation.y)) + 0.25f * new Vector2(Mathf.Abs(rotation.y), Mathf.Abs(rotation.x));
                AddPatch(meshes[1], waterToWorld, rotation, gridSize, patchOffset, center, extent, s, finite, half, maxWaveHeight, maxWaveDisplacement, material, draws);
            }
            // the flat outer ring beyond the last level (infinite surfaces)
            if (!finite)
            {
                float outer = 1 << (maxLod - 1);
                var m = waterToWorld * Matrix4x4.TRS(new Vector3(patchOffset.x, 0f, patchOffset.y), Quaternion.identity, new Vector3(gridSize * outer, 1f, gridSize * outer));
                draws.Add(new Draw { mesh = meshes[2], matrix = m, material = material, pass = 0, properties = s.properties });
            }
        }

        static void AddPatch(Mesh mesh, Matrix4x4 waterToWorld, Vector2 rotation, float gridSize, Vector2 patchOffset, Vector2 center, Vector2 extent,
            PurrWaterSurface s, bool finite, Vector2 half, float maxWaveHeight, float maxWaveDisplacement, Material material, List<Draw> draws)
        {
            Vector2 c = center * gridSize + patchOffset;
            Vector2 e = extent * gridSize + new Vector2(maxWaveDisplacement, maxWaveDisplacement);
            if (finite)
            {
                // the part of the patch over the quad (its vertices outside collapse onto the border)
                Vector2 min = Vector2.Max(c - e, -half - Vector2.one), max = Vector2.Min(c + e, half + Vector2.one);
                if (min.x > max.x || min.y > max.y)
                    return;
                c = (min + max) * 0.5f;
                e = (max - min) * 0.5f;
            }
            // world bounds of the patch (water space -> world: rotation about y)
            Vector3 cw = waterToWorld.MultiplyPoint3x4(new Vector3(c.x, 0f, c.y));
            Vector3 ax = waterToWorld.MultiplyVector(new Vector3(e.x, 0f, 0f));
            Vector3 az = waterToWorld.MultiplyVector(new Vector3(0f, 0f, e.y));
            var bounds = new Bounds(cw, new Vector3(Mathf.Abs(ax.x) + Mathf.Abs(az.x), maxWaveHeight + 1f, Mathf.Abs(ax.z) + Mathf.Abs(az.z)) * 2f);
            if (!GeometryUtility.TestPlanesAABB(s_Planes, bounds))
                return;
            // mesh x -> (r.x, r.y), mesh z -> (-r.y, r.x), times the grid size, at the patches' offset
            var local = new Matrix4x4(
                new Vector4(rotation.x * gridSize, 0f, rotation.y * gridSize, 0f),
                new Vector4(0f, 1f, 0f, 0f),
                new Vector4(-rotation.y * gridSize, 0f, rotation.x * gridSize, 0f),
                new Vector4(patchOffset.x, 0f, patchOffset.y, 1f));
            draws.Add(new Draw { mesh = mesh, matrix = waterToWorld * local, material = material, pass = 0, properties = s.properties });
        }

        #endregion
    }
}

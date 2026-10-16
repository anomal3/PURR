using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Volumetric Clouds: what the clouds' passes share - the textures, HDRP's cloud model constants of the volume, the
    /// wind animation, the sun - and the clouds' shadow of the camera being rendered (<see cref="PurrCloudShadowPass"/>, read
    /// by PURR Sun Shadows' resolve).
    /// </summary>
    static class PurrClouds
    {
        internal static class Ids
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrCloudsDepth");
            public static readonly int Trace = Shader.PropertyToID("_PurrCloudsTrace");
            public static readonly int TraceDistance = Shader.PropertyToID("_PurrCloudsTraceDistance");
            public static readonly int History = Shader.PropertyToID("_PurrCloudsHistory");
            public static readonly int HistoryAux = Shader.PropertyToID("_PurrCloudsHistoryAux");
            public static readonly int Output = Shader.PropertyToID("_PurrCloudsOutput");
            public static readonly int OutputDistance = Shader.PropertyToID("_PurrCloudsOutputDistance");
            public static readonly int OutputAux = Shader.PropertyToID("_PurrCloudsOutputAux");
            public static readonly int Map = Shader.PropertyToID("_PurrCloudsMap");
            public static readonly int Lut = Shader.PropertyToID("_PurrCloudsLut");
            public static readonly int ShapeNoise = Shader.PropertyToID("_PurrCloudsShapeNoise");
            public static readonly int ErosionNoise = Shader.PropertyToID("_PurrCloudsErosionNoise");
            public static readonly int Size = Shader.PropertyToID("_PurrCloudsSize");
            public static readonly int Proj = Shader.PropertyToID("_PurrCloudsProj");
            public static readonly int Z = Shader.PropertyToID("_PurrCloudsZ");
            public static readonly int Camera = Shader.PropertyToID("_PurrCloudsCamera");
            public static readonly int ViewToWorld = Shader.PropertyToID("_PurrCloudsViewToWorld");
            public static readonly int Reproject = Shader.PropertyToID("_PurrCloudsReproject");
            public static readonly int Tiling = Shader.PropertyToID("_PurrCloudsTiling");
            public static readonly int ScatteringTint = Shader.PropertyToID("_PurrCloudsScatteringTint");
            public static readonly int SunDirection = Shader.PropertyToID("_PurrCloudsSunDirection");
            public static readonly int SunColor = Shader.PropertyToID("_PurrCloudsSunColor");
            public static readonly int Result = Shader.PropertyToID("_PurrCloudsResult");
            public static readonly int ResultAux = Shader.PropertyToID("_PurrCloudsResultAux");
            public static readonly int CompositeSize = Shader.PropertyToID("_PurrCloudsCompositeSize");
            public static readonly int CompositeProj = Shader.PropertyToID("_PurrCloudsCompositeProj");
            public static readonly int CompositeBlend = Shader.PropertyToID("_PurrCloudsCompositeBlend");
            public static readonly int Background = Shader.PropertyToID("_PurrCloudsBackground");
            public static readonly int ShadowRW = Shader.PropertyToID("_PurrCloudsShadowRW");
            public static readonly int ShadowIn = Shader.PropertyToID("_PurrCloudsShadowIn");
            public static readonly int Shadow0 = Shader.PropertyToID("_PurrCloudsShadow0");
            public static readonly int Shadow1 = Shader.PropertyToID("_PurrCloudsShadow1");
            public static readonly int Shadow2 = Shader.PropertyToID("_PurrCloudsShadow2");
            // PURR Sun Shadows' resolve
            public static readonly int ShadowTexture = Shader.PropertyToID("_PurrCloudShadowTexture");
            public static readonly int ShadowOrigin = Shader.PropertyToID("_PurrCloudShadowOrigin");
            public static readonly int ShadowRight = Shader.PropertyToID("_PurrCloudShadowRight");
            public static readonly int ShadowUp = Shader.PropertyToID("_PurrCloudShadowUp");
            public static readonly int[] Params =
            {
                Shader.PropertyToID("_PurrClouds0"), Shader.PropertyToID("_PurrClouds1"), Shader.PropertyToID("_PurrClouds2"),
                Shader.PropertyToID("_PurrClouds3"), Shader.PropertyToID("_PurrClouds4"), Shader.PropertyToID("_PurrClouds5"),
                Shader.PropertyToID("_PurrClouds6"), Shader.PropertyToID("_PurrClouds7"), Shader.PropertyToID("_PurrClouds8"),
            };
        }

        // HDRP's planet (Visual Environment's default radius, km)
        internal const float k_PlanetRadius = 6378100f;
        const int k_LutSize = 64;
        internal const int k_SkyMip = 6; // UNITY_SPECCUBE_LOD_STEPS: PURR Sky's blurriest mip

        // HDRP's cloud animation: shared by every camera, advanced once per frame
        static Vector2 s_WindOffset;
        static float s_VerticalShapeOffset, s_VerticalErosionOffset, s_LastTime = -1f;
        static int s_AnimatedFrame = -1;

        static Texture3D s_ShapeNoise, s_Worley32, s_Perlin32;
        static Texture2D s_LutHdrp, s_Lut, s_WhiteMap;
        static readonly Color[] s_LutPixels = new Color[k_LutSize];

        internal static ComputeShader shader;
        internal static LocalKeyword mapKeyword, microKeyword;
        internal static int kTrace, kTemporal, kShadow, kShadowFilter, kSky;

        /// <summary>The clouds' shadow of the camera being set up (none: <see cref="ShadowState.active"/> false).</summary>
        internal struct ShadowState
        {
            public bool active;
            public RTHandle texture;
            public Vector4 origin, right, up;
        }
        internal static ShadowState currentShadow;

        internal static bool Load(ComputeShader cs)
        {
            if (cs == null)
                return false;
            if (shader != cs)
            {
                shader = cs;
                mapKeyword = new LocalKeyword(cs, "PURR_CLOUDS_MAP");
                microKeyword = new LocalKeyword(cs, "PURR_CLOUDS_MICRO_EROSION");
                kTrace = cs.FindKernel("Trace");
                kTemporal = cs.FindKernel("Temporal");
                kShadow = cs.FindKernel("Shadow");
                kShadowFilter = cs.FindKernel("ShadowFilter");
                kSky = cs.FindKernel("Sky");
            }
            if (s_ShapeNoise == null)
            {
                s_ShapeNoise = Resources.Load<Texture3D>("PurrClouds/WorleyNoise128RGBA");
                s_Worley32 = Resources.Load<Texture3D>("PurrClouds/WorleyNoise32RGB");
                s_Perlin32 = Resources.Load<Texture3D>("PurrClouds/PerlinNoise32RGB");
                s_LutHdrp = Resources.Load<Texture2D>("PurrClouds/CloudLutRainAO");
            }
            return s_ShapeNoise != null && s_Worley32 != null && s_Perlin32 != null;
        }

        internal static void Cleanup()
        {
            CoreUtils.Destroy(s_Lut);
            CoreUtils.Destroy(s_WhiteMap);
            s_Lut = null;
            s_WhiteMap = null;
            shader = null;
            currentShadow = default;
        }

        // HDRP's UpdateVolumetricClouds: the wind moves the clouds (km/h -> m/s), once per frame
        static void Animate(PurrVolumetricClouds s)
        {
            if (s_AnimatedFrame == Time.frameCount)
                return;
            s_AnimatedFrame = Time.frameCount;
            float time = Application.isPlaying ? Time.time : Time.realtimeSinceStartup;
            float dt = s_LastTime < 0f ? 0f : time - s_LastTime;
            s_LastTime = time;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPaused)
                dt = 0f;
#endif
            dt = Mathf.Min(dt, 1f) * -0.277778f;
            float theta = s.windOrientation.value * Mathf.Deg2Rad;
            s_WindOffset += dt * s.windSpeed.value * new Vector2(Mathf.Cos(theta), Mathf.Sin(theta));
            s_VerticalShapeOffset += dt * s.verticalShapeWindSpeed.value;
            s_VerticalErosionOffset += dt * s.verticalErosionWindSpeed.value;
        }

        // HDRP's PrepareCustomLutData: the curves as a 1 x 64 LUT (density, erosion, 1 - ambient occlusion)
        static Texture2D CurveLut(in PurrVolumetricClouds.Model m)
        {
            if (s_Lut == null)
            {
                s_Lut = new Texture2D(1, k_LutSize, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None)
                {
                    name = "PURR Clouds LUT", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
                };
                s_LutPixels[0].a = -1f; // forces the first upload
            }
            bool changed = false;
            for (int i = 0; i < k_LutSize; i++)
            {
                float t = i / (k_LutSize - 1f);
                var c = m.densityCurve == null || m.densityCurve.length == 0
                    ? Color.white
                    : new Color(
                        i == 0 || i == k_LutSize - 1 ? 0f : Mathf.Clamp01(m.densityCurve.Evaluate(t)),
                        m.erosionCurve != null && m.erosionCurve.length > 0 ? Mathf.Clamp01(m.erosionCurve.Evaluate(t)) : 1f,
                        m.aoCurve != null && m.aoCurve.length > 0 ? Mathf.Clamp01(1f - m.aoCurve.Evaluate(t)) : 1f, 1f);
                if (c != s_LutPixels[i])
                {
                    s_LutPixels[i] = c;
                    changed = true;
                }
            }
            if (changed)
            {
                s_Lut.SetPixels(s_LutPixels);
                s_Lut.Apply(false);
            }
            return s_Lut;
        }

        static Texture2D WhiteMap()
        {
            if (s_WhiteMap == null)
            {
                s_WhiteMap = new Texture2D(1, 1, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None) { name = "PURR Clouds Default Map", hideFlags = HideFlags.HideAndDontSave };
                s_WhiteMap.SetPixel(0, 0, new Color(0.9f, 0f, 0.25f, 1f));
                s_WhiteMap.Apply(false);
            }
            return s_WhiteMap;
        }

        // HDRP's ComputeNormalizationFactor
        static float NormalizationFactor(float earthRadius, float lowerCloudRadius)
        {
            const float k_EarthRadius = 6378100.0f;
            return Mathf.Sqrt((k_EarthRadius + lowerCloudRadius) * (k_EarthRadius + lowerCloudRadius) - k_EarthRadius * earthRadius);
        }

        static readonly Constants s_SkyConstants = new Constants();
        static readonly int s_SkySource = Shader.PropertyToID("_PurrCloudsSkySource");
        static readonly int s_SkyRW = Shader.PropertyToID("_PurrCloudsSkyRW");
        static readonly int s_SkyParams = Shader.PropertyToID("_PurrCloudsSkyParams");

        // the volume's clouds for PURR Sky (the default volume stack: the last camera's), or null
        static PurrVolumetricClouds SkySettings()
        {
            if (!PurrRenderFeatures.Current.volumetricClouds || !SystemInfo.supportsComputeShaders)
                return null;
            var s = VolumeManager.instance.stack?.GetComponent<PurrVolumetricClouds>();
            if (s == null || !s.IsActive())
                return null;
            if (shader == null && !Load(Resources.Load<ComputeShader>("PurrClouds")))
                return null;
            return s;
        }

        // the viewpoint of the sky's clouds: the main camera (else the origin)
        static Vector3 SkyViewpoint()
        {
            var cam = Camera.main;
            return cam != null ? cam.transform.position : Vector3.zero;
        }

        /// <summary>
        /// PURR Sky: what its clouds depend on, folded into the sky's hash - the volume's parameters, the wind's offset in
        /// steps of 200 m, the viewpoint in steps of 500 m (none: no clouds).
        /// </summary>
        internal static void AppendSkyHash(ref Hash128 hash)
        {
            var s = SkySettings();
            if (s == null)
                return;
            PurrGI.SunParameters(out var towardsSun, out _, true);
            Fill(s_SkyConstants, s, SkyViewpoint(), 0.1f, 1e6f, towardsSun, Vector3.zero, 0f);
            var p = s_SkyConstants.parameters;
            for (int i = 0; i < p.Length; i++)
                if (i != 5 && i != 7)
                    hash.Append(ref p[i]);
            hash.Append(Mathf.Floor(p[5].x / 200f));
            hash.Append(Mathf.Floor(p[5].y / 200f));
            hash.Append(Mathf.Floor(p[7].x / 200f));
            hash.Append(Mathf.Floor(p[7].y / 200f));
            var v = SkyViewpoint();
            hash.Append(Mathf.Floor(v.x / 500f));
            hash.Append(Mathf.Floor(v.y / 500f));
            hash.Append(Mathf.Floor(v.z / 500f));
            hash.Append(s_SkyConstants.lut != null ? s_SkyConstants.lut.GetInstanceID() : 0);
            hash.Append(s_SkyConstants.mapTexture != null ? s_SkyConstants.mapTexture.GetInstanceID() : 0);
            hash.Append(s.sunLightDimmer.value);
        }

        /// <summary>
        /// PURR Sky: the volume's clouds over the skybox's capture (mip 0, unexposed physical units: PURR's exposure is 1
        /// while the sky renders), through `scratch` (a 2D array of the faces) back into the capture. False: no clouds.
        /// </summary>
        internal static bool RenderIntoSky(CommandBuffer cmd, RenderTexture capture, RenderTexture scratch, int size)
        {
            var s = SkySettings();
            if (s == null)
                return false;
            PurrGI.SunParameters(out var towardsSun, out var radiance, true);
            var sunColor = new Vector3(radiance.x, radiance.y, radiance.z) * (Mathf.PI * s.sunLightDimmer.value);
            var c = s_SkyConstants;
            Fill(c, s, SkyViewpoint(), 0.1f, 1e6f, towardsSun, sunColor, 0f);
            var cs = shader;
            c.Set(cmd, cs);
            c.BindTextures(cmd, cs, kSky);
            cmd.SetComputeVectorParam(cs, s_SkyParams, new Vector4(size, 0f, 0f, 0f));
            cmd.SetComputeTextureParam(cs, kSky, s_SkySource, capture);
            cmd.SetComputeTextureParam(cs, kSky, s_SkyRW, scratch, 0);
            cmd.DispatchCompute(cs, kSky, (size + 7) / 8, (size + 7) / 8, 6);
            for (int face = 0; face < 6; ++face)
                cmd.CopyTexture(scratch, face, 0, capture, face, 0);
            return true;
        }

        /// <summary>The cloud model's constants and textures of a volume for a camera (HDRP's UpdateShaderVariablesClouds).</summary>
        internal sealed class Constants
        {
            public bool map, micro;
            public Texture mapTexture, lut, shapeNoise, erosionNoise;
            public Vector4 cameraPos, tiling, tint, sunDir, sunColor;
            public readonly Vector4[] parameters = new Vector4[9];

            public void Set(CommandBuffer cmd, ComputeShader cs)
            {
                cmd.SetKeyword(cs, mapKeyword, map);
                cmd.SetKeyword(cs, microKeyword, micro);
                cmd.SetComputeVectorParam(cs, Ids.Camera, cameraPos);
                cmd.SetComputeVectorParam(cs, Ids.Tiling, tiling);
                cmd.SetComputeVectorParam(cs, Ids.ScatteringTint, tint);
                cmd.SetComputeVectorParam(cs, Ids.SunDirection, sunDir);
                cmd.SetComputeVectorParam(cs, Ids.SunColor, sunColor);
                for (int i = 0; i < parameters.Length; i++)
                    cmd.SetComputeVectorParam(cs, Ids.Params[i], parameters[i]);
            }

            public void BindTextures(CommandBuffer cmd, ComputeShader cs, int kernel)
            {
                cmd.SetComputeTextureParam(cs, kernel, Ids.Map, mapTexture);
                cmd.SetComputeTextureParam(cs, kernel, Ids.Lut, lut);
                cmd.SetComputeTextureParam(cs, kernel, Ids.ShapeNoise, shapeNoise);
                cmd.SetComputeTextureParam(cs, kernel, Ids.ErosionNoise, erosionNoise);
            }
        }

        /// <summary>The sun: URP's main light in PURR's units (pre-exposed lux / pi, through PURR/Skybox Physical's atmosphere).</summary>
        internal static void Sun(UniversalLightData lightData, float dimmer, out Vector3 dir, out Vector3 color, out Matrix4x4 lightToWorld)
        {
            dir = Vector3.up;
            color = Vector3.zero;
            lightToWorld = Matrix4x4.identity;
            if (lightData.mainLightIndex < 0)
                return;
            var vl = lightData.visibleLights[lightData.mainLightIndex];
            lightToWorld = vl.localToWorldMatrix;
            dir = -(Vector3)lightToWorld.GetColumn(2);
            var t = PurrSky.SunTransmittance(dir);
            float scale = PurrExposureSystem.lightScale * Mathf.PI * dimmer;
            color = new Vector3(vl.finalColor.r * t.x, vl.finalColor.g * t.y, vl.finalColor.b * t.z) * scale;
        }

        internal static void Fill(Constants c, PurrVolumetricClouds s, Camera camera, Vector3 sunDir, Vector3 sunColor, float historyWeight) =>
            Fill(c, s, camera.transform.position, camera.nearClipPlane, camera.farClipPlane, sunDir, sunColor, historyWeight);

        internal static void Fill(Constants c, PurrVolumetricClouds s, Vector3 cameraPos, float near, float far, Vector3 sunDir, Vector3 sunColor, float historyWeight)
        {
            var model = s.GetModel();
            Animate(s);
            float lowest = k_PlanetRadius + model.bottom, highest = lowest + model.range;
            float fadeStart, fadeDistance;
            if (s.automaticFadeIn.value)
            {
                fadeStart = Mathf.Max(model.range * 0.2f, near);
                fadeDistance = model.range * 0.3f;
            }
            else
            {
                fadeStart = Mathf.Max(s.fadeInStart.value, near);
                fadeDistance = s.fadeInDistance.value;
            }
            bool manual = s.cloudControl.value == PurrCloudControl.Manual;
            float windTheta = s.windOrientation.value * Mathf.Deg2Rad;
            var tint = Color.white - s.scatteringTint.value * 0.75f;

            c.map = manual;
            c.micro = s.microErosion.value;
            c.mapTexture = manual && s.cloudMap.value != null ? s.cloudMap.value : WhiteMap();
            c.lut = manual ? (s.cloudLut.value != null ? s.cloudLut.value : s_LutHdrp) : CurveLut(model);
            c.shapeNoise = s_ShapeNoise;
            c.erosionNoise = s.erosionNoiseType.value == PurrCloudErosionNoise.Worley32 ? s_Worley32 : s_Perlin32;
            c.cameraPos = new Vector4(cameraPos.x, cameraPos.y, cameraPos.z, far);
            c.tiling = new Vector4(s.cloudTiling.value.x, s.cloudTiling.value.y, s.cloudOffset.value.x, s.cloudOffset.value.y);
            c.tint = new Vector4(tint.r, tint.g, tint.b, 0f);
            c.sunDir = sunDir;
            c.sunColor = sunColor;
            var p = c.parameters;
            p[0] = new Vector4(lowest, highest, k_PlanetRadius, model.range / 8f);
            p[1] = new Vector4(s.numPrimarySteps.value, s.numLightSteps.value, model.density * model.density * 2f, s.powderEffectIntensity.value);
            p[2] = new Vector4(model.shapeFactor, model.shapeScale, model.erosionFactor, model.erosionScale);
            p[3] = new Vector4(model.microFactor, model.microScale, s.erosionOcclusion.value, s.erosionNoiseType.value == PurrCloudErosionNoise.Perlin32 ? 0.75f : 1f);
            p[4] = new Vector4(1f - s.multiScattering.value * 0.95f, NormalizationFactor(k_PlanetRadius, (lowest + highest) * 0.5f - k_PlanetRadius), fadeStart, fadeDistance);
            p[5] = new Vector4(s_WindOffset.x, s_WindOffset.y, -Mathf.Cos(windTheta), -Mathf.Sin(windTheta));
            p[6] = new Vector4(s.cloudMapSpeedMultiplier.value, s.shapeSpeedMultiplier.value, s.erosionSpeedMultiplier.value, s.altitudeDistortion.value * 0.25f);
            p[7] = new Vector4(s_VerticalShapeOffset, s_VerticalErosionOffset, s.shapeOffset.value.x, s.shapeOffset.value.z);
            p[8] = new Vector4(s.shapeOffset.value.y, s.ambientLightProbeDimmer.value, historyWeight, k_SkyMip);
        }
    }

    /// <summary>
    /// PURR Volumetric Clouds: HDRP's volumetric clouds traced at a reduced resolution (PurrClouds.compute: Trace), accumulated
    /// over frames by reprojecting the mean cloud distance (Temporal), then composited behind the opaque objects before PURR
    /// Fog and the transparent objects (Hidden/PURR/CloudsComposite) - see <see cref="PurrVolumetricClouds"/>.
    /// </summary>
    sealed class PurrVolumetricCloudsPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Volumetric Clouds");
        static readonly ProfilingSampler s_CompositeSampler = new ProfilingSampler("PURR Volumetric Clouds Composite");

        // per camera: the accumulated clouds (ping-pong) and the previous frame's camera and sun
        sealed class History
        {
            public RTHandle colorA, colorB, auxA, auxB;
            public bool aIsCurrent, valid;
            public Matrix4x4 prevViewProj;
            public Vector3 prevSun;
            public int width, height, frame;

            public void Release()
            {
                colorA?.Release();
                colorB?.Release();
                auxA?.Release();
                auxB?.Release();
                colorA = colorB = auxA = auxB = null;
            }
        }

        static readonly Dictionary<Camera, History> s_Histories = new Dictionary<Camera, History>();
        static readonly List<Camera> s_Dead = new List<Camera>();

        Material m_Material;
        PurrVolumetricClouds m_Settings;
        Shader m_PerceptualKeywordShader;
        LocalKeyword m_PerceptualKeyword;

        public PurrVolumetricCloudsPass()
        {
            profilingSampler = s_Sampler;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        internal bool Setup(ComputeShader shader, Material material, PurrVolumetricClouds settings)
        {
            m_Material = material;
            m_Settings = settings;
            if (!PurrClouds.Load(shader))
                return false;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            return true;
        }

        internal static void Cleanup()
        {
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
            PurrCloudShadowPass.Cleanup();
            PurrClouds.Cleanup();
        }

        static void PruneHistories()
        {
            s_Dead.Clear();
            foreach (var kv in s_Histories)
                if (kv.Key == null)
                    s_Dead.Add(kv.Key);
            foreach (var c in s_Dead)
            {
                s_Histories[c].Release();
                s_Histories.Remove(c);
            }
        }

        static History HistoryFor(Camera camera, int width, int height)
        {
            if (!s_Histories.TryGetValue(camera, out var h))
                s_Histories[camera] = h = new History();
            if (h.colorA == null || h.width != width || h.height != height)
            {
                h.Release();
                h.colorA = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, filterMode: FilterMode.Bilinear, name: "PURR Clouds History A " + camera.name);
                h.colorB = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite: true, filterMode: FilterMode.Bilinear, name: "PURR Clouds History B " + camera.name);
                h.auxA = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R32G32_SFloat, enableRandomWrite: true, filterMode: FilterMode.Point, name: "PURR Clouds History Aux A " + camera.name);
                h.auxB = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R32G32_SFloat, enableRandomWrite: true, filterMode: FilterMode.Point, name: "PURR Clouds History Aux B " + camera.name);
                h.width = width;
                h.height = height;
                h.valid = false;
            }
            return h;
        }

        class PassData
        {
            public ComputeShader cs;
            public PurrClouds.Constants constants = new PurrClouds.Constants();
            public int kTrace, kTemporal, traceW, traceH;
            public TextureHandle depth, trace, traceDistance, historyPrev, historyCurr, auxPrev, auxCurr;
            public Vector4 size, proj, z;
            public Matrix4x4 viewToWorld, reproject;
        }

        class CompositeData
        {
            public Material material;
            public LocalKeyword perceptualKeyword;
            public bool perceptual;
            public TextureHandle result, aux, background;
            public Vector4 size, proj, blend;
        }

        class CopyData
        {
            public TextureHandle source;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var lightData = frameData.Get<UniversalLightData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            var cs = PurrClouds.shader;
            if (cs == null || m_Material == null || m_Settings == null || !depth.IsValid() || !resourceData.activeColorTexture.IsValid())
                return;
            var camera = cameraData.camera;
            var s = m_Settings;

            int ds = (int)s.resolution.value;
            int fullW = cameraData.cameraTargetDescriptor.width, fullH = cameraData.cameraTargetDescriptor.height;
            int traceW = (fullW + ds - 1) / ds, traceH = (fullH + ds - 1) / ds;
            PruneHistories();
            var history = HistoryFor(camera, traceW, traceH);

            PurrClouds.Sun(lightData, s.sunLightDimmer.value, out var sunDir, out var sunColor, out _);

            // HDRP: the history fades out while the sun turns (fully over 10 degrees)
            float sunAngle = history.valid ? Vector3.Angle(history.prevSun, sunDir) : 0f;
            float invalidation = Mathf.Lerp(1f, 0f, Mathf.Clamp01(sunAngle / 10f));
            float historyWeight = history.valid ? s.temporalAccumulationFactor.value * invalidation : 0f;

            var proj = camera.projectionMatrix; // unjittered, OpenGL convention (the textures' rows are bottom-up)
            var view = camera.worldToCameraMatrix;
            var cameraPos = camera.transform.position;
            var reproject = history.prevViewProj * Matrix4x4.Translate(cameraPos);
            history.prevViewProj = proj * view;
            history.prevSun = sunDir;
            history.valid = true;
            int frame = history.frame = (history.frame + 1) & 1023;

            float near = camera.nearClipPlane, far = camera.farClipPlane;
            Vector4 zParams = SystemInfo.usesReversedZBuffer
                ? new Vector4(-1f + far / near, 1f, (-1f + far / near) / far, 1f / far)
                : new Vector4(1f - far / near, far / near, (1f - far / near) / far, (far / near) / far);

            TextureHandle historyCurr, auxCurr;
            var size = new Vector4(traceW, traceH, fullW, fullH);
            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Volumetric Clouds", out var data, s_Sampler))
            {
                data.cs = cs;
                PurrClouds.Fill(data.constants, s, camera, sunDir, sunColor, historyWeight);
                data.kTrace = PurrClouds.kTrace;
                data.kTemporal = PurrClouds.kTemporal;
                data.traceW = traceW;
                data.traceH = traceH;
                data.size = size;
                data.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / Mathf.Abs(proj.m11), ds, frame);
                data.z = zParams;
                data.viewToWorld = camera.cameraToWorldMatrix;
                data.reproject = reproject;

                var desc = new TextureDesc(traceW, traceH) { format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, name = "PURR Clouds Trace" };
                data.trace = builder.CreateTransientTexture(desc);
                data.traceDistance = builder.CreateTransientTexture(new TextureDesc(traceW, traceH) { format = GraphicsFormat.R32_SFloat, enableRandomWrite = true, name = "PURR Clouds Trace Distance" });
                data.historyPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.colorA : history.colorB);
                data.historyCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.colorB : history.colorA);
                data.auxPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.auxA : history.auxB);
                data.auxCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.auxB : history.auxA);
                history.aIsCurrent = !history.aIsCurrent;
                data.depth = depth;
                historyCurr = data.historyCurr;
                auxCurr = data.auxCurr;

                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(data.historyPrev, AccessFlags.Read);
                builder.UseTexture(data.auxPrev, AccessFlags.Read);
                builder.UseTexture(data.historyCurr, AccessFlags.Write);
                builder.UseTexture(data.auxCurr, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.cs;
                    d.constants.Set(cmd, cs);
                    cmd.SetComputeVectorParam(cs, PurrClouds.Ids.Size, d.size);
                    cmd.SetComputeVectorParam(cs, PurrClouds.Ids.Proj, d.proj);
                    cmd.SetComputeVectorParam(cs, PurrClouds.Ids.Z, d.z);
                    cmd.SetComputeMatrixParam(cs, PurrClouds.Ids.ViewToWorld, d.viewToWorld);
                    cmd.SetComputeMatrixParam(cs, PurrClouds.Ids.Reproject, d.reproject);
                    int gx = (d.traceW + 7) / 8, gy = (d.traceH + 7) / 8;

                    d.constants.BindTextures(cmd, cs, d.kTrace);
                    cmd.SetComputeTextureParam(cs, d.kTrace, PurrClouds.Ids.Depth, (RTHandle)d.depth);
                    cmd.SetComputeTextureParam(cs, d.kTrace, PurrClouds.Ids.Output, (RTHandle)d.trace);
                    cmd.SetComputeTextureParam(cs, d.kTrace, PurrClouds.Ids.OutputDistance, (RTHandle)d.traceDistance);
                    cmd.DispatchCompute(cs, d.kTrace, gx, gy, 1);

                    cmd.SetComputeTextureParam(cs, d.kTemporal, PurrClouds.Ids.Trace, (RTHandle)d.trace);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, PurrClouds.Ids.TraceDistance, (RTHandle)d.traceDistance);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, PurrClouds.Ids.History, (RTHandle)d.historyPrev);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, PurrClouds.Ids.HistoryAux, (RTHandle)d.auxPrev);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, PurrClouds.Ids.Output, (RTHandle)d.historyCurr);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, PurrClouds.Ids.OutputAux, (RTHandle)d.auxCurr);
                    cmd.DispatchCompute(cs, d.kTemporal, gx, gy, 1);
                });
            }

            // HDRP's perceptual blending reads the background's luminance: a copy of the camera colour
            bool perceptual = s.perceptualBlending.value > 0f;
            TextureHandle background = TextureHandle.nullHandle;
            if (perceptual)
            {
                var colorDesc = renderGraph.GetTextureDesc(resourceData.activeColorTexture);
                colorDesc.name = "PURR Clouds Background";
                colorDesc.clearBuffer = false;
                colorDesc.msaaSamples = MSAASamples.None;
                colorDesc.bindTextureMS = false;
                colorDesc.depthBufferBits = DepthBits.None;
                background = renderGraph.CreateTexture(colorDesc);
                using (var copy = renderGraph.AddRasterRenderPass<CopyData>("PURR Volumetric Clouds Background", out var cd, s_CompositeSampler))
                {
                    cd.source = resourceData.activeColorTexture;
                    copy.UseTexture(cd.source, AccessFlags.Read);
                    copy.SetRenderAttachment(background, 0, AccessFlags.WriteAll);
                    copy.SetRenderFunc(static (CopyData d, RasterGraphContext ctx) =>
                        Blitter.BlitTexture(ctx.cmd, d.source, new Vector4(1f, 1f, 0f, 0f), 0f, false));
                }
            }

            // the composite reads this frame's accumulated clouds
            using (var cb = renderGraph.AddRasterRenderPass<CompositeData>("PURR Volumetric Clouds Composite", out var c, s_CompositeSampler))
            {
                c.material = m_Material;
                if (m_PerceptualKeywordShader != m_Material.shader)
                {
                    m_PerceptualKeywordShader = m_Material.shader;
                    m_PerceptualKeyword = new LocalKeyword(m_Material.shader, "PURR_CLOUDS_PERCEPTUAL");
                }
                c.perceptualKeyword = m_PerceptualKeyword;
                c.perceptual = perceptual;
                c.result = historyCurr;
                c.aux = auxCurr;
                c.background = background;
                c.size = size;
                c.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / Mathf.Abs(proj.m11), ds, far);
                c.blend = new Vector4(s.perceptualBlending.value, 0f, 0f, 0f);
                cb.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.ReadWrite);
                cb.UseTexture(depth, AccessFlags.Read);
                cb.UseTexture(c.result, AccessFlags.Read);
                cb.UseTexture(c.aux, AccessFlags.Read);
                if (perceptual)
                    cb.UseTexture(background, AccessFlags.Read);
                cb.AllowGlobalStateModification(true);
                cb.SetRenderFunc(static (CompositeData d, RasterGraphContext ctx) =>
                {
                    var m = d.material;
                    m.SetKeyword(d.perceptualKeyword, d.perceptual);
                    m.SetTexture(PurrClouds.Ids.Result, (RTHandle)d.result);
                    m.SetTexture(PurrClouds.Ids.ResultAux, (RTHandle)d.aux);
                    if (d.perceptual)
                        m.SetTexture(PurrClouds.Ids.Background, (RTHandle)d.background);
                    m.SetVector(PurrClouds.Ids.CompositeSize, d.size);
                    m.SetVector(PurrClouds.Ids.CompositeProj, d.proj);
                    m.SetVector(PurrClouds.Ids.CompositeBlend, d.blend);
                    Blitter.BlitTexture(ctx.cmd, new Vector4(1f, 1f, 0f, 0f), m, 0);
                });
            }
        }
    }

    /// <summary>
    /// PURR Volumetric Clouds' shadow (HDRP's volumetric clouds shadow): the clouds' transmittance towards the sun over a
    /// square around the camera, before the depth prepass; PURR Sun Shadows' resolve multiplies the screen-space shadow by it
    /// (<see cref="PurrClouds.currentShadow"/>).
    /// </summary>
    sealed class PurrCloudShadowPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Volumetric Clouds Shadow");

        sealed class Target
        {
            public RTHandle traced, filtered;
            public int resolution;

            public void Release()
            {
                traced?.Release();
                filtered?.Release();
                traced = filtered = null;
            }
        }

        static readonly Dictionary<Camera, Target> s_Targets = new Dictionary<Camera, Target>();
        static readonly List<Camera> s_Dead = new List<Camera>();

        PurrVolumetricClouds m_Settings;

        public PurrCloudShadowPass()
        {
            profilingSampler = s_Sampler;
            renderPassEvent = RenderPassEvent.BeforeRenderingPrePasses;
        }

        internal bool Setup(ComputeShader shader, PurrVolumetricClouds settings)
        {
            m_Settings = settings;
            return PurrClouds.Load(shader);
        }

        internal static void Cleanup()
        {
            foreach (var t in s_Targets.Values)
                t.Release();
            s_Targets.Clear();
        }

        static Target TargetFor(Camera camera, int resolution)
        {
            s_Dead.Clear();
            foreach (var kv in s_Targets)
                if (kv.Key == null)
                    s_Dead.Add(kv.Key);
            foreach (var c in s_Dead)
            {
                s_Targets[c].Release();
                s_Targets.Remove(c);
            }
            if (!s_Targets.TryGetValue(camera, out var t))
                s_Targets[camera] = t = new Target();
            if (t.traced == null || t.resolution != resolution)
            {
                t.Release();
                var format = SystemInfo.IsFormatSupported(GraphicsFormat.R16_SFloat, GraphicsFormatUsage.LoadStore) ? GraphicsFormat.R16_SFloat : GraphicsFormat.R32_SFloat;
                t.traced = RTHandles.Alloc(resolution, resolution, colorFormat: format, enableRandomWrite: true, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "PURR Cloud Shadow Trace " + camera.name);
                t.filtered = RTHandles.Alloc(resolution, resolution, colorFormat: format, enableRandomWrite: true, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "PURR Cloud Shadow " + camera.name);
                t.resolution = resolution;
            }
            return t;
        }

        class PassData
        {
            public ComputeShader cs;
            public PurrClouds.Constants constants = new PurrClouds.Constants();
            public TextureHandle traced, filtered;
            public Vector4 shadow0, shadow1, shadow2;
            public int kShadow, kFilter, resolution;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var lightData = frameData.Get<UniversalLightData>();
            var cs = PurrClouds.shader;
            var s = m_Settings;
            if (cs == null || s == null || lightData.mainLightIndex < 0)
                return;
            var camera = cameraData.camera;
            int resolution = (int)s.shadowResolution.value;
            var target = TargetFor(camera, resolution);

            PurrClouds.Sun(lightData, 1f, out var sunDir, out _, out var lightToWorld);
            Vector3 right = ((Vector3)lightToWorld.GetColumn(0)).normalized;
            Vector3 up = ((Vector3)lightToWorld.GetColumn(1)).normalized;
            var cameraPos = camera.transform.position;
            float distance = s.shadowDistance.value;

            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Volumetric Clouds Shadow", out var data, s_Sampler))
            {
                data.cs = cs;
                PurrClouds.Fill(data.constants, s, camera, sunDir, Vector3.zero, 0f);
                data.kShadow = PurrClouds.kShadow;
                data.kFilter = PurrClouds.kShadowFilter;
                data.resolution = resolution;
                data.shadow0 = new Vector4(cameraPos.x, cameraPos.y, cameraPos.z, distance);
                data.shadow1 = new Vector4(right.x, right.y, right.z, resolution);
                data.shadow2 = new Vector4(up.x, up.y, up.z, s.shadowOpacity.value);
                data.traced = renderGraph.ImportTexture(target.traced);
                data.filtered = renderGraph.ImportTexture(target.filtered);
                builder.UseTexture(data.traced, AccessFlags.ReadWrite);
                builder.UseTexture(data.filtered, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.cs;
                    d.constants.Set(cmd, cs);
                    cmd.SetComputeVectorParam(cs, PurrClouds.Ids.Shadow0, d.shadow0);
                    cmd.SetComputeVectorParam(cs, PurrClouds.Ids.Shadow1, d.shadow1);
                    cmd.SetComputeVectorParam(cs, PurrClouds.Ids.Shadow2, d.shadow2);
                    int g = (d.resolution + 7) / 8;
                    d.constants.BindTextures(cmd, cs, d.kShadow);
                    cmd.SetComputeTextureParam(cs, d.kShadow, PurrClouds.Ids.ShadowRW, (RTHandle)d.traced);
                    cmd.DispatchCompute(cs, d.kShadow, g, g, 1);
                    cmd.SetComputeTextureParam(cs, d.kFilter, PurrClouds.Ids.ShadowIn, (RTHandle)d.traced);
                    cmd.SetComputeTextureParam(cs, d.kFilter, PurrClouds.Ids.ShadowRW, (RTHandle)d.filtered);
                    cmd.DispatchCompute(cs, d.kFilter, g, g, 1);
                });
            }

            PurrClouds.currentShadow = new PurrClouds.ShadowState
            {
                active = true,
                texture = target.filtered,
                origin = new Vector4(cameraPos.x, cameraPos.y, cameraPos.z, 1f / distance),
                right = new Vector4(right.x, right.y, right.z, 1f),
                up = new Vector4(up.x, up.y, up.z, 0f),
            };
        }
    }
}

using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Volumetric Clouds: HDRP's volumetric clouds traced at a reduced resolution (PurrClouds.compute: Trace), accumulated
    /// over frames by reprojecting the mean cloud distance (Temporal), then composited behind the opaque objects before PURR
    /// Fog and the transparent objects (Hidden/PURR/CloudsComposite) - see <see cref="PurrVolumetricClouds"/>.
    /// </summary>
    sealed class PurrVolumetricCloudsPass : ScriptableRenderPass
    {
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Volumetric Clouds");

        static class Ids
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
            public static readonly int[] Params =
            {
                Shader.PropertyToID("_PurrClouds0"), Shader.PropertyToID("_PurrClouds1"), Shader.PropertyToID("_PurrClouds2"),
                Shader.PropertyToID("_PurrClouds3"), Shader.PropertyToID("_PurrClouds4"), Shader.PropertyToID("_PurrClouds5"),
                Shader.PropertyToID("_PurrClouds6"), Shader.PropertyToID("_PurrClouds7"), Shader.PropertyToID("_PurrClouds8"),
            };
        }

        // HDRP's planet (Visual Environment's default radius, km)
        const float k_PlanetRadius = 6378100f;
        const int k_LutSize = 64;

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

        // HDRP's cloud animation: shared by every camera, advanced once per frame
        static Vector2 s_WindOffset;
        static float s_VerticalShapeOffset, s_VerticalErosionOffset, s_LastTime = -1f;
        static int s_AnimatedFrame = -1;

        static Texture3D s_ShapeNoise, s_Worley32, s_Perlin32;
        static Texture2D s_LutHdrp, s_Lut, s_WhiteMap;
        static readonly Color[] s_LutPixels = new Color[k_LutSize];

        ComputeShader m_Shader;
        Material m_Material;
        LocalKeyword m_MapKeyword, m_MicroKeyword;
        int m_KTrace, m_KTemporal;
        PurrVolumetricClouds m_Settings;

        public PurrVolumetricCloudsPass()
        {
            profilingSampler = s_Sampler;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        internal bool Setup(ComputeShader shader, Material material, PurrVolumetricClouds settings)
        {
            if (m_Shader != shader)
            {
                m_Shader = shader;
                m_MapKeyword = new LocalKeyword(shader, "PURR_CLOUDS_MAP");
                m_MicroKeyword = new LocalKeyword(shader, "PURR_CLOUDS_MICRO_EROSION");
                m_KTrace = shader.FindKernel("Trace");
                m_KTemporal = shader.FindKernel("Temporal");
            }
            m_Material = material;
            m_Settings = settings;
            if (s_ShapeNoise == null)
            {
                s_ShapeNoise = Resources.Load<Texture3D>("PurrClouds/WorleyNoise128RGBA");
                s_Worley32 = Resources.Load<Texture3D>("PurrClouds/WorleyNoise32RGB");
                s_Perlin32 = Resources.Load<Texture3D>("PurrClouds/PerlinNoise32RGB");
                s_LutHdrp = Resources.Load<Texture2D>("PurrClouds/CloudLutRainAO");
            }
            if (s_ShapeNoise == null || s_Worley32 == null || s_Perlin32 == null)
                return false;
            ConfigureInput(ScriptableRenderPassInput.Depth);
            return true;
        }

        internal static void Cleanup()
        {
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
            CoreUtils.Destroy(s_Lut);
            CoreUtils.Destroy(s_WhiteMap);
            s_Lut = null;
            s_WhiteMap = null;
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
            dt *= -0.277778f;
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

        class PassData
        {
            public ComputeShader cs;
            public Material material;
            public LocalKeyword mapKeyword, microKeyword;
            public bool map, micro;
            public int kTrace, kTemporal, traceW, traceH;
            public TextureHandle depth, trace, traceDistance, historyPrev, historyCurr, auxPrev, auxCurr;
            public Texture mapTexture, lut, shapeNoise, erosionNoise;
            public Vector4 size, proj, z, cameraPos, tiling, tint, sunDir, sunColor, compositeProj;
            public Vector4[] parameters = new Vector4[9];
            public Matrix4x4 viewToWorld, reproject;
        }

        class CompositeData
        {
            public Material material;
            public TextureHandle result, aux;
            public Vector4 size, proj;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var lightData = frameData.Get<UniversalLightData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            if (m_Shader == null || m_Material == null || m_Settings == null || !depth.IsValid() || !resourceData.activeColorTexture.IsValid())
                return;
            var camera = cameraData.camera;
            var s = m_Settings;
            var model = s.GetModel();
            Animate(s);

            int ds = (int)s.resolution.value;
            int fullW = cameraData.cameraTargetDescriptor.width, fullH = cameraData.cameraTargetDescriptor.height;
            int traceW = (fullW + ds - 1) / ds, traceH = (fullH + ds - 1) / ds;
            PruneHistories();
            var history = HistoryFor(camera, traceW, traceH);

            // the sun: URP's main light in PURR's units (pre-exposed lux / pi, through PURR/Skybox Physical's atmosphere)
            Vector3 sunDir = Vector3.up;
            Vector3 sunColor = Vector3.zero;
            if (lightData.mainLightIndex >= 0)
            {
                var vl = lightData.visibleLights[lightData.mainLightIndex];
                sunDir = -(Vector3)vl.localToWorldMatrix.GetColumn(2);
                var t = PurrSky.SunTransmittance(sunDir);
                float scale = PurrExposureSystem.lightScale * Mathf.PI * s.sunLightDimmer.value;
                sunColor = new Vector3(vl.finalColor.r * t.x, vl.finalColor.g * t.y, vl.finalColor.b * t.z) * scale;
            }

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

            TextureHandle historyCurr, auxCurr;
            var size = new Vector4(traceW, traceH, fullW, fullH);
            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Volumetric Clouds", out var data, s_Sampler))
            {
                data.cs = m_Shader;
                data.material = m_Material;
                data.mapKeyword = m_MapKeyword;
                data.microKeyword = m_MicroKeyword;
                data.map = manual;
                data.micro = s.microErosion.value;
                data.kTrace = m_KTrace;
                data.kTemporal = m_KTemporal;
                data.traceW = traceW;
                data.traceH = traceH;
                data.mapTexture = manual && s.cloudMap.value != null ? s.cloudMap.value : WhiteMap();
                data.lut = manual ? (s.cloudLut.value != null ? s.cloudLut.value : s_LutHdrp) : CurveLut(model);
                data.shapeNoise = s_ShapeNoise;
                data.erosionNoise = s.erosionNoiseType.value == PurrCloudErosionNoise.Worley32 ? s_Worley32 : s_Perlin32;
                data.size = new Vector4(traceW, traceH, fullW, fullH);
                data.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / Mathf.Abs(proj.m11), ds, frame);
                data.z = zParams;
                data.cameraPos = new Vector4(cameraPos.x, cameraPos.y, cameraPos.z, far);
                data.viewToWorld = camera.cameraToWorldMatrix;
                data.reproject = reproject;
                data.tiling = new Vector4(s.cloudTiling.value.x, s.cloudTiling.value.y, s.cloudOffset.value.x, s.cloudOffset.value.y);
                data.tint = new Vector4(tint.r, tint.g, tint.b, 0f);
                data.sunDir = sunDir;
                data.sunColor = sunColor;
                var p = data.parameters;
                p[0] = new Vector4(lowest, highest, k_PlanetRadius, model.range / 8f);
                p[1] = new Vector4(s.numPrimarySteps.value, s.numLightSteps.value, model.density * model.density * 2f, s.powderEffectIntensity.value);
                p[2] = new Vector4(model.shapeFactor, model.shapeScale, model.erosionFactor, model.erosionScale);
                p[3] = new Vector4(model.microFactor, model.microScale, s.erosionOcclusion.value, s.erosionNoiseType.value == PurrCloudErosionNoise.Perlin32 ? 0.75f : 1f);
                p[4] = new Vector4(1f - s.multiScattering.value * 0.95f, NormalizationFactor(k_PlanetRadius, (lowest + highest) * 0.5f - k_PlanetRadius), fadeStart, fadeDistance);
                p[5] = new Vector4(s_WindOffset.x, s_WindOffset.y, -Mathf.Cos(windTheta), -Mathf.Sin(windTheta));
                p[6] = new Vector4(s.cloudMapSpeedMultiplier.value, s.shapeSpeedMultiplier.value, s.erosionSpeedMultiplier.value, s.altitudeDistortion.value * 0.25f);
                p[7] = new Vector4(s_VerticalShapeOffset, s_VerticalErosionOffset, s.shapeOffset.value.x, s.shapeOffset.value.z);
                p[8] = new Vector4(s.shapeOffset.value.y, s.ambientLightProbeDimmer.value, historyWeight, UNITY_SPECCUBE_LOD_STEPS);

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
                    cmd.SetKeyword(cs, d.mapKeyword, d.map);
                    cmd.SetKeyword(cs, d.microKeyword, d.micro);
                    cmd.SetComputeVectorParam(cs, Ids.Size, d.size);
                    cmd.SetComputeVectorParam(cs, Ids.Proj, d.proj);
                    cmd.SetComputeVectorParam(cs, Ids.Z, d.z);
                    cmd.SetComputeVectorParam(cs, Ids.Camera, d.cameraPos);
                    cmd.SetComputeMatrixParam(cs, Ids.ViewToWorld, d.viewToWorld);
                    cmd.SetComputeMatrixParam(cs, Ids.Reproject, d.reproject);
                    cmd.SetComputeVectorParam(cs, Ids.Tiling, d.tiling);
                    cmd.SetComputeVectorParam(cs, Ids.ScatteringTint, d.tint);
                    cmd.SetComputeVectorParam(cs, Ids.SunDirection, d.sunDir);
                    cmd.SetComputeVectorParam(cs, Ids.SunColor, d.sunColor);
                    for (int i = 0; i < d.parameters.Length; i++)
                        cmd.SetComputeVectorParam(cs, Ids.Params[i], d.parameters[i]);
                    int gx = (d.traceW + 7) / 8, gy = (d.traceH + 7) / 8;

                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Depth, (RTHandle)d.depth);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Map, d.mapTexture);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Lut, d.lut);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.ShapeNoise, d.shapeNoise);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.ErosionNoise, d.erosionNoise);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.Output, (RTHandle)d.trace);
                    cmd.SetComputeTextureParam(cs, d.kTrace, Ids.OutputDistance, (RTHandle)d.traceDistance);
                    cmd.DispatchCompute(cs, d.kTrace, gx, gy, 1);

                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.Trace, (RTHandle)d.trace);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.TraceDistance, (RTHandle)d.traceDistance);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.History, (RTHandle)d.historyPrev);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.HistoryAux, (RTHandle)d.auxPrev);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.Output, (RTHandle)d.historyCurr);
                    cmd.SetComputeTextureParam(cs, d.kTemporal, Ids.OutputAux, (RTHandle)d.auxCurr);
                    cmd.DispatchCompute(cs, d.kTemporal, gx, gy, 1);
                });
            }

            // the composite reads this frame's accumulated clouds
            using (var cb = renderGraph.AddRasterRenderPass<CompositeData>("PURR Volumetric Clouds Composite", out var c, s_Sampler))
            {
                c.material = m_Material;
                c.result = historyCurr;
                c.aux = auxCurr;
                c.size = size;
                c.proj = new Vector4(1f / Mathf.Abs(proj.m00), 1f / Mathf.Abs(proj.m11), ds, far);
                cb.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.ReadWrite);
                cb.UseTexture(depth, AccessFlags.Read);
                cb.UseTexture(c.result, AccessFlags.Read);
                cb.UseTexture(c.aux, AccessFlags.Read);
                cb.AllowGlobalStateModification(true);
                cb.SetRenderFunc(static (CompositeData d, RasterGraphContext ctx) =>
                {
                    d.material.SetTexture(Ids.Result, (RTHandle)d.result);
                    d.material.SetTexture(Ids.ResultAux, (RTHandle)d.aux);
                    d.material.SetVector(Ids.CompositeSize, d.size);
                    d.material.SetVector(Ids.CompositeProj, d.proj);
                    Blitter.BlitTexture(ctx.cmd, new Vector4(1f, 1f, 0f, 0f), d.material, 0);
                });
            }
        }

        const int UNITY_SPECCUBE_LOD_STEPS = 6;
    }
}

using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // PURR GI (P3): probe cascades around the main camera (PurrGIProbes.hlsl), updated every frame at the start of the
    // frame (RenderPipelineManager.beginContextRendering) with a ray budget - inline ray queries against PURR's ray tracing
    // scene (PurrGIRays.compute, one dispatch for every cascade); the light loop samples them (PurrGI.hlsl).
    public static partial class PurrGI
    {
        /// <summary>Settings of the probe cascades (runtime; the sample / tools set them).</summary>
        public sealed class ProbeSettings
        {
            public bool enabled;
            public int cascades = 3;
            public Vector3Int grid = new Vector3Int(32, 16, 32);
            public float spacing = 1.5f;       // cascade 0; each next cascade x cascadeScale
            public float cascadeScale = 4f;
            public int raysPerProbe = 64;
            public int probesPerFrame = 2048;  // over all cascades: half to cascade 0, the rest split evenly
            public float hysteresis = 0.97f;
            public float presentFade = 0.2f;   // the lighting's step per frame from the shown irradiance towards a probe's state (1: no fade)
            public bool localLights = true;    // point / spot lights light the probe rays' hits (PurrRtLights)
            public bool decorrelatedRays = true; // every probe turns its rays by its own random rotation (not one for the frame's probes)
            public bool interleavedOrder = false; // a frame's probes spread over the grid (PurrGIOrder) instead of a slab: no better with the presented fade, 0.15 ms (ray coherence)
            public float normalBias = 0.25f;   // x spacing
            public float viewBias = 0.1f;      // x spacing
            public float backfaceLimit = 0.25f;
            public bool multiBounce = true;
            public float skyIntensity = 1f;
            public float skyMip = 3f; // the sky cubemap's mip on escaping rays (< 0: the ambient probe only)
            public bool reflections = true; // the sky's reflection from the probes (occluded) instead of the sky cubemap
            public bool screenProbes = false; // PURR GI screen probes for the main camera (PurrGIScreenPass)
        }

        public static readonly ProbeSettings Probes = new ProbeSettings();

        /// <summary>CPU milliseconds of the last probe update (recording only).</summary>
        public static double LastUpdateMs { get; private set; }

        static RenderTexture s_Irradiance, s_Present, s_Distance, s_Rays;
        static int s_RayCount = 64;
        static readonly UnityEngine.Profiling.CustomSampler s_UpdateSampler = UnityEngine.Profiling.CustomSampler.Create("PURR.GI.Update", true);
        static ComputeShader s_RayShader;
        static ComputeShader s_BlendShader;
        static int s_KRays = -1, s_KBlendIrr = -1, s_KBlendDist, s_KReset, s_KPresent;
        static readonly int[] s_Ranges = new int[16];
        static readonly int[] s_PresentRanges = new int[16];

        // the presented irradiance fades towards the state of the probes updated in the last frames (PresentIrradiance)
        const int k_PresentFrames = 16;
        static readonly Vector3Int[] s_Scroll = new Vector3Int[4];
        static readonly int[] s_Cursor = new int[4];
        static bool[] s_Initialized = new bool[4];
        static int s_Frame;
        static bool s_Hooked;
        static readonly Vector4[] s_CascadeData = new Vector4[4];
        static readonly Vector4[] s_ScrollData = new Vector4[4];

        static class Ids
        {
            public static readonly int Params = Shader.PropertyToID("_PurrGIParams");
            public static readonly int Grid = Shader.PropertyToID("_PurrGIGrid");
            public static readonly int Cascade = Shader.PropertyToID("_PurrGICascade");
            public static readonly int Scroll = Shader.PropertyToID("_PurrGIScroll");
            public static readonly int Center = Shader.PropertyToID("_PurrGICenter");
            public static readonly int Irradiance = Shader.PropertyToID("_PurrGIIrradiance");
            public static readonly int Distance = Shader.PropertyToID("_PurrGIDistance");
            public static readonly int IrradianceRW = Shader.PropertyToID("_PurrGIIrradianceRW");
            public static readonly int PresentRW = Shader.PropertyToID("_PurrGIPresentRW");
            public static readonly int DistanceRW = Shader.PropertyToID("_PurrGIDistanceRW");
            public static readonly int Atlas = Shader.PropertyToID("_PurrGIAtlas");
            public static readonly int Rays = Shader.PropertyToID("_PurrGIRays");
            public static readonly int RaysRW = Shader.PropertyToID("_PurrGIRaysRW");
            public static readonly int Update = Shader.PropertyToID("_PurrGIUpdate");
            public static readonly int Ranges = Shader.PropertyToID("_PurrGIRanges");
            public static readonly int Rotation = Shader.PropertyToID("_PurrGIRotation");
            public static readonly int Decorrelated = Shader.PropertyToID("_PurrGIDecorrelated");
            public static readonly int Blend = Shader.PropertyToID("_PurrGIBlend");
            public static readonly int OldScroll = Shader.PropertyToID("_PurrGIOldScroll");
            public static readonly int SunDir = Shader.PropertyToID("_PurrGISunDir");
            public static readonly int SunRadiance = Shader.PropertyToID("_PurrGISunRadiance");
            public static readonly int Sky = Shader.PropertyToID("_PurrGIAmbientProbe");
            public static readonly int SkyCube = Shader.PropertyToID("_PurrGISkyCube");
            public static readonly int SkyParams = Shader.PropertyToID("_PurrGISkyParams");
            public static readonly int SkyHdr = Shader.PropertyToID("_PurrGISkyHDR");
            public static readonly int Reflect = Shader.PropertyToID("_PurrGIReflect");
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        {
            if (s_Hooked)
                return;
            s_Hooked = true;
            PurrRtScene.EnsureHooked(); // the scene's rebuild runs before the probe update of a frame
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            SetLookupOff();
        }

        static Texture2DArray s_Black;

        // the lookup off, and textures bound: every shader of the light loop declares them, and Unity skips a compute
        // dispatch whose texture is not set ("Property (_PurrGIIrradiance) is not set" - HDRP's deferred lighting did not
        // run at all in a fresh editor session until PURR GI had run once)
        /// <summary>The probes were updated for this frame and the lighting looks them up (the screen probes need them).</summary>
        public static bool LookupActive { get; private set; }

        /// <summary>Runtime switch of the half-resolution lookup in addition to the render feature GI Half Resolution (tests, A/B).</summary>
        public static bool halfResolutionEnabled = true;

        /// <summary>Diagnostics: half-resolution resolves dispatched since the start.</summary>
        public static int HalfResolutionDispatches { get; internal set; }

        static void SetLookupOff()
        {
            LookupActive = false;
            Shader.SetGlobalVector(Ids.Params, Vector4.zero);
            Shader.SetGlobalVector(Ids.Reflect, Vector4.zero);
            if (s_Black == null)
            {
                s_Black = new Texture2DArray(1, 1, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None)
                {
                    name = "PURR GI off", hideFlags = HideFlags.HideAndDontSave,
                };
                s_Black.SetPixels(new[] { Color.clear }, 0);
                s_Black.Apply(false, true);
            }
            if (s_Irradiance == null)
            {
                Shader.SetGlobalTexture(Ids.Irradiance, s_Black);
                Shader.SetGlobalTexture(Ids.Distance, s_Black);
            }
        }

        static void OnBeginContextRendering(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
        {
            var camera = Camera.main;
            // the main camera's volume settings (last frame's stack) switch it on unless a tool forces Probes.enabled
            var volume = camera != null ? VolumeFor(camera) : null;
            bool fromVolume = volume != null && volume.enable.value;
            if (camera == null || !(Probes.enabled || fromVolume) || !Supported)
            {
                SetLookupOff();
                return;
            }
            if (fromVolume && !Probes.enabled)
            {
                Probes.spacing = volume.probeSpacing.value;
                Probes.cascades = volume.cascades.value;
                Probes.cascadeScale = volume.cascadeScale.value;
                Probes.raysPerProbe = volume.raysPerProbe.value;
                Probes.probesPerFrame = volume.probesPerFrame.value;
                Probes.hysteresis = volume.hysteresis.value;
                Probes.skyIntensity = volume.skyIntensity.value;
                Probes.localLights = volume.localLights.value;
                Probes.decorrelatedRays = volume.decorrelatedRays.value;
                Probes.screenProbes = volume.screenProbes.value;
                Probes.reflections = volume.probeReflections.value;
            }
            var cmd = CommandBufferPool.Get("PURR GI");
            try
            {
                cmd.BeginSample(s_UpdateSampler);
                bool recorded = UpdateProbes(cmd, camera);
                cmd.EndSample(s_UpdateSampler);
                if (recorded)
                    context.ExecuteCommandBuffer(cmd);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                Probes.enabled = false; // an exception every frame would leave half-recorded work behind
                SetLookupOff();
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }

        static bool EnsureProbeResources()
        {
            var s = Probes;
            int cascades = Mathf.Clamp(s.cascades, 1, 4);
            int irrW = s.grid.x * s.grid.y * 8, irrH = s.grid.z * 8;
            int distW = s.grid.x * s.grid.y * 16, distH = s.grid.z * 16;
            if (s_Irradiance != null && (s_Irradiance.width != irrW || s_Irradiance.height != irrH || s_Irradiance.volumeDepth != cascades))
                ReleaseProbes();
            if (s_RayShader == null)
            {
                s_RayShader = Resources.Load<ComputeShader>("PurrGI/PurrGIRays");
                if (s_RayShader != null)
                    s_KRays = s_RayShader.FindKernel("ProbeRays");
            }
            if (s_BlendShader == null)
            {
                s_BlendShader = Resources.Load<ComputeShader>("PurrGI/PurrGIProbes");
                if (s_BlendShader != null)
                {
                    s_KBlendIrr = s_BlendShader.FindKernel("BlendIrradiance");
                    s_KBlendDist = s_BlendShader.FindKernel("BlendDistance");
                    s_KReset = s_BlendShader.FindKernel("ResetMoved");
                    s_KPresent = s_BlendShader.FindKernel("PresentIrradiance");
                }
            }
            if (s_RayShader == null || s_BlendShader == null)
                return false;
            if (s_Irradiance == null)
            {
                s_Irradiance = NewArray(irrW, irrH, cascades, GraphicsFormat.R16G16B16A16_SFloat, "PURR GI irradiance");
                s_Present = NewArray(irrW, irrH, cascades, GraphicsFormat.R16G16B16A16_SFloat, "PURR GI irradiance (presented)");
                s_Distance = NewArray(distW, distH, cascades, GraphicsFormat.R16G16_SFloat, "PURR GI distance");
                for (int c = 0; c < 4; ++c)
                    s_Initialized[c] = false;
            }
            int rays = Mathf.Clamp(s.raysPerProbe, 16, 256), probes = Mathf.Max(64, s.probesPerFrame);
            // the rays' texture is as wide as the most rays per probe (256): a volume blending two ray counts (a room's volume
            // over the street's) re-created it every frame of the blend otherwise
            s_RayCount = rays;
            if (s_Rays == null || s_Rays.width < 256 || s_Rays.height < probes)
            {
                if (s_Rays != null)
                {
                    s_Rays.Release();
                    CoreUtils.Destroy(s_Rays);
                }
                s_Rays = new RenderTexture(256, probes, 0, GraphicsFormat.R32G32B32A32_SFloat) { enableRandomWrite = true, name = "PURR GI rays", hideFlags = HideFlags.HideAndDontSave };
                s_Rays.Create();
            }
            return true;
        }

        static RenderTexture NewArray(int w, int h, int slices, GraphicsFormat format, string name)
        {
            var rt = new RenderTexture(w, h, 0, format)
            {
                dimension = TextureDimension.Tex2DArray, volumeDepth = slices, enableRandomWrite = true,
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = name, hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

#if UNITY_EDITOR
        // a script reload loses the static references: the probe atlases (and the lights' buffer) would stay in video memory
        [UnityEditor.InitializeOnLoadMethod]
        static void HookReload()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += () =>
            {
                ReleaseProbes();
                if (s_Black != null)
                {
                    CoreUtils.Destroy(s_Black);
                    s_Black = null;
                }
                PurrRtLights.Release();
            };
        }
#endif

        static void ReleaseProbes()
        {
            foreach (var rt in new[] { s_Irradiance, s_Present, s_Distance, s_Rays })
                if (rt != null)
                {
                    rt.Release();
                    CoreUtils.Destroy(rt);
                }
            s_Irradiance = s_Present = s_Distance = s_Rays = null;
            s_AmbientBuffer?.Release();
            s_AmbientBuffer = null;
            SetLookupOff();
        }

        static bool UpdateProbes(CommandBuffer cmd, Camera camera)
        {
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var s = Probes;
            LookupActive = false;
            PurrRtScene.Request();
            if (!PurrRtScene.Ready || !EnsureProbeResources())
                return false;
            int cascades = Mathf.Clamp(s.cascades, 1, 4);
            // powers of two: the lookup wraps lattice coordinates with a mask (PurrGIProbes.hlsl PurrGIWrap)
            s.grid = new Vector3Int(Mathf.NextPowerOfTwo(Mathf.Max(4, s.grid.x)), Mathf.NextPowerOfTwo(Mathf.Max(4, s.grid.y)), Mathf.NextPowerOfTwo(Mathf.Max(4, s.grid.z)));
            var grid = s.grid;
            int perCascade = grid.x * grid.y * grid.z;
            int rays = s_RayCount;
            s_Frame++;

            // globals first (the ray shader samples the probes for multi-bounce)
            var cam = camera.transform.position;
            s_Center = new Vector4(cam.x, cam.y, cam.z, 0f);
            for (int c = 0; c < cascades; ++c)
            {
                float spacing = s.spacing * Mathf.Pow(s.cascadeScale, c);
                var first = new Vector3Int(Mathf.RoundToInt(cam.x / spacing) - grid.x / 2, Mathf.RoundToInt(cam.y / spacing) - grid.y / 2, Mathf.RoundToInt(cam.z / spacing) - grid.z / 2);
                var old = s_Scroll[c];
                s_Scroll[c] = first;
                s_CascadeData[c] = new Vector4(0f, 0f, 0f, spacing);
                s_ScrollData[c] = new Vector4(first.x, first.y, first.z, 0f);
                if (!s_Initialized[c] || old != first)
                {
                    SetGridGlobals(cmd, cascades, perCascade);
                    cmd.SetComputeIntParams(s_BlendShader, Ids.Update, c, 0, 0, rays);
                    cmd.SetComputeIntParams(s_BlendShader, Ids.OldScroll, old.x, old.y, old.z, s_Initialized[c] ? 0 : 1);
                    cmd.SetComputeTextureParam(s_BlendShader, s_KReset, Ids.IrradianceRW, s_Irradiance);
                    cmd.SetComputeTextureParam(s_BlendShader, s_KReset, Ids.PresentRW, s_Present);
                    cmd.SetComputeTextureParam(s_BlendShader, s_KReset, Ids.DistanceRW, s_Distance);
                    cmd.DispatchCompute(s_BlendShader, s_KReset, (perCascade + 63) / 64, 1, 1);
                    s_Initialized[c] = true;
                }
            }
            SetGridGlobals(cmd, cascades, perCascade);

            // sun and sky
            SunParameters(out var sunDir, out var sunRad);
            sunRad.w = s.multiBounce ? 1f : 0f;
            var rotation = Matrix4x4.Rotate(Random.rotationUniform);

            PurrRtScene.Bind(cmd, s_RayShader, s_KRays);
            PurrRtLights.Update(cmd, cam, s.localLights);
            PurrRtLights.Bind(cmd, s_RayShader, s_KRays);
            cmd.SetComputeTextureParam(s_RayShader, s_KRays, Ids.RaysRW, s_Rays);
            cmd.SetComputeTextureParam(s_RayShader, s_KRays, Ids.Irradiance, s_Irradiance);
            cmd.SetComputeTextureParam(s_RayShader, s_KRays, Ids.Distance, s_Distance);
            cmd.SetComputeMatrixParam(s_RayShader, Ids.Rotation, rotation);
            cmd.SetComputeVectorParam(s_RayShader, Ids.SunDir, sunDir);
            cmd.SetComputeVectorParam(s_RayShader, Ids.SunRadiance, sunRad);
            cmd.SetComputeVectorParam(s_RayShader, Ids.SkyParams, new Vector4(s.skyMip, s.skyIntensity, 0f, 0f));
            // the sky: the scene's ambient probe (7 packed SH float4, SampleSH9) and the sky's reflection cubemap (PURR
            // Sky's capture of the skybox, else the baked default reflection: convolved mips, physical units)
            cmd.SetBufferData(AmbientProbeBuffer(), PackAmbientProbe(RenderSettings.ambientProbe));
            cmd.SetComputeBufferParam(s_RayShader, s_KRays, Ids.Sky, s_AmbientBuffer);
            var skyCube = PurrSky.Texture != null ? PurrSky.Texture : CoreUtils.blackCubeTexture;
            cmd.SetComputeTextureParam(s_RayShader, s_KRays, Ids.SkyCube, skyCube);
            cmd.SetComputeVectorParam(s_RayShader, Ids.SkyHdr, PurrSky.Texture != null ? PurrSky.HDRDecodeValues : new Vector4(1f, 1f, 0f, 0f));
            s_HitSunDir = sunDir;
            s_HitSunRadiance = sunRad;
            s_HitSkyParams = new Vector4(s.skyMip, s.skyIntensity, 0f, 0f);
            s_HitSkyCube = skyCube;
            s_HitSkyHdr = PurrSky.Texture != null ? PurrSky.HDRDecodeValues : new Vector4(1f, 1f, 0f, 0f);
            cmd.SetComputeMatrixParam(s_BlendShader, Ids.Rotation, rotation);
            cmd.SetComputeVectorParam(s_BlendShader, Ids.Blend, new Vector4(Mathf.Clamp01(s.hysteresis), 1.5f, s.backfaceLimit, Mathf.Clamp(s.presentFade, 0.01f, 1f)));
            cmd.SetComputeTextureParam(s_BlendShader, s_KBlendIrr, Ids.Rays, s_Rays);
            cmd.SetComputeTextureParam(s_BlendShader, s_KBlendIrr, Ids.IrradianceRW, s_Irradiance);
            cmd.SetComputeTextureParam(s_BlendShader, s_KBlendDist, Ids.Rays, s_Rays);
            cmd.SetComputeTextureParam(s_BlendShader, s_KBlendDist, Ids.DistanceRW, s_Distance);
            cmd.SetComputeTextureParam(s_BlendShader, s_KBlendDist, Ids.IrradianceRW, s_Irradiance); // the running mean's count

            // the frame's probes: half of the budget to cascade 0, the rest split; every cascade's probes are rows of one
            // dispatch (PurrGIUpdate.hlsl)
            int budget = Mathf.Min(s_Rays.height, Mathf.Max(64, s.probesPerFrame));
            int rows = 0;
            for (int c = 0; c < 4; ++c)
            {
                s_Ranges[c * 4] = int.MaxValue / 2; // unused cascades: no row reaches them
                s_Ranges[c * 4 + 1] = s_Ranges[c * 4 + 2] = s_Ranges[c * 4 + 3] = 0;
            }
            for (int c = 0; c < cascades; ++c)
            {
                int count = cascades == 1 ? budget : c == 0 ? budget / 2 : budget / 2 / (cascades - 1);
                count = Mathf.Clamp(count, 1, perCascade);
                int start = s_Cursor[c];
                s_Cursor[c] = (start + count) % perCascade;
                s_Ranges[c * 4] = rows;
                s_Ranges[c * 4 + 1] = count;
                s_Ranges[c * 4 + 2] = start;
                s_Ranges[c * 4 + 3] = s.interleavedOrder ? 1 : 0;
                rows += count;
            }
            cmd.SetComputeIntParams(s_RayShader, Ids.Update, 0, 0, s_Frame, rays);
            cmd.SetComputeIntParam(s_RayShader, Ids.Decorrelated, s.decorrelatedRays ? 1 : 0);
            cmd.SetComputeIntParam(s_BlendShader, Ids.Decorrelated, s.decorrelatedRays ? 1 : 0);
            cmd.SetComputeIntParams(s_RayShader, Ids.Ranges, s_Ranges);
            cmd.DispatchCompute(s_RayShader, s_KRays, (rays + 63) / 64, rows, 1);
            cmd.SetComputeIntParams(s_BlendShader, Ids.Update, 0, 0, s_Frame, rays); // z: the frame (the rays' rotations)
            cmd.SetComputeIntParams(s_BlendShader, Ids.Ranges, s_Ranges);
            cmd.DispatchCompute(s_BlendShader, s_KBlendIrr, rows, 1, 1);
            cmd.DispatchCompute(s_BlendShader, s_KBlendDist, rows, 1, 1);

            // the presented irradiance of the probes updated in the last k_PresentFrames frames fades towards their state: an
            // update's step spreads over the frames until the probe's next update (the finest cascade's probes update once
            // every 16 frames with the default budget); presentFade 1: the lighting samples the state
            bool present = s.presentFade < 0.999f;
            int presentRows = 0;
            for (int c = 0; c < 4; ++c)
            {
                s_PresentRanges[c * 4] = int.MaxValue / 2;
                s_PresentRanges[c * 4 + 1] = s_PresentRanges[c * 4 + 2] = s_PresentRanges[c * 4 + 3] = 0;
            }
            for (int c = 0; c < cascades; ++c)
            {
                int window = Mathf.Min(perCascade, s_Ranges[c * 4 + 1] * k_PresentFrames);
                s_PresentRanges[c * 4] = presentRows;
                s_PresentRanges[c * 4 + 1] = window;
                s_PresentRanges[c * 4 + 2] = ((s_Cursor[c] - window) % perCascade + perCascade) % perCascade;
                s_PresentRanges[c * 4 + 3] = s.interleavedOrder ? 1 : 0;
                presentRows += window;
            }
            cmd.SetComputeIntParams(s_BlendShader, Ids.Update, 0, presentRows, 0, rays);
            cmd.SetComputeIntParams(s_BlendShader, Ids.Ranges, s_PresentRanges);
            cmd.SetComputeTextureParam(s_BlendShader, s_KPresent, Ids.IrradianceRW, s_Irradiance);
            cmd.SetComputeTextureParam(s_BlendShader, s_KPresent, Ids.PresentRW, s_Present);
            if (present)
                cmd.DispatchCompute(s_BlendShader, s_KPresent, Mathf.Min(presentRows, 32768), (presentRows + 32767) / 32768, 1);

            // the light loop's lookup
            cmd.SetGlobalTexture(Ids.Irradiance, present ? s_Present : s_Irradiance);
            cmd.SetGlobalTexture(Ids.Distance, s_Distance);
            cmd.SetGlobalVector(Ids.Params, new Vector4(1f, cascades, s.normalBias, s.viewBias));
            cmd.SetGlobalVector(Ids.Reflect, new Vector4(s.reflections ? 1f : 0f, 0f, 0f, 0f));
            s_LookupIrradiance = present ? s_Present : s_Irradiance;
            s_LookupParams = new Vector4(1f, cascades, s.normalBias, s.viewBias);
            s_LookupReflect = new Vector4(s.reflections ? 1f : 0f, 0f, 0f, 0f);
            LookupActive = true;
            LastUpdateMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return true;
        }

        static GraphicsBuffer s_AmbientBuffer;
        static readonly Vector4[] s_AmbientData = new Vector4[7];
        static VolumeStack s_Stack;

        static GraphicsBuffer AmbientProbeBuffer()
        {
            s_AmbientBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 7, 16) { name = "PURR GI ambient probe" };
            return s_AmbientBuffer;
        }

        // Unity's packing of an L2 probe for SampleSH9 (SHAr, SHAg, SHAb, SHBr, SHBg, SHBb, SHC)
        internal static Vector4[] PackAmbientProbe(SphericalHarmonicsL2 sh)
        {
            for (int c = 0; c < 3; ++c)
            {
                s_AmbientData[c] = new Vector4(sh[c, 3], sh[c, 1], sh[c, 2], sh[c, 0] - sh[c, 6]);
                s_AmbientData[3 + c] = new Vector4(sh[c, 4], sh[c, 5], sh[c, 6] * 3f, sh[c, 7]);
            }
            s_AmbientData[6] = new Vector4(sh[0, 8], sh[1, 8], sh[2, 8], 1f);
            return s_AmbientData;
        }

        // the main camera's PURR GI settings: a stack of its own, evaluated at the camera (URP updates the shared stack
        // per camera while it renders; the probes update before any camera)
        static PurrGlobalIllumination VolumeFor(Camera camera)
        {
            // a new stack when the pipeline was created again (VolumeManager's Deinitialize disposes every stack: its
            // parameters are gone and every Update threw, the camera rendered nothing)
            if (s_Stack == null || !s_Stack.isValid)
                s_Stack = VolumeManager.instance.CreateStack();
            LayerMask mask = camera.TryGetComponent<UniversalAdditionalCameraData>(out var data) ? data.volumeLayerMask : (LayerMask)1;
            VolumeManager.instance.Update(s_Stack, camera.transform, mask);
            return s_Stack.GetComponent<PurrGlobalIllumination>();
        }

        /// <summary>
        /// The sun (RenderSettings.sun, else the brightest directional light) for PURR's hit shading: direction towards it, and its illuminance x colour / PI in
        /// rgb - a Lambert surface of albedo a lit at N.L returns a x rgb x N.L (zero without an active sun).
        /// </summary>
        // atmosphere: the sun through the physical sky's atmosphere (PurrSky.SunTransmittance), as the scene's lighting sees it
        internal static void SunParameters(out Vector4 towardsSun, out Vector4 radiance, bool atmosphere = true)
        {
            towardsSun = Vector4.zero;
            radiance = Vector4.zero;
            var sun = RenderSettings.sun;
            if (sun == null || !sun.isActiveAndEnabled)
            {
                sun = null;
                foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))
                    if (l.type == LightType.Directional && l.isActiveAndEnabled && (sun == null || l.intensity > sun.intensity))
                        sun = l;
                if (sun == null)
                    return;
            }
            towardsSun = -sun.transform.forward;
            var color = sun.color.linear * (sun.useColorTemperature ? Mathf.CorrelatedColorTemperatureToRGB(sun.colorTemperature) : Color.white);
            float lux = sun.intensity;
            radiance = new Vector4(color.r * lux / Mathf.PI, color.g * lux / Mathf.PI, color.b * lux / Mathf.PI, 0f);
            if (atmosphere)
            {
                var t = PurrSky.SunTransmittance(towardsSun);
                radiance = new Vector4(radiance.x * t.x, radiance.y * t.y, radiance.z * t.z, 0f);
            }
        }

        // the camera position the cascade windows follow (the lookup's continuous cascade blend, PurrGI.hlsl)
        static Vector4 s_Center;

        static void SetGridGlobals(CommandBuffer cmd, int cascades, int perCascade)
        {
            cmd.SetGlobalVector(Ids.Center, s_Center);
            cmd.SetComputeVectorParam(s_BlendShader, Ids.Center, s_Center);
            cmd.SetComputeVectorParam(s_RayShader, Ids.Center, s_Center);
            var g = Probes.grid;
            cmd.SetGlobalVector(Ids.Params, new Vector4(0f, cascades, Probes.normalBias, Probes.viewBias)); // lookup off until the update ends
            cmd.SetGlobalVectorArray(Ids.Cascade, s_CascadeData);
            cmd.SetGlobalVectorArray(Ids.Scroll, s_ScrollData);
            cmd.SetGlobalVector(Ids.Grid, new Vector4(g.x, g.y, g.z, perCascade));
            cmd.SetGlobalVector(Ids.Atlas, new Vector4(1f / s_Irradiance.width, 1f / s_Irradiance.height, 1f / s_Distance.width, 1f / s_Distance.height));
            // int4 globals of the compute / ray shaders
            cmd.SetComputeVectorParam(s_BlendShader, Ids.Grid, new Vector4(g.x, g.y, g.z, perCascade));
            cmd.SetComputeVectorParam(s_RayShader, Ids.Grid, new Vector4(g.x, g.y, g.z, perCascade));
            cmd.SetComputeVectorArrayParam(s_BlendShader, Ids.Cascade, s_CascadeData);
            cmd.SetComputeVectorArrayParam(s_RayShader, Ids.Cascade, s_CascadeData);
            cmd.SetComputeVectorArrayParam(s_BlendShader, Ids.Scroll, s_ScrollData);
            cmd.SetComputeVectorArrayParam(s_RayShader, Ids.Scroll, s_ScrollData);
            cmd.SetComputeVectorParam(s_RayShader, Ids.Params, new Vector4(1f, cascades, Probes.normalBias, Probes.viewBias));
            cmd.SetComputeVectorParam(s_RayShader, Ids.Atlas, new Vector4(1f / s_Irradiance.width, 1f / s_Irradiance.height, 1f / s_Distance.width, 1f / s_Distance.height));
            s_LookupGrid = new Vector4(g.x, g.y, g.z, perCascade);
            s_LookupAtlas = new Vector4(1f / s_Irradiance.width, 1f / s_Irradiance.height, 1f / s_Distance.width, 1f / s_Distance.height);
        }

        // the lookup's state of this frame for other compute shaders (PurrGIIrradiance in a kernel: global vector arrays do
        // not reach compute shaders - the cascades would read zeros)
        static Texture s_LookupIrradiance;
        static Vector4 s_LookupParams, s_LookupGrid, s_LookupAtlas, s_LookupReflect;

        // this frame's hit shading inputs (sun, sky) for other ray shaders (BindHitShading)
        static Vector4 s_HitSunDir, s_HitSunRadiance, s_HitSkyParams, s_HitSkyHdr;
        static Texture s_HitSkyCube;

        /// <summary>
        /// Binds what PurrGIRayRadiance (PurrGIHitShading.hlsl) needs to a compute kernel - the ray tracing scene, the local
        /// lights, this frame's sun and sky and the probe lookup (multi-bounce); false while the lookup is off.
        /// </summary>
        internal static bool BindHitShading(CommandBuffer cmd, ComputeShader cs, int kernel)
        {
            if (!BindLookup(cmd, cs, kernel) || s_AmbientBuffer == null || s_HitSkyCube == null)
                return false;
            PurrRtScene.Bind(cmd, cs, kernel);
            PurrRtLights.Bind(cmd, cs, kernel);
            cmd.SetComputeVectorParam(cs, Ids.SunDir, s_HitSunDir);
            cmd.SetComputeVectorParam(cs, Ids.SunRadiance, s_HitSunRadiance);
            cmd.SetComputeVectorParam(cs, Ids.SkyParams, s_HitSkyParams);
            cmd.SetComputeVectorParam(cs, Ids.SkyHdr, s_HitSkyHdr);
            cmd.SetComputeBufferParam(cs, kernel, Ids.Sky, s_AmbientBuffer);
            cmd.SetComputeTextureParam(cs, kernel, Ids.SkyCube, s_HitSkyCube);
            return true;
        }

        /// <summary>Binds PURR GI's probe lookup (PurrGIIrradiance) to a compute kernel; false while the lookup is off.</summary>
        internal static bool BindLookup(CommandBuffer cmd, ComputeShader cs, int kernel)
        {
            if (!LookupActive || s_LookupIrradiance == null || s_Distance == null)
                return false;
            cmd.SetComputeVectorParam(cs, Ids.Params, s_LookupParams);
            cmd.SetComputeVectorParam(cs, Ids.Reflect, s_LookupReflect);
            cmd.SetComputeVectorParam(cs, Ids.Center, s_Center);
            cmd.SetComputeVectorParam(cs, Ids.Grid, s_LookupGrid);
            cmd.SetComputeVectorParam(cs, Ids.Atlas, s_LookupAtlas);
            cmd.SetComputeVectorArrayParam(cs, Ids.Cascade, s_CascadeData);
            cmd.SetComputeVectorArrayParam(cs, Ids.Scroll, s_ScrollData);
            cmd.SetComputeTextureParam(cs, kernel, Ids.Irradiance, s_LookupIrradiance);
            cmd.SetComputeTextureParam(cs, kernel, Ids.Distance, s_Distance);
            return true;
        }
    }
}

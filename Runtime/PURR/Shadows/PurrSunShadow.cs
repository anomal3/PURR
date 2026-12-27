using System;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Sun Shadows: the main light's shadow resolved per pixel into URP's screen-space shadow texture
    /// (_ScreenSpaceShadowmapTexture, keyword _MAIN_LIGHT_SHADOWS_SCREEN - the path URP's forward, Forward+, deferred and
    /// Deferred+ lighting already read), after the depth prepass (forward) or the GBuffer (deferred), before the opaque
    /// lighting: the provider's shadow (VGeo's cached sun clipmap) with URP's cascades (the provider's alone where it has
    /// pages, or the darker of both), times PURR Contact Shadows. Transparent objects keep URP's cascades (URP's rule for
    /// screen-space shadows). The HDRP fork does the same inside GetDirectionalShadowAttenuation (PhrrSunShadow).
    /// </summary>
    public static class PurrSunShadow
    {
        /// <summary>A sun shadow of its own (VGeo's clipmap) that PURR resolves with URP's cascades.</summary>
        public interface IProvider
        {
            /// <summary>
            /// Whether the provider will have a shadow for the camera's next frame (asked when URP sets up the camera's
            /// passes; its own pass may still decline).
            /// </summary>
            bool IsActive(Camera camera);

            /// <summary>
            /// Records the provider's work of the camera's frame right before PURR resolves the sun's shadow: `depth` is the
            /// camera's complete opaque depth texture. True: the provider's lookup globals are bound for the resolve
            /// (ShaderLibrary/PURR/PurrSunShadow.hlsl); false: URP's cascades alone this frame.
            /// </summary>
            bool RecordSunShadow(RenderGraph renderGraph, ContextContainer frameData, TextureHandle depth);
        }

        /// <summary>The registered provider (null: URP's cascades only).</summary>
        public static IProvider provider;

        /// <summary>
        /// Whether the provider's pass of the camera being rendered bound its lookup globals (set when PURR Sun Shadows'
        /// pass records; PURR Volumetric Fog's shadow reads the provider then).
        /// </summary>
        internal static bool providerBound;

        /// <summary>Debugging: when set, each resolve is copied into it (the screen-space shadow of the last camera).</summary>
        public static RenderTexture debugCopy;

        /// <summary>Debugging: 1 = the resolve writes the provider's hit mask (0.5: no page) and visibility x 0.4; 2 = the provider without its normal offset.</summary>
        public static int debugMode;

        internal static bool ProviderActive(Camera camera)
        {
            var p = provider;
            if (p == null || camera == null)
                return false;
            try
            {
                return p.IsActive(camera);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
        }
    }

    /// <summary>PURR: PURR's own render passes, enqueued for every camera after the renderer features' passes.</summary>
    internal static class PurrPasses
    {
        static PurrSunShadowPass s_SunShadowPass;
        static PurrSunShadowPostPass s_SunShadowPostPass;
        static Material s_SunShadowMaterial;
        static PurrHbaoPass s_HbaoPass;
        static ComputeShader s_HbaoShader;
        static PurrGlobalsPass s_GlobalsPass;
        static PurrReflectionsOpaquePass s_ReflectionsPass;
        static PurrReflectionsTransparentPass s_ReflectionsTransparentPass;
        static PurrReflectionsHistoryPass s_ReflectionsHistoryPass;
        static PurrFogPass s_FogPass;
        static PurrGIScreenPass s_GIScreenPass;
        static ComputeShader s_GIScreenProbeShader;
        static ComputeShader s_GIScreenShader;
        static Material s_FogMaterial;
        static PurrVolumetricCloudsPass s_CloudsPass;
        static PurrVolumetricFogPass s_VolumetricFogPass;
        static PurrRtShadowsPass s_RtShadowsPass;
        static PurrRtaoPass s_RtaoPass;
        static ComputeShader s_RtaoShader;
        static ComputeShader s_RtShadowsShader;
        static ComputeShader s_VolumetricFogShader;
        static PurrCloudShadowPass s_CloudShadowPass;
        static ComputeShader s_CloudsShader;
        static Material s_CloudsMaterial;
        static int s_PruneFrame;
        static PurrSubsurfaceScatteringPass s_SubsurfacePass;
        static PurrLightContactShadowsPass s_LightContactPass;
        static ComputeShader s_SubsurfaceShader;
        static Material s_SubsurfaceMaterial;
        static PurrWaterPass s_WaterPass;
        static PurrUnderwaterPass s_UnderwaterPass;
        static PurrWaterDropsPass s_WaterDropsPass;

        /// <summary>The context of the camera whose passes are being added (UniversalRenderPipeline.RenderSingleCamera).</summary>
        internal static ScriptableRenderContext renderContext;

        internal static void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!(renderer is UniversalRenderer universal))
                return;
            if (UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                return;
            AddGlobalsPass(universal, ref renderingData);
            bool cloudShadow = AddCloudShadowPass(universal, ref renderingData);
            bool rtShadow = AddRtShadowsPass(universal, ref renderingData);
            AddSunShadowPasses(universal, ref renderingData, cloudShadow || rtShadow);
            AddLightContactShadowsPass(universal, ref renderingData);
            AddHbaoPass(universal, ref renderingData);
            AddReflectionPasses(universal, ref renderingData);
            AddSubsurfacePass(universal, ref renderingData);
            AddCloudsPass(universal, ref renderingData);
            AddFogPass(universal, ref renderingData);
            AddWaterPasses(universal, ref renderingData);
            AddGIScreenPass(universal, ref renderingData);
            PurrDistortionPass.AddTo(universal, ref renderingData); // PURR Distortion
            PurrCustomPassSystem.AddRenderPasses(universal, ref renderingData); // PURR Custom Pass volumes' passes
        }

        // PURR GI at half resolution for the forward opaque lighting (deferred: the lighting keeps its per-pixel lookup), with
        // the main camera's screen probes when PURR GI's volume asks for them (they need the resolve)
        static void AddGIScreenPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            var type = renderingData.cameraData.cameraType;
            if (!(PurrRenderFeatures.Current.giHalfResolution || PurrGI.Probes.screenProbes) || !PurrGI.halfResolutionEnabled || !PurrGI.LookupActive || renderer.usesDeferredLighting ||
                !SystemInfo.supportsComputeShaders || (type != CameraType.Game && type != CameraType.SceneView))
                return;
            if (s_GIScreenShader == null)
            {
                s_GIScreenShader = Resources.Load<ComputeShader>("PurrGI/PurrGIScreen");
                if (s_GIScreenShader == null)
                    return;
            }
            if (PurrGI.Probes.screenProbes && s_GIScreenProbeShader == null && PurrRtScene.Supported)
                s_GIScreenProbeShader = Resources.Load<ComputeShader>("PurrGI/PurrGIScreenProbes");
            s_GIScreenPass ??= new PurrGIScreenPass();
            s_GIScreenPass.Setup(s_GIScreenShader, s_GIScreenProbeShader);
            renderer.EnqueuePass(s_GIScreenPass);
        }

        // PURR Contact Shadows of point and spot lights that opt in (forward / Forward+), before the opaque lighting
        static void AddLightContactShadowsPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            PurrLightContactShadowsPass.Disable();
            ref var cameraData = ref renderingData.cameraData;
            var camera = cameraData.camera;
            var type = cameraData.cameraType;
            if (!PurrRenderFeatures.Current.sunShadows || renderer.usesDeferredLighting || camera.orthographic || cameraData.xr.enabled ||
                cameraData.renderType != CameraRenderType.Base || (type != CameraType.Game && type != CameraType.SceneView) ||
                renderingData.lightData.additionalLightsCount == 0)
                return;
            var contact = VolumeManager.instance.stack?.GetComponent<PurrContactShadows>();
            if (contact == null || !contact.enable.value || contact.length.value <= 0f || contact.opacity.value <= 0f)
                return;
            if (s_SunShadowMaterial == null)
            {
                var shader = Resources.Load<Shader>("PurrSunShadows");
                if (shader == null || !shader.isSupported)
                    return;
                s_SunShadowMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            s_LightContactPass ??= new PurrLightContactShadowsPass();
            if (!s_LightContactPass.Setup(s_SunShadowMaterial, contact, cameraData.IsTemporalAAEnabled(), ref renderingData))
                return;
            s_LightContactPass.renderPassEvent = RenderPassEvent.AfterRenderingPrePasses + 1;
            s_LightContactPass.ConfigureInput(ScriptableRenderPassInput.Depth);
            renderer.EnqueuePass(s_LightContactPass);
        }

        // PURR Subsurface Scattering after the opaque objects, where a volume enables it (no MSAA, XR, orthographic cameras)
        static void AddSubsurfacePass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            var type = cameraData.cameraType;
            // every camera: the profiles for transmission (forward pass), with or without the screen-space scattering
            var settings = VolumeManager.instance.stack.GetComponent<PurrSubsurfaceScattering>();
            PurrSubsurfaceScatteringPass.SetGlobals(settings);
            if (!PurrRenderFeatures.Current.subsurfaceScattering || !SystemInfo.supportsComputeShaders || cameraData.xr.enabled ||
                cameraData.camera.orthographic || cameraData.cameraTargetDescriptor.msaaSamples > 1 ||
                (type != CameraType.Game && type != CameraType.SceneView))
                return;
            if (settings == null || !settings.IsActive())
                return;
            s_SubsurfaceShader ??= Resources.Load<ComputeShader>("PurrSubsurfaceScattering");
            if (s_SubsurfaceMaterial == null)
            {
                var shader = Resources.Load<Shader>("PurrSubsurfaceComposite");
                if (shader == null || !shader.isSupported)
                    return;
                s_SubsurfaceMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            s_SubsurfacePass ??= new PurrSubsurfaceScatteringPass();
            if (s_SubsurfacePass.Setup(s_SubsurfaceShader, s_SubsurfaceMaterial, settings))
                renderer.EnqueuePass(s_SubsurfacePass);
        }

        // PURR Ray-Traced Shadows before PURR Sun Shadows' resolve (same event in deferred, enqueued first); true: enqueued
        static bool AddRtShadowsPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            PurrRtShadowsPass.current = default; // this camera's own, set when its pass records
            ref var cameraData = ref renderingData.cameraData;
            var type = cameraData.cameraType;
            if (!PurrRenderFeatures.Current.sunShadows || !PurrRtScene.Supported || cameraData.xr.enabled || cameraData.renderType != CameraRenderType.Base ||
                (type != CameraType.Game && type != CameraType.SceneView) || !renderingData.shadowData.supportsMainLightShadows ||
                renderingData.lightData.mainLightIndex == -1)
                return false;
            var settings = VolumeManager.instance.stack.GetComponent<PurrRtShadows>();
            if (settings == null || !settings.IsActive())
                return false;
            s_RtShadowsShader ??= Resources.Load<ComputeShader>("PurrRtShadows");
            s_RtShadowsPass ??= new PurrRtShadowsPass();
            if (!s_RtShadowsPass.Setup(s_RtShadowsShader, settings))
                return false;
            s_RtShadowsPass.renderPassEvent = renderer.usesDeferredLighting ? RenderPassEvent.AfterRenderingGbuffer : RenderPassEvent.AfterRenderingPrePasses;
            renderer.EnqueuePass(s_RtShadowsPass);
            return true;
        }

        // PURR Volumetric Clouds' settings for the camera being set up, or null where they do not run
        static PurrVolumetricClouds CloudsSettings(ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            var type = cameraData.cameraType;
            if (!PurrRenderFeatures.Current.volumetricClouds || !SystemInfo.supportsComputeShaders || cameraData.xr.enabled ||
                cameraData.camera.orthographic || cameraData.renderType != CameraRenderType.Base ||
                (type != CameraType.Game && type != CameraType.SceneView))
                return null;
            var settings = VolumeManager.instance.stack.GetComponent<PurrVolumetricClouds>();
            if (settings == null || !settings.IsActive())
                return null;
            if (s_CloudsShader == null)
                s_CloudsShader = Resources.Load<ComputeShader>("PurrClouds");
            return s_CloudsShader != null ? settings : null;
        }

        // PURR Volumetric Clouds' shadow before the depth prepass, for PURR Sun Shadows' resolve; true: enqueued
        static bool AddCloudShadowPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            PurrClouds.currentShadow = default; // this camera's own, set when its pass records
            var settings = CloudsSettings(ref renderingData);
            if (settings == null || !settings.shadows.value || !PurrRenderFeatures.Current.sunShadows ||
                !renderingData.shadowData.supportsMainLightShadows || renderingData.lightData.mainLightIndex == -1)
                return false;
            s_CloudShadowPass ??= new PurrCloudShadowPass();
            if (!s_CloudShadowPass.Setup(s_CloudsShader, settings))
                return false;
            renderer.EnqueuePass(s_CloudShadowPass);
            return true;
        }

        // PURR Volumetric Clouds: HDRP's clouds behind the opaque objects, before PURR Fog (enqueued first, same event)
        static void AddCloudsPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            var settings = CloudsSettings(ref renderingData);
            if (settings == null)
                return;
            if (s_CloudsMaterial == null)
            {
                var shader = Resources.Load<Shader>("PurrCloudsComposite");
                if (shader == null || !shader.isSupported)
                    return;
                s_CloudsMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            s_CloudsPass ??= new PurrVolumetricCloudsPass();
            if (s_CloudsPass.Setup(s_CloudsShader, s_CloudsMaterial, settings))
                renderer.EnqueuePass(s_CloudsPass);
        }

        // PURR Fog: HDRP's fog over the opaque objects and the sky, where a volume enables it
        static void AddFogPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            if (!PurrRenderFeatures.Current.fog)
                return;
            var settings = VolumeManager.instance.stack.GetComponent<PurrFog>();
            if (settings == null || !settings.IsActive() || renderingData.cameraData.cameraType == CameraType.Preview)
                return;
            if (s_FogMaterial == null)
            {
                var shader = Resources.Load<Shader>("PurrFog");
                if (shader == null || !shader.isSupported)
                    return;
                s_FogMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            // PURR Volumetric Fog before the fog pass that reads it (same event, enqueued first)
            PurrVolumetricFogPass.current = default;
            ref var cameraData = ref renderingData.cameraData;
            if (settings.volumetricFog.value && SystemInfo.supportsComputeShaders && !cameraData.xr.enabled && !cameraData.camera.orthographic &&
                (cameraData.cameraType == CameraType.Game || cameraData.cameraType == CameraType.SceneView))
            {
                s_VolumetricFogShader ??= Resources.Load<ComputeShader>("PurrVolumetricFog");
                s_VolumetricFogPass ??= new PurrVolumetricFogPass();
                if (s_VolumetricFogPass.Setup(s_VolumetricFogShader, settings, ref renderingData))
                    renderer.EnqueuePass(s_VolumetricFogPass);
            }
            s_FogPass ??= new PurrFogPass();
            s_FogPass.Setup(s_FogMaterial, settings);
            renderer.EnqueuePass(s_FogPass);
        }

        // every camera: PURR Anti-Flicker's specular antialiasing for it, PURR Reflections off until its passes run
        static void AddGlobalsPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            s_GlobalsPass ??= new PurrGlobalsPass();
            s_GlobalsPass.Setup(PurrAntiFlicker.For(VolumeManager.instance.stack, cameraData.camera),
                VolumeManager.instance.stack?.GetComponent<PurrMicroShadowing>(),
                cameraData.cameraTargetDescriptor.width, cameraData.cameraTargetDescriptor.height);
            renderer.EnqueuePass(s_GlobalsPass);
        }

        static void AddReflectionPasses(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            if (s_PruneFrame != Time.frameCount)
            {
                s_PruneFrame = Time.frameCount;
                PurrReflectionsSystem.Prune();
            }
            var settings = PurrReflectionsSystem.SettingsFor(ref renderingData, renderer);
            if (settings == null)
                return;
            s_ReflectionsPass ??= new PurrReflectionsOpaquePass();
            s_ReflectionsTransparentPass ??= new PurrReflectionsTransparentPass();
            s_ReflectionsHistoryPass ??= new PurrReflectionsHistoryPass();
            s_ReflectionsPass.Setup(settings);
            s_ReflectionsTransparentPass.Setup(settings);
            renderer.EnqueuePass(s_ReflectionsPass);
            renderer.EnqueuePass(s_ReflectionsTransparentPass);
            renderer.EnqueuePass(s_ReflectionsHistoryPass);
        }

        // PURR HBAO's settings for the camera being set up (its volume stack), or null where it does not run
        static PurrHbao HbaoSettings(ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData.camera;
            if (!PurrRenderFeatures.Current.hbao || camera.cameraType == CameraType.Preview || renderingData.cameraData.renderType != CameraRenderType.Base)
                return null;
            // XR: the horizon search and its history take the camera's own matrices, not the eye's (URP's SSAO steps in)
            if (renderingData.cameraData.xr.enabled)
                return null;
            var hbao = VolumeManager.instance.stack?.GetComponent<PurrHbao>();
            return hbao != null && hbao.enable.value && hbao.intensity.value > 0f && !camera.orthographic ? hbao : null;
        }

        // PURR Ray-Traced Ambient Occlusion's settings for the camera being set up, or null where it does not run (it takes
        // PURR HBAO's and URP's SSAO's place)
        static PurrRtao RtaoSettings(ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            var type = cameraData.cameraType;
            if (!PurrRenderFeatures.Current.hbao || !PurrRtScene.Supported || cameraData.xr.enabled || cameraData.renderType != CameraRenderType.Base ||
                (type != CameraType.Game && type != CameraType.SceneView) || cameraData.camera.orthographic)
                return null;
            var rtao = VolumeManager.instance.stack?.GetComponent<PurrRtao>();
            return rtao != null && rtao.IsActive() ? rtao : null;
        }

        /// <summary>URP's SSAO feature steps aside for the cameras PURR HBAO or PURR RTAO run for (ScreenSpaceAmbientOcclusion.AddRenderPasses).</summary>
        internal static bool HbaoReplacesSsao(ref RenderingData renderingData) =>
            !UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData) &&
            (RtaoSettings(ref renderingData) != null || HbaoSettings(ref renderingData) != null);

        static void AddHbaoPass(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            var rtao = RtaoSettings(ref renderingData);
            if (rtao != null)
            {
                s_RtaoShader ??= Resources.Load<ComputeShader>("PurrRtShadows");
                s_RtaoPass ??= new PurrRtaoPass();
                if (s_RtaoPass.Setup(s_RtaoShader, rtao))
                {
                    s_RtaoPass.renderPassEvent = renderer.usesDeferredLighting
                        ? RenderPassEvent.AfterRenderingGbuffer + 1
                        : RenderPassEvent.AfterRenderingPrePasses + 2;
                    renderer.EnqueuePass(s_RtaoPass);
                    return;
                }
            }
            var settings = HbaoSettings(ref renderingData);
            if (settings == null || !SystemInfo.supportsComputeShaders)
                return;
            if (s_HbaoShader == null)
            {
                s_HbaoShader = Resources.Load<ComputeShader>("PurrHbao");
                if (s_HbaoShader == null)
                    return;
            }
            s_HbaoPass ??= new PurrHbaoPass();
            s_HbaoPass.Setup(s_HbaoShader, settings);
            s_HbaoPass.renderPassEvent = renderer.usesDeferredLighting
                ? RenderPassEvent.AfterRenderingGbuffer + 1
                : RenderPassEvent.AfterRenderingPrePasses + 2;
            renderer.EnqueuePass(s_HbaoPass);
        }

        static void AddSunShadowPasses(UniversalRenderer renderer, ref RenderingData renderingData, bool cloudShadow)
        {
            PurrSunShadow.providerBound = false; // this camera's own, set when its pass records
            ref var cameraData = ref renderingData.cameraData;
            var camera = cameraData.camera;
            if (!PurrRenderFeatures.Current.sunShadows || !renderingData.shadowData.supportsMainLightShadows || renderingData.lightData.mainLightIndex == -1)
                return;
            if (camera.cameraType == CameraType.Preview || camera.cameraType == CameraType.Reflection || cameraData.renderType != CameraRenderType.Base)
                return;

            // contact shadows where the volume enables them and the main light opts in (HDRP's per-light Contact Shadows)
            var contact = VolumeManager.instance.stack?.GetComponent<PurrContactShadows>();
            var mainLight = renderingData.lightData.visibleLights[renderingData.lightData.mainLightIndex].light;
            bool lightOptsIn = mainLight != null && mainLight.TryGetComponent<UniversalAdditionalLightData>(out var lightData) && lightData.purrContactShadows;
            bool contactOn = lightOptsIn && contact != null && contact.enable.value && contact.length.value > 0f && contact.opacity.value > 0f && !camera.orthographic;
            bool providerOn = PurrSunShadow.ProviderActive(camera);
            if (!contactOn && !providerOn && !cloudShadow)
                return; // nothing to add to URP's cascades: they stay as they are

            if (s_SunShadowMaterial == null)
            {
                var shader = Resources.Load<Shader>("PurrSunShadows");
                if (shader == null || !shader.isSupported)
                    return;
                s_SunShadowMaterial = CoreUtils.CreateEngineMaterial(shader);
            }
            s_SunShadowPass ??= new PurrSunShadowPass();
            s_SunShadowPostPass ??= new PurrSunShadowPostPass();

            s_SunShadowPass.Setup(s_SunShadowMaterial, contactOn ? contact : null, cameraData.IsTemporalAAEnabled());
            s_SunShadowPass.renderPassEvent = renderer.usesDeferredLighting
                ? RenderPassEvent.AfterRenderingGbuffer
                : RenderPassEvent.AfterRenderingPrePasses + 1; // after a depth priming copy, as URP's screen space shadows
            s_SunShadowPostPass.renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            renderer.EnqueuePass(s_SunShadowPass);
            renderer.EnqueuePass(s_SunShadowPostPass);
        }

        internal static void Cleanup()
        {
            CoreUtils.Destroy(s_SunShadowMaterial);
            s_SunShadowMaterial = null;
            s_SunShadowPass = null;
            s_SunShadowPostPass = null;
            s_HbaoPass = null;
            s_HbaoShader = null;
            PurrHbaoPass.Cleanup();
            s_GlobalsPass = null;
            s_ReflectionsPass = null;
            s_ReflectionsTransparentPass = null;
            s_ReflectionsHistoryPass = null;
            CoreUtils.Destroy(s_FogMaterial);
            s_FogMaterial = null;
            s_FogPass = null;
            CoreUtils.Destroy(s_CloudsMaterial);
            s_CloudsMaterial = null;
            s_CloudsPass = null;
            s_CloudShadowPass = null;
            s_VolumetricFogPass = null;
            s_RtShadowsPass = null;
            s_RtShadowsShader = null;
            PurrRtShadowsPass.Cleanup();
            s_RtaoPass = null;
            s_RtaoShader = null;
            PurrRtaoPass.Cleanup();
            s_VolumetricFogShader = null;
            PurrVolumetricFogPass.Cleanup();
            s_CloudsShader = null;
            PurrVolumetricCloudsPass.Cleanup();
            s_GIScreenPass = null;
            s_GIScreenShader = null;
            PurrReflectionsSystem.Cleanup();
            s_WaterPass = null;
            s_UnderwaterPass = null;
            s_WaterDropsPass = null;
            PurrWaterPass.Cleanup();
            PurrUnderwaterPass.Cleanup();
            PurrWaterDropsPass.Cleanup();
            PurrDistortionPass.Cleanup(); // PURR Distortion
            PurrCustomPassSystem.Cleanup(); // PURR Custom Pass
        }

        // PURR Water: the water surfaces after PURR Fog (same event, enqueued after it), the underwater view before
        // post-processing, the drops on the lens after it (Game and Scene view base cameras, not XR)
        static void AddWaterPasses(UniversalRenderer renderer, ref RenderingData renderingData)
        {
            ref var cameraData = ref renderingData.cameraData;
            var type = cameraData.cameraType;
            if ((type != CameraType.Game && type != CameraType.SceneView) || cameraData.renderType != CameraRenderType.Base || cameraData.xr.enabled)
                return;
            var camera = cameraData.camera;
            PurrWaterSurface underwater = null;
            if (PurrRenderFeatures.Current.water && PurrWaterSurface.surfaces.Count > 0)
            {
                s_WaterPass ??= new PurrWaterPass();
                if (s_WaterPass.Setup(ref renderingData))
                {
                    renderer.EnqueuePass(s_WaterPass);
                    underwater = s_WaterPass.underwaterSurface;
                }
            }
            s_UnderwaterPass ??= new PurrUnderwaterPass();
            if (s_UnderwaterPass.Setup(camera, underwater, out bool cameraUnderwater))
                renderer.EnqueuePass(s_UnderwaterPass);
            if (type != CameraType.Game)
                return;
            if (PurrUnderwaterPass.Surfaced(camera, cameraUnderwater))
                PurrWaterDropsPass.Splash(camera);
            s_WaterDropsPass ??= new PurrWaterDropsPass();
            if (s_WaterDropsPass.Setup(camera))
                renderer.EnqueuePass(s_WaterDropsPass);
        }
    }

    /// <summary>PURR Sun Shadows: the provider's pass, then the resolve into URP's screen-space shadow texture.</summary>
    sealed class PurrSunShadowPass : ScriptableRenderPass
    {
        static readonly int s_ShadowTextureId = Shader.PropertyToID("_ScreenSpaceShadowmapTexture");
        static readonly int s_ParamsId = Shader.PropertyToID("_PurrSunShadowParams");
        static readonly int s_Contact0Id = Shader.PropertyToID("_PurrContactShadowParams0");
        static readonly int s_Contact1Id = Shader.PropertyToID("_PurrContactShadowParams1");
        static readonly int s_Contact2Id = Shader.PropertyToID("_PurrContactShadowParams2");

        Material m_Material;
        LocalKeyword m_ProviderKeyword, m_ContactKeyword;
        PurrContactShadows m_Contact;
        bool m_Temporal;

        public PurrSunShadowPass()
        {
            profilingSampler = new ProfilingSampler("PURR Sun Shadows");
        }

        public void Setup(Material material, PurrContactShadows contact, bool temporal)
        {
            if (m_Material != material)
            {
                m_Material = material;
                m_ProviderKeyword = new LocalKeyword(material.shader, "PURR_SUN_PROVIDER");
                m_ContactKeyword = new LocalKeyword(material.shader, "PURR_CONTACT_SHADOWS");
            }
            m_Contact = contact;
            m_Temporal = temporal;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        class PassData
        {
            public Material material;
            public LocalKeyword providerKeyword, contactKeyword;
            public bool provider, contact;
            public TextureHandle target, depth;
            public Vector4 parameters, contact0, contact1, contact2;
            public PurrClouds.ShadowState cloudShadow;
            public PurrRtShadowsPass.Result rtShadow;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            if (m_Material == null || !depth.IsValid())
                return;

            // the provider's own pass first (VGeo: page requests from this depth, page raster, lookup globals)
            bool provider = false;
            var p = PurrSunShadow.provider;
            if (p != null)
            {
                try
                {
                    provider = p.RecordSunShadow(renderGraph, frameData, depth);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
            PurrSunShadow.providerBound = provider;

            var desc = cameraData.cameraTargetDescriptor;
            desc.depthStencilFormat = GraphicsFormat.None;
            desc.msaaSamples = 1;
            desc.graphicsFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Blend) ? GraphicsFormat.R8_UNorm : GraphicsFormat.B8G8R8A8_UNorm;
            TextureHandle target = UniversalRenderer.CreateRenderGraphTexture(renderGraph, desc, "_ScreenSpaceShadowmapTexture", true);

            // an unsafe pass as URP's screen space shadows: never merged into the GBuffer / deferred lighting native pass
            using (var builder = renderGraph.AddUnsafePass<PassData>(passName, out var data, profilingSampler))
            {
                data.material = m_Material;
                data.providerKeyword = m_ProviderKeyword;
                data.contactKeyword = m_ContactKeyword;
                data.provider = provider;
                data.contact = m_Contact != null;
                data.target = target;
                data.depth = depth;
                data.cloudShadow = PurrClouds.currentShadow; // PURR Volumetric Clouds' shadow of this camera (its pass recorded first)
                data.rtShadow = PurrRtShadowsPass.current;   // PURR Ray-Traced Shadows' (its pass recorded first)
                // frame index of the filters' noise: varies per frame for TAA to average
                data.parameters = new Vector4(m_Temporal ? Time.frameCount % 64 : 0, PurrSunShadow.debugMode, 0f, 0f);
                if (m_Contact != null)
                {
                    var c = m_Contact;
                    float fadeEnd = c.maxDistance.value;
                    float range = Mathf.Clamp(c.fadeDistance.value, 0f, fadeEnd);
                    float minDistance = Mathf.Min(c.minDistance.value, fadeEnd);
                    float fadeIn = Mathf.Clamp(c.fadeInDistance.value, 1e-6f, Mathf.Max(fadeEnd, 1e-6f));
                    data.contact0 = new Vector4(c.length.value, c.distanceScaleFactor.value, fadeEnd, 1f / Mathf.Max(range, 1e-6f));
                    data.contact1 = new Vector4(minDistance, fadeIn, c.rayBias.value * 0.01f, c.thicknessScale.value * 10f);
                    data.contact2 = new Vector4(c.sampleCount.value, c.opacity.value, 0f, 0f);
                }
                builder.UseTexture(target, AccessFlags.WriteAll);
                builder.UseTexture(depth, AccessFlags.Read);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(target, s_ShadowTextureId);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    cmd.SetKeyword(d.material, d.providerKeyword, d.provider);
                    cmd.SetKeyword(d.material, d.contactKeyword, d.contact);
                    cmd.SetGlobalVector(s_ParamsId, d.parameters);
                    PurrRtShadowsPass.Bind(cmd, d.rtShadow);
                    var cloud = d.cloudShadow;
                    cmd.SetGlobalVector(PurrClouds.Ids.ShadowRight, cloud.active ? cloud.right : Vector4.zero);
                    if (cloud.active)
                    {
                        cmd.SetGlobalTexture(PurrClouds.Ids.ShadowTexture, cloud.texture);
                        cmd.SetGlobalVector(PurrClouds.Ids.ShadowOrigin, cloud.origin);
                        cmd.SetGlobalVector(PurrClouds.Ids.ShadowUp, cloud.up);
                    }
                    if (d.contact)
                    {
                        cmd.SetGlobalVector(s_Contact0Id, d.contact0);
                        cmd.SetGlobalVector(s_Contact1Id, d.contact1);
                        cmd.SetGlobalVector(s_Contact2Id, d.contact2);
                    }
                    cmd.SetRenderTarget(d.target);
                    Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), d.material, 0);
                    if (PurrSunShadow.debugCopy != null)
                        cmd.Blit(d.target, PurrSunShadow.debugCopy);
                    // the opaque lighting reads the screen-space shadow (the post pass restores the cascades for transparents)
                    cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadows, false);
                    cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadowCascades, false);
                    cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadowScreen, true);
                });
            }
        }
    }

    /// <summary>PURR Sun Shadows: URP's cascades again for the transparent objects (as URP's ScreenSpaceShadowsPostPass).</summary>
    sealed class PurrSunShadowPostPass : ScriptableRenderPass
    {
        public PurrSunShadowPostPass()
        {
            profilingSampler = new ProfilingSampler("PURR Sun Shadows Keywords");
        }

        class PassData
        {
            public UniversalShadowData shadowData;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var passData, profilingSampler))
            {
                var resourceData = frameData.Get<UniversalResourceData>();
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);
                passData.shadowData = frameData.Get<UniversalShadowData>();
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext ctx) =>
                {
                    int cascades = data.shadowData.mainLightShadowCascadesCount;
                    bool shadows = data.shadowData.supportsMainLightShadows;
                    ctx.cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadowScreen, false);
                    ctx.cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadows, shadows && cascades == 1);
                    ctx.cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadowCascades, shadows && cascades > 1);
                });
            }
        }
    }
}

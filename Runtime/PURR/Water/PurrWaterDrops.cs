using System;
using System.Collections.Generic;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Water Drops: drops of water on the lens that refract the picture and run down, the glass between them misted
    /// (render feature PURR Water Drops). They appear by themselves when the camera comes out of a PURR Water Surface and
    /// dry up over <see cref="dryTime"/>; a volume's <see cref="intensity"/> or <see cref="scriptIntensity"/> keeps them
    /// (rain, spray, a waterfall).
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrWaterDrops.png")]
    [Serializable, VolumeComponentMenu("PURR/Water Drops")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class PurrWaterDrops : VolumeComponent
    {
        /// <summary>Drops kept on the lens (rain, spray): 0 none.</summary>
        [Tooltip("Drops kept on the lens (rain, spray). 0: only the drops of a camera coming out of the water.")]
        public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 1f);

        /// <summary>Size of the drops.</summary>
        [Tooltip("Size of the drops.")]
        public ClampedFloatParameter size = new ClampedFloatParameter(1f, 0.3f, 3f);

        /// <summary>How fast the drops run down.</summary>
        [Tooltip("How fast the drops run down.")]
        public ClampedFloatParameter speed = new ClampedFloatParameter(1f, 0f, 3f);

        /// <summary>Seconds the drops of a camera coming out of the water take to dry up.</summary>
        [Tooltip("Seconds the drops take to dry up after the camera comes out of the water (0: no drops then).")]
        public ClampedFloatParameter dryTime = new ClampedFloatParameter(4f, 0f, 30f);

        /// <summary>Scripts: drops on the lens (0..1), on top of the volumes' intensity.</summary>
        public static float scriptIntensity;

        /// <summary>Scripts: wets the lens of a camera now, as if it had just come out of the water (dries over Dry Time).</summary>
        public static void Splash(Camera camera) => PurrWaterDropsPass.Splash(camera);
    }

    /// <summary>PURR Water Drops: the drops on the lens after post-processing (PurrWaterDrops.shader).</summary>
    sealed class PurrWaterDropsPass : ScriptableRenderPass
    {
        static readonly int s_ParamsId = Shader.PropertyToID("_PurrDropsParams");
        static readonly Dictionary<int, float> s_WetUntil = new Dictionary<int, float>();
        static Material s_Material;

        Vector4 m_Params;

        public PurrWaterDropsPass()
        {
            profilingSampler = new ProfilingSampler("PURR Water Drops");
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
        }

        static float Now => Application.isPlaying ? Time.time : (float)Time.realtimeSinceStartupAsDouble;

        internal static void Splash(Camera camera)
        {
            if (camera == null)
                return;
            var settings = VolumeManager.instance.stack?.GetComponent<PurrWaterDrops>();
            float dry = settings != null ? settings.dryTime.value : 4f;
            s_WetUntil[camera.GetInstanceID()] = Now + dry;
        }

        internal bool Setup(Camera camera)
        {
            if (!PurrRenderFeatures.Current.waterDrops)
                return false;
            var settings = VolumeManager.instance.stack?.GetComponent<PurrWaterDrops>();
            float dry = settings != null ? settings.dryTime.value : 4f;
            float surfacing = 0f;
            if (dry > 0f && s_WetUntil.TryGetValue(camera.GetInstanceID(), out float until))
            {
                float left = until - Now;
                if (left > 0f)
                    surfacing = Mathf.Clamp01(left / dry);
                else
                    s_WetUntil.Remove(camera.GetInstanceID());
            }
            float strength = Mathf.Max(Mathf.Max(settings != null ? settings.intensity.value : 0f, Mathf.Clamp01(PurrWaterDrops.scriptIntensity)), Mathf.Sqrt(surfacing));
            if (strength <= 0.001f)
                return false;
            if (s_Material == null)
            {
                var shader = Resources.Load<Shader>("PurrWater/PurrWaterDrops");
                if (shader == null || !shader.isSupported)
                    return false;
                s_Material = CoreUtils.CreateEngineMaterial(shader);
            }
            m_Params = new Vector4(strength, settings != null ? settings.size.value : 1f, settings != null ? settings.speed.value : 1f, Now);
            return true;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            if (resourceData.isActiveTargetBackBuffer || s_Material == null)
                return;
            TextureHandle source = resourceData.activeColorTexture;
            var desc = renderGraph.GetTextureDesc(source);
            if (desc.msaaSamples != MSAASamples.None)
                return;
            desc.name = "_PurrWaterDropsColor";
            desc.clearBuffer = false;
            TextureHandle destination = renderGraph.CreateTexture(desc);
            s_Material.SetVector(s_ParamsId, m_Params);
            renderGraph.AddBlitPass(new UnityEngine.Rendering.RenderGraphModule.Util.RenderGraphUtils.BlitMaterialParameters(source, destination, s_Material, 0), passName);
            resourceData.cameraColor = destination;
        }

        internal static void Cleanup()
        {
            CoreUtils.Destroy(s_Material);
            s_Material = null;
        }
    }
}

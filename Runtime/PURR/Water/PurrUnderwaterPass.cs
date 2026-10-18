using System.Collections.Generic;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Underwater: the view from inside the camera's water body (the closest PURR Water Surface it may be under, or the
    /// scripts' flat sea of <see cref="PurrUnderwater.scriptWaterLevel"/>), per pixel, before post-processing
    /// (PurrUnderwater.shader). Also keeps whether each camera is under water, for PURR Water Drops when it comes out.
    /// </summary>
    sealed class PurrUnderwaterPass : ScriptableRenderPass
    {
        static readonly int s_SourceId = Shader.PropertyToID("_PurrUnderwaterSource");
        static readonly int s_ParamsId = Shader.PropertyToID("_PurrUnderwaterParams");
        static readonly int s_Params2Id = Shader.PropertyToID("_PurrUnderwaterParams2");
        static readonly int s_Params3Id = Shader.PropertyToID("_PurrUnderwaterParams3");

        static Material s_HighMaterial, s_MobileMaterial;
        static PurrWaterSurface s_ScriptSurface;
        static readonly Dictionary<int, bool> s_CameraUnderwater = new Dictionary<int, bool>();

        Material m_Material;
        MaterialPropertyBlock m_Properties;
        Vector4 m_Params, m_Params2, m_Params3;

        public PurrUnderwaterPass()
        {
            profilingSampler = new ProfilingSampler("PURR Underwater");
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
        }

        // the scripts' flat sea: an inactive (never drawn) surface with the Ocean preset and no waves
        static PurrWaterSurface ScriptSurface(float level)
        {
            if (s_ScriptSurface == null)
            {
                var go = new GameObject("PURR Underwater (script water level)") { hideFlags = HideFlags.HideAndDontSave };
                go.SetActive(false);
                s_ScriptSurface = go.AddComponent<PurrWaterSurface>();
                s_ScriptSurface.ApplyPreset(PurrWaterSurfaceType.Ocean);
                s_ScriptSurface.largeWindSpeed = 0f;
                s_ScriptSurface.ripples = false;
                s_ScriptSurface.quality = PurrWaterQuality.Mobile;
                s_ScriptSurface.absorptionDistance = 8f;
            }
            s_ScriptSurface.transform.position = new Vector3(0f, level, 0f);
            return s_ScriptSurface;
        }

        /// <summary>
        /// Whether the camera is under water now (the drops' trigger) and the pass's set-up; false: nothing to draw.
        /// </summary>
        internal bool Setup(Camera camera, PurrWaterSurface surface, out bool cameraUnderwater)
        {
            cameraUnderwater = false;
            float strength = 1f;
            bool script = false;
            if (surface == null && !float.IsNaN(PurrUnderwater.scriptWaterLevel))
            {
                surface = ScriptSurface(PurrUnderwater.scriptWaterLevel);
                strength = Mathf.Clamp01(PurrUnderwater.scriptStrength);
                script = true;
            }
            if (surface == null)
                return false;

            Vector3 position = camera.transform.position;
            cameraUnderwater = script ? position.y < PurrUnderwater.scriptWaterLevel : surface.IsUnderwater(position);
            if (!PurrRenderFeatures.Current.underwater)
                return false;
            // the near plane's corners all clearly above the water (its height there): no pixel starts under water
            if (!script && !cameraUnderwater && NearPlaneAbove(camera, surface))
                return false;
            var settings = VolumeManager.instance.stack?.GetComponent<PurrUnderwater>();
            float intensity = (settings != null ? settings.intensity.value : 1f) * strength;
            if (intensity <= 0f)
                return false;

            var quality = surface.effectiveQuality;
            if (!LoadMaterials())
                return false;
            m_Material = quality == PurrWaterQuality.High && s_HighMaterial != null ? s_HighMaterial : s_MobileMaterial;
            if (m_Material == s_HighMaterial && (surface.simulation == null || surface.simulation.displacement == null))
                return false;
            m_Properties ??= new MaterialPropertyBlock();
            m_Properties.Clear();
            PurrWaterSystem.SetProperties(surface, m_Material == s_HighMaterial ? PurrWaterQuality.High : PurrWaterQuality.Mobile, m_Properties, out _, out _);
            bool causticsTexture = m_Material == s_HighMaterial && surface.caustics && surface.simulation?.caustics != null;
            m_Params = new Vector4(intensity,
                settings != null ? settings.distortion.value : 0.35f,
                settings != null ? settings.lightShafts.value : 0.5f,
                settings != null ? settings.caustics.value : 1f);
            m_Params2 = new Vector4(settings != null ? settings.vignette.value : 0.35f,
                surface.absorptionDistanceMultiplier * (settings != null ? settings.visibility.value : 1f),
                causticsTexture ? 1f : 0f,
                surface.simulationTime);
            m_Params3 = new Vector4(Mathf.Pow(2f, settings != null ? settings.exposure.value : 1.5f), 0f, 0f, 0f);
            ConfigureInput(ScriptableRenderPassInput.Depth);
            return true;
        }

        static readonly Vector3[] s_Corners = new Vector3[4];

        static bool NearPlaneAbove(Camera camera, PurrWaterSurface surface)
        {
            camera.CalculateFrustumCorners(new Rect(0f, 0f, 1f, 1f), camera.nearClipPlane, Camera.MonoOrStereoscopicEye.Mono, s_Corners);
            var toWorld = camera.transform.localToWorldMatrix;
            for (int i = 0; i < 4; i++)
            {
                Vector3 corner = toWorld.MultiplyPoint3x4(s_Corners[i]);
                if (corner.y < surface.GetHeight(corner) + 0.3f)
                    return false;
            }
            return true;
        }

        static bool LoadMaterials()
        {
            if (s_MobileMaterial != null)
                return true;
            var shader = Resources.Load<Shader>("PurrWater/PurrUnderwater");
            if (shader == null || !shader.isSupported)
                return false;
            s_MobileMaterial = CoreUtils.CreateEngineMaterial(shader);
            s_MobileMaterial.EnableKeyword("PURR_WATER_MOBILE");
            if (PurrWaterSystem.HighSupported)
                s_HighMaterial = CoreUtils.CreateEngineMaterial(shader);
            return true;
        }

        /// <summary>Remembers whether a camera is under water; true when it just came out (the drops).</summary>
        internal static bool Surfaced(Camera camera, bool underwater)
        {
            int id = camera.GetInstanceID();
            s_CameraUnderwater.TryGetValue(id, out bool was);
            s_CameraUnderwater[id] = underwater;
            return was && !underwater;
        }

        class PassData
        {
            public TextureHandle source;
            public Material material;
            public MaterialPropertyBlock properties;
            public Vector4 params0, params1, params2;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            if (resourceData.isActiveTargetBackBuffer || cameraData.cameraTargetDescriptor.msaaSamples > 1 || m_Material == null || !resourceData.cameraDepthTexture.IsValid())
                return;
            TextureHandle source = resourceData.activeColorTexture;
            var desc = renderGraph.GetTextureDesc(source);
            desc.name = "_PurrUnderwaterColor";
            desc.clearBuffer = false;
            TextureHandle destination = renderGraph.CreateTexture(desc);

            using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var data, profilingSampler))
            {
                data.source = source;
                data.material = m_Material;
                data.properties = m_Properties;
                data.params0 = m_Params;
                data.params1 = m_Params2;
                data.params2 = m_Params3;
                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(resourceData.cameraDepthTexture, AccessFlags.Read);
                builder.SetRenderAttachment(destination, 0, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                {
                    ctx.cmd.SetGlobalTexture(s_SourceId, d.source);
                    ctx.cmd.SetGlobalVector(s_ParamsId, d.params0);
                    ctx.cmd.SetGlobalVector(s_Params2Id, d.params1);
                    ctx.cmd.SetGlobalVector(s_Params3Id, d.params2);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 0, MeshTopology.Triangles, 3, 1, d.properties);
                });
            }
            resourceData.cameraColor = destination;
        }

        internal static void Cleanup()
        {
            CoreUtils.Destroy(s_HighMaterial);
            CoreUtils.Destroy(s_MobileMaterial);
            s_HighMaterial = s_MobileMaterial = null;
            if (s_ScriptSurface != null)
                CoreUtils.Destroy(s_ScriptSurface.gameObject);
            s_ScriptSurface = null;
        }
    }
}

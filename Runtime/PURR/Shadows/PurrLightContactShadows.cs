using System;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Contact Shadows of point and spot lights (HDRP's DeferredContactShadow punctual loop): the lights that opt in
    /// (Contact Shadows (PURR) on their UniversalAdditionalLightData) get a ray towards them marched through the depth buffer
    /// per pixel, before the opaque lighting (Hidden/PURR/SunShadows pass 1: up to 24 lights in range, the occluded lights'
    /// bits and the largest fade); URP's additional light loop (RealtimeLights.hlsl PurrLightContactShadow) darkens each
    /// light by its bit. The parameters are PURR Contact Shadows' (volume). Forward and Forward+; deferred lighting and
    /// transparent surfaces keep the shadow maps.
    /// </summary>
    sealed class PurrLightContactShadowsPass : ScriptableRenderPass
    {
        internal const int k_MaxLights = 24;

        internal static class Ids
        {
            public static readonly int Mask = Shader.PropertyToID("_PurrContactLightMask");
            public static readonly int Slots = Shader.PropertyToID("_PurrContactLightSlots");
            public static readonly int Params = Shader.PropertyToID("_PurrContactLightParams");
            public static readonly int Lights = Shader.PropertyToID("_PurrContactLights");
            public static readonly int Count = Shader.PropertyToID("_PurrContactLightCount");
            public static readonly int SunParams = Shader.PropertyToID("_PurrSunShadowParams");
            public static readonly int Contact0 = Shader.PropertyToID("_PurrContactShadowParams0");
            public static readonly int Contact1 = Shader.PropertyToID("_PurrContactShadowParams1");
            public static readonly int Contact2 = Shader.PropertyToID("_PurrContactShadowParams2");
        }

        readonly Vector4[] m_Lights = new Vector4[k_MaxLights];
        readonly Vector4[] m_Slots = new Vector4[64];
        int m_Count;
        Material m_Material;
        PurrContactShadows m_Contact;
        bool m_Temporal;

        public PurrLightContactShadowsPass()
        {
            profilingSampler = new ProfilingSampler("PURR Light Contact Shadows");
        }

        /// <summary>The light loop's lookup off for a camera (before its passes record; the pass switches it on).</summary>
        internal static void Disable() => Shader.SetGlobalVector(Ids.Params, Vector4.zero);

        // the opted-in point / spot lights, gathered while the pass is enqueued (visibleLights are free then: Forward+'s
        // jobs use them while the passes record); false: none
        public bool Setup(Material material, PurrContactShadows contact, bool temporal, ref RenderingData renderingData)
        {
            m_Material = material;
            m_Contact = contact;
            m_Temporal = temporal;
            m_Count = 0;
            Array.Clear(m_Slots, 0, m_Slots.Length);
            var lights = renderingData.lightData.visibleLights;
            int main = renderingData.lightData.mainLightIndex;
            int max = Mathf.Min(UniversalRenderPipeline.maxVisibleAdditionalLights, 256);
            for (int i = 0; i < lights.Length && m_Count < k_MaxLights; i++)
            {
                if (i == main)
                    continue;
                int additional = i - (main >= 0 && i > main ? 1 : 0); // URP's additional light arrays skip the main light
                if (additional >= max)
                    break;
                var visible = lights[i];
                if (visible.lightType != LightType.Point && visible.lightType != LightType.Spot)
                    continue;
                var light = visible.light;
                if (light == null || !light.TryGetComponent<UniversalAdditionalLightData>(out var data) || !data.purrContactShadows)
                    continue;
                Vector3 position = visible.localToWorldMatrix.GetColumn(3);
                m_Lights[m_Count] = new Vector4(position.x, position.y, position.z, visible.range * visible.range);
                var slot = m_Slots[additional >> 2];
                slot[additional & 3] = m_Count + 1;
                m_Slots[additional >> 2] = slot;
                m_Count++;
            }
            return m_Count > 0;
        }

        class PassData
        {
            public Material material;
            public TextureHandle depth;
            public Vector4[] lights = new Vector4[k_MaxLights];
            public Vector4[] slots = new Vector4[64];
            public int count;
            public Vector4 parameters, contact0, contact1, contact2, lightParams;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            TextureHandle depth = resourceData.cameraDepthTexture;
            if (m_Material == null || m_Contact == null || m_Count == 0 || !depth.IsValid())
                return;
            var desc = cameraData.cameraTargetDescriptor;
            var mask = renderGraph.CreateTexture(new TextureDesc(desc.width, desc.height) { format = GraphicsFormat.R32G32_SFloat, name = "PURR Light Contact Shadows" });
            using (var builder = renderGraph.AddRasterRenderPass<PassData>(passName, out var data, profilingSampler))
            {
                data.material = m_Material;
                data.depth = depth;
                data.count = m_Count;
                Array.Copy(m_Lights, data.lights, k_MaxLights);
                Array.Copy(m_Slots, data.slots, 64);
                var c = m_Contact;
                float fadeEnd = c.maxDistance.value;
                float range = Mathf.Clamp(c.fadeDistance.value, 0f, fadeEnd);
                float minDistance = Mathf.Min(c.minDistance.value, fadeEnd);
                float fadeIn = Mathf.Clamp(c.fadeInDistance.value, 1e-6f, Mathf.Max(fadeEnd, 1e-6f));
                data.parameters = new Vector4(m_Temporal ? Time.frameCount % 64 : 0, 0f, 0f, 0f);
                data.contact0 = new Vector4(c.length.value, c.distanceScaleFactor.value, fadeEnd, 1f / Mathf.Max(range, 1e-6f));
                data.contact1 = new Vector4(minDistance, fadeIn, c.rayBias.value * 0.01f, c.thicknessScale.value * 10f);
                data.contact2 = new Vector4(c.sampleCount.value, c.opacity.value, 0f, 0f);
                data.lightParams = new Vector4(1f, c.opacity.value, 0f, 0f);
                builder.SetRenderAttachment(mask, 0, AccessFlags.WriteAll);
                builder.UseTexture(depth, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(mask, Ids.Mask);
                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                {
                    var cmd = ctx.cmd;
                    cmd.SetGlobalVector(Ids.SunParams, d.parameters);
                    cmd.SetGlobalVector(Ids.Contact0, d.contact0);
                    cmd.SetGlobalVector(Ids.Contact1, d.contact1);
                    cmd.SetGlobalVector(Ids.Contact2, d.contact2);
                    cmd.SetGlobalVectorArray(Ids.Lights, d.lights);
                    cmd.SetGlobalFloat(Ids.Count, d.count);
                    Blitter.BlitTexture(cmd, new Vector4(1f, 1f, 0f, 0f), d.material, 1);
                    // the light loop's lookup on
                    cmd.SetGlobalVectorArray(Ids.Slots, d.slots);
                    cmd.SetGlobalVector(Ids.Params, d.lightParams);
                });
            }
        }
    }
}

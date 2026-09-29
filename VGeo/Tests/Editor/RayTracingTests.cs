using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Tests
{
    /// <summary>M9: ray tracing proxies of virtual geometry instances.</summary>
    public class RayTracingTests
    {
        [Test]
        public void RayTracedShadow_OfProxy_MatchesMeshRenderer()
        {
            VgRenderRig.RequireHdrp();
            if (!SystemInfo.supportsRayTracing)
                Assert.Ignore("no ray tracing support");
            int savedQuality = QualitySettings.GetQualityLevel();
            int rtQuality = System.Array.FindIndex(QualitySettings.names, n => n == "Ray Tracing");
            if (rtQuality < 0)
                Assert.Ignore("no 'Ray Tracing' quality level");
            QualitySettings.SetQualityLevel(rtQuality, true);
            try
            {
                var asset = GraphicsSettings.currentRenderPipeline as HDRenderPipelineAsset;
                if (asset == null || !asset.currentPlatformRenderPipelineSettings.supportRayTracing)
                    Assert.Ignore("the quality level's HDRP asset does not support ray tracing");

                using var rig = new VgRenderRig(640, 360);
                rig.EnableShadows();
                rig.AddGround(8f);
                var light = rig.Light.GetComponent<HDAdditionalLightData>();
                light.useScreenSpaceShadows = true;
                light.useRayTracedShadows = true;
                var hdCam = rig.Camera.GetComponent<HDAdditionalCameraData>();
                hdCam.customRenderingSettings = true;
                foreach (var f in new[] { FrameSettingsField.RayTracing, FrameSettingsField.ScreenSpaceShadows })
                {
                    hdCam.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)f] = true;
                    hdCam.renderingPathCustomFrameSettings.SetEnabled(f, true);
                }
                var vg = rig.AddRock(new Vector3(0f, 0.6f, 0f), 0.8f);
                var mesh = rig.AddMeshRock(new Vector3(0f, 0.6f, 0f), 0.8f);
                rig.LookFrom(new Vector3(0.5f, 2.2f, -3.2f), new Vector3(0f, 0.2f, 0.6f));

                Color32[] Frame(bool useVg, int proxy)
                {
                    vg.enabled = useVg;
                    mesh.enabled = !useVg;
                    if (useVg)
                        vg.RayTracingProxyTriangles = proxy;
                    return rig.Render(4);
                }
                var none = Frame(true, 0);
                var withProxy = Frame(true, 20000);
                Assert.IsNotNull(vg.RayTracingProxy, "proxy renderer created");
                var reference = Frame(false, 0);
                rig.Save(none, "rt_shadow_vg_no_proxy");
                rig.Save(withProxy, "rt_shadow_vg_proxy");
                rig.Save(reference, "rt_shadow_meshrenderer");

                var missing = VgRenderRig.Compare(none, reference, 24);
                var proxied = VgRenderRig.Compare(withProxy, reference, 24);
                Debug.Log($"[VGeo] ray-traced shadow: no proxy vs MeshRenderer {missing.above} px > 24 (mean {missing.mean:F2}); proxy (20K) vs MeshRenderer {proxied.above} px > 24 (mean {proxied.mean:F2})");
                Assert.Greater(missing.above, 2000, "without a proxy the VG rock casts no ray-traced shadow");
                Assert.Less(proxied.above, missing.above / 10, "the proxy casts the ray-traced shadow");
            }
            finally
            {
                QualitySettings.SetQualityLevel(savedQuality, true);
            }
        }
    }
}

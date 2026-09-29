using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Tests
{
    /// <summary>M9 follow-up: baked lightmaps of converted MeshRenderers light the virtual geometry.</summary>
    public class LightmapTests
    {
        [Test]
        public void Lightmap_OfConvertedRenderer_MatchesMeshRenderer()
        {
            VgRenderRig.RequireHdrp();
            var savedLightmaps = LightmapSettings.lightmaps;
            var savedMode = LightmapSettings.lightmapsMode;
            // a synthetic lightmap: strong coloured indirect light, red to blue along u
            var tex = new Texture2D(64, 64, TextureFormat.RGBAHalf, false, true) { wrapMode = TextureWrapMode.Clamp };
            var px = new Color[64 * 64];
            for (int y = 0; y < 64; ++y)
                for (int x = 0; x < 64; ++x)
                    px[y * 64 + x] = new Color(40000f * (1f - x / 63f), 8000f, 40000f * x / 63f, 1f); // bright: exposure EV 15 below
            tex.SetPixels(px);
            tex.Apply();
            // darker exposure than the rig's (EV 10): the sky's ambient light alone must not saturate the rock
            var volumeGo = new GameObject("VG lightmap test volume") { hideFlags = HideFlags.DontSave };
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var exposure = profile.Add<Exposure>(true);
            exposure.mode.Override(ExposureMode.Fixed);
            exposure.fixedExposure.Override(15f);
            var volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 20000;
            volume.sharedProfile = profile;
            try
            {
                LightmapSettings.lightmapsMode = LightmapsMode.NonDirectional;
                LightmapSettings.lightmaps = new[] { new LightmapData { lightmapColor = tex } };

                using var rig = new VgRenderRig(640, 360);
                rig.Light.intensity = 0f; // indirect (lightmap) light only
                var mr = rig.AddMeshRock(new Vector3(0f, 0.6f, 0f), 0.8f);
                mr.lightmapIndex = 0;
                mr.lightmapScaleOffset = new Vector4(0.5f, 0.5f, 0.25f, 0.25f);
                rig.LookFrom(new Vector3(0.4f, 1.3f, -2.0f), new Vector3(0f, 0.5f, 0f));
                var reference = rig.Render(2);

                // the converter's layout: the VG renderer next to the (disabled) MeshRenderer
                var vg = mr.gameObject.AddComponent<VirtualGeometryRenderer>();
                vg.SharedMaterials = mr.sharedMaterials;
                vg.Mesh = rig.Mesh;
                Assert.IsFalse(mr.enabled, "the VG renderer disables its MeshRenderer");
                var lit = rig.Render(2);
                Assert.AreEqual(1, VgWorld.Instance.LightmapCount, "lightmap copied into the texture array");

                mr.lightmapIndex = -1; // same object, no lightmap: probes only
                vg.enabled = false;
                vg.enabled = true;
                var unlit = rig.Render(2);

                rig.Save(reference, "lightmap_meshrenderer");
                rig.Save(lit, "lightmap_vg");
                rig.Save(unlit, "lightmap_vg_none");
                var same = VgRenderRig.Compare(lit, reference, 24);
                var none = VgRenderRig.Compare(unlit, reference, 24);
                Debug.Log($"[VGeo] lightmap: VG vs MeshRenderer {same.above} px > 24 (mean {same.mean:F2}); without lightmap {none.above} px > 24 (mean {none.mean:F2}); coverage {VgRenderRig.Coverage(reference)}");
                Assert.Greater(none.above, 5000, "the lightmap changes the image a lot");
                Assert.Less(same.above, none.above / 20, "VG samples the same lightmap texels as the MeshRenderer");
            }
            finally
            {
                LightmapSettings.lightmaps = savedLightmaps;
                LightmapSettings.lightmapsMode = savedMode;
                Object.DestroyImmediate(tex);
                Object.DestroyImmediate(volumeGo);
                Object.DestroyImmediate(profile);
            }
        }
    }
}

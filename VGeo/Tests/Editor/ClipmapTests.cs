using NUnit.Framework;
using VGeo.Editor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Tests
{
    /// <summary>
    /// PHRR P2 acceptance tests: the sun's shadow from VGeo's cached clipmap. Alpha-tested casters are drawn into
    /// the pages with an alpha mask (their shadow keeps the holes of the alpha test, like HDRP's cascades), and the
    /// mask's mips keep the alpha-tested coverage of the top level.
    /// </summary>
    public class ClipmapTests
    {
        static VirtualGeometrySettings S => VirtualGeometrySettings.Active;

        static Color32[] Settle(VgRenderRig rig, int frames)
        {
            Color32[] image = null;
            for (int i = 0; i < frames; ++i)
            {
                image = rig.Render(1);
                AsyncGPUReadback.WaitAllRequests();
            }
            return image;
        }

        // pixels at least `threshold` darker than in `lit` (sum of channels)
        static int Shadowed(Color32[] image, Color32[] lit, int threshold)
        {
            int n = 0;
            for (int i = 0; i < image.Length; ++i)
                if ((lit[i].r + lit[i].g + lit[i].b) - (image[i].r + image[i].g + image[i].b) > threshold)
                    n++;
            return n;
        }

        // flat n x n grid over [-1, 1]^2 (y up), uv0 over [0, 1]^2
        static Mesh Canopy(int n)
        {
            var v = new Vector3[(n + 1) * (n + 1)];
            var uv = new Vector2[v.Length];
            var normals = new Vector3[v.Length];
            for (int z = 0; z <= n; ++z)
                for (int x = 0; x <= n; ++x)
                {
                    int i = z * (n + 1) + x;
                    v[i] = new Vector3(2f * x / n - 1f, 0f, 2f * z / n - 1f);
                    uv[i] = new Vector2((float)x / n, (float)z / n);
                    normals[i] = Vector3.up;
                }
            var t = new int[n * n * 6];
            for (int z = 0, k = 0; z < n; ++z)
                for (int x = 0; x < n; ++x)
                {
                    int i = z * (n + 1) + x;
                    t[k++] = i; t[k++] = i + n + 1; t[k++] = i + 1;
                    t[k++] = i + 1; t[k++] = i + n + 1; t[k++] = i + n + 2;
                }
            var mesh = new Mesh { name = "VG test canopy", vertices = v, uv = uv, normals = normals, triangles = t };
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        // 4 x 4 checker of alpha 1 / 0 (colour grey)
        static Texture2D Checker()
        {
            var tex = new Texture2D(64, 64, TextureFormat.RGBA32, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "VG test checker" };
            var px = new Color32[64 * 64];
            for (int y = 0; y < 64; ++y)
                for (int x = 0; x < 64; ++x)
                    px[y * 64 + x] = ((x / 16 + y / 16) & 1) == 0 ? new Color32(128, 128, 128, 255) : new Color32(128, 128, 128, 0);
            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        [Test]
        public void AlphaMaskMips_KeepTheAlphaTestedCoverage()
        {
            // noise blobs: 25-40 % coverage at the threshold, like leaves
            const int size = 256;
            var top = new byte[size * size];
            var rng = new System.Random(7);
            var blobs = new Vector3[60];
            for (int b = 0; b < blobs.Length; ++b)
                blobs[b] = new Vector3(rng.Next(size), rng.Next(size), 6 + rng.Next(18));
            for (int y = 0; y < size; ++y)
                for (int x = 0; x < size; ++x)
                {
                    float a = 0f;
                    foreach (var b in blobs)
                        a = Mathf.Max(a, 1f - new Vector2(x - b.x, y - b.y).magnitude / b.z);
                    top[y * size + x] = (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255);
                }
            const float threshold = 0.4f;
            var mips = VgWorld.BuildAlphaMips(top, size, threshold);
            float Coverage(int offset, int s)
            {
                int n = 0;
                for (int i = 0; i < s * s; ++i)
                    if (mips[offset + i] >= threshold * 255f)
                        n++;
                return n / (float)(s * s);
            }
            float c0 = Coverage(0, size);
            var sb = new System.Text.StringBuilder($"[VGeo] alpha mask coverage: top {c0:F3}");
            int o = size * size;
            for (int s = size / 2; s >= 8; s /= 2)
            {
                float c = Coverage(o, s);
                sb.Append($", {s}: {c:F3}");
                Assert.AreEqual(c0, c, 0.03, $"mip {s}x{s} lost the alpha-tested coverage");
                o += s * s;
            }
            Debug.Log(sb.ToString());
            Assert.Greater(c0, 0.1f);
            Assert.Less(c0, 0.9f);
        }

        [Test]
        public void SunClipmap_AlphaTestedCaster_ShadowsLikeTheCascades()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.EnableShadows();
            // the canopy 3 m above the ground, its shadow 1.7 m further along +z; the camera looks at the shadow from
            // below the canopy's height, which stays out of view (no occlusion of the ground by the canopy itself)
            rig.Light.transform.rotation = Quaternion.Euler(60f, 0f, 0f);
            rig.AddGround(60f);

            var mesh = Canopy(16);
            var vg = VirtualGeometryBuilder.Build(mesh, new VgMeshBuildSettings(), out string error);
            Assert.IsNotNull(vg, error);
            var texture = Checker();
            var material = new Material(Shader.Find("HDRP/Lit")) { name = "VG test alpha-tested" };
            material.SetTexture("_BaseColorMap", texture);
            material.SetFloat("_AlphaCutoffEnable", 1f);
            material.SetFloat("_AlphaCutoff", 0.5f);
            material.SetFloat("_DoubleSidedEnable", 1f);
            HDMaterial.ValidateMaterial(material);
            var go = new GameObject("VG test canopy") { hideFlags = HideFlags.DontSave };
            go.transform.position = VgRenderRig.Origin + new Vector3(0f, 2.5f, 0f);
            go.transform.localScale = new Vector3(1.5f, 1f, 1.5f);
            var canopy = go.AddComponent<VirtualGeometryRenderer>();
            canopy.SharedMaterials = new[] { material };
            canopy.Mesh = vg;
            rig.LookFrom(new Vector3(0f, 0.7f, -2f), new Vector3(0f, -0.5f, 1.7f));

            var s = S;
            var modeWas = s.sunShadowClipmap;
            bool masksWas = s.pageAlphaMasks;
            try
            {
                VgWorld.SunClipmapCamera = rig.Camera;
                s.visibilityBuffer = true;
                s.shadowRaster = true;
                s.pageAlphaMasks = true;

                s.sunShadowClipmap = VgSunClipmapMode.Off;
                var cascades = Settle(rig, 4);
                var splits = new System.Text.StringBuilder();
                foreach (var v in VgWorld.Instance.LastFrameStats)
                    splits.Append($"{v.name}: {v.visibleInstances} inst, {v.triangles} tris; ");
                rig.Light.shadows = LightShadows.None;
                var lit = Settle(rig, 3);
                rig.Light.shadows = LightShadows.Soft;

                s.sunShadowClipmap = VgSunClipmapMode.Clipmap;
                var clipmap = Settle(rig, 6);
                var world = VgWorld.Instance;
                string decision = world.LastSunClipmapDecision;
                int layer = world.DebugPageAlphaLayer(material);

                // the same canopy drawn without its alpha test: the pages' shadow of the whole square
                material.SetFloat("_AlphaCutoffEnable", 0f);
                HDMaterial.ValidateMaterial(material);
                var solid = Settle(rig, 6);
                rig.Save(cascades, "clipmap_alpha_cascades");
                rig.Save(clipmap, "clipmap_alpha_pages");
                rig.Save(solid, "clipmap_alpha_solid");

                int inCascades = Shadowed(cascades, lit, 60), inPages = Shadowed(clipmap, lit, 60), inSolid = Shadowed(solid, lit, 60);
                Debug.Log($"[VGeo] clipmap alpha test: shadowed pixels cascades {inCascades}, clipmap {inPages}, clipmap without the alpha test {inSolid}; " +
                          $"mask layer {layer}; {decision}; cascade views: {splits}");
                Assert.AreNotEqual(-2, layer, "the alpha-tested bin is not drawn into the pages");
                Assert.GreaterOrEqual(layer, 0, "no alpha mask for the alpha-tested bin");
                Assert.Greater(inCascades, lit.Length / 100, "the scene must show the canopy's shadow for the comparison to mean anything");
                Assert.That(inPages, Is.InRange(inCascades * 0.7, inCascades * 1.3), "the clipmap's shadow of the alpha-tested caster differs from the cascades'");
                Assert.That(inPages, Is.InRange(inSolid * 0.3, inSolid * 0.75), "the holes of the alpha test are missing from the clipmap's shadow");
            }
            finally
            {
                VgWorld.SunClipmapCamera = null;
                s.sunShadowClipmap = modeWas;
                s.pageAlphaMasks = masksWas;
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(vg);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}

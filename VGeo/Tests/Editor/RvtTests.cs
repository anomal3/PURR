using NUnit.Framework;
using VGeo.Editor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace VGeo.Tests
{
    /// <summary>
    /// M12 acceptance test: a VG terrain shaded from its runtime virtual texture looks like the direct
    /// splat blend (two textured layers), tiles are baked on demand from the feedback, and the setting
    /// switches back to the direct blend at once.
    /// </summary>
    public class RvtTests
    {
        [OneTimeSetUp]
        public void RequireNativeBuilder()
        {
            if (!NativeBuilder.IsAvailable)
                Assert.Ignore($"Native builder unavailable: {NativeBuilder.LoadError}");
        }

        static Texture2D Pattern(int seed, Color a, Color b)
        {
            var tex = new Texture2D(256, 256, TextureFormat.RGBA32, true) { hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
            var rng = new System.Random(seed);
            var px = new Color[256 * 256];
            for (int y = 0; y < 256; ++y)
                for (int x = 0; x < 256; ++x)
                {
                    // blobs + stripes: detail at every scale, so a wrong mip or tile is visible
                    float s = Mathf.PerlinNoise(x / 23f + seed, y / 23f) * 0.6f + ((x / 16 + y / 16) % 2) * 0.25f + (float)rng.NextDouble() * 0.15f;
                    px[y * 256 + x] = Color.Lerp(a, b, s);
                }
            tex.SetPixels(px);
            tex.Apply(true);
            return tex;
        }

        [Test]
        public void Render_VirtualTextureMatchesDirectBlend()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig(640, 360);
            var td = new TerrainData { heightmapResolution = 257, alphamapResolution = 128 };
            td.size = new Vector3(128f, 20f, 128f);
            var src = ProceduralTerrain.Source(257, td.size, 7, 2, 2f, 1.2f);
            var h = new float[257, 257];
            for (int z = 0; z < 257; ++z)
                for (int x = 0; x < 257; ++x)
                    h[z, x] = src.heights[z * 257 + x];
            td.SetHeights(0, 0, h);
            var texA = Pattern(1, new Color(0.25f, 0.35f, 0.15f), new Color(0.55f, 0.5f, 0.3f));
            var texB = Pattern(2, new Color(0.45f, 0.42f, 0.4f), new Color(0.2f, 0.18f, 0.2f));
            var layerA = new TerrainLayer { diffuseTexture = texA, tileSize = new Vector2(6f, 6f), hideFlags = HideFlags.DontSave };
            var layerB = new TerrainLayer { diffuseTexture = texB, tileSize = new Vector2(3f, 3f), hideFlags = HideFlags.DontSave };
            td.terrainLayers = new[] { layerA, layerB };
            var alpha = new float[128, 128, 2];
            for (int z = 0; z < 128; ++z)
                for (int x = 0; x < 128; ++x)
                {
                    float w = Mathf.Clamp01(0.5f + 0.5f * Mathf.Sin(x * 0.11f) * Mathf.Cos(z * 0.07f) * 2f);
                    alpha[z, x, 0] = w;
                    alpha[z, x, 1] = 1f - w;
                }
            td.SetAlphamaps(0, 0, alpha);
            src = VgTerrainSource.FromTerrainData(td);

            var data = VgTerrainBuilder.CreateData(src, new VgTerrainBuildSettings { tileQuads = 32 }, out string error);
            Assert.IsNotNull(data, error);
            var go = Terrain.CreateTerrainGameObject(td);
            go.hideFlags = HideFlags.DontSave;
            go.transform.position = VgRenderRig.Origin + new Vector3(-64f, -20f, -64f);
            go.GetComponent<Terrain>().materialTemplate = GraphicsSettings.currentRenderPipeline.defaultTerrainMaterial;
            var settings = VirtualGeometrySettings.Active;
            bool rvtWas = settings.terrainVirtualTexture;
            var vg = go.AddComponent<VirtualGeometryTerrain>();
            try
            {
                settings.terrainVirtualTexture = false;
                rig.Light.intensity = 2500f;
                rig.Camera.farClipPlane = 1000f;
                rig.LookFrom(new Vector3(0f, 30f, -95f), new Vector3(0f, -18f, 10f));
                var terrain = go.GetComponent<Terrain>();
                terrain.drawHeightmap = false;
                var empty = rig.Render(2);
                terrain.drawHeightmap = true;
                vg.Data = data;
                Assert.IsTrue(vg.IsRegistered);
                var direct = rig.Render(3);
                // a render without the terrain (shader variants still compiling) would compare equal
                Assert.Greater(VgRenderRig.Compare(empty, direct, 24).above, direct.Length / 5, "the terrain must cover the view");

                settings.terrainVirtualTexture = true;
                var world = VgWorld.Instance;
                Color32[] cached = null;
                int frames = 0, quiet = 0;
                for (; frames < 120 && quiet < 3; ++frames)
                {
                    cached = rig.Render(1);
                    world.WaitForVirtualTextures();
                    var st = world.TerrainRvtStats;
                    quiet = frames > 4 && st.bakesLastFrame == 0 && st.pendingRequests == 0 ? quiet + 1 : 0;
                }
                cached = rig.Render(2);
                var stats = world.TerrainRvtStats;
                rig.Save(direct, "rvt_direct");
                rig.Save(cached, "rvt_cached");
                var cmp = VgRenderRig.Compare(direct, cached, 24);
                var noise = VgRenderRig.Compare(cached, rig.Render(2), 24); // frame-to-frame noise with the cache on
                settings.terrainVirtualTexture = false;
                var back = rig.Render(2);
                var backCmp = VgRenderRig.Compare(direct, back, 24);
                Debug.Log($"[VGeo] terrain RVT: {stats.residentTiles} tiles resident ({stats.bakedTotal} baked, {frames} frames to settle); " +
                          $"cache vs direct blend mean |diff| {cmp.mean:F3}/255, {cmp.above} of {direct.Length} pixels > 24; switched off again: {backCmp.mean:F3}");
                Assert.Greater(stats.residentTiles, 5, "feedback must request tiles beyond the pinned top mips");
                Assert.Greater(cmp.mean, noise.mean + 0.05, "the cache must actually be sampled (its filtering differs slightly)");
                Assert.Less(cmp.mean, 3.0, "the cached surface must look like the direct blend");
                Assert.Less(cmp.above, direct.Length / 100);
                Assert.LessOrEqual(backCmp.mean, noise.mean + 0.05, "switching the setting off restores the direct blend");
            }
            finally
            {
                settings.terrainVirtualTexture = rvtWas;
                Object.DestroyImmediate(go);
                foreach (var n in data.Nodes)
                    Object.DestroyImmediate(n.mesh);
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(td);
                Object.DestroyImmediate(layerA);
                Object.DestroyImmediate(layerB);
                Object.DestroyImmediate(texA);
                Object.DestroyImmediate(texB);
            }
        }
    }
}

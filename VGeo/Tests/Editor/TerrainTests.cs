using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using VGeo.Editor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace VGeo.Tests
{
    /// <summary>
    /// M8 acceptance tests: the terrain HLOD quadtree (switch records monotonic and complementary,
    /// exactly one node per quadtree path), crack-free CPU cuts across tiles and HLOD levels, runtime
    /// edits rebuilding exactly what a full rebuild would produce, rendering (coarse cut vs full detail,
    /// edits swapped in), and incremental mesh registration keeping other pages resident.
    /// </summary>
    public class TerrainTests
    {
        const int Resolution = 513;
        static readonly Vector3 Size = new Vector3(512f, 140f, 512f);

        [OneTimeSetUp]
        public void RequireNativeBuilder()
        {
            if (!NativeBuilder.IsAvailable)
                Assert.Ignore($"Native builder unavailable: {NativeBuilder.LoadError}");
        }

        static VgTerrainBuildSettings SmallTiles => new VgTerrainBuildSettings { tileQuads = 64 };

        static VgTerrainSource Source(int seed = 5) => ProceduralTerrain.Source(Resolution, Size, seed, 3, 4f, 2f);

        static VgTerrainNode[] BuildNodes(VgTerrainSource src, VgTerrainBuildSettings settings, out VgTerrainBuilder.NodeBuild[] results, out int precision)
        {
            precision = VgTerrainBuilder.ChoosePrecision(src.size);
            var nodes = VgTerrainBuilder.Layout(src.Quads, settings.tileQuads);
            results = VgTerrainBuilder.BuildAll(src, nodes, settings, precision, null, out string error);
            Assert.IsNotNull(results, error);
            return nodes;
        }

        static VgLodView View(Vector3 position, float threshold = 1f) => new VgLodView
        {
            position = position,
            projScale = 1f / Mathf.Tan(30f * Mathf.Deg2Rad),
            screenHeight = 1080f,
            nearPlane = 0.1f,
            thresholdPixels = threshold,
        };

        [Test]
        public void Hlod_SwitchesAreMonotonic_AndExactlyOneNodePerPath()
        {
            var src = Source();
            var nodes = BuildNodes(src, SmallTiles, out _, out _);
            Assert.AreEqual(64 + 16 + 4 + 1, nodes.Length);

            for (int i = 0; i < nodes.Length; ++i)
            {
                int p = nodes[i].parent;
                if (p < 0 || nodes[i].level == 0)
                    continue;
                var a = nodes[i].switchSphere;
                var b = nodes[p].switchSphere;
                float d = Vector3.Distance(a, b);
                Assert.LessOrEqual(d + a.w, b.w * 1.0001f + 1e-3f, $"node {i}: parent sphere does not contain the child's");
                Assert.GreaterOrEqual(nodes[p].switchError, nodes[i].switchError, $"node {i}: parent error below the child's");
            }

            var rng = new System.Random(3);
            var visible = new List<int>();
            var levels = new int[5];
            for (int v = 0; v < 400; ++v)
            {
                float dist = (float)Math.Pow(10, rng.NextDouble() * 4.2); // 1 m .. 16 km
                var dir = new Vector3((float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble(), (float)rng.NextDouble() * 2f - 1f).normalized;
                var pos = new Vector3(256f, 60f, 256f) + dir * dist;
                VgLodCut.SelectHlod(nodes, Vector3.zero, View(pos, v % 2 == 0 ? 1f : 4f), visible);
                var set = new HashSet<int>(visible);
                foreach (int i in visible)
                    levels[nodes[i].level]++;
                for (int leaf = 0; leaf < nodes.Length; ++leaf)
                {
                    if (nodes[leaf].level != 0)
                        continue;
                    int onPath = 0;
                    for (int n = leaf; n >= 0; n = nodes[n].parent)
                        onPath += set.Contains(n) ? 1 : 0;
                    Assert.AreEqual(1, onPath, $"view {v} at {pos}: leaf {leaf} path has {onPath} visible nodes");
                }
            }
            Debug.Log($"[VGeo] terrain HLOD: {nodes.Length} nodes, errors L1..L3 {nodes.Where(n => n.level > 0).GroupBy(n => n.level).Select(g => $"{g.Max(n => n.switchError):F2}").Aggregate((x, y) => x + "/" + y)} m; nodes drawn per level over 400 views: {string.Join("/", levels)}");
        }

        [Test]
        public void Cuts_AreWatertight_AcrossTilesAndLevels()
        {
            var src = Source();
            var nodes = BuildNodes(src, SmallTiles, out var results, out int precision);
            var readers = results.Select(r => new VgMeshReader(r.blob)).ToArray();
            double step = Math.Pow(2.0, -VgTerrainBuilder.ChoosePrecisionXZ(src.size, src.resolution, precision)); // x/z grid

            var rng = new System.Random(11);
            var visible = new List<int>();
            var clusters = new List<int>();
            var q = new List<Vector3Int>();
            var tris = new List<int>();
            int views = 0, totalTriangles = 0, borderEdges = 0, fins = 0, sharedChords = 0;
            var drawnLevels = new HashSet<int>();
            for (int v = 0; v < 24; ++v)
            {
                float dist = (float)Math.Pow(10, 1 + rng.NextDouble() * 3.3);
                var dir = new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() * 0.8f + 0.1f, (float)rng.NextDouble() - 0.5f).normalized;
                var view = View(new Vector3(256f, 60f, 256f) + dir * dist, 1f + (float)rng.NextDouble() * 6f);
                VgLodCut.SelectHlod(nodes, Vector3.zero, view, visible);

                // triangles of the cut; identical pairs (the vertical border "fins" two neighbouring
                // tiles both build on their locked border) cancel out
                var triangles = new Dictionary<(Vector3Int, Vector3Int, Vector3Int), int>();
                foreach (int n in visible)
                {
                    drawnLevels.Add(nodes[n].level);
                    VgLodCut.Select(readers[n], Matrix4x4.identity, view, clusters);
                    foreach (int c in clusters)
                    {
                        readers[n].DecodeClusterQuantized(c, q, tris);
                        for (int t = 0; t < tris.Count; t += 3)
                        {
                            totalTriangles++;
                            var corners = new[] { q[tris[t]], q[tris[t + 1]], q[tris[t + 2]] };
                            Array.Sort(corners, (x, y) => Less(x, y) ? -1 : Less(y, x) ? 1 : 0);
                            var key = (corners[0], corners[1], corners[2]);
                            triangles.TryGetValue(key, out int count);
                            triangles[key] = count + 1;
                        }
                    }
                }
                var edges = new Dictionary<(Vector3Int, Vector3Int), int>();
                foreach (var kv in triangles)
                {
                    Assert.LessOrEqual(kv.Value, 2, $"view {v}: triangle drawn {kv.Value} times");
                    if (kv.Value == 2)
                    {
                        fins++;
                        continue;
                    }
                    var (p0, p1, p2) = kv.Key;
                    foreach (var (a, b) in new[] { (p0, p1), (p1, p2), (p0, p2) })
                    {
                        edges.TryGetValue((a, b), out int count);
                        edges[(a, b)] = count + 1;
                    }
                }

                // Closed = every edge used an even number of times. Tile borders are locked at full
                // resolution: when an inner vertex collapses onto a border vertex, the border polyline
                // survives in a vertical "fin" (three consecutive border vertices) and the surface
                // meets it along a chord, used by the surface and the fin; coinciding chords from both
                // tiles give 4 uses. An odd count is an open edge: allowed only on the outline.
                foreach (var kv in edges)
                {
                    if ((kv.Value & 1) == 0)
                    {
                        if (kv.Value > 2)
                            sharedChords++;
                        continue;
                    }
                    // open edges only on the terrain outline and hole outlines
                    bool ok = IsOutline(src, kv.Key.Item1, step) && IsOutline(src, kv.Key.Item2, step);
                    Assert.IsTrue(ok, $"view {v}: crack at edge {kv.Key.Item1} - {kv.Key.Item2} (quantised, step {step})");
                    borderEdges++;
                }
                views++;
            }
            Assert.GreaterOrEqual(drawnLevels.Count, 3, "the views should exercise several HLOD levels");
            Debug.Log($"[VGeo] terrain cuts: {views} views, {totalTriangles} triangles, HLOD levels drawn {string.Join(",", drawnLevels.OrderBy(l => l))}, 0 cracks, {borderEdges} outline edges, {fins} identical fin pairs, {sharedChords} chords shared by both tiles");
        }

        static bool Less(Vector3Int a, Vector3Int b) => a.x != b.x ? a.x < b.x : a.y != b.y ? a.y < b.y : a.z < b.z;

        static bool IsOutline(VgTerrainSource src, Vector3Int q, double step)
        {
            int x = (int)Math.Round(q.x * step / src.SpacingX), z = (int)Math.Round(q.z * step / src.SpacingZ);
            return x == 0 || z == 0 || x == src.Quads || z == src.Quads || src.TouchesHole(x, z);
        }

        [Test]
        public void Edit_RebuildsAffectedNodes_ExactlyLikeAFullRebuild()
        {
            var settings = SmallTiles;
            var src = Source(9);
            var nodes = BuildNodes(src, settings, out var before, out int precision);

            // a crater across a tile corner (four leaves share it)
            int cx = 192, cz = 128, r = 12;
            var edited = new VgTerrainSource { resolution = src.resolution, size = src.size, holes = src.holes, heights = (float[])src.heights.Clone() };
            for (int z = cz - r; z <= cz + r; ++z)
                for (int x = cx - r; x <= cx + r; ++x)
                {
                    float d = Mathf.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz)) / r;
                    if (d < 1f)
                        edited.heights[z * src.resolution + x] -= 0.05f * (1f - d * d);
                }
            var affected = VgTerrainBuilder.AffectedNodes(nodes, new RectInt(cx - r, cz - r, 2 * r, 2 * r));

            // incremental: affected nodes in order, children read from the new or the old results
            var readers = before.Select(b => new VgMeshReader(b.blob)).ToArray();
            var incremental = (VgTerrainBuilder.NodeBuild[])before.Clone();
            var incNodes = (VgTerrainNode[])nodes.Clone();
            foreach (int i in affected)
            {
                var children = new List<VgMeshReader>();
                for (int c = incNodes[i].firstChild; c >= 0 && c < incNodes[i].firstChild + incNodes[i].childCount; ++c)
                    children.Add(readers[c]);
                var built = VgTerrainBuilder.BuildNode(edited, incNodes, i, children, settings, precision);
                Assert.IsNull(built.error);
                incremental[i] = built;
                readers[i] = new VgMeshReader(built.blob);
                incNodes[i].switchSphere = built.switchSphere;
                incNodes[i].switchError = built.switchError;
            }

            var full = VgTerrainBuilder.BuildAll(edited, VgTerrainBuilder.Layout(edited.Quads, settings.tileQuads), settings, precision, null, out string error);
            Assert.IsNotNull(full, error);
            int changed = 0;
            for (int i = 0; i < nodes.Length; ++i)
            {
                bool same = incremental[i].blob.SequenceEqual(full[i].blob);
                Assert.IsTrue(same, $"node {i} (level {nodes[i].level}, {(affected.Contains(i) ? "rebuilt" : "kept")}) differs from the full rebuild");
                if (!before[i].blob.SequenceEqual(full[i].blob))
                    changed++;
            }
            Assert.AreEqual(affected.Count, changed, "exactly the affected nodes change");
            Debug.Log($"[VGeo] terrain edit: {affected.Count} of {nodes.Length} nodes rebuilt ({affected.Count(i => nodes[i].level == 0)} leaves), identical to a full rebuild");
        }

        [Test]
        public void Render_CoarseCutMatchesFullDetail_AndEditsSwapIn()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig(640, 360);
            var td = new TerrainData { heightmapResolution = 257 };
            td.size = new Vector3(128f, 30f, 128f);
            var src = ProceduralTerrain.Source(257, td.size, 4, 2, 3f, 1.5f);
            var h = new float[257, 257];
            for (int z = 0; z < 257; ++z)
                for (int x = 0; x < 257; ++x)
                    h[z, x] = src.heights[z * 257 + x];
            td.SetHeights(0, 0, h);
            var solid = new bool[256, 256];
            for (int z = 0; z < 256; ++z)
                for (int x = 0; x < 256; ++x)
                    solid[z, x] = !src.holes[z * 256 + x];
            td.SetHoles(0, 0, solid);
            src = VgTerrainSource.FromTerrainData(td);

            var data = VgTerrainBuilder.CreateData(src, new VgTerrainBuildSettings { tileQuads = 32 }, out string error);
            Assert.IsNotNull(data, error);
            var go = Terrain.CreateTerrainGameObject(td);
            go.hideFlags = HideFlags.DontSave;
            go.transform.position = VgRenderRig.Origin + new Vector3(-64f, -20f, -64f);
            var terrain = go.GetComponent<Terrain>();
            terrain.materialTemplate = GraphicsSettings.currentRenderPipeline.defaultTerrainMaterial;
            var vg = go.AddComponent<VirtualGeometryTerrain>();
            try
            {
                vg.Data = data;
                Assert.IsTrue(vg.IsRegistered);
                Assert.IsFalse(terrain.drawHeightmap, "Unity must not draw the heightmap while VG does");

                rig.EnableShadows();
                rig.Light.intensity = 2500f; // fixed exposure 10: keep the grey default layers out of saturation
                rig.Camera.farClipPlane = 1000f;
                rig.LookFrom(new Vector3(0f, 25f, -90f), new Vector3(0f, -12f, 10f));
                var settings = VirtualGeometrySettings.Active;
                settings.pixelError = 1f;
                var coarse = rig.Render(3);
                settings.pixelError = 0.02f; // practically every leaf at full resolution
                var fine = rig.Render(3);
                var cmp = VgRenderRig.Compare(coarse, fine, 48);
                var noise = VgRenderRig.Compare(fine, rig.Render(3), 48);
                Debug.Log($"[VGeo] terrain render 1 px vs full detail: mean |diff| {cmp.mean:F3}/255 (noise floor {noise.mean:F3}), {cmp.above} of {coarse.Length} pixels > 48");
                Assert.Less(cmp.above, coarse.Length / 500, "the 1-px cut must look like full detail (a crack shows the sky)");

                // runtime edit: the crater appears once rebuilt, identical to a terrain built from the edited heights
                settings.pixelError = 1f;
                // crater where the view ray through the image centre meets the terrain
                // (heights read from the TerrainData itself)
                var ray = new Ray(rig.Camera.transform.position, rig.Camera.transform.forward);
                var origin = go.transform.position;
                var hit = ray.origin;
                bool found = false;
                for (float d = 0f; d < 400f && !found; d += 0.25f)
                {
                    hit = ray.GetPoint(d);
                    float u = (hit.x - origin.x) / td.size.x, v = (hit.z - origin.z) / td.size.z;
                    found = u >= 0f && u <= 1f && v >= 0f && v <= 1f && hit.y < td.GetInterpolatedHeight(u, v) + origin.y;
                }
                Assert.IsTrue(found, $"the view ray must meet the terrain (last point {hit})");
                vg.ApplyCrater(hit, 8f, 5f);
                int frames = 0;
                while (vg.EditInProgress && frames++ < 400)
                {
                    rig.Render(1);
                    System.Threading.Thread.Sleep(5);
                }
                Assert.IsFalse(vg.EditInProgress, "edit did not finish");
                var edited = rig.Render(3);
                rig.Save(coarse, "terrain_before_edit");
                rig.Save(edited, "terrain_after_edit");
                var stats = vg.LastEditStats;
                Assert.Greater(stats.nodesRebuilt, 0);
                var craterDiff = VgRenderRig.Compare(coarse, edited, 12); // grey default layers: low contrast
                Assert.Greater(craterDiff.above, 200, $"the crater at {hit} should be visible");

                var rebuiltData = VgTerrainBuilder.CreateData(VgTerrainSource.FromTerrainData(td), new VgTerrainBuildSettings { tileQuads = 32 }, out error);
                Assert.IsNotNull(rebuiltData, error);
                vg.Data = rebuiltData;
                var reference = rig.Render(3);
                rig.Save(reference, "terrain_rebuilt_reference");
                var editCmp = VgRenderRig.Compare(edited, reference, 24);
                Debug.Log($"[VGeo] terrain edit: {stats.nodesRebuilt} nodes rebuilt in {stats.msBuild:F0} ms (edit to swap {stats.msTotal:F0} ms), crater {craterDiff.above} pixels changed; vs terrain built from the edited heights mean |diff| {editCmp.mean:F3}/255, {editCmp.above} pixels > 24");
                Assert.Less(editCmp.above, 50, "edited terrain must match a terrain built from the edited heights");
                foreach (var n in rebuiltData.Nodes)
                    Object.DestroyImmediate(n.mesh);
                Object.DestroyImmediate(rebuiltData);
            }
            finally
            {
                Object.DestroyImmediate(go);
                foreach (var n in data.Nodes)
                    Object.DestroyImmediate(n.mesh);
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(td);
            }
        }

        [Test]
        public void Registry_ReplacingAMesh_KeepsOtherPagesResident()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig(640, 360);
            VirtualGeometrySettings.Active.streaming = true;
            var other = VirtualGeometryBuilder.Build(ProceduralRock.Create(6, 23), new VgMeshBuildSettings(), out string error);
            Assert.IsNotNull(other, error);
            var third = VirtualGeometryBuilder.Build(ProceduralRock.Create(6, 31), new VgMeshBuildSettings(), out error);
            Assert.IsNotNull(third, error);
            try
            {
                var a = rig.AddRock(new Vector3(-0.7f, 0f, 0f), 1f);
                rig.AddRock(new Vector3(0.7f, 0f, 0f), 1f, other);
                rig.LookFrom(new Vector3(0f, 0.5f, -2.2f), Vector3.zero);
                rig.RenderStreamed(60, out _);
                var world = VgWorld.Instance;
                int rebuilds = world.FullRebuildCount;
                var residentBefore = ResidentPages(world, other);
                Assert.Greater(residentBefore.Count, 0, "the second rock should have streamed pages");

                a.Mesh = third; // unregisters the rig's mesh (no instance left) and registers a new one
                rig.RenderStreamed(60, out int frames);
                var residentAfter = ResidentPages(world, other);
                Assert.AreEqual(rebuilds, world.FullRebuildCount, "replacing a mesh must not rebuild the tables");
                Assert.IsTrue(residentBefore.All(residentAfter.Contains), "the other mesh's streamed pages must stay resident");
                Assert.Greater(ResidentPages(world, third).Count, 0, "the new mesh streams");
                Debug.Log($"[VGeo] registry: mesh replaced without a rebuild ({world.FullRebuildCount} rebuilds total), other mesh keeps {residentBefore.Count} streamed pages, new mesh streamed in {frames} frames");
            }
            finally
            {
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(third);
            }
        }

        static HashSet<int> ResidentPages(VgWorld world, VirtualGeometryMesh mesh)
        {
            var set = new HashSet<int>();
            for (int p = 0; p < mesh.ResidentReader.Header.pageCount; ++p)
                if (world.DebugPageState(mesh, p) == VgPageResidency.State.Resident)
                    set.Add(p);
            return set;
        }
    }
}

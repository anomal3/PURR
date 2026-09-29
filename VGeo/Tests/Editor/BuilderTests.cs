using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using VGeo.Editor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace VGeo.Tests
{
    /// <summary>M1 acceptance tests for the offline builder: determinism, DAG invariants,
    /// crack-free LOD cuts, lossless source level, and build speed.</summary>
    public class BuilderTests
    {
        static VirtualGeometryMesh BuildRock(int subdivisions, int threads = 0, int seed = 3)
        {
            var mesh = ProceduralRock.Create(subdivisions, seed);
            var settings = new VgMeshBuildSettings { threadCount = threads };
            var vg = VirtualGeometryBuilder.Build(mesh, settings, out string error);
            Object.DestroyImmediate(mesh);
            Assert.IsNotNull(vg, error);
            return vg;
        }

        [OneTimeSetUp]
        public void RequireNativeBuilder()
        {
            if (!NativeBuilder.IsAvailable)
                Assert.Ignore($"Native builder unavailable: {NativeBuilder.LoadError}");
        }

        [Test]
        public void Build_IsDeterministic_AcrossRunsAndThreadCounts()
        {
            var a = BuildRock(6, threads: 0);
            var b = BuildRock(6, threads: 0);
            var c = BuildRock(6, threads: 1);
            CollectionAssert.AreEqual(a.Blob, b.Blob, "two multi-threaded builds differ");
            CollectionAssert.AreEqual(a.Blob, c.Blob, "single- and multi-threaded builds differ");
        }

        [Test]
        public void Dag_ErrorsAndSpheresAreMonotonic()
        {
            var r = BuildRock(6).Reader;
            int violations = 0;
            foreach (var c in r.Clusters)
            {
                if (c.IsSourceCluster)
                    continue;
                var child = r.Groups[c.refinedGroup];
                var parent = r.Groups[c.group];
                float d = Vector3.Distance(new Vector3(parent.centerX, parent.centerY, parent.centerZ), new Vector3(child.centerX, child.centerY, child.centerZ));
                bool contains = d + child.radius <= parent.radius * 1.0001f + 1e-5f;
                if (!(child.error <= parent.error) || !contains)
                    violations++;
            }
            Assert.AreEqual(0, violations);
        }

        [Test]
        public void Dag_HasSingleRootAndHalvesTrianglesPerLevel()
        {
            var r = BuildRock(7).Reader;
            var top = r.Levels[r.Levels.Length - 1];
            Assert.LessOrEqual(top.clusters, 2, "coarsest level should be one cluster per material");
            for (int l = 1; l < 6; ++l)
            {
                float ratio = (float)r.Levels[l].triangles / r.Levels[l - 1].triangles;
                Assert.That(ratio, Is.InRange(0.4f, 0.6f), $"level {l} reduction ratio");
            }
        }

        [Test]
        public void SourceLevel_IsLossless()
        {
            // the union of source clusters must reproduce the (quantised) input triangles exactly
            var mesh = ProceduralRock.Create(5, 1);
            var vg = VirtualGeometryBuilder.Build(mesh, new VgMeshBuildSettings(), out string error);
            Assert.IsNotNull(vg, error);
            var r = vg.Reader;

            double scale = System.Math.Pow(2.0, r.Header.positionPrecision);
            var expected = new HashSet<(Vector3Int, Vector3Int, Vector3Int)>();
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            // same rounding as the native quantiser: floor(double(v) * scale + 0.5)
            int Qc(float v) => (int)System.Math.Floor(v * scale + 0.5);
            Vector3Int Q(Vector3 p) => new Vector3Int(Qc(p.x), Qc(p.y), Qc(p.z));
            for (int i = 0; i < tris.Length; i += 3)
                expected.Add(Canonical(Q(verts[tris[i]]), Q(verts[tris[i + 1]]), Q(verts[tris[i + 2]])));
            Object.DestroyImmediate(mesh);

            var actual = new HashSet<(Vector3Int, Vector3Int, Vector3Int)>();
            var pos = new List<Vector3Int>();
            var idx = new List<int>();
            for (int c = 0; c < r.Clusters.Length; ++c)
            {
                if (!r.Clusters[c].IsSourceCluster)
                    continue;
                r.DecodeClusterQuantized(c, pos, idx);
                for (int i = 0; i < idx.Count; i += 3)
                    actual.Add(Canonical(pos[idx[i]], pos[idx[i + 1]], pos[idx[i + 2]]));
            }

            Assert.AreEqual(expected.Count, actual.Count, "source triangle count");
            Assert.IsTrue(expected.SetEquals(actual), "source clusters do not reproduce the input triangles (winding-preserving)");
        }

        [Test]
        public void MeshLod_BuildsFromLod0Only()
        {
            // Unity 6 Mesh LOD keeps the indices of every LOD in each submesh: the build must see LOD0 only
            var mesh = ProceduralRock.Create(5, 2);
            long lod0 = 0;
            for (int s = 0; s < mesh.subMeshCount; ++s)
                lod0 += mesh.GetIndexCount(s) / 3;
            UnityEditor.MeshLodUtility.GenerateMeshLods(mesh);
            try
            {
                Assert.Greater(mesh.lodCount, 1, "Mesh LOD generation");
                Assert.AreEqual(2, mesh.subMeshCount);
                var streams = VirtualGeometryBuilder.ExtractStreams(mesh);
                Assert.AreEqual(lod0 * 3, streams.indices.Length, "LOD0 indices only");
                Assert.AreEqual(lod0, streams.triangleMaterial.Length);
                var vg = VirtualGeometryBuilder.Build(mesh, new VgMeshBuildSettings(), out string error);
                Assert.IsNotNull(vg, error);
                Assert.AreEqual(lod0, vg.Report.sourceTriangles);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        // rotate so the smallest vertex comes first, preserving winding
        static (Vector3Int, Vector3Int, Vector3Int) Canonical(Vector3Int a, Vector3Int b, Vector3Int c)
        {
            static bool Less(Vector3Int x, Vector3Int y) => x.x != y.x ? x.x < y.x : x.y != y.y ? x.y < y.y : x.z < y.z;
            if (Less(b, a) && Less(b, c)) return (b, c, a);
            if (Less(c, a) && Less(c, b)) return (c, a, b);
            return (a, b, c);
        }

        [Test, Timeout(600000)]
        public void LodCuts_AreWatertight()
        {
            var vg = BuildRock(7);
            var r = vg.Reader;
            var bounds = r.LocalBounds;

            var sourceView = new VgLodView { position = bounds.center + Vector3.back * 1e6f, projScale = 1.732f, screenHeight = 1080, nearPlane = 0.01f, thresholdPixels = 0f };
            int sourceOpen = CrackTest.OpenEdges(r, sourceView, out int sourceTris);
            Assert.AreEqual(r.Header.sourceTriangles, (uint)sourceTris, "threshold 0 must select the source level");

            foreach (float dist in new[] { 0.5f, 1.5f, 3f, 6f, 12f, 25f, 50f, 100f, 400f })
            {
                foreach (float px in new[] { 0.5f, 1f, 4f })
                {
                    var view = new VgLodView
                    {
                        position = bounds.center + new Vector3(0.3f, 0.2f, -1f) * (r.Header.boundsRadius * dist),
                        projScale = 1.732f, // 60 deg vertical fov
                        screenHeight = 1080,
                        nearPlane = 0.01f,
                        thresholdPixels = px,
                    };
                    int open = CrackTest.OpenEdges(r, view, out int tris);
                    Assert.LessOrEqual(open, sourceOpen, $"crack at distance {dist} radii, {px}px ({tris} triangles)");
                }
            }
        }

        [Test]
        public void LodCuts_AreWatertight_WithPartialResidency()
        {
            // streaming: any upward-closed resident page set must still give a closed surface
            var r = BuildRock(7).Reader;
            var bounds = r.LocalBounds;
            var view = new VgLodView { position = bounds.center + Vector3.back * r.Header.boundsRadius * 0.6f, projScale = 1.732f, screenHeight = 2160, nearPlane = 0.01f, thresholdPixels = 0.5f };

            var rng = new System.Random(1234);
            for (int trial = 0; trial < 8; ++trial)
            {
                var resident = new bool[r.Pages.Length];
                for (int p = 0; p < resident.Length; ++p)
                    resident[p] = p < r.Header.rootPageCount || rng.NextDouble() < 0.5;
                CrackTest.CloseUpward(r, resident);
                int open = CrackTest.OpenEdges(r, view, out _, resident);
                Assert.AreEqual(0, open, $"trial {trial}: crack with partial residency");
            }
        }

        [Test, Category("Performance")]
        public void Build_OneMillionTriangles_TakesSeconds()
        {
            var mesh = ProceduralRock.Create(8, 2); // 1.31M triangles
            var sw = Stopwatch.StartNew();
            var vg = VirtualGeometryBuilder.Build(mesh, new VgMeshBuildSettings(), out string error);
            sw.Stop();
            Object.DestroyImmediate(mesh);
            Assert.IsNotNull(vg, error);
            var rep = vg.Report;
            Debug.Log($"[VGeo] 1.3M build: {sw.ElapsedMilliseconds} ms end-to-end (native {rep.msTotal:F0} ms), " +
                      $"{rep.clusterCount} clusters, {rep.levelCount} levels, {rep.BytesPerSourceTriangle:F1} B/src tri, {rep.BytesPerStoredTriangle:F1} B/stored tri");
            Assert.Less(sw.ElapsedMilliseconds, 10000);
        }
    }

    /// <summary>Vector3Int.GetHashCode collides heavily on small quantised coordinates; mix properly.</summary>
    sealed class QuantizedComparer : IEqualityComparer<Vector3Int>
    {
        public static readonly QuantizedComparer Instance = new QuantizedComparer();
        public bool Equals(Vector3Int a, Vector3Int b) => a.x == b.x && a.y == b.y && a.z == b.z;
        public int GetHashCode(Vector3Int p)
        {
            unchecked
            {
                ulong h = (ulong)(uint)p.x * 0x9E3779B97F4A7C15ul ^ (ulong)(uint)p.y * 0xC2B2AE3D27D4EB4Ful ^ (ulong)(uint)p.z * 0x165667B19E3779F9ul;
                h ^= h >> 29;
                return (int)h ^ (int)(h >> 32);
            }
        }
    }

    /// <summary>long.GetHashCode() is lo ^ hi, which collides massively for (a &lt;&lt; 32 | b) edge keys.</summary>
    sealed class EdgeComparer : IEqualityComparer<long>
    {
        public static readonly EdgeComparer Instance = new EdgeComparer();
        public bool Equals(long a, long b) => a == b;
        public int GetHashCode(long k)
        {
            unchecked
            {
                ulong h = (ulong)k * 0x9E3779B97F4A7C15ul;
                return (int)(h >> 32);
            }
        }
    }

    static class CrackTest
    {
        /// <summary>Counts edges used by exactly one triangle in the cut (by quantised position).</summary>
        public static int OpenEdges(VgMeshReader r, in VgLodView view, out int triangles, bool[] resident = null)
        {
            var clusters = new List<int>();
            VgLodCut.Select(r, Matrix4x4.identity, view, clusters, resident);

            var ids = new Dictionary<Vector3Int, int>(QuantizedComparer.Instance);
            var edges = new Dictionary<long, int>(EdgeComparer.Instance);
            var pos = new List<Vector3Int>();
            var idx = new List<int>();
            triangles = 0;
            foreach (int c in clusters)
            {
                r.DecodeClusterQuantized(c, pos, idx);
                triangles += idx.Count / 3;
                for (int i = 0; i < idx.Count; i += 3)
                {
                    for (int e = 0; e < 3; ++e)
                    {
                        int a = Id(ids, pos[idx[i + e]]), b = Id(ids, pos[idx[i + (e + 1) % 3]]);
                        if (a == b)
                            continue;
                        long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                        edges.TryGetValue(key, out int n);
                        edges[key] = n + 1;
                    }
                }
            }
            int open = 0;
            foreach (var n in edges.Values)
                if (n == 1)
                    open++;
            return open;
        }

        static int Id(Dictionary<Vector3Int, int> ids, Vector3Int p)
        {
            if (!ids.TryGetValue(p, out int id))
                ids.Add(p, id = ids.Count);
            return id;
        }

        /// <summary>Makes a resident set upward-closed: a page is only resident if all its dependencies are.</summary>
        public static void CloseUpward(VgMeshReader r, bool[] resident)
        {
            // dependencies point to coarser pages, which come first; iterate to a fixed point
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int p = 0; p < r.Pages.Length; ++p)
                {
                    if (!resident[p])
                        continue;
                    var page = r.Pages[p];
                    for (uint d = 0; d < page.depsCount; ++d)
                        if (!resident[r.PageDependencies[page.depsOffset + d]])
                        {
                            resident[p] = false;
                            changed = true;
                            break;
                        }
                }
            }
        }
    }
}

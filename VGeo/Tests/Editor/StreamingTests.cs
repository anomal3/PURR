using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using VGeo.Editor;
using UnityEditor;
using UnityEngine;

namespace VGeo.Tests
{
    /// <summary>
    /// M7 acceptance tests: page format v2 compression, the residency manager's invariants under
    /// random feedback (upward closure keeps every CPU LOD cut crack-free), streamed rendering
    /// converging to the all-resident image, root pages alone rendering without holes, a pool too
    /// small for the view settling without thrashing, and page files read from import artifacts.
    /// </summary>
    public class StreamingTests
    {
        [OneTimeSetUp]
        public void RequireNativeBuilder()
        {
            if (!NativeBuilder.IsAvailable)
                Assert.Ignore($"Native builder unavailable: {NativeBuilder.LoadError}");
        }

        static VirtualGeometryMesh Build(Mesh mesh, VgMeshBuildSettings settings = null)
        {
            var vg = VirtualGeometryBuilder.Build(mesh, settings ?? new VgMeshBuildSettings(), out string error);
            Assert.IsNotNull(vg, error);
            return vg;
        }

        [Test]
        public void Compression_V2_SizeIndicesAndTangents()
        {
            var mesh = ProceduralRock.Create(7, 5);
            var vg = Build(mesh);
            var noTangents = Build(mesh, new VgMeshBuildSettings { keepTangents = false });
            var r = vg.Reader;

            // index stream: anchor word + per triangle (base, delta, delta)
            long indexBits = 0, triangles = 0;
            foreach (var c in r.Clusters)
            {
                indexBits += 32 + c.TriangleCount * (c.IndexBaseBits + 2 * c.IndexDeltaBits);
                triangles += c.TriangleCount;
            }
            float bitsPerTriangle = (float)indexBits / triangles;

            // tangents: angle around the decoded normal; compare with the source tangent projected
            // onto that normal's plane (vertices on UV seams: best of the coincident source vertices)
            double scale = System.Math.Pow(2.0, r.Header.positionPrecision);
            var sourceByPosition = new Dictionary<Vector3Int, List<int>>(QuantizedComparer.Instance);
            var positions = mesh.vertices;
            var tangents = mesh.tangents;
            for (int v = 0; v < positions.Length; ++v)
            {
                var q = new Vector3Int((int)System.Math.Floor(positions[v].x * scale + 0.5), (int)System.Math.Floor(positions[v].y * scale + 0.5), (int)System.Math.Floor(positions[v].z * scale + 0.5));
                if (!sourceByPosition.TryGetValue(q, out var list))
                    sourceByPosition.Add(q, list = new List<int>());
                list.Add(v);
            }
            var decoded = new List<VgMeshReader.DecodedVertex>();
            var tris = new List<int>();
            double sum = 0, max = 0;
            int count = 0, signMismatch = 0;
            for (int c = 0; c < r.Clusters.Length; ++c)
            {
                if (!r.Clusters[c].IsSourceCluster)
                    continue;
                r.DecodeCluster(c, decoded, tris);
                foreach (var d in decoded)
                {
                    var q = new Vector3Int(Mathf.RoundToInt((float)(d.position.x * scale)), Mathf.RoundToInt((float)(d.position.y * scale)), Mathf.RoundToInt((float)(d.position.z * scale)));
                    if (!sourceByPosition.TryGetValue(q, out var candidates))
                        continue;
                    double best = 180;
                    bool signOk = false;
                    foreach (int v in candidates)
                    {
                        Vector3 t = tangents[v];
                        Vector3 projected = (t - d.normal * Vector3.Dot(d.normal, t)).normalized;
                        double angle = Vector3.Angle(projected, d.tangent);
                        if (angle < best)
                        {
                            best = angle;
                            signOk = Mathf.Sign(tangents[v].w) == Mathf.Sign(d.tangent.w);
                        }
                    }
                    sum += best;
                    max = System.Math.Max(max, best);
                    count++;
                    if (!signOk)
                        signMismatch++;
                }
            }
            Object.DestroyImmediate(mesh);

            Debug.Log($"[VGeo] format v2, 327K rock: {vg.Report.BytesPerSourceTriangle:F2} B/src tri with tangents, {noTangents.Report.BytesPerSourceTriangle:F2} without; " +
                      $"index {bitsPerTriangle:F2} bits/tri; tangent angle error mean {sum / count:F3} deg, max {max:F3} deg over {count} vertices, sign mismatches {signMismatch}");
            Assert.Less(vg.Report.BytesPerSourceTriangle, 18.2f, "B/source triangle with tangents (v1: 21.8)");
            Assert.Less(noTangents.Report.BytesPerSourceTriangle, 16.6f, "B/source triangle without tangents (v1: 19.0)");
            Assert.Less(bitsPerTriangle, 15f, "index bits per triangle (v1: 21)");
            Assert.Greater(count, 100000);
            Assert.Less(sum / count, 0.5, "mean tangent error (degrees)");
            Assert.Less(max, 1.5, "max tangent error (degrees): half an 8-bit angle step plus normal quantisation");
            Assert.AreEqual(0, signMismatch, "bitangent sign");
        }

        [Test]
        public void Residency_KeepsInvariants_UnderRandomFeedback()
        {
            var mesh = ProceduralRock.Create(6, 3);
            var r = Build(mesh).Reader;
            Object.DestroyImmediate(mesh);

            // two copies of the mesh: global pages [0, n) and [n, 2n)
            int n = r.Pages.Length;
            var depsStart = new int[2 * n];
            var depsCount = new int[2 * n];
            var deps = new List<int>();
            var pinned = new bool[2 * n];
            for (int m = 0; m < 2; ++m)
                for (int p = 0; p < n; ++p)
                {
                    int g = m * n + p;
                    depsStart[g] = deps.Count;
                    depsCount[g] = (int)r.Pages[p].depsCount;
                    for (uint d = 0; d < r.Pages[p].depsCount; ++d)
                        deps.Add(m * n + (int)r.PageDependencies[r.Pages[p].depsOffset + d]);
                    pinned[g] = p < r.Header.rootPageCount;
                }

            var rng = new System.Random(7);
            var residency = new VgPageResidency();
            const int slots = 6;
            residency.Reset(2 * n, slots, depsStart, depsCount, deps.ToArray(), pinned);
            var loading = new List<int>();
            var loads = new List<int>();
            var evicted = new List<int>();
            var view = new VgLodView { position = r.LocalBounds.center + Vector3.back * r.Header.boundsRadius * 0.7f, projScale = 1.732f, screenHeight = 2160, nearPlane = 0.01f, thresholdPixels = 0.5f };
            int committed = 0, evictions = 0, cutsChecked = 0;
            for (uint frame = 1; frame <= 600; ++frame)
            {
                int reports = rng.Next(0, 16);
                for (int k = 0; k < reports; ++k)
                    residency.AddFeedback(rng.Next(2 * n), (float)(rng.NextDouble() * 20.0), frame);

                loads.Clear();
                evicted.Clear();
                residency.Schedule(frame, rng.Next(0, 5), loads, evicted);
                loading.AddRange(loads);
                evictions += evicted.Count;
                Assert.IsNull(residency.Validate(), $"frame {frame} after Schedule");

                for (int i = loading.Count - 1; i >= 0; --i)
                {
                    int page = loading[i];
                    double roll = rng.NextDouble();
                    if (roll < 0.05)
                    {
                        var cancelled = new List<int>();
                        residency.CancelLoad(page, cancelled);
                        loading.RemoveAll(cancelled.Contains);
                        i = System.Math.Min(i, loading.Count);
                    }
                    else if (roll < 0.6 && residency.CanCommit(page))
                    {
                        residency.Commit(page);
                        loading.RemoveAt(i);
                        committed++;
                    }
                }
                Assert.IsNull(residency.Validate(), $"frame {frame} after commits");
                Assert.LessOrEqual(residency.ResidentCount + residency.LoadingCount, slots);

                // the resident set of each copy must give a crack-free cut
                if (frame % 50 == 0)
                {
                    for (int m = 0; m < 2; ++m)
                    {
                        var resident = new bool[n];
                        for (int p = 0; p < n; ++p)
                        {
                            var st = residency.StateOf(m * n + p);
                            resident[p] = st == VgPageResidency.State.Resident || st == VgPageResidency.State.Pinned;
                        }
                        Assert.AreEqual(0, CrackTest.OpenEdges(r, view, out _, resident), $"crack at frame {frame}, mesh copy {m}");
                        cutsChecked++;
                    }
                }
            }
            Debug.Log($"[VGeo] residency fuzz: {n} pages x 2, {slots} slots, 600 frames: {committed} commits, {evictions} evictions, {cutsChecked} crack-free cuts");
            Assert.Greater(committed, 50);
            Assert.Greater(evictions, 10);

            // with room for everything, a request for the finest page brings its whole ancestry
            residency.Reset(2 * n, 2 * n, depsStart, depsCount, deps.ToArray(), pinned);
            loads.Clear();
            residency.AddFeedback(n - 1, 5f, 1);
            residency.Schedule(1, 1000, loads, null);
            foreach (int page in loads)
                for (int i = depsStart[page]; i < depsStart[page] + depsCount[page]; ++i)
                    Assert.AreNotEqual(VgPageResidency.State.Absent, residency.StateOf(deps[i]), "a load started before its dependency");
            Assert.Contains(n - 1, loads);
            // commit parents first
            var order = loads.OrderBy(p => p).ToList();
            foreach (int page in order)
                residency.Commit(page);
            Assert.IsNull(residency.Validate());
        }

        [Test]
        public void Streaming_ConvergesToAllResident_RootsHaveNoHoles_SmallPoolSettles()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.AddRock(Vector3.zero, 1f);
            rig.AddRock(new Vector3(1.6f, 0f, 3f), 1.3f);
            rig.AddRock(new Vector3(-1.8f, 0f, 6f), 1.6f);
            rig.LookFrom(new Vector3(0.4f, 0.6f, -2.4f), new Vector3(0f, 0.2f, 2f));
            var s = VirtualGeometrySettings.Active;
            s.occlusionCulling = false;

            s.streaming = false;
            var reference = rig.Render(4);
            var noise = rig.Render(4);
            var (floor, _) = VgRenderRig.Compare(reference, noise, 24);

            s.streaming = true;
            var rootsOnly = rig.Render(1); // pool rebuilt: nothing but the root pages yet
            var streamed = rig.RenderStreamed(20, out int frames);
            var st = VgWorld.Instance.StreamingStats;

            // a hole shows the background through a rock (a region of large differences); a coarse
            // LOD only moves silhouettes and shading slightly
            var (rootMean, rootBad) = VgRenderRig.Compare(reference, rootsOnly, 48);
            var (mean, bad) = VgRenderRig.Compare(reference, streamed, 24);
            Debug.Log($"[VGeo] streaming: converged after {frames} frames, {st.residentPages} pages resident ({st.residentBytes / 1024} KB of {st.streamableBytes / 1024} KB), " +
                      $"image vs all-resident mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24; root pages only: mean {rootMean:F3}, {rootBad} pixels > 48");
            Assert.Greater(st.residentPages, 0, "nothing was streamed");
            Assert.Less(frames, 12, "streaming did not converge");
            Assert.Less(mean, floor + 0.25, "streamed image differs from the all-resident image");
            Assert.Less(bad, reference.Length / 1000);
            Assert.Less(rootBad, reference.Length / 100, "root pages alone left holes (> 1% pixels off by > 48)");

            // a pool far too small for the view: coarser but complete, and it must settle
            VgWorld.DebugSlotLimit = 3;
            var small = rig.RenderStreamed(30, out int smallFrames);
            st = VgWorld.Instance.StreamingStats;
            var extra = rig.Render(3);
            var st2 = VgWorld.Instance.StreamingStats;
            var (smallMean, smallBad) = VgRenderRig.Compare(reference, small, 48);
            Debug.Log($"[VGeo] 3-slot pool: settled after {smallFrames} frames, saturated {st.saturated}, {st.residentPages} resident, evictions {st.totalEvictions}; mean {smallMean:F3}, {smallBad} pixels > 48");
            Assert.Less(smallFrames, 30, "a saturated pool keeps thrashing");
            Assert.IsTrue(st.saturated || st2.saturated, "3 slots should not hold this view");
            Assert.AreEqual(st.totalEvictions, st2.totalEvictions, "evictions continued after settling");
            Assert.Less(smallBad, reference.Length / 100, "small pool left holes");
        }

        [Test]
        public void PageFile_MatchesEmbeddedBuild_AndStreamsFromDisk()
        {
            VgRenderRig.RequireHdrp();
            const string folder = "Assets/VGeoTestTemp";
            string path = folder + "/StreamRock.vgmesh";
            Directory.CreateDirectory(folder);
            try
            {
                VirtualGeometryImporter.CreateProceduralRock(path, 5, 21);
                var imported = AssetDatabase.LoadAllAssetsAtPath(path).OfType<VirtualGeometryMesh>().FirstOrDefault();
                Assert.IsNotNull(imported, "import failed");
                Assert.IsTrue(imported.HasExternalPages, "pages should live in the artifact side file");
                string file = imported.ResolvePageFile();
                Assert.IsNotNull(file, "page file not found in the import artifact");
                var h = imported.ResidentReader.Header;
                Assert.AreEqual((int)h.streamDataOffset, imported.Blob.Length, "asset keeps only the resident prefix");

                var rock = ProceduralRock.Create(5, 21);
                var embedded = Build(rock);
                Object.DestroyImmediate(rock);
                var joined = imported.Blob.Concat(File.ReadAllBytes(file)).ToArray();
                CollectionAssert.AreEqual(embedded.Blob, joined, "prefix + page file != embedded build");

                using var rig = new VgRenderRig();
                rig.AddRock(Vector3.zero, 1f, imported);
                rig.LookFrom(new Vector3(0.3f, 0.4f, -1.6f), Vector3.zero);
                VirtualGeometrySettings.Active.streaming = true;
                rig.RenderStreamed(20, out int frames);
                var st = VgWorld.Instance.StreamingStats;
                int fromFile = 0;
                for (int p = (int)h.rootPageCount; p < h.pageCount; ++p)
                    if (VgWorld.Instance.DebugPageState(imported, p) == VgPageResidency.State.Resident)
                        fromFile++;
                Debug.Log($"[VGeo] page file: {new FileInfo(file).Length / 1024} KB, {fromFile} pages streamed from disk in {frames} frames");
                Assert.Greater(fromFile, 0, "no page was read from the page file");
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}

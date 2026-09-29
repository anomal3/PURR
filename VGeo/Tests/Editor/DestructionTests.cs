using System.Collections.Generic;
using NUnit.Framework;
using VGeo.Editor;
using UnityEngine;

namespace VGeo.Tests
{
    /// <summary>M9: Voronoi fracture and destructible virtual geometry.</summary>
    public class DestructionTests
    {
        [Test]
        public void Fracture_PiecesAreClosed_AndPreserveVolume()
        {
            var rock = ProceduralRock.Create(6, 3);
            try
            {
                float sourceVolume = VgFracture.Volume(rock);
                Assert.Greater(sourceVolume, 0f, "outward faces have positive volume");
                Assert.AreEqual(0, VgFracture.OpenEdges(rock), "the source rock is closed");

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var pieces = VgFracture.Fracture(rock, new VgFracture.Settings { pieces = 16, seed = 7, capUvScale = 1f }, out string warning);
                double ms = sw.Elapsed.TotalMilliseconds;
                Assert.IsNull(warning, warning);
                Assert.GreaterOrEqual(pieces.Count, 12, "most Voronoi cells inside the bounds intersect the rock");

                float sum = 0f;
                int tris = 0, capTris = 0, worstOpen = 0;
                foreach (var p in pieces)
                {
                    int open = VgFracture.OpenEdges(p.mesh);
                    worstOpen = Mathf.Max(worstOpen, open);
                    Assert.Greater(p.volume, 0f, $"{p.mesh.name} is inside out");
                    Assert.AreEqual(p.volume, VgFracture.Volume(p.mesh), Mathf.Abs(p.volume) * 1e-3f + 1e-7f);
                    sum += p.volume;
                    for (int s = 0; s < p.mesh.subMeshCount; ++s)
                        tris += p.mesh.GetTriangles(s).Length / 3;
                    capTris += p.mesh.GetTriangles(p.mesh.subMeshCount - 1).Length / 3;
                }
                Debug.Log($"[VGeo] fracture: {pieces.Count} pieces of a {rock.triangles.Length / 3}-triangle rock in {ms:F0} ms, {tris} triangles ({capTris} cap), volume {sum:F5} vs {sourceVolume:F5}, open edges {worstOpen}");
                Assert.AreEqual(0, worstOpen, "every piece is closed");
                Assert.AreEqual(sourceVolume, sum, sourceVolume * 1e-3f, "the pieces fill the source exactly");
                foreach (var p in pieces)
                    Object.DestroyImmediate(p.mesh);
            }
            finally
            {
                Object.DestroyImmediate(rock);
            }
        }

        internal static VirtualGeometryFracture BuildFracture(Mesh rock, int pieces, int seed, List<Object> owned)
        {
            var result = VgFracture.Fracture(rock, new VgFracture.Settings { pieces = pieces, seed = seed, capUvScale = 1f }, out string warning);
            Assert.IsNull(warning, warning);
            var list = new List<VirtualGeometryFracture.Piece>();
            foreach (var p in result)
            {
                var vg = VirtualGeometryBuilder.Build(p.mesh, new VgMeshBuildSettings { pageFile = false }, out string error);
                Assert.IsNotNull(vg, error);
                var collider = VgFracture.ColliderMesh(p.mesh, vg, 64);
                owned.Add(vg);
                owned.Add(collider);
                owned.Add(p.mesh);
                list.Add(new VirtualGeometryFracture.Piece { mesh = vg, collider = collider, center = p.center, volume = p.volume });
            }
            var asset = ScriptableObject.CreateInstance<VirtualGeometryFracture>();
            asset.Init(list.ToArray(), rock.subMeshCount, VgFracture.Volume(rock), 0, 0, 0, 0);
            owned.Add(asset);
            return asset;
        }

        [Test]
        public void Destructible_BrokenAtRest_RendersLikeIntact()
        {
            VgRenderRig.RequireHdrp();
            var owned = new List<Object>();
            using var rig = new VgRenderRig(640, 360);
            try
            {
                var fracture = BuildFracture(rig.SourceMesh, 12, 3, owned);
                var rock = rig.AddRock(Vector3.zero, 1f);
                var destructible = rock.gameObject.AddComponent<VirtualGeometryDestructible>();
                destructible.Fracture = fracture;
                destructible.InteriorMaterial = VgRenderRig.NewLit(new Color(1f, 0f, 1f)); // magenta: any visible crack shows
                owned.Add(destructible.InteriorMaterial);
                rig.LookFrom(new Vector3(0.6f, 0.5f, -2.2f), Vector3.zero);

                destructible.Break(rock.transform.position, 0f);
                Assert.IsTrue(destructible.IsBroken);
                Assert.AreEqual(fracture.Pieces.Length, destructible.Pieces.Count);
                Assert.IsFalse(rock.enabled, "the intact instance is replaced");
                foreach (var p in destructible.Pieces)
                    p.GetComponent<Rigidbody>().isKinematic = true; // at rest for the comparison
                void ShowIntact(bool intact)
                {
                    rock.enabled = intact;
                    foreach (var p in destructible.Pieces)
                        p.SetActive(!intact);
                }

                var results = new List<string>();
                foreach (float distance in new[] { 1f, 4f, 12f })
                {
                    rig.LookFrom(new Vector3(0.6f, 0.5f, -2.2f) * distance, Vector3.zero);
                    ShowIntact(true);
                    var intact = rig.Render(3);
                    ShowIntact(false);
                    var broken = rig.Render(3);
                    rig.Save(intact, $"destruct_intact_{distance}");
                    rig.Save(broken, $"destruct_broken_{distance}");
                    var cmp = VgRenderRig.Compare(intact, broken, 48);
                    results.Add($"x{distance}: {cmp.above} px > 48 (mean {cmp.mean:F2})");
                    Assert.Less(cmp.above, 200, $"at x{distance} the pieces must render like the intact rock (no cracks)");
                }
                Debug.Log($"[VGeo] destructible at rest vs intact: {string.Join(", ", results)}; break {destructible.LastBreakMs:F2} ms for {destructible.Pieces.Count} pieces");
            }
            finally
            {
                foreach (var o in owned)
                    if (o != null)
                        Object.DestroyImmediate(o);
            }
        }

        [Test]
        public void Destructible_PiecesFallOnTheGround_AsMovingInstances()
        {
            VgRenderRig.RequireHdrp();
            var owned = new List<Object>();
            var savedMode = Physics.simulationMode;
            using var rig = new VgRenderRig(640, 360);
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                var fracture = BuildFracture(rig.SourceMesh, 10, 5, owned);
                var ground = rig.AddGround(20f);
                var box = ground.GetComponent<BoxCollider>();
                box.size = new Vector3(1f, 20f, 1f); // 2 m thick below the same top
                box.center = new Vector3(0f, -9.5f, 0f);
                var rock = rig.AddRock(new Vector3(0f, 1.5f, 0f), 1f);
                var destructible = rock.gameObject.AddComponent<VirtualGeometryDestructible>();
                destructible.Fracture = fracture;
                rig.LookFrom(new Vector3(1.5f, 2f, -5f), new Vector3(0f, 0.5f, 0f));
                rig.Render(3);

                destructible.Break(rock.transform.position + Vector3.down * 0.3f, 2f);
                float startY = 0f;
                foreach (var p in destructible.Pieces)
                    startY += p.transform.position.y;
                int maxMoving = 0;
                for (int step = 0; step < 150; ++step)
                {
                    Physics.Simulate(1f / 50f);
                    rig.Render(1);
                    maxMoving = Mathf.Max(maxMoving, VgWorld.Instance.MovingInstanceCount);
                }
                float endY = 0f, lowest = float.MaxValue;
                foreach (var p in destructible.Pieces)
                {
                    endY += p.transform.position.y;
                    foreach (var r in p.GetComponents<VirtualGeometryRenderer>())
                        Assert.IsTrue(r.IsRegistered);
                    lowest = Mathf.Min(lowest, p.GetComponent<Collider>().bounds.min.y);
                }
                var image = rig.Render(3);
                rig.Save(image, "destruct_fallen");
                int restingMoving = VgWorld.Instance.MovingInstanceCount;
                float groundY = VgRenderRig.Origin.y - 0.5f; // top of the rig ground
                Debug.Log($"[VGeo] destructible physics: {destructible.Pieces.Count} pieces fell {(startY - endY) / destructible.Pieces.Count:F2} m on average, lowest collider {lowest - groundY:F3} m above the ground; up to {maxMoving} moving instances, {restingMoving} after settling");
                Assert.Greater(startY - endY, 0.5f * destructible.Pieces.Count, "the pieces fall");
                Assert.Greater(lowest, groundY - 0.05f, "the pieces rest on the ground (convex colliders)");
                Assert.GreaterOrEqual(maxMoving, destructible.Pieces.Count / 2, "falling pieces are moving instances (object motion vectors)");
            }
            finally
            {
                Physics.simulationMode = savedMode;
                foreach (var o in owned)
                    if (o != null)
                        Object.DestroyImmediate(o);
            }
        }
    }
}

using NUnit.Framework;
using VGeo.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Tests
{
    /// <summary>
    /// M10: Shader Graph materials through generated VG variants (pulled passes, visibility-buffer
    /// resolve) and sorted transparent instances. The test graphs colour the surface with the
    /// object-space position, so a wrong object matrix shows directly.
    /// </summary>
    public class ShaderGraphTests
    {
        static readonly string k_Assets = VGeo.Editor.VgPackagePaths.AssetRoot + "/Tests/Editor/Assets/";

        static Material GraphMaterial(string graph)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(k_Assets + graph + ".shadergraph");
            Assert.IsNotNull(shader, graph);
            var variant = VgShaderVariantGenerator.GetOrCreate(shader, out string error);
            Assert.IsNotNull(variant, $"VG variant of {graph}: {error}");
            var m = new Material(shader) { hideFlags = HideFlags.DontSave };
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        // the rig's rock with `material` on every slot: MeshRenderer reference, then the same object as VG
        static (Color32[] reference, VirtualGeometryRenderer vg, MeshRenderer mr) Reference(VgRenderRig rig, Material material, Vector3 offset, Vector3 scale, Quaternion rotation)
        {
            var mr = rig.AddMeshRock(offset, 1f);
            mr.transform.localScale = scale;
            mr.transform.rotation = rotation;
            mr.sharedMaterials = new[] { material, material };
            var reference = rig.Render(2);
            var vg = mr.gameObject.AddComponent<VirtualGeometryRenderer>();
            vg.SharedMaterials = mr.sharedMaterials;
            vg.Mesh = rig.Mesh;
            return (reference, vg, mr);
        }

        [Test]
        public void ObjectSpaceGraph_Pulled_MatchesMeshRenderer()
        {
            VgRenderRig.RequireHdrp();
            var material = GraphMaterial("VgTestObjectSpaceUnlit");
            try
            {
                using var rig = new VgRenderRig(640, 360);
                rig.LookFrom(new Vector3(0.4f, 1.2f, -2.2f), new Vector3(0f, 0.5f, 0f));
                var (reference, vg, _) = Reference(rig, material, new Vector3(0f, 0.5f, 0f), new Vector3(0.9f, 0.6f, 1.2f), Quaternion.Euler(20f, 50f, 10f));

                var s = VirtualGeometrySettings.Active;
                s.pulledMaterials = true;
                var pulled = rig.Render(2);
                s.pulledMaterials = false; // the vertex expansion draws world-space vertices: identity object matrix
                var expanded = rig.Render(2);

                rig.Save(reference, "sg_objectspace_meshrenderer");
                rig.Save(pulled, "sg_objectspace_pulled");
                rig.Save(expanded, "sg_objectspace_expansion");
                var p = VgRenderRig.Compare(pulled, reference, 24);
                var e = VgRenderRig.Compare(expanded, reference, 24);
                Debug.Log($"[VGeo] object-space graph: pulled {p.above} px > 24 (mean {p.mean:F2}), expansion {e.above} px > 24 (mean {e.mean:F2}); coverage {VgRenderRig.Coverage(reference)}");
                Assert.Greater(e.above, 2000, "the expansion loses the object matrix (the test would not see a wrong one)");
                Assert.Less(p.above, 200, "pulled passes evaluate the graph with the instance's object matrix");
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void LitGraph_VisibilityBufferResolve_MatchesMeshRenderer()
        {
            VgRenderRig.RequireHdrp();
            var material = GraphMaterial("VgTestObjectSpaceLit");
            try
            {
                using var rig = new VgRenderRig(640, 360);
                rig.LookFrom(new Vector3(0.4f, 1.2f, -2.2f), new Vector3(0f, 0.5f, 0f));
                // mirrored (negative scale): winding, tangent sign and front faces of the resolve
                var (reference, vg, _) = Reference(rig, material, new Vector3(0f, 0.5f, 0f), new Vector3(-0.9f, 0.7f, 1.1f), Quaternion.Euler(0f, 35f, 0f));

                var s = VirtualGeometrySettings.Active;
                s.pulledMaterials = true;
                s.visibilityBuffer = true;
                var resolved = rig.Render(3);
                var world = VgWorld.Instance;
                Assert.IsTrue(world.DescribeBins().Contains("resolve:graph"), "the graph's bin uses the Shader Graph resolve: " + world.DescribeBins());
                s.visibilityBuffer = false;
                var pulled = rig.Render(2);

                rig.Save(reference, "sg_lit_meshrenderer");
                rig.Save(resolved, "sg_lit_resolve");
                rig.Save(pulled, "sg_lit_pulled");
                var r = VgRenderRig.Compare(resolved, reference, 24);
                var p = VgRenderRig.Compare(pulled, reference, 24);
                Debug.Log($"[VGeo] Lit graph: resolve {r.above} px > 24 (mean {r.mean:F2}), pulled {p.above} px > 24 (mean {p.mean:F2}); coverage {VgRenderRig.Coverage(reference)}");
                Assert.Less(r.above, 200, "visibility-buffer resolve of the graph");
                Assert.Less(p.above, 200, "pulled GBuffer pass of the graph");
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void TransparentInstances_SortLikeMeshRenderers()
        {
            VgRenderRig.RequireHdrp();
            var red = Transparent(new Color(1f, 0.1f, 0.1f, 0.5f));
            var blue = Transparent(new Color(0.1f, 0.2f, 1f, 0.5f));
            try
            {
                using var rig = new VgRenderRig(640, 360);
                // two overlapping rocks along the view direction, seen from both sides
                var a = rig.AddMeshRock(new Vector3(0f, 0.5f, -0.35f), 0.7f);
                var b = rig.AddMeshRock(new Vector3(0.15f, 0.55f, 0.35f), 0.7f);
                a.sharedMaterials = new[] { red, red };
                b.sharedMaterials = new[] { blue, blue };
                var views = new[] { new Vector3(0.1f, 0.9f, -2.4f), new Vector3(-0.1f, 0.9f, 2.4f) };
                var references = new Color32[2][];
                for (int v = 0; v < 2; ++v)
                {
                    rig.LookFrom(views[v], new Vector3(0.05f, 0.5f, 0f));
                    references[v] = rig.Render(2);
                }
                foreach (var mr in new[] { a, b })
                {
                    var vg = mr.gameObject.AddComponent<VirtualGeometryRenderer>();
                    vg.SharedMaterials = mr.sharedMaterials;
                    vg.Mesh = rig.Mesh;
                }
                for (int v = 0; v < 2; ++v)
                {
                    rig.LookFrom(views[v], new Vector3(0.05f, 0.5f, 0f));
                    var image = rig.Render(2);
                    rig.Save(references[v], $"transparent_{v}_meshrenderer");
                    rig.Save(image, $"transparent_{v}_vg");
                    var d = VgRenderRig.Compare(image, references[v], 24);
                    Debug.Log($"[VGeo] transparent view {v}: VG vs MeshRenderer {d.above} px > 24 (mean {d.mean:F2}); coverage {VgRenderRig.Coverage(references[v])}");
                    Assert.Less(d.above, 400, $"view {v}: the nearer rock blends over the farther one like with MeshRenderers");
                }
            }
            finally
            {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
            }
        }

        static Material Transparent(Color color)
        {
            var m = VgRenderRig.NewLit(color);
            m.hideFlags = HideFlags.DontSave;
            m.SetFloat("_SurfaceType", 1f); // transparent, alpha blend
            m.SetFloat("_BlendMode", 0f);
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        [Test]
        public void Patch_WithoutPasses_ReportsAnError()
        {
            var text = VgShaderVariantGenerator.Patch("Shader \"X\" { SubShader { Tags { } } }", "X", out string error);
            Assert.IsNull(text);
            Assert.IsNotEmpty(error);
        }
    }
}

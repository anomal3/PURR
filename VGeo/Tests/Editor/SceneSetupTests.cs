using System.IO;
using System.Linq;
using NUnit.Framework;
using VGeo.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VGeo.Tests
{
    // M14: Scene Setup audit (classification), renderer-level convert -> revert round trip, presets.
    public class SceneSetupTests
    {
        const string k_Folder = "Assets/VGeoSceneSetupTests";

        [SetUp]
        public void OpenEmptyScene() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        [TearDown]
        public void Cleanup()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (AssetDatabase.IsValidFolder(k_Folder))
                AssetDatabase.DeleteAsset(k_Folder);
        }

        static MeshRenderer Renderer(string name, Mesh mesh, params Material[] materials)
        {
            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = materials;
            return mr;
        }

        [Test]
        public void Audit_ClassifiesRenderersAndMaterials()
        {
            VgRenderRig.RequireHdrp();
            var lit = VgRenderRig.NewLit(Color.gray);
            var glass = VgRenderRig.NewLit(new Color(1f, 1f, 1f, 0.3f));
            glass.SetFloat("_SurfaceType", 1f);
            UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(glass);
            var memoryMesh = ProceduralRock.Create(3, 1);
            try
            {
                Renderer("in-memory", memoryMesh, lit, lit);
                var disabled = Renderer("disabled", memoryMesh, lit, lit);
                disabled.enabled = false;
                var lod0 = Renderer("lod0", memoryMesh, lit, lit);
                var lod1 = Renderer("lod1", memoryMesh, lit, lit);
                var group = new GameObject("group").AddComponent<LODGroup>();
                lod0.transform.parent = group.transform;
                lod1.transform.parent = group.transform;
                group.SetLODs(new[] { new LOD(0.5f, new Renderer[] { lod0 }), new LOD(0.1f, new Renderer[] { lod1 }) });
                new GameObject("skinned").AddComponent<SkinnedMeshRenderer>();

                var audit = VgSceneAudit.Scan();
                VgAuditEntry Find(string n) => audit.Single(e => e.name == n);
                StringAssert.Contains("not a project asset", Find("in-memory").reason);
                Assert.AreEqual(VgAuditStatus.Skipped, Find("in-memory").status);
                StringAssert.Contains("coarser LOD", Find("lod1").reason);
                Assert.AreEqual(VgAuditStatus.Skipped, Find("skinned").status);
                Assert.AreEqual(ProceduralRockTriangles(memoryMesh), Find("in-memory").triangles);

                Assert.AreEqual(VgMaterialPath.Resolve, VgSceneAudit.Classify(lit));
                Assert.AreEqual(VgMaterialPath.Transparent, VgSceneAudit.Classify(glass));
                Assert.AreEqual(VgMaterialPath.None, VgSceneAudit.Classify(null));
            }
            finally
            {
                Object.DestroyImmediate(lit);
                Object.DestroyImmediate(glass);
                Object.DestroyImmediate(memoryMesh);
            }
        }

        static long ProceduralRockTriangles(Mesh m) => VgSceneAudit.Triangles(m);

        [Test]
        public void ConvertRenderers_ThenRevert_RestoresTheScene()
        {
            VgRenderRig.RequireHdrp();
            Directory.CreateDirectory(k_Folder);
            var mesh = ProceduralRock.Create(4, 3);
            AssetDatabase.CreateAsset(mesh, k_Folder + "/SetupRock.asset");
            var lit = VgRenderRig.NewLit(Color.gray);
            AssetDatabase.CreateAsset(lit, k_Folder + "/SetupRock.mat");
            var a = Renderer("rock a", mesh, lit, lit);
            var b = Renderer("rock b", mesh, lit, lit);
            var child = Renderer("child of a", mesh, lit, lit);
            child.transform.parent = a.transform;

            int converted = VirtualGeometryConverter.ConvertRenderers(new[] { a, b }, out var skipped);
            Assert.AreEqual(2, converted, string.Join(", ", skipped));
            Assert.IsFalse(a.enabled);
            Assert.IsNotNull(a.GetComponent<VirtualGeometryRenderer>());
            Assert.IsNotNull(a.GetComponent<VirtualGeometryRenderer>().Mesh, "virtual geometry mesh built from the asset");
            Assert.IsNull(child.GetComponent<VirtualGeometryRenderer>(), "exactly the given renderers, not their children");
            Assert.IsTrue(child.enabled);

            var audit = VgSceneAudit.Scan();
            Assert.AreEqual(VgAuditStatus.VirtualGeometry, audit.Single(e => e.name == "rock a").status);
            Assert.AreEqual(VgAuditStatus.Convertible, audit.Single(e => e.name == "child of a").status);

            int reverted = VirtualGeometryConverter.RevertRenderers(new[] { a.GetComponent<VirtualGeometryRenderer>(), b.GetComponent<VirtualGeometryRenderer>() });
            Assert.AreEqual(2, reverted);
            Assert.IsTrue(a.enabled && b.enabled && child.enabled);
            Assert.IsNull(a.GetComponent<VirtualGeometryRenderer>());
            Assert.IsNull(b.GetComponent<VirtualGeometryRenderer>());
        }

        [Test]
        public void FoliageLodGroup_ConvertsEveryLod_AndRevertsAsAGroup()
        {
            VgRenderRig.RequireHdrp();
            Directory.CreateDirectory(k_Folder);
            var fine = ProceduralRock.Create(4, 5);
            var coarse = ProceduralRock.Create(2, 5);
            AssetDatabase.CreateAsset(fine, k_Folder + "/LeafFine.asset");
            AssetDatabase.CreateAsset(coarse, k_Folder + "/LeafCoarse.asset");
            var leaves = VgRenderRig.NewLit(Color.green);
            leaves.SetFloat("_AlphaCutoffEnable", 1f);
            UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(leaves);
            AssetDatabase.CreateAsset(leaves, k_Folder + "/Leaves.mat");
            var lod0 = Renderer("leaves lod0", fine, leaves, leaves);
            var lod1 = Renderer("leaves lod1", coarse, leaves, leaves);
            var group = new GameObject("shrub").AddComponent<LODGroup>();
            lod0.transform.parent = group.transform;
            lod1.transform.parent = group.transform;
            group.SetLODs(new[] { new LOD(0.3f, new Renderer[] { lod0 }), new LOD(0.05f, new Renderer[] { lod1 }) });
            Assert.IsTrue(VirtualGeometryConverter.UsesDiscreteLods(group), "alpha-tested LOD0");

            // one LOD0 renderer converts the whole group: every LOD is a discrete VG LOD
            int converted = VirtualGeometryConverter.ConvertRenderers(new[] { lod0 }, out var skipped);
            Assert.AreEqual(2, converted, string.Join(", ", skipped));
            Assert.IsNotNull(lod1.GetComponent<VirtualGeometryRenderer>(), "coarser LOD converted too");
            Assert.IsFalse(group.enabled);
            Assert.IsFalse(lod0.enabled || lod1.enabled);
            var discrete = group.GetComponent<VirtualGeometryLodGroup>();
            Assert.IsNotNull(discrete);
            Assert.AreEqual(2, discrete.LinkedCount, "both LODs linked to the group's switch records");
            Assert.AreEqual(1, lod0.GetComponent<VirtualGeometryRenderer>().Mesh.Report.levelCount, "foliage keeps its source clusters");

            // reverting one LOD reverts the group
            int reverted = VirtualGeometryConverter.RevertRenderers(new[] { lod1.GetComponent<VirtualGeometryRenderer>() });
            Assert.AreEqual(2, reverted);
            Assert.IsNull(lod0.GetComponent<VirtualGeometryRenderer>());
            Assert.IsNull(group.GetComponent<VirtualGeometryLodGroup>());
            Assert.IsTrue(group.enabled && lod0.enabled && lod1.enabled);
        }

        [Test]
        public void Presets_ApplyTheirValues()
        {
            var s = VirtualGeometrySettings.Active;
            float error = s.pixelError, shadow = s.shadowTexelError, density = s.densityLodStart;
            int pool = s.streamingPoolMB;
            try
            {
                var type = typeof(VgSceneAudit).Assembly.GetType("VGeo.Editor.VirtualGeometrySettingsEditor");
                var apply = type.GetMethod("Apply", new[] { typeof(VirtualGeometrySettings), typeof(int) });
                apply.Invoke(null, new object[] { s, 2 });
                Assert.AreEqual(2f, s.pixelError);
                Assert.AreEqual(4f, s.shadowTexelError);
                apply.Invoke(null, new object[] { s, 0 });
                Assert.AreEqual(1f, s.pixelError);
                Assert.AreEqual(1024, s.streamingPoolMB);
            }
            finally
            {
                s.pixelError = error;
                s.shadowTexelError = shadow;
                s.densityLodStart = density;
                s.streamingPoolMB = pool;
            }
        }
    }
}

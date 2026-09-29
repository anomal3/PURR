using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Tests
{
    /// <summary>M3 acceptance tests: material capability rules and an image comparison of the
    /// visibility-buffer + material-resolve path against the vertex-expansion path.</summary>
    public class VisibilityBufferTests
    {
        static Material NewLit()
        {
            var m = new Material(Shader.Find("HDRP/Lit"));
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        [Test]
        public void ResolveCapability_FollowsMaterialFeatures()
        {
            if (Shader.Find("HDRP/Lit") == null)
                Assert.Ignore("HDRP not installed");

            var lit = NewLit();
            Assert.IsTrue(VgWorld.IsResolveCapable(lit), "opaque HDRP/Lit");
            Assert.IsFalse(VgWorld.IsDoubleSided(lit));

            var alpha = NewLit();
            alpha.SetFloat("_AlphaCutoffEnable", 1);
            HDMaterial.ValidateMaterial(alpha);
            Assert.IsFalse(VgWorld.IsResolveCapable(alpha), "alpha-tested materials need the programmable raster (expansion path)");

            var transparent = NewLit();
            transparent.SetFloat("_SurfaceType", 1);
            HDMaterial.ValidateMaterial(transparent);
            Assert.IsFalse(VgWorld.IsResolveCapable(transparent), "transparent");

            var twoSided = NewLit();
            twoSided.SetFloat("_DoubleSidedEnable", 1);
            HDMaterial.ValidateMaterial(twoSided);
            Assert.IsTrue(VgWorld.IsResolveCapable(twoSided), "double-sided opaque Lit is resolved");
            Assert.IsTrue(VgWorld.IsDoubleSided(twoSided));

            var unlit = new Material(Shader.Find("HDRP/Unlit"));
            Assert.IsFalse(VgWorld.IsResolveCapable(unlit), "non-Lit shaders keep the expansion path");

            foreach (var m in new[] { lit, alpha, transparent, twoSided, unlit })
                Object.DestroyImmediate(m);
        }

        [Test]
        public void VisibilityBuffer_MatchesExpansion()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.AddRock(Vector3.zero, 1f);
            rig.LookFrom(new Vector3(0.6f, 0.5f, -2.2f), Vector3.zero);
            VirtualGeometrySettings.Active.occlusionCulling = false;

            VirtualGeometrySettings.Active.visibilityBuffer = false;
            int passes0 = VgWorld.Instance.VisibilityPassCount;
            var expansion = rig.Render(4);
            int passes1 = VgWorld.Instance.VisibilityPassCount;
            VirtualGeometrySettings.Active.visibilityBuffer = true;
            var visibility = rig.Render(4);
            int passes2 = VgWorld.Instance.VisibilityPassCount;
            Assert.AreEqual(passes0, passes1, "expansion renders must not run the visibility pass");
            Assert.Greater(passes2, passes1, "the camera did not use the visibility buffer");

            var (mean, bad) = VgRenderRig.Compare(expansion, visibility, 24);
            Debug.Log($"[VGeo] visibility buffer vs expansion: mean |diff| {mean:F3}/255, {bad} of {expansion.Length} pixels differ by > 24");
            Assert.Greater(VgRenderRig.Coverage(visibility), expansion.Length / 10, "nothing rendered");
            Assert.Less(mean, 1.5, "mean difference");
            Assert.Less(bad, expansion.Length / 200, "pixels with large differences (> 0.5%)");
        }
    }
}

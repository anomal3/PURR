using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace VGeo.Tests
{
    /// <summary>
    /// Occlusion culling in URP. Every test renders the same frames with occlusion culling off (twice: the pipeline's own
    /// frame-to-frame noise) and on: the images must be equal, and the counters must show that work was culled. Images of
    /// failed tests: VgUrpRenderRig.ImageFolder.
    /// </summary>
    public class OcclusionUrpTests
    {
        public enum WallKind
        {
            MeshRenderer,
            VirtualGeometry,
        }

        public enum WallMove
        {
            Removed,
            Slides,
        }

        public enum ExpandedMaterial
        {
            /// <summary>One opaque PURR/Lit submesh, one alpha-tested.</summary>
            AlphaTestedSubmesh,
            /// <summary>Universal Render Pipeline/Simple Lit (no resolve shader).</summary>
            SimpleLit,
        }

        const int k_MinCoverage = 50; // an image shows the scene when more than 1 / 50 of it is not background (small boxes, alpha-tested rocks: 4%)
        const int k_SettleFrames = 4; // expansion, visibility buffer, its history, two-phase culling

        // the camera in front of the wall that hides BuildHiddenRocks, and the wall
        static readonly Vector3 k_WallPose = new Vector3(0f, 0.8f, -2f);
        static readonly Vector3 k_WallTarget = new Vector3(0f, 0.8f, 6f);
        static readonly Vector3 k_WallOffset = new Vector3(0f, 1f, 2f);
        static readonly Vector3 k_WallSize = new Vector3(8f, 4f, 0.2f);
        // beside the end of the wall: the same rocks in full view
        static readonly Vector3 k_BesidePose = new Vector3(6.5f, 2f, 3f);
        static readonly Vector3 k_BesideTarget = new Vector3(0f, 0.2f, 8f);

        static VirtualGeometrySettings Settings => VirtualGeometrySettings.Active;

        static void BuildHiddenRocks(VgUrpRenderRig rig, Material[] materials = null)
        {
            rig.AddRock(new Vector3(0f, 0f, 6f), 1.2f, materials);
            rig.AddRock(new Vector3(-1.5f, 0f, 8f), 1.0f, materials);
            rig.AddRock(new Vector3(1.8f, 0f, 7f), 1.1f, materials);
            rig.AddRock(new Vector3(-2.2f, 0.2f, 11f), 1.3f, materials);
            rig.AddRock(new Vector3(0.6f, 1.2f, 10f), 1.0f, materials);
            rig.AddRock(new Vector3(2.6f, 0.9f, 12f), 1.2f, materials);
        }

        static GameObject AddWall(VgUrpRenderRig rig, WallKind kind, Vector3 offset, Vector3 size) =>
            kind == WallKind.MeshRenderer ? rig.AddMeshBox(offset, size) : rig.AddVgBox(offset, size).gameObject;

        static Color32[] Render(VgUrpRenderRig rig, bool occlusion, int frames = k_SettleFrames)
        {
            Settings.occlusionCulling = occlusion;
            return rig.Render(frames);
        }

        /// <summary>Compares the images, logs the numbers and fails with all broken conditions at once (both images saved).</summary>
        static void Verify(VgUrpRenderRig rig, string what, Color32[] off, Color32[] noise, Color32[] on, params (bool ok, string message)[] checks)
        {
            var (floor, noisy) = VgUrpRenderRig.Compare(off, noise, 24);
            var (mean, bad) = VgUrpRenderRig.Compare(off, on, 24);
            string numbers = $"image mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24 (noise {noisy}) of {on.Length}";
            Debug.Log($"[VGeo] {TestContext.CurrentContext.Test.Name}: {what}; {numbers}");

            var errors = new List<string>();
            if (VgUrpRenderRig.Coverage(off) <= off.Length / k_MinCoverage)
                errors.Add("the reference image is empty");
            if (mean >= floor + 0.25)
                errors.Add("occlusion changed the image");
            if (bad - noisy >= on.Length / 1000)
                errors.Add("occlusion changed the image (> 0.1% pixels)");
            foreach (var (ok, message) in checks)
                if (!ok)
                    errors.Add(message);
            if (errors.Count == 0)
                return;
            string name = TestContext.CurrentContext.Test.Name;
            rig.Save(off, name + "_off");
            rig.Save(on, name + "_on");
            Assert.Fail($"{string.Join("; ", errors)}\n{what}; {numbers}\nlast camera: {VgWorld.Instance?.LastVisibilityDecision}; images in {VgUrpRenderRig.ImageFolder}");
        }

        // what the wall hides is on screen without it (the background is black)
        static void RequireVisibleWithout(VgUrpRenderRig rig, GameObject wall)
        {
            wall.SetActive(false);
            var without = Render(rig, false);
            wall.SetActive(true);
            Assert.Greater(VgUrpRenderRig.Coverage(without), without.Length / k_MinCoverage, "test scene: nothing to see without the wall");
        }

        // off, off, on in a static view; everything virtual behind the wall
        static void CheckHiddenBehindWall(VgUrpRenderRig rig, GameObject wall)
        {
            rig.LookFrom(k_WallPose, k_WallTarget);
            RequireVisibleWithout(rig, wall);
            var off = Render(rig, false);
            var noise = Render(rig, false);
            var on = Render(rig, true);
            var (deferred, recovered) = rig.Occlusion;
            Verify(rig, $"deferred {deferred}, recovered {recovered}", off, noise, on,
                (deferred > 0, "virtual geometry behind the wall must be occlusion culled"),
                (recovered == 0, "a static view must not need phase 2: the wall has to be in its depth"));
        }

        [Test]
        public void MeshRendererWall_HidesVg([Values] VgUrpMode mode)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            BuildHiddenRocks(rig);
            CheckHiddenBehindWall(rig, rig.AddMeshBox(k_WallOffset, k_WallSize));
        }

        /// <summary>
        /// The wall is virtual geometry of a few large triangles. Hybrid / All draw it with the material's own passes (vertex
        /// expansion) after the visibility pass: phase 2 must know its depth anyway, or it brings back everything behind it.
        /// </summary>
        [Test]
        public void VgWall_LargeTriangles_HidesVg([Values] VgUrpMode mode, [Values] VgDirectRaster directRaster)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            Settings.directRaster = directRaster;
            BuildHiddenRocks(rig);
            CheckHiddenBehindWall(rig, rig.AddVgBox(k_WallOffset, k_WallSize).gameObject);
        }

        /// <summary>Rocks hidden by a rock, then a sharp camera move: the first frame after it still culls with the old depth.</summary>
        [Test]
        public void MovingCamera_RevealsHidden([Values] VgUrpMode mode, [Values(VgDirectRaster.Off, VgDirectRaster.Hybrid)] VgDirectRaster directRaster)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            Settings.directRaster = directRaster;
            rig.AddRock(Vector3.zero, 1f);                  // occluder
            rig.AddRock(new Vector3(0f, 0f, 5f), 1.2f);     // hidden from the first pose
            rig.AddRock(new Vector3(0.8f, 0f, 9f), 1.4f);
            var target = new Vector3(0f, 0.3f, 5f);
            CheckReveal(rig, new Vector3(0f, 0.4f, -2.5f), target, new Vector3(3.2f, 0.6f, -1.5f), target, false);
        }

        // settles at one pose, jumps to another: the first frame there
        static void CheckReveal(VgUrpRenderRig rig, Vector3 hidden, Vector3 hiddenTarget, Vector3 revealed, Vector3 revealedTarget, bool allHidden)
        {
            (Color32[] image, (int deferred, int recovered) before, (int deferred, int recovered) after) Run(bool occlusion)
            {
                rig.LookFrom(hidden, hiddenTarget);
                Render(rig, occlusion);
                var before = rig.Occlusion;
                rig.LookFrom(revealed, revealedTarget);
                var image = Render(rig, occlusion, 1);
                return (image, before, rig.Occlusion);
            }

            var off = Run(false);
            var noise = Run(false);
            var on = Run(true);
            Verify(rig, $"hidden pose: deferred {on.before.deferred}, recovered {on.before.recovered}; after the move: deferred {on.after.deferred}, recovered {on.after.recovered}",
                off.image, noise.image, on.image,
                (on.before.deferred > 0, "the hidden pose must defer occluded work"),
                (!allHidden || on.before.recovered == 0, "a static view must not need phase 2"),
                (on.after.recovered > 0, "phase 2 must recover what the camera move reveals"));
        }

        /// <summary>
        /// Materials the visibility buffer does not draw (alpha test, Simple Lit): instances using them are culled behind a
        /// wall and complete in the first frame that sees them.
        /// </summary>
        [Test]
        public void MixedMaterials([Values] VgUrpMode mode, [Values] ExpandedMaterial material)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            var warm = new Color(0.8f, 0.5f, 0.3f);
            var green = new Color(0.3f, 0.6f, 0.3f);
            BuildHiddenRocks(rig, material == ExpandedMaterial.AlphaTestedSubmesh
                ? new[] { rig.NewLit(warm), rig.NewAlphaTested(green) }
                : new[] { rig.NewSimpleLit(warm), rig.NewSimpleLit(green) });
            var wall = rig.AddMeshBox(k_WallOffset, k_WallSize);
            rig.LookFrom(k_WallPose, k_WallTarget);
            RequireVisibleWithout(rig, wall);
            CheckReveal(rig, k_WallPose, k_WallTarget, k_BesidePose, k_BesideTarget, true);
        }

        /// <summary>
        /// The tag "VGeoOccludable" decides for materials whose shader cannot be judged. "False": never culled, and no occluder
        /// phase 2 may draw ahead (the material could fail against its own depth). "True" or a known shader: both.
        /// </summary>
        [Test]
        public void OccludableTag([Values(VgUrpMode.Forward, VgUrpMode.ForwardPlusPrimed)] VgUrpMode mode, [Values] bool taggedWall, [Values("False", "True")] string tag)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            var rocks = rig.NewSimpleLit(new Color(0.8f, 0.5f, 0.3f));
            var walls = rig.NewSimpleLit(new Color(0.4f, 0.5f, 0.7f));
            BuildHiddenRocks(rig, new[] { rocks, rocks });
            var wall = rig.AddVgBox(k_WallOffset, k_WallSize, walls).gameObject;
            rig.LookFrom(k_WallPose, k_WallTarget);
            RequireVisibleWithout(rig, wall);

            var tagged = taggedWall ? walls : rocks;
            tagged.SetOverrideTag("VGeoOccludable", tag);
            VgWorld.RefreshMaterial(tagged);
            var off = Render(rig, false);
            var noise = Render(rig, false);
            var on = Render(rig, true);
            var (deferred, recovered) = rig.Occlusion;
            bool exempt = tag == "False";
            Verify(rig, $"deferred {deferred}, recovered {recovered}", off, noise, on,
                (exempt && !taggedWall ? deferred <= 0 : deferred > 0, exempt && !taggedWall ? "exempt rocks must not be culled" : "the rocks behind the wall must be deferred"),
                (exempt && taggedWall ? recovered > 0 : recovered <= 0, exempt && taggedWall ? "an exempt wall must not be drawn ahead as an occluder" : "a static view must not need phase 2"));
        }

        /// <summary>
        /// The estimate of hidden clusters (occlusionMinHiddenClusters) against the clusters that are really saved, for instances
        /// hidden whole, near and far, and for a dense one whose nodes and clusters are hidden one by one.
        /// </summary>
        [Test]
        public void HiddenClusterEstimate([Values(1f, 2f)] float pixelError, [Values] bool partlyHidden)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(VgUrpMode.ForwardPlus);
            Settings.directRaster = VgDirectRaster.Off;
            Settings.pixelError = pixelError;
            if (partlyHidden)
                rig.AddRock(new Vector3(0f, 0f, 7f), 4f);
            else
            {
                BuildHiddenRocks(rig);
                for (int i = 0; i < 12; ++i)
                    rig.AddRock(new Vector3(-6f + i, 0.5f, 18f + 3f * (i % 3)), 1f);
            }
            rig.AddMeshBox(partlyHidden ? new Vector3(-3f, 1f, 2f) : k_WallOffset, k_WallSize);
            rig.LookFrom(k_WallPose, k_WallTarget);

            var off = Render(rig, false);
            var noise = Render(rig, false);
            rig.RenderMeasured();
            int without = rig.DrawnClusters;
            Render(rig, true);
            var on = rig.RenderMeasured();
            int saved = without - rig.DrawnClusters;
            var stats = rig.Stats;
            Verify(rig, $"pixel error {pixelError}: {without} clusters, {saved} saved, estimate {stats.hiddenClusters} ({stats.deferredInstances} instances, {stats.deferredNodes} nodes, {stats.deferredClusters} clusters)", off, noise, on,
                (saved > 50, "test scene: too little is hidden"),
                (stats.hiddenClusters > saved / 3 && stats.hiddenClusters < saved * 3, "the estimate is off by more than a factor of 3"));
        }

        /// <summary>The wall goes away (and comes back) between two frames: what it hid is complete in the same frame.</summary>
        [Test]
        public void MovingOccluder([Values(VgUrpMode.ForwardPlus, VgUrpMode.Deferred)] VgUrpMode mode, [Values] WallKind wallKind, [Values] WallMove move)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            BuildHiddenRocks(rig);
            var wall = AddWall(rig, wallKind, k_WallOffset, k_WallSize);
            rig.LookFrom(k_WallPose, k_WallTarget);

            void PlaceWall(bool hides)
            {
                if (move == WallMove.Removed)
                    wall.SetActive(hides);
                else
                    wall.transform.position = VgUrpRenderRig.Origin + k_WallOffset + (hides ? Vector3.zero : new Vector3(5f, 0f, 0f));
            }

            (Color32[] gone, Color32[] back, int deferred, int recovered) Run(bool occlusion)
            {
                PlaceWall(true);
                Render(rig, occlusion);
                int deferred = rig.Occlusion.deferred;
                PlaceWall(false);
                var gone = Render(rig, occlusion, 1);
                int recovered = rig.Occlusion.recovered;
                PlaceWall(true);
                return (gone, Render(rig, occlusion, 1), deferred, recovered);
            }

            var off = Run(false);
            var noise = Run(false);
            var on = Run(true);
            var (_, changed) = VgUrpRenderRig.Compare(off.gone, off.back, 24);
            Verify(rig, $"wall gone: deferred before {on.deferred}, recovered {on.recovered}", off.gone, noise.gone, on.gone,
                (changed > off.gone.Length / 20, "test scene: the wall hides nothing"),
                (on.deferred > 0, "virtual geometry behind the wall must be occlusion culled"),
                (on.recovered > 0, "phase 2 must recover what the wall hid"));
            Verify(rig, "wall back", off.back, noise.back, on.back);
        }

        /// <summary>
        /// Large instances crossing the edges of a screen whose size is no power of two, behind a wall that covers its whole
        /// width; with a gap above the wall something stays visible next to them.
        /// </summary>
        [Test]
        public void ScreenEdge([Values(VgUrpMode.ForwardPlus, VgUrpMode.Deferred)] VgUrpMode mode, [Values] bool gapAboveWall)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode, 1000, 562);
            // the screen at z = 10 (12 m from the camera): x +-12.3, y -6.1 .. 7.7
            rig.AddRock(new Vector3(12.3f, 0f, 10f), 4f);
            rig.AddRock(new Vector3(-12.3f, 0f, 10f), 4f);
            rig.AddRock(new Vector3(0f, -6f, 11f), 4f);
            if (gapAboveWall)
                rig.AddRock(new Vector3(0f, 8f, 12f), 0.7f); // above the wall, visible
            // the screen at the wall (4 m): x +-4.1, y -1.5 .. 3.1
            var wall = gapAboveWall
                ? rig.AddMeshBox(new Vector3(0f, -0.7f, 2f), new Vector3(12f, 6.6f, 0.2f))
                : rig.AddMeshBox(new Vector3(0f, 0.8f, 2f), new Vector3(12f, 8f, 0.2f));
            rig.LookFrom(k_WallPose, k_WallTarget);
            RequireVisibleWithout(rig, wall);

            var off = Render(rig, false);
            var noise = Render(rig, false);
            rig.RenderMeasured();
            int drawnOff = rig.DrawnClusters;
            var on = Render(rig, true);
            var (deferred, recovered) = rig.Occlusion;
            rig.RenderMeasured();
            int drawnOn = rig.DrawnClusters;
            var stats = rig.Stats;
            Verify(rig, $"deferred {deferred} (last frame: {stats.deferredInstances} instances, {stats.deferredNodes} nodes, {stats.deferredClusters} clusters), recovered {recovered}; clusters drawn {drawnOff} -> {drawnOn}",
                off, noise, on,
                (deferred > 0, "instances crossing the screen edge must be occlusion culled"),
                (recovered == 0, "a static view must not need phase 2"),
                (drawnOff > 0, "test scene: no clusters without occlusion culling"),
                (gapAboveWall || drawnOn <= drawnOff / 10, "most clusters behind the wall are still drawn"));
        }

        /// <summary>Open view: nothing changes, phase 2 has nothing to do (also while the throttle skips occlusion culling).</summary>
        [Test]
        public void NothingHidden([Values] VgUrpMode mode, [Values] bool autoThrottle)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            Settings.occlusionAutoThrottle = autoThrottle;
            for (int z = 0; z < 3; ++z)
                for (int x = -2; x <= 2; ++x)
                    rig.AddRock(new Vector3(x * 2.4f, 0f, 3f + z * 3.5f), 0.7f);
            rig.LookFrom(new Vector3(0f, 6f, -4f), new Vector3(0f, 0f, 6f));

            var off = Render(rig, false);
            var noise = Render(rig, false);
            Settings.occlusionCulling = true;
            int recovered = 0;
            Color32[] on = null;
            for (int i = 0; i < (autoThrottle ? 24 : k_SettleFrames); ++i)
            {
                on = rig.RenderMeasured();
                recovered = Mathf.Max(recovered, rig.Occlusion.recovered);
            }
            var last = rig.Occlusion;
            Verify(rig, $"deferred {last.deferred}, recovered {last.recovered} (most in a frame {recovered})", off, noise, on,
                (last.deferred >= 0, "the camera does not use two-phase occlusion"),
                (recovered == 0, "a static view must not need phase 2"));
        }

        /// <summary>Transparent virtual geometry in front of the wall stays, behind it disappears - with and without opaque rocks around.</summary>
        [Test]
        public void TransparentMaterial([Values] VgUrpMode mode, [Values] bool withOpaqueRocks)
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(mode);
            var glass = rig.NewTransparent(new Color(0.9f, 0.3f, 0.2f, 0.5f));
            var materials = new[] { glass, glass };
            var front = rig.AddRock(new Vector3(-0.8f, 0.8f, 0.7f), 0.4f, materials);
            rig.AddRock(new Vector3(0.5f, 0.5f, 5f), 1f, materials); // behind the wall
            rig.AddRock(new Vector3(-1.5f, 0.3f, 7f), 1.2f, materials);
            if (withOpaqueRocks)
            {
                rig.AddRock(new Vector3(1.4f, 0.4f, 1f), 0.35f); // in front of the wall
                rig.AddRock(new Vector3(0f, 0f, 9f), 1.2f);      // behind it
            }
            var wall = rig.AddMeshBox(k_WallOffset, k_WallSize);
            rig.LookFrom(k_WallPose, k_WallTarget);
            RequireVisibleWithout(rig, wall);

            var off = Render(rig, false);
            front.enabled = false;
            var (_, frontPixels) = VgUrpRenderRig.Compare(off, Render(rig, false), 8);
            front.enabled = true;
            off = Render(rig, false);
            var noise = Render(rig, false);
            var on = Render(rig, true);
            var (deferred, recovered) = rig.Occlusion;
            Verify(rig, $"deferred {deferred}, recovered {recovered}; transparent rock in front: {frontPixels} pixels", off, noise, on,
                (frontPixels > off.Length / 200, "test scene: the transparent rock in front of the wall is not visible"),
                (deferred > 0, "transparent virtual geometry behind the wall must be occlusion culled"));

            // and in the first frame beside the wall
            CheckReveal(rig, k_WallPose, k_WallTarget, k_BesidePose, k_BesideTarget, false);
        }

        /// <summary>
        /// The bounds of sheared instances (a rotated child of a stretched parent) hold their geometry: too small spheres are
        /// culled while an edge of the instance still shows.
        /// </summary>
        [Test]
        public void MaxScale_CoversShearedInstances()
        {
            var random = new System.Random(3);
            float Next(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
            Quaternion Turn() => Quaternion.Euler(Next(0, 360), Next(0, 360), Next(0, 360));
            Vector3 Stretch() => new Vector3(Next(0.3f, 4f), Next(0.3f, 4f), Next(0.3f, 4f));
            for (int i = 0; i < 200; ++i)
            {
                var straight = Matrix4x4.TRS(Vector3.zero, Turn(), Stretch());
                var scale = straight.lossyScale;
                Assert.AreEqual(Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)), VgLodCut.MaxScale(straight), 1e-4f, "without shear: the largest scale");
                var sheared = straight * Matrix4x4.TRS(Vector3.zero, Turn(), Stretch());
                float bound = VgLodCut.MaxScale(sheared), stretch = 0f;
                for (int k = 0; k < 2000; ++k)
                    stretch = Mathf.Max(stretch, sheared.MultiplyVector(new Vector3(Next(-1, 1), Next(-1, 1), Next(-1, 1)).normalized).magnitude);
                Assert.LessOrEqual(stretch, bound * 1.0001f, "the bound must hold every direction");
                Assert.LessOrEqual(bound, stretch * 1.25f, "the bound must stay close");
            }
        }

        /// <summary>MSAA cameras draw by expansion (no visibility buffer): occlusion culling must not change their image.</summary>
        [Test]
        public void Msaa4x()
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(VgUrpMode.Forward, msaa: 4);
            BuildHiddenRocks(rig);
            var wall = rig.AddMeshBox(k_WallOffset, new Vector3(3f, 4f, 0.2f)); // rocks behind and beside it
            rig.LookFrom(k_WallPose, k_WallTarget);
            RequireVisibleWithout(rig, wall);
            var off = Render(rig, false);
            var noise = Render(rig, false);
            var on = Render(rig, true);
            var (deferred, recovered) = rig.Occlusion;
            Verify(rig, $"deferred {deferred}, recovered {recovered}, camera: {VgWorld.Instance.LastVisibilityDecision}", off, noise, on);
        }

        /// <summary>
        /// occlusionAutoThrottle: a view that hides next to nothing only tries occlusion culling now and then, and culls again
        /// soon after a wall appeared.
        /// </summary>
        [Test]
        public void AutoThrottle_IdlesInOpenView_AndResumes()
        {
            VgUrpRenderRig.Require();
            using var rig = new VgUrpRenderRig(VgUrpMode.ForwardPlus);
            Settings.directRaster = VgDirectRaster.Off;
            var pose = new Vector3(0f, 12f, -6f);
            var target = new Vector3(0f, 0f, 6f);
            // a field of boxes seen from above, none hides another
            for (int z = 0; z < 10; ++z)
                for (int x = 0; x < 10; ++x)
                {
                    var p = new Vector3((x - 4.5f) * 1.6f, 0f, z * 1.6f);
                    if (Mathf.Abs(p.x) > 2.5f || p.z < 1f || p.z > 9f)
                        rig.AddVgBox(p, Vector3.one * 0.4f);
                }
            // but for one small box behind a large one: with the throttle off every frame defers something
            var large = new Vector3(0f, 0.8f, 3f);
            rig.AddVgBox(large, Vector3.one * 1.6f);
            rig.AddVgBox(large + (large - pose).normalized * 1.5f, Vector3.one * 0.3f);
            rig.LookFrom(pose, target);

            var off = Render(rig, false);
            var noise = Render(rig, false);

            Render(rig, true);
            int activeWithout = 0;
            for (int i = 0; i < 10; ++i)
            {
                rig.RenderMeasured();
                activeWithout += rig.Occlusion.deferred > 0 ? 1 : 0;
            }

            Settings.occlusionAutoThrottle = true;
            const int frames = 40;
            int idle = 0;
            Color32[] on = null;
            for (int i = 0; i < frames; ++i)
            {
                on = rig.RenderMeasured();
                idle += rig.Occlusion == (0, 0) ? 1 : 0;
            }

            // a wall right in front of the camera
            var wall = rig.AddMeshBox(Vector3.zero, new Vector3(6f, 4f, 0.1f));
            wall.transform.SetPositionAndRotation(rig.Camera.transform.position + rig.Camera.transform.forward * 1.5f, rig.Camera.transform.rotation);
            int resumed = 0;
            for (int i = 1; i <= 40 && resumed == 0; ++i)
            {
                rig.RenderMeasured();
                if (rig.Occlusion.deferred >= 20)
                    resumed = i;
            }

            Verify(rig, $"throttle off: {activeWithout} of 10 frames defer; on: {idle} of {frames} frames without phase 1; culling again {resumed} frames after the wall appeared",
                off, noise, on,
                (activeWithout == 10, "test scene: something must be deferred in every frame without the throttle"),
                (idle > frames / 2, "an open view must skip occlusion culling in most frames"),
                (resumed > 0 && resumed <= 20, "occlusion culling must resume within 20 frames of the wall appearing"));
        }
    }
}

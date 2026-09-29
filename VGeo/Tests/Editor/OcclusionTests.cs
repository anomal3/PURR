using NUnit.Framework;
using UnityEngine;

namespace VGeo.Tests
{
    /// <summary>
    /// M4 acceptance tests: two-phase occlusion must never change the image (it only removes work)
    /// and must actually cull. The moving-camera case exercises phase 2: the previous-frame HZB
    /// says the far rocks are hidden, the camera has moved, phase 2 has to bring them back.
    /// </summary>
    public class OcclusionTests
    {
        static readonly Vector3 k_PoseHidden = new Vector3(0f, 0.4f, -2.5f);
        static readonly Vector3 k_PoseRevealed = new Vector3(3.2f, 0.6f, -1.5f);
        static readonly Vector3 k_Target = new Vector3(0f, 0.3f, 5f);

        static void BuildScene(VgRenderRig rig)
        {
            rig.AddRock(Vector3.zero, 1f);                  // occluder
            rig.AddRock(new Vector3(0f, 0f, 5f), 1.2f);     // hidden from k_PoseHidden
            rig.AddRock(new Vector3(0.8f, 0f, 9f), 1.4f);
        }

        // Renders the pose sequence and returns the final image plus the occlusion counters of
        // the hidden pose and of the final frame.
        static (Color32[] image, int deferredHidden, int recovered) RunSequence(VgRenderRig rig, bool occlusion)
        {
            VirtualGeometrySettings.Active.visibilityBuffer = true;
            VirtualGeometrySettings.Active.occlusionCulling = occlusion;
            rig.LookFrom(k_PoseHidden, k_Target);
            rig.Render(4); // history (HZB) established from the hidden pose
            var (deferredHidden, _) = VgWorld.Instance.DebugReadOcclusion(rig.Camera);
            rig.LookFrom(k_PoseRevealed, k_Target);
            var image = rig.Render(1); // phase 1 still uses the hidden-pose HZB
            var (_, recovered) = VgWorld.Instance.DebugReadOcclusion(rig.Camera);
            return (image, deferredHidden, recovered);
        }

        [Test]
        public void Occlusion_IsConservative_WithMovingCamera()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            BuildScene(rig);

            var off = RunSequence(rig, false);
            var noise = RunSequence(rig, false); // same settings twice: HDRP's frame-to-frame noise floor
            var on = RunSequence(rig, true);

            var (floor, _) = VgRenderRig.Compare(off.image, noise.image, 24);
            var (mean, bad) = VgRenderRig.Compare(off.image, on.image, 24);
            Debug.Log($"[VGeo] occlusion moving camera: deferred in hidden pose {on.deferredHidden}, recovered by phase 2 after the move {on.recovered}; image mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24");
            Assert.Greater(on.deferredHidden, 0, "the hidden pose must defer occluded work");
            Assert.Greater(on.recovered, 0, "phase 2 must recover work revealed by the camera move");
            Assert.Greater(VgRenderRig.Coverage(on.image), on.image.Length / 20, "nothing rendered");
            Assert.Less(mean, floor + 0.25, "occlusion changed the image");
            Assert.Less(bad, on.image.Length / 1000, "occlusion changed the image (> 0.1% pixels)");
        }

        [Test]
        public void Occlusion_MeshRendererWall_HidesVirtualGeometry()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.AddRock(new Vector3(0f, 0f, 6f), 1.2f);
            rig.AddRock(new Vector3(-1.5f, 0f, 8f), 1.0f);
            rig.AddWall(new Vector3(0f, 1f, 2f), new Vector3(8f, 4f, 0.2f)); // regular mesh occluder
            rig.LookFrom(new Vector3(0f, 0.8f, -2f), new Vector3(0f, 0.8f, 6f));

            VirtualGeometrySettings.Active.visibilityBuffer = true;
            VirtualGeometrySettings.Active.occlusionCulling = false;
            var off = rig.Render(4);
            var noise = rig.Render(4);
            VirtualGeometrySettings.Active.occlusionCulling = true;
            var on = rig.Render(4);
            var (deferred, recovered) = VgWorld.Instance.DebugReadOcclusion(rig.Camera);

            var (floor, _) = VgRenderRig.Compare(off, noise, 24);
            var (mean, bad) = VgRenderRig.Compare(off, on, 24);
            Debug.Log($"[VGeo] occlusion behind a MeshRenderer wall: deferred {deferred}, recovered {recovered}; image mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24");
            Assert.Greater(deferred, 0, "VG behind the wall must be occlusion culled");
            Assert.AreEqual(0, recovered, "a static view must not need phase 2 (the wall is in the phase-1 depth)");
            Assert.Less(mean, floor + 0.25);
            Assert.Less(bad, on.Length / 1000);
        }
    }
}

using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Tests
{
    /// <summary>M9: object motion vectors of moving virtual geometry instances.</summary>
    public class MotionTests
    {
        static int Lit(Color32[] img, int threshold)
        {
            int count = 0;
            foreach (var c in img)
                if (Mathf.Max(c.r, Mathf.Max(c.g, c.b)) > threshold)
                    count++;
            return count;
        }

        // Motion-vector intensity (HDRP full-screen debug) of one step of `move`, rendered once with the
        // VG instance and once with the same rock as a MeshRenderer at the same pose.
        static (Color32[] vg, Color32[] mesh, Color32[] stopped) Step(VgRenderRig rig, VirtualGeometryRenderer vg, MeshRenderer mesh, System.Action<Transform> move)
        {
            var start = (vg.transform.position, vg.transform.rotation);
            Color32[] Run(Transform t, bool useVg, out Color32[] after)
            {
                vg.enabled = useVg;
                mesh.enabled = !useVg;
                t.SetPositionAndRotation(start.position, start.rotation);
                rig.Render(3);
                move(t);
                var img = rig.Render(1);
                after = rig.Render(1); // not moved since the last frame: no object motion
                return img;
            }
            var a = Run(vg.transform, true, out var stopped);
            var b = Run(mesh.transform, false, out _);
            return (a, b, stopped);
        }

        [Test]
        public void MotionVectors_MovingInstance_MatchesMeshRenderer()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig(640, 360);
            var vg = rig.AddRock(Vector3.zero, 1f);
            var mesh = rig.AddMeshRock(Vector3.zero, 1f);
            rig.LookFrom(new Vector3(0.6f, 0.5f, -2.8f), Vector3.zero);
            rig.SetFullScreenDebug(FullScreenDebugMode.MotionVectorsIntensity);

            rig.Render(3);
            var still = rig.Render(1);
            Assert.Less(Lit(still, 8), 20, "a static instance under a static camera has no motion");

            var cases = new (string name, System.Action<Transform> move)[]
            {
                ("translation", t => t.position += new Vector3(0.05f, 0.03f, 0.02f)),
                ("rotation", t => t.rotation *= Quaternion.Euler(4f, 9f, 0f)),
            };
            foreach (var (name, move) in cases)
            {
                var (a, b, stopped) = Step(rig, vg, mesh, move);
                rig.Save(a, $"motion_{name}_vg");
                rig.Save(b, $"motion_{name}_mesh");
                int covered = Lit(b, 8);
                var cmp = VgRenderRig.Compare(a, b, 24);
                int afterStop = Lit(stopped, 8);
                Debug.Log($"[VGeo] motion vectors ({name}): VG vs MeshRenderer mean |diff| {cmp.mean:F2}/255, {cmp.above} of {covered} moving pixels differ by > 24; after stopping {afterStop} px");
                Assert.Greater(covered, 5000, "the reference must show object motion");
                Assert.Less(cmp.above, covered / 50, $"{name}: VG motion vectors must match the MeshRenderer's");
                Assert.Less(afterStop, 20, $"{name}: motion must end the frame after the instance stops");
            }
        }
    }
}

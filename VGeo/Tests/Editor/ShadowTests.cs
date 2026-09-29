using NUnit.Framework;
using UnityEngine;

namespace VGeo.Tests
{
    /// <summary>
    /// M6 acceptance tests: the vertex-pulled shadow raster must produce the same shadows as the
    /// expansion path, and receiver culling must never change the image while it actually culls.
    /// </summary>
    public class ShadowTests
    {
        static void SetShadowMode(bool raster, VgShadowReceiverCulling receivers)
        {
            var s = VirtualGeometrySettings.Active;
            s.visibilityBuffer = true;
            s.shadowRaster = raster;
            s.shadowReceiverCulling = receivers;
        }

        [Test]
        public void ShadowRaster_MatchesExpansion()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.EnableShadows();
            rig.Light.transform.rotation = Quaternion.Euler(30f, 25f, 0f);
            rig.AddGround(40f);
            rig.AddRock(new Vector3(-1.2f, 0f, 0f), 1.0f);
            rig.AddRock(new Vector3(1.3f, 0f, 1.5f), 1.3f);
            rig.AddRock(new Vector3(0f, 0f, 4f), 1.6f);
            rig.LookFrom(new Vector3(0f, 2.5f, -5f), new Vector3(0f, 0f, 2f));

            SetShadowMode(false, VgShadowReceiverCulling.Off);
            var expansion = rig.Render(4);
            var noise = rig.Render(4);
            SetShadowMode(true, VgShadowReceiverCulling.Off);
            var raster = rig.Render(4);
            var (_, _, rasterSplits) = VgWorld.Instance.DebugReadShadowStats();
            rig.Light.shadows = LightShadows.None;
            var unshadowed = rig.Render(4);

            var (floor, _) = VgRenderRig.Compare(expansion, noise, 24);
            var (mean, bad) = VgRenderRig.Compare(expansion, raster, 24);
            var (_, shadowPixels) = VgRenderRig.Compare(expansion, unshadowed, 24);
            Debug.Log($"[VGeo] shadow raster vs expansion: {rasterSplits} raster splits, mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24; shadowed pixels {shadowPixels}");
            Assert.Greater(rasterSplits, 0, "no shadow split used the shadow raster");
            Assert.Greater(shadowPixels, raster.Length / 50, "the scene must show VG shadows for the comparison to mean anything");
            Assert.Less(mean, floor + 0.25, "shadow raster changed the image");
            Assert.Less(bad, raster.Length / 1000, "shadow raster changed the image (> 0.1% pixels)");
        }

        [Test]
        public void ReceiverCulling_IsConservative_AndCulls()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.EnableShadows();
            rig.Light.transform.rotation = Quaternion.Euler(35f, 10f, 0f); // from behind the camera
            rig.AddGround(60f);
            // visible casters in front of a wall, hidden casters (with hidden shadows) behind it
            rig.AddRock(new Vector3(-1.5f, 0f, 0f), 1.0f);
            rig.AddRock(new Vector3(1.5f, 0f, -1f), 1.2f);
            rig.AddWall(new Vector3(0f, 1f, 3f), new Vector3(16f, 4f, 0.2f));
            for (int z = 0; z < 3; ++z)
                for (int x = -2; x <= 2; ++x)
                    rig.AddRock(new Vector3(x * 2.5f, 0f, 7f + z * 3f), 1.2f);
            rig.LookFrom(new Vector3(0f, 1f, -6f), new Vector3(0f, 0.5f, 4f));

            SetShadowMode(true, VgShadowReceiverCulling.Off);
            var off = rig.Render(4);
            var noise = rig.Render(4);
            var (floor, _) = VgRenderRig.Compare(off, noise, 24);

            foreach (var mode in new[] { VgShadowReceiverCulling.VisibleVolume, VgShadowReceiverCulling.VisibleSurfaces })
            {
                int before = VgWorld.Instance.DeferredShadowSplitCount;
                SetShadowMode(true, mode);
                var on = rig.Render(4);
                var (splits, culled, _) = VgWorld.Instance.DebugReadShadowStats();
                var (mean, bad) = VgRenderRig.Compare(off, on, 24);
                Debug.Log($"[VGeo] receiver culling {mode}: {splits} deferred splits, {culled} instances/nodes/clusters culled; mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24; {VgWorld.Instance.LastShadowDecision}");
                Assert.Greater(VgWorld.Instance.DeferredShadowSplitCount, before, $"{mode}: no split was culled in the custom pass");
                Assert.Greater(splits, 0, $"{mode}: last frame had no receiver-culled split");
                Assert.Greater(culled, 0, $"{mode}: the hidden casters must be culled");
                Assert.Less(mean, floor + 0.25, $"{mode} changed the image");
                Assert.Less(bad, on.Length / 1000, $"{mode} changed the image (> 0.1% pixels)");
            }
        }
    

        [Test]
        public void BatchedShadowCulling_MatchesSequential()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.EnableShadows();
            rig.Light.transform.rotation = Quaternion.Euler(20f, 30f, 0f); // low sun: long caster volumes
            rig.AddGround(80f);
            for (int z = 0; z < 6; ++z)
                for (int x = -2; x <= 2; ++x)
                    rig.AddRock(new Vector3(x * 3f, 0f, z * 6f), 1.0f + 0.15f * z);
            rig.LookFrom(new Vector3(0f, 2f, -6f), new Vector3(0f, 0.5f, 10f));

            var s = VirtualGeometrySettings.Active;
            bool saved = s.batchShadowCulling;
            try
            {
                SetShadowMode(true, VgShadowReceiverCulling.VisibleVolume);
                s.batchShadowCulling = false;
                var sequential = rig.Render(4);
                ShadowSplitTriangles(); // flushes the pending readback: the next render reads fresh statistics
                var noise = rig.Render(4);
                var seqStats = ShadowSplitTriangles();
                s.batchShadowCulling = true;
                var batched = rig.Render(4);
                var batchStats = ShadowSplitTriangles();

                var (floor, _) = VgRenderRig.Compare(sequential, noise, 24);
                var (mean, bad) = VgRenderRig.Compare(sequential, batched, 24);
                Debug.Log($"[VGeo] batched shadow culling: splits {seqStats.Count}, triangles per split sequential [{string.Join(", ", seqStats)}] batched [{string.Join(", ", batchStats)}]; mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24");
                Assert.Greater(seqStats.Count, 1, "the test needs several shadow splits");
                CollectionAssert.AreEqual(seqStats, batchStats, "per-split triangles must match");
                Assert.Less(mean, floor + 0.25, "batched culling changed the image");
                Assert.Less(bad, batched.Length / 1000, "batched culling changed the image (> 0.1% pixels)");
            }
            finally
            {
                s.batchShadowCulling = saved;
            }
        }

        static System.Collections.Generic.List<long> ShadowSplitTriangles()
        {
            // the per-view statistics come back through an async readback that completes on an editor
            // update, and a frame requests one only when none is pending: without waiting they are
            // stale (another camera's, or the first frame of the rig without receiver-culling history)
            UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
            var result = new System.Collections.Generic.List<long>();
            foreach (var v in VgWorld.Instance.LastFrameStats)
                if (v.name.StartsWith("Shadow split"))
                    result.Add(v.triangles);
            return result;
        }
    }
}

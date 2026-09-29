using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace VGeo.Tests
{
    /// <summary>
    /// M13 acceptance tests: virtual shadow maps (cached shadow pages composited into HDRP's atlas)
    /// must give the image of the per-frame shadow raster - static, after a caster moved and after the
    /// camera moved (directional cascades scroll their pages) - while a static frame renders no page.
    /// </summary>
    public class VsmTests
    {
        static VirtualGeometrySettings S => VirtualGeometrySettings.Active;

        static Color32[] Settle(VgRenderRig rig, int frames)
        {
            Color32[] image = null;
            for (int i = 0; i < frames; ++i)
            {
                image = rig.Render(1);
                AsyncGPUReadback.WaitAllRequests();
            }
            return image;
        }

        [Test]
        public void CachedPages_MatchPerFrameShadows_StaticMovedAndScrolled()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            rig.EnableShadows();
            rig.Light.transform.rotation = Quaternion.Euler(30f, 100f, 0f); // from the side: long shadows across the view
            rig.AddGround(60f);
            rig.AddRock(new Vector3(-1.5f, 0f, 0f), 1.0f);
            var mover = rig.AddRock(new Vector3(1.5f, 0f, 1f), 1.2f);
            for (int z = 0; z < 2; ++z)
                for (int x = -2; x <= 2; ++x)
                    rig.AddRock(new Vector3(x * 2.5f, 0f, 5f + z * 3f), 1.1f);
            rig.LookFrom(new Vector3(0f, 2f, -6f), new Vector3(0f, 0.5f, 4f));

            var s = S;
            bool vsmWas = s.virtualShadowMaps;
            try
            {
                s.visibilityBuffer = true;
                s.shadowRaster = true;
                s.shadowReceiverCulling = VgShadowReceiverCulling.VisibleVolume;

                // 1. static
                s.virtualShadowMaps = false;
                var reference = Settle(rig, 4);
                var noise = Settle(rig, 2);
                var (floor, _) = VgRenderRig.Compare(reference, noise, 24);
                rig.Light.shadows = LightShadows.None;
                var unshadowed = Settle(rig, 3);
                rig.Light.shadows = LightShadows.Soft;
                var (_, shadowPixels) = VgRenderRig.Compare(reference, unshadowed, 24);

                s.virtualShadowMaps = true;
                var first = Settle(rig, 2);
                var world = VgWorld.Instance;
                var cached = Settle(rig, 4);
                var steady = world.VirtualShadowMapStats;
                var (mean, bad) = VgRenderRig.Compare(reference, cached, 24);
                rig.Save(reference, "vsm_reference");
                rig.Save(cached, "vsm_cached");
                Debug.Log($"[VGeo] VSM static: {steady.entries} entries, {steady.pagesNeeded} pages needed, {steady.pagesRendered} rendered in the last frame, " +
                          $"{steady.pagesRenderedTotal} in total, pool {steady.poolPages - steady.poolFree}/{steady.poolPages}; mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} pixels > 24; " +
                          $"shadowed pixels {shadowPixels}; {world.LastVsmDecision}");
                Assert.Greater(shadowPixels, reference.Length / 50, "the scene must show VG shadows for the comparison to mean anything");
                Assert.Greater(steady.entries, 0, "no shadow split became a cache entry: " + world.LastVsmDecision);
                Assert.Greater(steady.pagesNeeded, 0, "no page was needed");
                Assert.AreEqual(0, steady.pagesRendered, "a static frame must not render pages again");
                Assert.Less(mean, floor + 0.35, "cached pages changed the image");
                Assert.Less(bad, cached.Length / 500);

                // 2. a caster moves: its old and new pages are rendered again
                mover.transform.position += new Vector3(-0.8f, 0f, 0.6f);
                var moved = Settle(rig, 3);
                s.virtualShadowMaps = false;
                var movedReference = Settle(rig, 3);
                var (movedMean, movedBad) = VgRenderRig.Compare(movedReference, moved, 24);
                Debug.Log($"[VGeo] VSM moved caster: mean |diff| {movedMean:F3}/255, {movedBad} pixels > 24");
                Assert.Less(movedMean, floor + 0.35, "the moved caster's pages were not refreshed");
                Assert.Less(movedBad, moved.Length / 500);

                // 3. the camera moves: cascades scroll, pages outside the old window are rendered
                s.virtualShadowMaps = true;
                Settle(rig, 3);
                rig.LookFrom(new Vector3(1.7f, 2.2f, -5.3f), new Vector3(0.5f, 0.5f, 4.5f));
                var scrolled = Settle(rig, 3);
                var scrolledStats = world.VirtualShadowMapStats;
                s.virtualShadowMaps = false;
                var scrolledReference = Settle(rig, 3);
                var (scrollMean, scrollBad) = VgRenderRig.Compare(scrolledReference, scrolled, 24);
                Debug.Log($"[VGeo] VSM camera moved: mean |diff| {scrollMean:F3}/255, {scrollBad} pixels > 24; {scrolledStats.pagesRenderedTotal} pages rendered in total; {world.LastVsmDecision}");
                Assert.Less(scrollMean, floor + 0.35, "scrolled cascades changed the image");
                Assert.Less(scrollBad, scrolled.Length / 500);
            }
            finally
            {
                s.virtualShadowMaps = vsmWas;
            }
        }
    }
}

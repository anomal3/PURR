using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace VGeo.Tests
{
    // M12: runtime virtual texture residency (pure C#, no GPU).
    public class RvtResidencyTests
    {
        [Test]
        public void PageLayoutMatchesTheShader()
        {
            // L = 2: mips of 4x4, 2x2, 1x1 tiles
            Assert.AreEqual(0, VgRvtResidency.MipOffset(2, 0));
            Assert.AreEqual(16, VgRvtResidency.MipOffset(2, 1));
            Assert.AreEqual(20, VgRvtResidency.MipOffset(2, 2));
            Assert.AreEqual(21, VgRvtResidency.PageCount(2));
            Assert.AreEqual((1 << 20) + (1 << 18) + (1 << 16) + (1 << 14) + (1 << 12) + (1 << 10) + 256 + 64 + 16 + 4 + 1, VgRvtResidency.PageCount(10));
            uint key = VgRvtResidency.Key(5, 3, 17, 9);
            Assert.AreEqual(5, VgRvtResidency.KeyTerrain(key));
            Assert.AreEqual(3, VgRvtResidency.KeyMip(key));
            Assert.AreEqual(17, VgRvtResidency.KeyX(key));
            Assert.AreEqual(9, VgRvtResidency.KeyY(key));
        }

        [Test]
        public void PinnedTopMipsAreBakedFirstAndNeverEvicted()
        {
            var r = new VgRvtResidency(8) { MinAge = 2 };
            int t = r.AddTerrain(3, 100, 2); // pinned: mip 3 (1 tile) + mip 2 (4 tiles)
            var bakes = r.Update(1, 1);      // pinned tiles ignore the budget
            Assert.AreEqual(5, bakes.Count);
            Assert.IsTrue(bakes.All(b => VgRvtResidency.KeyMip(b.key) >= 2));
            Assert.AreEqual(3, VgRvtResidency.KeyMip(bakes[0].key), "coarsest first");
            // fill the 3 remaining slots, then keep requesting new tiles long after: pinned ones stay
            for (int frame = 2; frame < 60; ++frame)
            {
                r.Report(VgRvtResidency.Key(t, 0, frame % 8, frame / 8 % 8), frame);
                r.Update(frame, 4);
            }
            for (int y = 0; y < 2; ++y)
                for (int x = 0; x < 2; ++x)
                    Assert.IsTrue(r.IsResident(VgRvtResidency.Key(t, 2, x, y)));
            Assert.IsTrue(r.IsResident(VgRvtResidency.Key(t, 3, 0, 0)));
        }

        [Test]
        public void BudgetCoarseFirstAndPageWrites()
        {
            var r = new VgRvtResidency(64) { MinAge = 5 };
            int t = r.AddTerrain(3, 0, 1);
            r.Update(1, 16);
            r.PageWrites.Clear();
            for (int x = 0; x < 8; ++x)
                r.Report(VgRvtResidency.Key(t, 0, x, 0), 2);
            r.Report(VgRvtResidency.Key(t, 1, 0, 0), 2);
            var bakes = r.Update(3, 4);
            Assert.AreEqual(4, bakes.Count);
            Assert.AreEqual(1, VgRvtResidency.KeyMip(bakes[0].key), "mip 1 before mip 0");
            Assert.AreEqual(4, r.PageWrites.Count);
            foreach (var b in bakes)
                Assert.IsTrue(r.PageWrites.Contains((r.PageIndex(b.key), (uint)b.slot + 1u)));
            Assert.AreEqual(5, r.PendingCount, "the rest waits for the next frames");
            r.Update(4, 16);
            Assert.AreEqual(0, r.PendingCount);
        }

        [Test]
        public void LeastRecentlyUsedIsEvictedAfterMinAge()
        {
            var r = new VgRvtResidency(3) { MinAge = 3 };
            int t = r.AddTerrain(2, 0, 1); // 1 pinned slot, 2 free
            r.Update(0, 8);
            uint a = VgRvtResidency.Key(t, 0, 0, 0), b = VgRvtResidency.Key(t, 0, 1, 0), c = VgRvtResidency.Key(t, 0, 2, 0);
            r.Report(a, 1);
            r.Report(b, 1);
            r.Update(1, 8);
            Assert.IsTrue(r.IsResident(a) && r.IsResident(b));
            // a keeps being used, b is not; c is requested: not before b is older than MinAge
            for (int frame = 2; frame <= 4; ++frame)
            {
                r.Report(a, frame);
                r.Report(c, frame);
                r.Update(frame, 8);
                Assert.IsFalse(r.IsResident(c), $"frame {frame}");
            }
            r.Report(a, 5);
            r.Report(c, 5);
            r.PageWrites.Clear();
            r.Update(5, 8);
            Assert.IsTrue(r.IsResident(c));
            Assert.IsTrue(r.IsResident(a));
            Assert.IsFalse(r.IsResident(b));
            Assert.AreEqual(1, r.EvictionsLastUpdate);
            Assert.AreEqual((r.PageIndex(b), 0u), r.PageWrites[0], "the evicted tile's entry is cleared before the new one is written");
        }

        [Test]
        public void InvalidateRebakesAndRemoveFreesEverything()
        {
            var r = new VgRvtResidency(16) { MinAge = 3 };
            int t0 = r.AddTerrain(2, 0, 1);
            int t1 = r.AddTerrain(2, 21, 1);
            r.Update(0, 8);
            uint k = VgRvtResidency.Key(t0, 0, 3, 3);
            r.Report(k, 1);
            r.Update(1, 8);
            Assert.AreEqual(3, r.ResidentCount);
            // UV rect of the lower-left quarter: the pinned top tile and nothing else of mip 0
            r.Invalidate(t0, 0f, 0f, 0.2f, 0.2f);
            Assert.IsFalse(r.IsResident(VgRvtResidency.Key(t0, 2, 0, 0)));
            Assert.IsTrue(r.IsResident(k));
            var bakes = r.Update(2, 8);
            Assert.AreEqual(1, bakes.Count);
            Assert.AreEqual(VgRvtResidency.Key(t0, 2, 0, 0), bakes[0].key);
            r.RemoveTerrain(t0);
            Assert.AreEqual(1, r.ResidentCount);
            Assert.IsTrue(r.IsResident(VgRvtResidency.Key(t1, 2, 0, 0)));
            // stale feedback of the removed terrain is ignored
            r.Report(k, 3);
            Assert.AreEqual(0, r.PendingCount);
            // its index is reused by the next terrain
            Assert.AreEqual(t0, r.AddTerrain(3, 42, 1));
        }

        [Test]
        public void UnconfirmedRequestsExpire()
        {
            var r = new VgRvtResidency(2) { MinAge = 4 };
            int t = r.AddTerrain(2, 0, 1);
            r.Update(0, 8);
            // atlas full of fresh tiles: the request waits, then expires without further reports
            r.Report(VgRvtResidency.Key(t, 0, 0, 0), 1);
            r.Update(1, 8);
            r.Report(VgRvtResidency.Key(t, 0, 1, 0), 2);
            r.Update(2, 8);
            Assert.AreEqual(1, r.PendingCount);
            r.Update(10, 8);
            Assert.AreEqual(0, r.PendingCount);
        }
    }
}

using NUnit.Framework;
using UnityEngine;

namespace VGeo.Tests
{
    /// <summary>
    /// M5 acceptance test: the software rasteriser must produce the same image as the hardware
    /// raster (same visibility ids, same depth up to edge rules). The threshold is raised so most
    /// clusters of the test rocks go through the software path.
    /// </summary>
    public class SoftwareRasterTests
    {
        [Test]
        public void SoftwareRaster_MatchesHardware()
        {
            VgRenderRig.RequireHdrp();
            using var rig = new VgRenderRig();
            if (!VgWorld.GetOrCreate().SoftwareRasterSupported)
                Assert.Ignore("software raster unsupported on this device (needs DXC + 64-bit buffer atomics)");

            rig.AddRock(Vector3.zero, 1f);
            rig.AddRock(new Vector3(1.6f, 0f, 2.5f), 0.8f);
            rig.AddRock(new Vector3(-2f, 0f, 6f), 1.3f);
            rig.LookFrom(new Vector3(0.4f, 0.8f, -3.5f), new Vector3(0f, 0.2f, 2f));
            var settings = VirtualGeometrySettings.Active;
            settings.visibilityBuffer = true;
            settings.occlusionCulling = false;
            settings.swRasterThreshold = 256f;

            settings.softwareRaster = false;
            var hardware = rig.Render(4);
            var noise = rig.Render(4);
            Assert.AreEqual(0, VgWorld.Instance.DebugReadSoftwareClusters(rig.Camera), "software raster must be off");
            settings.softwareRaster = true;
            var software = rig.Render(4);
            int swClusters = VgWorld.Instance.DebugReadSoftwareClusters(rig.Camera);

            var (floor, _) = VgRenderRig.Compare(hardware, noise, 24);
            var (mean, bad) = VgRenderRig.Compare(hardware, software, 24);
            Debug.Log($"[VGeo] software vs hardware raster: {swClusters} software clusters; mean |diff| {mean:F3}/255 (noise floor {floor:F3}), {bad} of {software.Length} pixels > 24");
            Assert.Greater(swClusters, 0, "no cluster went through the software raster");
            Assert.Greater(VgRenderRig.Coverage(software), software.Length / 10, "nothing rendered");
            Assert.Less(mean, floor + 0.3, "software raster changed the image");
            Assert.Less(bad, software.Length / 1000, "software raster changed the image (> 0.1% pixels)");
        }
    }
}

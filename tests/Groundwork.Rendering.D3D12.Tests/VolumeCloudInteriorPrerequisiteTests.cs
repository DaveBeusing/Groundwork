using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraCloudOnlyForegroundTraversesLayerWithinOnePublication()
    {
        // Fixed R128 world, one existing 64-brick publication: its fine X range is
        // 65..191. All eyes remain inside it and outside the opaque mesh envelope.
        // This is a native capability prerequisite, not R4096/WYU flight qualification.
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true);
        run.CaptureOpticalTiles = true;
        try
        {
            var installed = run.Installed;
            foreach (var (eye, phase) in new[] { (152f, "below"), (168f, "inside"), (184f, "above") })
            {
                var camera = run.Camera() with { Position = new(eye, 0, 0) };
                var sky = VolumeCloudSky() with
                {
                    EyeMeters = new(eye, 0, 0), Aurora = null, GroundFog = null,
                    RayleighScattering = Vector3.Zero, AerosolScattering = Vector3.Zero,
                    RayleighExtinction = Vector3.Zero, AerosolExtinction = Vector3.Zero,
                    Optical = VolumeCloudSky().Optical!.Value with { VolumeForeground = true },
                    Clouds = VolumeCloudSky().Clouds!.Value with { BaseAltitudeMeters = 32, ThicknessMeters = 16 },
                };
                var baseline = await run.Draw(camera with { Sky = sky with { Optical = null, Clouds = null, CloudLighting = null } });
                var zero = await run.Draw(camera with { Sky = sky with { Clouds = sky.Clouds!.Value with
                    { ExtinctionPerMeter = Vector3.Zero, SourceRadiancePerMeter = Vector3.Zero } } });
                AssertVolumeAuroraSame(baseline.Pixels, zero.Pixels);
                var actual = await run.Draw(camera with { Sky = sky });
                Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus,
                    $"{phase}: foreground refused: {actual.Snapshot.VolumeOpticalReason}.");
                Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
                Assert.IsTrue(run.OpticalTileWords.TryGetValue(actual.Sequence, out var words));
                Assert.IsNotNull(words);
                int opaque = 0, changedOpaque = 0, changedSky = 0;
                for (int y = 0; y < baseline.Pixels.Height; y++)
                for (int x = 0; x < baseline.Pixels.Width; x++)
                {
                    float depth = baseline.Pixels.DepthAt(x, y);
                    Assert.AreEqual(depth, actual.Pixels.DepthAt(x, y), $"{phase}: depth changed.");
                    bool same = baseline.Pixels.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y));
                    bool rgbChanged = !baseline.Pixels.ColorAt(x, y)[..3].SequenceEqual(actual.Pixels.ColorAt(x, y)[..3]);
                    double weight = VolumeSeamWeight(words, baseline.Pixels.Width, baseline.Pixels.Height, x, y);
                    if (depth < 1)
                    {
                        opaque++;
                        if (phase == "below")
                            Assert.IsTrue(same, "A below-layer opaque prefix cannot contain the higher cloud shell.");
                        if (rgbChanged) changedOpaque++;
                    }
                    else if (weight == 0)
                        Assert.IsTrue(same, $"{phase}: unproved clear-depth RGBA changed.");
                    else if (rgbChanged) changedSky++;
                }
                Assert.IsGreaterThan(0, opaque, $"{phase}: require actual opaque depth.");
                Assert.IsGreaterThan(0, changedSky, $"{phase}: require actual cloud RGB, not status or alpha alone.");
                if (phase != "below")
                    Assert.IsGreaterThan(0, changedOpaque, $"{phase}: require actual cloud transport before opaque depth.");
                Assert.AreEqual(installed, run.Installed, "Cloud traversal must retain the same publication.");
                Assert.AreEqual(1, run.Executions[actual.Sequence]);
                var disabled = await run.Draw(camera with { Sky = sky with
                    { Optical = sky.Optical!.Value with { VolumeForeground = false } } });
                Assert.AreNotEqual(D3D12OpticalStatus.ReadyRasterForeground, disabled.Snapshot.OpticalStatus);
                Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.CloudSourceOverlapsGeometry,
                    disabled.Snapshot.VolumeOpticalReason, "The existing below-layer source guard must remain binding.");
                AssertVolumeAuroraSame(baseline.Pixels, disabled.Pixels);
                SaveVolumeSeamEvidence(baseline.Pixels, actual.Pixels, "cloud-interior-" + phase);
            }
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }
}
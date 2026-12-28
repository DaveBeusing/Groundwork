using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly CloudLayers ClosedDeck = new(42, Vector3.UnitX, new(64, 32, 1, 512, 24, 0, 0, 0), default, default);
    private static readonly CloudLayers BrokenLayers = new(42, Vector3.UnitX, new(64, 16, .4f, 20, 24, 1, 0, 0),
        new(84, 4, .4f, 4, 20, 0, 0, 0), new(100, 8, .5f, .5f, 24, 0, 1, 0));

    private static RenderSky WithCloudLayers(RenderSky sky, CloudLayers layers) => sky with { Clouds = null, CloudLayers = layers };

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputCloudLayersDrawBehindCurrentDepth()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        run.CaptureOpticalTiles = true;
        var baseline = (await run.Draw(run.Camera())).Pixels;
        var plain = VolumeCloudSky() with { Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true } };
        foreach (var layers in new[] { BrokenLayers, ClosedDeck })
        {
            var sky = WithCloudLayers(plain, layers);
            var actual = await run.Draw(run.Camera() with { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, actual.Snapshot.OpticalStatus, $"Refused: {actual.Snapshot.VolumeOpticalReason}.");
            Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.AreEqual(1, run.Executions[actual.Sequence]);
            SaveVolumeSeamEvidence(baseline, actual.Pixels, layers == ClosedDeck ? "cloud-deck" : "cloud-layers");
            var words = run.OpticalTileWords[actual.Sequence];
            int kept = 0, changed = 0;
            for (var y = 0; y < baseline.Height; y++)
            for (var x = 0; x < baseline.Width; x++)
            {
                Assert.AreEqual(baseline.DepthAt(x, y), actual.Pixels.DepthAt(x, y));
                var same = baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y));
                if (baseline.DepthAt(x, y) < 1 || VolumeSeamWeight(words, baseline.Width, baseline.Height, x, y) == 0)
                {
                    kept++;
                    Assert.IsTrue(same, $"Cloud layers changed a pixel without authority at {x},{y}.");
                }
                else if (!same) changed++;
            }
            Assert.IsGreaterThan(0, kept);
            Assert.IsGreaterThan(0, changed);
            AssertVolumeAuroraSame(actual.Pixels, (await run.Draw(run.Camera() with { Sky = sky })).Pixels);

            // The reduced level serves the single cloud profile only. Layers keep the full resolution and its memory.
            var reduced = await run.Draw(run.Camera() with { Sky = WithReducedClouds(sky) });
            AssertVolumeAuroraSame(actual.Pixels, reduced.Pixels);
            Assert.AreEqual(actual.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes,
                reduced.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputClosedDeckHidesTheAuroraAbove()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, sceneColor: PlainSceneOutput);
        var aurora = VolumeAuroraNativeRun.Sky().Aurora!.Value with { BaseAltitudeMeters = 100, ThicknessMeters = 24 };
        var clear = VolumeCloudSky();
        Assert.AreEqual(0, await LargestChange(ClosedDeck, 3));
        Assert.IsGreaterThan(0, await LargestChange(BrokenLayers with { Middle = default, High = default }, 3),
            "Gaps must show the aurora.");

        async Task<int> LargestChange(CloudLayers layers, int tolerance)
        {
            var sky = WithCloudLayers(clear, layers);
            var without = await run.Draw(run.Camera() with { Sky = sky });
            var with = await run.Draw(run.Camera() with { Sky = sky with { Aurora = aurora } });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, without.Snapshot.OpticalStatus, $"{without.Snapshot.VolumeOpticalReason}");
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, with.Snapshot.OpticalStatus, $"{with.Snapshot.VolumeOpticalReason}");
            var visible = 0;
            for (var y = 0; y < with.Pixels.Height; y++)
            for (var x = 0; x < with.Pixels.Width; x++)
            for (var channel = 0; channel < 3; channel++)
                if (Math.Abs(with.Pixels.ColorAt(x, y)[channel] - without.Pixels.ColorAt(x, y)[channel]) > tolerance) visible++;
            return visible;
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputCloudLayersComposeForegroundAndFog()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        var camera = run.NaturalCamera(rise: .1f);
        var natural = run.NaturalSky(rise: .1f);
        var sky = natural with
        {
            CloudLayers = BrokenLayers, GroundFog = null,
            CloudLighting = new CloudIllumination(natural.SunDirection, Vector3.Zero, new(.2f, .3f, .4f), .9f, 64, 4),
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var bare = await run.Draw(camera with { Sky = sky with { CloudLayers = null, CloudLighting = null } });
        var clouds = await run.Draw(camera with { Sky = sky });
        var fog = await run.Draw(camera with { Sky = sky with { GroundFog = VisibleGroundFog } });
        foreach (var frame in new[] { clouds, fog })
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus, $"Refused: {frame.Snapshot.VolumeOpticalReason}.");
        SaveVolumeSeamEvidence(clouds.Pixels, fog.Pixels, "cloud-layers-foreground");
        int skyChanged = 0, opaqueFog = 0;
        for (var y = 0; y < clouds.Pixels.Height; y++)
        for (var x = 0; x < clouds.Pixels.Width; x++)
        {
            Assert.AreEqual(bare.Pixels.DepthAt(x, y), clouds.Pixels.DepthAt(x, y));
            Assert.AreEqual(bare.Pixels.DepthAt(x, y), fog.Pixels.DepthAt(x, y));
            if (clouds.Pixels.DepthAt(x, y) == 1)
            {
                if (!bare.Pixels.ColorAt(x, y).SequenceEqual(clouds.Pixels.ColorAt(x, y))) skyChanged++;
            }
            else if (!clouds.Pixels.ColorAt(x, y).SequenceEqual(fog.Pixels.ColorAt(x, y))) opaqueFog++;
        }
        Assert.IsGreaterThan(0, skyChanged);
        Assert.IsGreaterThan(0, opaqueFog);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraCloudLayersWithoutSceneOutputKeepThePlainSky()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        var refused = await run.Draw(run.Camera() with { Sky = WithCloudLayers(VolumeCloudSky(), ClosedDeck) });
        Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, refused.Snapshot.OpticalStatus);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.UnsupportedProfile, refused.Snapshot.VolumeOpticalReason);
        AssertVolumeAuroraSame(run.FirstPixels, refused.Pixels);
    }
}

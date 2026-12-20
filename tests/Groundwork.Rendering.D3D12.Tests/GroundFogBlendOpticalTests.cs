using System.Numerics;
using Groundwork.Rendering.Optics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraGroundFogBlendRetainsEndpointsDepthAndUnprovedPixels()
    {
        var footprint = new NorthGroundFogFootprint(3d / 1024, 5d / 1024, 3d / 1024, 5d / 1024, 4096);
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, foregroundPreview: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16), preparedGroundFog: footprint);
        run.CaptureOpticalTiles = true;
        var sky = run.NaturalSky() with { Aurora = null };
        sky = sky with { Optical = sky.Optical!.Value with { VolumeForeground = true }, Clouds = VolumeCloudSky().Clouds };
        var radial = Vector3.Normalize(sky.EyeMeters);
        var east = Vector3.Normalize(Vector3.UnitX - radial * Vector3.Dot(Vector3.UnitX, radial));
        var forward = Vector3.Normalize(east - radial);
        var up = Vector3.Normalize(Vector3.Cross(Vector3.Cross(forward, radial), forward));
        sky = sky with { Forward = forward, Up = up };
        var camera = run.NaturalCamera() with { Forward = forward, Up = up };
        var clear = await run.Draw(camera with { Sky = sky });
        var profile = new GroundFogProfile(GroundFogShape.ValleyMist, 0, 128, 16, .8f,
            new(.02f), new(.1f, .15f, .2f));
        var valley = await run.Draw(camera with { Sky = sky with { GroundFog = profile } });
        var explicitValley = await run.Draw(camera with { Sky = sky with { GroundFog = profile with { MountainHazeBlend = 0 } } });
        AssertVolumeAuroraSame(valley.Pixels, explicitValley.Pixels);
        var mountain = await run.Draw(camera with { Sky = sky with { GroundFog = profile with { Shape = GroundFogShape.MountainHaze } } });
        var explicitMountain = await run.Draw(camera with { Sky = sky with { GroundFog = profile with { MountainHazeBlend = 1 } } });
        AssertVolumeAuroraSame(mountain.Pixels, explicitMountain.Pixels);
        var mixed = await run.Draw(camera with { Sky = sky with { GroundFog = profile with { MountainHazeBlend = .5f } } });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, mixed.Snapshot.OpticalStatus);
        Assert.IsTrue(run.OpticalTileWords.TryGetValue(mixed.Sequence, out var words));
        Assert.IsNotNull(words);
        int changed = 0, differsFromValley = 0, differsFromMountain = 0;
        for (int y = 0; y < clear.Pixels.Height; y++)
        for (int x = 0; x < clear.Pixels.Width; x++)
        {
            Assert.AreEqual(clear.Pixels.DepthAt(x, y), mixed.Pixels.DepthAt(x, y));
            int bit = y * GpuOpticalRasterCoverage.Rows / clear.Pixels.Height * GpuOpticalRasterCoverage.Columns +
                x * GpuOpticalRasterCoverage.Columns / clear.Pixels.Width;
            if (clear.Pixels.DepthAt(x, y) == 1 && (words[bit >> 5] & (1u << (bit & 31))) == 0)
                Assert.IsTrue(clear.Pixels.ColorAt(x, y).SequenceEqual(mixed.Pixels.ColorAt(x, y)));
            else
            {
                var mixedRgb = mixed.Pixels.ColorAt(x, y)[..3];
                if (!clear.Pixels.ColorAt(x, y)[..3].SequenceEqual(mixedRgb)) changed++;
                if (!valley.Pixels.ColorAt(x, y)[..3].SequenceEqual(mixedRgb)) differsFromValley++;
                if (!mountain.Pixels.ColorAt(x, y)[..3].SequenceEqual(mixedRgb)) differsFromMountain++;
            }
        }
        Assert.IsGreaterThan(0, changed, "A real prepared field must produce visible blended fog.");
        Assert.IsGreaterThan(0, differsFromValley, "The mixed provider must not silently render the valley endpoint.");
        Assert.IsGreaterThan(0, differsFromMountain, "The mixed provider must not silently render the mountain endpoint.");
        SaveVolumeSeamEvidence(clear.Pixels, mixed.Pixels, "ground-fog-blend");
    }
}

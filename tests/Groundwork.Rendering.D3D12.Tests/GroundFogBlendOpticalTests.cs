using System.Numerics;
using Groundwork.Rendering.Optics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraRegionalBlendRetainsEndpointsDepthAndUnprovedPixels()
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

    // The fog range is a few metres long. Sharing samples by length alone skips it on
    // shallow rays and leaves a hard edge in the sky that moves with the sample count.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeGroundFogKeepsItsSkyCoverageAtHalfTheSamples()
    {
        var footprint = new NorthGroundFogFootprint(3d / 1024, 5d / 1024, 3d / 1024, 5d / 1024, 4096);
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, foregroundPreview: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16), preparedGroundFog: footprint);
        var natural = run.NaturalSky(rise: .3f);
        var camera = run.NaturalCamera(rise: .3f);
        var profile = new GroundFogProfile(GroundFogShape.ValleyMist, 0, 128, 16, .8f, new(.02f), new(.1f, .15f, .2f));

        async Task<OffscreenFrame> Draw(RenderOpticalQuality quality, GroundFogProfile? fog)
        {
            var sky = natural with
            {
                // The route needs a medium for the clear frame. Bright clouds would hide the fog.
                Aurora = null, Clouds = VolumeCloudSky().Clouds!.Value with { Coverage = 0 }, GroundFog = fog,
                Optical = new(1, quality) { VolumeSky = true, VolumeForeground = true },
            };
            var drawn = await run.Draw(camera with { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus,
                $"Refused: {drawn.Snapshot.VolumeOpticalReason}.");
            return drawn.Pixels;
        }

        var clearFull = await Draw(RenderOpticalQuality.FullResolution128, null);
        var full = await Draw(RenderOpticalQuality.FullResolution128, profile);
        var clearHalf = await Draw(RenderOpticalQuality.FullResolution64, null);
        var half = await Draw(RenderOpticalQuality.FullResolution64, profile);
        int foggy = 0, lost = 0;
        for (int y = 0; y < full.Height; y++)
        for (int x = 0; x < full.Width; x++)
        {
            if (full.DepthAt(x, y) != 1) continue;
            int atFull = Math.Abs(full.ColorAt(x, y)[2] - clearFull.ColorAt(x, y)[2]);
            int atHalf = Math.Abs(half.ColorAt(x, y)[2] - clearHalf.ColorAt(x, y)[2]);
            if (Math.Max(atFull, atHalf) < 24) continue;
            foggy++;
            if (Math.Min(atFull, atHalf) < 8) lost++;
        }
        Console.WriteLine($"Ground fog in front of the sky: {foggy} pixels, {lost} lost.");
        SaveVolumeSeamEvidence(half, full, "ground-fog-samples");
        Assert.IsGreaterThan(0, foggy, "The view must contain fog in front of the sky.");
        Assert.AreEqual(0, lost, $"{lost} of {foggy} sky pixels lose their fog when the sample count changes.");
    }
}

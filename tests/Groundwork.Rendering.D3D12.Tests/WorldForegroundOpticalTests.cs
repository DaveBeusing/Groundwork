using System.Numerics;
using Groundwork.Rendering.Optics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static RenderSky WorldForegroundSky()
    {
        var sky = VolumeCloudSky();
        return sky with { Optical = sky.Optical!.Value with { VolumeForeground = true } };
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundClipsOpaqueAndPreservesUnprovedPixels()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true);
        run.CaptureOpticalTiles = true;
        var baseline = run.FirstPixels;
        var camera = run.Camera();
        var sky = WorldForegroundSky();
        var actual = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus,
            $"Foreground refused: {actual.Snapshot.VolumeOpticalReason}.");
        Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        Assert.IsTrue(run.OpticalTileWords.TryGetValue(actual.Sequence, out var words));
        Assert.IsNotNull(words);
        int changedOpaqueRgb = 0, changedSkyRgb = 0, unproved = 0;
        for (int y = 0; y < baseline.Height; y++)
        for (int x = 0; x < baseline.Width; x++)
        {
            Assert.AreEqual(baseline.DepthAt(x, y), actual.Pixels.DepthAt(x, y), "Replay changed raster depth.");
            int bit = y * GpuOpticalRasterCoverage.Rows / baseline.Height * GpuOpticalRasterCoverage.Columns +
                x * GpuOpticalRasterCoverage.Columns / baseline.Width;
            bool certified = (words[bit >> 5] & (1u << (bit & 31))) != 0;
            bool rgbChanged = !baseline.ColorAt(x, y)[..3].SequenceEqual(actual.Pixels.ColorAt(x, y)[..3]);
            if (!certified)
            {
                unproved++;
                Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y)),
                    $"Unproved fallback changed RGBA at ({x},{y}).");
            }
            else if (rgbChanged)
            {
                if (baseline.DepthAt(x, y) < 1) changedOpaqueRgb++;
                else changedSkyRgb++;
            }
        }
        Assert.IsGreaterThan(0, unproved);
        Assert.IsGreaterThan(0, changedOpaqueRgb, "Require actual foreground RGB transport, not sky-only or alpha-only success.");
        Assert.IsGreaterThan(0, changedSkyRgb);
        var paused = await run.Draw(camera with { Sky = sky });
        AssertVolumeAuroraSame(actual.Pixels, paused.Pixels);
        Assert.AreEqual(1, run.Executions[actual.Sequence]);
        run.RejectNextOpticalRecording = true;
        var rejected = await run.Draw(camera with { Sky = sky });
        Assert.IsFalse(run.RejectNextOpticalRecording, "Reject hook did not reach actual foreground recording.");
        AssertVolumeAuroraSame(baseline, rejected.Pixels);
        Assert.AreEqual(1, run.Executions[rejected.Sequence], "Rejected optical list must never execute beside legacy fallback.");
        Assert.IsTrue(camera.View.Frame.TryRebase(new PlanetVector(32, 0, 0), out var shifted));
        var next = run.Terrain.ChangeView(shifted, camera.View.RendererEpoch);
        var sequence = checked(rejected.Sequence + 1);
        Assert.AreEqual(RenderSubmissionResult.InvalidFrame,
            run.Renderer.TrySubmitVolumeCamera(run.Installed.Generation, sequence, camera with { Sky = sky }),
            "An old foreground request must not reuse coverage after a real view cut.");
        Assert.AreEqual(RenderSubmissionResult.Accepted, run.Renderer.TrySubmitVolumeMask(next, sequence, Vector4.Zero));
        await AwaitStatus(run.Renderer, state => state.LastPresentedSequence == sequence, run.Token);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundRequiresTypedStartupOptIn()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        var actual = await run.Draw(run.Camera() with { Sky = WorldForegroundSky() });
        Assert.AreNotEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(run.FirstPixels, actual.Pixels);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraWorldForegroundMissingHeightAddsNoInventedFog()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: true);
        var noFog = await run.Draw(run.Camera() with { Sky = WorldForegroundSky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, noFog.Snapshot.OpticalStatus);
        var sky = WorldForegroundSky() with {
            GroundFog = new(GroundFogShape.ValleyMist, -8, 32, 16, .5f, new Vector3(.01f), new Vector3(.02f))
        };
        var actual = await run.Draw(run.Camera() with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, actual.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(noFog.Pixels, actual.Pixels);
    }
}

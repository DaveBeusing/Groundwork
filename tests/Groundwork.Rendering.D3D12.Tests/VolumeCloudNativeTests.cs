using System.Numerics;
using System.Reflection;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraAndCloudSkyPreserveActualOpaqueAndUncertifiedPixels()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        run.CaptureOpticalTiles = true;
        try
        {
            var camera = run.Camera();
            var cloudOnly = VolumeCloudSky();
            var baseline = run.FirstPixels;
            foreach (var sky in new[] {
                cloudOnly,
                cloudOnly with { Aurora = VolumeAuroraNativeRun.Sky(activity: 0).Aurora },
                cloudOnly with { Aurora = VolumeAuroraNativeRun.Sky().Aurora } })
            {
                var actual = await run.Draw(camera with { Sky = sky });
                Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, actual.Snapshot.OpticalStatus,
                    $"Cloud sky refused: {actual.Snapshot.VolumeOpticalReason}.");
                Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples, actual.Snapshot.VolumeOpticalReason);
                Assert.IsTrue(actual.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
                Assert.IsTrue(run.OpticalTileWords.TryGetValue(actual.Sequence, out var words),
                    "The mask must be copied from the actual admitted draw before execution.");
                Assert.IsNotNull(words);
                int opaque = 0, unprovenSky = 0, changedCertifiedSky = 0;
                for (int y = 0; y < baseline.Height; y++)
                for (int x = 0; x < baseline.Width; x++)
                {
                    Assert.AreEqual(baseline.DepthAt(x, y), actual.Pixels.DepthAt(x, y));
                    int tileX = x * GpuOpticalRasterCoverage.Columns / baseline.Width;
                    int tileY = y * GpuOpticalRasterCoverage.Rows / baseline.Height;
                    int bit = tileY * GpuOpticalRasterCoverage.Columns + tileX;
                    bool certified = (words[bit >> 5] & (1u << (bit & 31))) != 0;
                    bool same = baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y));
                    if (baseline.DepthAt(x, y) != 1)
                    {
                        opaque++;
                        Assert.IsTrue(same, $"Opaque cloud fallback changed at ({x},{y}).");
                    }
                    else if (!certified)
                    {
                        unprovenSky++;
                        Assert.IsTrue(same, $"Uncertified no-hit cloud fallback changed at ({x},{y}).");
                    }
                    else if (!same) changedCertifiedSky++;
                }
                Assert.IsGreaterThan(0, opaque);
                Assert.IsGreaterThan(0, unprovenSky, "Exercise actual unproven no-hit samples, not merely unlit admitted samples.");
                Assert.IsGreaterThan(0, changedCertifiedSky);
                var paused = await run.Draw(camera with { Sky = sky });
                AssertVolumeAuroraSame(actual.Pixels, paused.Pixels);
                Assert.AreEqual(1, run.Executions[actual.Sequence]);
                Assert.AreEqual(1, run.Executions[paused.Sequence]);
                Assert.IsTrue(VolumeAuroraReferenceHdrIsAbsent(run.Gpu));
            }
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraAndCloudBlendOffsetAndZeroCoverageRetainTheTransportBranch()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        try
        {
            var sky = VolumeCloudSky();
            var first = await run.Draw(run.Camera() with { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, first.Snapshot.OpticalStatus);
            var moved = await run.Draw(run.Camera() with { Sky = sky with {
                Clouds = sky.Clouds!.Value with { AdvectionOffsetCells = new Vector3(11, 17, 23) } } });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, moved.Snapshot.OpticalStatus);
            int changed = 0;
            for (int y = 0; y < first.Pixels.Height; y++)
            for (int x = 0; x < first.Pixels.Width; x++)
                if (!first.Pixels.ColorAt(x, y).SequenceEqual(moved.Pixels.ColorAt(x, y))) changed++;
            Assert.IsGreaterThan(0, changed, "A changed explicit phase must affect the genuine rendered cloud field.");
            var zeroSky = sky with { Clouds = sky.Clouds!.Value with { Coverage = 0 } };
            var zero = await run.Draw(run.Camera() with { Sky = zeroSky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, zero.Snapshot.OpticalStatus);
            Assert.IsFalse(VolumeCloudPipelineIsAbsent(run.Gpu));
            Assert.IsTrue(zero.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            var paused = await run.Draw(run.Camera() with { Sky = zeroSky });
            AssertVolumeAuroraSame(zero.Pixels, paused.Pixels);
            Assert.AreEqual(1, run.Executions[zero.Sequence]);
            Assert.AreEqual(1, run.Executions[paused.Sequence]);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraAndCloudInnerOverlapSelectsExactLegacy()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        run.CaptureOpticalTiles = true;
        try
        {
            var sky = VolumeCloudSky();
            var denied = await run.Draw(run.Camera() with {
                Sky = sky with { Clouds = sky.Clouds!.Value with { BaseAltitudeMeters = 16 } } });
            Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, denied.Snapshot.OpticalStatus);
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.CloudSourceOverlapsGeometry, denied.Snapshot.VolumeOpticalReason);
            AssertVolumeAuroraSame(run.FirstPixels, denied.Pixels);
            Assert.AreEqual(1, run.Executions[denied.Sequence]);
            Assert.IsFalse(denied.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.IsFalse(run.OpticalTileWords.ContainsKey(denied.Sequence));
            var ready = await run.Draw(run.Camera() with { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, ready.Snapshot.OpticalStatus);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraAndCloudLazyPipelineFailureRetriesWithOneLegacySubmission()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        run.CaptureOpticalTiles = true;
        try
        {
            // Prepare the old Aurora route first; cloud PSO creation must remain independent and lazy.
            var aurora = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, aurora.Snapshot.OpticalStatus);
            Assert.IsTrue(VolumeCloudPipelineIsAbsent(run.Gpu));
            int attempts = 0;
            run.Gpu.VolumeCloudOpticalPipelineFailureForTests = () =>
            {
                Interlocked.Increment(ref attempts);
                return unchecked((int)0x80070057);
            };
            var denied = await run.Draw(run.Camera() with { Sky = VolumeCloudSky() });
            Assert.AreEqual(1, attempts);
            Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, denied.Snapshot.OpticalStatus);
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.OptionalResourcesUnavailable, denied.Snapshot.VolumeOpticalReason);
            AssertVolumeAuroraSame(run.FirstPixels, denied.Pixels);
            Assert.AreEqual(1, run.Executions[denied.Sequence]);
            Assert.IsFalse(denied.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.IsFalse(run.OpticalTileWords.ContainsKey(denied.Sequence));
            Assert.IsTrue(VolumeCloudPipelineIsAbsent(run.Gpu));
            run.Gpu.VolumeCloudOpticalPipelineFailureForTests = null;
            var ready = await run.Draw(run.Camera() with { Sky = VolumeCloudSky() });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, ready.Snapshot.OpticalStatus);
            Assert.IsFalse(VolumeCloudPipelineIsAbsent(run.Gpu));
            Assert.AreEqual(1, run.Executions[ready.Sequence]);
            Assert.IsTrue(VolumeAuroraReferenceHdrIsAbsent(run.Gpu));
            Assert.IsLessThanOrEqualTo(9UL * 1024 * 1024 + 65536,
                ready.Snapshot.GetBalance(D3D12ResourceOwner.Optical).LiveBytes);
            run.RejectNextOpticalRecording = true;
            var discarded = await run.Draw(run.Camera() with { Sky = VolumeCloudSky() });
            Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, discarded.Snapshot.OpticalStatus);
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.OpaqueBindingsUnavailable, discarded.Snapshot.VolumeOpticalReason);
            AssertVolumeAuroraSame(run.FirstPixels, discarded.Pixels);
            Assert.AreEqual(1, run.Executions[discarded.Sequence]);
            Assert.IsFalse(discarded.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.IsFalse(run.RejectNextOpticalRecording);
            var recovered = await run.Draw(run.Camera() with { Sky = VolumeCloudSky() });
            AssertVolumeAuroraSame(ready.Pixels, recovered.Pixels);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
        finally { run.Gpu.VolumeCloudOpticalPipelineFailureForTests = null; }
    }

    private static RenderSky VolumeCloudSky()
    {
        var sky = VolumeAuroraNativeRun.Sky() with { Aurora = null };
        return sky with {
            Clouds = new CloudProfile(CloudShape.Stratus, 42, 0, 64, 32, 24,
                new(2, 0, 0), 1, new(.02f), new(.03f, .04f, .05f))
                { FormationWeights = new Vector4(.25f), AdvectionOffsetCells = new Vector3(1, 2, 3) },
            CloudLighting = new CloudIllumination(sky.SunDirection, Vector3.Zero, new(.2f, .3f, .4f), .9f, 64, 4)
        };
    }

    private static unsafe bool VolumeCloudPipelineIsAbsent(GpuDevice gpu) =>
        Pointer.Unbox(typeof(GpuDevice).GetField("_volumeCloudOpticalPipeline",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(gpu)!) == null;
}

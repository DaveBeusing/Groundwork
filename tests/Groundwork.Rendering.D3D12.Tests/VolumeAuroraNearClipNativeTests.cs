using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task WarpVolumeAuroraIncidentNearClipAdmitsStandingSphereView() => VerifyIncidentNearClipNative(true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task HardwareVolumeAuroraIncidentNearClipAdmitsStandingSphereView() => VerifyIncidentNearClipNative(false);

    private static async Task VerifyIncidentNearClipNative(bool warp)
    {
        // Existing synthetic radius128 sphere/seed42 fixture. No user save,
        // invented coverage receipt, prop stream or camera-matrix override.
        await using var run = await VolumeAuroraNativeRun.Start(warp);
        try
        {
            Assert.IsNull(run.Props);
            var eye = new PlanetVector(129.65, 0, 0);
            var sky = VolumeAuroraNativeRun.Sky() with { EyeMeters = new(129.65f, 0, 0) };
            var camera = run.Camera() with { Position = eye, Sky = sky with { Aurora = null, Optical = null } };
            var legacy = await run.Draw(camera);
            var active = await run.Draw(camera with { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, active.Snapshot.OpticalStatus,
                $"Synthetic standing-eye nearclip admission denied: {active.Snapshot.VolumeOpticalReason}.");
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples, active.Snapshot.VolumeOpticalReason);
            Assert.IsTrue(active.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.AreEqual(0, active.Snapshot.GetBalance(D3D12ResourceOwner.Props).Live);
            var opaque = 0;
            var changedSky = 0;
            for (var y = 0; y < legacy.Pixels.Height; y++)
            for (var x = 0; x < legacy.Pixels.Width; x++)
            {
                var depth = legacy.Pixels.DepthAt(x, y);
                Assert.AreEqual(depth, active.Pixels.DepthAt(x, y));
                var same = legacy.Pixels.ColorAt(x, y).SequenceEqual(active.Pixels.ColorAt(x, y));
                if (depth != 1)
                {
                    opaque++;
                    Assert.IsTrue(same, $"Canonical opaque RGBA8 differs at ({x},{y}).");
                }
                else if (!same) changedSky++;
            }
            Assert.IsGreaterThan(0, opaque, "This actual walking-height view must rasterize its canonical sphere terrain.");
            Assert.IsGreaterThan(0, changedSky, "The admitted path must produce real Aurora in authenticated no-hit samples.");
            Assert.AreEqual(1, run.Executions[active.Sequence]);
            var dormant = await run.Draw(camera with { Sky = sky with { Aurora = sky.Aurora!.Value with { Activity = 0 } } });
            AssertVolumeAuroraSame(legacy.Pixels, dormant.Pixels);
            Assert.IsFalse(dormant.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            // Actual owner view change revokes the old frame; a retained coverage
            // object cannot authorize this unchanged old-camera submission.
            Assert.IsTrue(camera.View.Frame.TryRebase(new PlanetVector(32, 0, 0), out var shifted));
            var next = run.Terrain.ChangeView(shifted, camera.View.RendererEpoch);
            var sequence = checked(dormant.Sequence + 1);
            Assert.AreEqual(RenderSubmissionResult.InvalidFrame,
                run.Renderer.TrySubmitVolumeCamera(run.Installed.Generation, sequence, camera with { Sky = sky }));
            Assert.AreEqual(RenderSubmissionResult.Accepted, run.Renderer.TrySubmitVolumeMask(next, sequence, Vector4.Zero));
            await AwaitStatus(run.Renderer, state => state.LastPresentedSequence == sequence, run.Token);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
        // Existing fixture ends retained-session custody before the owner report,
        // requires Optical Live/Retained0 and strict Debug/DRED live-object cleanup.
    }
}

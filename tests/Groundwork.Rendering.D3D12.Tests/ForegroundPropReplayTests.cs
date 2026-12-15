using System.Numerics;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static RenderSky ForegroundPropSky() => AuroraOpticalSky() with
    {
        EyeMeters = new(0, 4396, 0), Forward = -Vector3.UnitZ, Up = Vector3.UnitY,
        VerticalFieldOfView = MathF.PI / 4, Aurora = null
    };

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraForegroundPropsReusePreparedOpaqueAndCutoutDepth()
    {
        foreach (bool cutout in new[] { false, true })
        {
            var executions = new List<D3D12OpticalStatus>();
            GpuDevice? device = null;
            using var f = new PropUvFixture(true, alphaMaskRequired: cutout, varyingMaskUvs: true,
                foregroundReference: true, hooks: new(BeforeExecute: _ => executions.Add(device!.OpticalStatusForTests)));
            device = f.Gpu;
            byte[] left = [255, 0, 0, (byte)(cutout ? 0 : 255)];
            var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, left, [0, 255, 0, 255]);
            var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
                new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))), alphaMaskCutoff: cutout ? .5f : null)[0];
            f.Upload(target, texture);
            var cut = f.Capture();
            var sky = ForegroundPropSky();
            var legacySky = sky with { Optical = null, Aurora = null };
            f.Gpu.SelectTerrainMaterials(cut, f.Stream);
            var baseline = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(legacySky));
            var resident = f.Props.ReadStatistics();
            Assert.AreEqual(1, resident.Draws);
            Assert.IsGreaterThan(0, resident.PayloadBytes, "The cold frame must perform a genuine prop payload upload.");
            Assert.IsGreaterThan(0, resident.MetadataBytes, "The cold frame must write genuine prop references.");
            Assert.IsGreaterThan(0, resident.UploadBytes);
            var uploaded = f.Gpu.TextureStatistics.UploadedBytes;
            executions.Clear();
            f.Gpu.ForegroundOpticalReplayForTests = true;
            var actual = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(sky));
            Assert.AreEqual(D3D12OpticalStatus.Ready, f.Gpu.OpticalStatusForTests);
            Assert.HasCount(1, executions);
            Assert.AreEqual(D3D12OpticalStatus.Ready, executions[0]);
            var replay = f.Props.ReadStatistics();
            Assert.AreEqual(2, replay.Draws, "Legacy and HDR each record a real opaque prop draw.");
            Assert.AreEqual(1, replay.Instances, "One visible instance in the shared prepared cut; draw cost includes both passes.");
            Assert.AreEqual(0, replay.UploadBytes, "The warmed immutable payload/reference cut needs no second upload.");
            Assert.AreEqual(0, replay.PayloadBytes, "PayloadBytes measures writes in this frame, not resident storage.");
            Assert.AreEqual(0, replay.MetadataBytes, "A warmed replay must not rewrite the prepared references.");
            Assert.AreEqual(resident.NativeBytes, replay.NativeBytes);
            Assert.AreEqual(uploaded, f.Gpu.TextureStatistics.UploadedBytes);
            int unsupportedOpaque = 0, changedOpaque = 0, alpha = 0;
            for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                Assert.AreEqual(baseline.DepthAt(x, y), actual.DepthAt(x, y));
                if (x < 32)
                {
                    Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)), $"Unsupported RGBA changed at({x},{y}).");
                    if (baseline.DepthAt(x, y) < 1) unsupportedOpaque++;
                    if (baseline.ColorAt(x, y)[3] != 255) alpha++;
                }
                else if (baseline.DepthAt(x, y) < 1 && !baseline.ColorAt(x, y).Slice(0, 3).SequenceEqual(actual.ColorAt(x, y).Slice(0, 3))) changedOpaque++;
            }
            // In the cutout case the left side is a genuine aperture; opaque uses both halves.
            if (!cutout) { Assert.IsGreaterThan(0, unsupportedOpaque); Assert.IsGreaterThan(0, alpha); }
            else
            {
                Assert.AreEqual(1f, actual.DepthAt(24, 32), "The authored transparent half must retain clear depth.");
                Assert.IsLessThan(1f, actual.DepthAt(40, 32));
            }
            Assert.IsGreaterThan(0, changedOpaque);
            executions.Clear();
            var paused = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(sky));
            AssertPropUvSamePixels(actual, paused);
            Assert.HasCount(1, executions);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraForegroundPropsDenyTransparentAndMissingMaskWithExactLegacy()
    {
        foreach (bool transparent in new[] { false, true })
        {
            var executions = new List<D3D12OpticalStatus>();
            GpuDevice? device = null;
            using var f = new PropUvFixture(true, alphaMaskRequired: !transparent, varyingMaskUvs: true,
                foregroundReference: true, transparent: transparent,
                hooks: new(BeforeExecute: _ => executions.Add(device!.OpticalStatusForTests)));
            device = f.Gpu;
            var sky = ForegroundPropSky();
            if (!transparent)
            {
                var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [255, 0, 0, 0], [0, 255, 0, 255]);
                f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
                    new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))), alphaMaskCutoff: .5f);
                f.Gpu.SelectTerrainMaterials(f.Capture(), f.Stream); // Real pending mask; deliberately no upload.
            }
            var baseline = GpuDevice.RenderOffscreen(f.Gpu, 64, 64,
                f.CreateForegroundReferenceFrame(sky with { Optical = null, Aurora = null }));
            executions.Clear();
            f.Gpu.ForegroundOpticalReplayForTests = true;
            var denied = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(sky));
            var expected = transparent ? D3D12OpticalStatus.InvalidView : D3D12OpticalStatus.LegacyFallback;
            Assert.AreEqual(expected, f.Gpu.OpticalStatusForTests);
            Assert.HasCount(1, executions);
            Assert.AreEqual(expected, executions[0]);
            AssertPropUvSamePixels(baseline, denied);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraForegroundStalePropCutRejectsHdrListBeforeExecute()
    {
        var executions = new List<D3D12OpticalStatus>();
        GpuDevice? device = null;
        PropUvFixture? fixture = null;
        bool invalidate = false;
        int rejectedOpticalRecordings = 0;
        using var f = new PropUvFixture(true, foregroundReference: true,
            hooks: new(BeforeExecute: _ => executions.Add(device!.OpticalStatusForTests),
                BeforeValidateRecordedBindings: (_, _) =>
                {
                    if (device!.OpticalStatusForTests != D3D12OpticalStatus.Ready) return;
                    rejectedOpticalRecordings++;
                    if (!invalidate) return;
                    fixture!.InvalidateForegroundPropView();
                    invalidate = false;
                }));
        fixture = f; device = f.Gpu;
        // PBR-attributed props require a genuine published material row before
        // the optical list can reach the post-record validation hook.
        f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1));
        f.Gpu.SelectTerrainMaterials(f.Capture(), f.Stream);
        var sky = ForegroundPropSky();
        GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(sky with { Optical = null, Aurora = null }));
        Assert.AreEqual(1, f.Props.ReadStatistics().Draws, "The scalar palette must bind the actual baseline prop.");
        executions.Clear();
        f.Gpu.ForegroundOpticalReplayForTests = true;
        invalidate = true;
        var denied = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(sky));
        Assert.AreEqual(1, rejectedOpticalRecordings, "Discard the paired optical list instead of retrying it without props.");
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, f.Gpu.OpticalStatusForTests);
        Assert.HasCount(1, executions);
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, executions[0],
            "No Ready/HDR command list may execute after its recorded prop view becomes stale.");
        f.Gpu.ForegroundOpticalReplayForTests = false;
        var baseline = GpuDevice.RenderOffscreen(f.Gpu, 64, 64,
            f.CreateForegroundReferenceFrame(sky with { Optical = null, Aurora = null }));
        AssertPropUvSamePixels(baseline, denied);
    }
}

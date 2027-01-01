using System.Numerics;
using System.Reflection;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraForegroundKeepsTheLayersAmongPropsAndWhileTheyLoad()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, dormantGhosts: true, foregroundPreview: true,
            sceneColor: PlainSceneOutput);
        var props = run.Props!;
        var camera = run.Camera();
        var sky = WithCloudLayers(VolumeCloudSky(), ClosedDeck) with
        {
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var clear = await run.Draw(camera with { Sky = sky });
        AssertForeground(clear, "without props");

        // Loading: a request without a result.
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
        var pending = await run.Draw(camera with { Sky = sky });
        AssertForeground(pending, "while a cell loads");
        AssertVolumeAuroraSame(clear.Pixels, pending.Pixels);

        // The frame that installs a prop which reaches around the camera, and the frame after it.
        var ahead = camera.Forward * 1.5f;
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, default,
            [new(0, 0, new Vector3((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z) + ahead,
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), 1, uint.MaxValue)]));
        var installing = await run.Draw(camera with { Sky = sky });
        AssertForeground(installing, "while a prop is installed");
        // The foreground route draws the prop for both of its color targets.
        Assert.AreEqual(2, props.ReadStatistics().Draws);
        var near = await run.Draw(camera with { Sky = sky });
        AssertForeground(near, "inside the bounds of a prop");
        AssertVolumeAuroraSame(installing.Pixels, near.Pixels);
        var plain = await run.Draw(camera);
        SaveVolumeSeamEvidence(plain.Pixels, near.Pixels, "foreground-props");
        int covered = 0, changed = 0;
        for (var y = 0; y < plain.Pixels.Height; y++)
        for (var x = 0; x < plain.Pixels.Width; x++)
        {
            Assert.AreEqual(plain.Pixels.DepthAt(x, y), near.Pixels.DepthAt(x, y));
            if (clear.Pixels.DepthAt(x, y) != near.Pixels.DepthAt(x, y)) covered++;
            else if (near.Pixels.DepthAt(x, y) == 1 &&
                !plain.Pixels.ColorAt(x, y).SequenceEqual(near.Pixels.ColorAt(x, y))) changed++;
        }
        Console.WriteLine($"FOREGROUND PROPS covered={covered}; changed sky={changed}");
        Assert.IsGreaterThan(0, covered, "The prop must really be drawn.");
        Assert.IsGreaterThan(0, changed, "The deck must stay visible beside the prop.");

        // A transparent instance has no depth, so it blends over the composed frame and the deck stays behind it.
        var ghost = new PropCellKey(1, 0, 0);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(ghost, 1, out var ghostRequest));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(ghostRequest, default,
            [new(0, 1, new Vector3((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z) + ahead * .8f,
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), 1, 0x66ffffff)]));
        var ghosted = await run.Draw(camera with { Sky = sky });
        AssertForeground(ghosted, "with a transparent instance");
        Assert.AreEqual(3, props.ReadStatistics().Draws, "Once for each opaque pass and once after the composite.");
        var ghostedPlain = await run.Draw(camera);
        SaveVolumeSeamEvidence(ghostedPlain.Pixels, ghosted.Pixels, "foreground-ghost");
        int overSky = 0, overProp = 0, outside = 0, deckBehind = 0;
        for (var y = 0; y < near.Pixels.Height; y++)
        for (var x = 0; x < near.Pixels.Width; x++)
        {
            Assert.AreEqual(near.Pixels.DepthAt(x, y), ghosted.Pixels.DepthAt(x, y));
            if (near.Pixels.ColorAt(x, y).SequenceEqual(ghosted.Pixels.ColorAt(x, y))) continue;
            if (plain.Pixels.ColorAt(x, y).SequenceEqual(ghostedPlain.Pixels.ColorAt(x, y))) outside++;
            if (near.Pixels.DepthAt(x, y) != 1) { overProp++; continue; }
            overSky++;
            if (!ghosted.Pixels.ColorAt(x, y).SequenceEqual(ghostedPlain.Pixels.ColorAt(x, y))) deckBehind++;
        }
        Console.WriteLine($"FOREGROUND GHOST sky={overSky}; prop={overProp}; outside={outside}; deck behind={deckBehind}");
        Assert.IsGreaterThan(0, overSky + overProp, "The transparent instance must really be drawn.");
        Assert.IsGreaterThan(0, deckBehind, "The deck must stay visible behind the transparent instance.");
        Assert.IsLessThanOrEqualTo((overSky + overProp) / 100, outside, "The transparent instance covers the same pixels on both routes.");

        static void AssertForeground((ulong Sequence, OffscreenFrame Pixels, D3D12ResourceSnapshot Snapshot) frame, string state) =>
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus,
                $"Refused {state}: {frame.Snapshot.VolumeOpticalReason}.");
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraForegroundKeepsTheLayersWhileANewRendererLoadsItsProps()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, dormantGhosts: true, preciseMaterialProps: true,
            foregroundPreview: true, sceneColor: PlainSceneOutput, lateProps: true);
        var props = run.Props!;
        var camera = run.Camera();
        var sky = WithCloudLayers(VolumeCloudSky(), ClosedDeck) with
        {
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var unpublished = await run.Draw(camera with { Sky = sky });
        AssertSky(unpublished, "before the cells of this terrain are published");

        run.PublishPropCells();
        AssertSky(await run.Draw(camera with { Sky = sky }), "while the pipeline and the meshes load");
        AssertSky(await run.Draw(camera with { Sky = sky }), "without prop materials and without an instance");

        // The omitted frames must still load everything that the first instance needs.
        run.PublishPropMaterials();
        AssertSky(await run.Draw(camera with { Sky = sky }), "with prop materials");
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, default,
            [new(0, 0, new Vector3((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z) + camera.Forward * 1.5f,
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), 1, uint.MaxValue)]));
        var drawn = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus, $"{drawn.Snapshot.VolumeOpticalReason}");
        Assert.AreEqual(2, props.ReadStatistics().Draws);

        // Cells of another terrain cut draw nothing until the client publishes the new one.
        _ = AdvancePreciseFixturePublication(props, [default, new(1, 0, 0)]);
        AssertSky(await run.Draw(camera with { Sky = sky }), "with cells of another terrain cut");

        void AssertSky((ulong Sequence, OffscreenFrame Pixels, D3D12ResourceSnapshot Snapshot) frame, string state)
        {
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus,
                $"Refused {state}: {frame.Snapshot.VolumeOpticalReason}.");
            Assert.AreEqual(0, props.ReadStatistics().Draws);
            AssertVolumeAuroraSame(unpublished.Pixels, frame.Pixels);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraForegroundKeepsTheLayersWhileTheMaterialsOfAnInstanceLoad()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, dormantGhosts: true, preciseMaterialProps: true,
            foregroundPreview: true, sceneColor: PlainSceneOutput, lateProps: true);
        var props = run.Props!;
        var remaining = typeof(GpuDevice).GetField("_propMaterialLoadFrames", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var camera = run.Camera();
        var sky = WithCloudLayers(VolumeCloudSky(), ClosedDeck) with
        {
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var clear = await run.Draw(camera with { Sky = sky });
        run.PublishPropCells();
        // These frames load the pipeline and the meshes and install the empty cells.
        _ = await run.Draw(camera with { Sky = sky });
        _ = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(GpuDevice.MaximumPropMaterialLoadFrames, (int)remaining.GetValue(run.Gpu)!);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, default,
            [new(0, 0, new Vector3((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z) + camera.Forward * 1.5f,
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), 1, uint.MaxValue)]));
        for (var frame = 0; frame < 2; frame++)
        {
            var loading = await run.Draw(camera with { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, loading.Snapshot.OpticalStatus,
                $"Refused in frame {frame}: {loading.Snapshot.VolumeOpticalReason}.");
            Assert.AreEqual(0, props.ReadStatistics().Draws);
            AssertVolumeAuroraSame(clear.Pixels, loading.Pixels);
        }
        Assert.IsLessThan(GpuDevice.MaximumPropMaterialLoadFrames, (int)remaining.GetValue(run.Gpu)!);

        // Materials that never arrive must not hide the props forever.
        remaining.SetValue(run.Gpu, 0);
        var expired = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, expired.Snapshot.OpticalStatus);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.OpaqueBindingsUnavailable, expired.Snapshot.VolumeOpticalReason);
        Assert.AreEqual(1, props.ReadStatistics().Draws);

        run.PublishPropMaterials();
        var drawn = await run.Draw(camera with { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus, $"{drawn.Snapshot.VolumeOpticalReason}");
        Assert.AreEqual(2, props.ReadStatistics().Draws);
    }
}

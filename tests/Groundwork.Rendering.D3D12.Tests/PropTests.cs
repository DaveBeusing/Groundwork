using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpPropInstancingReadbackSurvivesRebaseAndSaturation() => VerifyProps(true, false);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpPropIrradianceChangesNightTintOnlyWhenOptedIn(bool preview)
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), twilightPreview: preview);
        using (gpu)
        {
            Assert.IsTrue(gpu.DebugLayerEnabled && gpu.DredEnabled);
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, new(0.8f, 0.8f, 0.8f, 0.6f), Vector4.Zero);
            var legacy = Draw(camera, 1);
            Assert.IsGreaterThanOrEqualTo(PropInstanceData.ByteSize, props.ReadStatistics().PayloadBytes);
            var daylight = camera with { Sunlight = new(Vector3.UnitY, new(0.8f), new(0.2f)) };
            var day = Draw(daylight, 2);
            Assert.IsTrue(legacy.ColorAt(32, 32).SequenceEqual(day.ColorAt(32, 32)));
            RequireResidentProps();
            var night = Draw(camera with { Sunlight = new(Vector3.UnitY, Vector3.Zero, new(0.08f, 0.12f, 0.18f)) }, 3);
            RequireResidentProps();
            var lit = day.ColorAt(32, 32);
            var dark = night.ColorAt(32, 32);
            Assert.AreEqual((byte)204, lit[0]);
            Assert.AreEqual((byte)153, lit[3]);
            Assert.AreEqual(lit[3], dark[3]);
            if (preview)
            {
                Assert.IsGreaterThan((byte)0, dark[0]);
                Assert.IsLessThan(lit[0] / 4, (int)dark[0]);
                Assert.IsGreaterThan(dark[0], dark[1]);
                Assert.IsGreaterThan(dark[1], dark[2]);
            }
            else
                Assert.IsTrue(lit.SequenceEqual(dark));
            Assert.AreEqual(day.DepthAt(32, 32), night.DepthAt(32, 32), 0.000001f);
            var restored = Draw(daylight, 4);
            RequireResidentProps();
            Assert.IsTrue(day.ColorAt(32, 32).SequenceEqual(restored.ColorAt(32, 32)));
            Assert.IsNull(gpu.CaptureDred());

            OffscreenFrame Draw(VolumeCamera sample, ulong sequence)
            {
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(sample, sequence, out var frame));
                return GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            }

            void RequireResidentProps()
            {
                var stats = props.ReadStatistics();
                Assert.AreEqual(1, stats.Draws);
                Assert.AreEqual(1, stats.Instances);
                Assert.AreEqual(0, stats.PayloadBytes);
            }
        }
        Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void PropInstancingReadbackWithDebugLayerAndDred(bool warp) => VerifyProps(warp, true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public async Task EditedTerrainFirstPresentSuppressesObsoleteProps(bool warp)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        using var run = new VolumeRun(editable: true, openFloor: true);
        var runtime = run.Fixture.Runtime;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        var context = new EngineModuleContext(run.Fixture.Clock, timing, runtime.Reporter, runtime.StopControl);
        await using var window = new WindowsHostModule(new WindowsHostOptions($"Groundwork props {Guid.NewGuid():N}",
            TerrainWidth, TerrainHeight, 32), runtime.UiWake, runtime.RuntimeOwnership);
        var before = new TaskCompletionSource<OffscreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var after = new TaskCompletionSource<OffscreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership, run.Terrain, 1,
            QualificationDiagnostics, warp, TimeSpan.FromSeconds(15), null, null)
        {
            VolumePresentReadbackForTests = (sequence, _, pixels) =>
            {
                if (sequence == 2)
                    before.TrySetResult(pixels);
                if (sequence == 4)
                    after.TrySetResult(pixels);
            },
        };
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        renderer.AttachPropCells(props);
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            await renderer.InitializeAsync(context, token);
            await renderer.StartAsync(token);
            var view = run.Terrain.View;
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(view, 1, Vector4.Zero));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 1, token);
            await run.Publish(1, cut: false, renderer);
            using var original = run.Terrain.TryRead();
            Assert.IsNotNull(original);
            var key = new PropCellKey(0, 0, 0);
            props.Publish(new(run.Terrain.WorldIdentity, 1, original.Info.TerrainRevision, original.Info.Generation), [key]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(32, 32, 3),
                [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, 0xffff00ff)]));
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(original.Info.Generation, 2, VolumeCameraAt(view, 32, 7)));
            var first = await before.Task.WaitAsync(token);
            Assert.AreEqual(1, props.ReadStatistics().Draws);

            var next = await run.CutFloor(renderer, token, maskSequence: 3);
            using var edited = run.Terrain.TryRead();
            Assert.IsNotNull(edited);
            Assert.AreNotEqual(original.Info.TerrainRevision, edited.Info.TerrainRevision);
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(edited.Info.Generation, 4, VolumeCameraAt(next, 32, 7)));
            var editFrame = await after.Task.WaitAsync(token);
            Assert.AreEqual(4UL, renderer.Read().LastPresentedSequence);
            Assert.AreEqual(0, props.ReadStatistics().Draws);
            var x = renderer.Read().AppliedWidth / 2;
            var y = renderer.Read().AppliedHeight / 2;
            Assert.AreEqual((byte)255, first.ColorAt(x, y)[0]);
            Assert.AreEqual((byte)255, first.ColorAt(x, y)[2]);
            Assert.IsFalse(first.ColorAt(x, y).SequenceEqual(editFrame.ColorAt(x, y)));

            await renderer.StopAsync(token);
            Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
            var diagnostics = renderer.ReadDiagnostics();
            AssertPlanetAdapter(diagnostics.Adapter, warp);
            AssertCleanDiagnostics(diagnostics, diagnosticsRequested: true);
        }
        finally
        {
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void PropUploadBudgetDefersWholeAssets(bool warp)
    {
        var vertices = new Vector3[70_000];
        vertices[0] = new(-1, -1, 0);
        vertices[1] = new(1, -1, 0);
        vertices[2] = new(0, 1, 0);
        var mesh = RenderMesh.Create(vertices, [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
        var key = new PropCellKey(0, 0, 0);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
        using (gpu)
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled && gpu.DredEnabled);
            gpu.PropStream = props;
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, Vector4.One, Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            var unloaded = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            var first = props.ReadStatistics();
            Assert.AreEqual(70_000 * 16 + 12, first.PayloadBytes);
            Assert.AreEqual(1, first.DeferredCells);
            Assert.AreEqual(1f, unloaded.DepthAt(32, 32));
            var loaded = GpuDevice.RenderOffscreen(gpu, 64, 64, frame with { Sequence = 2 });
            var second = props.ReadStatistics();
            Assert.AreEqual(first.PayloadBytes + PropInstanceData.ByteSize, second.PayloadBytes);
            Assert.AreEqual(1, second.Draws);
            Assert.AreEqual(0, second.DeferredCells);
            Assert.IsLessThanOrEqualTo(D3D12PropCells.MaximumUploadBytes, second.UploadBytes);
            Assert.IsLessThan(1f, loaded.DepthAt(32, 32));
            Assert.IsNull(gpu.CaptureDred());
        }
        Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    public async Task PropPublicationCallbacksLeaveAdmissionAvailableAndIntact()
    {
        var mesh = RenderMesh.Create([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        var publication = new PropPublication(Guid.NewGuid(), 1, 1, 1);
        props.Publish(publication, [key]);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocked = Task.Run(() => props.Publish(publication with { CoverageGeneration = 2 }, [key],
            new TestInvalidation(() =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException();
                throw new InvalidOperationException("Invalidation source failed.");
            })));
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
            var request = await Task.Run(() =>
            {
                Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var admitted));
                return admitted;
            }).WaitAsync(TimeSpan.FromSeconds(5));
            release.Set();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await blocked);
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, default, []));
        }
        finally
        {
            release.Set();
        }
    }

    private sealed class TestInvalidation(Func<bool> contains) : HashSet<PropCellKey>, IReadOnlySet<PropCellKey>
    {
        bool IReadOnlySet<PropCellKey>.Contains(PropCellKey item) => contains();
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void RejectedPropFramePreservesBothResidentsAndCommitsBothReplacementsOnRetry(bool warp)
    {
        const uint red = 0xff0000ff;
        const uint green = 0xff00ff00;
        const uint blue = 0xffff0000;
        const uint yellow = 0xff00ffff;
        var mesh = RenderMesh.Create([new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(0, 0.5f, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(2, 2, 2, 2, 2), 1, 42, 1,
            [new(new(1, 1, 1, 40, 6, 8), mesh, mesh)]);
        var left = new PropCellKey(-1, 0, 0);
        var right = new PropCellKey(1, 0, 0);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [left, right]);
        Stage(left, red);
        Stage(right, green);

        var reject = true;
        var signals = 0;
        var hooks = new GpuRetirementTestHooks(
            SignalFailure: (_, _) => { signals++; return null; },
            RejectRecordedPlan: sequence => sequence == 2 && reject);
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), retirementHooks: hooks);
        using (gpu)
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled && gpu.DredEnabled);
            gpu.PropStream = props;
            var initial = DrawPropFrame(gpu, 1);
            Assert.AreEqual((byte)255, initial.ColorAt(17, 32)[0]);
            Assert.AreEqual((byte)255, initial.ColorAt(47, 32)[1]);
            var stats = props.ReadStatistics();
            var priorSignals = signals;

            var first = Stage(left, blue);
            var second = Stage(right, yellow);
            var usage = props.Admission.Usage;
            Assert.AreEqual(new PropCellUsage(2, 2, 2, 2), usage);

            // Selection at this eye would take both candidates past the near LOD exit threshold.
            var distantEye = new PlanetVector(0, 0, 4);
            Assert.ThrowsExactly<InvalidOperationException>(() => DrawPropFrame(gpu, 2, distantEye));
            Assert.AreEqual(priorSignals, signals);
            Assert.IsTrue(gpu.IsIdle);
            Assert.AreEqual(stats, props.ReadStatistics());
            Assert.AreEqual(usage, props.Admission.Usage);
            Assert.AreEqual(PropCellResult.Pending, props.TryRequest(left, 1, out _));
            Assert.AreEqual(PropCellResult.Pending, props.TryRequest(right, 1, out _));

            Span<VisibleProp> visible = stackalloc VisibleProp[2];
            ReadOnlySpan<PropFrustumPlane> planes =
            [
                new(Vector3.UnitX, 100), new(-Vector3.UnitX, 100),
                new(Vector3.UnitY, 100), new(-Vector3.UnitY, 100),
                new(Vector3.UnitZ, 100), new(-Vector3.UnitZ, 100),
            ];
            // At this distance the near LOD survives only through hysteresis from the prior submitted frame.
            Assert.AreEqual(2, props.Admission.Select(new(0, 0, 2), planes, visible));
            Assert.AreEqual((byte)0, visible[0].Lod);
            Assert.AreEqual((byte)0, visible[1].Lod);
            Assert.IsTrue(props.Admission.TryRead(visible[0], out var leftResident, out _));
            Assert.IsTrue(props.Admission.TryRead(visible[1], out var rightResident, out _));
            Assert.AreEqual(red, leftResident.Tint);
            Assert.AreEqual(green, rightResident.Tint);
            Span<PropInstanceData> staged = stackalloc PropInstanceData[1];
            Assert.AreEqual(PropCellResult.Accepted, props.Admission.CopyStaged(first, staged, out _, out _));
            Assert.AreEqual(blue, staged[0].Tint);
            Assert.AreEqual(PropCellResult.Accepted, props.Admission.CopyStaged(second, staged, out _, out _));
            Assert.AreEqual(yellow, staged[0].Tint);

            reject = false;
            var retried = DrawPropFrame(gpu, 2, distantEye);
            Assert.AreEqual(priorSignals + 1, signals);
            Assert.AreEqual(new PropCellUsage(2, 0, 0, 2), props.Admission.Usage);
            Assert.AreEqual(PropCellResult.Stale, props.Admission.CopyStaged(first, staged, out _, out _));
            Assert.AreEqual(PropCellResult.Stale, props.Admission.CopyStaged(second, staged, out _, out _));
            var committed = props.ReadStatistics();
            Assert.AreEqual(2, committed.Instances);
            Assert.AreEqual(0, committed.DeferredCells);
            Assert.AreEqual(2 * PropInstanceData.ByteSize, committed.PayloadBytes);
            Assert.AreEqual(32, committed.MetadataBytes);
            Assert.AreEqual(committed.PayloadBytes + committed.MetadataBytes, committed.UploadBytes);
            Assert.IsTrue(retried.ColorAt(23, 32).SequenceEqual(new byte[] { 0, 0, 255, 255 }));
            Assert.IsTrue(retried.ColorAt(41, 32).SequenceEqual(new byte[] { 255, 255, 0, 255 }));
            Assert.IsLessThan(1f, retried.DepthAt(23, 32));
            Assert.IsLessThan(1f, retried.DepthAt(41, 32));
            Assert.IsNull(gpu.CaptureDred());
        }
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        PropCellRequest Stage(PropCellKey key, uint tint)
        {
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(key.X, 0, -5),
                [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, tint)]));
            return request;
        }
    }

    [TestMethod]
    public void WarpPropCancellationAfterRecordingSubmitsTerrainWithoutTheStaleBinding()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var first));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(first, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, 0xff0000ff)]));

        var replacement = default(PropCellRequest);
        var cancelAfterRecord = true;
        var signals = 0;
        var hooks = new GpuRetirementTestHooks(
            SignalFailure: (_, _) => { signals++; return null; },
            RejectRecordedPlan: sequence =>
            {
                if (sequence == 2 && cancelAfterRecord)
                {
                    cancelAfterRecord = false;
                    Assert.IsTrue(props.TryCancel(replacement));
                }
                return false;
            });
        using var gpu = new GpuDevice(warp: true, region: BlueTerrainBehindProps(), retirementHooks: hooks);
        gpu.PropStream = props;
        var original = DrawPropFrame(gpu, 1);
        Assert.AreEqual((byte)255, original.ColorAt(32, 32)[0]);
        var stats = props.ReadStatistics();
        var priorSignals = signals;
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out replacement));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(replacement, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, 0xff00ff00)]));

        var terrain = DrawPropFrame(gpu, 2);
        Assert.IsFalse(cancelAfterRecord);
        Assert.AreEqual(priorSignals + 1, signals);
        Assert.IsTrue(terrain.ColorAt(32, 32).SequenceEqual(new byte[] { 0, 0, 255, 255 }));
        Assert.IsLessThan(1f, terrain.DepthAt(32, 32));
        Assert.IsGreaterThan(original.DepthAt(32, 32), terrain.DepthAt(32, 32));
        var fallback = props.ReadStatistics();
        Assert.AreEqual(0, fallback.Draws);
        Assert.AreEqual(0, fallback.Instances);
        Assert.AreEqual(stats.NativeBytes, fallback.NativeBytes);
        Assert.AreEqual(new PropCellUsage(1, 0, 0, 1), props.Admission.Usage);

        var next = DrawPropFrame(gpu, 3);
        Assert.AreEqual(priorSignals + 2, signals);
        Assert.IsTrue(original.ColorAt(32, 32).SequenceEqual(next.ColorAt(32, 32)));
        Assert.AreEqual(original.DepthAt(32, 32), next.DepthAt(32, 32));
    }

    [TestMethod]
    public void WarpPropRetryWithSpentUploadBudgetStillSubmitsTerrain()
    {
        const int cellSize = 32_768;
        const int residents = 2 * cellSize;
        const int sequence = 4;
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(2, 2, cellSize + 1, residents, 2), cellSize, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var replacedCell = default(PropCellKey);
        var retainedCell = new PropCellKey(1, 0, 0);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [replacedCell, retainedCell]);

        var replacement = default(PropCellRequest);
        var rejectOnce = true;
        var signals = 0;
        var hooks = new GpuRetirementTestHooks(
            SignalFailure: (_, _) => { signals++; return null; },
            RejectRecordedPlan: recorded =>
            {
                if (recorded != sequence || !rejectOnce)
                    return false;

                rejectOnce = false;
                Assert.IsTrue(props.TryCancel(replacement));
                return true;
            });
        using var gpu = new GpuDevice(warp: true, region: BlueTerrainBehindProps(), retirementHooks: hooks);
        gpu.PropStream = props;
        var cleanTerrain = DrawPropFrame(gpu, 1);
        var placements = new PropPlacement[cellSize];
        for (var i = 0; i < placements.Length; i++)
            placements[i] = new((uint)i, 0, Vector3.Zero, Quaternion.Identity, 0.001f, 0xff0000ff);
        placements[0] = placements[0] with { Scale = 1 };
        Stage(replacedCell, new(0, 0, -5));
        DrawPropFrame(gpu, 2);
        placements[0] = placements[0] with { Scale = 0.001f };
        Stage(retainedCell, new(1, 0, -5));
        var original = DrawPropFrame(gpu, 3);
        Assert.AreEqual((byte)255, original.ColorAt(32, 32)[0]);
        var stats = props.ReadStatistics();
        Assert.AreEqual(residents, stats.Instances);
        var priorSignals = signals;

        placements[0] = placements[0] with { Scale = 1, Tint = 0xff00ff00 };
        // The far-LOD replacement moves behind the retained near group, changing
        // every reference even when prior-sequence metadata is reusable.
        replacement = Stage(replacedCell, new(0, 0, -25));
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(retainedCell, 1, out var held));
        Assert.ThrowsExactly<InvalidOperationException>(() => DrawPropFrame(gpu, sequence));
        Assert.IsFalse(rejectOnce);
        Assert.AreEqual(priorSignals, signals);
        Assert.AreEqual(stats, props.ReadStatistics());
        var retained = new PropCellUsage(2, 1, 1, residents);
        Assert.AreEqual(retained, props.Admission.Usage);

        var retry = DrawPropFrame(gpu, sequence);
        Assert.AreEqual(priorSignals + 1, signals);
        Assert.IsTrue(cleanTerrain.ColorAt(32, 32).SequenceEqual(retry.ColorAt(32, 32)));
        Assert.AreEqual(cleanTerrain.DepthAt(32, 32), retry.DepthAt(32, 32));
        Assert.AreEqual(retained, props.Admission.Usage);
        var fallback = props.ReadStatistics();
        Assert.AreEqual(0, fallback.Draws);
        Assert.AreEqual(0, fallback.Instances);
        Assert.AreEqual(cellSize * PropInstanceData.ByteSize, fallback.PayloadBytes);
        Assert.AreEqual(16 * residents, fallback.MetadataBytes);
        Assert.AreEqual(D3D12PropCells.MaximumUploadBytes, fallback.UploadBytes);

        var next = DrawPropFrame(gpu, sequence + 1);
        Assert.AreEqual(priorSignals + 2, signals);
        Assert.IsTrue(original.ColorAt(32, 32).SequenceEqual(next.ColorAt(32, 32)));
        Assert.AreEqual(original.DepthAt(32, 32), next.DepthAt(32, 32));
        Assert.AreEqual(residents, props.ReadStatistics().Instances);
        Assert.AreEqual(retained, props.Admission.Usage);
        Assert.IsTrue(props.CompleteWorker(held));

        PropCellRequest Stage(PropCellKey cell, PropPoint origin)
        {
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(cell, cellSize, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, origin, placements));
            return request;
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [TestCategory("D3D12WarpDred")]
    public void WarpPropReplacementSignalFailureKeepsPredecessorUntilConfirmedRemoval()
    {
        const uint oldTint = 0xff0000ff;
        const uint candidateTint = 0xff00ff00;
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var first));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(first, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, oldTint)]));

        var failSignal = false;
        var unretiredAtSignal = false;
        var removalReason = 0;
        var hooks = new GpuRetirementTestHooks(SignalFailure: (device, _) =>
        {
            if (!failSignal)
                return null;

            unretiredAtSignal = !device.IsIdle;
            // Confirm actual removal so the offscreen helper can safely release the
            // submitted color/depth readback despite the missing retirement signal.
            removalReason = RemoveWarpRetirementDevice(device);
            return removalReason;
        });
        var gpu = new GpuDevice(warp: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), retirementHooks: hooks);
        using (gpu)
        {
            gpu.PropStream = props;
            Assert.AreEqual((byte)255, DrawPropFrame(gpu, 1).ColorAt(32, 32)[0]);
            var stats = props.ReadStatistics();
            Assert.IsGreaterThan(0L, stats.NativeBytes);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var replacement));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(replacement, new(0, 0, -5),
                [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, candidateTint)]));

            failSignal = true;
            var error = Assert.ThrowsExactly<GpuNativeException>(() => DrawPropFrame(gpu, 2));
            Assert.AreEqual(removalReason, error.HResult);
            Assert.IsTrue(unretiredAtSignal);
            Assert.IsTrue(gpu.IsRemoved);
            Assert.AreEqual(stats, props.ReadStatistics());
            Assert.AreEqual(new PropCellUsage(1, 1, 1, 1), props.Admission.Usage);
            Assert.IsTrue(props.Admission.TryRead(new(new(42, 1, key, 0), 1, 1, 0, 0, 0), out var resident, out _));
            Assert.AreEqual(oldTint, resident.Tint);
            Span<PropInstanceData> staged = stackalloc PropInstanceData[1];
            Assert.AreEqual(PropCellResult.Accepted, props.Admission.CopyStaged(replacement, staged, out _, out _));
            Assert.AreEqual(candidateTint, staged[0].Tint);
        }
        Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void OversizedPropReplacementSwitchesAtomically(bool warp)
    {
        const int cellSize = 44_000;
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, cellSize, cellSize, 2), cellSize, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var first));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(first, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, 0xff0000ff)]));
        var rejectedAttempts = 0;
        var hooks = new GpuRetirementTestHooks(RejectRecordedPlan: sequence => sequence == 2 && rejectedAttempts++ < 2);
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), retirementHooks: hooks);
        using (gpu)
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled && gpu.DredEnabled);
            gpu.PropStream = props;
            Assert.AreEqual((byte)255, DrawPropFrame(gpu, 1).ColorAt(32, 32)[0]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, cellSize, out var replacement));
            var placements = new PropPlacement[cellSize];
            for (var i = 0; i < placements.Length; i++)
                placements[i] = new((uint)i, 0, i == 0 ? Vector3.Zero : new(100, 0, 0),
                    Quaternion.Identity, 1, 0xff00ff00);
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(replacement, new(0, 0, -5), placements));

            var initial = props.ReadStatistics();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => DrawPropFrame(gpu, 2));
                Assert.AreEqual(initial, props.ReadStatistics());
                Assert.AreEqual(new PropCellUsage(1, 1, cellSize, 1), props.Admission.Usage);
            }

            var partial = DrawPropFrame(gpu, 2);
            var partialStats = props.ReadStatistics();
            Assert.AreEqual(1, partialStats.DeferredCells);
            Assert.AreEqual((byte)255, partial.ColorAt(32, 32)[0]);
            Assert.IsLessThanOrEqualTo(D3D12PropCells.MaximumUploadBytes, partialStats.UploadBytes);

            Assert.IsTrue(props.TryCancel(replacement));
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, cellSize, out var retry));
            placements[0] = placements[0] with { Tint = 0xffff0000 };
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(retry, new(0, 0, -5), placements));
            Assert.AreEqual((byte)255, DrawPropFrame(gpu, 3).ColorAt(32, 32)[0]);
            var retryStats = props.ReadStatistics();
            Assert.AreEqual(partialStats.PayloadBytes, retryStats.PayloadBytes);
            Assert.AreEqual(1, retryStats.DeferredCells);

            var complete = DrawPropFrame(gpu, 4);
            var completeStats = props.ReadStatistics();
            Assert.AreEqual(0, completeStats.DeferredCells);
            Assert.AreEqual((byte)255, complete.ColorAt(32, 32)[2]);
            Assert.AreEqual((byte)0, complete.ColorAt(32, 32)[0]);
            Assert.AreEqual(cellSize * 32, retryStats.PayloadBytes + completeStats.PayloadBytes);
            Assert.IsNull(gpu.CaptureDred());
        }
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void PropAllocationFailureKeepsTerrainDrawing(bool warp)
    {
        var mesh = RenderMesh.Create([new(-1, -1, -5), new(1, -1, -5), new(0, 1, -5)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 6, 40, 20, 24), mesh, mesh)]);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, region: new([new(mesh, Vector3.Zero)]));
        using (gpu)
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled && gpu.DredEnabled);
            gpu.PropStream = props;
            var attempts = 0;
            gpu.PropInitializationForTests = () =>
            {
                attempts++;
                throw new GpuNativeException("Injected optional prop allocation failure", unchecked((int)0x8007000E));
            };
            Assert.IsLessThan(1f, DrawPropFrame(gpu, 1).DepthAt(32, 32));
            Assert.IsLessThan(1f, DrawPropFrame(gpu, 2).DepthAt(32, 32));
            Assert.AreEqual(1, attempts);
            Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
            Assert.IsNull(gpu.CaptureDred());
        }
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    private static RenderMeshRegion BlueTerrainBehindProps() =>
        new([new(RenderMesh.Create([new(-2, -2, -8), new(2, -2, -8), new(0, 2, -8)], [0, 1, 2],
            [0xffff0000, 0xffff0000, 0xffff0000]), Vector3.Zero)]);

    private static OffscreenFrame DrawPropFrame(GpuDevice gpu, ulong sequence, PlanetVector eye = default)
    {
        var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(default));
        gpu.PropTerrain = new(1, 1, view, default, 1, "props");
        var camera = new VolumeCamera(view, eye, -Vector3.UnitZ, Vector3.UnitY,
            MathF.PI / 4, 0.1f, 100, Vector4.One, Vector4.Zero);
        Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
        return GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
    }

    private static void VerifyProps(bool warp, bool requireDebug)
    {
        var mesh = RenderMesh.Create([new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(0, 0.5f, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(3, 2, 4, 2, 2), 2, 42, 1,
            [new(new(1, 1, 1, 40, 20, 24), mesh, mesh)]);
        var key = new PropCellKey(0, 0, 0);
        var second = new PropCellKey(1, 0, 0);
        var third = new PropCellKey(2, 0, 0);
        var publication = new PropPublication(Guid.Parse("11111111-3333-5555-7777-999999999999"), 1, 1, 1);
        props.Publish(publication, [key, second, third]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 2, out var initial));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(initial, default,
        [
            new(0, 0, new(-1, 0, -5), Quaternion.Identity, 1, 0xff0000ff),
            new(1, 0, new(1, 0, -5), Quaternion.Identity, 1, 0xff00ff00),
        ]));
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(second, 2, out var held));
        Assert.AreEqual(PropCellResult.Quota, props.TryRequest(third, 1, out _));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(held, default,
            [new(0, 0, new(0, 0, -5), Quaternion.Identity, 1, uint.MaxValue)]));

        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
        using (gpu)
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DredEnabled);
            if (requireDebug)
                Assert.IsTrue(gpu.DebugLayerEnabled);
            gpu.PropStream = props;
            var frame = PlanetLocalFrame.Create(default);
            var first = Draw(frame, 1);
            var initialStats = props.ReadStatistics();
            Assert.AreEqual(1, initialStats.Draws);
            Assert.AreEqual(2, initialStats.Instances);
            Assert.AreEqual(1, initialStats.DeferredCells);
            Assert.IsLessThanOrEqualTo(D3D12PropCells.MaximumUploadBytes, initialStats.UploadBytes);
            Assert.IsGreaterThan((byte)240, first.ColorAt(57, 48)[0]);
            Assert.IsGreaterThan((byte)240, first.ColorAt(103, 48)[1]);
            Assert.IsLessThan(1f, first.DepthAt(57, 48));

            Assert.IsTrue(frame.TryRebase(new PlanetVector(32, -16, 8), out var shifted));
            var rebased = Draw(shifted, 2);
            Assert.AreEqual(0, props.ReadStatistics().PayloadBytes);
            Assert.IsTrue(first.ColorAt(57, 48).SequenceEqual(rebased.ColorAt(57, 48)));
            Assert.IsTrue(first.ColorAt(103, 48).SequenceEqual(rebased.ColorAt(103, 48)));
            Assert.AreEqual(first.DepthAt(57, 48), rebased.DepthAt(57, 48), 0.000001f);

            var edited = Draw(shifted, 3, revision: 2, generation: 2);
            Assert.AreEqual(0, props.ReadStatistics().Draws);
            Assert.AreEqual(1f, edited.DepthAt(57, 48));
            props.Publish(publication with { TerrainRevision = 2, CoverageGeneration = 2 }, [key]);
            Assert.AreEqual(PropCellResult.Stale, props.TryStage(held, default, []));
            Assert.IsNull(gpu.CaptureDred());
        }
        Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), gpu.DebugLayerEnabled);

        OffscreenFrame Draw(PlanetLocalFrame origin, ulong sequence, ulong revision = 1, ulong generation = 1)
        {
            var view = new VolumeViewIdentity(1, sequence, origin);
            gpu.PropTerrain = new(generation, revision, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, Vector4.One, Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }
    }
}

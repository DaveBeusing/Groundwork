using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Groundwork.Core;
using Groundwork.Core.Tests;
using Groundwork.Platform.Windows;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraCompactFineDomainUsesActualWalkingEyeAndGameSelection()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, dormantGhosts: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16));
        try
        {
            run.ReportPreparedDomain();
            Assert.IsNotNull(run.Props);
            Assert.IsTrue(run.Props.HasTransparentAssets);
            var changed = 0;
            foreach (var west in new[] { false, true })
            {
                var camera = run.NaturalCamera(west);
                var baseline = west ? (await run.Draw(camera)).Pixels : run.FirstPixels;
                var actual = await run.Draw(camera with { Sky = run.NaturalSky(west) });
                Console.WriteLine($"VOLUME AURORA compact frame={actual.Sequence}; status={actual.Snapshot.OpticalStatus}; " +
                    $"reason={actual.Snapshot.VolumeOpticalReason}; admittedTileCount=UNAVAILABLE (not exposed by the existing snapshot)");
                Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, actual.Snapshot.OpticalStatus,
                    $"Compact natural walking-eye profile was denied: {actual.Snapshot.VolumeOpticalReason}.");
                Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples, actual.Snapshot.VolumeOpticalReason);
                for (var y = 0; y < actual.Pixels.Height; y++)
                for (var x = 0; x < actual.Pixels.Width; x++)
                {
                    Assert.AreEqual(baseline.DepthAt(x, y), actual.Pixels.DepthAt(x, y));
                    if (!baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y))) changed++;
                }
                if (changed > 0) break;
            }
            Assert.IsGreaterThan(0, changed, "The compact genuine walking view must contain emitted Aurora.");
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraKeepsDistantTerrainOpaqueAndOnTheLandform()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, naturalWidth: 4,
            naturalSelectionCenter: new(16, 4136.744680851064, 16), distantRange: 400);
        try
        {
            // Straight views prove the admitted sky. The low view contains hills beyond the 128 m window.
            var admitted = false;
            var distant = 0;
            foreach (var rise in new[] { 1f, .3f })
            {
                var camera = run.NaturalCamera(rise: rise) with { FarPlane = 450 };
                var baseline = (await run.Draw(camera)).Pixels;
                var actual = await run.Draw(camera with { Sky = run.NaturalSky(rise: rise) });
                admitted |= actual.Snapshot.OpticalStatus == D3D12OpticalStatus.ReadyRasterSky;
                for (var y = 0; y < baseline.Height; y++)
                for (var x = 0; x < baseline.Width; x++)
                {
                    var depth = baseline.DepthAt(x, y);
                    Assert.AreEqual(depth, actual.Pixels.DepthAt(x, y));
                    if (depth == 1) continue;
                    Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y)),
                        "Aurora must not cover near or distant terrain.");
                    if (run.HeightAboveLandformOutsideWindow(camera, baseline, x, y, depth) is not { } height) continue;
                    distant++;
                    Assert.AreEqual(0d, height, 3d, $"Distant pixel ({x},{y}) must lie on the landform.");
                }
            }
            Assert.IsTrue(admitted, "The larger opaque bounds must still admit an optical sky.");
            Assert.IsGreaterThan(300, distant, "The view must show terrain outside the near window.");
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraNaturalFarHorizonWalkingEyeAdmitsDormantConstructionCatalog()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, dormantGhosts: true);
        try
        {
            Assert.IsNotNull(run.Props);
            Assert.IsTrue(run.Props.HasTransparentAssets);
            var changed = 0;
            foreach (var west in new[] { false, true })
            {
                var camera = run.NaturalCamera(west);
                var baseline = west ? (await run.Draw(camera)).Pixels : run.FirstPixels;
                var actual = await run.Draw(camera with { Sky = run.NaturalSky(west) });
                Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, actual.Snapshot.OpticalStatus,
                    $"Natural walking-eye profile was denied: {actual.Snapshot.VolumeOpticalReason}.");
                Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples, actual.Snapshot.VolumeOpticalReason);
                for (var y = 0; y < actual.Pixels.Height; y++)
                for (var x = 0; x < actual.Pixels.Width; x++)
                {
                    Assert.AreEqual(baseline.DepthAt(x, y), actual.Pixels.DepthAt(x, y));
                    if (!baseline.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y))) changed++;
                }
                if (changed > 0) break;
            }
            Assert.IsGreaterThan(0, changed, "The genuine natural-world walking view must contain emitted Aurora.");
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraDormantGhostCatalogRequiresNoPendingOrResidentGhost()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, dormantGhosts: true);
        try
        {
            var props = run.Props!;
            var ready = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, ready.Snapshot.OpticalStatus);
            var ghost = new PropCellKey(1, 0, 0);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(ghost, 1, out var request));
            var pending = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, pending.Snapshot.OpticalStatus);
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorInitialPendingWork, pending.Snapshot.VolumeOpticalReason);
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(152, 10, 0),
                [new(0, 1, Vector3.Zero, Quaternion.Identity, 1, 0x66ffffff)]));
            _ = await run.Draw(run.Camera()); // Actual native upload and commit.
            var resident = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, resident.Snapshot.OpticalStatus);
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorInitialUnclassifiedModel, resident.Snapshot.VolumeOpticalReason);
            Assert.IsTrue(props.TryReviseCoverage(new(run.Terrain.WorldIdentity, run.Installed.View.RendererEpoch,
                run.Installed.TerrainRevision, run.Installed.Generation), [default], [ghost], [], 1));
            var removed = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, removed.Snapshot.OpticalStatus);
            Assert.AreEqual(1, run.Executions[removed.Sequence]);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task WarpVolumeAuroraPreservesOpaqueAndUnqualifiedRasterSamples() => VerifyVolumeAuroraNative(true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task HardwareVolumeAuroraPreservesOpaqueAndUnqualifiedRasterSamples() => VerifyVolumeAuroraNative(false);

    private static async Task VerifyVolumeAuroraNative(bool warp)
    {
        await using var run = await VolumeAuroraNativeRun.Start(warp);
        try
        {
        var camera = run.Camera();
        var legacy = run.FirstPixels;
        var active = await run.Draw(camera with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, active.Snapshot.OpticalStatus);
        Assert.IsTrue(active.Snapshot.TryGetPass(GpuPassPlan.Sky, out _));
        Assert.IsTrue(active.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        Assert.IsTrue(VolumeAuroraReferenceHdrIsAbsent(run.Gpu));
        var opaque = 0;
        var changedSky = 0;
        var preservedSky = 0;
        for (var y = 0; y < legacy.Height; y++)
        for (var x = 0; x < legacy.Width; x++)
        {
            Assert.AreEqual(legacy.DepthAt(x, y), active.Pixels.DepthAt(x, y), "Aurora must never modify canonical opaque depth.");
            var same = legacy.ColorAt(x, y).SequenceEqual(active.Pixels.ColorAt(x, y));
            if (legacy.DepthAt(x, y) != 1)
            {
                opaque++;
                Assert.IsTrue(same, "Opaque samples retain the original encoded RGBA8 result.");
            }
            else if (same) preservedSky++;
            else changedSky++;
        }
        Assert.IsGreaterThan(0, opaque, "The mixed camera must exercise actual opaque terrain.");
        Assert.IsGreaterThan(0, changedSky, "At least one authenticated no-hit sample must contain visible Aurora.");
        Assert.IsGreaterThan(0, preservedSky, "The mixed view also retains no-hit samples without admitted emission.");
        var paused = await run.Draw(camera with { Sky = VolumeAuroraNativeRun.Sky() });
        AssertVolumeAuroraSame(active.Pixels, paused.Pixels);
        var inactive = await run.Draw(camera with { Sky = VolumeAuroraNativeRun.Sky(activity: 0) });
        AssertVolumeAuroraSame(legacy, inactive.Pixels);
        Assert.IsFalse(inactive.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _),
            "Dormant Aurora must keep the original Legacy route without recording the composite.");
        Assert.AreEqual(1, run.Executions[active.Sequence]);
        Assert.AreEqual(1, run.Executions[paused.Sequence]);
        Assert.AreEqual(1, run.Executions[inactive.Sequence]);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraAllocationAndRecordedOpaqueFailureUseOneLegacySubmission()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        try
        {
        var dormant = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky(activity: 0) });
        AssertVolumeAuroraSame(run.FirstPixels, dormant.Pixels);
        Assert.IsFalse(dormant.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        Assert.AreEqual(0, dormant.Snapshot.GetBalance(D3D12ResourceOwner.Optical).Live,
            "The public startup opt-in must not allocate an optical target for dormant Aurora.");
        run.Gpu.VolumeOpticalTargetCreationFailureForTests = () => unchecked((int)0x80070057);
        var denied = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, denied.Snapshot.OpticalStatus);
        Assert.AreEqual(1, run.Executions[denied.Sequence]);
        AssertVolumeAuroraSame(run.FirstPixels, denied.Pixels);
        Assert.IsFalse(denied.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        run.Gpu.VolumeOpticalTargetCreationFailureForTests = null;
        var ready = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, ready.Snapshot.OpticalStatus);
        var optical = ready.Snapshot.GetBalance(D3D12ResourceOwner.Optical);
        Assert.IsLessThanOrEqualTo(9UL * 1024 * 1024 + 65536, optical.LiveBytes,
            "The Volume-only owner has bounded RGBA8 backing plus its aligned constant buffer; no reference HDR target.");
        Assert.IsTrue(VolumeAuroraReferenceHdrIsAbsent(run.Gpu));
        run.RejectNextOpticalRecording = true;
        var discarded = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, discarded.Snapshot.OpticalStatus);
        Assert.AreEqual(1, run.Executions[discarded.Sequence], "The rejected optical list must never execute before the single Legacy retry.");
        AssertVolumeAuroraSame(run.FirstPixels, discarded.Pixels);
        Assert.IsFalse(discarded.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        Assert.IsFalse(run.RejectNextOpticalRecording, "The injection must exercise the actual optical recorder.");
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraRejectsRealPreNearWall()
    {
        await using var wall = await VolumeAuroraNativeRun.Start(true, preNearWall: true);
        try
        {
        var denied = await wall.Draw(wall.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, denied.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(wall.FirstPixels, denied.Pixels);
        Assert.AreEqual(1, wall.Executions[denied.Sequence]);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraRejectsPendingActorCoverage()
    {
        await using var actors = await VolumeAuroraNativeRun.Start(true, attachProps: true);
        try
        {
        var props = actors.Props!;
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(new(1, 0, 0), 1, out _));
        var baseline = await actors.Draw(actors.Camera());
        var denied = await actors.Draw(actors.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, denied.Snapshot.OpticalStatus);
        AssertVolumeAuroraSame(baseline.Pixels, denied.Pixels);
        Assert.AreEqual(1, actors.Executions[denied.Sequence]);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraCannotReuseCoverageAfterActualViewCut()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        try
        {
        var ready = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, ready.Snapshot.OpticalStatus);
        var old = run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() };
        Assert.IsTrue(old.View.Frame.TryRebase(new PlanetVector(32, 0, 0), out var shifted));
        var next = run.Terrain.ChangeView(shifted, old.View.RendererEpoch);
        var sequence = checked(ready.Sequence + 1);
        Assert.AreEqual(RenderSubmissionResult.InvalidFrame,
            run.Renderer.TrySubmitVolumeCamera(run.Installed.Generation, sequence, old));
        Assert.AreEqual(RenderSubmissionResult.Accepted, run.Renderer.TrySubmitVolumeMask(next, sequence, Vector4.Zero));
        await AwaitStatus(run.Renderer, state => state.LastPresentedSequence == sequence, run.Token);
        Assert.AreEqual(sequence, run.Renderer.Read().LastPresentedSequence);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraIdleResizeReplacesSettledFallbackBacking()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true);
        try
        {
        var before = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, before.Snapshot.OpticalStatus);
        await run.Resize(420, 300);
        var after = await run.Draw(run.Camera() with { Sky = VolumeAuroraNativeRun.Sky() });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, after.Snapshot.OpticalStatus);
        Assert.AreNotEqual(before.Pixels.Width, after.Pixels.Width);
        Assert.IsGreaterThanOrEqualTo(before.Snapshot.PresentFence, after.Snapshot.CompletedFence);
        Assert.IsGreaterThan(before.Snapshot.GetBalance(D3D12ResourceOwner.Optical).Released,
            after.Snapshot.GetBalance(D3D12ResourceOwner.Optical).Released);
        Assert.IsTrue(VolumeAuroraReferenceHdrIsAbsent(run.Gpu));
        var baseline = await run.Draw(run.Camera());
        for (var y = 0; y < after.Pixels.Height; y++)
        for (var x = 0; x < after.Pixels.Width; x++)
        {
            Assert.AreEqual(baseline.Pixels.DepthAt(x, y), after.Pixels.DepthAt(x, y));
            if (baseline.Pixels.DepthAt(x, y) != 1)
                Assert.IsTrue(baseline.Pixels.ColorAt(x, y).SequenceEqual(after.Pixels.ColorAt(x, y)));
        }
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    private static void LogVolumeAuroraPrimaryFailure(Exception primary) =>
        Console.WriteLine($"VOLUME AURORA PRIMARY FAILURE (before fixture cleanup): {primary}");

    private static void AssertVolumeAuroraSame(OffscreenFrame expected, OffscreenFrame actual)
    {
        Assert.AreEqual(expected.Width, actual.Width);
        Assert.AreEqual(expected.Height, actual.Height);
        for (var y = 0; y < expected.Height; y++)
        for (var x = 0; x < expected.Width; x++)
        {
            Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)), $"RGBA8 differs at ({x},{y}).");
            Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
        }
    }

    private static unsafe bool VolumeAuroraReferenceHdrIsAbsent(GpuDevice gpu) =>
        Pointer.Unbox(typeof(GpuDevice).GetField("_opticalColor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(gpu)!) == null;

    private sealed class VolumeAuroraNativeRun : IAsyncDisposable
    {
        private readonly long _meshBytes;
        // A GPU time measurement runs without the debug layer and DRED.
        private readonly bool _measured;
        private readonly bool _naturalProfile;
        // The test publishes the prop cells and their materials itself, after the first frames of the renderer.
        private readonly bool _lateProps;
        // Replaces the plain sky of the frame that brings the first terrain.
        private RenderSky? _firstSky;
        private readonly NorthGroundFogFootprint? _preparedGroundFog;
        private readonly bool _dormantGhosts;
        private readonly double? _distantRange;
        private bool _groundToHorizon;
        private readonly D3D12TextureHandoff? _precisePropTextures;
        private PlanetVector _naturalEye;
        private const int OverlayRows = 256;
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(60));
        private readonly Stopwatch _phaseClock = Stopwatch.StartNew();
        private readonly CoreRuntimeFixture _fixture = new(new VolumeClock());
        private readonly VolumeResources _unit;
        private readonly VolumeStreamingSelection _selection;
        private readonly PlanetDensityField _source;
        private readonly ConcurrentDictionary<ulong, TaskCompletionSource<OffscreenFrame>> _readbacks = new();
        private readonly D3D12DeviceSession _session;
        private readonly WindowsHostModule _window;
        private ulong _sequence = 2;
        private int _rejectNextRecording;
        private bool _initialized;
        internal readonly ConcurrentDictionary<ulong, int> Executions = new();
        internal readonly ConcurrentDictionary<ulong, uint[]> OpticalTileWords = new();
        internal readonly ConcurrentDictionary<ulong, OpticalRasterRays> OpticalRays = new();
        internal readonly ConcurrentDictionary<ulong, OpticalRasterPrefixPlanes> OpticalPrefixPlanes = new();
        internal volatile bool CaptureOpticalTiles;
        internal WorldSafetyPorts World { get; }
        internal VolumeStreamingCoordinator Terrain { get; }
        internal D3D12Renderer Renderer { get; }
        internal D3D12PropCells? Props { get; }
        internal string Title { get; } = $"Groundwork Volume Aurora {Guid.NewGuid():N}";
        internal VolumePublicationInfo Installed { get; private set; }
        internal OffscreenFrame FirstPixels { get; private set; } = null!;
        internal CancellationToken Token => _deadline.Token;
        internal GpuDevice Gpu => (GpuDevice)typeof(D3D12Renderer).GetField("_observedGpu",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Renderer)!;
        internal bool RejectNextOpticalRecording
        {
            get => Volatile.Read(ref _rejectNextRecording) != 0;
            set => Volatile.Write(ref _rejectNextRecording, value ? 1 : 0);
        }

        private VolumeAuroraNativeRun(bool warp, bool preNearWall, bool attachProps, bool naturalProfile, bool dormantGhosts,
            int naturalWidth, PlanetVector? naturalSelectionCenter, bool preciseMaterialProps, bool foregroundPreview,
            NorthGroundFogFootprint? preparedGroundFog, GpuVolumeUploadTrace? volumeUploadTrace, D3D12SceneColorOutput? sceneColor,
            bool measured, double? distantRange, bool lateProps, GroundTextureSet? groundTextures, bool bouncedLight)
        {
            _distantRange = distantRange;
            _lateProps = lateProps;
            _measured = measured;
            _preparedGroundFog = preparedGroundFog;
            _naturalProfile = naturalProfile;
            _dormantGhosts = dormantGhosts;
            _meshBytes = (naturalProfile ? 32L : 16L) * 1024 * 1024;
            World = _fixture.OpenWorld();
            var recipe = naturalProfile
                ? new PlanetLandformRecipe(1024, -24 * 256, 32 * 256,
                    new(192, 24 * 256), new(96, 12 * 256), new(24, 2 * 256), 48, 1, 2)
                : new PlanetLandformRecipe(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 7);
            var descriptor = new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
                naturalProfile ? new("144ad5db-7b9f-48fc-b316-beb39905c48e") : new("10213243-5465-7687-98a9-bacbdcedfe0f"),
                naturalProfile ? 6847454943382644721UL : 42UL,
                1, 1, 1, recipe.ParameterSha256, naturalProfile ? 4096 : 128);
            _source = new(descriptor, recipe);
            var center = naturalProfile ? naturalSelectionCenter ?? new PlanetVector(16, 4096, 16) : new PlanetVector(152, 0, 0);
            _selection = VolumeStreamingSelection.Select(descriptor, center, new(1, 0, 0), width: naturalProfile ? naturalWidth : 4).WithFineMeshes();
            _unit = new(VolumeStreamingCoordinator.RequiredCpuBytes(_selection, _meshBytes) + OverlayRows * 64L + 4096 +
                (naturalProfile ? _meshBytes : 0), _meshBytes, _meshBytes, _meshBytes, 1, 1, 1, _selection.Requests.Length, 1);
            var baseline = _unit.Retained + _unit.Retained;
            baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 8 };
            var limits = new VolumeStreamingLimits(baseline + _unit + _unit + _unit + _unit,
                baseline, _unit, _unit, _unit, _unit, 12, 16, 512);
            if (preNearWall)
            {
                // A complete canonical block gives the real mesher a valid closed
                // surface, while still placing the camera's near domain in solid.
                const int rows = 125;
                var overlay = new byte[8 + rows * 32];
                BinaryPrimitives.WriteInt32LittleEndian(overlay, rows);
                var index = 0;
                for (var x = 150; x <= 154; x++)
                for (var y = -2; y <= 2; y++)
                for (var z = -2; z <= 2; z++)
                {
                    var row = overlay.AsSpan(8 + index++ * 32, 32);
                    BinaryPrimitives.WriteInt64LittleEndian(row, x);
                    BinaryPrimitives.WriteInt64LittleEndian(row[8..], y);
                    BinaryPrimitives.WriteInt64LittleEndian(row[16..], z);
                    BinaryPrimitives.WriteInt64LittleEndian(row[24..], -128);
                }
                Terrain = new(World, _source, limits, OverlayRows, descriptor, 1, overlay, static material => material == 7);
            }
            else Terrain = new(World, _source, limits, OverlayRows);
            // Diagnostic observations must be enabled before ChangeView emits the first event.
            if (volumeUploadTrace is not null) Terrain.EnableEventTiming();
            if (naturalProfile)
            {
                Assert.IsTrue(Terrain.View.Frame.TryRebase(center, out var frame));
                _ = Terrain.ChangeView(frame, 1);
            }
            var runtime = _fixture.Runtime;
            _window = new(new WindowsHostOptions(Title, 192, 128, 32),
                runtime.UiWake, runtime.RuntimeOwnership);
            var diagnostics = QualificationDiagnostics with { EnableResourceSnapshots = true, VolumeAuroraPreview = true, VolumeForegroundOpticalPreview = foregroundPreview,
                SceneColorOutput = sceneColor, EnableDebugLayer = !measured, EnableDred = !measured,
                GroundTextures = groundTextures, BouncedLight = bouncedLight };
            _session = new(diagnostics, warp);
            Renderer = D3D12Renderer.CreateWithSessionVolumeTerrain(_window, runtime.RuntimeOwnership,
                // WARP compiles a pipeline for the processor within the first frame that draws it. The largest optical
                // pipelines took between four and eight seconds there, and more on a busy runner.
                Terrain, 1, _session, groundTextures is null ? null : GroundOrGrain, startupTimeout: TimeSpan.FromSeconds(15), operationTimeout: TimeSpan.FromSeconds(warp ? 30 : 10));
            Action<ulong, ulong, OffscreenFrame> readback = (sequence, _, pixels) =>
            {
                if (_readbacks.TryGetValue(sequence, out var completion)) completion.TrySetResult(pixels);
            };
            typeof(D3D12Renderer).GetProperty("VolumePresentReadbackForTests", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Renderer, readback);
            // Same internal fault hooks accepted by the existing owner-test constructor;
            // set before initialization while using the actual public session factory.
            typeof(D3D12Renderer).GetField("_retirementHooks", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Renderer, new GpuRetirementTestHooks(
                    BeforeExecute: ObserveExecution,
                    RejectRecordedPlan: _ =>
                    {
                        if (Gpu.OpticalStatusForTests != D3D12OpticalStatus.ReadyRasterForeground ||
                            Interlocked.Exchange(ref _rejectNextRecording, 0) == 0) return false;
                        typeof(GpuDevice).GetField("_volumeOpticalPreparationFailed", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .SetValue(Gpu, true);
                        return true;
                    },
                    BeforeSkyRecord: () =>
                    {
                        if (Gpu.OpticalStatusForTests == D3D12OpticalStatus.ReadyRasterSky &&
                            Interlocked.Exchange(ref _rejectNextRecording, 0) != 0)
                            typeof(GpuDevice).GetField("_volumeOpticalPreparationFailed", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .SetValue(Gpu, true);
                    }) { VolumeUploadTrace = volumeUploadTrace });
            if (attachProps || dormantGhosts)
            {
                var mesh = RenderMesh.Create([new Vector3(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0u, 1u, 2u]);
                var firstAsset = preciseMaterialProps ? CreatePreciseMaterialNativeAsset() :
                    new D3D12PropAsset(new(1, 1, 2, 40, 10, 15), mesh, mesh);
                D3D12PropAsset[] assets = dormantGhosts
                    ? [firstAsset,
                       new(new(2, 2, 2, 40, 10, 15), mesh, mesh) { Transparent = true },
                       new(new(3, 3, 2, 40, 10, 15), mesh, mesh) { Transparent = true },
                       new(new(4, 4, 2, 40, 10, 15), mesh, mesh) { Transparent = true },
                       new(new(5, 5, 2, 40, 10, 15), mesh, mesh) { Transparent = true }]
                    : [firstAsset];
                Props = new(new(2, 2, 2, 2, assets.Length * 2), 1, descriptor.Seed, 1, assets);
                Renderer.AttachPropCells(Props);
                if (preciseMaterialProps)
                {
                    _precisePropTextures = new(new(4, 4, 4096, 4096, 4096, 512 * 1024, 1024 * 1024, 4));
                    Renderer.AttachTextureHandoff(_precisePropTextures);
                }
            }
        }

        // Observe the actual frame-latched admission immediately before execution. This copies
        // existing classifier output only; it never creates coverage or modifies owner state.
        private void ObserveExecution(ulong sequence)
        {
            Executions.AddOrUpdate(sequence, 1, static (_, count) => count + 1);
            if (!CaptureOpticalTiles) return;
            var admitted = (VolumeOpticalAdmission)typeof(GpuDevice)
                .GetField("_volumeOpticalAdmission", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Gpu)!;
            if (admitted.Owner is null) return;
            var words = new uint[GpuOpticalRasterCoverage.WordCount];
            admitted.CopyTileWordsTo(words);
            OpticalTileWords[sequence] = words;
            OpticalRays[sequence] = admitted.Rays;
            OpticalPrefixPlanes[sequence] = admitted.PrefixPlanes;
        }
        // Half rock and half gravel, the most that one vertex can ask for. The grain reads the same byte as three quarters of its
        // strength, which takes as long as all of it.
        private static readonly VolumeTerrainColorEvaluator GroundOrGrain =
            static (_, _) => (uint)Groundwork.Rendering.Textures.GroundTextureSet.Blend(2, 5, .25f) << 24 | 0x406080;

        internal static async Task<VolumeAuroraNativeRun> Start(bool warp, bool preNearWall = false, bool attachProps = false,
            bool naturalProfile = false, bool dormantGhosts = false, int naturalWidth = 8,
            PlanetVector? naturalSelectionCenter = null, bool preciseMaterialProps = false, bool foregroundPreview = false,
            NorthGroundFogFootprint? preparedGroundFog = null, GpuVolumeUploadTrace? volumeUploadTrace = null,
            D3D12SceneColorOutput? sceneColor = null, bool measured = false, double? distantRange = null,
            bool lateProps = false, RenderSky? firstSky = null, bool groundToHorizon = false, GroundTextureSet? groundTextures = null, bool bouncedLight = false)
        {
            var run = new VolumeAuroraNativeRun(warp, preNearWall, attachProps, naturalProfile, dormantGhosts,
                naturalWidth, naturalSelectionCenter, preciseMaterialProps, foregroundPreview, preparedGroundFog, volumeUploadTrace, sceneColor, measured, distantRange, lateProps, groundTextures, bouncedLight) { _firstSky = firstSky, _groundToHorizon = groundToHorizon };
            try { await run.Initialize(); return run; }
            catch (Exception primary)
            {
                run.LogOwnerFailure();
                LogVolumeAuroraPrimaryFailure(primary);
                try { await run.DisposeAsync(); }
                catch (Exception cleanup)
                {
                    throw new AggregateException("Volume Aurora initialization and cleanup both failed.", primary, cleanup);
                }
                throw;
            }
        }

        private async Task Initialize()
        {
            var runtime = _fixture.Runtime;
            var context = new EngineModuleContext(_fixture.Clock,
                new(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)), runtime.Reporter, runtime.StopControl);
            Phase("window initialize");
            await _window.InitializeAsync(context, Token);
            await _window.StartAsync(Token);
            Phase("renderer initialize");
            await Renderer.InitializeAsync(context, Token);
            await Renderer.StartAsync(Token);
            _initialized = true;
            Phase("renderer started");
            AssertPlanetAdapter(Renderer.ReadDiagnostics().Adapter, _session.UseWarp);
            Assert.AreEqual(!_measured, Renderer.ReadDiagnostics().DebugLayerEnabled);
            Assert.AreEqual(!_measured, Renderer.ReadDiagnostics().DredEnabled);
            Assert.AreEqual(RenderSubmissionResult.Accepted, Renderer.TrySubmitVolumeMask(Terrain.View, 1, Vector4.Zero));
            Phase("mask submitted");
            await AwaitStatus(Renderer, state => state.LastPresentedSequence == 1, Token);
            Phase("mask presented");
            Assert.AreEqual(VolumeAdmission.Accepted, Terrain.TryStage(VolumeWorkClass.Movement, _selection, 0, 1,
                _meshBytes, _unit, _source, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Phase("CPU geometry execute");
                Assert.IsTrue(work.Execute(Token));
                Phase("CPU geometry ready");
                await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, 1, BarrierKind.BeginTick);
                var candidates = await CoreRuntimeFixture.SealAsync(World, 1, BarrierKind.CommitResults);
                var distantIncluded = false;
                // This small planet needs more triangles than a landscape to reach the horizon.
                var distant = _distantRange is not { } range ? null : _groundToHorizon
                    ? PlanetDistantTerrain.Build(new PlanetHorizon(_source), _selection, range, 0, 70_000, Token)
                    : PlanetDistantTerrain.Build(_source, _selection, range, Token);
                Assert.AreEqual(_groundToHorizon, distant?.ReachesHorizon == true);
                Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, distant is not null
                    ? Renderer.TryStageVolumeTerrain(work.Generation, _preparedGroundFog, distant, out distantIncluded)
                    : _preparedGroundFog is { } fog
                    ? Renderer.TryStageVolumeTerrain(work.Generation, fog)
                    : Renderer.TryStageVolumeTerrain(work.Generation));
                Assert.AreEqual(_distantRange.HasValue, distantIncluded);
                Phase("native terrain staged");
                await AwaitStatus(Renderer, _ => Renderer.IsVolumeTerrainReady(work.Generation), Token);
                Phase("native terrain ready");
                var prepared = Renderer.TryPrepareVolumePublication(work.Generation, candidates, [], out var admission);
                Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, admission);
                Assert.IsNotNull(prepared);
                var outcome = World.Publication.Finalization.TryFinalize(prepared);
                Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
                CoreRuntimeFixture.PublishObserver(World, outcome.Stamp!.Value, 1);
                Phase("world publication committed");
            }
            using var installed = Terrain.TryRead();
            Assert.IsNotNull(installed);
            Installed = installed.Info;
            if (!_lateProps) PublishPropMaterials();
            if (_naturalProfile) _naturalEye = FindNaturalWalkingEye(installed);
            if (!_lateProps) PublishPropCells();
            var first = new TaskCompletionSource<OffscreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.IsTrue(_readbacks.TryAdd(2, first));
            var camera = Camera();
            if (_firstSky is { } sky) camera = camera with { Sky = sky };
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, Renderer.TrySubmitVolumeTerrain(Installed.Generation, 2, camera));
            Phase("first terrain frame submitted");
            FirstPixels = await AwaitReadback(first.Task);
            Phase("first terrain readback received");
            await AwaitStatus(Renderer, state => state.LastPresentedSequence == 2, Token);
            Phase("first terrain presented");
        }

        internal void PublishPropMaterials()
        {
            if (_precisePropTextures is { } textures)
                PublishPrecisePropNativePalette(textures, Terrain.WorldIdentity, Installed);
        }

        internal void PublishPropCells()
        {
            if (Props is not { } props) return;
            props.Publish(new(Terrain.WorldIdentity, Installed.View.RendererEpoch, Installed.TerrainRevision, Installed.Generation),
                [default, new PropCellKey(1, 0, 0)]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var empty));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(empty, default, []));
            if (_dormantGhosts)
            {
                Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(new(1, 0, 0), 1, out var second));
                Assert.AreEqual(PropCellResult.Accepted, props.TryStage(second, default, []));
            }
        }

        internal VolumeCamera Camera() => _naturalProfile ? NaturalCamera() : new(Installed.View, new(152, 0, 0), Vector3.Normalize(new(-.2f, 1, 0)),
            Vector3.UnitZ, MathF.PI / 2, .1f, 500, Vector4.One, Vector4.Zero)
        { Sky = Sky() with { Aurora = null, Optical = null } };

        internal VolumeCamera NaturalCamera(bool west = false, float rise = 1)
        {
            var sky = NaturalSky(west, rise);
            return new(Installed.View, _naturalEye, sky.Forward, sky.Up, MathF.PI / 3, .08f, 150, Vector4.One, Vector4.Zero)
                { Sky = sky with { Optical = null, Aurora = null } };
        }

        /// <summary>Returns null for a pixel within two metres of the near window.</summary>
        internal double? HeightAboveLandformOutsideWindow(VolumeCamera camera, OffscreenFrame frame, int x, int y, float depth)
        {
            var distance = camera.NearPlane * (double)camera.FarPlane / (camera.FarPlane - depth * (double)(camera.FarPlane - camera.NearPlane));
            var vertical = MathF.Tan(camera.FieldOfView / 2);
            var ray = camera.Forward + Vector3.Cross(camera.Forward, camera.Up) * ((x + .5f) / frame.Width * 2 - 1) * vertical * frame.Width / frame.Height +
                camera.Up * (1 - (y + .5f) / frame.Height * 2) * vertical;
            double px = camera.Position.X + ray.X * distance, py = camera.Position.Y + ray.Y * distance, pz = camera.Position.Z + ray.Z * distance;
            var low = Installed.Minimum.Vertex(0, 0, 0);
            var edge = Installed.Width * 32 + 2;
            if (px > low.X - 2 && px < low.X + edge && py > low.Y - 2 && py < low.Y + edge && pz > low.Z - 2 && pz < low.Z + edge)
                return null;
            return _source.SampleDensity(new LatticeCoordinate((long)Math.Round(px), (long)Math.Round(py), (long)Math.Round(pz))) /
                (double)PlanetDensityField.UnitsPerCell;
        }

        internal RenderSky NaturalSky(bool west = false, float rise = 1)
        {
            var eye = new Vector3((float)_naturalEye.X, (float)_naturalEye.Y, (float)_naturalEye.Z);
            var radial = Vector3.Normalize(eye);
            var east = Vector3.Normalize(Vector3.UnitX - radial * Vector3.Dot(Vector3.UnitX, radial));
            var forward = Vector3.Normalize(radial * rise + (west ? -east : east));
            var up = Vector3.Normalize(Vector3.Cross(Vector3.Cross(forward, radial), forward));
            return new(eye, forward, up, MathF.PI / 3, 4096, 4208, 40, 14,
                new(.0012f, .0026f, .005f), new(.002f), new(.0014f, .003f, .006f), new(.0024f),
                -Vector3.UnitY, 16, .009f, 42)
            {
                Celestial = new(Quaternion.Identity, 0, 0),
                Aurora = new(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 40 / 180), 0, 42, 1, 128, 96, 4),
                Optical = new() { VolumeSky = true },
            };
        }

        private static PlanetVector FindNaturalWalkingEye(VolumeStreamingLease installed)
        {
            Span<VolumeRayHit> hits = stackalloc VolumeRayHit[4];
            var minimum = installed.Info.Minimum.Vertex(0, 0, 0);
            var maximum = new LatticeBrick(installed.Info.Minimum.X + installed.Info.Width,
                installed.Info.Minimum.Y + installed.Info.Width, installed.Info.Minimum.Z + installed.Info.Width).Vertex(0, 0, 0);
            // Keep the search on actual prepared cells. These limits leave the
            // historical 8-cube endpoints unchanged and trim only smaller domains.
            var upper = Math.Min(4192, maximum.Y - 1);
            var lower = Math.Max(4000, minimum.Y + 1);
            foreach (var (x, z) in new[] { (16, 16), (48, 16), (16, 48), (-16, 16), (16, -16), (-48, 16), (16, -48), (-16, -16) })
            {
                var result = installed.Raycast(new(x, upper, z), new(x, lower, z), hits);
                if (result.Status != VolumeQueryStatus.Contact || result.Count != 1 || hits[0].Normal.Y < .94f) continue;
                var height = hits[0].Position.Y;
                var level = true;
                for (var dz = -2; dz <= 2 && level; dz += 2)
                for (var dx = -2; dx <= 2; dx += 2)
                {
                    var footprint = installed.Raycast(new(x + dx, height + 12, z + dz), new(x + dx, height - 2, z + dz), hits);
                    if (footprint.Status != VolumeQueryStatus.Contact || footprint.Count != 1 ||
                        hits[0].Normal.Y < .94f || Math.Abs(hits[0].Position.Y - height) > .5) { level = false; break; }
                }
                if (!level) continue;
                var foot = new PlanetVector(x, height + .3, z);
                Assert.AreEqual(16, x, "Exercise the actual independently confirmed default spawn, not a substitute clearance pose.");
                Assert.AreEqual(16, z);
                Assert.AreEqual(4137.044674682617, foot.Y, 1e-7,
                    "Independent CPU and native fixtures must resolve the same deterministic natural-world foot.");
                var length = Math.Sqrt(foot.X * foot.X + foot.Y * foot.Y + foot.Z * foot.Z);
                var eye = new PlanetVector(foot.X + foot.X / length * 1.65,
                    foot.Y + foot.Y / length * 1.65, foot.Z + foot.Z / length * 1.65);
                Console.WriteLine($"VOLUME AURORA natural spawn: foot={foot}, eye={eye}, source={installed.Info.PlanIdentity}");
                return eye;
            }
            throw new AssertFailedException("The actual natural mesh did not provide a valid ordinary ReferencePlanet spawn footprint.");
        }

        internal void ReportPreparedDomain()
        {
            using var lease = Terrain.TryRead();
            Assert.IsNotNull(lease);
            long triangles = 0;
            foreach (var mesh in lease.Meshes) triangles = checked(triangles + mesh.Triangles.Length);
            Console.WriteLine($"VOLUME AURORA compact requests={_selection.Requests.Length}; width={_selection.Width}; " +
                $"origin={lease.Info.Minimum.Vertex(0, 0, 0)}; actualTriangles={triangles}; plan={lease.Info.PlanIdentity}");
            if (lease.TryGetOpticalCoverage(out var coverage) && coverage is not null)
                Console.WriteLine($"VOLUME AURORA compact fineMinimum={coverage.FineMinimum}; fineMaximum={coverage.FineMaximum}; " +
                    $"meshOuter={coverage.MeshOuterRadiusMeters:R}; walkingEye={_naturalEye}");
            else
                Console.WriteLine("VOLUME AURORA compact fineMinimum/fineMaximum=UNAVAILABLE (no retained coverage metadata)");
        }

        internal static RenderSky Sky(float activity = 1) => new(new(152, 0, 0), Vector3.Normalize(new(-.2f, 1, 0)),
            Vector3.UnitZ, MathF.PI / 2, 128, 160, 16, 8,
            Vector3.Zero, Vector3.Zero, new(.0001f), new(.0001f), Vector3.UnitY, 0, .01f, 7)
        {
            Celestial = new(Quaternion.Identity, 0, 0),
            Aurora = new(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2), 0, 7, activity, 64, 32, 4),
            Optical = new() { VolumeSky = true },
        };

        internal async Task<(ulong Sequence, OffscreenFrame Pixels, D3D12ResourceSnapshot Snapshot)> Draw(VolumeCamera camera)
        {
            var sequence = checked(++_sequence);
            var result = new TaskCompletionSource<OffscreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.IsTrue(_readbacks.TryAdd(sequence, result));
            Assert.AreEqual(RenderSubmissionResult.Accepted, Renderer.TrySubmitVolumeCamera(Installed.Generation, sequence, camera));
            Phase($"camera {sequence} submitted");
            var pixels = await AwaitReadback(result.Task);
            Phase($"camera {sequence} readback received");
            _readbacks.TryRemove(sequence, out _);
            await AwaitStatus(Renderer, state => state.LastPresentedSequence == sequence, Token);
            D3D12ResourceSnapshot snapshot;
            while (!Renderer.TryReadResourceDiagnostics(out snapshot) || snapshot.FrameSequence != sequence)
            {
                ThrowIfOwnerFailed();
                await Task.Delay(1, Token);
            }
            return (sequence, pixels, snapshot);
        }

        private ExceptionDispatchInfo? LogOwnerFailure()
        {
            var actual = (ExceptionDispatchInfo?)typeof(D3D12Renderer).GetField("_primary",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Renderer);
            if (actual is not null)
                Console.WriteLine($"VOLUME AURORA ACTUAL OWNER EXCEPTION: {actual.SourceException}");
            return actual;
        }

        private void ThrowIfOwnerFailed() => LogOwnerFailure()?.Throw();

        private async Task<OffscreenFrame> AwaitReadback(Task<OffscreenFrame> readback)
        {
            while (!readback.IsCompleted)
            {
                ThrowIfOwnerFailed();
                await Task.WhenAny(readback, Task.Delay(10, Token));
                Token.ThrowIfCancellationRequested();
            }
            ThrowIfOwnerFailed();
            return await readback;
        }

        private void Phase(string phase)
        {
            var renderer = Renderer.Read();
            Console.WriteLine($"VOLUME AURORA phase={phase}; elapsed={_phaseClock.Elapsed.TotalSeconds:F3}s; " +
                $"lifecycle={renderer.Lifecycle}; surface={renderer.Surface}; accepted={renderer.LastAcceptedSequence}; " +
                $"presented={renderer.LastPresentedSequence}; fault={renderer.FirstFault}");
        }

        /// <summary>Corrects the outer window size once, so the client area gets the requested size.</summary>
        internal async Task ResizeClient(int width, int height)
        {
            await Resize(width, height);
            var applied = Renderer.Read();
            if (applied.AppliedWidth != width)
                await Resize(width + (width - applied.AppliedWidth), height + (height - applied.AppliedHeight));
        }

        internal async Task AwaitIdle()
        {
            while (!Gpu.IsIdle)
            {
                ThrowIfOwnerFailed();
                await Task.Delay(1, Token);
            }
        }

        internal async Task Resize(int width, int height)
        {
            var before = Renderer.Read();
            var handle = FindWindow(null, Title);
            Assert.AreNotEqual(0, handle);
            Assert.IsTrue(SetWindowPos(handle, 0, 0, 0, width, height, 0x0016));
            await AwaitStatus(Renderer, state => state.Surface == RenderSurfaceState.Drawable &&
                state.AppliedWidth != before.AppliedWidth, Token);
        }

        public async ValueTask DisposeAsync()
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            D3D12ResourceSnapshot released = default;
            D3D12DiagnosticsSnapshot? diagnostics = null;
            var hasReleased = false;
            try
            {
                // This is the last session owner. End retained-session custody
                // before the owner's final live-object report, as in the canonical
                // handoff tests; anonymous live children remain a strict failure.
                _session.Dispose();
                if (_initialized)
                {
                    Phase("session ended; owner stopping");
                    await Renderer.StopAsync(cleanup.Token);
                    await _window.StopAsync(cleanup.Token);
                    Phase("owner stopped");
                    hasReleased = Renderer.TryReadResourceDiagnostics(out released);
                    diagnostics = Renderer.ReadDiagnostics();
                }
            }
            finally
            {
                try { await Renderer.DisposeAsync(); }
                finally
                {
                    try { await _window.DisposeAsync(); }
                    finally
                    {
                        try { _session.Dispose(); }
                        finally
                        {
                            Terrain.Stop();
                            _fixture.Dispose();
                            _deadline.Dispose();
                        }
                    }
                }
            }
            if (!_initialized) return;
            Assert.IsTrue(hasReleased);
            if (_precisePropTextures is { } textures)
                Assert.AreEqual(default(D3D12TextureUsage), textures.ReadUsage());
            Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
            Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);
            Assert.IsNotNull(diagnostics);
            AssertCleanDiagnostics(diagnostics, diagnosticsRequested: !_measured);
        }
    }
}

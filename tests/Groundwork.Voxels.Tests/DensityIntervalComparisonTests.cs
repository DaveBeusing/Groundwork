using System.Reflection;
using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class DensityIntervalComparisonTests
{
    [TestMethod]
    [DataRow(0, 0, 0, 1)]
    [DataRow(8, 0, 0, 1)]
    [DataRow(0, 3, 0, 0)]
    public void SameSourceModesRetainExactPayloadAndSurfaceFreeClassification(int x, int y, int z, int proofs)
    {
        var source = Field();
        var key = new LatticeBrick(x, y, z);
        var actual = Store(source, DensityIntervalMode.ConservativeProof);
        var control = Store(source, DensityIntervalMode.FullSignScan);
        var a = Generate(actual, key);
        var b = Generate(control, key);
        Assert.AreEqual(proofs, a.IntervalProvenBricks);
        Assert.AreEqual(1 - proofs, a.FullSignScanBricks);
        Assert.AreEqual(0, b.IntervalProvenBricks);
        Assert.AreEqual(1, b.FullSignScanBricks);
        Assert.AreEqual(a.SurfaceFreeBricks, b.SurfaceFreeBricks);
        Assert.AreEqual(proofs, a.SurfaceFreeBricks);
        Assert.AreEqual(Fingerprint(actual, key), Fingerprint(control, key));
        using var lease = control.TryAcquire(key);
        Assert.IsNotNull(lease);
        Assert.AreEqual(source.SampleDensity(key.Vertex(17, 9, 32)), lease.ReadDensity(17, 9, 32));
        Assert.AreEqual(source.SampleMaterial(key.Vertex(17, 9, 31)), lease.ReadMaterial(17, 9, 31));
        Assert.AreEqual(default, Generate(control, key), "A known brick is not newly classified.");
        Assert.AreEqual((long)PlanetBrickStore.BrickPayloadBytes, actual.ChargedPayloadBytes);
        Assert.AreEqual(actual.ChargedPayloadBytes, control.ChargedPayloadBytes);
        var sum = a + b;
        Assert.AreEqual(2, sum.IntervalProvenBricks + sum.FullSignScanBricks);
        Assert.AreEqual(a.SurfaceFreeBricks + b.SurfaceFreeBricks, sum.SurfaceFreeBricks);
    }

    [TestMethod]
    public void OverlayWriteDefeatsProofInBothModesWithoutChangingSamples()
    {
        var field = Field();
        var overlayType = typeof(PlanetBrickStore).Assembly.GetType("Groundwork.Voxels.VolumeEditOverlay")!;
        var overlay = Activator.CreateInstance(overlayType, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [field], null)!;
        var edited = (IPlanetBrickSource)overlayType.GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [new VolumeBrushIntent(1, 1, 0, default, default, VolumeBrushOperation.Remove),
                64, (Action)(() => { }), null])!;
        var a = Store(edited, DensityIntervalMode.ConservativeProof);
        var b = Store(edited, DensityIntervalMode.FullSignScan);
        var aTiming = Generate(a, default);
        var bTiming = Generate(b, default);
        Assert.AreEqual(0, aTiming.IntervalProvenBricks);
        Assert.AreEqual(1, aTiming.FullSignScanBricks);
        Assert.AreEqual(0, aTiming.SurfaceFreeBricks);
        Assert.AreEqual(aTiming.IntervalProvenBricks, bTiming.IntervalProvenBricks);
        Assert.AreEqual(aTiming.FullSignScanBricks, bTiming.FullSignScanBricks);
        Assert.AreEqual(aTiming.SurfaceFreeBricks, bTiming.SurfaceFreeBricks);
        Assert.AreEqual(Fingerprint(a, default), Fingerprint(b, default));
    }

    [TestMethod]
    [DataRow(DensityIntervalMode.ConservativeProof)]
    [DataRow(DensityIntervalMode.FullSignScan)]
    public void ModesKeepCancellationQuotaAndRetainedLeaseSemantics(DensityIntervalMode mode)
    {
        var source = Field();
        var store = Store(source, mode);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => store.TryGenerate(default, canceled.Token));
        Assert.AreEqual(0L, store.ChargedPayloadBytes);
        var timing = Generate(store, default);
        Assert.AreEqual(1, timing.IntervalProvenBricks + timing.FullSignScanBricks);
        Assert.IsFalse(store.TryGenerate(new(1, 0, 0)));
        var lease = store.TryAcquire(default);
        Assert.IsNotNull(lease);
        Assert.IsNull(store.TryAcquire(default));
        Assert.IsTrue(store.Evict(default));
        Assert.AreEqual(source.SampleDensity(default(LatticeCoordinate)), lease.ReadDensity(0, 0, 0));
        Assert.AreEqual((long)PlanetBrickStore.BrickPayloadBytes, store.ChargedPayloadBytes);
        lease.Dispose();
        Assert.AreEqual(0L, store.ChargedPayloadBytes);
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.ReadDensity(0, 0, 0));
    }

    [TestMethod]
    public void ExistingConstructorsDefaultToProofAndAllModesAreValidated()
    {
        var source = Field();
        Assert.AreEqual(DensityIntervalMode.ConservativeProof,
            new PlanetBrickStore(source, 0, 0).IntervalMode);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Store(source, (DensityIntervalMode)2));
        using var fixture = new CoreRuntimeFixture();
        var world = fixture.OpenWorld();
        var limits = Limits(source.Descriptor).Limits;
        using var ordinary = new VolumeStreamingCoordinator(world, source.Descriptor, limits);
        using var editable = new VolumeStreamingCoordinator(world, source, limits, 64);
        using var restored = new VolumeStreamingCoordinator(world, source, limits, 64, source.Descriptor,
            1, new byte[8], _ => true, default);
        Assert.AreEqual(DensityIntervalMode.ConservativeProof, ordinary.IntervalMode);
        Assert.AreEqual(DensityIntervalMode.ConservativeProof, editable.IntervalMode);
        Assert.AreEqual(DensityIntervalMode.ConservativeProof, restored.IntervalMode);
        using var controlledRestore = new VolumeStreamingCoordinator(world, source, limits, 64, source.Descriptor,
            1, new byte[8], _ => true, null, DensityIntervalMode.FullSignScan);
        Assert.AreEqual(DensityIntervalMode.FullSignScan, controlledRestore.IntervalMode);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new VolumeStreamingCoordinator(world, source.Descriptor, limits, (DensityIntervalMode)(-1)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new VolumeStreamingCoordinator(world, source, limits, 64, (DensityIntervalMode)2));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new VolumeStreamingCoordinator(world, source, limits, 64, source.Descriptor, 1, new byte[8],
                _ => true, null, (DensityIntervalMode)2));
    }

    [TestMethod]
    public async Task SameBinaryModesPublishIdenticalGeometryCollisionAndReuse()
    {
        var candidate = await Publish(DensityIntervalMode.ConservativeProof);
        var control = await Publish(DensityIntervalMode.FullSignScan);
        Assert.IsGreaterThan(0, candidate.Profile.BrickTiming.IntervalProvenBricks);
        Assert.AreEqual(0, control.Profile.BrickTiming.IntervalProvenBricks);
        Assert.AreEqual(candidate.Profile.BrickTiming.IntervalProvenBricks, candidate.Profile.BrickTiming.DeferredPayloadBricks);
        Assert.AreEqual(0, control.Profile.BrickTiming.DeferredPayloadBricks);
        Assert.AreEqual(64, control.Profile.BrickTiming.FullSignScanBricks);
        Assert.AreEqual(64, candidate.Profile.BrickTiming.IntervalProvenBricks + candidate.Profile.BrickTiming.FullSignScanBricks);
        Assert.AreEqual(candidate.Profile.BrickTiming.SurfaceFreeBricks, control.Profile.BrickTiming.SurfaceFreeBricks);
        VolumeReuseAssertions.SameGeometry(candidate.Profile, control.Profile);
        Assert.AreEqual(candidate.Info, control.Info);
        Assert.AreEqual(candidate.Ray, control.Ray);
        CollectionAssert.AreEqual(candidate.Hits, control.Hits);
        Assert.AreEqual(candidate.Sweep, control.Sweep);
        CollectionAssert.AreEqual(candidate.Overlay, control.Overlay);
    }

    private static async Task<(VolumeStreamingWorkDetailedProfile Profile, VolumePublicationInfo Info,
        VolumeRayResult Ray, VolumeRayHit[] Hits, VolumeSweepResult Sweep, byte[] Overlay)> Publish(DensityIntervalMode mode)
    {
        var source = Field();
        using var fixture = new CoreRuntimeFixture();
        var world = fixture.OpenWorld();
        var (selection, unit, limits) = Limits(source.Descriptor);
        using var coordinator = new VolumeStreamingCoordinator(world, source, limits, 64, mode);
        Assert.AreEqual(mode, coordinator.IntervalMode);
        Assert.IsTrue(coordinator.ConfirmMask(coordinator.View));
        Assert.AreEqual(VolumeAdmission.Accepted, coordinator.TryStage(VolumeWorkClass.Movement, selection,
            0, 1, 10_000_000, unit, source, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.ExecuteDetailedProfiled(out var profile));
            await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(world, 1, BarrierKind.BeginTick);
            var candidates = await CoreRuntimeFixture.SealAsync(world, 1, BarrierKind.CommitResults);
            var publication = coordinator.TryPreparePublication(work.Generation, candidates, []);
            Assert.IsNotNull(publication);
            var committed = world.Publication.Finalization.TryFinalize(publication);
            Assert.AreEqual(BarrierStatus.Committed, committed.Status);
            CoreRuntimeFixture.PublishObserver(world, committed.Stamp!.Value, 1);
            using var lease = coordinator.TryRead();
            Assert.IsNotNull(lease);
            var hits = new VolumeRayHit[8];
            var ray = lease.Raycast(new(1, 160, 1), new(1, 96, 1), hits);
            Assert.AreEqual(VolumeQueryStatus.Contact, ray.Status);
            var sweep = lease.Sweep(new(new(1, 140, 1), new(1, 140, 1), 0.25), new(0, -24, 0));
            Assert.AreEqual(VolumeQueryStatus.Contact, sweep.Status);
            var overlay = new byte[lease.EditOverlayBytes];
            Assert.IsTrue(lease.TryWriteEditOverlay(overlay, out var written));
            Assert.AreEqual(overlay.Length, written);
            Assert.AreEqual(VolumeAdmission.Accepted, coordinator.TryStagePrivate(VolumeWorkClass.Recovery, selection,
                1, 1, 10_000_000, unit, source, out var recovery));
            Assert.IsNotNull(recovery);
            using (recovery)
            {
                Assert.IsTrue(recovery.ExecuteDetailedProfiledReusingPublishedTerrain(out var reused));
                Assert.IsTrue(reused.Bricks.ToArray().All(brick => brick.Reused));
                Assert.IsTrue(reused.Meshes.ToArray().All(mesh => mesh.Reused));
                Assert.AreEqual(0, reused.BrickTiming.IntervalProvenBricks + reused.BrickTiming.FullSignScanBricks);
                VolumeReuseAssertions.SameGeometry(profile, reused);
            }
            return (profile, lease.Info, ray, hits[..ray.Count], sweep, overlay);
        }
    }

    private static (VolumeStreamingSelection Selection, VolumeResources Unit, VolumeStreamingLimits Limits) Limits(PlanetDescriptor descriptor)
    {
        var selection = VolumeStreamingSelection.Select(descriptor, new(0, 128, 0), new(0, 0, 1));
        var cpu = VolumeStreamingCoordinator.RequiredCpuBytes(selection, 10_000_000) + 64 * 64L + selection.Requests.Length * 64L;
        var unit = new VolumeResources(cpu, 100, 20, 100, 1, 1, 1, 64, 1);
        var baseline = unit.Retained + unit.Retained;
        baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 16 };
        return (selection, unit, new(baseline + unit + unit + unit + unit,
            baseline, unit, unit, unit, unit, 16, 16, 1024));
    }

    private static PlanetBrickStore Store(IPlanetBrickSource source, DensityIntervalMode mode) =>
        new(source, PlanetBrickStore.BrickPayloadBytes, 1, mode);

    private static VolumeBrickGenerationTiming Generate(PlanetBrickStore store, LatticeBrick key)
    {
        var method = typeof(PlanetBrickStore).GetMethod("TryGenerateProfiled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object?[] args = [key, null, CancellationToken.None];
        Assert.IsTrue((bool)method.Invoke(store, args)!);
        return (VolumeBrickGenerationTiming)args[1]!;
    }

    private static object Fingerprint(PlanetBrickStore store, LatticeBrick key) =>
        typeof(PlanetBrickStore).GetMethod("Fingerprint", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(store, [key])!;

    private static PlanetDensityField Field()
    {
        var recipe = new PlanetLandformRecipe(1024, 0, 0, new(192, 0), new(96, 0), new(24, 0), 48, 7, 19);
        return new(new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, recipe.ParameterSha256, 128), recipe);
    }
}

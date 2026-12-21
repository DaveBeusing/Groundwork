using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumePhysicsGeometryTests
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
    private static readonly PlanetVector Low = new(-2, -2, 15);
    private static readonly PlanetVector High = new(2, 2, 17);

    [TestMethod]
    public void DefaultReadAndMalformedInputsDoNotReportGeometry()
    {
        var read = default(VolumePhysicsRead);
        var output = new VolumePhysicsTriangle[4];
        var result = read.CopyTriangles(Low, High, output);
        Assert.AreEqual(VolumeQueryStatus.Invalid, result.Status);
        Assert.AreEqual(0, result.Count);
        Assert.AreEqual(0, result.ScannedTriangles);
    }

    [TestMethod]
    public async Task BoundedCopyMatchesTheAuthoritativeCompleteTrianglesAndDoesNotAllocate()
    {
        using var run = new Run();
        await run.Publish();
        using var frame = await run.Open();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        var expected = new List<VolumePhysicsTriangle>();
        foreach (var mesh in lease.Meshes)
        foreach (var t in mesh.Triangles)
        {
            var a = Position(mesh, t.A.Position); var b = Position(mesh, t.B.Position); var c = Position(mesh, t.C.Position);
            if (Intersects(Low, High, a, b, c)) expected.Add(new(a, b, c, t.IsTransition));
        }
        Assert.IsGreaterThan(0, expected.Count);
        var output = new VolumePhysicsTriangle[4096];
        var scratch = (Output: output, Result: default(VolumePhysicsGeometryResult));
        VolumePhysicsReadAction<(VolumePhysicsTriangle[] Output, VolumePhysicsGeometryResult Result)> copy =
            static (scoped VolumePhysicsRead read, ref (VolumePhysicsTriangle[] Output, VolumePhysicsGeometryResult Result) state) =>
                state.Result = read.CopyTriangles(Low, High, state.Output);
        var stamp = run.World.Publication.Committed.Read().Stamp;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(stamp, ref scratch, copy));
        Assert.AreEqual(VolumeQueryStatus.Clear, scratch.Result.Status);
        Assert.AreEqual(lease.Info, scratch.Result.Terrain);
        Assert.AreEqual(expected.Count, scratch.Result.Count);
        CollectionAssert.AreEqual(expected.ToArray(), output[..scratch.Result.Count]);
        Assert.IsGreaterThan(scratch.Result.Count, scratch.Result.ScannedTriangles);
        // Warm both closed generic paths and measurement before counting the borrowed read and complete copy.
        _ = GC.GetAllocatedBytesForCurrentThread();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var readStatus = run.Coordinator.ReadPhysicsTick(stamp, ref scratch, copy);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, readStatus);
        Assert.AreEqual(0L, allocated);
        Assert.AreEqual(VolumeQueryStatus.Clear, scratch.Result.Status);
    }

    [TestMethod]
    public async Task CoverageInvalidBoundsAndBudgetsFailClosedWithoutPartialGeometry()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        int unused = 0;
        var stamp = run.World.Publication.Committed.Read().Stamp;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(stamp, ref unused,
            static (scoped VolumePhysicsRead read, ref int _) =>
            {
                var output = new VolumePhysicsTriangle[4096];
                Assert.AreEqual(VolumeQueryStatus.Invalid, read.CopyTriangles(new(double.NaN, 0, 0), High, output).Status);
                Assert.AreEqual(VolumeQueryStatus.Invalid, read.CopyTriangles(High, Low, output).Status);
                Assert.AreEqual(VolumeQueryStatus.Invalid, read.CopyTriangles(Low, High, output, 0).Status);
                Assert.AreEqual(VolumeQueryStatus.Invalid, read.CopyTriangles(Low, High, output, 131073).Status);
                Assert.AreEqual(VolumeQueryStatus.Invalid, read.CopyTriangles(Low, High, new VolumePhysicsTriangle[4097]).Status);
                var absent = read.CopyTriangles(new(-10000, 0, 0), High, output);
                Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, absent.Status); Assert.AreEqual(0, absent.Count);
                var scanned = read.CopyTriangles(Low, High, output, 1);
                Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, scanned.Status); Assert.AreEqual(0, scanned.Count);
                Assert.AreEqual(1, scanned.ScannedTriangles);
                var partial = new VolumePhysicsTriangle[1];
                var capped = read.CopyTriangles(Low, High, partial);
                Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, capped.Status); Assert.AreEqual(0, capped.Count);
                Assert.AreEqual(default, partial[0]);
                var emptyBuffer = read.CopyTriangles(Low, High, []);
                Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, emptyBuffer.Status); Assert.AreEqual(0, emptyBuffer.Count);
                var emptySpace = read.CopyTriangles(new(-1, -1, 20), new(1, 1, 21), output);
                Assert.AreEqual(VolumeQueryStatus.Clear, emptySpace.Status); Assert.AreEqual(0, emptySpace.Count);
            }));
    }

    [TestMethod]
    public async Task GeometryRemainsBorrowedDuringStopButItsReadCannotBeAccepted()
    {
        using var run = new Run(); await run.Publish(); using var frame = await run.Open();
        var coordinator = run.Coordinator;
        int readers = coordinator.Statistics.Readers;
        var stamp = run.World.Publication.Committed.Read().Stamp;
        var status = coordinator.ReadPhysicsTick(stamp, ref coordinator,
            static (scoped VolumePhysicsRead read, ref VolumeStreamingCoordinator owner) =>
            {
                owner.Stop();
                var result = read.CopyTriangles(Low, High, new VolumePhysicsTriangle[4096]);
                Assert.AreEqual(VolumeQueryStatus.Clear, result.Status);
                Assert.IsGreaterThan(0, result.Count);
            });
        Assert.AreEqual(VolumePhysicsReadStatus.Stopped, status);
        Assert.AreEqual(readers, coordinator.Statistics.Readers);
        Assert.IsFalse(coordinator.IsCurrentPhysicsTerrain(stamp, default));
    }

    [TestMethod]
    public async Task ReplacedOrdinaryLodMapDoesNotGrantFinePhysicsGeometryCoverage()
    {
        foreach (var stride in new[] { 2, 1 })
        {
            using var run = new Run(stride);
            await run.Publish();
            using var frame = await run.Open();
            Assert.IsTrue(run.Coordinator.HasAdmittedCoverage(new(0, 0, 16)),
                "Ordinary admitted support extent is independent of fine triangle-query coverage.");
            var state = (Output: new VolumePhysicsTriangle[4096], Result: default(VolumePhysicsGeometryResult));
            var stamp = run.World.Publication.Committed.Read().Stamp;
            Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(stamp, ref state,
                static (scoped VolumePhysicsRead read,
                    ref (VolumePhysicsTriangle[] Output, VolumePhysicsGeometryResult Result) value) =>
                    value.Result = read.CopyTriangles(Low, High, value.Output)));
            if (stride == 2)
            {
                Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, state.Result.Status);
                Assert.AreEqual(0, state.Result.Count);
                Assert.AreEqual(0, state.Result.ScannedTriangles);
                Assert.IsTrue(state.Output.All(triangle => triangle == default));
            }
            else
            {
                Assert.AreEqual(VolumeQueryStatus.Clear, state.Result.Status);
                Assert.IsGreaterThan(0, state.Result.Count);
            }
        }
    }
    private static PlanetVector Position(PlanetVolumeMesh mesh, System.Numerics.Vector3 p)
    {
        double cell = mesh.Descriptor.CellSizeMeters;
        return new(mesh.Origin.X * cell + p.X * cell, mesh.Origin.Y * cell + p.Y * cell, mesh.Origin.Z * cell + p.Z * cell);
    }

    private static bool Intersects(PlanetVector low, PlanetVector high, PlanetVector a, PlanetVector b, PlanetVector c) =>
        Math.Min(a.X, Math.Min(b.X, c.X)) <= high.X && Math.Max(a.X, Math.Max(b.X, c.X)) >= low.X &&
        Math.Min(a.Y, Math.Min(b.Y, c.Y)) <= high.Y && Math.Max(a.Y, Math.Max(b.Y, c.Y)) >= low.Y &&
        Math.Min(a.Z, Math.Min(b.Z, c.Z)) <= high.Z && Math.Max(a.Z, Math.Max(b.Z, c.Z)) >= low.Z;

    private sealed class Source : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => VolumePhysicsGeometryTests.Descriptor;
        public long SampleDensity(LatticeCoordinate p) => p.Z - 16;
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }

    private sealed class Run : IDisposable
    {
        private readonly CoreRuntimeFixture fixture = new();
        private readonly Source source = new();
        private readonly VolumeStreamingSelection selection;
        private readonly VolumeResources unit;
        private ulong generation;
        public WorldSafetyPorts World { get; }
        public VolumeStreamingCoordinator Coordinator { get; }
        public ulong Tick { get; private set; }

        public Run(int meshStride = 0)
        {
            World = fixture.OpenWorld();
            selection = VolumeStreamingSelection.Select(source.Descriptor, default, new(1, 0, 0));
            if (meshStride != 0)
                selection = selection.WithMeshStrides(Enumerable.Repeat(meshStride, selection.Requests.Length).ToArray());
            unit = new(VolumeStreamingCoordinator.RequiredCpuBytes(selection, 10_000_000), 100, 20, 100, 1, 1, 1, 64, 1);
            var baseline = unit.Retained + unit.Retained;
            baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 16 };
            var limits = new VolumeStreamingLimits(baseline + unit + unit + unit + unit, baseline, unit, unit, unit, unit, 16, 16, 1024);
            Coordinator = new(World, source.Descriptor, limits);
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
        }

        public async Task Publish()
        {
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, selection,
                0, 1, 10_000_000, unit, source, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute()); generation = work.Generation;
                await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
                var candidates = await CoreRuntimeFixture.SealAsync(World, Tick, BarrierKind.CommitResults);
                var prepared = Coordinator.TryPreparePublication(work.Generation, candidates, []); Assert.IsNotNull(prepared);
                var result = World.Publication.Finalization.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Committed, result.Status);
                CoreRuntimeFixture.PublishObserver(World, result.Stamp!.Value, (int)Tick);
            }
        }

        public async Task<VolumeFrameRegistration> Open()
        {
            var frame = Coordinator.TryRegisterFrame(generation, Coordinator.View, 1); Assert.IsNotNull(frame);
            Assert.IsTrue(Coordinator.AcknowledgeFrame(frame));
            await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
            Assert.IsTrue(Coordinator.BeginTick(World.Publication.Committed.Read().Stamp));
            return frame;
        }

        public void Dispose() { Coordinator.Stop(); fixture.Dispose(); }
    }
}

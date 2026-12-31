using System.Collections.Concurrent;
using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeStreamingTests
{
    private const int ManyWorkers = 4;
    private const long WorkerMeshBytes = 32L * 1024 * 1024;

    [TestMethod]
    [DataRow(1u)]
    [DataRow(PlanetGeologyField.GeneratorVersion)]
    [DataRow(PlanetGeologyField.ConnectedGeneratorVersion)]
    public void WorkersBuildTheSameTerrainAsOneThread(uint version)
    {
        var (field, windows) = WorkerWindows(version);
        foreach (var window in windows)
        {
            using var single = new WorkerRun(field, window);
            using var many = new WorkerRun(field, window);
            many.Work.MaximumWorkers = ManyWorkers;
            Assert.IsTrue(single.Work.ExecuteDetailedProfiled(out var expected));
            Assert.IsTrue(many.Work.ExecuteDetailedProfiled(out var profile));
            VolumeReuseAssertions.SameGeometry(expected, profile);
            Assert.IsTrue(profile.Meshes.ToArray().Any(static mesh => mesh.TriangleCount > 0), "The window shows no surface.");
        }
    }

    [TestMethod]
    public void WorkersShareOneBuild()
    {
        using var run = new Run();
        using var together = new Barrier(2);
        var threads = new ConcurrentDictionary<int, bool>();
        // Two bricks have to be sampled at the same time, or the first one never continues.
        using var work = run.Stage(VolumeWorkClass.Movement, 0, 1, new MeetingSource(() =>
        {
            if (threads.TryAdd(Environment.CurrentManagedThreadId, true) && threads.Count <= 2)
                Assert.IsTrue(together.SignalAndWait(TimeSpan.FromSeconds(30)), "The bricks were sampled one after another.");
        }));
        work.MaximumWorkers = 2;
        Assert.IsTrue(work.Execute());
        Assert.HasCount(2, threads);
    }

    [TestMethod]
    public void OneWorkerStaysOnTheCallingThread()
    {
        using var run = new Run();
        var caller = Environment.CurrentManagedThreadId;
        using var work = run.Stage(VolumeWorkClass.Movement, 0, 1, new MeetingSource(() =>
            Assert.AreEqual(caller, Environment.CurrentManagedThreadId)));
        Assert.AreEqual(1, work.MaximumWorkers);
        Assert.IsTrue(work.Execute());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => work.MaximumWorkers = 0);
    }

    [TestMethod]
    [DataRow("source failure")]
    [DataRow("cancelled token")]
    [DataRow("disposed work")]
    [DataRow("mesh budget")]
    public void StoppedWorkersKeepTheFailureAndReleaseTheirReservation(string reason)
    {
        using var run = new Run();
        using var cancel = new CancellationTokenSource();
        VolumeStreamingWork? work = null;
        var samples = 0;
        var source = new MeetingSource(() =>
        {
            if (Interlocked.Increment(ref samples) != 40_000)
                return;
            if (reason == "source failure") throw new NotSupportedException("broken source");
            if (reason == "cancelled token") cancel.Cancel();
            if (reason == "disposed work") work!.Dispose();
        });
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.TryStage(VolumeWorkClass.Movement, run.Selection, 0, 1,
            reason == "mesh budget" ? 1024 : 2_000_000, run.Unit, source, out work));
        Assert.IsNotNull(work);
        work.MaximumWorkers = ManyWorkers;
        switch (reason)
        {
            case "source failure":
                Assert.AreEqual("broken source", Assert.ThrowsExactly<NotSupportedException>(() => work.Execute()).Message);
                break;
            case "cancelled token":
                Assert.Throws<OperationCanceledException>(() => work.Execute(cancel.Token));
                break;
            case "disposed work":
                Assert.IsFalse(work.Execute());
                break;
            default:
                Assert.AreEqual("Mesh exceeds the reserved payload.", Assert.ThrowsExactly<InvalidOperationException>(() => work.Execute()).Message);
                break;
        }
        work.Dispose();
        Assert.AreEqual(0, run.Coordinator.Statistics.Generations);
        Assert.AreEqual(default, run.Coordinator.Statistics.Used);
    }

    [TestMethod]
    public async Task WorkersReusePublishedTerrainAhead()
    {
        using var run = new Run();
        var sampler = new Source();
        using var initial = run.Stage(VolumeWorkClass.Movement, 0, 1, sampler);
        initial.MaximumWorkers = ManyWorkers;
        Assert.IsTrue(initial.Execute());
        await run.Publish(initial);
        var shifted = VolumeStreamingSelection.Select(Descriptor, new(64, 0, 0), new(1, 0, 0));
        using var ahead = StageAheadOfPublished(run, shifted, sampler);
        ahead.MaximumWorkers = ManyWorkers;
        Assert.IsTrue(ahead.ExecuteDetailedProfiledReusingPublishedAhead(out var profile));
        Assert.AreEqual(32, profile.Bricks.ToArray().Count(static brick => brick.Reused));
        using var cold = StagePrivateRecipient(run, VolumeWorkClass.Recovery, shifted, sampler, 1);
        Assert.IsTrue(cold.ExecuteDetailedProfiled(out var expected));
        VolumeReuseAssertions.SameGeometry(expected, profile);
    }

    // Caves cover shaft windows with much more surface than open ground.
    private static (IPlanetBrickSource Field, VolumeStreamingSelection[] Windows) WorkerWindows(uint version)
    {
        const double radius = 4148;
        var landform = new PlanetLandformRecipe(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19);
        var geology = new PlanetGeologyRecipe(landform, 4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);
        var relief = new PlanetConnectedRecipe(geology, 2, 512, 384, 256, 128);
        if (version == 1)
            return (new Source(), [VolumeStreamingSelection.Select(Descriptor, default, new(1, 0, 0))]);
        var descriptor = new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"), new("a15674a1-cc47-49fc-8c0a-abd0ae90e036"),
            42, version, PlanetDensityField.TerrainSchemaVersion, 2,
            version == PlanetGeologyField.ConnectedGeneratorVersion ? relief.ParameterSha256 : geology.ParameterSha256, radius);
        var field = version == PlanetGeologyField.ConnectedGeneratorVersion
            ? PlanetTerrainGenerator.CreateConnected(descriptor, relief) : new PlanetGeologyField(descriptor, geology);
        return (field, [.. new[] { 4148.0, 4118, 4084 }.Select(height => VolumeStreamingSelection.SelectCave(descriptor, new(height, 32, 34),
            new(0, -1, 0), new(new(height + .25, 32, 34), new(height + 1.55, 32, 34), .25), new(0, -18, 0), supportCells: 12))]);
    }

    private sealed class WorkerRun : IDisposable
    {
        private readonly CoreRuntimeFixture _fixture = new(new StreamingClock());
        internal WorkerRun(IPlanetBrickSource field, VolumeStreamingSelection window)
        {
            var unit = new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(window, WorkerMeshBytes), 100, 20, 100, 1, 1, 1,
                window.Requests.Length, 1);
            var baseline = unit.Retained with { LeaseSlots = unit.LeaseSlots + 16 };
            Coordinator = new(_fixture.OpenWorld(), field.Descriptor,
                new VolumeStreamingLimits(baseline + unit + unit + unit + unit, baseline, unit, unit, unit, unit, 16, 16, 256));
            Coordinator.ChangeView(PlanetLocalFrame.Create(default), 1);
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, window, 0, 1, WorkerMeshBytes, unit,
                field, out var work));
            Work = work!;
        }

        internal VolumeStreamingCoordinator Coordinator { get; }
        internal VolumeStreamingWork Work { get; }

        public void Dispose()
        {
            Work.Dispose();
            Coordinator.Dispose();
            _fixture.Dispose();
        }
    }

    private sealed class MeetingSource(Action sampled) : IPlanetBrickSource
    {
        private readonly Source _source = new();
        public PlanetDescriptor Descriptor => _source.Descriptor;

        public long SampleDensity(LatticeCoordinate coordinate)
        {
            sampled();
            return _source.SampleDensity(coordinate);
        }

        public ushort SampleMaterial(LatticeCoordinate cell) => _source.SampleMaterial(cell);
    }
}

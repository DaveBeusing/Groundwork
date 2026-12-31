using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed partial class VolumeEditTests
{
    [TestMethod]
    public async Task SealedHeadCommitsCavityAtomicallyAndReloadPreservesOverlay()
    {
        using var run = new EditRun();
        await run.BuildInitial();
        using var before = run.Coordinator.TryRead();
        Assert.IsNotNull(before);
        var begin = await run.OpenTick();
        using var capture = run.Coordinator.TryReserveCheckpoint(begin.Tick);
        Assert.IsNotNull(capture);
        Assert.IsNull(run.Coordinator.TryReserveCheckpoint(begin.Tick));
        Assert.IsNull(capture.TryTake());
        VolumeCheckpointReservation? postCapture = null;
        var cut = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        var successor = cut with { Id = 2, Minimum = new(8, 0, 0), Maximum = new(10, 2, 2) };
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [successor, cut]));
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [cut, successor]));
        Assert.AreEqual(VolumeAdmission.Invalid, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [cut, cut]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Backpressure, run.Stage(successor, out _));
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(cut, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(await Task.Run(() => work.Execute()));
            Assert.AreEqual(1UL, ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Terrain.TerrainRevision);
            Assert.AreEqual(VolumeEditStatus.Building, run.Status(cut));
            await run.CommitUnchanged();
            using (var pre = capture.TryTake())
            {
                Assert.IsNotNull(pre);
                Assert.AreEqual(begin.Tick, pre.Value.Publication.Stamp.Tick);
                Assert.HasCount(8, Overlay(pre.Value.Terrain!));
            }
            await run.Commit(work, edit: true, beforeCommit: tick =>
                postCapture = run.Coordinator.TryReserveCheckpoint(tick));
        }

        Assert.AreEqual(VolumeEditStatus.Committed, run.Status(cut));
        Assert.AreEqual(VolumeEditStatus.Stale, run.Status(successor));
        Assert.IsTrue(run.Coordinator.Statistics.MovementHeld);
        using var after = run.Coordinator.TryRead();
        Assert.IsNotNull(after);
        var hits = new VolumeRayHit[8];
        Assert.AreEqual(0, before.Raycast(new(0, 0, -5), new(0, 0, 5), hits).Count);
        Assert.AreEqual(2, after.Raycast(new(0, 0, -5), new(0, 0, 5), hits).Count);
        Assert.AreEqual(cut, ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).CommittedEdit);
        var bytes = Overlay(after);
        await run.Begin(); // The finalized cut remains retained after a later tick opens.
        using var post = postCapture;
        Assert.IsNotNull(post);
        using (var retained = post.TryTake())
        {
            Assert.IsNotNull(retained);
            var committed = retained.Value.Publication;
            Assert.AreEqual(begin.Tick + 1, committed.Stamp.Tick);
            Assert.AreEqual(BarrierKind.CommitResults, committed.Stamp.Kind);
            Assert.AreEqual(cut, ((VolumeWorldRoot)committed.Root).CommittedEdit);
            CollectionAssert.AreEqual(bytes, Overlay(retained.Value.Terrain!));
        }
        using (var restart = new EditRun(restored: bytes))
        {
            await restart.BuildInitial();
            using var restored = restart.Coordinator.TryRead();
            Assert.IsNotNull(restored);
            Assert.AreEqual(22UL, restart.World.Publication.Committed.Read().Stamp.Tick);
            var root = (VolumeWorldRoot)restart.World.Publication.Committed.Read().Root;
            Assert.AreEqual(new PlanetWalkState(new(0, 0, 12), new(1, 0, 0), new(0, 0, -2)), root.Player);
            Assert.AreEqual(2UL, restored.Info.TerrainRevision);
            Assert.AreEqual(restart.Source.Descriptor, restored.EditLineage);
            CollectionAssert.AreEqual(bytes, Overlay(restored));
            Assert.AreEqual(2, restored.Raycast(new(0, 0, -5), new(0, 0, 5), hits).Count);
        }
        before.Dispose();

        await run.CommitUnchanged();
        run.Hold();
        await run.StreamAt(new PlanetVector(192, 0, 0), 2);
        run.Hold();
        await run.StreamAt(default, 2);
        using var reloaded = run.Coordinator.TryRead();
        Assert.IsNotNull(reloaded);
        CollectionAssert.AreEqual(bytes, Overlay(reloaded));
        Assert.AreEqual(2, reloaded.Raycast(new(0, 0, -5), new(0, 0, 5), hits).Count);
        after.Dispose();
        reloaded.Dispose();

        begin = await run.OpenTick();
        var fill = Brush(begin.Tick, 1, 2, VolumeBrushOperation.Add);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [fill]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(fill, out work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute());
            await run.Commit(work, edit: true);
        }
        using var filled = run.Coordinator.TryRead();
        Assert.IsNotNull(filled);
        Assert.AreEqual(0, filled.Raycast(new(0, 0, -5), new(0, 0, 5), hits).Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RejectedEditKeepsOldGenerationAndReturnsReservation(bool cancel)
    {
        using var run = new EditRun(cancel ? 256 : 1);
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var intent = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        var far = intent with { Minimum = new(1000, 0, 0), Maximum = new(1002, 2, 2) };
        Assert.AreEqual(VolumeAdmission.Invalid, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [far]));
        Assert.AreEqual(VolumeAdmission.Stale, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent with { ExpectedRevision = 2 }]));
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(intent, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            if (cancel)
            {
                Assert.IsTrue(work.Execute());
                Assert.IsTrue(run.Coordinator.RejectEdit(intent.Tick, intent.Id));
            }
            else
                Assert.IsFalse(work.Execute());
        }
        Assert.AreEqual(VolumeEditStatus.Rejected, run.Status(intent));
        Assert.AreEqual(1, run.Coordinator.Statistics.Generations);
        using var after = run.Coordinator.TryRead();
        Assert.IsNotNull(after);
        Assert.AreEqual(1UL, after.Info.TerrainRevision);
        Assert.HasCount(8, Overlay(after));
    }

    [TestMethod]
    public void DependencyBoundsCoverEightBricksAndRejectOverflowingInputs()
    {
        var brush = Brush(1, 1, 1, VolumeBrushOperation.Add);
        Assert.IsTrue(VolumeStreamingCoordinator.TryGetEditDependencies(brush, out var footprint));
        Assert.AreEqual(new LatticeBrick(-1, -1, -1), footprint.Minimum);
        Assert.AreEqual(new LatticeBrick(0, 0, 0), footprint.Maximum);
        foreach (var coordinate in new[] { long.MinValue, long.MaxValue, -PlanetDensityField.MaximumCoordinate, PlanetDensityField.MaximumCoordinate })
            Assert.IsFalse(VolumeStreamingCoordinator.TryGetEditDependencies(
                brush with { Minimum = new(coordinate, 0, 0), Maximum = new(coordinate, 0, 0) }, out _));
        Assert.IsFalse(VolumeStreamingCoordinator.TryGetEditDependencies(brush with { Maximum = new(64, 1, 1) }, out _));
    }

    [TestMethod]
    public async Task ReorderedInputsAndConcurrentAttemptsProduceIdenticalBytesAndMeshes()
    {
        var first = await Replay(reverse: false);
        var second = await Replay(reverse: true);
        CollectionAssert.AreEqual(first.Bytes, second.Bytes);
        CollectionAssert.AreEqual(first.Triangles, second.Triangles);
        Assert.AreEqual(first.Plan, second.Plan);

        static async Task<(byte[] Bytes, VolumeTriangle[] Triangles, string Plan)> Replay(bool reverse)
        {
            using var run = new EditRun();
            await run.BuildInitial();
            var begin = await run.OpenTick();
            var first = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
            var second = first with { Id = 2, Operation = VolumeBrushOperation.Add, Material = 11 };
            Assert.AreEqual(VolumeAdmission.Accepted,
                run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, reverse ? [second, first] : [first, second]));
            run.Hold();
            var later = Task.Run(() => run.Stage(second, out _));
            Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(first, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute());
                Assert.AreEqual(VolumeAdmission.Backpressure, await later);
                await run.Commit(work, edit: true);
            }
            using var committed = run.Coordinator.TryRead();
            Assert.IsNotNull(committed);
            return (Overlay(committed), committed.Meshes.ToArray().SelectMany(mesh => mesh.Triangles.ToArray()).ToArray(),
                committed.Info.PlanIdentity);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OversizedTickCannotBeResealedWithAPartialSet(bool mixedTickFirst)
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var intent = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        var oversized = Enumerable.Range(1, VolumeStreamingCoordinator.MaximumEditsPerTick + 1)
            .Select(id => intent with { Id = (ulong)id }).ToArray();
        oversized[^1] = oversized[^1] with { Tick = begin.Tick + 1 };
        if (mixedTickFirst)
            Array.Reverse(oversized);
        Assert.AreEqual(VolumeAdmission.Invalid, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, oversized));
        Assert.AreEqual(VolumeAdmission.Stale, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
        Assert.IsFalse(run.Coordinator.TryReadEdit(intent.Tick, intent.Id, out _, out _));
    }

    [TestMethod]
    public async Task StopBeforeCoreFinalizationPreservesTheOldOverlayAndRejectsTheReceipt()
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var intent = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(intent, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute());
            using var retained = run.Coordinator.TryRead();
            Assert.IsNotNull(retained);
            var old = run.World.Publication.Committed.Read().Root;
            await run.CommitUnchanged();
            var next = await run.Begin();
            var candidates = await CoreRuntimeFixture.SealAsync(run.World, next.Tick, BarrierKind.CommitResults);
            var prepared = run.Coordinator.TryPreparePublication(work.Generation, candidates, []);
            Assert.IsNotNull(prepared);
            run.Coordinator.Stop();
            Assert.AreEqual(BarrierStatus.Unchanged, run.World.Publication.Finalization.TryFinalize(prepared).Status);
            Assert.AreSame(old, run.World.Publication.Committed.Read().Root);
            Assert.AreEqual(VolumeEditStatus.Rejected, run.Status(intent));
            Assert.HasCount(8, Overlay(retained));
            var found = false;
            while (run.Coordinator.TryReadEvent(out var record))
                found |= record.Edit == intent && record.EditStatus == VolumeEditStatus.Rejected;
            Assert.IsTrue(found);
        }
    }

    [TestMethod]
    public async Task PrivateRendererLeaseCannotExportAnUncommittedOverlay()
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var intent = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
        var view = run.Coordinator.ChangeView(run.Coordinator.View.Frame, 2);
        var renderer = run.Coordinator.TryBindRenderer(2);
        Assert.IsNotNull(renderer);
        Assert.IsTrue(run.Coordinator.ConfirmMask(view, renderer, 2));
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(intent, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute());
            using var staging = run.Coordinator.TryAcquirePreparedGeometry(renderer, work.Generation, out _, out _);
            Assert.IsNotNull(staging);
            var bytes = new byte[16_392];
            Assert.IsFalse(staging.TryWriteEditOverlay(bytes, out var written));
            Assert.AreEqual(0, written);
            Assert.IsNull(staging.EditLineage);
            Assert.IsTrue(run.Coordinator.RejectEdit(intent.Tick, intent.Id));
            Assert.IsFalse(staging.TryWriteEditOverlay(bytes, out _));
            staging.Dispose();
            Assert.AreEqual(VolumeEditStatus.Rejected, run.Status(intent));
            using var committed = run.Coordinator.TryRead();
            Assert.IsNotNull(committed);
            Assert.AreEqual(run.Source.Descriptor, committed.EditLineage);
            Assert.HasCount(8, Overlay(committed));
        }
    }

    [TestMethod]
    public async Task LateReadinessWaitsForTheNextCutAndInvalidPreparationHasNoTerminalReceipt()
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var cut = await CoreRuntimeFixture.SealAsync(run.World, begin.Tick, BarrierKind.CommitResults);
        var intent = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(intent, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute());
            Assert.IsNull(run.Coordinator.TryPreparePublication(work.Generation, cut, []));
            run.FinishUnchanged(cut);
            var next = await run.Begin();
            cut = await CoreRuntimeFixture.SealAsync(run.World, next.Tick, BarrierKind.CommitResults);
            Assert.IsNull(run.Coordinator.TryPreparePublication(work.Generation, cut, default));
            Assert.AreEqual(VolumeEditStatus.Building, run.Status(intent));
            while (run.Coordinator.TryReadEvent(out var entry))
                Assert.IsNull(entry.EditStatus);
            var prepared = run.Coordinator.TryPreparePublication(work.Generation, cut, []);
            Assert.IsNotNull(prepared);
            var result = run.World.Publication.Finalization.TryFinalize(prepared);
            Assert.AreEqual(BarrierStatus.Committed, result.Status);
            Assert.AreEqual(VolumeEditStatus.Committed, run.Status(intent));
            Assert.IsTrue(run.Coordinator.TryReadEvent(out var receipt));
            Assert.AreEqual(VolumeEditStatus.Committed, receipt.EditStatus);
            Assert.AreEqual(result.Stamp, receipt.Stamp);
            Assert.IsFalse(run.Coordinator.TryReadEvent(out _));
        }
    }

    [TestMethod]
    public async Task RecoveryCommitsWhileCanceledOverlayWorkerStillOwnsItsReservation()
    {
        using var run = new EditRun();
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var intent = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(intent, out var edit));
        Assert.IsNotNull(edit);
        using (edit)
        {
            run.Source.BeforeDensity = () =>
            {
                entered.Set();
                Assert.IsTrue(resume.Wait(TimeSpan.FromSeconds(15)));
            };
            var worker = Task.Run(() => edit.Execute());
            try
            {
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(VolumeAdmission.Accepted, run.StageRecovery(out var recovery));
                Assert.IsNotNull(recovery);
                using (recovery)
                {
                    Assert.IsTrue(run.Coordinator.RejectEdit(intent.Tick, intent.Id));
                    Assert.AreEqual(VolumeEditStatus.Rejected, run.Status(intent));
                    Assert.IsTrue(recovery.Execute());
                    await run.Commit(recovery);
                    Assert.IsFalse(worker.IsCompleted);
                    Assert.AreEqual(2, run.Coordinator.Statistics.Generations);
                }
            }
            finally
            {
                resume.Set();
            }
            Assert.IsFalse(await worker);
        }
        Assert.AreEqual(1, run.Coordinator.Statistics.Generations);
        using var retained = run.Coordinator.TryRead();
        Assert.IsNotNull(retained);
        Assert.AreEqual(1UL, retained.Info.TerrainRevision);
        Assert.HasCount(8, Overlay(retained));
    }

    [TestMethod]
    public async Task RemovingSupportPreservesPoseUntilTheEditedViewOpens()
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var player = new PlanetWalkState(new(0, 0, 8), new(1, 0, 0), default);
        var initial = run.Coordinator.TryPlanMovement(player, 0, 0, out _);
        Assert.IsNotNull(initial);
        Assert.IsTrue(initial.Result.Grounded);
        var cut = await CoreRuntimeFixture.SealAsync(run.World, begin.Tick, BarrierKind.CommitResults);
        var movement = run.Coordinator.TryPrepareMovement(initial, cut, []);
        Assert.IsNotNull(movement);
        var poseCommit = run.World.Publication.Finalization.TryFinalize(movement);
        Assert.AreEqual(BarrierStatus.Committed, poseCommit.Status);
        CoreRuntimeFixture.PublishObserver(run.World, poseCommit.Stamp!.Value, (int)begin.Tick);

        begin = await run.OpenTick();
        var brush = new VolumeBrushIntent(begin.Tick, 1, 1, new(-3, -3, 6), new(3, 3, 9), VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [brush]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(brush, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute());
            await run.Commit(work, edit: true);
        }
        var retained = ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player;
        Assert.AreEqual(initial.Result.State, retained);
        Assert.IsNull(run.Coordinator.TryPlanMovement(retained!.Value, 0, 0, out _));
        await run.OpenTick();
        var falling = run.Coordinator.TryPlanMovement(retained.Value, 0, 0, out _);
        Assert.IsNotNull(falling);
        Assert.IsFalse(falling.Result.Grounded);
        Assert.IsLessThan(retained.Value.Position.Z, falling.Result.State.Position.Z);
    }

    [TestMethod]
    public async Task FullJournalStopsBeforeAnUnrecordedStaleReceipt()
    {
        using var run = new EditRun(journalRecords: 13);
        await run.BuildInitial();
        var begin = await run.OpenTick();
        var intent = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
        run.Hold();
        Assert.AreEqual(VolumeAdmission.Accepted, run.StageRecovery(out var recovery));
        Assert.IsNotNull(recovery);
        using (recovery)
        {
            Assert.IsTrue(recovery.Execute());
            await run.Commit(recovery);
        }
        Assert.AreEqual(VolumeAdmission.Closed, run.Stage(intent, out _));
        Assert.IsTrue(run.Coordinator.Statistics.Stopped);
        Assert.AreEqual(VolumeEditStatus.Rejected, run.Status(intent));
        Assert.AreEqual(VolumeEventKind.Stopped, run.Coordinator.TerminalEvidence!.Value.Kind);
    }

    [TestMethod]
    public async Task EditBatchCannotConsumeTheReservedCheckpointJournalEntry()
    {
        using var run = new EditRun(journalRecords: 13);
        await run.BuildInitial();
        var begin = await run.OpenTick();
        while (run.Coordinator.TryReadEvent(out _)) { }
        for (var i = 0; i < 10; i++)
            Assert.IsNull(run.Coordinator.TryReserveCheckpoint(begin.Tick + 1));
        using var reservation = run.Coordinator.TryReserveCheckpoint(begin.Tick);
        Assert.IsNotNull(reservation);
        var first = Brush(begin.Tick, 1, 1, VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Backpressure,
            run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [first, first with { Id = 2 }]));
        await run.CommitUnchanged();
        using var cut = reservation.TryTake();
        Assert.IsNotNull(cut);
        var events = new List<VolumeEventKind>();
        while (run.Coordinator.TryReadEvent(out var item))
            events.Add(item.Kind);
        Assert.DoesNotContain(VolumeEventKind.EditQueued, events);
        Assert.Contains(VolumeEventKind.CheckpointCaptured, events);
    }
    [TestMethod]
    public async Task DelayedBootstrapDenialRecordsTheActualFinalizedCut()
    {
        using var run = new EditRun();
        var begin = await run.Begin();
        using var reservation = run.Coordinator.TryReserveCheckpoint(begin.Tick);
        Assert.IsNotNull(reservation);
        await run.CommitUnchanged();
        var finalized = run.World.Publication.Committed.Read().Stamp;
        await run.Begin();
        Assert.IsNull(reservation.TryTake());
        Assert.AreEqual(0, run.Coordinator.Statistics.Readers);
        var events = new List<VolumeStreamingEvent>();
        while (run.Coordinator.TryReadEvent(out var item))
            events.Add(item);
        var denied = events.Single(item => item.Kind == VolumeEventKind.CheckpointDenied);
        Assert.AreEqual(finalized, denied.Stamp);
    }
    [TestMethod]
    [DataRow(PlanetGeologyField.GeneratorVersion)]
    [DataRow(PlanetGeologyField.ConnectedGeneratorVersion)]
    [DataRow(PlanetGeologyField.SeamGeneratorVersion)]
    public async Task NaturalOrePublishesWithInventoryAndCannotBeMinedAgainAfterRefill(uint version)
    {
        var landform = new PlanetLandformRecipe(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19);
        var recipe = new PlanetGeologyRecipe(landform, 12, 100, 19, 0, 7, 0, 8, 112, 65536, 0, 21, 22, 23, 24);
        var relief = new PlanetConnectedRecipe(recipe, 2, 512, 384, 256, 128);
        var seam = new PlanetSeamRecipe(relief, 5, 0, 12, 25);
        // The V4 case mines only the seam material, so ore stays zero in the same record.
        var seamed = version == PlanetGeologyField.SeamGeneratorVersion;
        var mined = seamed ? seam.Material : recipe.Ore;
        var descriptor = new PlanetDescriptor(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, version, 1, 2,
            seamed ? seam.ParameterSha256 : version == PlanetGeologyField.ConnectedGeneratorVersion
                ? relief.ParameterSha256 : recipe.ParameterSha256, 128);
        var field = seamed ? PlanetTerrainGenerator.CreateSeamed(descriptor, seam) :
            version == PlanetGeologyField.ConnectedGeneratorVersion
                ? PlanetTerrainGenerator.CreateConnected(descriptor, relief) : new PlanetGeologyField(descriptor, recipe);
        var deposit = Enumerable.Range(45, 8).SelectMany(y => Enumerable.Range(18, 8)
            .Select(z => new LatticeCoordinate(63, y, z)))
            .First(cell => field.SampleMaterial(cell) == mined && Enumerable.Range(-1, 4).All(x =>
                Enumerable.Range(-1, 4).All(y => Enumerable.Range(-1, 4).All(z =>
                    field.SampleDensity(new(cell.X + x, cell.Y + y, cell.Z + z)) < 0))));
        await MineOnce(field, deposit, mined, seamed);
    }

    [TestMethod]
    [DataRow(PlanetDepositTests.Ore)]
    [DataRow(PlanetDepositTests.Coal)]
    public async Task DepositsOfALandscapeAreMinedOnceToo(int mined)
    {
        var field = PlanetDepositTests.Field(42);
        var place = PlanetDepositTests.Sample(field, 200).First(deposit => deposit.Material == mined && deposit.DepthCells > 6);
        var middle = PlanetDepositTests.Middle(place);
        var deposit = Enumerable.Range(-4, 9).SelectMany(x => Enumerable.Range(-4, 9).SelectMany(y => Enumerable.Range(-4, 9)
            .Select(z => new LatticeCoordinate(middle.X + x, middle.Y + y, middle.Z + z))))
            .First(cell => field.SampleMaterial(cell) == mined && Enumerable.Range(-1, 4).All(x =>
                Enumerable.Range(-1, 4).All(y => Enumerable.Range(-1, 4).All(z =>
                    field.SampleDensity(new LatticeCoordinate(cell.X + x, cell.Y + y, cell.Z + z)) < 0))));
        await MineOnce(field, deposit, (ushort)mined, mined == PlanetDepositTests.Coal);
    }

    private static async Task MineOnce(IPlanetBrickSource field, LatticeCoordinate deposit, ushort mined, bool seamed)
    {
        var descriptor = field.Descriptor;
        var geology = field as PlanetGeologyField;
        var density = field as PlanetDensityField;
        PlanetVector? center = density is null ? null : new(deposit.X, deposit.Y, deposit.Z);
        var upper = new LatticeCoordinate(deposit.X + 1, deposit.Y + 1, deposit.Z + 1);
        using var run = new EditRun(geology: geology, density: density, center: center);
        await run.BuildInitial();
        using var original = run.Coordinator.TryRead();
        Assert.IsNotNull(original);

        await Edit(run, 1, VolumeBrushOperation.Remove, deposit, OrdinaryInventoryBatch.None, expectedDeposits: 0);
        await Edit(run, 2, VolumeBrushOperation.Remove, upper, OrdinaryInventoryBatch.Read, expectedDeposits: 0);
        await Edit(run, 2, VolumeBrushOperation.Remove, upper, OrdinaryInventoryBatch.Write, expectedDeposits: 0);
        await Edit(run, 2, VolumeBrushOperation.Remove, upper, OrdinaryInventoryBatch.Destroy, expectedDeposits: 0);
        await Edit(run, 2, VolumeBrushOperation.Remove, upper, OrdinaryInventoryBatch.DestroyPartitionPeer, expectedDeposits: 0);
        await Edit(run, 2, VolumeBrushOperation.Remove, upper, OrdinaryInventoryBatch.Disjoint, expectedDeposits: 1);
        await Edit(run, 3, VolumeBrushOperation.Add, upper, OrdinaryInventoryBatch.None, expectedDeposits: 1);
        using var filled = run.Coordinator.TryRead();
        Assert.IsNotNull(filled);
        using var restored = new EditRun(restored: Overlay(filled), geology: geology, density: density, center: center, restoredRevision: 4, restoredOreCount: 1);
        await restored.BuildInitial();
        await Edit(restored, 4, VolumeBrushOperation.Remove, upper, OrdinaryInventoryBatch.None, expectedDeposits: 1);

        Assert.IsTrue(original.TryReadDensity(new(descriptor.WorldId, descriptor.PlanetId, deposit), out var oldDensity));
        Assert.IsLessThan(0L, oldDensity);

        async Task Edit(EditRun run, ulong revision, VolumeBrushOperation operation, LatticeCoordinate max,
            OrdinaryInventoryBatch ordinary, int expectedDeposits)
        {
            var conflict = ordinary is OrdinaryInventoryBatch.Read or OrdinaryInventoryBatch.Write or OrdinaryInventoryBatch.Destroy or OrdinaryInventoryBatch.DestroyPartitionPeer;
            var begin = await run.OpenTick();
            var intent = new VolumeBrushIntent(begin.Tick, 1, revision, deposit, max, operation,
                operation == VolumeBrushOperation.Add ? mined : (ushort)0);
            var next = intent with { Id = 2 };
            var before = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
            Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, descriptor, [next, intent]));
            run.Hold();
            Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(intent, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute());
                Assert.AreSame(before, run.World.Publication.Committed.Read().Root);
                if (ordinary == OrdinaryInventoryBatch.None)
                    await run.Commit(work, edit: true);
                else
                {
                    await run.CommitUnchanged();
                    var attempt = await run.Begin();
                    using var job = CompleteOrdinaryBatch(run.World.Publication, attempt, ((OreInventory)before.State).OreInventoryTarget,
                        ordinary, out var batch);
                    var candidates = await CoreRuntimeFixture.SealAsync(run.World, attempt.Tick, BarrierKind.CommitResults);
                    var structural = ordinary is OrdinaryInventoryBatch.Destroy or OrdinaryInventoryBatch.DestroyPartitionPeer;
                    var disposition = new BatchDisposition(batch,
                        structural ? BatchDispositionKind.Defer : BatchDispositionKind.Commit, BatchRejection.None);
                    var previousInventory = (OreInventory)before.State;
                    var composed = ordinary == OrdinaryInventoryBatch.Write
                        ? previousInventory with { OreInventoryRevision = previousInventory.OreInventoryRevision + 1 }
                        : previousInventory;
                    var prepared = run.Coordinator.TryPreparePublication(work.Generation, candidates, [disposition], composed);
                    if (conflict)
                    {
                        Assert.IsNull(prepared);
                        Assert.AreEqual(VolumeEditStatus.Rejected, run.Status(intent));
                        VolumeOreInventoryConflict? recorded = null;
                        while (run.Coordinator.TryReadEvent(out var evidence))
                            if (evidence.Edit == intent && evidence.EditStatus == VolumeEditStatus.Rejected)
                                recorded = evidence.OreInventoryConflict;
                        Assert.IsNotNull(recorded);
                        Assert.AreEqual(batch, recorded.Value.Batch);
                        if (ordinary == OrdinaryInventoryBatch.DestroyPartitionPeer)
                            Assert.AreEqual(new PartitionId(1), recorded.Value.Scope?.Scope.Partition?.Partition);
                        Assert.AreEqual(((OreInventory)before.State).OreInventoryTarget, recorded.Value.Inventory);
                        run.FinalizeOrdinary(candidates, disposition);
                        Assert.IsTrue(run.Coordinator.RejectEdit(begin.Tick, next.Id));
                        if (structural)
                            await run.DrainDeferred(batch);
                        Assert.AreEqual(JobCommitStatus.Committed, job.Observe().Commit);
                        await run.StreamAt(run.Center, revision);
                    }
                    else
                    {
                        Assert.IsNotNull(prepared);
                        run.FinalizeTerrain(prepared, work.Generation);
                        Assert.AreEqual(JobCommitStatus.Committed, job.Observe().Commit);
                    }
                }
                if (!conflict)
                    Assert.AreEqual(VolumeEditStatus.Stale, run.Status(next));
            }
            var after = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
            Assert.AreEqual(expectedDeposits, ((OreInventory)after.State).Count);
            Assert.AreEqual(conflict ? revision : revision + 1, after.Terrain.TerrainRevision);
            var expected = !conflict && revision == 2 ? 1 : 0;
            Assert.AreEqual(seamed ? 0 : expected, after.CommittedOreDepletion?.Deposits ?? 0);
            Assert.AreEqual(seamed ? expected : 0, after.CommittedOreDepletion?.SeamDeposits ?? 0);
        }
    }

    [TestMethod]
    public async Task GroundAndInventoryChangeTogetherOrNotAtAll()
    {
        using var run = new EditRun(ground: 0);
        await run.BuildInitial();

        // Ground ends below z = 8, so the brush covers nine solid and 18 empty points.
        Assert.AreEqual(9, await Edit(VolumeBrushOperation.Remove, 9, committed: true));
        Assert.AreEqual(9, await Edit(VolumeBrushOperation.Remove, 9, committed: true), "An empty place yielded ground again.");
        Assert.AreEqual(9, await Edit(VolumeBrushOperation.Add, 9, committed: false), "Filling 27 points must cost 27.");
        Assert.AreEqual(0, await Edit(VolumeBrushOperation.Add, 7, committed: true), "Refilling must cost what digging gave.");

        async Task<int> Edit(VolumeBrushOperation operation, long top, bool committed)
        {
            var before = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
            var begin = await run.OpenTick();
            var intent = Brush(begin.Tick, 1, before.Terrain.TerrainRevision, operation) with
                { Minimum = new(-1, -1, 7), Maximum = new(1, 1, top) };
            Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Source.Descriptor, [intent]));
            run.Hold();
            Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(intent, out var work));
            using (work)
            {
                Assert.IsTrue(work!.Execute());
                if (committed)
                    await run.Commit(work, edit: true);
                else
                {
                    await run.CommitUnchanged();
                    var attempt = await run.Begin();
                    var cut = await CoreRuntimeFixture.SealAsync(run.World, attempt.Tick, BarrierKind.CommitResults);
                    Assert.IsNull(run.Coordinator.TryPreparePublication(work.Generation, cut, []));
                    Assert.AreEqual(VolumeEditStatus.Rejected, run.Status(intent));
                    run.FinishUnchanged(cut);
                    Assert.AreSame(before, run.World.Publication.Committed.Read().Root);
                    await run.StreamAt(run.Center, before.Terrain.TerrainRevision);
                }
            }
            var after = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
            Assert.IsNull(after.CommittedOreDepletion);
            return ((OreInventory)after.State).Ground!.Value;
        }
    }

    private enum OrdinaryInventoryBatch { None, Read, Write, Destroy, DestroyPartitionPeer, Disjoint }

    private static IJobHandle CompleteOrdinaryBatch(WorldPublicationPorts ports, BarrierStamp stamp,
        ComponentTarget inventory, OrdinaryInventoryBatch kind, out BatchId batch)
    {
        var structural = kind is OrdinaryInventoryBatch.Destroy or OrdinaryInventoryBatch.DestroyPartitionPeer;
        var target = inventory with { Component = structural ? default : kind == OrdinaryInventoryBatch.Write ? inventory.Component : new(8) };
        if (kind == OrdinaryInventoryBatch.DestroyPartitionPeer)
            target = target with { Entity = target.Entity with { Slot = 2 } };
        var scope = new ResourceScope(ScopeKind.Entity, null, target.Entity);
        var read = new ResourceKey(stamp.World, target.Component, scope);
        var reads = kind == OrdinaryInventoryBatch.Read
            ? System.Collections.Immutable.ImmutableArray.Create(read, read with { Component = inventory.Component })
            : [read];
        var opened = ports.Phases.TryOpen(stamp, TickPhase.Base);
        Assert.IsNotNull(opened.Phase);
        var phase = opened.Phase;
        var source = new SourceKey(stamp.World, stamp.Tick, phase.Phase, 1, 0, stamp.Tick);
        var submission = new JobSubmission(source, new(1), JobInputKind.Borrowed, JobResultKind.Commands,
            [], reads, [read], [], [], new JobResultBudget(1, 1, 1, 0, 0));
        var id = new JobId(stamp.World, stamp.Tick);
        var admitted = ports.Execution.TryAdmit(id, submission, phase);
        Assert.AreEqual(JobAdmissionStatus.Accepted, admitted.Status);
        Assert.IsNotNull(admitted.Handle);
        var dispatch = ports.Execution.TryAuthorizeDispatch(id, phase);
        Assert.IsNotNull(dispatch.Permit);
        var permit = dispatch.Permit;
        var capture = ports.Capture.TryAcquire(permit);
        Assert.IsNotNull(capture.Lease);
        TargetVersion version;
        using (capture.Lease)
            version = ports.VersionIssuer.Issue(new TargetVersionStamp(permit, target, true, 1));
        batch = new BatchId(source, 1);
        var command = new JobCommand(1, 1, structural ? JobCommandKind.DestroyEntity : JobCommandKind.ReplaceComponent,
            new CommandEntity(CommandEntityKind.Existing, target.Entity, null), target.Component, null, version,
            structural ? [] : [0]);
        Assert.AreEqual(ExecutionSettlementStatus.Settled, ports.Execution.TrySettle(
            new JobExecutionCompletion(permit, JobExecutionStatus.Succeeded, [new CompletedBatch(batch, [command])], [])));
        ports.Phases.Close(phase);
        return admitted.Handle;
    }

    private sealed record OreInventory(WorldId World, ulong OreInventoryRevision, int Count) : IVolumeOreInventoryState
    {
        public ComponentTarget OreInventoryTarget => new(new(World, 1, 1), new(7));

        public bool TryGetEntityPartition(EntityId entity, out PartitionScope? partition)
        {
            partition = new PartitionScope(new(1), 1);
            return entity.World == World && entity.Slot is 1 or 2;
        }

        // Ground taken by removals and spent by additions. Null leaves edits without a deposit alone.
        public int? Ground { get; init; }

        public bool TracksSolidPoints => Ground is not null;

        public IWorldStateRoot? StageOreDepletion(in VolumeOreDepletion depletion) => Ground < depletion.SolidPointChange ? null :
            this with
            {
                OreInventoryRevision = OreInventoryRevision + 1,
                Count = Count + depletion.Deposits + depletion.SeamDeposits,
                Ground = Ground - depletion.SolidPointChange
            };
    }

    private static VolumeBrushIntent Brush(ulong tick, ulong id, ulong revision, VolumeBrushOperation operation) =>
        new(tick, id, revision, new(-1, -1, -1), new(1, 1, 1), operation,
            operation == VolumeBrushOperation.Add ? (ushort)7 : (ushort)0);

    private static byte[] Overlay(VolumeStreamingLease lease)
    {
        var buffer = new byte[lease.EditOverlayBytes];
        Assert.IsTrue(lease.TryWriteEditOverlay(buffer, out var written));
        return buffer[..written];
    }

    private sealed class EditRun : IDisposable
    {
        private readonly long _meshBytes;
        private readonly IPlanetBrickSource _baseline;
        private readonly OreInventory? _initialInventory;
        internal PlanetVector Center { get; }
        private readonly CoreRuntimeFixture _fixture = new();
        private readonly VolumeResources _resources;
        private ulong _tick;
        private ulong _frame;
        private ulong _generation;
        private bool _open;
        internal SourceField Source { get; } = new();
        internal WorldSafetyPorts World { get; }
        internal VolumeStreamingCoordinator Coordinator { get; }
        internal VolumeStreamingSelection Selection { get; }

        private readonly ulong _initialRevision;
        internal EditRun(int limit = 256, int journalRecords = 256, byte[]? restored = null, PlanetGeologyField? geology = null,
            ulong restoredRevision = 2, int restoredOreCount = 0, VolumeStreamingLimits? qualificationLimits = null,
            PlanetDensityField? density = null, int? ground = null, PlanetVector? center = null)
        {
            _tick = restored is null ? 0UL : 21UL;
            World = _fixture.OpenWorld(completedTick: _tick);
            _baseline = (IPlanetBrickSource?)geology ?? density ?? (IPlanetBrickSource)Source;
            Center = center ?? (geology is not null ? new(64, 33, 26) : density is not null ? new(128, 0, 0) : default);
            _meshBytes = geology is null && center is null ? 8_000_000 : 32_000_000;
            _initialInventory = geology is null && center is null && ground is null ? null :
                new(World.Publication.Committed.Read().Root.World, 1, restoredOreCount) { Ground = ground };
            Selection = Select(Center);
            _resources = qualificationLimits?.Envelope(VolumeWorkClass.FirstEdit) ??
                new(VolumeStreamingCoordinator.RequiredCpuBytes(Selection, _meshBytes) + limit * 64L + 4096,
                0, 0, 0, 1, 1, 1, 64, 1);
            var baseline = _resources.Retained + _resources.Retained + _resources.Retained;
            baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 8 };
            var limits = qualificationLimits ?? new VolumeStreamingLimits(baseline + _resources + _resources + _resources + _resources,
                baseline, _resources, _resources, _resources, _resources, 12, 8, journalRecords);
            _initialRevision = restored is null ? 1UL : restoredRevision;
            Coordinator = restored is null ? new(World, _baseline, limits, limit) :
                new(World, _baseline, limits, limit, _baseline.Descriptor, _initialRevision, restored,
                    geology is not null ? static material => material is >= 21 and <= 25 :
                        density is not null ? static material => material is 7 or 19 or PlanetDepositTests.Ore or PlanetDepositTests.Coal : static material => material == 7,
                    geology is null && density is null ? new(new(0, 0, 12), new(1, 0, 0), new(0, 0, -2)) : null);
        }

        private VolumeStreamingSelection Select(PlanetVector center, VolumeEditDependencies? edit = null) =>
            _baseline is PlanetGeologyField
                ? VolumeStreamingSelection.SelectCave(_baseline.Descriptor, center, new(-1, 0, 0),
                    new(center, center, 0.5), default, edit)
                : VolumeStreamingSelection.Select(_baseline.Descriptor, center, new(-1, 0, 0));

        internal Task BuildInitial()
        {
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
            return StreamAt(Center, 0);
        }

        internal async Task StreamAt(PlanetVector center, ulong revision)
        {
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, Select(center),
                revision, revision == 0 ? _initialRevision : revision, _meshBytes, _resources, _baseline, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute());
                await Commit(work);
            }
        }

        internal VolumeAdmission StageRecovery(out VolumeStreamingWork? work, ulong revision = 1) =>
            Coordinator.TryStage(VolumeWorkClass.Recovery, Selection, revision, revision, _meshBytes, _resources, _baseline, out work);

        internal VolumeAdmission StagePrivateRecovery(out VolumeStreamingWork? work) =>
            Coordinator.TryStagePrivate(VolumeWorkClass.Recovery, Selection, 1, 1, _meshBytes, _resources, _baseline, out work);

        internal VolumeAdmission StageAheadRecovery(out VolumeStreamingWork? work, ulong revision) =>
            Coordinator.TryStagePrivateAhead(VolumeWorkClass.Recovery, Selection, revision,
                revision == 0 ? _initialRevision : revision, _meshBytes, _resources, _baseline, out work);

        internal void FinishUnchanged(CandidateSet cut)
        {
            var unchanged = CoreRuntimeFixture.Prepare(World, cut, []);
            var outcome = World.Publication.Finalization.TryFinalize(unchanged);
            Assert.AreEqual(BarrierStatus.Unchanged, outcome.Status);
            CoreRuntimeFixture.PublishObserver(World, outcome.Stamp!.Value, (int)_tick);
            _open = false;
        }

        internal VolumeAdmission Stage(VolumeBrushIntent intent, out VolumeStreamingWork? work, VolumeResources? resources = null)
        {
            var selection = Selection;
            if (_baseline is PlanetGeologyField && VolumeStreamingCoordinator.TryGetEditDependencies(intent, out var footprint))
                selection = Select(Center, footprint);
            return Coordinator.TryStageEdit(intent.Tick, intent.Id, selection, _meshBytes, resources ?? _resources, out work);
        }

        internal VolumeStreamingWork HoldSpeculativeCredits(VolumeResources resources)
        {
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStagePrivateAhead(VolumeWorkClass.Speculative,
                Selection, 1, 1, _meshBytes, resources, _baseline, out var work));
            Assert.IsNotNull(work);
            return work;
        }

        internal void Hold()
        {
            Coordinator.ChangeView(Coordinator.View.Frame, Coordinator.View.RendererEpoch);
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
        }

        internal async Task<BarrierStamp> OpenTick()
        {
            using var registration = Coordinator.TryRegisterFrame(_generation, Coordinator.View, ++_frame);
            Assert.IsNotNull(registration);
            Assert.IsTrue(Coordinator.AcknowledgeFrame(registration));
            var begin = await Begin();
            Assert.IsTrue(Coordinator.BeginTick(begin));
            return begin;
        }

        internal async Task<BarrierStamp> Begin()
        {
            var stamp = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++_tick, BarrierKind.BeginTick);
            _open = true;
            return stamp;
        }

        internal async Task Commit(VolumeStreamingWork work, bool edit = false, Action<ulong>? beforeCommit = null)
        {
            if (edit && _open)
                await CommitUnchanged();
            if (!_open)
                await Begin();
            beforeCommit?.Invoke(_tick);
            var candidates = await CoreRuntimeFixture.SealAsync(World, _tick, BarrierKind.CommitResults);
            var prepared = Coordinator.TryPreparePublication(work.Generation, candidates, [], _generation == 0 ? _initialInventory : null);
            Assert.IsNotNull(prepared);
            FinalizeTerrain(prepared, work.Generation);
        }

        internal void FinalizeTerrain(PreparedBarrierPublication prepared, ulong generation)
        {
            var outcome = World.Publication.Finalization.TryFinalize(prepared);
            Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
            CoreRuntimeFixture.PublishObserver(World, outcome.Stamp!.Value, (int)_tick);
            _generation = generation;
            _open = false;
        }

        internal void FinalizeOrdinary(CandidateSet candidates, BatchDisposition disposition)
        {
            var prepared = CoreRuntimeFixture.Prepare(World, candidates, [disposition]);
            var outcome = World.Publication.Finalization.TryFinalize(prepared);
            Assert.IsTrue(outcome.Stamp.HasValue);
            _open = candidates.Request.Kind == BarrierKind.BeginTick;
            if (!_open)
                CoreRuntimeFixture.PublishObserver(World, outcome.Stamp.Value, (int)_tick);
        }

        internal async Task DrainDeferred(BatchId batch)
        {
            var candidates = await CoreRuntimeFixture.SealAsync(World, ++_tick, BarrierKind.BeginTick);
            Assert.AreEqual(batch, candidates.Batches.Single().Batch);
            FinalizeOrdinary(candidates, new BatchDisposition(batch, BatchDispositionKind.Commit, BatchRejection.None));
            await CommitUnchanged();
        }

        internal async Task CommitUnchanged()
        {
            var stamp = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, _tick, BarrierKind.CommitResults);
            CoreRuntimeFixture.PublishObserver(World, stamp, (int)_tick);
            _open = false;
        }

        internal VolumeEditStatus Status(VolumeBrushIntent intent)
        {
            Assert.IsTrue(Coordinator.TryReadEdit(intent.Tick, intent.Id, out var status, out var stamp));
            Assert.AreEqual(status == VolumeEditStatus.Committed, stamp.HasValue);
            return status;
        }

        public void Dispose()
        {
            Coordinator.Stop();
            _fixture.Dispose();
        }
    }

    private sealed class SourceField : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor { get; } = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
        internal Action? BeforeDensity;
        public long SampleDensity(LatticeCoordinate p)
        {
            Interlocked.Exchange(ref BeforeDensity, null)?.Invoke();
            return (p.Z - 8) * PlanetDensityField.UnitsPerCell;
        }
        public ushort SampleMaterial(LatticeCoordinate p) => 3;
    }
}

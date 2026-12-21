using System.Diagnostics;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// One existing host/Fleet/coordinator/Core authority per arm; no production simulation policy.
internal sealed partial class FleetHost
{
    private LifecycleCaseReport? _lifecycleCapture;

    internal void InitializeLifecycle(LifecycleCaseReport report, CancellationToken token)
    {
        Check(_lifecycleCapture is null && valuePublication, "One initialized participant-value lifecycle capture");
        _lifecycleCapture = report;
        report.ActualWorld = World.Publication.Committed.Read().Stamp.World;
        Check(report.ActualWorld.Value != 0, "Lifecycle retains the actual nonzero allocated world identity");
        report.PublicationProfile = PublicationProfile; report.CorePublicationBackingBytes = PublicationBackingBytes;
        for (int i = 0; i < LifecycleQualification.BootstrapSteps; i++)
        {
            token.ThrowIfCancellationRequested();
            ApplyLifecycle(new(i - LifecycleQualification.BootstrapSteps, LifecycleInputKind.Step, default), report, token, bootstrap: true);
        }
        Check(Fleet.Statistics.Bodies == LooseBodyFleet.Capacity && Fleet.Statistics.Active == 128 && Fleet.Statistics.Sleeping == 1024,
            "Lifecycle starts after two retained steps establish the actual full workload");
    }

    internal void ApplyLifecycle(LifecycleInput input, LifecycleCaseReport report, CancellationToken token, bool bootstrap = false)
    {
        Check(ReferenceEquals(report, _lifecycleCapture) && report.UsedRows < report.Rows.Length, "Bounded lifecycle row ownership");
        int index = report.UsedRows++;
        ref var row = ref report.Rows[index]; row.Input = input; row.Bootstrap = bootstrap;
        var before = World.Publication.Committed.Read(); var publication = Fleet.Publication;
        row.WorldBefore = before.Stamp; row.FleetStampBefore = publication.Stamp; row.FleetSequenceBefore = publication.Sequence;
        row.TerrainBefore = ((VolumeWorldRoot)before.Root).Terrain; row.ViewBefore = Terrain.View;
        row.CollisionBefore = ((VolumeWorldRoot)before.Root).Generation.CollisionIdentity;
        row.MovementHeldBefore = Terrain.Statistics.MovementHeld;
        row.CurrentFrameBefore = frame is not null && Terrain.IsCurrentFrame(frame);
        Exception? actionFailure = null;
        long allocated = GC.GetAllocatedBytesForCurrentThread(); row.QpcBefore = Stopwatch.GetTimestamp();
        try { ExecuteLifecycle(input, report, ref row, bootstrap, token); }
        catch (Exception failure) { actionFailure = failure; }
        finally
        {
            row.QpcAfter = Stopwatch.GetTimestamp();
            row.RawCommandCallingThreadBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            row.FullCommandNanoseconds = Stopwatch.GetElapsedTime(row.QpcBefore, row.QpcAfter).TotalNanoseconds;
            row.RawCounterComplete = true;
        }
        // Observation is outside every original/full command counter. Retain the actual final partial state on failure.
        try
        {
            var after = World.Publication.Committed.Read(); var adopted = Fleet.Publication;
            row.WorldAfter = after.Stamp; row.FleetStampAfter = adopted.Stamp; row.FleetSequenceAfter = adopted.Sequence;
            row.TerrainAfter = ((VolumeWorldRoot)after.Root).Terrain; row.ViewAfter = Terrain.View;
            row.CollisionAfter = ((VolumeWorldRoot)after.Root).Generation.CollisionIdentity;
            row.MovementHeldAfter = Terrain.Statistics.MovementHeld;
            row.CurrentFrameAfter = frame is not null && Terrain.IsCurrentFrame(frame);
            row.Statistics = Fleet.Statistics; row.SnapshotOffset = index * LooseBodyFleet.Capacity;
            Check(Fleet.CopySnapshot(adopted, report.Snapshots.AsSpan(row.SnapshotOffset, LooseBodyFleet.Capacity), out int bodies), "Lifecycle actual snapshot copy");
            row.BodyCount = bodies; row.SnapshotCaptured = true;
            report.RetainedSnapshotSlots = row.SnapshotOffset + LooseBodyFleet.Capacity;
            if (actionFailure is null)
            {
                if (input.Kind != LifecycleInputKind.Step)
                {
                    Check(adopted.Sequence == publication.Sequence && adopted.Stamp == publication.Stamp, "Non-step command cannot adopt Fleet state");
                    Check(index > 0 && report.Rows[index - 1].SnapshotCaptured, "Lifecycle prior snapshot exists");
                    ref readonly var previousRow = ref report.Rows[index - 1];
                    Check(previousRow.BodyCount == bodies, "Lifecycle retained membership");
                    for (int i = 0; i < bodies; i++)
                        Check(WakeSameSnapshotBits(report.Snapshots[previousRow.SnapshotOffset + i], report.Snapshots[row.SnapshotOffset + i]),
                            "Pause/cancel/coverage/rebase changed canonical full body state");
                }
                row.Completed = true;
                if (!bootstrap) report.CompletedCommands++;
            }
        }
        catch (Exception observationFailure)
        {
            actionFailure = actionFailure is null ? observationFailure : new AggregateException("Lifecycle action and observation failed", actionFailure, observationFailure);
        }
        if (actionFailure is not null)
        {
            row.Failure = actionFailure.ToString();
            throw new InvalidOperationException("Lifecycle command failed; actual row retained", actionFailure);
        }
    }

    private void ExecuteLifecycle(LifecycleInput input, LifecycleCaseReport report, ref LifecycleRow row, bool bootstrap, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (input.Kind)
        {
            case LifecycleInputKind.Step:
            {
                var before = Fleet.Publication;
                var stats = Advance(); // Existing original read/Prepare/CommitFleet/Observer/Begin path unchanged.
                row.ReadStatus = VolumePhysicsReadStatus.Completed; row.ReadCallbackEntered = true;
                row.PrepareCounterOrigin = "Existing Advance original read/Prepare";
                row.RawReadPrepareBytes = PrepareAllocatedBytes; row.ReadPrepareNanoseconds = PrepareNanoseconds;
                Check(Fleet.Publication.Sequence == before.Sequence + 1 && Fleet.Publication.Stamp.Tick == row.WorldBefore.Tick,
                    "Lifecycle step requires real Core adoption at the exact attempted tick");
                Check(stats.HeldBodies == 0 && stats.CachedHolds == 0 && stats.WakeDebt == 0 && stats.WakeRechecks == 0,
                    "Lifecycle valid-coverage steps must not credit held failures or unaffected-sleeper queries");
                if (bootstrap) report.BootstrapAcceptedSteps++;
                else
                {
                    Check(SuccessfulActiveStateChanges == 128 && SuccessfulActiveUnchanged == 0 && NewActiveAdoptions == 0,
                        "Lifecycle step requires128 actual existing-body state changes");
                    report.AcceptedSteps++;
                }
                break;
            }
            case LifecycleInputKind.PausedFrame:
                Check(!Terrain.Statistics.MovementHeld, "Pause case uses currently valid coverage");
                CloseLifecycleTickWithoutPhysics(); report.PausedFrames++; break;
            case LifecycleInputKind.PrepareAndCancel:
            {
                var proposal = ReadLifecycle(ref row);
                Check(row.ReadStatus == VolumePhysicsReadStatus.Completed && row.ReadCallbackEntered && proposal.IsValid,
                    "Lifecycle cancellation requires an actual completed proposal");
                row.PreparedProposalSequence = proposal.Sequence; row.PreparedProposalStamp = proposal.Stamp;
                Check(Fleet.Cancel(proposal) && !Fleet.Cancel(proposal), "Exact pending cancellation is single-use");
                CloseLifecycleTickWithoutPhysics(); report.CanceledProposals++; break;
            }
            case LifecycleInputKind.LoseCoverage:
            {
                var predecessor = frame ?? throw new InvalidOperationException("Coverage loss requires a predecessor frame");
                Check(Terrain.IsCurrentFrame(predecessor), "Coverage loss begins with a real current frame");
                Terrain.ChangeView(Terrain.View.Frame, Terrain.View.RendererEpoch);
                Check(Terrain.Statistics.MovementHeld && !Terrain.IsCurrentFrame(predecessor) && !Terrain.AcknowledgeFrame(predecessor), "Stale frame evidence cannot reopen coverage");
                Drain(); report.CoverageLosses++; break;
            }
            case LifecycleInputKind.CoverageHeldFrame:
            {
                var proposal = ReadLifecycle(ref row);
                Check(row.ReadStatus == VolumePhysicsReadStatus.CoverageUnavailable && !row.ReadCallbackEntered && !proposal.IsValid,
                    "Unavailable coverage refuses before physics callback and creates no adoptable proposal");
                CloseLifecycleTickWithoutPhysics(); report.CoverageHeldFrames++; break;
            }
            case LifecycleInputKind.RestoreCoverage:
                Check(Terrain.Statistics.MovementHeld, "Restoration starts held");
                PublishLifecycleGeometry(report, null, token); report.CoverageRestorations++; break;
            case LifecycleInputKind.Rebase:
                Check(Terrain.View.Frame.TryRebase(input.RebasePosition, out var rebased), "Recorded input must cause an actual rebase");
                PublishLifecycleGeometry(report, rebased, token); report.ActualRebases++; break;
            default: throw new InvalidOperationException("Unknown lifecycle command");
        }
    }

    private LooseBodyFleetProposal ReadLifecycle(ref LifecycleRow row)
    {
        var scratch = (Fleet, Proposal: default(LooseBodyFleetProposal), Entered: false);
        long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        row.PrepareCounterOrigin = "Lifecycle read/Prepare diagnostic; not an original Advance sample";
        try
        {
            row.ReadStatus = Terrain.ReadPhysicsTick(World.Publication.Committed.Read().Stamp, ref scratch,
                static (scoped VolumePhysicsRead read, ref (LooseBodyFleet Fleet, LooseBodyFleetProposal Proposal, bool Entered) s) =>
                { s.Entered = true; Check(s.Fleet.Prepare(read, out s.Proposal), "Lifecycle actual Prepare"); });
        }
        finally
        {
            row.RawReadPrepareBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            row.ReadPrepareNanoseconds = Stopwatch.GetElapsedTime(start).TotalNanoseconds;
            row.ReadCallbackEntered = scratch.Entered;
        }
        return scratch.Proposal;
    }

    private void CloseLifecycleTickWithoutPhysics()
    {
        Empty(tick, BarrierKind.CommitResults);
        Observer(World.Publication.Committed.Read().Stamp); Drain(); Begin();
    }

    private void PublishLifecycleGeometry(LifecycleCaseReport report, PlanetLocalFrame? rebase, CancellationToken token, IPlanetBrickSource? observedSource = null)
    {
        var oldFrame = frame ?? throw new InvalidOperationException("Lifecycle predecessor frame unavailable");
        var old = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain;
        Guid oldNonce = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Generation.CollisionIdentity;
        frame = null;
        try
        {
            if (rebase is { } next)
            {
                Terrain.ChangeView(next, Terrain.View.RendererEpoch);
                Check(!Terrain.IsCurrentFrame(oldFrame) && !Terrain.AcknowledgeFrame(oldFrame), "Rebase rejects predecessor frame evidence");
            }
            Check(Terrain.ConfirmMask(Terrain.View), "Lifecycle current held-view mask");
            var selection = VolumeStreamingSelection.Select(Descriptor, new(0, 0, 32), new(-1, 0, 0));
            var unit = new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(selection, 10_000_000), 100, 20, 100, 1, 1, 1, selection.Requests.Length, 1);
            Check(Terrain.TryStage(VolumeWorkClass.Movement, selection, old.TerrainRevision, old.TerrainRevision,
                10_000_000, unit, observedSource ?? new Source(report.Scenario), out var work) == VolumeAdmission.Accepted && work is not null,
                "Lifecycle explicit Movement restoration admission");
            using (work)
            {
                Check(report.ExpectedMovementCount < report.ExpectedMovements.Length, "Bounded planned lifecycle admissions");
                report.ExpectedMovements[report.ExpectedMovementCount++] = work!.Generation;
                Check(work.Execute(token), "Lifecycle real current geometry build");
                var cut = Seal(tick, BarrierKind.CommitResults);
                var prepared = Terrain.TryPreparePublication(work.Generation, cut, []) ?? throw new InvalidOperationException("Lifecycle terrain publication preparation");
                var outcome = World.Publication.Finalization.TryFinalize(prepared);
                Check(outcome.Status == BarrierStatus.Committed, "Lifecycle existing Core terrain publication");
                Observer(outcome.Stamp!.Value);
                frame = Terrain.TryRegisterFrame(work.Generation, Terrain.View, checked(oldFrame.Frame + 1)) ??
                    throw new InvalidOperationException("Lifecycle new exact frame registration");
            }
            Check(Terrain.AcknowledgeFrame(frame), "Lifecycle current frame acknowledgement"); Begin();
            var current = (VolumeWorldRoot)World.Publication.Committed.Read().Root;
            Check(!Terrain.Statistics.MovementHeld && Terrain.IsCurrentFrame(frame), "Lifecycle current coverage actually reopened");
            Check(current.Terrain.Generation != old.Generation && current.Generation.CollisionIdentity != oldNonce &&
                current.Generation.CollisionIdentity != Guid.Empty && current.Terrain.TerrainRevision == old.TerrainRevision &&
                current.Terrain.PlanIdentity == old.PlanIdentity, "Identical geometry gets a fresh generation/nonce without fabricated terrain revision changes");
            if (rebase is { } expected) Check(Terrain.View.Frame == expected, "Actual current rebased frame");
        }
        finally { oldFrame.Dispose(); }
    }

    // Add this second sink to the existing single Drain loop; never introduce a second event consumer.
    private void ObserveLifecycleTerrainEvent(in VolumeStreamingEvent value)
    {
        if (_lifecycleCapture is not { } capture) return;
        if (value.Kind == VolumeEventKind.Backpressure)
        { capture.JournalInvalid = true; capture.JournalComplete = false; }
        if (capture.JournalCount == 0) capture.FirstJournalSequence = value.Sequence;
        else if (value.Sequence != capture.LastJournalSequence + 1)
        { capture.JournalInvalid = true; capture.JournalComplete = false; }
        capture.LastJournalSequence = value.Sequence;
        if (capture.JournalCount == capture.Journal.Length)
        { capture.JournalInvalid = true; capture.JournalComplete = false; return; }
        capture.Journal[capture.JournalCount++] = value;
    }

    internal static void ValidateLifecycle(LifecycleCaseReport report)
    {
        LifecycleQualification.ValidateWorldIdentity(report);
        Check(report.BootstrapAcceptedSteps == 2 && report.AcceptedSteps == 32 && report.PausedFrames == 4 &&
            report.CanceledProposals == 1 && report.CoverageLosses == 1 && report.CoverageHeldFrames == 2 &&
            report.CoverageRestorations == 1 && report.ActualRebases == 1 && report.CompletedCommands == 42,
            "Complete bounded lifecycle action matrix");
        Check(report.ExpectedMovementCount == 2 && !report.JournalInvalid && report.JournalCount > 0, "Lifecycle event hook and complete bounded journal required");
        int admitted = 0, committed = 0, ready = 0, registered = 0, opened = 0, views = 0;
        for (int i = 0; i < report.JournalCount; i++)
        {
            var e = report.Journal[i];
            Check(e.MonotonicTimestamp == 0, "This logical replay does not enable nondeterministic event timing");
            Check(e.Kind != VolumeEventKind.Backpressure, "Unexpected lifecycle backpressure is failed evidence");
            if (e.Kind == VolumeEventKind.Admitted)
            {
                Check(admitted < report.ExpectedMovementCount && e.Generation == report.ExpectedMovements[admitted], "Only the two explicitly planned terrain admissions");
                admitted++;
            }
            if (e.Kind == VolumeEventKind.Commit) committed++;
            if (e.Kind == VolumeEventKind.WorkReady) ready++;
            if (e.Kind == VolumeEventKind.Registered) registered++;
            if (e.Kind == VolumeEventKind.Opened) opened++;
            if (e.Kind == VolumeEventKind.ViewChanged) views++;
        }
        Check(admitted == 2 && committed == 2 && ready == 2 && registered == 2 && opened == 2 && views == 2,
            "Actual restoration/rebase publication/frame/open events must all exist; missing hook cannot report zero requests as success");
        report.JournalComplete = true;
    }

    internal void ReleaseLifecycle(LifecycleCaseReport report)
    {
        List<Exception> failures = [];
        void Cleanup(Action action) { try { action(); } catch (Exception failure) { failures.Add(failure); } }
        Cleanup(() => { frame?.Dispose(); frame = null; });
        Cleanup(() => { Terrain.Stop(); Drain(); report.FinalTerrainStatistics = Terrain.Statistics; });
        Cleanup(() =>
        {
            var deadline = runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
            clock.Advance(TimeSpan.FromSeconds(2)); _ = deadline.IsExpired(clock);
            report.RuntimeSettlement = runtime.SettleStop();
            Check(report.RuntimeSettlement == ShutdownSettlement.Released, "Lifecycle Core/runtime custody released");
            report.FinalTerrainStatistics = Terrain.Statistics;
        });
        // Stop/Drain may append events after the pre-cleanup action checks. Never retain their earlier success blindly.
        report.JournalComplete = failures.Count == 0 && !report.JournalInvalid && report.JournalCount is > 0 &&
            report.JournalCount <= report.Journal.Length && report.FirstJournalSequence > 0 &&
            report.LastJournalSequence >= report.FirstJournalSequence &&
            report.LastJournalSequence - report.FirstJournalSequence == (ulong)(report.JournalCount - 1);
        report.OwnerReleaseVerified = failures.Count == 0 && report.FinalTerrainStatistics is { } final &&
            final.Stopped && final.Generations == 0 && final.Readers == 0 && final.Used == default &&
            report.RuntimeSettlement == ShutdownSettlement.Released;
        if (failures.Count != 0) throw new AggregateException("Lifecycle cleanup failures", failures);
    }
}

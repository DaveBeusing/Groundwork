using System.Collections.Immutable;

namespace Groundwork.Core;

internal sealed partial class WorldPublicationAuthority
{
    private List<BatchRecord>? _selected;

    private sealed class BorrowDrain(BarrierRequest request, RuntimeDeadline deadline, ulong cycle)
    {
        internal BarrierRequest Request { get; } = request;
        internal RuntimeDeadline Deadline { get; } = deadline;
        internal ulong Cycle { get; } = cycle;
        internal TaskCompletionSource<BorrowDrainStatus> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal IRuntimeWorkLease? Tracked;
        internal int Waiters;
        internal bool Settled;
    }
    private ulong _legacyDrainCycle;

    internal ValueTask<BorrowDrainStatus> CloseAndDrainAsync(BarrierRequest request, RuntimeDeadline deadline)
    {
        lock (_control.Gate)
        {
            if (_control.IsTerminal) return ValueTask.FromResult(BorrowDrainStatus.Stopped);
            if (_phase is not null || !IsNextBarrier(request) || _drain is { } current && current.Request != request)
                return ValueTask.FromResult(BorrowDrainStatus.InvalidBarrier);
            if (_values is { } storage)
            {
                ref var f = ref storage.Fields;
                if (f.Drain.Flags != 0)
                    return ValueTask.FromResult(f.Drain.Request == request ? f.Drain.Result : BorrowDrainStatus.InvalidBarrier);
                _ = deadline.GetRemainingForSettlement(_clock);
                if (_borrowed != 0) return ValueTask.FromResult(BorrowDrainStatus.AllocatingFallbackRequired);
                if (f.Cycle == ulong.MaxValue) { _control.StopWorld(); return ValueTask.FromResult(BorrowDrainStatus.Stopped); }
                if (!_ownership.TryReservePublication(this, true, out var operation)) return ValueTask.FromResult(BorrowDrainStatus.CapacityExceeded);
                _compositionClosed = true;
                f.Cycle++;
                f.Drain = new() { Request = request, Deadline = deadline, Operation = operation, Cycle = f.Cycle, Result = BorrowDrainStatus.Drained, Flags = 1 };
                if (request.Kind == BarrierKind.BeginTick) f.Flags |= RegistrationFrozen;
                return ValueTask.FromResult(BorrowDrainStatus.Drained);
            }
            if (_drain is null)
            {
                _ = deadline.GetRemainingForSettlement(_clock);
                if (_legacyDrainCycle == ulong.MaxValue) { _control.StopWorld(); return ValueTask.FromResult(BorrowDrainStatus.Stopped); }
                if (!_ownership.TryReservePublication(this, false, out var reservation)) return ValueTask.FromResult(BorrowDrainStatus.CapacityExceeded);
                try
                {
                    var record = new BorrowDrain(request, deadline, ++_legacyDrainCycle);
                    record.Tracked = _ownership.ConvertPublication(reservation, record);
                    if (record.Tracked is null) throw new InvalidOperationException("Publication operation reservation was lost.");
                    _compositionClosed = true;
                    _drain = record;
                }
                catch { _ownership.ReleasePublication(reservation); throw; }
            }
            var drain = _drain;
            if (_borrowed == 0) drain.Completion.TrySetResult(BorrowDrainStatus.Drained);
            else if (drain.Deadline.IsExpiredForSettlement()) TimeOutBorrowDrain(drain);
            drain.Waiters++;
            return AwaitDrain(drain);
        }
    }
    private async ValueTask<BorrowDrainStatus> AwaitDrain(BorrowDrain drain)
    {
        try
        {
            while (!drain.Completion.Task.IsCompleted)
            {
                var remaining = drain.Deadline.GetRemainingForSettlement(_clock);
                var wait = TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 1, TimeSpan.FromDays(1).TotalMilliseconds));
                try { return await drain.Completion.Task.WaitAsync(wait).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    lock (_control.Gate)
                    {
                        if (_control.IsTerminal) drain.Completion.TrySetResult(BorrowDrainStatus.Stopped);
                        else if (drain.Deadline.IsExpiredForSettlement()) TimeOutBorrowDrain(drain);
                    }
                }
            }
            return await drain.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_control.Gate) { drain.Waiters--; ReleaseDrainOperation(drain); }
        }
    }
    private void ReleaseDrainOperation(BorrowDrain drain)
    {
        if (!drain.Settled || drain.Waiters != 0 || _borrowed != 0 || drain.Tracked is not { } tracked) return;
        drain.Tracked = null;
        if (ReferenceEquals(_drain, drain)) _drain = null;
        tracked.Dispose();
    }
    private bool DrainReady(BarrierRequest request) =>
        _values is { } storage && storage.Fields.Drain.Flags != 0
            ? storage.Fields.Drain.Request == request && storage.Fields.Drain.Result == BorrowDrainStatus.Drained
            : _drain is { } drain && drain.Request == request && drain.Completion.Task.IsCompletedSuccessfully && drain.Completion.Task.Result == BorrowDrainStatus.Drained;
    internal bool TryReadDrain(in BarrierRequest request, out BorrowDrainEvidence evidence)
    {
        lock (_control.Gate)
        {
            evidence = default;
            if (_values is { } storage && storage.Fields.Drain.Flags != 0 && storage.Fields.Drain.Request == request)
            {
                evidence = new(request, storage.Fields.Drain.Cycle, BorrowDrainRoute.SynchronousValue, storage.Fields.Drain.Operation.IsValid); return true;
            }
            if (_drain is { } drain && drain.Request == request)
            { evidence = new(request, drain.Cycle, BorrowDrainRoute.AllocatingLegacyAsync, drain.Tracked is not null); return true; }
            return false;
        }
    }

    private void ReleaseBorrowPin()
    {
        _borrowed--;
        if (_borrowed != 0 || _drain is not { } drain) return;
        if (drain.Completion.Task.IsCompleted) { ReleaseDrainOperation(drain); return; }

        if (_control.IsTerminal)
            drain.Completion.TrySetResult(BorrowDrainStatus.Stopped);
        else if (drain.Deadline.IsExpiredForSettlement())
            TimeOutBorrowDrain(drain);
        else
            drain.Completion.TrySetResult(BorrowDrainStatus.Drained);
        ReleaseDrainOperation(drain);
    }

    private void TimeOutBorrowDrain(BorrowDrain drain)
    {
        if (drain.Completion.TrySetResult(BorrowDrainStatus.TimedOut))
            _control.StopWorld();
    }

    private bool IsNextBarrier(BarrierRequest request)
    {
        if (request.Entry != _stamp || request.Tick == 0)
            return false;

        return request.Kind switch
        {
            BarrierKind.BeginTick => _stamp.Tick != ulong.MaxValue && request.Tick == _stamp.Tick + 1 &&
                (_stamp.Kind == 0 || _stamp.Kind == BarrierKind.CommitResults && _currentFrame?.Stamp == _stamp),
            BarrierKind.CommitResults => _stamp.Kind == BarrierKind.BeginTick && request.Tick == _stamp.Tick,
            _ => false,
        };
    }

    internal CandidateSealResult SealCandidates(in BarrierRequest request)
    {
        lock (_control.Gate)
        {
            if (_control.IsTerminal)
                return new(CandidateSealStatus.Stopped, null);
            if (_candidates is not null || HasValueCandidates || _borrowed != 0 || _phase is not null)
                return new(CandidateSealStatus.BusyBarrier, null);
            if (!DrainReady(request) || !IsNextBarrier(request))
                return new(CandidateSealStatus.InvalidBarrier, null);
            if (_stamp.Epoch == ulong.MaxValue)
            {
                _control.StopWorld();
                return new(CandidateSealStatus.Stopped, null);
            }

            bool takeDeferred = request.Kind == BarrierKind.BeginTick;
            var selected = _jobs.Values.SelectMany(job => job.Batches)
                .Where(batch => batch.Receipt is null && batch.Deferred == takeDeferred)
                .OrderBy(batch => batch.Id.Source.Tick).ThenBy(batch => batch.Id.Source.Phase)
                .ThenBy(batch => batch.Id.Source.System).ThenBy(batch => batch.Id.Source.Partition)
                .ThenBy(batch => batch.Id.Source.Ordinal).ThenBy(batch => batch.Id.Sequence)
                .ToList();
            var snapshot = ImmutableArray.CreateBuilder<CandidateBatch>(selected.Count);
            foreach (var batch in selected)
            {
                var generation = _jobs[batch.Permit.Job].CancellationRequested ? 1UL : 0UL;
                snapshot.Add(new CandidateBatch(batch.Permit, batch.Id, generation, batch.Deferred, batch.Commands));
            }

            var candidates = new CandidateSet(this, request, snapshot.MoveToImmutable());
            foreach (var batch in selected)
                batch.Selected = true;

            _selected = selected;
            _candidates = candidates;
            return new(CandidateSealStatus.Sealed, candidates);
        }
    }

    internal BarrierPreparationResult TryPrepare(BarrierPublicationDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var world = draft.NextRoot?.World;
        lock (_control.Gate)
        {
            if (_control.IsTerminal)
                return new(BarrierPreparationStatus.Stopped, null);
            if (_prepared is not null || _candidates is null || !ReferenceEquals(_candidates, draft.Candidates) ||
                draft.NextRoot is null || world != _stamp.World || draft.Dispositions.IsDefault ||
                draft.Dispositions.Length != _selected!.Count)
                return new(BarrierPreparationStatus.InvalidCandidate, null);

            // Validate and canonicalize by candidate order before the final publication transition.
            var supplied = new Dictionary<BatchId, BatchDisposition>(draft.Dispositions.Length);
            foreach (var disposition in draft.Dispositions)
            {
                if (!supplied.TryAdd(disposition.Batch, disposition))
                    return new(BarrierPreparationStatus.InvalidCandidate, null);
            }

            bool changed = !ReferenceEquals(_root, draft.NextRoot);
            bool commits = false;
            int deferred = _deferred;
            var ordered = ImmutableArray.CreateBuilder<BatchDisposition>(_selected.Count);
            foreach (var batch in _selected)
            {
                if (!supplied.TryGetValue(batch.Id, out var disposition) ||
                    !CanApplyDisposition(_candidates.Request.Kind, batch, disposition))
                    return new(BarrierPreparationStatus.InvalidCandidate, null);

                if (batch.Deferred)
                    deferred--;
                if (disposition.Kind == BatchDispositionKind.Defer)
                {
                    if (deferred == _quota.DeferredBatches)
                        return new(BarrierPreparationStatus.CapacityExceeded, null);
                    deferred++;
                }

                commits |= disposition.Kind == BatchDispositionKind.Commit;
                ordered.Add(disposition);
            }

            if ((_rootChange is not null || draft.RootChange is not null) && !ValidRootChange(draft))
                return new(BarrierPreparationStatus.InvalidCandidate, null);
            if (changed && !commits && !ValidRootChange(draft))
                return new(BarrierPreparationStatus.InvalidCandidate, null);

            _prepared = new PreparedBarrierPublication(draft with { Dispositions = ordered.MoveToImmutable() }, changed);
            return new(BarrierPreparationStatus.Prepared, _prepared);
        }
    }

    private static bool CanApplyDisposition(BarrierKind barrier, BatchRecord batch, BatchDisposition disposition)
        => disposition.Kind switch
        {
            BatchDispositionKind.Commit => disposition.Rejection == BatchRejection.None &&
                (barrier == BarrierKind.BeginTick || !batch.Structural),
            BatchDispositionKind.Defer => disposition.Rejection == BatchRejection.None &&
                barrier == BarrierKind.CommitResults && batch.Structural,
            BatchDispositionKind.Reject => disposition.Rejection != BatchRejection.None &&
                Enum.IsDefined(disposition.Rejection),
            _ => false,
        };

    internal BarrierOutcome TryFinalize(PreparedBarrierPublication publication)
    {
        ArgumentNullException.ThrowIfNull(publication);
        lock (_control.Gate)
        {
            if (!ReferenceEquals(_prepared, publication) || _selected is null) return new(BarrierStatus.Stopped, null);
            return FinalizeBarrier(false);
        }
    }

    // Both representations enter this single authorization/root/stamp/participant/receipt transition.
    // All callers hold the same world gate and authenticate their exact prepared ticket first.
    private BarrierOutcome FinalizeBarrier(bool value)
    {
        if (_control.IsTerminal) { _control.StopWorld(); return new(BarrierStatus.Stopped, null); }
        var storage = value ? _values! : null;
        var legacy = value ? null : _prepared!;
        int count = value ? storage!.Fields.Selected : _selected!.Count;
        bool cancelledBatch = false;
        bool rejectOnly = value
            ? (storage!.Fields.Flags & RootRevoked) != 0
            : legacy!.Draft.RootChange is not null && !ValidRootChange(legacy.Draft);
        for (int i = 0; i < count; i++)
        {
            var batch = value ? storage!.Fields.SelectedBatches[storage.Fields.Sort[i]]! : _selected![i];
            ulong generation = _jobs[batch.Permit.Job].CancellationRequested ? 1UL : 0UL;
            ulong snapshot = value ? storage!.Fields.Candidates[i].CancellationGeneration : legacy!.Draft.Candidates.Batches[i].CancellationGeneration;
            cancelledBatch |= generation != snapshot;
        }
        rejectOnly |= cancelledBatch;
        if (value)
            for (int i = 0; i < storage!.Fields.Registered; i++)
                rejectOnly |= (storage.Fields.Participants[i].Flags & ParticipantRevoked) != 0;
        var nextRoot = value ? storage!.Fields.NextRoot! : legacy!.Draft.NextRoot;
        bool changesWorld = !rejectOnly && (value ? !ReferenceEquals(_root, nextRoot) || storage!.Fields.Staged != 0 : legacy!.ChangesWorld);
        ulong safety = value ? storage!.Fields.ExpectedSafetyGeneration : legacy!.Draft.ExpectedSafetyGeneration;
        if (changesWorld && _stamp.Revision == ulong.MaxValue || !_control.TryAuthorizePublication(safety))
        { _control.StopWorld(); return new(BarrierStatus.Stopped, null); }
        var request = value ? storage!.Fields.Request : legacy!.Draft.Candidates.Request;
        var stamp = new BarrierStamp(_stamp.World, request.Tick, request.Kind, _stamp.Epoch + 1, changesWorld ? _stamp.Revision + 1 : _stamp.Revision);
        // No extension code is invoked after authorization. All backing and receipts are pre-admitted.
        if (changesWorld) _root = nextRoot;
        if (!value && changesWorld && legacy!.Draft.RootChange is { } rootChange)
        { rootChange.FinalizedStamp = stamp; rootChange.State = RootChangeStatus.Committed; }
        if (value && !rejectOnly)
            for (int i = 0; i < storage!.Fields.Registered; i++)
            {
                ref var row = ref storage.Fields.Participants[i];
                if ((row.Flags & Staged) == 0) continue;
                row.Current = row.Staged; row.CurrentSequence = row.StagedSequence; row.CurrentSource = row.StagedSource; row.PublishedAt = stamp; row.Flags |= CurrentPresent;
            }
        _stamp = stamp;
        BindCut(stamp);
        for (int i = 0; i < count; i++)
        {
            var batch = value ? storage!.Fields.SelectedBatches[storage.Fields.Sort[i]]! : _selected![i];
            var disposition = value ? storage!.Fields.Dispositions[i] : legacy!.Draft.Dispositions[i];
            if (rejectOnly) RejectBatch(batch, _jobs[batch.Permit.Job].CancellationRequested ? BatchRejection.Cancelled : BatchRejection.BarrierInvalidated, stamp);
            else if (disposition.Kind == BatchDispositionKind.Defer) { batch.Deferred = true; _deferred++; }
            else if (disposition.Kind == BatchDispositionKind.Commit) SetBatchReceipt(batch, BatchReceiptStatus.Committed, BatchRejection.None, stamp);
            else RejectBatch(batch, disposition.Rejection, stamp);
            batch.Selected = false;
        }
        ClearBarrier(); _lastPhase = 0; RefreshJobs();
        if (rejectOnly && cancelledBatch)
        {
            var phase = request.Kind == BarrierKind.BeginTick ? TickPhase.BeginTick : TickPhase.CommitResults;
            var context = new FaultContext(stamp.World, stamp.Tick, phase, null, null, null);
            var fault = new FaultObservation(FaultClass.Cancelled, FaultSeverity.Warning, FaultSubsystem.Jobs, FaultOrigin.Primary, 0, 0, context, [], []);
            _control.RecordJobFault(in fault);
        }
        return new(changesWorld ? BarrierStatus.Committed : BarrierStatus.Unchanged, stamp);
    }

    internal BarrierAbortStatus TryAbort(CandidateSet candidates, BarrierAbortReason reason)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        lock (_control.Gate)
        {
            if (!ReferenceEquals(candidates.Owner, this) || !Enum.IsDefined(reason))
                return BarrierAbortStatus.InvalidCandidate;
            if (!ReferenceEquals(_candidates, candidates))
                return BarrierAbortStatus.AlreadySettled;

            _control.StopWorld();
            return BarrierAbortStatus.Stopped;
        }
    }

    internal ObserverPublication TryPublish(in ObserverPublicationDraft draft)
    {
        if (draft.State is null || draft.State.World != draft.Source.World)
            return ObserverPublication.PreparationFailed;

        lock (_control.Gate)
        {
            if (_control.IsTerminal || HasClosedDrain || draft.Source != _stamp ||
                draft.Source.Kind != BarrierKind.CommitResults || _currentFrame?.Stamp == draft.Source ||
                !_control.TryAuthorizePublication(draft.ExpectedSafetyGeneration))
                return ObserverPublication.Blocked;

            _previousFrame = _currentFrame;
            _currentFrame = new ObserverFrame(draft.Source, draft.State);
            return ObserverPublication.Published;
        }
    }

    internal void OnStopped()
    {
        lock (_control.Gate)
        {
            _phase = null;
            _drain?.Completion.TrySetResult(BorrowDrainStatus.Stopped);
            foreach (var job in _jobs.Values)
            {
                if (job.Execution is JobExecutionStatus.Waiting or JobExecutionStatus.Ready)
                    job.Execution = JobExecutionStatus.Cancelled;
                if (job.Execution == JobExecutionStatus.Running)
                {
                    job.CancellationRequested = true;
                    job.Permit?.SignalCancellation();
                }
                if (job.Commit == JobCommitStatus.Pending)
                    job.Commit = JobCommitStatus.Rejected;
                foreach (var batch in job.Batches)
                {
                    batch.Selected = false;
                    batch.Receipt ??= new BatchReceipt(batch.Id, _stamp, BatchReceiptStatus.Rejected, BatchRejection.Stopped);
                }
                job.UnsettledBatches = 0;
            }

            ClearBarrier();
            RefreshJobs();
        }
    }

    internal void OnReleased()
    {
        lock (_control.Gate)
        {
            ClearBarrier();
            ClearCommittedCut();
            _jobs.Clear();
            _admissionOrder.Clear();
            _active.Clear();
            _values = null;
            _root = null;
            _previousFrame = null;
            _currentFrame = null;
        }
    }

    private void ClearBarrier()
    {
        if (_rootChange is { State: RootChangeStatus.Pending } permit)
            permit.State = RootChangeStatus.Revoked;
        _rootChange = null;
        if (_drain is { } drain)
        {
            drain.Settled = true;
            ReleaseDrainOperation(drain);
        }
        ClearValues();
        _selected = null;
        _candidates = null;
        _prepared = null;
    }

    private void RejectBatch(BatchRecord batch, BatchRejection reason, BarrierStamp stamp)
        => SetBatchReceipt(batch, BatchReceiptStatus.Rejected, reason, stamp);

    private void SetBatchReceipt(BatchRecord batch, BatchReceiptStatus status, BatchRejection reason, BarrierStamp stamp)
    {
        if (batch.Receipt is not null)
            return;

        if (batch.Deferred)
        {
            batch.Deferred = false;
            _deferred--;
        }

        batch.Receipt = new BatchReceipt(batch.Id, stamp, status, reason);
        var job = _jobs[batch.Permit.Job];
        job.UnsettledBatches--;
        if (status == BatchReceiptStatus.Rejected)
            job.Commit = JobCommitStatus.Rejected;
        else if (job.Commit == JobCommitStatus.Pending && job.UnsettledBatches == 0)
            job.Commit = JobCommitStatus.Committed;
    }
}

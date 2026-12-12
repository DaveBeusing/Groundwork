namespace Groundwork.Core;

internal sealed partial class WorldPublicationAuthority
{
    private SynchronousReadBatchRegistration? _synchronousBatch;
    private bool _compositionClosed;
    private const long BatchDescriptorBytes = 36_864, BatchSnapshotBytes = 32_768, BatchResultBytes = 32_768;

    internal SynchronousReadBatchRegistration? RegisterBatch(JobHandlerId first, JobHandlerId second)
    {
        lock (_control.Gate)
        {
            if (System.Runtime.CompilerServices.Unsafe.SizeOf<CoreBatchFields>() != 120 || _control.IsTerminal || _compositionClosed || _synchronousBatch is not null ||
                _stamp.Kind != 0 || _phase is not null || HasClosedDrain || _candidates is not null ||
                _prepared is not null || HasValueCandidates || _borrowed != 0 || _admitting || _jobs.Count != 0 ||
                first.Value == 0 || second.Value == 0 || first == second || Thread.CurrentThread.IsThreadPoolThread ||
                _quota.Jobs < 8 || _quota.Workers < 4 || _quota.RetentionHandles < 16 || _quota.BorrowedLeases < 4 ||
                _control.Quota.OutstandingOperations < 16 || _quota.DescriptorBytes < 65_536 ||
                _quota.SnapshotBytes < 65_536 || _quota.ResultBytes < 65_536 ||
                BatchDescriptorBytes + 1024 > _quota.DescriptorBytes - _descriptorBytes ||
                BatchSnapshotBytes > _quota.SnapshotBytes - _snapshotBytes || BatchResultBytes > _quota.ResultBytes - _resultBytes)
                return null;
            var registration = new SynchronousReadBatchRegistration(this, first, second);
            if (_ownership.TryTrack(registration) is not { } retained) return null;
            registration.Retention = retained;
            _descriptorBytes += BatchDescriptorBytes; _snapshotBytes += BatchSnapshotBytes; _resultBytes += BatchResultBytes;
            _synchronousBatch = registration;
            return registration;
        }
    }

    private bool OwnBatch(SynchronousReadBatchRegistration r) => ReferenceEquals(r, _synchronousBatch) && !r.Disposed;
    private static bool BatchOwnerThread(SynchronousReadBatchRegistration r) => r.OwnerThread == Environment.CurrentManagedThreadId && !Thread.CurrentThread.IsThreadPoolThread;
    private static bool TicketMatches(SynchronousReadBatchRegistration r, SynchronousReadBatchTicket ticket)
        => r.Active && ReferenceEquals(ticket.Issuer, r) && ticket.Generation != 0 && ticket.Generation == r.Generation;
    private bool PrivateBatchHandler(JobHandlerId handler) => _synchronousBatch is { } r && (handler == r.FirstResident || handler == r.SecondResident);
    private bool PrivateBatchClosed(JobHandlerId handler) => PrivateBatchHandler(handler) && _synchronousBatch is { } r && (r.Closed || r.Disposed || r.Bound);
    private bool ValidResident(JobId id, JobHandlerId handler) => _jobs.TryGetValue(id, out var job) &&
        job.Execution == JobExecutionStatus.Running && !job.CancellationRequested && job.Permit is not null &&
        job.Submission.Handler == handler && job.Submission.InputKind == JobInputKind.None &&
        job.Submission.ResultKind == JobResultKind.Commandless && job.Submission.Arguments.IsEmpty &&
        job.Submission.ReadScopes.IsEmpty && job.Submission.CommandScopes.IsEmpty && job.Submission.Dependencies.IsEmpty &&
        job.Submission.SnapshotTargets.IsEmpty && job.Submission.Budget == default;

    internal bool BindBatch(SynchronousReadBatchRegistration r, JobId first, JobId second, object custodian)
    {
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !BatchOwnerThread(r) || r.Closed || r.Bound || _control.IsTerminal || custodian is null ||
                first == second || !ValidResident(first, r.FirstResident) || !ValidResident(second, r.SecondResident)) return false;
            r.FirstJob = first; r.SecondJob = second; r.Custodian = custodian; r.Bound = true;
            return true;
        }
    }
    internal bool BatchStopped(SynchronousReadBatchRegistration r)
    { lock (_control.Gate) return !OwnBatch(r) || r.Closed || _control.IsTerminal; }
    internal void StopBatch(SynchronousReadBatchRegistration r)
    { lock (_control.Gate) { if (OwnBatch(r)) r.Closed = true; } }
    private bool BatchCurrent(SynchronousReadBatchRegistration r)
        => !r.Closed && !_control.IsTerminal && !HasClosedDrain && _stamp == r.Stamp &&
            ValidResident(r.FirstJob, r.FirstResident) && ValidResident(r.SecondJob, r.SecondResident) &&
            _control.TryAuthorizePublication(r.SafetyGeneration) && !r.Deadline.IsExpired(_clock) && !r.Deadline.IsExpiredForSettlement();
    internal bool CurrentBatch(SynchronousReadBatchRegistration r, SynchronousReadBatchTicket ticket)
    { lock (_control.Gate) return OwnBatch(r) && TicketMatches(r, ticket) && BatchCurrent(r); }

    internal SynchronousReadBatchAdmission EnterBatch(SynchronousReadBatchRegistration r, BarrierStamp stamp,
        Guid cut, RuntimeDeadline deadline, out SynchronousReadBatchTicket ticket)
    {
        ticket = default;
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !BatchOwnerThread(r) || cut == Guid.Empty || stamp != _stamp || stamp.Kind != BarrierKind.BeginTick)
                return SynchronousReadBatchAdmission.Invalid;
            if (r.Closed || _control.IsTerminal || HasClosedDrain) return SynchronousReadBatchAdmission.Closed;
            if (!r.Bound || r.Active || _phase is not null || !ValidResident(r.FirstJob, r.FirstResident) || !ValidResident(r.SecondJob, r.SecondResident))
                return SynchronousReadBatchAdmission.NotReady;
            try
            {
                if (deadline.IsExpired(_clock) || deadline.IsExpiredForSettlement()) { r.Closed = true; return SynchronousReadBatchAdmission.Expired; }
            }
            catch (ArgumentException) { return SynchronousReadBatchAdmission.Invalid; }
            if (!_control.TryAuthorizePublication(_control.Ledger.Generation)) return SynchronousReadBatchAdmission.Closed;
            if (_borrowed >= _quota.BorrowedLeases) return SynchronousReadBatchAdmission.CapacityExceeded;
            if (r.Generation == ulong.MaxValue) { r.Closed = true; return SynchronousReadBatchAdmission.Closed; }
            r.Generation++; r.Stamp = stamp; r.Cut = cut; r.Deadline = deadline; r.SafetyGeneration = _control.Ledger.Generation;
            r.Dispatched = r.Claimed = r.Completed = 0; r.Active = true;
            _borrowed++;
            ticket = new(r, r.Generation);
            return SynchronousReadBatchAdmission.Admitted;
        }
    }
    internal bool DispatchBatch(SynchronousReadBatchRegistration r, SynchronousReadBatchTicket ticket, int lane)
    {
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !BatchOwnerThread(r) || !TicketMatches(r, ticket) || (uint)lane >= 2 || !BatchCurrent(r)) return false;
            int bit = 1 << lane;
            if (((r.Dispatched | r.Completed) & bit) != 0) return false;
            r.Dispatched |= bit; return true;
        }
    }
    internal bool AbandonBatch(SynchronousReadBatchRegistration r, SynchronousReadBatchTicket ticket, int lane)
    {
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !BatchOwnerThread(r) || !TicketMatches(r, ticket) || (uint)lane >= 2) return false;
            int bit = 1 << lane;
            if (((r.Dispatched | r.Claimed | r.Completed) & bit) != 0) return false;
            r.Completed |= bit; return true;
        }
    }
    internal SynchronousReadBatchClaim ClaimBatch(SynchronousReadBatchRegistration r, SynchronousReadBatchTicket ticket, int lane)
    {
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !TicketMatches(r, ticket)) return SynchronousReadBatchClaim.Invalid;
            int bit = 1 << lane;
            if ((r.Dispatched & bit) == 0 || ((r.Claimed | r.Completed) & bit) != 0) return SynchronousReadBatchClaim.Invalid;
            r.Claimed |= bit;
            return BatchCurrent(r) ? SynchronousReadBatchClaim.Claimed : SynchronousReadBatchClaim.Cancelled;
        }
    }
    internal bool CompleteBatch(SynchronousReadBatchRegistration r, SynchronousReadBatchTicket ticket, int lane)
    {
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !TicketMatches(r, ticket)) return false;
            int bit = 1 << lane;
            if ((r.Claimed & bit) == 0 || (r.Completed & bit) != 0) return false;
            r.Completed |= bit; return true;
        }
    }
    internal SynchronousReadBatchRelease ReleaseBatch(SynchronousReadBatchRegistration r, SynchronousReadBatchTicket ticket)
    {
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !BatchOwnerThread(r) || !TicketMatches(r, ticket)) return SynchronousReadBatchRelease.Invalid;
            if (r.Completed != 3) return SynchronousReadBatchRelease.NotQuiescent;
            bool current = BatchCurrent(r);
            if (!current) r.Closed = true;
            r.Active = false; r.Cut = default; r.Stamp = default; r.Deadline = default;
            ReleaseBorrowPin();
            return current ? SynchronousReadBatchRelease.ReleasedCurrent : SynchronousReadBatchRelease.ReleasedCancelled;
        }
    }
    internal bool SettleBatchResident(SynchronousReadBatchRegistration r, int lane)
    {
        lock (_control.Gate)
        {
            if (!OwnBatch(r) || !r.Bound || (r.Settled & (1 << lane)) != 0) return false;
            var id = lane == 0 ? r.FirstJob : r.SecondJob;
            if (!_jobs.TryGetValue(id, out var job) || !IsExecutionTerminal(job.Execution) || job.CaptureOpen ||
                job.CopyingCompletion || job.PolicyPins != 0 || job.ReadPins != 0) return false;
            r.Settled |= 1 << lane; r.Closed = true; return true;
        }
    }
    internal bool DisposeBatch(SynchronousReadBatchRegistration r)
    {
        lock (_control.Gate)
        {
            if (!ReferenceEquals(r, _synchronousBatch) || !BatchOwnerThread(r)) return false;
            if (r.Disposed) return true;
            r.Closed = true;
            if (r.Active || _admitting) return false;
            foreach (var job in _jobs.Values)
                if (PrivateBatchHandler(job.Submission.Handler)) return false;
            if (r.Bound && r.Settled != 3) return false;
            r.Disposed = true; r.Custodian = null;
            _descriptorBytes -= BatchDescriptorBytes; _snapshotBytes -= BatchSnapshotBytes; _resultBytes -= BatchResultBytes;
            var retention = r.Retention; r.Retention = null; retention?.Dispose(); return true;
        }
    }
}

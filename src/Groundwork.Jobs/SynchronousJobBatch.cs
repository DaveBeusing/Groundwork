using Groundwork.Core;

namespace Groundwork.Jobs;

public readonly record struct SynchronousBatchCut(BarrierStamp Stamp, Guid CollisionIdentity);
public readonly record struct SynchronousLaneRequest(ulong Generation, BarrierStamp Stamp,
    Guid CollisionIdentity, int Lane, int FirstDescriptor, int Count);
public interface ISynchronousBatchCancellation { bool IsCancellationRequested { get; } }
public enum SynchronousLaneStatus { Succeeded = 1, Cancelled, Failed, Incomplete }
/// <summary>Failed is evidence from the trusted adapter that its read finally completed.</summary>
public readonly struct SynchronousLaneOutcome
{
    private SynchronousLaneOutcome(SynchronousLaneStatus status, Exception? failure = null)
        => (Status, Failure) = (status, failure);
    public SynchronousLaneStatus Status { get; }
    public Exception? Failure { get; }
    public static SynchronousLaneOutcome Succeeded => new(SynchronousLaneStatus.Succeeded);
    public static SynchronousLaneOutcome Cancelled => new(SynchronousLaneStatus.Cancelled);
    public static SynchronousLaneOutcome Failed => new(SynchronousLaneStatus.Failed);
    public static SynchronousLaneOutcome Incomplete => new(SynchronousLaneStatus.Incomplete);
    public static SynchronousLaneOutcome ReleasedFailure(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new(SynchronousLaneStatus.Failed, failure);
    }
}
public interface ISynchronousJobBatchSource
{
    SynchronousLaneOutcome ExecuteLane(in SynchronousLaneRequest request, ISynchronousBatchCancellation cancellation);
}
public enum SynchronousBatchStartStatus { Started = 1, Refused, Incomplete }
public enum SynchronousBatchStatus { Succeeded = 1, Refused, Cancelled, Failed, Incomplete, Invalid }
public readonly record struct SynchronousLaneObservation(int ManagedThreadId, uint OsThreadId, long AllocatedBytes,
    long FinalRawWarmTail, bool TailObserved);
public readonly struct SynchronousBatchCompletion
{
    internal SynchronousBatchCompletion(SynchronousJobBatch issuer, SynchronousReadBatchTicket ticket)
        => (Issuer, Ticket, OwnerThread) = (issuer, ticket, Environment.CurrentManagedThreadId);
    internal SynchronousJobBatch? Issuer { get; }
    internal SynchronousReadBatchTicket Ticket { get; }
    internal int OwnerThread { get; }
    public bool IsValid => Issuer is not null && Ticket.IsValid;
    public ulong Generation => Ticket.Generation;
}

/// <summary>Opt-in owner-thread batch. Signals are hints; Core tickets and acquired generations authorize work.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "TryDispose preserves custody until the Core pin and full private invocation tails are proved quiescent.")]
public sealed class SynchronousJobBatch
{
    private readonly JobScheduler _scheduler;
    private readonly SynchronousReadBatchRegistration _registration;
    private readonly ISynchronousJobBatchSource _source;
    private readonly TimeProvider _clock;
    private readonly ManualResetEventSlim _changed = new(false, 0);
    private readonly Lane[] _lanes;
    private int _stop, _started, _bootstrap, _bootstrapInFlight, _bootstrapCompleted, _disposed;
    private SynchronousReadBatchTicket _active;
    private bool _batchFailed;
    private RuntimeDeadline _deadline;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private int _admissionInFlight;
    private long _activeGeneration;
    private int _allocationPositiveControl;
    public const int BootstrapReservedBytes = 32_768;
    private readonly Task?[] _observers = new Task?[2];
    internal Action<int>? BeforeResidentClaimTestHook { get; set; }
    internal Action<int>? BeforeDispatchTestHook { get; set; }
    internal bool SuppressWorkSignalsTestHook { get; set; }
    internal bool SuppressCompletionSignalsTestHook { get; set; }
    internal SynchronousJobBatch(JobScheduler scheduler, SynchronousReadBatchRegistration registration,
        ISynchronousJobBatchSource source, TimeProvider clock)
    {
        (_scheduler, _registration, _source, _clock) = (scheduler, registration, source, clock);
        Lane? first = null, second = null;
        try
        {
            first = new Lane(this, registration.FirstLane);
            second = new Lane(this, registration.SecondLane);
            _lanes = [first, second];
            // Force wait backing during bootstrap, never on a measured generation.
            _ = _changed.WaitHandle;
            _changed.Wait(1);
        }
        catch { first?.Work.Dispose(); second?.Work.Dispose(); _changed.Dispose(); throw; }
    }
    internal JobHandler FirstHandler => _lanes[0].Run;
    internal JobHandler SecondHandler => _lanes[1].Run;
    internal bool LocalStopRequested => Volatile.Read(ref _stop) != 0;
    internal bool AcceptsOrdinary => Volatile.Read(ref _bootstrapCompleted) != 0 || LocalStopRequested;
    internal bool IsStopped => Volatile.Read(ref _stop) != 0 || _registration.Owner.IsStopRequested;
    /// <summary>Deliberate allocation evidence, configured only before one-use bootstrap.</summary>
    public bool TryEnableAllocationPositiveControl()
    {
        if (Volatile.Read(ref _bootstrap) != 0) return false;
        Volatile.Write(ref _allocationPositiveControl, 1);
        return true;
    }
    public SynchronousLaneObservation ReadLaneObservation(int lane) => _lanes[lane].Observation;

    public SynchronousBatchStartStatus TryStart(JobDispatchPhase phase, RuntimeDeadline deadline)
    {
        _ = deadline.GetRemainingForSettlement(_clock);
        if (Thread.CurrentThread.IsThreadPoolThread || Interlocked.CompareExchange(ref _bootstrap, 1, 0) != 0)
            return SynchronousBatchStartStatus.Refused;
        Interlocked.Increment(ref _bootstrapInFlight);
        try
        {
            for (int i = 0; i != 2; ++i)
            {
                var id = i == 0 ? _registration.FirstResident : _registration.SecondResident;
                var submission = new JobSubmission(new SourceKey(phase.Stamp.World, phase.Stamp.Tick,
                    phase.Phase, uint.MaxValue, 0, (ulong)i + 1), id, JobInputKind.None,
                    JobResultKind.Commandless, [], [], [], [], [], default);
                var result = _scheduler.SubmitResident(submission, phase);
                if (result.Status != JobAdmissionStatus.Accepted || result.Handle is null)
                    return FailStart(deadline);
                _lanes[i].Handle = result.Handle;
            }
            _scheduler.DispatchReadyAsync(phase, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            while (Volatile.Read(ref _lanes[0].Ready) == 0 || Volatile.Read(ref _lanes[1].Ready) == 0)
            {
                if (IsStopped || deadline.GetRemainingForSettlement(_clock) == TimeSpan.Zero)
                    return FailStart(deadline);
                _changed.Reset();
                if (Volatile.Read(ref _lanes[0].Ready) == 0 || Volatile.Read(ref _lanes[1].Ready) == 0)
                    _changed.Wait(10);
            }
            if (!_registration.Owner.TryBindResidents(_lanes[0].Handle!.Id, _lanes[1].Handle!.Id, this))
                return FailStart(deadline);
            Volatile.Write(ref _started, 1);
            return SynchronousBatchStartStatus.Started;
        }
        catch { RequestStop(); throw; }
        finally { Volatile.Write(ref _bootstrapCompleted, 1); Interlocked.Decrement(ref _bootstrapInFlight); }
    }
    private SynchronousBatchStartStatus FailStart(RuntimeDeadline deadline)
    {
        RequestStop();
        while (!ResidentsEnded)
        {
            if (deadline.GetRemainingForSettlement(_clock) == TimeSpan.Zero)
                return SynchronousBatchStartStatus.Incomplete;
            _changed.Reset();
            if (!ResidentsEnded) _changed.Wait(10);
        }
        return SynchronousBatchStartStatus.Refused;
    }
    public SynchronousBatchStatus TryExecute(in SynchronousBatchCut cut, int count,
        RuntimeDeadline deadline, ref SynchronousBatchCompletion cleanup)
    {
        if (cleanup.IsValid || _active.IsValid || count is < 0 or > 128 || IsStopped ||
            Volatile.Read(ref _started) == 0) return SynchronousBatchStatus.Refused;
        SynchronousReadBatchTicket ticket;
        Interlocked.Increment(ref _admissionInFlight);
        try
        {
            var admission = _registration.Owner.TryEnter(cut.Stamp, cut.CollisionIdentity, deadline, out ticket);
            if (admission != SynchronousReadBatchAdmission.Admitted) return SynchronousBatchStatus.Refused;
            cleanup = new(this, ticket); // Custody is recoverable before any fallible publication.
            _active = ticket;
            _deadline = deadline;
            Volatile.Write(ref _activeGeneration, (long)ticket.Generation);
        }
        finally { Interlocked.Decrement(ref _admissionInFlight); }
        _batchFailed = false;
        for (int i = 0; i != 2; ++i)
        {
            BeforeDispatchTestHook?.Invoke(i);
            var lane = _lanes[i];
            int first = i * 64, length = Math.Clamp(count - first, 0, 64);
            lock (lane.Gate)
            {
                lane.Request = new(ticket.Generation, cut.Stamp, cut.CollisionIdentity, i, first, length);
                lane.Ticket = ticket;
                lane.Deadline = deadline;
                lane.Outcome = SynchronousLaneOutcome.Incomplete;
                Volatile.Write(ref lane.Published, (long)ticket.Generation);
            }
            if (!_registration.Owner.TryMarkDispatched(ticket, i))
            {
                _batchFailed = true;
                if (_registration.Owner.TryAbandonUndispatched(ticket, i))
                    Volatile.Write(ref lane.Completed, (long)ticket.Generation);
                continue;
            }
            Volatile.Write(ref lane.Dispatched, (long)ticket.Generation);
            lane.RecoverEnded();
            if (!SuppressWorkSignalsTestHook) lane.Work.Set();
        }
        return Join(ticket, deadline);
    }
    private SynchronousBatchStatus Join(SynchronousReadBatchTicket ticket, RuntimeDeadline deadline)
    {
        long spinUntil = TimeProvider.System.GetTimestamp() + TimeProvider.System.TimestampFrequency / 1000;
        while (!Joined(ticket.Generation))
        {
            if (IsStopped || deadline.GetRemainingForSettlement(_clock) == TimeSpan.Zero)
            {
                RequestAbort(new(this, ticket));
                if (deadline.GetRemainingForSettlement(_clock) == TimeSpan.Zero)
                    return SynchronousBatchStatus.Incomplete;
            }
            _lanes[0].RecoverEnded(); _lanes[1].RecoverEnded();
            for (int i = 0; i != 2; ++i)
                if (Volatile.Read(ref _lanes[i].ExitObserved) != 0 &&
                    (ulong)Volatile.Read(ref _lanes[i].Completed) != ticket.Generation)
                    return SynchronousBatchStatus.Incomplete;
            if (TimeProvider.System.GetTimestamp() < spinUntil) { Thread.Yield(); continue; }
            _changed.Reset();
            if (!Joined(ticket.Generation)) _changed.Wait(10);
        }
        if (_batchFailed || _lanes[0].Outcome.Status != SynchronousLaneStatus.Succeeded ||
            _lanes[1].Outcome.Status != SynchronousLaneStatus.Succeeded) return SynchronousBatchStatus.Failed;
        return IsStopped || !_registration.Owner.IsCurrent(ticket)
            ? SynchronousBatchStatus.Cancelled : SynchronousBatchStatus.Succeeded;
    }
    private bool Joined(ulong generation) =>
        (ulong)Volatile.Read(ref _lanes[0].Completed) == generation &&
        (ulong)Volatile.Read(ref _lanes[1].Completed) == generation;
    public void RequestAbort(SynchronousBatchCompletion cleanup)
    {
        if (ReferenceEquals(cleanup.Issuer, this) && cleanup.Ticket.Generation == _active.Generation)
            RequestStop();
    }
    public SynchronousBatchStatus CompleteAfterOuterRead(ref SynchronousBatchCompletion cleanup, bool keepProposal)
    {
        if (!ReferenceEquals(cleanup.Issuer, this) || !cleanup.IsValid ||
            cleanup.OwnerThread != Environment.CurrentManagedThreadId || cleanup.Generation != _active.Generation)
            return SynchronousBatchStatus.Invalid;
        if (!keepProposal) RequestAbort(cleanup);
        AbandonUndispatched(cleanup.Ticket);
        var joined = Join(cleanup.Ticket, _deadline);
        if (joined == SynchronousBatchStatus.Incomplete) return joined;
        var release = _registration.Owner.TryRelease(cleanup.Ticket);
        if (release == SynchronousReadBatchRelease.NotQuiescent) return SynchronousBatchStatus.Incomplete;
        if (release == SynchronousReadBatchRelease.Invalid) return SynchronousBatchStatus.Invalid;
        cleanup = default; _active = default;
        Volatile.Write(ref _activeGeneration, 0);
        return keepProposal && joined == SynchronousBatchStatus.Succeeded &&
            release == SynchronousReadBatchRelease.ReleasedCurrent ? SynchronousBatchStatus.Succeeded : SynchronousBatchStatus.Cancelled;
    }
    public void RequestStop()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _registration.Owner.RequestStop();
        Volatile.Write(ref _stop, 1);
        foreach (var lane in _lanes) { lane.Work.Set(); lane.Handle?.RequestCancellation(); }
        _changed.Set();
        _scheduler.CancelResidentQueue();
    }
    public async ValueTask StopAsync(RuntimeDeadline deadline, CancellationToken cancellationToken = default)
    {
        _ = deadline.GetRemainingForSettlement(_clock);
        RequestStop();
        while (!ResidentsEnded || Volatile.Read(ref _activeGeneration) != 0 || Volatile.Read(ref _admissionInFlight) != 0 ||
            Volatile.Read(ref _bootstrapInFlight) != 0 || !_scheduler.ResidentProbesQuiescent ||
            _observers.Any(task => task is not null && !task.IsCompleted))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.GetRemainingForSettlement(_clock) == TimeSpan.Zero)
                throw new IncompleteCleanupException(FaultSubsystem.Jobs);
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        }
    }
    private bool ResidentsEnded => _lanes.All(lane => lane.Handle is null || Volatile.Read(ref lane.Ended) != 0);
    internal void SetObserver(JobId job, Task observer)
    {
        for (int i = 0; i != 2; ++i)
            if (_lanes[i].Handle?.Id == job) _observers[i] = observer;
    }
    private void AbandonUndispatched(SynchronousReadBatchTicket ticket)
    {
        for (int i = 0; i != 2; ++i)
            if ((ulong)Volatile.Read(ref _lanes[i].Dispatched) != ticket.Generation &&
                _registration.Owner.TryAbandonUndispatched(ticket, i))
            {
                _batchFailed = true;
                Volatile.Write(ref _lanes[i].Completed, (long)ticket.Generation);
            }
    }
    public bool TryDispose()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread) return false;
        if (Volatile.Read(ref _disposed) != 0) return true;
        RequestStop();
        if (_observers.Any(task => task is not null && !task.IsCompleted) || !_scheduler.ResidentProbesQuiescent || Volatile.Read(ref _admissionInFlight) != 0 ||
            Volatile.Read(ref _activeGeneration) != 0 || Volatile.Read(ref _bootstrapInFlight) != 0 || !ResidentsEnded) return false;
        foreach (var lane in _lanes) lane.Handle?.Dispose();
        if (!_registration.TryDispose()) return false;
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        { foreach (var lane in _lanes) lane.Work.Dispose(); _changed.Dispose(); }
        return true;
    }
    internal void InvocationEnded(JobId job, bool settlementProved)
    {
        foreach (var lane in _lanes)
        {
            if (lane.Handle?.Id != job) continue;
            if (!settlementProved) return;
            Volatile.Write(ref lane.Ended, 1);
            lane.RecoverEnded();
            Volatile.Write(ref lane.ExitObserved, 1);
            if (lane.Port.TryNotifyResidentSettled()) Volatile.Write(ref lane.Settled, 1);
            _changed.Set();
        }
    }
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
        Justification = "The batch owns lane signals and releases them only after authenticated invocation settlement.")]
    private sealed class Lane : ISynchronousBatchCancellation
    {
        internal readonly object Gate = new();
        internal readonly ManualResetEventSlim Work = new(false, 0);
        internal readonly SynchronousReadBatchLane Port;
        private readonly SynchronousJobBatch _batch;
        internal IJobHandle? Handle;
        internal SynchronousReadBatchTicket Ticket;
        internal SynchronousLaneRequest Request;
        internal RuntimeDeadline Deadline;
        internal SynchronousLaneOutcome Outcome;
        internal long Published, Dispatched, CoreCompleted, Completed;
        internal int Ready, Ended, ExitObserved, Settled;
        private readonly Exception _releasedFailure = new InvalidOperationException("The trusted batch source reported a released-read failure.");
        private int _threadId;
        private uint _osThreadId;
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        private long _allocated, _tail;
        private int _tailObserved;
        internal SynchronousLaneObservation Observation => new(_threadId, _osThreadId, Volatile.Read(ref _allocated), Volatile.Read(ref _tail), Volatile.Read(ref _tailObserved) != 0);
        internal Lane(SynchronousJobBatch batch, SynchronousReadBatchLane port)
        {
            (_batch, Port) = (batch, port);
            try { _ = Work.WaitHandle; Work.Wait(1); }
            catch { Work.Dispose(); throw; }
        }
        public bool IsCancellationRequested => _batch.IsStopped || Deadline.GetRemainingForSettlement(_batch._clock) == TimeSpan.Zero;
        internal ValueTask Run(JobExecutionContext context, CancellationToken cancellation)
        {
            _threadId = Environment.CurrentManagedThreadId;
            _osThreadId = OperatingSystem.IsWindows() ? GetCurrentThreadId() : 0;
            long baseline = GC.GetAllocatedBytesForCurrentThread();
            using var registration = cancellation.UnsafeRegister(static state => ((ManualResetEventSlim)state!).Set(), Work);
            Volatile.Write(ref Ready, 1); _batch._changed.Set();
            try
            {
                while (!_batch.IsStopped)
                {
                    var generation = Volatile.Read(ref Published);
                    if (generation != 0 && generation != Volatile.Read(ref Completed) && generation == Volatile.Read(ref Dispatched))
                    {
                        var ticket = Ticket;
                        _batch.BeforeResidentClaimTestHook?.Invoke(Request.Lane);
                        var claim = Port.TryClaim(ticket);
                        if (claim == SynchronousReadBatchClaim.Invalid) { Thread.Yield(); continue; }
                        try
                        {
                            Outcome = claim == SynchronousReadBatchClaim.Cancelled ? SynchronousLaneOutcome.Cancelled :
                                _batch._source.ExecuteLane(in Request, this);
                            if (Outcome.Status is not (SynchronousLaneStatus.Succeeded or SynchronousLaneStatus.Cancelled or
                                SynchronousLaneStatus.Failed or SynchronousLaneStatus.Incomplete)) Outcome = SynchronousLaneOutcome.Incomplete;
                            if (Outcome.Status == SynchronousLaneStatus.Failed)
                                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(Outcome.Failure ?? _releasedFailure).Throw();
                        }
                        catch
                        {
                            if (Outcome.Status != SynchronousLaneStatus.Failed) Outcome = SynchronousLaneOutcome.Incomplete;
                            _batch.RequestStop();
                            throw;
                        }
                        finally
                        {
                            if (Outcome.Status is SynchronousLaneStatus.Failed or SynchronousLaneStatus.Incomplete) _batch.RequestStop();
                            if (Outcome.Status != SynchronousLaneStatus.Incomplete && Port.TryComplete(ticket))
                            {
                                Volatile.Write(ref CoreCompleted, generation);
                                if (!_batch.SuppressCompletionSignalsTestHook) _batch._changed.Set();
                                if (Volatile.Read(ref _batch._allocationPositiveControl) != 0)
                                    GC.KeepAlive(new byte[64]);
                                long snapshot = GC.GetAllocatedBytesForCurrentThread();
                                _allocated = snapshot - baseline; baseline = snapshot;
                                Volatile.Write(ref Completed, generation);
                            }
                        }
                        continue;
                    }
                    Work.Reset();
                    if (!_batch.IsStopped && (Volatile.Read(ref Published) == Volatile.Read(ref Completed) ||
                        Volatile.Read(ref Published) != Volatile.Read(ref Dispatched))) Work.Wait(10, CancellationToken.None);
                }
            }
            finally
            {
                _tail = GC.GetAllocatedBytesForCurrentThread() - baseline;
                Volatile.Write(ref _tailObserved, 1);
            }
            return ValueTask.CompletedTask;
        }
        internal void RecoverEnded()
        {
            if (Volatile.Read(ref Ended) == 0) return;
            SynchronousReadBatchTicket ticket;
            lock (Gate) ticket = Ticket;
            long generation = (long)ticket.Generation;
            if (!ticket.IsValid || Volatile.Read(ref Dispatched) != generation || Volatile.Read(ref Completed) == generation) return;
            if (Volatile.Read(ref CoreCompleted) == generation)
            {
                // A failed hint/counter publication after Core completion still has authentic read-release evidence.
                Outcome = SynchronousLaneOutcome.Failed;
                Volatile.Write(ref Completed, generation);
                return;
            }
            // Only authentic post-invocation settlement reaches this recovery; never fabricate released-read evidence.
            if (Outcome.Status == SynchronousLaneStatus.Incomplete && Port.TryClaim(ticket) != SynchronousReadBatchClaim.Invalid)
            {
                Outcome = SynchronousLaneOutcome.Failed;
                if (Port.TryComplete(ticket)) Volatile.Write(ref Completed, generation);
            }
        }
    }
}

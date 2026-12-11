using Groundwork.Core;

namespace Groundwork.Jobs;

public sealed partial class JobScheduler
{
    private SynchronousJobBatch? _synchronousBatch;
    private JobHandlerId _firstResident, _secondResident;
    // Instance-local adversarial test hook; never changes the direct batch stop path.
    internal Task? CancellationPropagationTestGate { get; set; }

    public static JobScheduler CreateWithSynchronousBatch(WorldId world, JobSchedulerLimits limits,
        IJobExecutionAuthority authority, IJobInputSource inputs, IRuntimeOwnership ownership,
        IFaultReporter faults, TimeProvider clock, IReadOnlyDictionary<JobHandlerId, JobHandler> handlers,
        JobDispatchReservation? reservation, SynchronousReadBatchRegistration registration,
        ISynchronousJobBatchSource source, out SynchronousJobBatch batch)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(handlers);
        int declaredCount = handlers.Count;
        if ((uint)declaredCount > 2)
            throw new ArgumentException("The opt-in bootstrap profile admits at most two public handlers.", nameof(handlers));
        if (limits.Workers - (reservation?.Workers ?? 0) < 2 ||
            limits.QueuedJobs - (reservation?.QueueSlots ?? 0) < 2)
            throw new ArgumentException("Resident jobs require two ordinary slots after protected reservations.");
        if (reservation is not null && (reservation.ProtectedHandlers.IsDefaultOrEmpty ||
            reservation.ProtectedHandlers.Length > declaredCount))
            throw new ArgumentException("The opt-in protected profile must be a nonempty bounded public-handler subset.", nameof(reservation));
        var all = new Dictionary<JobHandlerId, JobHandler>(4);
        int actualCount = 0;
        foreach (var entry in handlers)
        {
            if (actualCount == 2 || entry.Key.Value == 0 || entry.Value is null ||
                entry.Key == registration.FirstResident || entry.Key == registration.SecondResident ||
                !all.TryAdd(entry.Key, entry.Value))
                throw new ArgumentException("Invalid, duplicate, reserved or oversized public handler profile.", nameof(handlers));
            ++actualCount;
        }
        if (actualCount != declaredCount)
            throw new ArgumentException("The public handler profile count changed during composition.", nameof(handlers));
        if (reservation is not null)
        {
            var protectedHandlers = reservation.ProtectedHandlers;
            for (int i = 0; i != protectedHandlers.Length; ++i)
                if (protectedHandlers[i].Value == 0 || !all.ContainsKey(protectedHandlers[i]) ||
                    i == 1 && protectedHandlers[0] == protectedHandlers[1])
                    throw new ArgumentException("Protected handlers must be distinct accepted public handlers.", nameof(reservation));
        }
        // Construct scheduler before transferring registration custody to the returned bundle.
        SynchronousJobBatch? created = null;
        all.Add(registration.FirstResident, (context, token) => created!.FirstHandler(context, token));
        all.Add(registration.SecondResident, (context, token) => created!.SecondHandler(context, token));
        var scheduler = new JobScheduler(world, limits, authority, inputs, ownership, faults, clock, all, reservation);
        created = new SynchronousJobBatch(scheduler, registration, source, clock);
        scheduler._firstResident = registration.FirstResident;
        scheduler._secondResident = registration.SecondResident;
        scheduler._synchronousBatch = created;
        batch = created;
        return scheduler;
    }
    private bool IsPrivateResident(JobHandlerId id) => _synchronousBatch is not null &&
        (id == _firstResident || id == _secondResident);
    internal JobAdmissionResult SubmitResident(JobSubmission submission, JobDispatchPhase phase) =>
        TrySubmitCore(submission, phase, true);

    private void ObserveResidentInvocation(Work work)
    {
        if (_synchronousBatch is null || !IsPrivateResident(work.Entry.HandlerId)) return;
        // This continuation observes the actual RunAsync return, including retention cleanup and removal.
        var observer = work.Invocation!.ContinueWith(static (_, state) =>
        {
            var observation = (ResidentInvocationObservation)state!;
            observation.Batch.InvocationEnded(observation.Work.Entry.Id,
                Volatile.Read(ref observation.Work.SettlementProved) != 0);
        }, new ResidentInvocationObservation(_synchronousBatch, work), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _synchronousBatch.SetObserver(work.Entry.Id, observer);
    }
    internal bool ResidentProbesQuiescent
    {
        get
        {
            lock (_gate)
                return !_admitting && !_dispatching && _stoppingQueued == 0 &&
                    !_running.Values.Any(work => IsPrivateResident(work.Entry.HandlerId)) &&
                    !_pending.Any(entry => IsPrivateResident(entry.HandlerId));
        }
    }
    internal void CancelResidentQueue()
    {
        Entry[] queued;
        lock (_gate)
        {
            queued = [.. _pending.Where(entry => IsPrivateResident(entry.HandlerId) && !_running.ContainsKey(entry.Id))];
            foreach (var entry in queued) _pending.Remove(entry);
            _stoppingQueued += queued.Length;
        }
        foreach (var entry in queued)
        {
            try
            {
                FinishQueued(entry);
                _synchronousBatch!.InvocationEnded(entry.Id, true);
            }
            finally { lock (_gate) { --_stoppingQueued; CheckQuiesced(); } }
        }
    }
    private sealed record ResidentInvocationObservation(SynchronousJobBatch Batch, Work Work);
}

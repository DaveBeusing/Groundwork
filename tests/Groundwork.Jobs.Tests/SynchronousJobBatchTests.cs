using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using Groundwork.Core;

namespace Groundwork.Jobs.Tests;

[TestClass]
public sealed class SynchronousJobBatchTests
{
    [TestMethod]
    public void PrivateHandlersRejectPublicSubmissionAndBootstrapIsOneUse() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source());
        var phase = fixture.OpenPhase();
        var descriptor = new JobSubmission(new(phase.Stamp.World, phase.Stamp.Tick, phase.Phase, 1, 0, 3),
            new(101), JobInputKind.None, JobResultKind.Commandless, [], [], [], [], [], default);
        Assert.AreEqual(JobAdmissionStatus.Closed, fixture.Scheduler.TrySubmit(descriptor, phase).Status);
        Assert.AreEqual(SynchronousBatchStartStatus.Started, fixture.Batch.TryStart(phase, fixture.Deadline));
        Assert.AreEqual(JobAdmissionStatus.InvalidDescriptor, fixture.Scheduler.TrySubmit(descriptor, phase).Status);
        Assert.AreEqual(SynchronousBatchStartStatus.Refused, fixture.Batch.TryStart(phase, fixture.Deadline));
        fixture.Ports.Publication.Phases.Close(phase);
    });

    [TestMethod]
    public void GenerationRangesAndOuterReadCleanupAreExact() => OnOwner(() =>
    {
        var source = new Source();
        using var fixture = new Fixture(source);
        fixture.Start();
        var cut = new SynchronousBatchCut(fixture.Stamp, Guid.NewGuid());
        SynchronousBatchCompletion cleanup = default;
        Assert.AreEqual(SynchronousBatchStatus.Succeeded, fixture.Batch.TryExecute(in cut, 65, fixture.Deadline, ref cleanup));
        Assert.IsTrue(cleanup.IsValid);
        Assert.IsFalse(fixture.Batch.TryDispose(), "An outer read still owns the admitted Core pin.");
        Assert.AreEqual(SynchronousBatchStatus.Cancelled, fixture.Batch.CompleteAfterOuterRead(ref cleanup, true));
        Assert.IsFalse(cleanup.IsValid);
        Assert.AreEqual(0, source.Requests[0].FirstDescriptor);
        Assert.AreEqual(64, source.Requests[0].Count);
        Assert.AreEqual(64, source.Requests[1].FirstDescriptor);
        Assert.AreEqual(1, source.Requests[1].Count);
        Assert.AreEqual(source.Requests[0].Generation, source.Requests[1].Generation);
        Assert.AreEqual(cut.CollisionIdentity, source.Requests[1].CollisionIdentity);
    });

    [TestMethod]
    public void ForeignCleanupCannotReleasePinAndRawPositiveControlIsObserved() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source());
        Assert.IsTrue(fixture.Batch.TryEnableAllocationPositiveControl());
        fixture.Start();
        var cut = new SynchronousBatchCut(fixture.Stamp, Guid.NewGuid());
        SynchronousBatchCompletion cleanup = default, foreign = default;
        Assert.AreEqual(SynchronousBatchStatus.Succeeded, fixture.Batch.TryExecute(in cut, 128, fixture.Deadline, ref cleanup));
        Assert.AreEqual(SynchronousBatchStatus.Invalid, fixture.Batch.CompleteAfterOuterRead(ref foreign, true));
        Assert.IsTrue(cleanup.IsValid);
        Assert.IsGreaterThanOrEqualTo(64L, fixture.Batch.ReadLaneObservation(0).AllocatedBytes);
        Assert.IsGreaterThanOrEqualTo(64L, fixture.Batch.ReadLaneObservation(1).AllocatedBytes);
        Assert.AreNotEqual(fixture.Batch.ReadLaneObservation(0).ManagedThreadId,
            fixture.Batch.ReadLaneObservation(1).ManagedThreadId);
        Assert.AreEqual(SynchronousBatchStatus.Succeeded, fixture.Batch.CompleteAfterOuterRead(ref cleanup, true));
        Assert.AreEqual(SynchronousBatchStatus.Invalid, fixture.Batch.CompleteAfterOuterRead(ref cleanup, true));
    });

    [TestMethod]
    public void ReleasedReadFailureDiscardsWholeBatch() => OnOwner(() =>
    {
        var original = new InvalidOperationException("kernel inside released read");
        using var fixture = new Fixture(new Source { FailureLane = 1, Failure = original });
        fixture.Start();
        var cut = new SynchronousBatchCut(fixture.Stamp, Guid.NewGuid());
        SynchronousBatchCompletion cleanup = default;
        Assert.AreEqual(SynchronousBatchStatus.Failed, fixture.Batch.TryExecute(in cut, 128, fixture.Deadline, ref cleanup));
        Assert.AreEqual(SynchronousBatchStatus.Cancelled, fixture.Batch.CompleteAfterOuterRead(ref cleanup, true));
        Assert.IsFalse(cleanup.IsValid);
        var report = ResidentHandle(fixture.Batch, 1).ExecutionCompletion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.AreEqual(JobExecutionStatus.Faulted, report.Status);
        Assert.AreSame(original, report.Failure!.Primary!.Exception.SourceException);
    });

    [TestMethod]
    public void StopWakesIdleResidentsAndFinalTailIsCaptured() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source());
        fixture.Start();
        fixture.Batch.RequestStop();
        fixture.Batch.StopAsync(fixture.Deadline).AsTask().GetAwaiter().GetResult();
        Assert.IsTrue(fixture.Batch.ReadLaneObservation(0).TailObserved);
        Assert.IsTrue(fixture.Batch.ReadLaneObservation(1).TailObserved);
        Assert.IsFalse(fixture.Batch.TryEnableAllocationPositiveControl());
    });

    [TestMethod]
    public void ProtectedReservationCannotBeConsumedByResidentBootstrap() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source(), createScheduler: false);
        var handlers = new Dictionary<JobHandlerId, JobHandler> { [new(5)] = static (_, _) => ValueTask.CompletedTask };
        Assert.ThrowsExactly<ArgumentException>(() => JobScheduler.CreateWithSynchronousBatch(fixture.World,
            new(2, 2), fixture.Ports.Publication.Execution, new NoInputs(), fixture.Ports.Ownership,
            fixture.Ports.Reporter, TimeProvider.System, handlers, new(1, 1, [new(5)]), fixture.Registration,
            new Source(), out _));
    });

    [TestMethod]
    public void PartialBootstrapCancelsAndJoinsTheAdmittedSubset() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source(), rejectSecond: true);
        var phase = fixture.OpenPhase();
        Assert.AreEqual(SynchronousBatchStartStatus.Refused, fixture.Batch.TryStart(phase, fixture.Deadline));
        Assert.IsTrue(fixture.Batch.TryDispose());
        Assert.AreEqual(0, fixture.Scheduler.ReadMetrics().OccupiedWorkerSlots);
        fixture.Ports.Publication.Phases.Close(phase);
    });

    [TestMethod]
    public void DirectStopDoesNotDependOnAsynchronousCancellationPropagation() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source());
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(JobScheduler).GetProperty("CancellationPropagationTestGate",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(fixture.Scheduler, blocked.Task);
        fixture.Start();
        try
        {
            fixture.Batch.RequestStop();
            var until = Environment.TickCount64 + 2000;
            while ((!fixture.Batch.ReadLaneObservation(0).TailObserved || !fixture.Batch.ReadLaneObservation(1).TailObserved) &&
                Environment.TickCount64 < until) Thread.Yield();
            Assert.IsTrue(fixture.Batch.ReadLaneObservation(0).TailObserved);
            Assert.IsTrue(fixture.Batch.ReadLaneObservation(1).TailObserved);
            Assert.IsFalse(fixture.Batch.TryDispose(), "Full invocation cancellation cleanup is still retained.");
        }
        finally { blocked.TrySetResult(); }
    });

    [TestMethod]
    public void MissingWorkAndCompletionHintsStillProcessExactGenerations() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source());
        fixture.Start();
        SetHook(fixture.Batch, "SuppressWorkSignalsTestHook", true);
        SetHook(fixture.Batch, "SuppressCompletionSignalsTestHook", true);
        ulong previous = 0;
        for (int i = 0; i != 3; ++i)
        {
            var cut = new SynchronousBatchCut(fixture.Stamp, Guid.NewGuid());
            SynchronousBatchCompletion cleanup = default;
            Assert.AreEqual(SynchronousBatchStatus.Succeeded, fixture.Batch.TryExecute(in cut, 127, fixture.Deadline, ref cleanup));
            Assert.IsGreaterThan(previous, cleanup.Generation);
            previous = cleanup.Generation;
            Assert.AreEqual(SynchronousBatchStatus.Succeeded, fixture.Batch.CompleteAfterOuterRead(ref cleanup, true));
        }
    });

    [TestMethod]
    public void BeforeClaimDeathIsRecoveredOnlyAfterAuthenticInvocationTail() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source());
        fixture.Start();
        SetHook(fixture.Batch, "BeforeResidentClaimTestHook", (Action<int>)(lane =>
        { if (lane == 0) throw new InvalidOperationException("before claim"); }));
        var cut = new SynchronousBatchCut(fixture.Stamp, Guid.NewGuid());
        SynchronousBatchCompletion cleanup = default;
        Assert.AreEqual(SynchronousBatchStatus.Failed, fixture.Batch.TryExecute(in cut, 128, fixture.Deadline, ref cleanup));
        Assert.AreEqual(SynchronousBatchStatus.Cancelled, fixture.Batch.CompleteAfterOuterRead(ref cleanup, false));
        Assert.IsFalse(cleanup.IsValid);
    });

    [TestMethod]
    public void PartialDispatchExceptionLeavesCleanupBeforeFalliblePublication() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source());
        fixture.Start();
        SetHook(fixture.Batch, "BeforeDispatchTestHook", (Action<int>)(lane =>
        { if (lane == 1) throw new InvalidOperationException("partial dispatch"); }));
        var cut = new SynchronousBatchCut(fixture.Stamp, Guid.NewGuid());
        SynchronousBatchCompletion cleanup = default;
        try
        {
            fixture.Batch.TryExecute(in cut, 128, fixture.Deadline, ref cleanup);
            Assert.Fail("Expected the injected dispatch exception.");
        }
        catch (InvalidOperationException exception) when (exception.Message == "partial dispatch") { }
        Assert.IsTrue(cleanup.IsValid);
        Assert.AreEqual(SynchronousBatchStatus.Cancelled, fixture.Batch.CompleteAfterOuterRead(ref cleanup, false));
        Assert.IsFalse(cleanup.IsValid);
    });

    [TestMethod]
    public void ProtectedOrdinaryJobRunsAlongsideBothResidentInvocations() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source(), protectedReservation: new(1, 1, [new(5)]));
        var phase = fixture.OpenPhase();
        Assert.AreEqual(SynchronousBatchStartStatus.Started, fixture.Batch.TryStart(phase, fixture.Deadline));
        var submission = new JobSubmission(new(phase.Stamp.World, phase.Stamp.Tick, phase.Phase, 1, 0, 3),
            new(5), JobInputKind.None, JobResultKind.Commandless, [], [], [], [], [], default);
        var accepted = fixture.Scheduler.TrySubmit(submission, phase);
        Assert.AreEqual(JobAdmissionStatus.Accepted, accepted.Status);
        using var handle = (IJobExecutionHandle)accepted.Handle!;
        fixture.Scheduler.DispatchReadyAsync(phase, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        Assert.AreEqual(JobExecutionStatus.Succeeded,
            handle.ExecutionCompletion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Status);
        Assert.AreEqual(2, fixture.Scheduler.ReadMetrics().OccupiedWorkerSlots);
        fixture.Ports.Publication.Phases.Close(phase);
    });

    [TestMethod]
    public void OptInHandlerProfileRejectsOverflowAndInconsistentEnumeration() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source(), createScheduler: false);
        JobHandler handler = static (_, _) => ValueTask.CompletedTask;
        var entries = new KeyValuePair<JobHandlerId, JobHandler>[] { new(new(1), handler), new(new(2), handler), new(new(3), handler) };
        foreach (var map in new IReadOnlyDictionary<JobHandlerId, JobHandler>[]
        {
            new HandlerMap(3, entries), new HandlerMap(1, entries), new HandlerMap(2, entries[..1]),
            new HandlerMap(2, [entries[0], entries[0]]), new HandlerMap(1, [new(new(101), handler)]),
            new HandlerMap(1, [new(default, handler)]),
        })
            Assert.ThrowsExactly<ArgumentException>(() => JobScheduler.CreateWithSynchronousBatch(fixture.World,
                new(8, 4), fixture.Ports.Publication.Execution, new NoInputs(), fixture.Ports.Ownership,
                fixture.Ports.Reporter, TimeProvider.System, map, null, fixture.Registration, new Source(), out _));
        // Profile restrictions apply only to the explicitly constructed experiment.
        _ = new JobScheduler(fixture.World, new(8, 4), fixture.Ports.Publication.Execution, new NoInputs(),
            fixture.Ports.Ownership, fixture.Ports.Reporter, TimeProvider.System, new HandlerMap(3, entries));
    });

    [TestMethod]
    public void OptInProtectedTransportIsBoundedDistinctAndPublicOnly() => OnOwner(() =>
    {
        using var fixture = new Fixture(new Source(), createScheduler: false);
        var handlers = new Dictionary<JobHandlerId, JobHandler>
        {
            [new(5)] = static (_, _) => ValueTask.CompletedTask,
            [new(6)] = static (_, _) => ValueTask.CompletedTask,
        };
        var oversized = ImmutableArray.CreateRange(Enumerable.Repeat(new JobHandlerId(5), 4096));
        foreach (var protectedHandlers in new ImmutableArray<JobHandlerId>[]
        {
            default, [], oversized, [new(5), new(5)], [new(101)], [default], [new(99)],
        })
            Assert.ThrowsExactly<ArgumentException>(() => JobScheduler.CreateWithSynchronousBatch(fixture.World,
                new(8, 4), fixture.Ports.Publication.Execution, new NoInputs(), fixture.Ports.Ownership,
                fixture.Ports.Reporter, TimeProvider.System, handlers, new(1, 1, protectedHandlers),
                fixture.Registration, new Source(), out _));
        // The ordinary scheduler retains its original transport and duplicate-handling semantics.
        _ = new JobScheduler(fixture.World, new(8, 4), fixture.Ports.Publication.Execution, new NoInputs(),
            fixture.Ports.Ownership, fixture.Ports.Reporter, TimeProvider.System, handlers, new(1, 1, oversized));
    });

    private sealed class HandlerMap(int count, KeyValuePair<JobHandlerId, JobHandler>[] entries)
        : IReadOnlyDictionary<JobHandlerId, JobHandler>
    {
        public int Count => count;
        public IEnumerable<JobHandlerId> Keys => entries.Select(entry => entry.Key);
        public IEnumerable<JobHandler> Values => entries.Select(entry => entry.Value);
        public JobHandler this[JobHandlerId key] => entries.First(entry => entry.Key == key).Value;
        public bool ContainsKey(JobHandlerId key) => entries.Any(entry => entry.Key == key);
        public bool TryGetValue(JobHandlerId key, out JobHandler value)
        {
            foreach (var entry in entries) if (entry.Key == key) { value = entry.Value; return true; }
            value = null!; return false;
        }
        public IEnumerator<KeyValuePair<JobHandlerId, JobHandler>> GetEnumerator() =>
            ((IEnumerable<KeyValuePair<JobHandlerId, JobHandler>>)entries).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static IJobExecutionHandle ResidentHandle(SynchronousJobBatch batch, int lane)
    {
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var lanes = (Array)typeof(SynchronousJobBatch).GetField("_lanes", flags)!.GetValue(batch)!;
        var state = lanes.GetValue(lane)!;
        return (IJobExecutionHandle)state.GetType().GetField("Handle", flags)!.GetValue(state)!;
    }
    private static void SetHook(object target, string name, object value) => target.GetType().GetProperty(name,
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(target, value);

    private static void OnOwner(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); } });
        thread.IsBackground = true;
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(15)), "Bounded owner test did not settle.");
        failure?.Throw();
    }
    private sealed class Source : ISynchronousJobBatchSource
    {
        internal readonly SynchronousLaneRequest[] Requests = new SynchronousLaneRequest[2];
        internal int FailureLane = -1;
        internal Exception? Failure;
        public SynchronousLaneOutcome ExecuteLane(in SynchronousLaneRequest request, ISynchronousBatchCancellation cancellation)
        {
            Requests[request.Lane] = request;
            return request.Lane == FailureLane ? Failure is { } failure ? SynchronousLaneOutcome.ReleasedFailure(failure) : SynchronousLaneOutcome.Failed :
                cancellation.IsCancellationRequested ? SynchronousLaneOutcome.Cancelled : SynchronousLaneOutcome.Succeeded;
        }
    }
    private sealed class Fixture : IDisposable
    {
        internal readonly RuntimeSafetyAuthority Runtime;
        internal readonly WorldId World;
        internal readonly WorldSafetyPorts Ports;
        internal readonly SynchronousReadBatchRegistration Registration;
        internal readonly JobScheduler Scheduler = null!;
        internal readonly SynchronousJobBatch Batch = null!;
        internal BarrierStamp Stamp;
        internal RuntimeDeadline Deadline => Ports.CreateBorrowedDrainDeadline();
        internal Fixture(ISynchronousJobBatchSource source, bool createScheduler = true, bool rejectSecond = false, JobDispatchReservation? protectedReservation = null)
        {
            var quota = new ResourceQuota(1, 64, new JobQuota(16, 4, 32, 24, 8, 16, 24, 131072, 131072, 131072),
                new DiagnosticQuota(1, 16384, 12, 32768, 4, 4, 64, 1024));
            var budget = new ProcessResourceBudget(new ProcessResourceLimits(1, quota));
            var reservation = budget.TryReserveRuntime(quota)!;
            Runtime = RuntimeSafetyAuthority.Create(TimeProvider.System,
                new RuntimeTimingLimits(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)), reservation);
            Assert.IsTrue(Runtime.TryAllocateWorldId(out World));
            // Runtime retains its own emergency summaries; the world receives the same
            // diagnostic slice used by the existing Core and ordinary Jobs fixtures.
            var worldQuota = quota with
            {
                Diagnostics = quota.Diagnostics with { EmergencyRecords = 9, EmergencyBytes = 28672 },
            };
            Ports = Runtime.OpenWorld(World, worldQuota, new ContinuePolicy(), new Root(World), new ScopePolicy(rejectSecond));
            Registration = Ports.Publication.Execution.TryRegisterSynchronousReadBatch(new(101), new(102))!;
            Assert.IsNotNull(Registration);
            if (createScheduler)
                Scheduler = JobScheduler.CreateWithSynchronousBatch(World, new(8, 4), Ports.Publication.Execution,
                    new NoInputs(), Ports.Ownership, Ports.Reporter, TimeProvider.System,
                    new Dictionary<JobHandlerId, JobHandler> { [new(5)] = static (_, _) => ValueTask.CompletedTask },
                    protectedReservation, Registration, source, out Batch);
        }
        internal JobDispatchPhase OpenPhase()
        {
            var publication = Ports.Publication;
            var request = new BarrierRequest(publication.Committed.Read().Stamp, 1, BarrierKind.BeginTick);
            Assert.AreEqual(BorrowDrainStatus.Drained,
                publication.Borrow.CloseAndDrainAsync(request, Deadline).AsTask().GetAwaiter().GetResult());
            var candidates = publication.Candidates.SealCandidates(request).Candidates!;
            var prepared = publication.Preparation.TryPrepare(new(candidates, publication.Committed.Read().Root, 0, []));
            Stamp = publication.Finalization.TryFinalize(prepared.Publication!).Stamp!.Value;
            return publication.Phases.TryOpen(Stamp, TickPhase.Base).Phase!;
        }
        internal void Start()
        {
            var phase = OpenPhase();
            Assert.AreEqual(SynchronousBatchStartStatus.Started, Batch.TryStart(phase, Deadline));
            Ports.Publication.Phases.Close(phase);
        }
        public void Dispose()
        {
            if (Batch is not null)
            {
                Batch.StopAsync(Deadline).AsTask().GetAwaiter().GetResult();
                var until = Environment.TickCount64 + 5000;
                while (!Batch.TryDispose() && Environment.TickCount64 < until) Thread.Yield();
                Assert.IsTrue(Batch.TryDispose());
            }
            else Assert.IsTrue(Registration.TryDispose());
            Runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
            Runtime.SettleStop();
        }
    }
    private sealed class NoInputs : IJobInputSource
    {
        public JobInputCapture TryCapture(in JobInputRequest request) => throw new AssertFailedException("Resident input must be None.");
    }
    private sealed record Root(WorldId World) : IWorldStateRoot;
    private sealed record Scope(ImmutableArray<ResourceKey> ReadScopes, ImmutableArray<ResourceKey> CommandScopes) : IAdmittedJobScope;
    private sealed class ScopePolicy(bool rejectSecond) : IJobScopePolicy
    {
        public JobScopeAdmission ValidateAdmission(JobSubmission submission, in CommittedWorldView world) =>
            rejectSecond && submission.Source.Ordinal == 2 ? new(JobScopeStatus.CapacityExceeded, null) :
            new(JobScopeStatus.Authorized, new Scope(submission.ReadScopes, submission.CommandScopes));
        public bool CanDispatch(IAdmittedJobScope scope, in CommittedWorldView world) => true;
        public JobScopeOverlap EvaluateOverlap(IAdmittedJobScope first, IAdmittedJobScope second, in CommittedWorldView world) => JobScopeOverlap.Independent;
    }
    private sealed class ContinuePolicy : IBarrierSupervisorPolicy
    {
        public ValueTask<SupervisorAction> DecideAsync(BarrierReviewRequest request, IFaultEvidenceReader evidence,
            CancellationToken cancellationToken) => ValueTask.FromResult(SupervisorAction.ContinueAtSafeBarrier);
    }
}

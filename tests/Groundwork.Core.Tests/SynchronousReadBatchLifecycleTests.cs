namespace Groundwork.Core.Tests;

public sealed partial class SynchronousReadBatchTests
{
    [TestMethod]
    public void LegacyDrainCannotCompleteUntilBothLanesJoinAndPinReleases() => OnOwner(() =>
    {
        using var f = new Fixture(values: false); var r = f.Registration; var ticket = f.Enter();
        Assert.IsTrue(r.Owner.TryMarkDispatched(ticket, 0));
        Assert.AreEqual(SynchronousReadBatchClaim.Claimed, r.FirstLane.TryClaim(ticket));
        var request = new BarrierRequest(f.Stamp, 1, BarrierKind.CommitResults);
        var pending = f.World.Publication.Borrow.CloseAndDrainAsync(request, f.World.CreateBorrowedDrainDeadline());
        Assert.IsFalse(pending.IsCompleted);
        Assert.IsFalse(r.Owner.IsCurrent(ticket));
        Assert.IsFalse(r.TryDispose());
        Assert.IsTrue(r.Owner.TryAbandonUndispatched(ticket, 1));
        Assert.AreEqual(SynchronousReadBatchRelease.NotQuiescent, r.Owner.TryRelease(ticket));
        Assert.IsFalse(pending.IsCompleted);
        Assert.IsTrue(r.FirstLane.TryComplete(ticket));
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCancelled, r.Owner.TryRelease(ticket));
        Assert.AreEqual(BorrowDrainStatus.Drained, pending.AsTask().GetAwaiter().GetResult());
        Assert.AreEqual(SynchronousReadBatchRelease.Invalid, r.Owner.TryRelease(ticket));
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RealWorldOrRuntimeStopRetainsPinUntilAuthenticatedTerminalCleanup(bool runtimeStop) => OnOwner(() =>
    {
        using var f = new Fixture(); var r = f.Registration; var ticket = f.Enter();
        Assert.IsTrue(r.Owner.TryMarkDispatched(ticket, 0));
        Assert.AreEqual(SynchronousReadBatchClaim.Claimed, r.FirstLane.TryClaim(ticket));
        if (runtimeStop) f.Runtime.Runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        else
        {
            var fault = new FaultObservation(FaultClass.Cancelled, FaultSeverity.Error, FaultSubsystem.Jobs,
                FaultOrigin.Primary, 900, f.Runtime.Clock.GetTimestamp(), new FaultContext(f.Stamp.World, f.Stamp.Tick, TickPhase.Base, null, null, null), [], []);
            Assert.AreEqual(FaultReportStatus.Recorded, f.World.Reporter.TryReport(in fault));
            Assert.AreEqual(DecisionApplication.Stopped,
                f.World.Coordinator.CompleteUnverified(f.World.State.Read().PendingFaultGeneration));
        }
        Assert.IsTrue(r.Owner.IsStopRequested);
        Assert.IsFalse(r.FirstLane.TryNotifyResidentSettled());
        Assert.IsFalse(r.TryDispose());
        Assert.AreEqual(SynchronousReadBatchRelease.NotQuiescent, r.Owner.TryRelease(ticket));
        Assert.IsTrue(r.FirstLane.TryComplete(ticket));
        Assert.IsTrue(r.Owner.TryAbandonUndispatched(ticket, 1));
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCancelled, r.Owner.TryRelease(ticket));
        Assert.AreEqual(ExecutionSettlementStatus.Stopped,
            f.World.Publication.Execution.TrySettle(new(f.FirstPermit!, JobExecutionStatus.Cancelled, [], [])));
        Assert.AreEqual(ExecutionSettlementStatus.Stopped,
            f.World.Publication.Execution.TrySettle(new(f.SecondPermit!, JobExecutionStatus.Cancelled, [], [])));
        Assert.IsTrue(r.FirstLane.TryNotifyResidentSettled());
        Assert.IsTrue(r.SecondLane.TryNotifyResidentSettled());
        Assert.IsFalse(r.TryDispose());
        f.First!.Dispose(); f.Second!.Dispose();
        Assert.IsTrue(r.TryDispose());
    });

    [TestMethod]
    public void ForeignAndDefaultDeadlinesRefuseWithoutConsumingGenerationOrClosingValidAdmission() => OnOwner(() =>
    {
        using var f = new Fixture(); using var foreign = new Fixture(); var r = f.Registration;
        Assert.AreEqual(SynchronousReadBatchAdmission.Invalid,
            r.Owner.TryEnter(f.Stamp, Guid.NewGuid(), default, out var missing));
        Assert.IsFalse(missing.IsValid);
        Assert.AreEqual(SynchronousReadBatchAdmission.Invalid,
            r.Owner.TryEnter(f.Stamp, Guid.NewGuid(), foreign.World.CreateBorrowedDrainDeadline(), out var wrongClock));
        Assert.IsFalse(wrongClock.IsValid);
        var ticket = f.Enter(); Assert.AreEqual(1UL, ticket.Generation);
        f.Quiesce(ticket);
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCurrent, r.Owner.TryRelease(ticket));
    });

    [TestMethod]
    public void ExistingCustomExecutionAuthorityDefaultsToNullRegistration()
    {
        IJobExecutionAuthority custom = new UnsupportedExecutionAuthority();
        Assert.IsNull(custom.TryRegisterSynchronousReadBatch(new(101), new(102)));
    }
    private sealed class UnsupportedExecutionAuthority : IJobExecutionAuthority
    {
        public JobAdmissionResult TryAdmit(JobId job, JobSubmission submission, JobDispatchPhase phase) => new(JobAdmissionStatus.Closed, null);
        public JobDispatchResult TryAuthorizeDispatch(JobId job, JobDispatchPhase phase) => new(JobDispatchStatus.Closed, null);
        public JobCancellationStatus RequestCancellation(JobId job) => JobCancellationStatus.Released;
        public ExecutionSettlementStatus TrySettle(JobExecutionCompletion completion) => ExecutionSettlementStatus.InvalidCompletion;
        public ExecutionSettlementStatus TrySettleFault(JobDispatchPermit permit, scoped in FaultObservation fault) => ExecutionSettlementStatus.InvalidCompletion;
    }

    [TestMethod]
    public void UnboundDispatchPolicyPinSurvivesCancellationAndHandleDisposal() => OnOwner(() =>
    {
        using var f = new Fixture(start: false);
        f.Stamp = CoreRuntimeFixture.AdvanceEmptyBarrierAsync(f.World, 1, BarrierKind.BeginTick).GetAwaiter().GetResult();
        f.Phase = f.World.Publication.Phases.TryOpen(f.Stamp, TickPhase.Base).Phase!;
        f.First = f.Admit(1, f.Registration.FirstResident);
        f.Policy.BlockDispatch = true;
        var pending = Task.Run(() => f.World.Publication.Execution.TryAuthorizeDispatch(f.First.Id, f.Phase));
        try
        {
            Assert.IsTrue(f.Policy.Entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(JobCancellationStatus.Requested, f.First.RequestCancellation());
            f.First.Dispose();
            Assert.IsFalse(f.Registration.TryDispose());
        }
        finally { f.Policy.Continue.Set(); }
        Assert.AreEqual(JobDispatchStatus.Closed, pending.GetAwaiter().GetResult().Status);
        Assert.IsTrue(f.Registration.TryDispose());
    });

    [TestMethod]
    public void OrdinaryDispatchPolicyPinsUseTheSameBorrowedQuotaAsBatchAdmission() => OnOwner(() =>
    {
        using var f = new Fixture(start: false); f.Start(TickPhase.Gameplay);
        f.Phase = f.World.Publication.Phases.TryOpen(f.Stamp, TickPhase.Base).Phase!;
        using var ordinary = f.Admit(3, new(500));
        f.Policy.BlockDispatch = true;
        var probes = new Task<JobDispatchResult>[4];
        for (int i = 0; i < probes.Length; i++)
        {
            var before = i;
            probes[i] = Task.Run(() => f.World.Publication.Execution.TryAuthorizeDispatch(ordinary.Id, f.Phase));
            if (!SpinWait.SpinUntil(() => Volatile.Read(ref f.Policy.DispatchEntries) > before, TimeSpan.FromSeconds(5)))
            { f.Policy.Continue.Set(); throw new TimeoutException("The dispatch policy probe did not acquire its quota pin."); }
        }
        try
        {
            f.World.Publication.Phases.Close(f.Phase);
            Assert.AreEqual(SynchronousReadBatchAdmission.CapacityExceeded,
                f.Registration.Owner.TryEnter(f.Stamp, Guid.NewGuid(), f.World.CreateBorrowedDrainDeadline(), out var denied));
            Assert.IsFalse(denied.IsValid);
        }
        finally { f.Policy.Continue.Set(); }
        foreach (var probe in probes) Assert.AreEqual(JobDispatchStatus.InvalidBarrier, probe.GetAwaiter().GetResult().Status);
        var ticket = f.Enter(); f.Quiesce(ticket);
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCurrent, f.Registration.Owner.TryRelease(ticket));
        Assert.AreEqual(JobCancellationStatus.Requested, ordinary.RequestCancellation());
    });
}

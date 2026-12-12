using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Groundwork.Core.Tests;

[TestClass]
public sealed partial class SynchronousReadBatchTests
{
    // The feature explicitly refuses ThreadPool owners; tests use a real owner thread.
    private static void OnOwner(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { test(); } catch (Exception ex) { error = ex; } });
        thread.Start(); Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(15)));
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private sealed class Fixture : IDisposable
    {
        internal readonly CoreRuntimeFixture Runtime;
        internal readonly WorldSafetyPorts World;
        internal readonly SynchronousReadBatchRegistration Registration;
        internal readonly ScopePolicy Policy;
        internal BarrierStamp Stamp;
        internal JobDispatchPhase? Phase;
        internal IJobHandle? First, Second;
        internal JobDispatchPermit? FirstPermit, SecondPermit;
        internal Fixture(bool start = true, bool values = true)
        {
            var quota = CoreRuntimeFixture.Quota;
            if (values)
            {
                var publication = new PublicationQuota(1, 16, quota.Jobs.ReceiptRecords, 0);
                quota = quota with { Publication = publication with { BackingBytes = PublicationStorageLayout.RequiredBackingBytes(publication, quota.Jobs) } };
            }
            Runtime = new(runtimeQuota: quota);
            Assert.IsTrue(Runtime.Runtime.TryAllocateWorldId(out var id));
            quota = quota with { Diagnostics = quota.Diagnostics with { EmergencyRecords = 9, EmergencyBytes = 28672 } };
            Policy = new();
            World = Runtime.Runtime.OpenWorld(id, quota, new ContinuePolicy(), new CoreRuntimeFixture.Root(id), Policy);
            Registration = World.Publication.Execution.TryRegisterSynchronousReadBatch(new(101), new(102))!;
            Assert.IsNotNull(Registration);
            if (start) Start();
        }
        internal void Start(TickPhase phase = TickPhase.Base)
        {
            Stamp = CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, 1, BarrierKind.BeginTick).GetAwaiter().GetResult();
            Phase = World.Publication.Phases.TryOpen(Stamp, phase).Phase;
            Assert.IsNotNull(Phase);
            First = Admit(1, Registration.FirstResident);
            Second = Admit(2, Registration.SecondResident);
            Assert.IsFalse(Registration.Owner.TryBindResidents(First.Id, Second.Id, new object()));
            FirstPermit = World.Publication.Execution.TryAuthorizeDispatch(First.Id, Phase).Permit;
            SecondPermit = World.Publication.Execution.TryAuthorizeDispatch(Second.Id, Phase).Permit;
            Assert.IsNotNull(FirstPermit); Assert.IsNotNull(SecondPermit);
            Assert.IsFalse(Registration.Owner.TryBindResidents(Second.Id, First.Id, new object()));
            Assert.IsTrue(Registration.Owner.TryBindResidents(First.Id, Second.Id, new object()));
            Assert.IsFalse(Registration.Owner.TryBindResidents(First.Id, Second.Id, new object()));
            World.Publication.Phases.Close(Phase);
        }
        internal IJobHandle Admit(ulong sequence, JobHandlerId handler, JobInputKind input = JobInputKind.None)
        {
            var descriptor = new JobSubmission(new(Stamp.World, Stamp.Tick, Phase!.Phase, 1, 0, sequence), handler,
                input, JobResultKind.Commandless, [], [], [], [], [], default);
            var admitted = World.Publication.Execution.TryAdmit(new(Stamp.World, sequence), descriptor, Phase!);
            Assert.AreEqual(JobAdmissionStatus.Accepted, admitted.Status);
            return admitted.Handle!;
        }
        internal SynchronousReadBatchTicket Enter()
        {
            Assert.AreEqual(SynchronousReadBatchAdmission.Admitted, Registration.Owner.TryEnter(Stamp, Guid.NewGuid(), World.CreateBorrowedDrainDeadline(), out var ticket));
            return ticket;
        }
        internal void Quiesce(SynchronousReadBatchTicket ticket)
        {
            Assert.IsTrue(Registration.Owner.TryAbandonUndispatched(ticket, 0));
            Assert.IsTrue(Registration.Owner.TryAbandonUndispatched(ticket, 1));
        }
        internal void Settle()
        {
            if (FirstPermit is not null)
            {
                World.Publication.Execution.TrySettle(new(FirstPermit, JobExecutionStatus.Succeeded, [], []));
                World.Publication.Execution.TrySettle(new(SecondPermit!, JobExecutionStatus.Succeeded, [], []));
            }
        }
        public void Dispose()
        {
            Registration.Owner.RequestStop();
            Settle();
            Registration.FirstLane.TryNotifyResidentSettled();
            Registration.SecondLane.TryNotifyResidentSettled();
            First?.Dispose(); Second?.Dispose();
            Registration.TryDispose();
            Runtime.Dispose();
            Policy.Dispose();
        }
    }
    private sealed record Scope(ImmutableArray<ResourceKey> ReadScopes, ImmutableArray<ResourceKey> CommandScopes) : IAdmittedJobScope;
    private sealed class ScopePolicy : IJobScopePolicy, IDisposable
    {
        internal readonly ManualResetEventSlim Entered = new(false), Continue = new(false);
        internal bool Block, BlockDispatch;
        internal int DispatchEntries;
        public void Dispose() { Entered.Dispose(); Continue.Dispose(); }
        public JobScopeAdmission ValidateAdmission(JobSubmission submission, in CommittedWorldView world)
        {
            if (Block) { Entered.Set(); if (!Continue.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); }
            return new(JobScopeStatus.Authorized, new Scope(submission.ReadScopes, submission.CommandScopes));
        }
        public bool CanDispatch(IAdmittedJobScope scope, in CommittedWorldView world)
        {
            if (BlockDispatch)
            {
                Interlocked.Increment(ref DispatchEntries); Entered.Set();
                if (!Continue.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            }
            return true;
        }
        public JobScopeOverlap EvaluateOverlap(IAdmittedJobScope first, IAdmittedJobScope second, in CommittedWorldView world) => JobScopeOverlap.Independent;
    }
    private sealed class ContinuePolicy : IBarrierSupervisorPolicy
    {
        public ValueTask<SupervisorAction> DecideAsync(BarrierReviewRequest request, IFaultEvidenceReader evidence, CancellationToken cancellationToken)
            => ValueTask.FromResult(SupervisorAction.ContinueAtSafeBarrier);
    }

    [TestMethod]
    public void PinBlocksValueDrainAndReleaseIsExactlyOnce() => OnOwner(() =>
    {
        using var f = new Fixture(); var r = f.Registration; var ticket = f.Enter();
        Assert.IsTrue(ticket.IsValid); Assert.AreEqual(1UL, ticket.Generation);
        var request = new BarrierRequest(f.Stamp, 1, BarrierKind.CommitResults);
        Assert.AreEqual(BorrowDrainStatus.AllocatingFallbackRequired, f.World.Publication.Borrow.CloseAndDrainAsync(request, f.World.CreateBorrowedDrainDeadline()).AsTask().GetAwaiter().GetResult());
        Assert.AreEqual(SynchronousReadBatchRelease.NotQuiescent, r.Owner.TryRelease(ticket));
        Assert.IsTrue(r.Owner.TryMarkDispatched(ticket, 0)); Assert.IsFalse(r.Owner.TryMarkDispatched(ticket, 0));
        Assert.IsFalse(r.Owner.TryAbandonUndispatched(ticket, 0));
        Assert.AreEqual(SynchronousReadBatchClaim.Claimed, r.FirstLane.TryClaim(ticket));
        Assert.AreEqual(SynchronousReadBatchClaim.Invalid, r.FirstLane.TryClaim(ticket));
        Assert.IsTrue(r.FirstLane.TryComplete(ticket)); Assert.IsFalse(r.FirstLane.TryComplete(ticket));
        Assert.IsTrue(r.Owner.TryAbandonUndispatched(ticket, 1));
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCurrent, r.Owner.TryRelease(ticket));
        Assert.AreEqual(SynchronousReadBatchRelease.Invalid, r.Owner.TryRelease(ticket));
        Assert.AreEqual(BorrowDrainStatus.Drained, f.World.Publication.Borrow.CloseAndDrainAsync(request, f.World.CreateBorrowedDrainDeadline()).AsTask().GetAwaiter().GetResult());
    });

    [TestMethod]
    public void StopWinsAfterProvisionalCurrentAndStillRequiresLaneAcknowledgement() => OnOwner(() =>
    {
        using var f = new Fixture(); var r = f.Registration; var ticket = f.Enter();
        Assert.IsTrue(r.Owner.TryMarkDispatched(ticket, 0)); Assert.IsTrue(r.Owner.IsCurrent(ticket));
        r.Owner.RequestStop();
        Assert.AreEqual(SynchronousReadBatchClaim.Cancelled, r.FirstLane.TryClaim(ticket));
        Assert.IsFalse(r.TryDispose());
        Assert.AreEqual(SynchronousReadBatchRelease.NotQuiescent, r.Owner.TryRelease(ticket));
        Assert.IsTrue(r.FirstLane.TryComplete(ticket)); Assert.IsTrue(r.Owner.TryAbandonUndispatched(ticket, 1));
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCancelled, r.Owner.TryRelease(ticket));
        Assert.IsFalse(r.FirstLane.TryNotifyResidentSettled());
        f.Settle();
        Assert.IsTrue(r.FirstLane.TryNotifyResidentSettled()); Assert.IsTrue(r.SecondLane.TryNotifyResidentSettled());
        Assert.IsFalse(r.TryDispose()); // ordinary private handles still own records
        f.First!.Dispose(); f.Second!.Dispose(); Assert.IsTrue(r.TryDispose());
        Assert.IsNull(f.World.Publication.Execution.TryRegisterSynchronousReadBatch(new(103), new(104)));
    });

    [TestMethod]
    public void ForeignDefaultStaleAndWrongOwnerCannotRelease() => OnOwner(() =>
    {
        using var f = new Fixture(); using var other = new Fixture();
        var first = f.Enter(); var foreign = other.Enter(); var r = f.Registration;
        Assert.AreEqual(SynchronousReadBatchClaim.Invalid, r.FirstLane.TryClaim(foreign));
        Assert.AreEqual(SynchronousReadBatchRelease.Invalid, r.Owner.TryRelease(default));
        Assert.IsFalse(r.Owner.TryMarkDispatched(first, -1)); Assert.IsFalse(r.Owner.TryMarkDispatched(first, 2));
        f.Quiesce(first);
        Assert.AreEqual(SynchronousReadBatchRelease.Invalid, Task.Run(() => r.Owner.TryRelease(first)).Result);
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCurrent, r.Owner.TryRelease(first));
        var second = f.Enter(); Assert.IsGreaterThan(first.Generation, second.Generation);
        Assert.AreEqual(SynchronousReadBatchRelease.Invalid, r.Owner.TryRelease(first));
        f.Quiesce(second); r.Owner.TryRelease(second);
        other.Quiesce(foreign); other.Registration.Owner.TryRelease(foreign);
    });

    [TestMethod]
    public void ExpiryAndGenerationExhaustionCloseAdmissionWithoutForgingRelease() => OnOwner(() =>
    {
        using var f = new Fixture(); var r = f.Registration; var ticket = f.Enter();
        f.Runtime.Clock.Advance(TimeSpan.FromSeconds(3));
        Assert.IsFalse(r.Owner.IsCurrent(ticket)); f.Quiesce(ticket);
        Assert.AreEqual(SynchronousReadBatchRelease.ReleasedCancelled, r.Owner.TryRelease(ticket));
        using var second = new Fixture();
        // Force only the internal counter boundary; all admission/release assertions exercise public authority.
        var fields = typeof(SynchronousReadBatchRegistration).GetField("Fields", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var block = fields.GetValue(second.Registration)!;
        block.GetType().GetField("Generation", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(block, ulong.MaxValue);
        fields.SetValue(second.Registration, block);
        Assert.AreEqual(SynchronousReadBatchAdmission.Closed, second.Registration.Owner.TryEnter(second.Stamp, Guid.NewGuid(), second.World.CreateBorrowedDrainDeadline(), out var exhausted));
        Assert.IsFalse(exhausted.IsValid); Assert.IsTrue(second.Registration.Owner.IsStopRequested);
    });

    [TestMethod]
    public void UnboundPolicyRaceRetainsBackingAndRejectsLatePrivateAdmission() => OnOwner(() =>
    {
        using var f = new Fixture(start: false);
        f.Stamp = CoreRuntimeFixture.AdvanceEmptyBarrierAsync(f.World, 1, BarrierKind.BeginTick).GetAwaiter().GetResult();
        f.Phase = f.World.Publication.Phases.TryOpen(f.Stamp, TickPhase.Base).Phase!;
        f.Policy.Block = true;
        var submission = new JobSubmission(new(f.Stamp.World, 1, TickPhase.Base, 1, 0, 1), f.Registration.FirstResident,
            JobInputKind.None, JobResultKind.Commandless, [], [], [], [], [], default);
        var pending = Task.Run(() => f.World.Publication.Execution.TryAdmit(new(f.Stamp.World, 1), submission, f.Phase));
        Assert.IsTrue(f.Policy.Entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.IsFalse(f.Registration.TryDispose());
        f.Policy.Continue.Set();
        Assert.AreEqual(JobAdmissionStatus.Closed, pending.Result.Status);
        Assert.IsTrue(f.Registration.TryDispose());
        Assert.AreEqual(JobAdmissionStatus.Closed, f.World.Publication.Execution.TryAdmit(new(f.Stamp.World, 2), submission, f.Phase).Status);
    });

    [TestMethod]
    public void RegistrationBytesCompeteWithOrdinaryJobsInsteadOfCreatingAnotherBudget() => OnOwner(() =>
    {
        using var f = new Fixture(start: false);
        f.Stamp = CoreRuntimeFixture.AdvanceEmptyBarrierAsync(f.World, 1, BarrierKind.BeginTick).GetAwaiter().GetResult();
        f.Phase = f.World.Publication.Phases.TryOpen(f.Stamp, TickPhase.Base).Phase!;
        var descriptor = new JobSubmission(new(f.Stamp.World, 1, TickPhase.Base, 1, 0, 1), new(500),
            JobInputKind.None, JobResultKind.Commandless, [], [], [], [], [], new(0, 0, 0, 32_769, 0));
        Assert.AreEqual(JobAdmissionStatus.CapacityExceeded,
            f.World.Publication.Execution.TryAdmit(new(f.Stamp.World, 1), descriptor, f.Phase).Status);
        using var accepted = f.World.Publication.Execution.TryAdmit(new(f.Stamp.World, 1), descriptor with
            { Budget = new(0, 0, 0, 32_768, 0) }, f.Phase).Handle;
        Assert.IsNotNull(accepted);
        var permit = f.World.Publication.Execution.TryAuthorizeDispatch(accepted.Id, f.Phase).Permit;
        Assert.IsNotNull(permit);
        Assert.AreEqual(ExecutionSettlementStatus.Settled,
            f.World.Publication.Execution.TrySettle(new(permit, JobExecutionStatus.Succeeded, [], [])));
    });
    [TestMethod]
    public void RegistrationIsCompositionOnlyAndRefusesInsufficientBudgets() => OnOwner(() =>
    {
        using var runtime = new CoreRuntimeFixture();
        var world = runtime.OpenWorld(jobs: CoreRuntimeFixture.Quota.Jobs with { DescriptorBytes = 36_864 });
        Assert.IsNull(world.Publication.Execution.TryRegisterSynchronousReadBatch(new(1), new(2)));
        using var f = new Fixture(start: false);
        Assert.IsNull(f.World.Publication.Execution.TryRegisterSynchronousReadBatch(new(103), new(104)));
        Assert.IsTrue(f.Registration.TryDispose());
        Assert.IsNull(f.World.Publication.Execution.TryRegisterSynchronousReadBatch(new(103), new(104)));
        using var later = new CoreRuntimeFixture(); var laterWorld = later.OpenWorld();
        var request = new BarrierRequest(laterWorld.Publication.Committed.Read().Stamp, 1, BarrierKind.BeginTick);
        Assert.AreEqual(BorrowDrainStatus.Drained, laterWorld.Publication.Borrow.CloseAndDrainAsync(request, laterWorld.CreateBorrowedDrainDeadline()).AsTask().GetAwaiter().GetResult());
        Assert.IsNull(laterWorld.Publication.Execution.TryRegisterSynchronousReadBatch(new(1), new(2)));
    });
}

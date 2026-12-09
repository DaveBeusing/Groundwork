using System.Collections.Immutable;
using System.Reflection;

namespace Groundwork.Core.Tests;

[TestClass]
public sealed class PublicationValueRuntimeTests
{
    private static readonly Guid Schema = new("717571be-8986-4bc7-94b6-c99212e03fae");
    private static ResourceQuota EnabledQuota()
    {
        var quota = CoreRuntimeFixture.Quota;
        var publication = new PublicationQuota(2, 256, quota.Jobs.ReceiptRecords, 0);
        return quota with { Publication = publication with { BackingBytes = PublicationStorageLayout.RequiredBackingBytes(publication, quota.Jobs) } };
    }
    private static ResourceQuota WorldQuota(ResourceQuota runtime) => runtime with
    {
        Diagnostics = runtime.Diagnostics with { EmergencyRecords = 9, EmergencyBytes = 28672 },
    };
    private sealed class Fixture : IDisposable
    {
        internal readonly CoreRuntimeFixture Runtime;
        internal readonly WorldSafetyPorts World;
        internal readonly PublicationParticipant Participant;
        internal readonly IWorldObserverState Observer;
        internal Fixture(int operations = 16)
        {
            var quota = EnabledQuota() with { OutstandingOperations = operations };
            Runtime = new(runtimeQuota: quota);
            Assert.IsTrue(Runtime.Runtime.TryAllocateWorldId(out var id));
            var worldQuota = WorldQuota(quota);
            World = Runtime.Runtime.OpenWorld(id, worldQuota, new ContinuePolicy(), new CoreRuntimeFixture.Root(id), new ScopePolicy());
            Assert.AreEqual(ParticipantRegistrationStatus.Registered,
                World.Publication.Participants!.TryRegister(new(Schema, 4, PublicationBarrierKinds.CommitResults), out var participant));
            Participant = participant!;
            Observer = new CoreRuntimeFixture.ObserverState(id, 1);
        }
        public void Dispose() => Runtime.Dispose();
    }
    private sealed class ContinuePolicy : IBarrierSupervisorPolicy
    {
        public ValueTask<SupervisorAction> DecideAsync(BarrierReviewRequest request, IFaultEvidenceReader evidence, CancellationToken cancellationToken) => ValueTask.FromResult(SupervisorAction.ContinueAtSafeBarrier);
    }
    private sealed record Scope(ImmutableArray<ResourceKey> ReadScopes, ImmutableArray<ResourceKey> CommandScopes) : IAdmittedJobScope;
    private sealed class ScopePolicy : IJobScopePolicy
    {
        public JobScopeAdmission ValidateAdmission(JobSubmission submission, in CommittedWorldView world) => new(JobScopeStatus.Authorized, new Scope(submission.ReadScopes, submission.CommandScopes));
        public bool CanDispatch(IAdmittedJobScope scope, in CommittedWorldView world) => true;
        public JobScopeOverlap EvaluateOverlap(IAdmittedJobScope first, IAdmittedJobScope second, in CommittedWorldView world) => JobScopeOverlap.Independent;
    }
    private static BorrowDrainStatus Drain(WorldPublicationPorts ports, BarrierRequest request, RuntimeDeadline deadline)
    {
        var pending = ports.Borrow.CloseAndDrainAsync(request, deadline);
        if (!pending.IsCompletedSuccessfully) throw new InvalidOperationException("The bounded synchronous profile unexpectedly yielded.");
        return pending.Result;
    }
    private static ValueCandidateSet Seal(Fixture fixture, ulong tick, BarrierKind kind)
    {
        var p = fixture.World.Publication;
        var request = new BarrierRequest(p.Committed.Read().Stamp, tick, kind);
        Assert.AreEqual(BorrowDrainStatus.Drained, Drain(p, request, fixture.World.CreateBorrowedDrainDeadline()));
        Assert.AreEqual(ValueCandidateSealStatus.Sealed, p.ValueCandidates!.SealCandidates(request, out var candidates));
        return candidates;
    }
    private static ValuePreparedPublication Prepare(Fixture fixture, ValueCandidateSet candidates)
    {
        var p = fixture.World.Publication;
        Assert.AreEqual(ValuePreparationStatus.Prepared, p.ValuePreparation!.TryPrepare(candidates, p.Committed.Read().Root,
            fixture.World.State.Read().PendingFaultGeneration, [], default, out var prepared));
        return prepared;
    }
    private static BarrierStamp Empty(Fixture fixture, ulong tick, BarrierKind kind)
    {
        var outcome = fixture.World.Publication.ValueFinalization!.TryFinalize(Prepare(fixture, Seal(fixture, tick, kind)));
        Assert.AreEqual(BarrierStatus.Unchanged, outcome.Status);
        return outcome.Stamp!.Value;
    }
    private static BarrierOutcome Commit(Fixture fixture, ulong tick, ulong sequence, ReadOnlySpan<byte> payload)
    {
        var p = fixture.World.Publication;
        var candidates = Seal(fixture, tick, BarrierKind.CommitResults);
        Assert.AreEqual(ParticipantStageStatus.Staged, p.ValuePreparation!.TryStage(candidates, fixture.Participant, sequence, p.Committed.Read().Stamp, payload));
        return p.ValueFinalization!.TryFinalize(Prepare(fixture, candidates));
    }
    private static void Observer(Fixture fixture, BarrierStamp stamp)
    {
        Assert.AreEqual(ObserverPublication.Published, fixture.World.Publication.Observer.TryPublish(new(stamp,
            fixture.World.State.Read().PendingFaultGeneration, fixture.Observer)));
    }

    [TestMethod]
    public void ParticipantCommitIsCoherentAndUnrelatedBeginDoesNotRelabel()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        Empty(f, 1, BarrierKind.BeginTick);
        var retainedRoot = p.Committed.Read().Root;
        var cut = p.TryReserveCommitResultsCut(1); Assert.IsNotNull(cut);
        var committed = Commit(f, 1, 1, [1, 2, 3, 4]);
        Assert.AreEqual(BarrierStatus.Committed, committed.Status);
        Assert.AreEqual(1UL, committed.Stamp!.Value.Revision);
        Assert.AreSame(retainedRoot, p.Committed.Read().Root);
        Assert.AreEqual(committed.Stamp, cut.Read()?.Stamp);
        Span<byte> bytes = stackalloc byte[4];
        Assert.AreEqual(ParticipantReadStatus.Read, p.CommittedParticipants!.TryRead(f.Participant, bytes, out int required, out var evidence));
        Assert.AreEqual(4, required); Assert.IsTrue(bytes.SequenceEqual((ReadOnlySpan<byte>)[1, 2, 3, 4]));
        Assert.AreEqual(committed.Stamp.Value, evidence.PublishedAt); Assert.AreEqual(1UL, evidence.Sequence);
        Observer(f, committed.Stamp.Value); Empty(f, 2, BarrierKind.BeginTick);
        Assert.AreEqual(ParticipantReadStatus.Read, p.CommittedParticipants.TryRead(f.Participant, bytes, out _, out var later));
        Assert.AreEqual(evidence.PublishedAt, later.PublishedAt); Assert.AreNotEqual(evidence.World.Stamp, later.World.Stamp);
        Assert.AreSame(retainedRoot, later.World.Root);
    }
    [TestMethod]
    public void ShortCopyWritesNothingAndOldCopiesRemainUnchanged()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        Empty(f, 1, BarrierKind.BeginTick); var outcome = Commit(f, 1, 1, [1, 2, 3, 4]);
        Span<byte> shortCopy = stackalloc byte[] { 99, 99 };
        Assert.AreEqual(ParticipantReadStatus.DestinationTooSmall, p.CommittedParticipants!.TryRead(f.Participant, shortCopy, out int required, out _));
        Assert.AreEqual(4, required); Assert.IsTrue(shortCopy.SequenceEqual((ReadOnlySpan<byte>)[99, 99]));
        Span<byte> old = stackalloc byte[4]; p.CommittedParticipants.TryRead(f.Participant, old, out _, out _);
        Observer(f, outcome.Stamp!.Value); Empty(f, 2, BarrierKind.BeginTick); Commit(f, 2, 2, [5, 6, 7, 8]);
        Assert.IsTrue(old.SequenceEqual((ReadOnlySpan<byte>)[1, 2, 3, 4]));
    }
    [TestMethod]
    public void ForeignDefaultConsumedAndMixedTicketsFailClosed()
    {
        using var f = new Fixture(); using var foreign = new Fixture(); var p = f.World.Publication;
        Empty(f, 1, BarrierKind.BeginTick); var candidates = Seal(f, 1, BarrierKind.CommitResults);
        Assert.AreEqual(ParticipantStageStatus.InvalidParticipant, p.ValuePreparation!.TryStage(candidates, foreign.Participant, 1, p.Committed.Read().Stamp, [1, 2, 3, 4]));
        Assert.AreEqual(ParticipantStageStatus.InvalidCandidate, p.ValuePreparation.TryStage(default, f.Participant, 1, p.Committed.Read().Stamp, [1, 2, 3, 4]));
        Assert.AreEqual(CandidateSealStatus.BusyBarrier, p.Candidates.SealCandidates(new(p.Committed.Read().Stamp, 1, BarrierKind.CommitResults)).Status);
        Assert.IsNull(p.TryReserveCommitResultsCut(1));
        var prepared = Prepare(f, candidates); p.ValueFinalization!.TryFinalize(prepared);
        Assert.AreEqual(BarrierStatus.Stopped, p.ValueFinalization.TryFinalize(prepared).Status);
        Assert.AreEqual(CandidateCopyStatus.InvalidCandidate, p.ValueCandidates!.CopyCandidates(candidates, [], out _));
    }
    [TestMethod]
    public void RevokedParticipantRejectsWholeTransactionAndConsumesSequence()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        Empty(f, 1, BarrierKind.BeginTick); var candidates = Seal(f, 1, BarrierKind.CommitResults);
        Assert.AreEqual(ParticipantStageStatus.Staged, p.ValuePreparation!.TryStage(candidates, f.Participant, 8, p.Committed.Read().Stamp, [1, 2, 3, 4]));
        var prepared = Prepare(f, candidates);
        Assert.IsTrue(p.ValuePreparation.Revoke(candidates, f.Participant));
        var rejected = p.ValueFinalization!.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Unchanged, rejected.Status);
        Assert.AreEqual(0UL, rejected.Stamp!.Value.Revision);
        Assert.AreEqual(ParticipantReadStatus.Unpublished, p.CommittedParticipants!.TryRead(f.Participant, new byte[4], out _, out _));
        Observer(f, rejected.Stamp.Value); Empty(f, 2, BarrierKind.BeginTick); candidates = Seal(f, 2, BarrierKind.CommitResults);
        Assert.AreEqual(ParticipantStageStatus.StaleSequence, p.ValuePreparation.TryStage(candidates, f.Participant, 8, p.Committed.Read().Stamp, [1, 2, 3, 4]));
    }
    [TestMethod]
    public void RegistrationFreezesAndPayloadBarrierDuplicateChecksAreAtomic()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        var begin = Seal(f, 1, BarrierKind.BeginTick);
        Assert.AreEqual(ParticipantRegistrationStatus.RegistrationClosed, p.Participants!.TryRegister(new(Schema, 4, PublicationBarrierKinds.BeginTick), out _));
        Assert.AreEqual(ParticipantStageStatus.WrongBarrier, p.ValuePreparation!.TryStage(begin, f.Participant, 1, p.Committed.Read().Stamp, [1, 2, 3, 4]));
        p.ValueFinalization!.TryFinalize(Prepare(f, begin));
        var candidates = Seal(f, 1, BarrierKind.CommitResults);
        Assert.AreEqual(ParticipantStageStatus.InvalidPayload, p.ValuePreparation.TryStage(candidates, f.Participant, 1, p.Committed.Read().Stamp, [1, 2]));
        Assert.AreEqual(ParticipantStageStatus.Staged, p.ValuePreparation.TryStage(candidates, f.Participant, 1, p.Committed.Read().Stamp, [1, 2, 3, 4]));
        Assert.AreEqual(ParticipantStageStatus.AlreadyStaged, p.ValuePreparation.TryStage(candidates, f.Participant, 2, p.Committed.Read().Stamp, [5, 6, 7, 8]));
    }
    [TestMethod]
    public void OperationSaturationRefusesBeforeClosureAndSameRequestDoesNotDoubleCharge()
    {
        using var f = new Fixture(1); var p = f.World.Publication;
        using var occupied = f.World.Ownership.TryTrack(new object()); Assert.IsNotNull(occupied);
        var request = new BarrierRequest(p.Committed.Read().Stamp, 1, BarrierKind.BeginTick);
        Assert.AreEqual(BorrowDrainStatus.CapacityExceeded, Drain(p, request, f.World.CreateBorrowedDrainDeadline()));
        Assert.IsFalse(p.BorrowEvidence.TryRead(request, out _)); occupied.Dispose();
        Assert.AreEqual(BorrowDrainStatus.Drained, Drain(p, request, f.World.CreateBorrowedDrainDeadline()));
        Assert.AreEqual(BorrowDrainStatus.Drained, Drain(p, request, f.World.CreateBorrowedDrainDeadline()));
        Assert.IsTrue(p.BorrowEvidence.TryRead(request, out var evidence)); Assert.IsTrue(evidence.OperationCreditHeld);
        Assert.AreEqual(BorrowDrainRoute.SynchronousValue, evidence.Route); Assert.IsNull(f.World.Ownership.TryTrack(new object()));
        Assert.AreEqual(ValueCandidateSealStatus.Sealed, p.ValueCandidates!.SealCandidates(request, out var candidates));
        p.ValueFinalization!.TryFinalize(Prepare(f, candidates));
        using var released = f.World.Ownership.TryTrack(new object()); Assert.IsNotNull(released);
        Assert.IsFalse(p.BorrowEvidence.TryRead(request, out _));
    }
    [TestMethod]
    public void RootGrantIsRequiredRevocableAndDoesNotMutateRetainedRoots()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        Empty(f, 1, BarrierKind.BeginTick); var old = p.Committed.Read().Root;
        var candidates = Seal(f, 1, BarrierKind.CommitResults); var next = new CoreRuntimeFixture.Root(old.World, 42);
        Assert.AreEqual(ValuePreparationStatus.InvalidCandidate, p.ValuePreparation!.TryPrepare(candidates, next, f.World.State.Read().PendingFaultGeneration, [], default, out _));
        Assert.AreEqual(ValueRootChangeStatus.Reserved, p.ValueRootChanges!.TryReserve(candidates, next, out var grant));
        Assert.AreEqual(ValuePreparationStatus.Prepared, p.ValuePreparation.TryPrepare(candidates, next, f.World.State.Read().PendingFaultGeneration, [], grant, out var prepared));
        p.ValueRootChanges.Revoke(grant);
        Assert.AreEqual(BarrierStatus.Unchanged, p.ValueFinalization!.TryFinalize(prepared).Status); Assert.AreSame(old, p.Committed.Read().Root);
    }
    [TestMethod]
    public void RevokingUnpreparedGrantReleasesItsSlotWithoutRejectingUnchangedRootRetry()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        Empty(f, 1, BarrierKind.BeginTick); var root = p.Committed.Read().Root;
        var candidates = Seal(f, 1, BarrierKind.CommitResults);
        Assert.AreEqual(ValueRootChangeStatus.Reserved, p.ValueRootChanges!.TryReserve(candidates, new CoreRuntimeFixture.Root(root.World, 42), out var grant));
        p.ValueRootChanges.Revoke(grant);
        Assert.AreEqual(ParticipantStageStatus.Staged, p.ValuePreparation!.TryStage(candidates, f.Participant, 1, p.Committed.Read().Stamp, [1, 2, 3, 4]));
        Assert.AreEqual(BarrierStatus.Committed, p.ValueFinalization!.TryFinalize(Prepare(f, candidates)).Status);
        Assert.AreSame(root, p.Committed.Read().Root);
    }
    [TestMethod]
    public void ReleasedBackingDetachesAndStaleCapabilitiesCannotReadIt()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        Empty(f, 1, BarrierKind.BeginTick); Commit(f, 1, 1, [1, 2, 3, 4]);
        var reader = p.CommittedParticipants!;
        f.Runtime.Runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        Assert.AreEqual(ShutdownSettlement.Released, f.Runtime.Runtime.SettleStop());
        Assert.AreEqual(ParticipantReadStatus.Stopped, reader.TryRead(f.Participant, new byte[4], out _, out _));
        var field = typeof(PublicationParticipant).GetField("Fields", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var handle = field.GetValue(f.Participant)!;
        var owner = handle.GetType().GetField("Owner", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(handle)!;
        Assert.IsNull(owner.GetType().GetField("_values", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));
    }
    [TestMethod]
    public void LayoutRejectsUnrepresentableShapesAndWorldMinimum()
    {
        var jobs = CoreRuntimeFixture.Quota.Jobs;
        Assert.AreEqual(0L, PublicationStorageLayout.RequiredBackingBytes(default, jobs));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PublicationStorageLayout.RequiredBackingBytes(new(1, 256, jobs.ReceiptRecords - 1, 0), jobs));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PublicationStorageLayout.RequiredBackingBytes(new(int.MaxValue, 256, jobs.ReceiptRecords, 0), jobs));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PublicationStorageLayout.RequiredBackingBytes(new(1, 256, int.MaxValue, 0), jobs));
        var runtimeQuota = EnabledQuota(); using var runtime = new CoreRuntimeFixture(runtimeQuota: runtimeQuota);
        var quota = WorldQuota(runtimeQuota);
        Assert.IsTrue(runtime.Runtime.TryAllocateWorldId(out var id));
        Assert.ThrowsExactly<ArgumentException>(() => runtime.Runtime.OpenWorld(id, quota with { Publication = quota.Publication with { BackingBytes = quota.Publication.BackingBytes - 1 } }, new ContinuePolicy(), new CoreRuntimeFixture.Root(id), new ScopePolicy()));
        var world = runtime.Runtime.OpenWorld(id, quota, new ContinuePolicy(), new CoreRuntimeFixture.Root(id), new ScopePolicy());
        Assert.IsNotNull(world.Publication.Participants);
    }
    [TestMethod]
    public void ConfiguredStructuralSetUsesCompleteOrderDeferredSettlementAndCancellationSnapshot()
    {
        using var f = new Fixture(); var p = f.World.Publication;
        var stamp = Empty(f, 1, BarrierKind.BeginTick);
        var opened = p.Phases.TryOpen(stamp, TickPhase.Base); Assert.IsNotNull(opened.Phase); var phase = opened.Phase;
        using var first = AdmitStructural(p, phase, 1, out var firstPermit);
        using var second = AdmitStructural(p, phase, 2, out var secondPermit);
        // Complete in reverse execution order; publication must still follow the complete source key.
        var secondBatch = CompleteCreate(p, secondPermit); var firstBatch = CompleteCreate(p, firstPermit);
        p.Phases.Close(phase);
        var candidates = Seal(f, 1, BarrierKind.CommitResults);
        var copy = new CandidateBatchValue[2];
        Assert.AreEqual(CandidateCopyStatus.DestinationTooSmall, p.ValueCandidates!.CopyCandidates(candidates, copy.AsSpan(0, 1), out int required)); Assert.AreEqual(2, required);
        Assert.AreEqual(CandidateCopyStatus.Copied, p.ValueCandidates.CopyCandidates(candidates, copy, out _));
        Assert.AreEqual(firstBatch, copy[0].Batch); Assert.AreEqual(secondBatch, copy[1].Batch);
        BatchDisposition[] defer = [new(secondBatch, BatchDispositionKind.Defer, BatchRejection.None), new(firstBatch, BatchDispositionKind.Defer, BatchRejection.None)];
        Assert.AreEqual(ValuePreparationStatus.InvalidCandidate, p.ValuePreparation!.TryPrepare(candidates, p.Committed.Read().Root, f.World.State.Read().PendingFaultGeneration,
            [defer[0], defer[0]], default, out _));
        Assert.AreEqual(ValuePreparationStatus.Prepared, p.ValuePreparation.TryPrepare(candidates, p.Committed.Read().Root, f.World.State.Read().PendingFaultGeneration, defer, default, out var prepared));
        var deferred = p.ValueFinalization!.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Unchanged, deferred.Status);
        Assert.AreEqual(JobCommitStatus.Pending, first.Observe().Commit);
        Observer(f, deferred.Stamp!.Value);
        candidates = Seal(f, 2, BarrierKind.BeginTick);
        Assert.AreEqual(CandidateCopyStatus.Copied, p.ValueCandidates.CopyCandidates(candidates, copy, out _));
        Assert.IsTrue(copy[0].Deferred && copy[1].Deferred);
        BatchDisposition[] commits = [new(firstBatch, BatchDispositionKind.Commit, BatchRejection.None), new(secondBatch, BatchDispositionKind.Commit, BatchRejection.None)];
        Assert.AreEqual(ValuePreparationStatus.Prepared, p.ValuePreparation.TryPrepare(candidates, p.Committed.Read().Root, f.World.State.Read().PendingFaultGeneration, commits, default, out prepared));
        Assert.AreEqual(JobCancellationStatus.Requested, first.RequestCancellation());
        var rejected = p.ValueFinalization.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Unchanged, rejected.Status);
        var receipts = new BatchReceipt[1]; Assert.AreEqual(1, first.CopyReceipts(receipts)); Assert.AreEqual(BatchReceiptStatus.Rejected, receipts[0].Status);
        Assert.AreEqual(1, second.CopyReceipts(receipts)); Assert.AreEqual(BatchReceiptStatus.Rejected, receipts[0].Status);
    }
    private static IJobHandle AdmitStructural(WorldPublicationPorts p, JobDispatchPhase phase, ulong ordinal, out JobDispatchPermit permit)
    {
        var source = new SourceKey(phase.Stamp.World, phase.Stamp.Tick, phase.Phase, 1, 0, ordinal);
        var submission = new JobSubmission(source, new(1), JobInputKind.None, JobResultKind.Commands, [], [],
            [new(phase.Stamp.World, default, new(ScopeKind.World, null, null))], [], [], new(1, 1, 0, 0, 0));
        var id = new JobId(phase.Stamp.World, ordinal);
        var admission = p.Execution.TryAdmit(id, submission, phase); Assert.AreEqual(JobAdmissionStatus.Accepted, admission.Status); Assert.IsNotNull(admission.Handle);
        var dispatched = p.Execution.TryAuthorizeDispatch(id, phase); Assert.AreEqual(JobDispatchStatus.Authorized, dispatched.Status); Assert.IsNotNull(dispatched.Permit);
        permit = dispatched.Permit; return admission.Handle;
    }
    private static BatchId CompleteCreate(WorldPublicationPorts p, JobDispatchPermit permit)
    {
        var batch = new BatchId(permit.Source, 1);
        var create = new JobCommand(1, 1, JobCommandKind.CreateEntity, new(CommandEntityKind.Provisional, null, 1), default, null, null, []);
        Assert.AreEqual(ExecutionSettlementStatus.Settled, p.Execution.TrySettle(new(permit, JobExecutionStatus.Succeeded, [new(batch, [create])], [])));
        return batch;
    }
    [TestMethod]
    public void OutstandingBorrowRequiresExplicitFallbackBeforeClosingAdmission()
    {
        using var f = new Fixture(); var p = f.World.Publication; var stamp = Empty(f, 1, BarrierKind.BeginTick);
        var opened = p.Phases.TryOpen(stamp, TickPhase.Base); Assert.IsNotNull(opened.Phase); var phase = opened.Phase;
        var id = new JobId(stamp.World, 1);
        var submission = new JobSubmission(new(stamp.World, stamp.Tick, phase.Phase, 1, 0, 1), new(1), JobInputKind.Borrowed, JobResultKind.Commandless,
            [], [new(stamp.World, new(1), new(ScopeKind.World, null, null))], [], [], [], new(0, 0, 0, 0, 0));
        var admitted = p.Execution.TryAdmit(id, submission, phase); Assert.IsNotNull(admitted.Handle); using var handle = admitted.Handle;
        var dispatched = p.Execution.TryAuthorizeDispatch(id, phase); Assert.IsNotNull(dispatched.Permit); var permit = dispatched.Permit;
        var captured = p.Capture.TryAcquire(permit); Assert.IsNotNull(captured.Lease); using var lease = captured.Lease;
        p.Phases.Close(phase); var request = new BarrierRequest(stamp, 1, BarrierKind.CommitResults);
        Assert.AreEqual(BorrowDrainStatus.AllocatingFallbackRequired, Drain(p, request, f.World.CreateBorrowedDrainDeadline()));
        Assert.IsFalse(p.BorrowEvidence.TryRead(request, out _));
        // The rejected fallback did not close the world phase admission.
        var reopened = p.Phases.TryOpen(stamp, TickPhase.Gameplay);
        // Base already ran, so its earlier phase remains invalid independently of drain admission.
        Assert.AreEqual(JobPhaseOpenStatus.InvalidPhase, reopened.Status);
        lease.Dispose();
        p.Execution.TrySettle(new(permit, JobExecutionStatus.Succeeded, [], []));
        var candidates = Seal(f, 1, BarrierKind.CommitResults); p.ValueFinalization!.TryFinalize(Prepare(f, candidates));
    }

    [TestMethod]
    public void WarmedFullEmptyWriterHasNoRawHeapAllocations()
    {
        using var f = new Fixture();
        Span<byte> payload = stackalloc byte[] { 1, 2, 3, 4 };
        for (ulong tick = 1; tick <= 256; tick++) Tick(f, tick, payload);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (ulong tick = 257; tick <= 1280; tick++) Tick(f, tick, payload);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocated);
        before = GC.GetAllocatedBytesForCurrentThread(); var positive = new byte[64]; GC.KeepAlive(positive);
        Assert.IsGreaterThan(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }
    private static void Tick(Fixture f, ulong tick, ReadOnlySpan<byte> payload)
    {
        // No assertions or per-tick observer/root creation in the measured writer itself.
        var p = f.World.Publication;
        for (int kind = 1; kind <= 2; kind++)
        {
            var view = p.Committed.Read(); var request = new BarrierRequest(view.Stamp, tick, (BarrierKind)kind);
            if (Drain(p, request, f.World.CreateBorrowedDrainDeadline()) != BorrowDrainStatus.Drained) throw new InvalidOperationException();
            if (p.ValueCandidates!.SealCandidates(request, out var candidates) != ValueCandidateSealStatus.Sealed) throw new InvalidOperationException();
            if (kind == 2 && p.ValuePreparation!.TryStage(candidates, f.Participant, tick, view.Stamp, payload) != ParticipantStageStatus.Staged) throw new InvalidOperationException();
            if (p.ValuePreparation!.TryPrepare(candidates, view.Root, f.World.State.Read().PendingFaultGeneration, [], default, out var prepared) != ValuePreparationStatus.Prepared) throw new InvalidOperationException();
            var outcome = p.ValueFinalization!.TryFinalize(prepared);
            if (outcome.Stamp is not { } stamp) throw new InvalidOperationException();
            if (kind == 2 && p.Observer.TryPublish(new(stamp, f.World.State.Read().PendingFaultGeneration, f.Observer)) != ObserverPublication.Published) throw new InvalidOperationException();
        }
    }
}

using System.Collections.Immutable;

namespace Groundwork.Core;

[Flags]
public enum PublicationBarrierKinds : byte { BeginTick = 1, CommitResults = 2 }
public enum ParticipantRegistrationStatus : byte { Registered = 1, Disabled, InvalidDescriptor, CapacityExceeded, RegistrationClosed, Stopped }
public enum ValueCandidateSealStatus : byte { Sealed = 1, Disabled, BusyBarrier, InvalidBarrier, CapacityExceeded, Stopped }
public enum CandidateCopyStatus : byte { Copied = 1, DestinationTooSmall, InvalidCandidate, Stopped }
public enum ValueRootChangeStatus : byte { Reserved = 1, InvalidCandidate, InvalidRoot, AlreadyReserved, Stopped }
public enum ParticipantStageStatus : byte { Staged = 1, InvalidParticipant, InvalidCandidate, WrongBarrier, InvalidPayload, StaleSequence, SequenceExhausted, AlreadyStaged, CapacityExceeded, Stopped }
public enum ValuePreparationStatus : byte { Prepared = 1, InvalidCandidate, CapacityExceeded, Stopped }
public enum ParticipantReadStatus : byte { Read = 1, Unpublished, DestinationTooSmall, InvalidParticipant, Stopped }
public enum BorrowDrainRoute : byte { SynchronousValue = 1, AllocatingLegacyAsync }
public readonly record struct BorrowDrainEvidence(BarrierRequest Request, ulong Cycle, BorrowDrainRoute Route, bool OperationCreditHeld);
public interface IBorrowDrainEvidenceSource { bool TryRead(in BarrierRequest request, out BorrowDrainEvidence evidence); }

public sealed class PublicationParticipant
{
    internal readonly ParticipantHandleFields Fields;
    internal PublicationParticipant(WorldPublicationAuthority owner, int slot) => Fields = new() { Owner = owner, Slot = slot, Generation = 1 };
}
public readonly struct ValueCandidateSet
{
    internal readonly WorldPublicationAuthority? Owner;
    internal readonly ulong Cycle;
    internal readonly ulong Stage;
    internal ValueCandidateSet(WorldPublicationAuthority owner, ulong cycle, ulong stage) => (Owner, Cycle, Stage) = (owner, cycle, stage);
    public bool IsValid => Owner is not null && Cycle != 0 && Stage != 0;
}
public readonly struct ValueRootChangePermit
{
    internal readonly WorldPublicationAuthority? Owner;
    internal readonly ulong Cycle;
    internal readonly ulong Grant;
    internal ValueRootChangePermit(WorldPublicationAuthority owner, ulong cycle, ulong grant) => (Owner, Cycle, Grant) = (owner, cycle, grant);
    public bool IsValid => Owner is not null && Cycle != 0 && Grant != 0;
}
public readonly struct ValuePreparedPublication
{
    internal readonly WorldPublicationAuthority? Owner;
    internal readonly ulong Cycle;
    internal readonly ulong Stage;
    internal ValuePreparedPublication(WorldPublicationAuthority owner, ulong cycle, ulong stage) => (Owner, Cycle, Stage) = (owner, cycle, stage);
    public bool IsValid => Owner is not null && Cycle != 0 && Stage != 0;
}
public readonly record struct CandidateBatchValue(JobDispatchPermit Permit, BatchId Batch, ulong CancellationGeneration, bool Deferred, ImmutableArray<JobCommand> Commands);
public readonly record struct CommittedParticipantCut(CommittedWorldView World, Guid Schema, ulong Sequence, BarrierStamp Source, BarrierStamp PublishedAt);
public readonly record struct ParticipantRegistration(Guid Schema, int PayloadBytes, PublicationBarrierKinds Barriers);
public interface IPublicationParticipantRegistry { ParticipantRegistrationStatus TryRegister(in ParticipantRegistration descriptor, out PublicationParticipant? participant); }
public interface IValueJobPublicationSource
{
    ValueCandidateSealStatus SealCandidates(in BarrierRequest request, out ValueCandidateSet candidates);
    CandidateCopyStatus CopyCandidates(ValueCandidateSet candidates, Span<CandidateBatchValue> destination, out int required);
}
public interface IValueRootChangeAuthority
{
    ValueRootChangeStatus TryReserve(ValueCandidateSet candidates, IWorldStateRoot nextRoot, out ValueRootChangePermit permit);
    void Revoke(ValueRootChangePermit permit);
}
public interface IValueBarrierPreparationSource
{
    ParticipantStageStatus TryStage(ValueCandidateSet candidates, PublicationParticipant participant, ulong sequence, BarrierStamp source, ReadOnlySpan<byte> payload);
    bool Revoke(ValueCandidateSet candidates, PublicationParticipant participant);
    ValuePreparationStatus TryPrepare(ValueCandidateSet candidates, IWorldStateRoot nextRoot, ulong expectedSafetyGeneration, ReadOnlySpan<BatchDisposition> dispositions, ValueRootChangePermit rootChange, out ValuePreparedPublication publication);
}
public interface IValueBarrierPublicationAuthority
{
    BarrierOutcome TryFinalize(ValuePreparedPublication publication);
    BarrierAbortStatus TryAbort(ValueCandidateSet candidates, BarrierAbortReason reason);
}
public interface ICommittedParticipantSource
{
    ParticipantReadStatus TryRead(PublicationParticipant participant, Span<byte> destination, out int required, out CommittedParticipantCut cut);
}

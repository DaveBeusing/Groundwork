using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Groundwork.Core;

[InlineArray(256)]
internal struct Payload256 { private byte _element0; }
[StructLayout(LayoutKind.Sequential)]
internal struct ParticipantHandleFields { internal WorldPublicationAuthority Owner; internal int Slot; internal ulong Generation; }
[StructLayout(LayoutKind.Sequential)]
internal struct ParticipantSlotLayout
{
    internal PublicationParticipant Capability;
    internal Guid Schema;
    internal int PayloadBytes;
    internal PublicationBarrierKinds Barriers;
    internal byte Flags;
    internal ulong Generation;
    internal ulong LastAcceptedSequence;
    internal ulong CurrentSequence;
    internal BarrierStamp CurrentSource;
    internal BarrierStamp PublishedAt;
    internal Payload256 Current;
    internal ulong StagedSequence;
    internal BarrierStamp StagedSource;
    internal Payload256 Staged;
}
[StructLayout(LayoutKind.Sequential)]
internal struct DispositionMapEntry { internal BatchId Key; internal ulong Cycle; internal int SelectedIndex; }
[StructLayout(LayoutKind.Sequential)]
internal readonly struct CoreOperationTicket
{
    internal readonly OwnershipScope? Scope;
    internal readonly ulong Generation;
    internal readonly byte Kind;
    internal CoreOperationTicket(OwnershipScope scope, ulong generation, byte kind) => (Scope, Generation, Kind) = (scope, generation, kind);
    internal bool IsValid => Scope is not null && Generation != 0;
}
[StructLayout(LayoutKind.Sequential)]
internal struct OwnershipPublicationFields
{
    internal object? RetainedOwner;
    internal ulong InlineGeneration;
    internal ulong AdmissionGeneration;
    internal uint Flags;
}
[StructLayout(LayoutKind.Sequential)]
internal struct SynchronousDrainFields
{
    internal BarrierRequest Request;
    internal RuntimeDeadline Deadline;
    internal CoreOperationTicket Operation;
    internal ulong Cycle;
    internal BorrowDrainStatus Result;
    internal uint Flags;
}
[StructLayout(LayoutKind.Sequential)]
internal struct OwnerReferenceFields { internal WorldPublicationAuthority Owner; }
[StructLayout(LayoutKind.Sequential)]
internal struct PublicationControlFields
{
    internal WorldPublicationAuthority Owner;
    internal PublicationQuota Quota;
    internal ParticipantSlotLayout[] Participants;
    internal WorldPublicationAuthority.BatchRecord?[] SelectedBatches;
    internal CandidateBatchValue[] Candidates;
    internal BatchDisposition[] Dispositions;
    internal int[] Sort;
    internal DispositionMapEntry[] Map;
    internal IPublicationParticipantRegistry Registry;
    internal IValueJobPublicationSource CandidatePort;
    internal IValueRootChangeAuthority RootPort;
    internal IValueBarrierPreparationSource Preparation;
    internal IValueBarrierPublicationAuthority Finalization;
    internal ICommittedParticipantSource Committed;
    internal ulong Cycle;
    internal ulong StageGeneration;
    internal ulong RootGrantGeneration;
    internal uint Flags;
    internal int Registered;
    internal int Selected;
    internal int Staged;
    internal BarrierRequest Request;
    internal ulong ExpectedSafetyGeneration;
    internal IWorldStateRoot? NextRoot;
    internal SynchronousDrainFields Drain;
}
internal sealed class PublicationValueStorage
{
    internal PublicationControlFields Fields;
    internal PublicationValueStorage(WorldPublicationAuthority owner, PublicationQuota quota, JobQuota jobs)
    {
        _ = PublicationStorageLayout.RequiredBackingBytes(in quota, in jobs);
        Fields.Owner = owner;
        Fields.Quota = quota;
        Fields.Participants = new ParticipantSlotLayout[quota.Participants];
        Fields.SelectedBatches = new WorldPublicationAuthority.BatchRecord?[quota.CandidateBatches];
        Fields.Candidates = new CandidateBatchValue[quota.CandidateBatches];
        Fields.Dispositions = new BatchDisposition[quota.CandidateBatches];
        Fields.Sort = new int[quota.CandidateBatches];
        Fields.Map = new DispositionMapEntry[PublicationStorageLayout.MapLength(quota.CandidateBatches)];
        Fields.Registry = new ValueRegistryPort(owner);
        Fields.CandidatePort = new ValueCandidatePort(owner);
        Fields.RootPort = new ValueRootPort(owner);
        Fields.Preparation = new ValuePreparationPort(owner);
        Fields.Finalization = new ValueFinalizationPort(owner);
        Fields.Committed = new ValueCommittedPort(owner);
        for (int i = 0; i < Fields.Participants.Length; i++)
        {
            Fields.Participants[i].Capability = new PublicationParticipant(owner, i);
            Fields.Participants[i].Generation = 1;
        }
    }
}

/// <summary>Checked reservation for the fixed, reviewed 64-bit publication-value backing.</summary>
public static class PublicationStorageLayout
{
    private static long Align(long bytes) => checked((bytes + 7) & ~7L);
    private static long ObjectBytes<T>() => Align(checked(32L + Unsafe.SizeOf<T>()));
    private static long ArrayBytes(int count, int size)
    {
        if (count < 0 || count > Array.MaxLength) throw new ArgumentOutOfRangeException(nameof(count));
        long bytes = checked(32L + checked((long)count * size));
        bytes = Align(bytes);
        if (bytes > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(count));
        return bytes;
    }
    internal static int MapLength(int candidates)
    {
        long required = checked(2L * candidates);
        long length = 1;
        while (length < required) length = checked(length * 2);
        if (length > int.MaxValue || length > Array.MaxLength) throw new ArgumentOutOfRangeException(nameof(candidates));
        return (int)length;
    }
    public static long RequiredBackingBytes(in PublicationQuota quota, in JobQuota jobs)
    {
        if (quota == default) return 0;
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Publication values require the reviewed 64-bit layout.");
        if (quota.Participants <= 0 || quota.CandidateBatches <= 0 || quota.MaximumPayloadBytes is <= 0 or > 256 || quota.BackingBytes < 0 ||
            jobs.ReceiptRecords <= 0 || quota.CandidateBatches < jobs.ReceiptRecords)
            throw new ArgumentOutOfRangeException(nameof(quota));
        int map = MapLength(quota.CandidateBatches);
        return checked(IntPtr.Size + Align(Unsafe.SizeOf<OwnershipPublicationFields>()) + ObjectBytes<PublicationControlFields>() +
            6L * ObjectBytes<OwnerReferenceFields>() + (long)quota.Participants * ObjectBytes<ParticipantHandleFields>() +
            ArrayBytes(quota.Participants, Unsafe.SizeOf<ParticipantSlotLayout>()) + ArrayBytes(quota.CandidateBatches, IntPtr.Size) +
            ArrayBytes(quota.CandidateBatches, Unsafe.SizeOf<CandidateBatchValue>()) + ArrayBytes(quota.CandidateBatches, Unsafe.SizeOf<BatchDisposition>()) +
            ArrayBytes(quota.CandidateBatches, sizeof(int)) + ArrayBytes(map, Unsafe.SizeOf<DispositionMapEntry>()));
    }
}

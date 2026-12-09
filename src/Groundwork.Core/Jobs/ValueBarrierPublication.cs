namespace Groundwork.Core;

internal sealed partial class WorldPublicationAuthority
{
    private const uint RegistrationFrozen = 1, ValueSealed = 2, ValuePrepared = 4, RootReserved = 8, RootRevoked = 16;
    private const byte Registered = 1, CurrentPresent = 2, Staged = 4, ParticipantRevoked = 8;
    internal IPublicationParticipantRegistry? ValueRegistry => _values?.Fields.Registry;
    internal IValueJobPublicationSource? ValueCandidates => _values?.Fields.CandidatePort;
    internal IValueRootChangeAuthority? ValueRootChanges => _values?.Fields.RootPort;
    internal IValueBarrierPreparationSource? ValuePreparation => _values?.Fields.Preparation;
    internal IValueBarrierPublicationAuthority? ValueFinalization => _values?.Fields.Finalization;
    internal ICommittedParticipantSource? CommittedParticipants => _values?.Fields.Committed;
    private bool HasClosedDrain => _drain is not null || _values is { Fields.Drain.Flags: not 0 };
    private bool HasValueCandidates => _values is { } storage && (storage.Fields.Flags & ValueSealed) != 0;
    private bool ValidValue(ValueCandidateSet ticket) => !_control.IsTerminal && _values is { } storage &&
        ReferenceEquals(ticket.Owner, this) && ticket.Cycle == storage.Fields.Cycle && ticket.Stage == storage.Fields.StageGeneration &&
        (storage.Fields.Flags & ValueSealed) != 0;
    private bool ValidParticipant(PublicationParticipant? participant, out int index)
    {
        index = participant?.Fields.Slot ?? -1;
        return participant is not null && ReferenceEquals(participant.Fields.Owner, this) && _values is { } storage &&
            (uint)index < (uint)storage.Fields.Registered && ReferenceEquals(storage.Fields.Participants[index].Capability, participant) &&
            participant.Fields.Generation == storage.Fields.Participants[index].Generation && (storage.Fields.Participants[index].Flags & Registered) != 0;
    }
    internal ParticipantRegistrationStatus RegisterParticipant(in ParticipantRegistration descriptor, out PublicationParticipant? participant)
    {
        lock (_control.Gate)
        {
            participant = null;
            if (_control.IsTerminal) return ParticipantRegistrationStatus.Stopped;
            if (_values is not { } storage) return ParticipantRegistrationStatus.Disabled;
            ref var f = ref storage.Fields;
            if ((f.Flags & RegistrationFrozen) != 0) return ParticipantRegistrationStatus.RegistrationClosed;
            if (descriptor.Schema == Guid.Empty || descriptor.PayloadBytes <= 0 || descriptor.PayloadBytes > f.Quota.MaximumPayloadBytes ||
                descriptor.Barriers == 0 || (descriptor.Barriers & ~(PublicationBarrierKinds.BeginTick | PublicationBarrierKinds.CommitResults)) != 0)
                return ParticipantRegistrationStatus.InvalidDescriptor;
            if (f.Registered == f.Participants.Length) return ParticipantRegistrationStatus.CapacityExceeded;
            ref var row = ref f.Participants[f.Registered++];
            row.Schema = descriptor.Schema; row.PayloadBytes = descriptor.PayloadBytes; row.Barriers = descriptor.Barriers; row.Flags = Registered;
            participant = row.Capability;
            return ParticipantRegistrationStatus.Registered;
        }
    }
    internal ValueCandidateSealStatus SealValueCandidates(in BarrierRequest request, out ValueCandidateSet candidates)
    {
        lock (_control.Gate)
        {
            candidates = default;
            if (_control.IsTerminal) return ValueCandidateSealStatus.Stopped;
            if (_values is not { } storage) return ValueCandidateSealStatus.Disabled;
            ref var f = ref storage.Fields;
            if (HasValueCandidates || _candidates is not null || _borrowed != 0 || _phase is not null) return ValueCandidateSealStatus.BusyBarrier;
            if (!DrainReady(request) || !IsNextBarrier(request)) return ValueCandidateSealStatus.InvalidBarrier;
            if (_stamp.Epoch == ulong.MaxValue || f.StageGeneration == ulong.MaxValue) { _control.StopWorld(); return ValueCandidateSealStatus.Stopped; }
            int count = 0;
            bool deferred = request.Kind == BarrierKind.BeginTick;
            foreach (var job in _jobs.Values)
                foreach (var batch in job.Batches)
                    if (batch.Receipt is null && batch.Deferred == deferred)
                    {
                        if (count == f.SelectedBatches.Length) { Array.Clear(f.SelectedBatches, 0, count); return ValueCandidateSealStatus.CapacityExceeded; }
                        f.SelectedBatches[count] = batch;
                        f.Sort[count] = count;
                        count++;
                    }
            // In-place heapsort on the bounded index scratch, with a complete unique source key.
            for (int i = count / 2 - 1; i >= 0; i--) SiftSort(ref f, i, count);
            for (int end = count - 1; end > 0; end--)
            {
                (f.Sort[0], f.Sort[end]) = (f.Sort[end], f.Sort[0]);
                SiftSort(ref f, 0, end);
            }
            for (int i = 0; i < count; i++)
            {
                var batch = f.SelectedBatches[f.Sort[i]]!;
                f.Candidates[i] = new(batch.Permit, batch.Id, _jobs[batch.Permit.Job].CancellationRequested ? 1UL : 0UL, batch.Deferred, batch.Commands);
                batch.Selected = true;
            }
            f.Selected = count; f.Staged = 0; f.Request = request; f.StageGeneration++;
            f.Flags |= ValueSealed;
            candidates = new(this, f.Cycle, f.StageGeneration);
            return ValueCandidateSealStatus.Sealed;
        }
    }
    private static void SiftSort(ref PublicationControlFields f, int root, int length)
    {
        while (root < length / 2)
        {
            int child = root * 2 + 1;
            if (child + 1 < length && CompareBatch(f.SelectedBatches[f.Sort[child]]!.Id, f.SelectedBatches[f.Sort[child + 1]]!.Id) < 0) child++;
            if (CompareBatch(f.SelectedBatches[f.Sort[root]]!.Id, f.SelectedBatches[f.Sort[child]]!.Id) >= 0) break;
            (f.Sort[root], f.Sort[child]) = (f.Sort[child], f.Sort[root]); root = child;
        }
    }
    private static int CompareBatch(BatchId left, BatchId right)
    {
        int c = left.Source.Tick.CompareTo(right.Source.Tick); if (c != 0) return c;
        c = ((int)left.Source.Phase).CompareTo((int)right.Source.Phase); if (c != 0) return c;
        c = left.Source.System.CompareTo(right.Source.System); if (c != 0) return c;
        c = left.Source.Partition.CompareTo(right.Source.Partition); if (c != 0) return c;
        c = left.Source.Ordinal.CompareTo(right.Source.Ordinal); return c != 0 ? c : left.Sequence.CompareTo(right.Sequence);
    }
    internal CandidateCopyStatus CopyValueCandidates(ValueCandidateSet ticket, Span<CandidateBatchValue> destination, out int required)
    {
        lock (_control.Gate)
        {
            required = 0;
            if (_control.IsTerminal) return CandidateCopyStatus.Stopped;
            if (!ValidValue(ticket)) return CandidateCopyStatus.InvalidCandidate;
            ref var f = ref _values!.Fields; required = f.Selected;
            if (destination.Length < required) return CandidateCopyStatus.DestinationTooSmall;
            f.Candidates.AsSpan(0, required).CopyTo(destination);
            return CandidateCopyStatus.Copied;
        }
    }
    internal ParticipantStageStatus StageParticipant(ValueCandidateSet ticket, PublicationParticipant participant, ulong sequence, BarrierStamp source, ReadOnlySpan<byte> payload)
    {
        lock (_control.Gate)
        {
            if (_control.IsTerminal) return ParticipantStageStatus.Stopped;
            if (!ValidValue(ticket) || (_values!.Fields.Flags & ValuePrepared) != 0) return ParticipantStageStatus.InvalidCandidate;
            if (!ValidParticipant(participant, out int index)) return ParticipantStageStatus.InvalidParticipant;
            ref var f = ref _values!.Fields; ref var row = ref f.Participants[index];
            var kind = f.Request.Kind == BarrierKind.BeginTick ? PublicationBarrierKinds.BeginTick : PublicationBarrierKinds.CommitResults;
            if ((row.Barriers & kind) == 0 || source != f.Request.Entry) return ParticipantStageStatus.WrongBarrier;
            if (payload.Length != row.PayloadBytes) return ParticipantStageStatus.InvalidPayload;
            if ((row.Flags & Staged) != 0) return ParticipantStageStatus.AlreadyStaged;
            if (row.LastAcceptedSequence == ulong.MaxValue) return ParticipantStageStatus.SequenceExhausted;
            if (sequence == 0 || sequence <= row.LastAcceptedSequence) return ParticipantStageStatus.StaleSequence;
            payload.CopyTo(((Span<byte>)row.Staged)[..row.PayloadBytes]);
            row.StagedSequence = sequence; row.StagedSource = source; row.LastAcceptedSequence = sequence; row.Flags |= Staged; f.Staged++;
            return ParticipantStageStatus.Staged;
        }
    }
    internal bool RevokeParticipant(ValueCandidateSet ticket, PublicationParticipant participant)
    {
        lock (_control.Gate)
        {
            if (!ValidValue(ticket) || !ValidParticipant(participant, out int index)) return false;
            ref var row = ref _values!.Fields.Participants[index];
            if ((row.Flags & Staged) == 0) return false;
            row.Flags |= ParticipantRevoked; return true;
        }
    }
    internal ValueRootChangeStatus ReserveValueRoot(ValueCandidateSet ticket, IWorldStateRoot nextRoot, out ValueRootChangePermit permit)
    {
        var world = nextRoot?.World;
        lock (_control.Gate)
        {
            permit = default;
            if (_control.IsTerminal) return ValueRootChangeStatus.Stopped;
            if (!ValidValue(ticket) || (_values!.Fields.Flags & ValuePrepared) != 0) return ValueRootChangeStatus.InvalidCandidate;
            ref var f = ref _values!.Fields;
            if (f.Request.Kind != BarrierKind.CommitResults || world != _stamp.World || ReferenceEquals(nextRoot, _root)) return ValueRootChangeStatus.InvalidRoot;
            if ((f.Flags & RootReserved) != 0) return ValueRootChangeStatus.AlreadyReserved;
            if (f.RootGrantGeneration == ulong.MaxValue) { _control.StopWorld(); return ValueRootChangeStatus.Stopped; }
            f.RootGrantGeneration++; f.NextRoot = nextRoot; f.Flags |= RootReserved; f.Flags &= ~RootRevoked;
            permit = new(this, f.Cycle, f.RootGrantGeneration); return ValueRootChangeStatus.Reserved;
        }
    }
    private bool ValidValueRoot(ValueRootChangePermit permit, IWorldStateRoot root) => _values is { } storage &&
        ReferenceEquals(permit.Owner, this) && permit.Cycle == storage.Fields.Cycle && permit.Grant == storage.Fields.RootGrantGeneration &&
        (storage.Fields.Flags & (RootReserved | RootRevoked)) == RootReserved && ReferenceEquals(root, storage.Fields.NextRoot);
    internal void RevokeValueRoot(ValueRootChangePermit permit)
    {
        lock (_control.Gate)
        {
            if (_values is not { } storage || !ReferenceEquals(permit.Owner, this) || permit.Cycle != storage.Fields.Cycle ||
                permit.Grant != storage.Fields.RootGrantGeneration || (storage.Fields.Flags & RootReserved) == 0) return;
            storage.Fields.Flags |= RootRevoked;
            if ((storage.Fields.Flags & ValuePrepared) == 0) { storage.Fields.Flags &= ~(RootReserved | RootRevoked); storage.Fields.NextRoot = null; }
        }
    }
    internal ValuePreparationStatus PrepareValues(ValueCandidateSet ticket, IWorldStateRoot nextRoot, ulong expectedSafety, ReadOnlySpan<BatchDisposition> dispositions, ValueRootChangePermit grant, out ValuePreparedPublication publication)
    {
        var world = nextRoot?.World;
        lock (_control.Gate)
        {
            publication = default;
            if (_control.IsTerminal) return ValuePreparationStatus.Stopped;
            if (!ValidValue(ticket) || (_values!.Fields.Flags & ValuePrepared) != 0 || world != _stamp.World) return ValuePreparationStatus.InvalidCandidate;
            ref var f = ref _values!.Fields;
            if (dispositions.Length != f.Selected) return ValuePreparationStatus.InvalidCandidate;
            // Cycle-tagged open addressing avoids a per-barrier dictionary or clearing the map.
            for (int i = 0; i < f.Selected; i++)
            {
                var batch = f.Candidates[i].Batch;
                int slot = MapSlot(batch, f.Map.Length);
                while (f.Map[slot].Cycle == f.StageGeneration && f.Map[slot].Key != batch) slot = (slot + 1) & (f.Map.Length - 1);
                f.Map[slot] = new() { Key = batch, Cycle = f.StageGeneration, SelectedIndex = i };
                f.Dispositions[i] = default;
            }
            int deferred = _deferred; bool commits = false;
            foreach (var disposition in dispositions)
            {
                int slot = MapSlot(disposition.Batch, f.Map.Length);
                while (f.Map[slot].Cycle == f.StageGeneration && f.Map[slot].Key != disposition.Batch) slot = (slot + 1) & (f.Map.Length - 1);
                if (f.Map[slot].Cycle != f.StageGeneration) return ValuePreparationStatus.InvalidCandidate;
                int i = f.Map[slot].SelectedIndex;
                if (f.Dispositions[i].Kind != 0) return ValuePreparationStatus.InvalidCandidate;
                var batch = f.SelectedBatches[f.Sort[i]]!;
                if (!CanApplyDisposition(f.Request.Kind, batch, disposition)) return ValuePreparationStatus.InvalidCandidate;
                if (batch.Deferred) deferred--;
                if (disposition.Kind == BatchDispositionKind.Defer && ++deferred > _quota.DeferredBatches) return ValuePreparationStatus.CapacityExceeded;
                commits |= disposition.Kind == BatchDispositionKind.Commit;
                f.Dispositions[i] = disposition;
            }
            bool rootChanged = !ReferenceEquals(nextRoot, _root);
            if (((f.Flags & RootReserved) != 0 || grant.IsValid || rootChanged && !commits) && !ValidValueRoot(grant, nextRoot!)) return ValuePreparationStatus.InvalidCandidate;
            f.NextRoot = nextRoot; f.ExpectedSafetyGeneration = expectedSafety; f.Flags |= ValuePrepared;
            publication = new(this, f.Cycle, f.StageGeneration); return ValuePreparationStatus.Prepared;
        }
    }
    private static int MapSlot(BatchId batch, int length)
    {
        // Explicit integer mixing avoids record-comparer lazy initialization on the writer path.
        ulong h = batch.Source.Ordinal ^ batch.Source.Tick ^ ((ulong)batch.Source.System << 32) ^ batch.Source.Partition ^ batch.Sequence;
        h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33;
        return (int)(h & (uint)(length - 1));
    }
    internal ParticipantReadStatus ReadParticipant(PublicationParticipant participant, Span<byte> destination, out int required, out CommittedParticipantCut cut)
    {
        lock (_control.Gate)
        {
            required = 0; cut = default;
            if (_control.IsTerminal) return ParticipantReadStatus.Stopped;
            if (!ValidParticipant(participant, out int index)) return ParticipantReadStatus.InvalidParticipant;
            ref var row = ref _values!.Fields.Participants[index]; required = row.PayloadBytes;
            if ((row.Flags & CurrentPresent) == 0) return ParticipantReadStatus.Unpublished;
            if (destination.Length < required) return ParticipantReadStatus.DestinationTooSmall;
            ((ReadOnlySpan<byte>)row.Current)[..required].CopyTo(destination);
            cut = new(new(_stamp, CurrentRoot), row.Schema, row.CurrentSequence, row.CurrentSource, row.PublishedAt);
            return ParticipantReadStatus.Read;
        }
    }
    internal BarrierOutcome FinalizeValues(ValuePreparedPublication publication)
    {
        lock (_control.Gate)
        {
            if (_values is not { } storage || !ReferenceEquals(publication.Owner, this) || publication.Cycle != storage.Fields.Cycle ||
                publication.Stage != storage.Fields.StageGeneration || (storage.Fields.Flags & ValuePrepared) == 0) return new(BarrierStatus.Stopped, null);
            return FinalizeBarrier(true);
        }
    }
    internal BarrierAbortStatus AbortValues(ValueCandidateSet ticket, BarrierAbortReason reason)
    {
        lock (_control.Gate)
        {
            if (!ReferenceEquals(ticket.Owner, this) || !Enum.IsDefined(reason)) return BarrierAbortStatus.InvalidCandidate;
            if (!ValidValue(ticket)) return BarrierAbortStatus.AlreadySettled;
            _control.StopWorld(); return BarrierAbortStatus.Stopped;
        }
    }
    private void ClearValues()
    {
        if (_values is not { } storage) return;
        ref var f = ref storage.Fields;
        Array.Clear(f.SelectedBatches, 0, f.Selected); Array.Clear(f.Candidates, 0, f.Selected);
        for (int i = 0; i < f.Registered; i++)
        {
            ref var row = ref f.Participants[i]; row.Flags &= unchecked((byte)~(Staged | ParticipantRevoked)); row.Staged = default; row.StagedSequence = 0; row.StagedSource = default;
        }
        f.Flags &= RegistrationFrozen; f.Selected = 0; f.Staged = 0; f.NextRoot = null;
        var operation = f.Drain.Operation; f.Drain = default;
        if (operation.IsValid) _ownership.ReleasePublication(operation);
    }
}

internal sealed class ValueRegistryPort(WorldPublicationAuthority owner) : IPublicationParticipantRegistry
{ public ParticipantRegistrationStatus TryRegister(in ParticipantRegistration descriptor, out PublicationParticipant? participant) => owner.RegisterParticipant(in descriptor, out participant); }
internal sealed class ValueCandidatePort(WorldPublicationAuthority owner) : IValueJobPublicationSource
{
    public ValueCandidateSealStatus SealCandidates(in BarrierRequest request, out ValueCandidateSet candidates) => owner.SealValueCandidates(in request, out candidates);
    public CandidateCopyStatus CopyCandidates(ValueCandidateSet candidates, Span<CandidateBatchValue> destination, out int required) => owner.CopyValueCandidates(candidates, destination, out required);
}
internal sealed class ValueRootPort(WorldPublicationAuthority owner) : IValueRootChangeAuthority
{
    public ValueRootChangeStatus TryReserve(ValueCandidateSet candidates, IWorldStateRoot nextRoot, out ValueRootChangePermit permit) => owner.ReserveValueRoot(candidates, nextRoot, out permit);
    public void Revoke(ValueRootChangePermit permit) => owner.RevokeValueRoot(permit);
}
internal sealed class ValuePreparationPort(WorldPublicationAuthority owner) : IValueBarrierPreparationSource
{
    public ParticipantStageStatus TryStage(ValueCandidateSet candidates, PublicationParticipant participant, ulong sequence, BarrierStamp source, ReadOnlySpan<byte> payload) => owner.StageParticipant(candidates, participant, sequence, source, payload);
    public bool Revoke(ValueCandidateSet candidates, PublicationParticipant participant) => owner.RevokeParticipant(candidates, participant);
    public ValuePreparationStatus TryPrepare(ValueCandidateSet candidates, IWorldStateRoot nextRoot, ulong expectedSafetyGeneration, ReadOnlySpan<BatchDisposition> dispositions, ValueRootChangePermit rootChange, out ValuePreparedPublication publication) => owner.PrepareValues(candidates, nextRoot, expectedSafetyGeneration, dispositions, rootChange, out publication);
}
internal sealed class ValueFinalizationPort(WorldPublicationAuthority owner) : IValueBarrierPublicationAuthority
{
    public BarrierOutcome TryFinalize(ValuePreparedPublication publication) => owner.FinalizeValues(publication);
    public BarrierAbortStatus TryAbort(ValueCandidateSet candidates, BarrierAbortReason reason) => owner.AbortValues(candidates, reason);
}
internal sealed class ValueCommittedPort(WorldPublicationAuthority owner) : ICommittedParticipantSource
{ public ParticipantReadStatus TryRead(PublicationParticipant participant, Span<byte> destination, out int required, out CommittedParticipantCut cut) => owner.ReadParticipant(participant, destination, out required, out cut); }

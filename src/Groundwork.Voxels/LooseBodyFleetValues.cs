using System.Buffers.Binary;
using Groundwork.Core;

namespace Groundwork.Voxels;

public sealed partial class LooseBodyFleet
{
    internal static readonly Guid PublicationSchema = new("7ec03799-f3cf-49ea-9431-e7ceebbfef69");
    public const int PublicationPayloadBytes = 213;
    private VolumeStreamingCoordinator? _publicationCoordinator;
    private PublicationParticipant? _participant;
    private IValueBarrierPreparationSource? _valuePreparation;
    private ICommittedParticipantSource? _participantReader;

    /// <summary>Initialization only. Core freezes registration at its first BeginTick. No legacy fallback after binding.</summary>
    public bool TryBindPublicationValues(VolumeStreamingCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        lock (_gate)
        {
            if (BatchCustodyHeld || _participant is not null || _sequence != 0 || _publication.Sequence != 0) return false;
            if (!coordinator.TryRegisterFleetParticipant(out var participant, out var preparation, out var reader)) return false;
            _publicationCoordinator = coordinator;
            _valuePreparation = preparation;
            _participantReader = reader;
            _participant = participant;
            return true;
        }
    }

    /// <summary>Stages only this Fleet's complete current pending proposal into the existing Core transaction.</summary>
    public bool TryStagePublication(ValueCandidateSet candidates, LooseBodyFleetProposal proposal)
    {
        lock (_gate)
        {
            Span<byte> payload = stackalloc byte[PublicationPayloadBytes];
            return !BatchCustodyHeld && _participant is not null && proposal.IsValid && proposal == _pending &&
                EncodeProposal(proposal, payload) && _valuePreparation!.TryStage(candidates, _participant,
                    proposal.Sequence, proposal.Stamp, payload) == ParticipantStageStatus.Staged;
        }
    }

    internal bool TryReadPublication(VolumeStreamingCoordinator coordinator, LooseBodyFleetProposal proposal,
        out bool bound, out CommittedParticipantCut cut)
    {
        // Called under Fleet's gate by TryAdopt; bindings never change after initialization.
        bound = _participant is not null;
        cut = default;
        if (!bound || _publicationCoordinator != coordinator || proposal != _pending) return false;
        Span<byte> expected = stackalloc byte[PublicationPayloadBytes];
        Span<byte> actual = stackalloc byte[PublicationPayloadBytes];
        return EncodeProposal(proposal, expected) &&
            _participantReader!.TryRead(_participant!, actual, out int required, out cut) == ParticipantReadStatus.Read &&
            required == PublicationPayloadBytes && cut.Schema == PublicationSchema && cut.Sequence == proposal.Sequence &&
            cut.Source == proposal.Stamp && actual.SequenceEqual(expected);
    }

    // Schema v1: little-endian integers and IEEE754 bit patterns, GUID's documented big-endian byte order,
    // then exactly 64 ASCII plan characters. All 213 bytes are written; no CLR padding or object identity.
    internal static bool EncodeProposal(LooseBodyFleetProposal p, Span<byte> output)
    {
        string? plan = p.Terrain.PlanIdentity;
        if (!p.IsValid || p.CollisionIdentity == Guid.Empty || output.Length != PublicationPayloadBytes || plan is null || plan.Length != 64) return false;
        foreach (char c in plan) if (c > 127) return false;
        int at = 0;
        Put64(output, ref at, p.Stamp.World.Value); Put64(output, ref at, p.Stamp.Tick);
        output[at++] = (byte)p.Stamp.Kind;
        Put64(output, ref at, p.Stamp.Epoch); Put64(output, ref at, p.Stamp.Revision); Put64(output, ref at, p.Sequence);
        if (!p.CollisionIdentity.TryWriteBytes(output.Slice(at, 16), bigEndian: true, out int written) || written != 16) return false;
        at += 16;
        var t = p.Terrain;
        Put64(output, ref at, t.Generation); Put64(output, ref at, t.TerrainRevision);
        Put64(output, ref at, t.View.RendererEpoch); Put64(output, ref at, t.View.View);
        Put64(output, ref at, unchecked((ulong)BitConverter.DoubleToInt64Bits(t.View.Frame.Origin.X)));
        Put64(output, ref at, unchecked((ulong)BitConverter.DoubleToInt64Bits(t.View.Frame.Origin.Y)));
        Put64(output, ref at, unchecked((ulong)BitConverter.DoubleToInt64Bits(t.View.Frame.Origin.Z)));
        Put64(output, ref at, t.View.Frame.Revision);
        Put64(output, ref at, unchecked((ulong)t.Minimum.X)); Put64(output, ref at, unchecked((ulong)t.Minimum.Y)); Put64(output, ref at, unchecked((ulong)t.Minimum.Z));
        BinaryPrimitives.WriteInt32LittleEndian(output.Slice(at, 4), t.Width); at += 4;
        foreach (char c in plan) output[at++] = (byte)c;
        return at == PublicationPayloadBytes;
    }

    private static void Put64(Span<byte> destination, ref int at, ulong value)
    { BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(at, 8), value); at += 8; }
}

public sealed partial class VolumeStreamingCoordinator
{
    internal bool TryRegisterFleetParticipant(out PublicationParticipant? participant,
        out IValueBarrierPreparationSource? preparation, out ICommittedParticipantSource? reader)
    {
        lock (_gate)
        {
            participant = null;
            preparation = _world.Publication.ValuePreparation;
            reader = _world.Publication.CommittedParticipants;
            return !_stopped && preparation is not null && reader is not null &&
                _world.Publication.Participants?.TryRegister(new(LooseBodyFleet.PublicationSchema,
                    LooseBodyFleet.PublicationPayloadBytes, PublicationBarrierKinds.CommitResults), out participant) == ParticipantRegistrationStatus.Registered;
        }
    }
}

using Groundwork.Core;
namespace Groundwork.Voxels;
public sealed partial class VolumeStreamingCoordinator
{
    /// <summary>Checks actual Core root; not a concurrency permit. Host serializes finalization and adoption.</summary>
    public bool ValidateCommittedLooseBodyFleet(LooseBodyFleetProposal proposal, BarrierOutcome outcome)
    {
        lock (_gate)
        {
            if (!proposal.IsValid) return false;
            bool read = proposal.Owner!.TryReadPublication(this, proposal, out bool bound, out var participant);
            if (bound && !read) return false;
            var current = bound ? participant.World : _world.Publication.Committed.Read();
            var safety = _world.State.Read();
            return proposal.IsValid && outcome.Status == BarrierStatus.Committed && outcome.Stamp == current.Stamp &&
                current.Stamp.Kind == BarrierKind.CommitResults && current.Stamp.World == proposal.Stamp.World &&
                current.Stamp.Tick == proposal.Stamp.Tick && proposal.Stamp.Epoch != ulong.MaxValue && current.Stamp.Epoch == proposal.Stamp.Epoch + 1 &&
                !_stopped && _movementOpen && safety.Conditions == SafetyCondition.None && safety.PendingRequiredEvidenceRecords == 0 &&
                current.Root is VolumeWorldRoot root && root.Owner == this && root.Generation == _active && root.Terrain == proposal.Terrain &&
                root.Terrain.View == _view && root.Generation.CollisionIdentity == proposal.CollisionIdentity &&
                (bound ? participant.PublishedAt == current.Stamp : root.State is ILooseBodyFleetWorldState state && state.FleetProposal == proposal);
        }
    }
}




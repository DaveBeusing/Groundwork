namespace Groundwork.Voxels;

public sealed partial class LooseBodyFleet
{
    /// <summary>Restores bounded checkpoint values into an empty owner. IDs are preserved, publication still requires Core commit.
    /// Checkpoint wake debt is retained; no collision backing or render origin is restored.</summary>
    public bool TryQueueRestore(ReadOnlySpan<LooseBodySnapshot> snapshot)
    {
        lock (_gate)
        {
            if (BatchCustodyHeld || _pending.IsValid || _statistics.Bodies != 0 || snapshot.Length > Capacity) return false;
            foreach (var command in _commands) if (command.Kind != 0) return false;
            int active = 0, sleeping = 0;
            for (int i = 0; i < snapshot.Length; i++)
            {
                var body = snapshot[i];
                if (body.Id.Slot is < 0 or >= Capacity || body.Id.Generation == 0 ||
                    body.Id.Generation <= _generations[body.Id.Slot] || !Valid(body.State, body.Settings) || !Enum.IsDefined(body.LastStatus)) return false;
                for (int j = 0; j < i; j++) if (snapshot[j].Id.Slot == body.Id.Slot) return false;
                if (body.State.Sleeping) sleeping++; else active++;
            }
            if (active > MaximumActive || sleeping > MaximumSleeping) return false;
            foreach (var body in snapshot)
            {
                _generations[body.Id.Slot] = body.Id.Generation;
                _commands[body.Id.Slot] = new() { Kind = 1, Body = new() { Used = true, Id = body.Id,
                    State = body.State, Settings = body.Settings, RequiredRevision = body.RequiredTerrainRevision,
                    Wake = body.State.Sleeping || body.WakePending, Status = body.LastStatus } };
            }
            return true;
        }
    }
}


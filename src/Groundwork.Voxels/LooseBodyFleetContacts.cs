namespace Groundwork.Voxels;

public sealed partial class LooseBodyFleet
{
    // Allocated only for a fleet with body contacts. Other fleets keep their storage and results.
    private readonly LooseBodyContactSolver? _bodyContacts;
    private readonly LooseSphereTerrainContacts[] _terrainContacts = [], _proposalTerrainContacts = [];

    /// <summary>Creates a serial fleet with projected contact whose spheres also collide with each other.
    /// Trajectories differ from the default fleet as soon as two spheres meet.</summary>
    public static LooseBodyFleet CreateWithBodyContacts() => new(true, true, projectedContact: true, bodyContacts: true);

    /// <summary>Whether spheres collide with each other. Off by default.</summary>
    public bool BodyContacts => _bodyContacts is not null;

    /// <summary>Storage that body contacts add to <see cref="FixedStorageBytes"/>.</summary>
    public static long BodyContactStorageBytes => LooseBodyContactSolver.FixedStorageBytes +
        2L * Capacity * System.Runtime.CompilerServices.Unsafe.SizeOf<LooseSphereTerrainContacts>();

    private void SolveBodyContacts(ulong revision, ref int active, ref int sleeping)
    {
        var solver = _bodyContacts!;
        Array.Copy(_terrainContacts, _proposalTerrainContacts, Capacity);
        double cell = _indexCellSize, widest = 0;
        for (int i = 0; i < _footprintCount; i++)
            widest = Math.Max(widest, _footprints[i].Maximum.X - _footprints[i].Minimum.X);
        for (int i = 0; i < Capacity; i++)
        {
            if (_commands[i].Kind == 0) continue;
            _proposalTerrainContacts[i] = default;
            // A removed body may have carried sleepers.
            ref readonly var old = ref _committed[i];
            if (old.Used) WakeTouchingSleepers(new(old.State.Position), old.Settings.Radius, widest, cell, revision);
        }
        for (int pass = 1; ;)
        {
            solver.Begin();
            for (int i = 0; i < Capacity; i++)
            {
                ref readonly var e = ref _proposal[i];
                if (e.Used && !e.State.Sleeping) solver.Add(i, e.State, e.Settings, Failed(e.Status), _proposalTerrainContacts[i]);
            }
            bool covered = false;
            for (; pass <= LooseBodyContactSolver.MaximumPasses && !covered; pass++)
            {
                solver.BeginPass();
                for (int a = 0; a < solver.BodyCount; a++) CollectSleepers(solver, a, widest, cell);
                covered = solver.Solve();
            }
            // A hit sleeper joins this same step while there is room for another active body.
            bool woken = false;
            if (pass <= LooseBodyContactSolver.MaximumPasses)
                for (int cursor = 0, slot; (slot = solver.NextHitSleeper(ref cursor)) >= 0;)
                {
                    ref var e = ref _proposal[slot];
                    if (!e.State.Sleeping || active == MaximumActive) continue;
                    e.State = e.State with { RestTicks = 0 };
                    e.Wake = false;
                    active++; sleeping--;
                    woken = true;
                }
            if (!woken) return;
        }
    }

    private void CollectSleepers(LooseBodyContactSolver solver, int a, double widest, double cell)
    {
        ref readonly var body = ref solver[a];
        var position = body.Position;
        double reach = body.Radius + body.Reach;
        for (int i = FirstFootprint(position.X - reach - widest); i < _footprintCount; i++)
        {
            ref readonly var f = ref _footprints[i];
            // The footprint's halo is two cells wide on each side.
            if (f.Minimum.X > position.X + reach - 2 * cell) break;
            if (f.Minimum.Y > position.Y + reach - 2 * cell || f.Maximum.Y < position.Y - reach + 2 * cell ||
                f.Minimum.Z > position.Z + reach - 2 * cell || f.Maximum.Z < position.Z - reach + 2 * cell) continue;
            ref readonly var e = ref _proposal[f.Slot];
            if (e.Used && e.State.Sleeping && e.Id == _committed[f.Slot].Id)
                solver.AddSleeper(a, f.Slot, new(e.State.Position), e.Settings);
        }
    }

    private void WakeTouchingSleepers(CollisionVector position, double radius, double widest, double cell, ulong revision)
    {
        for (int i = FirstFootprint(position.X - radius - widest - cell); i < _footprintCount; i++)
        {
            ref readonly var f = ref _footprints[i];
            if (f.Minimum.X > position.X + radius + cell) break;
            ref readonly var e = ref _proposal[f.Slot];
            if (e.Used && e.State.Sleeping &&
                LooseBodyContactSolver.Touching(new CollisionVector(e.State.Position) - position, radius + e.Settings.Radius))
                Touch(f.Slot, revision);
        }
    }

    private int FirstFootprint(double minimum)
    {
        int low = 0, high = _footprintCount;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (_footprints[middle].Minimum.X < minimum) low = middle + 1; else high = middle;
        }
        return low;
    }

    // A sleeper keeps its place only while the active body that it touched stays beside it.
    private void WakeAbandonedSleepers(ulong revision)
    {
        for (int cursor = 0; _bodyContacts!.NextTouchingSleeper(ref cursor, out int active, out int sleeper);)
        {
            ref readonly var a = ref _proposal[active]; ref readonly var s = ref _proposal[sleeper];
            if (!LooseBodyContactSolver.Touching(new CollisionVector(s.State.Position) - new CollisionVector(a.State.Position),
                a.Settings.Radius + s.Settings.Radius)) Touch(sleeper, revision);
        }
    }

    private bool TouchesAnotherBody(int slot)
    {
        ref readonly var body = ref _proposal[slot];
        var position = new CollisionVector(body.State.Position);
        for (int i = 0; i < Capacity; i++)
        {
            ref readonly var other = ref _proposal[i];
            if (i != slot && other.Used && LooseBodyContactSolver.Touching(new CollisionVector(other.State.Position) - position,
                body.Settings.Radius + other.Settings.Radius)) return true;
        }
        return false;
    }
}

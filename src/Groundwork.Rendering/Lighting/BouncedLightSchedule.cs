namespace Groundwork.Rendering;

/// <summary>Picks the probes that get new light in a frame. Empty places come first, then ground that an edit changed. The rest
/// take turns. Probes without ground close to them take no part.</summary>
internal sealed class BouncedLightSchedule
{
    internal const int ProbesPerFrame = 1024;
    // Turns go on while many places are new, so that light still follows the sun.
    private const int MinimumTurns = ProbesPerFrame / 4;
    // Visits all places of a cascade once in an order that shows no moving front.
    private const int Stride = 13_469;

    private readonly int[][] _active = new int[BouncedLightProbes.Cascades][];
    private readonly int[] _count = new int[BouncedLightProbes.Cascades];
    private readonly int[] _next = new int[BouncedLightProbes.Cascades];
    private readonly GridPoint[] _first = new GridPoint[BouncedLightProbes.Cascades];
    // The probe whose light each place holds, and whether it waits in the queue.
    private readonly GridPoint?[] _filled = new GridPoint?[BouncedLightProbes.Slots];
    private readonly bool[] _waits = new bool[BouncedLightProbes.Slots];
    private readonly Queue<(int Cascade, GridPoint Probe)> _new = new(), _edited = new();
    private readonly uint[] _entries = new uint[ProbesPerFrame];
    // The probes behind the entries, until their frame is on its way to the graphics card.
    private readonly (int Cascade, GridPoint Probe)[] _given = new (int, GridPoint)[ProbesPerFrame];
    private int _open;
    private BouncedLightSurface? _surface;
    private uint _epoch;

    internal BouncedLightSchedule()
    {
        for (var cascade = 0; cascade < _active.Length; cascade++)
            _active[cascade] = new int[BouncedLightProbes.ProbesPerCascade];
    }

    /// <summary>Changes when the light of all probes becomes void.</summary>
    internal uint Epoch => _epoch;

    internal int ActiveProbes => _count[0] + _count[1] + _count[2];

    /// <summary>Forgets all light, for another planet or after a pause.</summary>
    internal void Reset()
    {
        _epoch++;
        Array.Clear(_filled);
        Array.Clear(_waits);
        _new.Clear();
        _edited.Clear();
        _open = 0;
        _surface = null;
    }

    /// <param name="constants">Made with <see cref="Epoch"/>.</param>
    /// <param name="anchor">Canonical whole metres of the render origin.</param>
    /// <returns>Entries for <see cref="BouncedLightProbes.Update"/>. Valid until the next call. Without <see cref="Confirm"/> they
    /// come again.</returns>
    internal ReadOnlySpan<uint> Next(BouncedLightSurface surface, in BouncedLightConstants constants, GridPoint anchor)
    {
        Return();
        var previous = _surface;
        _surface = surface;
        for (var cascade = 0; cascade < BouncedLightProbes.Cascades; cascade++)
        {
            var first = constants.Cascade(cascade) + (anchor - constants.Anchor).Shift(cascade);
            if (ReferenceEquals(previous, surface) && first == _first[cascade])
                continue;
            _first[cascade] = first;
            List(surface, cascade);
        }
        if (previous is not null && !ReferenceEquals(previous, surface))
            AddEdits(surface, previous);

        var count = 0;
        // Everything that waits can use the share of the turns too, if these need less.
        var turns = Math.Min(MinimumTurns, ActiveProbes);
        Take(_new, ref count, ProbesPerFrame - turns);
        Take(_edited, ref count, ProbesPerFrame - turns);
        // The closest cascade fills most of the image.
        int left = Math.Min(ProbesPerFrame - count, ActiveProbes), far = Math.Min(left / 4, _count[1]), farther = Math.Min(left / 4, _count[2]);
        var near = Math.Min(left - far - farther, _count[0]);
        far = Math.Min(left - near - farther, _count[1]);
        farther = Math.Min(left - near - far, _count[2]);
        Turn(0, near, ref count);
        Turn(1, far, ref count);
        Turn(2, farther, ref count);
        _open = count;
        return _entries.AsSpan(0, count);
    }

    /// <summary>The probes of the last call have their light.</summary>
    internal void Confirm()
    {
        foreach (var (cascade, probe) in _given.AsSpan(0, _open))
            _filled[BouncedLightProbes.Slot(cascade, probe)] = probe;
        _open = 0;
    }

    // The frame of the last call never ran.
    private void Return()
    {
        foreach (var given in _given.AsSpan(0, _open))
        {
            var slot = BouncedLightProbes.Slot(given.Cascade, given.Probe);
            if (_waits[slot])
                continue;
            _waits[slot] = true;
            _new.Enqueue(given);
        }
        _open = 0;
    }

    private void List(BouncedLightSurface surface, int cascade)
    {
        var first = _first[cascade];
        var count = 0;
        var list = _active[cascade];
        for (var index = 0; index < BouncedLightProbes.ProbesPerCascade; index++)
        {
            var place = index * Stride & BouncedLightProbes.ProbesPerCascade - 1;
            var probe = ProbeAt(first, place);
            if (!surface.IsActive(cascade, probe))
                continue;
            list[count++] = place;
            var slot = cascade * BouncedLightProbes.ProbesPerCascade + place;
            if (_filled[slot] == probe || _waits[slot])
                continue;
            _waits[slot] = true;
            _new.Enqueue((cascade, probe));
        }
        _count[cascade] = count;
        _next[cascade] = count == 0 ? 0 : _next[cascade] % count;
    }

    // The probe that this place holds while the cascade starts at first.
    private static GridPoint ProbeAt(GridPoint first, int place) => new(
        first.X + ((place & 31) - first.X & 31), first.Y + ((place >> 5 & 31) - first.Y & 31), first.Z + ((place >> 10) - first.Z & 31));

    private void AddEdits(BouncedLightSurface surface, BouncedLightSurface previous)
    {
        var changed = surface.Changed(previous);
        // More than a dig or a blast. The turns reach all of it as fast.
        if (changed.Count is 0 or > 64)
            return;
        for (var cascade = 0; cascade < BouncedLightProbes.Cascades; cascade++)
        {
            var size = Math.Max(BouncedLightSurface.BrickCells >> cascade, 1);
            foreach (var brick in changed)
            {
                var low = brick.Shift(cascade);
                for (var z = -1; z <= size + 1; z++)
                    for (var y = -1; y <= size + 1; y++)
                        for (var x = -1; x <= size + 1; x++)
                        {
                            var probe = low + new GridPoint(x, y, z);
                            if (!IsInside(cascade, probe) || !surface.IsActive(cascade, probe))
                                continue;
                            var slot = BouncedLightProbes.Slot(cascade, probe);
                            if (_waits[slot])
                                continue;
                            _waits[slot] = true;
                            _edited.Enqueue((cascade, probe));
                        }
            }
        }
    }

    private bool IsInside(int cascade, GridPoint probe)
    {
        var inside = probe - _first[cascade];
        return (uint)inside.X < 32 && (uint)inside.Y < 32 && (uint)inside.Z < 32;
    }

    private void Take(Queue<(int Cascade, GridPoint Probe)> queue, ref int count, int limit)
    {
        while (count < limit && queue.TryDequeue(out var next))
        {
            var slot = BouncedLightProbes.Slot(next.Cascade, next.Probe);
            _waits[slot] = false;
            // The cascade can have moved on, and then the place belongs to another probe. It still needs its light.
            var probe = ProbeAt(_first[next.Cascade], slot % BouncedLightProbes.ProbesPerCascade);
            if (_surface!.IsActive(next.Cascade, probe))
                Add(next.Cascade, probe, ref count);
        }
    }

    private void Turn(int cascade, int probes, ref int count)
    {
        for (var turn = 0; turn < probes; turn++)
        {
            Add(cascade, ProbeAt(_first[cascade], _active[cascade][_next[cascade]]), ref count);
            _next[cascade] = (_next[cascade] + 1) % _count[cascade];
        }
    }

    private void Add(int cascade, GridPoint probe, ref int count)
    {
        var inside = probe - _first[cascade];
        _given[count] = (cascade, probe);
        _entries[count++] = BouncedLightProbes.Entry(cascade, inside.X, inside.Y, inside.Z);
    }
}

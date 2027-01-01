using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>The square column of light that one shadow map covers. The axes are unit vectors in render-origin space.</summary>
internal readonly record struct PropShadowColumn(Vector3 X, Vector3 Y, double CenterX, double CenterY, double Radius);

/// <summary>Fixed storage for the props that cast into one shadow map.</summary>
/// <remarks>When more props qualify than fit, whole distance rings are dropped from the outside. The remaining set
/// depends only on the distances, never on the order of cells or instances.</remarks>
internal sealed class PropShadowSelection
{
    internal const int Capacity = 4096;
    /// <summary>The upper byte of a caster's payload index holds the part of it that a fade or the other mesh hides, from 0 to 254.</summary>
    internal const int HiddenShift = 24;
    internal const uint MaximumPayload = (1u << HiddenShift) - 1;
    private const int Rings = 256;
    private const double RingMetres = 1;
    private readonly PropFrameReference[] _references = new PropFrameReference[Capacity];
    private readonly byte[] _groups = new byte[Capacity];
    private readonly short[] _next = new short[Capacity];
    private readonly short[] _rings = new short[Rings];
    private readonly int[] _counts;
    private readonly bool[] _fading;
    private short _free;
    private int _used;
    private int _limit;

    internal PropShadowSelection(int models)
    {
        _counts = new int[models * 2];
        _fading = new bool[models * 2];
        Reset();
    }

    /// <summary>Casters per group. A group is twice the model index, plus one for the far mesh.</summary>
    internal ReadOnlySpan<int> Counts => _counts;
    /// <summary>Groups with at least one partly hidden caster.</summary>
    internal ReadOnlySpan<bool> Fading => _fading;
    internal int Count { get; private set; }

    internal void Reset()
    {
        Array.Fill(_rings, (short)-1);
        Array.Clear(_counts);
        Array.Clear(_fading);
        _free = -1;
        _used = Count = 0;
        _limit = Rings;
    }

    internal void Add(double distance, int group, PropFrameReference reference)
    {
        var ring = (int)Math.Min(distance / RingMetres, Rings - 1);
        if (ring >= _limit)
            return;
        if (Count == Capacity)
        {
            var outer = _limit - 1;
            while (outer > ring && _rings[outer] < 0) outer--;
            DropRing(outer);
            if (ring >= _limit)
                return;
        }
        int index = _free;
        if (index >= 0) _free = _next[index];
        else index = _used++;
        _references[index] = reference;
        _groups[index] = (byte)group;
        _next[index] = _rings[ring];
        _rings[ring] = (short)index;
        Count++;
    }

    private void DropRing(int ring)
    {
        _limit = ring;
        for (int index = _rings[ring]; index >= 0;)
        {
            int next = _next[index];
            _next[index] = _free;
            _free = (short)index;
            Count--;
            index = next;
        }
        _rings[ring] = -1;
    }

    /// <summary>Write the casters ordered by group. The output is only written, so it can be upload memory.</summary>
    internal void Write(Span<PropFrameReference> output)
    {
        Span<int> starts = stackalloc int[_counts.Length];
        foreach (var head in _rings.AsSpan(0, _limit))
            for (int index = head; index >= 0; index = _next[index])
            {
                _counts[_groups[index]]++;
                _fading[_groups[index]] |= _references[index].Payload > MaximumPayload;
            }
        for (int group = 0, start = 0; group < starts.Length; group++)
        {
            starts[group] = start;
            start += _counts[group];
        }
        foreach (var head in _rings.AsSpan(0, _limit))
            for (int index = head; index >= 0; index = _next[index])
                output[starts[_groups[index]]++] = _references[index];
    }
}

// Opt-in prop shadows (#113). A light sees other props than the camera, so the casters are selected on their own
// from the installed cells. Mesh and range are those of the last drawn frame. A blended model needs no such state:
// its two meshes share the map in the proportion that the same distance gives in the picture.
public sealed partial class PropCellAdmission
{
    /// <summary>Select the installed props that can cast into the column.</summary>
    /// <remarks>Bit i of casters admits model i, bit i of fading lets it fade and bit i of blended lets it cast with both
    /// meshes between its distances. Progress has one time fade value per cell slot.
    /// The caller holds the stream gate.</remarks>
    internal void SelectShadowCasters(PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column, ulong casters, ulong fading,
        ReadOnlySpan<int[]?> payloadBySlot, ReadOnlySpan<float> progress, double distanceFraction, PropShadowSelection selection, ulong blended = 0)
    {
        selection.Reset();
        Span<double> begin = stackalloc double[_models.Length], end = stackalloc double[_models.Length];
        for (var model = 0; model < _models.Length; model++)
            (begin[model], end[model]) = distanceFraction > 0 && (fading >> model & 1) != 0
                ? ModelFadeDistances(model, distanceFraction) : (double.MaxValue, double.MaxValue);
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (_cells[slot] is not { Instances.Length: > 0 } cell || payloadBySlot[slot] is not { } payload)
                continue;
            if (!ReachesColumn(cell, eye, renderOrigin, column, out var center, out var local, out var cellX, out var cellY))
                continue;
            var offset = new Vector3((float)local.X, (float)local.Y, (float)local.Z);
            var instances = cell.Instances;
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var model = instance.Model;
                if ((casters >> model & 1) == 0)
                    continue;
                var time = (fading >> model & 1) != 0 ? progress[slot] : 1f;
                var t = instance.Data.Translation;
                var reach = column.Radius + (double)instance.Data.Scale * _models[model].Radius * 1.0001 + 1e-3;
                if (Math.Abs(cellX + Vector3.Dot(t, column.X)) > reach || Math.Abs(cellY + Vector3.Dot(t, column.Y)) > reach)
                    continue;
                double x = center.X + t.X, y = center.Y + t.Y, z = center.Z + t.Z;
                var squared = x * x + y * y + z * z;
                if (squared > (double)_models[model].Range * _models[model].Range)
                    continue;
                var distance = Math.Sqrt(squared);
                var shown = distance <= begin[model] ? time :
                    time * Math.Clamp((end[model] - distance) / (end[model] - begin[model]), 0, 1);
                var hidden = (uint)Math.Ceiling((1 - shown) * 255);
                if (hidden >= 255)
                    continue;
                if ((blended >> model & 1) == 0)
                {
                    Add(cell.Near[i] ? 0 : 1, 255 - hidden);
                    continue;
                }
                // Both parts add up to the whole, so the two patterns of the shader leave no gap between the meshes.
                var near = (uint)Math.Round(NearMeshShare(_models[model], distance) * (255 - hidden));
                Add(0, near);
                Add(1, 255 - hidden - near);

                void Add(int lod, uint part)
                {
                    if (part != 0)
                        selection.Add(distance, model * 2 + lod,
                            new(offset, (uint)payload[i] | (255 - part) << PropShadowSelection.HiddenShift));
                }
            }
        }
    }

    /// <summary>Whether a cell that is still fading in can cast into the column. The caller holds the stream gate.</summary>
    internal bool HasFadingShadowCaster(PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column, ulong fading,
        ReadOnlySpan<float> progress)
    {
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (progress[slot] >= 1 || _cells[slot] is not { Instances.Length: > 0 } cell ||
                !ReachesColumn(cell, eye, renderOrigin, column, out _, out _, out _, out _))
                continue;
            foreach (ref readonly var instance in cell.Instances.AsSpan())
                if ((fading >> instance.Model & 1) != 0)
                    return true;
        }
        return false;
    }

    private bool ReachesColumn(Cell cell, PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column,
        out PropPoint center, out PropPoint local, out double x, out double y)
    {
        center = cell.Origin.RelativeTo(eye);
        local = cell.Origin.RelativeTo(renderOrigin);
        x = Along(local, column.X) - column.CenterX;
        y = Along(local, column.Y) - column.CenterY;
        // The same allowance for unit axes and rounding as the plane test of the visible selection.
        var reach = column.Radius + cell.Radius * 1.0001 + 1e-3;
        return Math.Abs(x) <= reach && Math.Abs(y) <= reach && !CellDistance(center, cell.Radius).OutOfRange;

        static double Along(PropPoint value, Vector3 axis) => value.X * axis.X + value.Y * axis.Y + value.Z * axis.Z;
    }
}

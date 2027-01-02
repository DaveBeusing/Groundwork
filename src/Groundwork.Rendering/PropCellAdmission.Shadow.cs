using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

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
    // More casters than fit are kept until the storage is full. Removing the outer rings then frees at least half of it,
    // so this costs little per caster however many qualify.
    private const int Storage = 2 * Capacity;
    // Per caster the payload, and the group, the ring and the cell in the lower byte, the next byte and the upper half.
    private readonly uint[] _payloads = new uint[Storage];
    private readonly uint[] _places = new uint[Storage];
    // One render-origin offset per cell with a caster. The last one belongs to the current cell.
    private readonly Vector128<uint>[] _offsets = new Vector128<uint>[Storage + 1];
    private readonly PropFrameReference[] _ordered = new PropFrameReference[Capacity];
    private readonly int[] _counts;
    private readonly bool[] _fading;
    private int _used;
    private int _limit = Rings; // Rings from here on have been dropped.
    private int _settled; // Casters after the last drop.
    /// <summary>Whether the outer rings had to go, so that the set depends on all distances.</summary>
    internal bool Dropped => Count >= 0 && _limit < Rings;
    private int _cell;
    private int _cellStart;

    internal PropShadowSelection(int models)
    {
        _counts = new int[models * 2];
        _fading = new bool[models * 2];
    }

    /// <summary>Casters per group after Write. A group is twice the model index, plus one for the far mesh.</summary>
    internal ReadOnlySpan<int> Counts => _counts;
    /// <summary>Groups with at least one partly hidden caster, after Write.</summary>
    internal ReadOnlySpan<bool> Fading => _fading;
    internal int Count
    {
        get
        {
            // Casters of a dropped ring can follow its drop.
            if (_used > Capacity || _limit < Rings && _used != _settled) DropOuterRings();
            return _used;
        }
    }

    internal void Reset()
    {
        Array.Clear(_counts);
        Array.Clear(_fading);
        _used = _cell = _cellStart = _settled = 0;
        _limit = Rings;
        _offsets[0] = default;
    }

    /// <summary>Rings are one metre wide. The last one has no outer end.</summary>
    internal static int Ring(float distance) => (int)Math.Min(distance, Rings - 1);

    /// <summary>The casters that follow stand at this offset from the render origin.</summary>
    internal void BeginCell(Vector3 offset)
    {
        // A cell without a caster gives up its place, so there are never more cells than casters.
        if (_used != _cellStart) _cell++;
        _cellStart = _used;
        _offsets[_cell] = Vector128.Create(offset.X, offset.Y, offset.Z, 0).AsUInt32();
    }

    internal void Add(float distance, int group, PropFrameReference reference)
    {
        if (_offsets[_cell].AsSingle().AsVector3() != reference.Offset) BeginCell(reference.Offset);
        AddToCell(distance, group, reference.Payload);
    }

    internal void AddToCell(float distance, int group, uint payload)
    {
        if (_used == Storage) DropOuterRings();
        _payloads[_used] = payload;
        _places[_used++] = (uint)group | (uint)Ring(distance) << 8 | (uint)_cell << 16;
    }

    /// <summary>Add the selected ones of eight neighbouring instances.</summary>
    internal void Add(uint selected, Vector256<float> distances, Vector256<int> groups, Vector256<int> payloads)
    {
        if (_used > Storage - Vector256<int>.Count) DropOuterRings();
        var rings = Vector256.ConvertToInt32(Vector256.Min(distances, Vector256.Create((float)(Rings - 1))));
        var places = groups | rings << 8 | Vector256.Create(_cell << 16);
        if (selected != 0xff)
        {
            // Move the selected lanes to the front. The next casters overwrite the rest.
            var order = Vector256.LoadUnsafe(ref s_laneOrders[selected * 8]);
            places = Vector256.ShuffleNative(places, order);
            payloads = Vector256.ShuffleNative(payloads, order);
        }
        places.AsUInt32().StoreUnsafe(ref _places[_used]);
        payloads.AsUInt32().StoreUnsafe(ref _payloads[_used]);
        _used += BitOperations.PopCount(selected);
    }

    private static readonly int[] s_laneOrders = CreateLaneOrders();

    private static int[] CreateLaneOrders()
    {
        var result = new int[256 * 8];
        for (var selected = 0; selected < 256; selected++)
            for (int lane = 0, next = selected * 8; lane < 8; lane++)
                if ((selected >> lane & 1) != 0) result[next++] = lane;
        return result;
    }

    // Keeps the largest number of complete rings that fits. More casters can only lower that number, so dropping
    // early never removes a caster of the final set. A dropped ring has lost its count and must never come back.
    private void DropOuterRings()
    {
        Span<int> sizes = stackalloc int[Rings];
        sizes.Clear();
        foreach (var place in _places.AsSpan(0, _used))
            sizes[(byte)(place >> 8)]++;
        int limit = 0, sum = 0;
        while (limit < _limit && sum + sizes[limit] <= Capacity)
            sum += sizes[limit++];
        // The offsets move up with their casters.
        int kept = 0, cells = 0, last = -1;
        for (var index = 0; index < _used; index++)
        {
            var place = _places[index];
            if ((byte)(place >> 8) >= limit)
                continue;
            var cell = (int)(place >> 16);
            if (cell != last)
            {
                _offsets[cells++] = _offsets[cell];
                last = cell;
            }
            _payloads[kept] = _payloads[index];
            _places[kept++] = (ushort)place | (uint)(cells - 1) << 16;
        }
        _offsets[cells] = _offsets[_cell];
        (_used, _cell, _cellStart) = (kept, cells, kept);
        (_limit, _settled) = (limit, kept);
    }

    /// <summary>Write the casters ordered by group. The output is only written, from front to back, so it can be upload memory.</summary>
    internal void Write(Span<PropFrameReference> output)
    {
        var places = _places.AsSpan(0, Count);
        Array.Clear(_counts);
        foreach (var place in places)
            _counts[(byte)place]++;
        Span<int> next = stackalloc int[_counts.Length];
        for (int group = 0, start = 0; group < next.Length; group++)
        {
            next[group] = start;
            start += _counts[group];
        }
        for (var index = 0; index < places.Length; index++)
        {
            var place = places[index];
            var payload = _payloads[index];
            if (payload > MaximumPayload) _fading[(byte)place] = true;
            // One store of the whole reference, so the copy below does not wait for two.
            Unsafe.As<PropFrameReference, Vector128<uint>>(ref _ordered[next[(byte)place]++]) =
                _offsets[place >> 16].WithElement(3, payload);
        }
        _ordered.AsSpan(0, places.Length).CopyTo(output);
    }
}

// Opt-in prop shadows (#113). A light sees other props than the camera, so the casters are selected on their own
// from the installed cells. Mesh and range are those of the last drawn frame. A blended model needs no such state:
// its two meshes share the map in the proportion that the same distance gives in the picture.
public sealed partial class PropCellAdmission
{
    /// <summary>Select the installed props that can cast into the column.</summary>
    /// <remarks>Models of casters are admitted, those of fading may fade and those of blended cast with both meshes
    /// between their distances. Progress has one time fade value per cell slot.
    /// The caller holds the stream gate.</remarks>
    internal void SelectShadowCasters(PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column, in PropModelSet casters, in PropModelSet fading,
        ReadOnlySpan<int[]?> payloadBySlot, ReadOnlySpan<float> progress, double distanceFraction, PropShadowSelection selection, in PropModelSet blended = default)
    {
        selection.Reset();
        Span<double> begin = stackalloc double[_models.Length], end = stackalloc double[_models.Length];
        for (var model = 0; model < _models.Length; model++)
            (begin[model], end[model]) = distanceFraction > 0 && fading.Contains(model)
                ? ModelFadeDistances(model, distanceFraction) : (double.MaxValue, double.MaxValue);
        if (_shadowTable is { } table)
        {
            SelectShadowCasters(table, eye, renderOrigin, column, casters, fading, payloadBySlot, progress, begin, end, blended, selection);
            return;
        }
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (_cells[slot] is not { Instances.Length: > 0 } cell || payloadBySlot[slot] is not { } payload)
                continue;
            if (!ReachesColumn(cell, eye, renderOrigin, column, out var center, out var local, out var cellX, out var cellY))
                continue;
            selection.BeginCell(new((float)local.X, (float)local.Y, (float)local.Z));
            var instances = cell.Instances;
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var model = instance.Model;
                if (!casters.Contains(model))
                    continue;
                var time = fading.Contains(model) ? progress[slot] : 1f;
                var t = instance.Data.Translation;
                var reach = (float)column.Radius + ShadowReach(instance.Data.Scale, _models[model]);
                if (MathF.Abs((float)cellX + (t.X * column.X.X + t.Y * column.X.Y + t.Z * column.X.Z)) > reach ||
                    MathF.Abs((float)cellY + (t.X * column.Y.X + t.Y * column.Y.Y + t.Z * column.Y.Z)) > reach)
                    continue;
                double x = center.X + t.X, y = center.Y + t.Y, z = center.Z + t.Z;
                var squared = x * x + y * y + z * z;
                if (squared > (double)_models[model].Range * _models[model].Range)
                    continue;
                var hidden = HiddenPart(Math.Sqrt(squared), time, begin[model], end[model]);
                if (hidden >= 255)
                    continue;
                float nearX = (float)center.X + t.X, nearY = (float)center.Y + t.Y, nearZ = (float)center.Z + t.Z;
                var ringDistance = MathF.Sqrt(nearX * nearX + nearY * nearY + nearZ * nearZ);
                if (blended.Contains(model))
                    AddBlendedCaster(model, Math.Sqrt(squared), hidden, ringDistance, (uint)payload[i], selection);
                else
                    selection.AddToCell(ringDistance, model * 2 + (cell.Near[i] ? 0 : 1),
                        (uint)payload[i] | hidden << PropShadowSelection.HiddenShift);
            }
        }
    }

    // Both parts add up to the whole, so the two patterns of the shader leave no gap between the meshes.
    private void AddBlendedCaster(int model, double distance, uint hidden, float ringDistance, uint payload, PropShadowSelection selection)
    {
        var near = (uint)Math.Round(NearMeshShare(_models[model], distance) * (255 - hidden));
        Add(0, near);
        Add(1, 255 - hidden - near);

        void Add(int lod, uint part)
        {
            if (part != 0)
                selection.AddToCell(ringDistance, model * 2 + lod, payload | (255 - part) << PropShadowSelection.HiddenShift);
        }
    }

    private static uint HiddenPart(double distance, float time, double begin, double end)
    {
        var shown = distance <= begin ? time : time * Math.Clamp((end - distance) / (end - begin), 0, 1);
        return (uint)Math.Ceiling((1 - shown) * 255);
    }

    // The millimetre also covers the rounding of the column test in single precision.
    private static float ShadowReach(float scale, in PropModel model) => (float)((double)scale * model.Radius * 1.0001 + 1e-3);

    /// <summary>Whether a cell that is still fading in can cast into the column. The caller holds the stream gate.</summary>
    internal bool HasFadingShadowCaster(PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column, in PropModelSet fading,
        ReadOnlySpan<float> progress)
    {
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (progress[slot] >= 1 || _cells[slot] is not { Instances.Length: > 0 } cell ||
                !ReachesColumn(cell, eye, renderOrigin, column, out _, out _, out _, out _))
                continue;
            foreach (ref readonly var instance in cell.Instances.AsSpan())
                if (fading.Contains(instance.Model))
                    return true;
        }
        return false;
    }

    /// <summary>Whether a plant that the wind moves can cast into the column. Plants beyond NearEnter stand still.
    /// The caller holds the stream gate.</summary>
    internal bool HasSwayingShadowCaster(PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column, in PropModelSet swaying)
    {
        foreach (var slot in _cells)
        {
            if (slot is not { Instances.Length: > 0 } cell ||
                !ReachesColumn(cell, eye, renderOrigin, column, out var center, out _, out _, out _))
                continue;
            foreach (ref readonly var instance in cell.Instances.AsSpan())
            {
                if (!swaying.Contains(instance.Model))
                    continue;
                var t = instance.Data.Translation;
                // The margin covers the rounding of the same distance in the shader.
                var reach = _models[instance.Model].NearEnter * 1.0001 + 1e-2;
                if (new PropPoint(center.X + t.X, center.Y + t.Y, center.Z + t.Z).LengthSquared < reach * reach)
                    return true;
            }
        }
        return false;
    }

    /// <summary>How far the eye can move before a map of this column needs other casters or another part of a fade.
    /// Inside a fade the map may lag behind by <paramref name="step"/> metres.</summary>
    /// <remarks>The caller holds the stream gate. A change between the two meshes raises the resident revision, and blended models have an eye of their own.</remarks>
    internal double ShadowEyeSlack(PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column, in PropModelSet casters, in PropModelSet fading,
        double distanceFraction, double step)
    {
        var slack = double.MaxValue;
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (_cells[slot] is not { Instances.Length: > 0 } cell)
                continue;
            var local = cell.Origin.RelativeTo(renderOrigin);
            double cellX = Along(local, column.X) - column.CenterX, cellY = Along(local, column.Y) - column.CenterY;
            var wide = column.Radius + cell.Radius * 1.0001 + 1e-3;
            if (Math.Abs(cellX) > wide || Math.Abs(cellY) > wide)
                continue;
            var center = cell.Origin.RelativeTo(eye);
            for (var i = 0; i < cell.Instances.Length; i++)
            {
                ref readonly var instance = ref cell.Instances[i];
                var index = instance.Model;
                if (!casters.Contains(index))
                    continue;
                ref readonly var model = ref _models[index];
                var t = instance.Data.Translation;
                var reach = (float)column.Radius + ShadowReach(instance.Data.Scale, model);
                if (MathF.Abs((float)cellX + Vector3.Dot(t, column.X)) > reach || MathF.Abs((float)cellY + Vector3.Dot(t, column.Y)) > reach)
                    continue;
                var distance = Math.Sqrt(new PropPoint(center.X + t.X, center.Y + t.Y, center.Z + t.Z).LengthSquared);
                var (begin, end) = distanceFraction > 0 && fading.Contains(index)
                    ? ModelFadeDistances(index, distanceFraction) : (double.MaxValue, double.MaxValue);
                slack = Math.Min(slack, end == double.MaxValue ? Math.Abs(distance - model.Range)
                    : Math.Max(distance < begin ? begin - distance : distance - end, step));
            }
        }
        return slack;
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
    }

    private static double Along(PropPoint value, Vector3 axis) => value.X * axis.X + value.Y * axis.Y + value.Z * axis.Z;
}

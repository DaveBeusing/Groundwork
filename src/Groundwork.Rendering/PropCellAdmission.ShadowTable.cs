using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Rendering;

// The casters of every installed cell in one block per cell (#113). A light looks at cells in an order of its own,
// so most of them are not in the processor cache. One block takes a few neighbouring cache lines instead of the
// five objects that hold the same values. Cell.Instances, Cell.Near and the payloads of the renderer stay
// authoritative. The result equals that of the loop over the instances.
public sealed partial class PropCellAdmission
{
    private ShadowTable? _shadowTable;

    /// <summary>Keep the casters of every cell staged from now on in one block. Call once, before the first request.</summary>
    internal void EnableShadowTable(PropModelSet casters)
    {
        if (_generation != 0)
            throw new InvalidOperationException("The shadow table must be enabled before cells are requested.");
        _shadowTable ??= new(_limits.Cells, casters);
    }

    // Seven columns per resident and pending instance, the padding of each cell to eight instances, objects and array
    // headers per cell, and the arrays of the table.
    internal static long ShadowTableUpperBoundBytes(PropCellLimits limits) =>
        28L * ((long)limits.ResidentInstances + limits.PendingInstances) +
        ((long)limits.Cells + limits.PendingCells) * (7 * 28 + 96) + 64L * limits.Cells + 1024;

    // One slot of the table. Source is the payload that the block holds.
    private struct ShadowBlock
    {
        internal int[] Values;
        internal int[]? Source;
        internal PropModelSet Models;
        internal int Count;
        internal bool NearChanged;
        internal bool AnyNear; // Current while NearChanged is false.

        internal readonly int Stride => (Count + ShadowColumns.Width - 1) & ~(ShadowColumns.Width - 1);
        internal readonly Span<int> Column(int column) => Values.AsSpan(column * Stride, Count);
    }

    /// <summary>The casters of one cell, in columns that are padded to eight entries.</summary>
    private sealed class ShadowColumns(int count, PropModelSet models)
    {
        internal const int Width = 8;
        internal const int X = 0, Y = 1, Z = 2, Reach = 3, Group = 4, Payload = 5, Instance = 6, All = 7;
        internal readonly int Count = count;
        internal readonly int Stride = (count + Width - 1) & ~(Width - 1);
        internal readonly PropModelSet Models = models;
        internal readonly int[] Values = GC.AllocateUninitializedArray<int>(((count + Width - 1) & ~(Width - 1)) * All);

        internal long ArrayBytes => Values.Length * (long)sizeof(int);
    }

    private sealed class ShadowTable(int cells, PropModelSet casters)
    {
        private const int Lanes = 4;
        // The spheres of the cells. An empty slot has a negative radius that no column reaches.
        private readonly double[] _x = new double[Padded(cells)], _y = new double[Padded(cells)], _z = new double[Padded(cells)];
        private readonly double[] _radius = Empty(Padded(cells));
        private readonly ShadowBlock[] _blocks = new ShadowBlock[cells];
        private readonly int[] _reached = new int[cells];

        internal long ArrayBytes => 4L * _x.Length * sizeof(double) + _blocks.Length * (long)Unsafe.SizeOf<ShadowBlock>() +
            _reached.Length * (long)sizeof(int);

        private static int Padded(int cells) => (cells + Lanes - 1) & ~(Lanes - 1);

        private static double[] Empty(int cells)
        {
            var result = new double[cells];
            Array.Fill(result, double.NegativeInfinity);
            return result;
        }

        internal ShadowColumns? Pack(Instance[] instances, PropModel[] models)
        {
            var (count, used) = (0, default(PropModelSet));
            foreach (ref readonly var instance in instances.AsSpan())
                if (casters.Contains(instance.Model))
                {
                    count++;
                    used = used.With(instance.Model);
                }
            if (count == 0)
                return null;
            var result = new ShadowColumns(count, used);
            var values = result.Values;
            var stride = result.Stride;
            var position = 0;
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                if (!casters.Contains(instance.Model))
                    continue;
                var translation = instance.Data.Translation;
                values[ShadowColumns.X * stride + position] = BitConverter.SingleToInt32Bits(translation.X);
                values[ShadowColumns.Y * stride + position] = BitConverter.SingleToInt32Bits(translation.Y);
                values[ShadowColumns.Z * stride + position] = BitConverter.SingleToInt32Bits(translation.Z);
                values[ShadowColumns.Reach * stride + position] =
                    BitConverter.SingleToInt32Bits(ShadowReach(instance.Data.Scale, models[instance.Model]));
                values[ShadowColumns.Group * stride + position] = instance.Model * 2 + 1;
                values[ShadowColumns.Instance * stride + position++] = i;
            }
            return result;
        }

        internal void Install(int slot, ShadowColumns? columns, PropPoint origin, double radius)
        {
            if (columns is null)
            {
                Remove(slot);
                return;
            }
            (_x[slot], _y[slot], _z[slot], _radius[slot]) = (origin.X, origin.Y, origin.Z, radius);
            _blocks[slot] = new() { Values = columns.Values, Count = columns.Count, Models = columns.Models, NearChanged = true };
        }

        internal void Remove(int slot)
        {
            _radius[slot] = double.NegativeInfinity;
            _blocks[slot] = default;
        }

        internal void NearChanged(int slot) => _blocks[slot].NearChanged = true;

        /// <summary>The slots whose sphere reaches the column. It is the test of ReachesColumn, four cells at a time.</summary>
        internal ReadOnlySpan<int> Reach(PropPoint renderOrigin, in PropShadowColumn column)
        {
            var count = 0;
            ref var originX = ref MemoryMarshal.GetArrayDataReference(_x);
            ref var originY = ref MemoryMarshal.GetArrayDataReference(_y);
            ref var originZ = ref MemoryMarshal.GetArrayDataReference(_z);
            ref var radius = ref MemoryMarshal.GetArrayDataReference(_radius);
            for (var first = 0; first < _x.Length; first += Lanes)
            {
                var x = Vector256.LoadUnsafe(ref originX, (nuint)first) - Vector256.Create(renderOrigin.X);
                var y = Vector256.LoadUnsafe(ref originY, (nuint)first) - Vector256.Create(renderOrigin.Y);
                var z = Vector256.LoadUnsafe(ref originZ, (nuint)first) - Vector256.Create(renderOrigin.Z);
                var reach = Vector256.Create(column.Radius) + Vector256.LoadUnsafe(ref radius, (nuint)first) * 1.0001 + Vector256.Create(1e-3);
                var along = Vector256.Abs(x * (double)column.X.X + y * (double)column.X.Y + z * (double)column.X.Z - Vector256.Create(column.CenterX));
                var across = Vector256.Abs(x * (double)column.Y.X + y * (double)column.Y.Y + z * (double)column.Y.Z - Vector256.Create(column.CenterY));
                for (var reaching = (Vector256.LessThanOrEqual(along, reach) & Vector256.LessThanOrEqual(across, reach)).ExtractMostSignificantBits();
                     reaching != 0; reaching &= reaching - 1)
                    _reached[count++] = first + BitOperations.TrailingZeroCount(reaching);
            }
            return _reached.AsSpan(0, count);
        }

        internal (PropPoint Origin, double Radius) Sphere(int slot) => (new(_x[slot], _y[slot], _z[slot]), _radius[slot]);

        /// <summary>The casters of a reaching cell with its current meshes and payloads.</summary>
        internal ref readonly ShadowBlock Current(int slot, int[] payload, Cell?[] cells)
        {
            ref var block = ref _blocks[slot];
            if (!ReferenceEquals(block.Source, payload))
            {
                // The renderer allocates the payload of a cell once and never changes it while the cell is installed.
                var target = block.Column(ShadowColumns.Payload);
                var instance = block.Column(ShadowColumns.Instance);
                for (var i = 0; i < target.Length; i++)
                    target[i] = payload[instance[i]];
                block.Source = payload;
            }
            if (block.NearChanged)
            {
                var near = cells[slot]!.Near;
                var target = block.Column(ShadowColumns.Group);
                var instance = block.Column(ShadowColumns.Instance);
                block.AnyNear = false;
                for (var i = 0; i < target.Length; i++)
                {
                    target[i] = (target[i] | 1) - (near[instance[i]] ? 1 : 0);
                    block.AnyNear |= near[instance[i]];
                }
                block.NearChanged = false;
            }
            return ref block;
        }
    }

    private void SelectShadowCasters(ShadowTable table, PropPoint eye, PropPoint renderOrigin, in PropShadowColumn column, in PropModelSet casters,
        in PropModelSet fading, ReadOnlySpan<int[]?> payloadBySlot, ReadOnlySpan<float> progress, ReadOnlySpan<double> begin, ReadOnlySpan<double> end,
        in PropModelSet blended, PropShadowSelection selection)
    {
        // Up to this distance every caster is in range and none fades by distance.
        var whole = double.MaxValue;
        for (var model = 0; model < _models.Length; model++)
            if (casters.Contains(model))
                whole = Math.Min(whole, Math.Min(begin[model], _models[model].Range));
        foreach (var slot in table.Reach(renderOrigin, column))
        {
            if (payloadBySlot[slot] is not { } payload)
                continue;
            var (origin, radius) = table.Sphere(slot);
            var center = origin.RelativeTo(eye);
            var (allFar, outOfRange) = CellDistance(center, radius);
            if (outOfRange)
                continue;
            var time = !fading.IsEmpty ? progress[slot] : 1f;
            ref readonly var block = ref table.Current(slot, payload, _cells);
            var local = origin.RelativeTo(renderOrigin);
            var place = new ShadowPlace(center, local, column, radius);
            selection.BeginCell(new((float)local.X, (float)local.Y, (float)local.Z));
            // The current distance decides the meshes of a blended model. Only far cells whose last meshes agree need no look at it.
            var settled = !block.Models.Intersects(blended) || allFar && !block.AnyNear;
            if (settled && time >= 1 && block.Models.IsWithin(casters) && IsCellWithin(center, radius, whole))
                AddShadowCasters(block, place, column, selection);
            else
                AddShadowCasters(block, place, column, casters, fading, blended, time, begin, end, selection);
        }
    }

    // A cell as seen from the eye and from the middle of the column, and whether all of it lies inside the column.
    private readonly struct ShadowPlace
    {
        internal readonly PropPoint Center;
        internal readonly float X, Y;
        internal readonly bool Inside;

        internal ShadowPlace(PropPoint center, PropPoint local, in PropShadowColumn column, double radius)
        {
            Center = center;
            var x = Along(local, column.X) - column.CenterX;
            var y = Along(local, column.Y) - column.CenterY;
            (X, Y) = ((float)x, (float)y);
            Inside = Math.Abs(x) + radius <= column.Radius && Math.Abs(y) + radius <= column.Radius;
        }
    }

    // Every caster of this cell is fully shown, so only the column decides.
    private static void AddShadowCasters(in ShadowBlock cell, in ShadowPlace place, in PropShadowColumn column, PropShadowSelection selection)
    {
        ref var values = ref MemoryMarshal.GetArrayDataReference(cell.Values);
        for (var i = 0; i < cell.Count; i += ShadowColumns.Width)
        {
            var selected = SelectShadowLanes(ref values, cell, i, place, column, out var distances);
            if (selected != 0)
                selection.Add(selected, distances, Vector256.LoadUnsafe(ref values, (nuint)(ShadowColumns.Group * cell.Stride + i)),
                    Vector256.LoadUnsafe(ref values, (nuint)(ShadowColumns.Payload * cell.Stride + i)));
        }
    }

    // Some casters of this cell are out of range, fading, changing their mesh or not admitted in this frame.
    private void AddShadowCasters(in ShadowBlock cell, in ShadowPlace place, in PropShadowColumn column, in PropModelSet casters,
        in PropModelSet fading, in PropModelSet blended, float time, ReadOnlySpan<double> begin, ReadOnlySpan<double> end, PropShadowSelection selection)
    {
        ref var values = ref MemoryMarshal.GetArrayDataReference(cell.Values);
        for (var i = 0; i < cell.Count; i += ShadowColumns.Width)
            for (var selected = SelectShadowLanes(ref values, cell, i, place, column, out var distances); selected != 0; selected &= selected - 1)
            {
                var lane = BitOperations.TrailingZeroCount(selected);
                ref var x = ref Unsafe.Add(ref values, i + lane);
                var group = Unsafe.Add(ref x, ShadowColumns.Group * cell.Stride);
                var model = group >> 1;
                if (!casters.Contains(model))
                    continue;
                var squared = new PropPoint(place.Center.X + BitConverter.Int32BitsToSingle(x),
                    place.Center.Y + BitConverter.Int32BitsToSingle(Unsafe.Add(ref x, ShadowColumns.Y * cell.Stride)),
                    place.Center.Z + BitConverter.Int32BitsToSingle(Unsafe.Add(ref x, ShadowColumns.Z * cell.Stride))).LengthSquared;
                if (squared > (double)_models[model].Range * _models[model].Range)
                    continue;
                var distance = Math.Sqrt(squared);
                var hidden = HiddenPart(distance, fading.Contains(model) ? time : 1f, begin[model], end[model]);
                if (hidden >= 255)
                    continue;
                var payload = (uint)Unsafe.Add(ref x, ShadowColumns.Payload * cell.Stride);
                if (blended.Contains(model))
                    AddBlendedCaster(model, distance, hidden, distances.GetElement(lane), payload, selection);
                else
                    selection.AddToCell(distances.GetElement(lane), group, payload | hidden << PropShadowSelection.HiddenShift);
            }
    }

    // Eight neighbouring casters against the column, with the operations of the loop over the instances in the same order.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint SelectShadowLanes(ref int values, in ShadowBlock cell, int i, in ShadowPlace place, in PropShadowColumn column,
        out Vector256<float> distances)
    {
        var x = Load(ref values, ShadowColumns.X * cell.Stride + i);
        var y = Load(ref values, ShadowColumns.Y * cell.Stride + i);
        var z = Load(ref values, ShadowColumns.Z * cell.Stride + i);
        var selected = uint.MaxValue >> (32 - Math.Min(ShadowColumns.Width, cell.Count - i));
        if (!place.Inside)
        {
            var reach = Vector256.Create((float)column.Radius) + Load(ref values, ShadowColumns.Reach * cell.Stride + i);
            var along = Vector256.Abs(Vector256.Create(place.X) + (x * column.X.X + y * column.X.Y + z * column.X.Z));
            var across = Vector256.Abs(Vector256.Create(place.Y) + (x * column.Y.X + y * column.Y.Y + z * column.Y.Z));
            selected &= (Vector256.LessThanOrEqual(along, reach) & Vector256.LessThanOrEqual(across, reach)).ExtractMostSignificantBits();
        }
        x += Vector256.Create((float)place.Center.X);
        y += Vector256.Create((float)place.Center.Y);
        z += Vector256.Create((float)place.Center.Z);
        distances = Vector256.Sqrt(x * x + y * y + z * z);
        return selected;

        static Vector256<float> Load(ref int values, int index) => Vector256.LoadUnsafe(ref values, (nuint)index).AsSingle();
    }
}

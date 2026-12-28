using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Rendering;

// Opt-in WP16 packed frame selection (#114). Each staged cell also keeps its translations and
// scales as columns, grouped into one run per model in ordinal order. A frame evaluates four
// instances at a time in the same double arithmetic as SelectFrame and records one visibility and
// one near bit per instance. WriteFrameReferences then writes each selected reference once, at its
// final model/material/LOD, cell-key, ordinal position, and only where it differs from the last
// written one. Cell.Near stays authoritative, so the other selection paths can be mixed freely.
public sealed partial class PropCellAdmission
{
    private const int Lanes = 4;

    private readonly record struct PackedRun(int Model, int Start, int End);

    private readonly record struct PackedModel(double Enter, double Exit, double Range, double Radius);

    private sealed class PackedCell
    {
        // X, Y, Z and scale columns of Stride entries each, padded to whole vectors.
        internal readonly float[] Columns;
        internal readonly int Stride;
        internal readonly int[] Index; // Packed position to instance index.
        internal readonly PackedRun[] Runs;
        internal readonly ulong[] Near; // Mirrors the cell's near flags in packed order while NearCurrent.
        internal bool NearCurrent;

        internal PackedCell(Instance[] instances, int models)
        {
            Stride = (instances.Length + Lanes - 1) & ~(Lanes - 1);
            Columns = new float[4 * Stride];
            Index = new int[instances.Length];
            Near = new ulong[Words(instances.Length)];
            Span<int> next = stackalloc int[models];
            next.Clear();
            foreach (ref readonly var instance in instances.AsSpan())
                next[instance.Model]++;
            var used = 0;
            foreach (var count in next)
                if (count != 0) used++;
            Runs = new PackedRun[used];
            for (int model = 0, start = 0, run = 0; model < models; model++)
            {
                var count = next[model];
                next[model] = start;
                if (count == 0) continue;
                Runs[run++] = new(model, start, start + count);
                start += count;
            }
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var position = next[instance.Model]++;
                var translation = instance.Data.Translation;
                Index[position] = i;
                Columns[position] = translation.X;
                Columns[Stride + position] = translation.Y;
                Columns[2 * Stride + position] = translation.Z;
                Columns[3 * Stride + position] = instance.Data.Scale;
            }
        }

        internal long ArrayBytes => (long)(Columns.Length + Index.Length) * 4 +
            (long)Runs.Length * Unsafe.SizeOf<PackedRun>() + (long)Near.Length * sizeof(ulong);

        internal void LoadNear(bool[] near)
        {
            Array.Clear(Near);
            for (var i = 0; i < Index.Length; i++)
                if (near[Index[i]]) Near[i >> 6] |= 1UL << i;
            NearCurrent = true;
        }
    }

    private sealed class PackedSelection
    {
        internal readonly PackedModel[] Models;
        internal readonly ulong[] Visible, Near;
        internal readonly int[] WordOffsets, VisibleCounts;
        internal readonly double MinimumRange;

        internal PackedSelection(PropCellLimits limits, PropModel[] models)
        {
            Models = Array.ConvertAll(models, static model => new PackedModel((double)model.NearEnter * model.NearEnter,
                (double)model.NearExit * model.NearExit, (double)model.Range * model.Range, model.Radius));
            MinimumRange = models.Min(static model => (double)model.Range);
            // Each cell starts on its own word.
            Visible = new ulong[limits.ResidentInstances / 64 + limits.Cells];
            Near = new ulong[Visible.Length];
            WordOffsets = new int[limits.Cells];
            VisibleCounts = new int[limits.Cells];
        }

        internal long ArrayBytes => (long)Models.Length * Unsafe.SizeOf<PackedModel>() +
            (long)(Visible.Length + Near.Length) * sizeof(ulong) + (long)(WordOffsets.Length + VisibleCounts.Length) * sizeof(int);
    }

    private PackedSelection? _packed;

    internal bool PackedSelectionEnabled => _packed is not null;

    /// <summary>Keep packed columns for every cell staged from now on. Call once, before the first request.</summary>
    internal void EnablePackedSelection()
    {
        if (_generation != 0)
            throw new InvalidOperationException("Packed prop selection must be enabled before cells are requested.");
        _packed ??= new(_limits, _models);
    }

    // Columns, index and near bits per resident and pending instance, run tables, padding, objects and
    // array headers per cell, and the frame bit sets.
    internal static long PackedSelectionUpperBoundBytes(PropCellLimits limits, int models) =>
        21L * ((long)limits.ResidentInstances + limits.PendingInstances) +
        ((long)limits.Cells + limits.PendingCells) * (12L * models + 384) +
        limits.ResidentInstances / 4L + 24L * limits.Cells + 32L * models + 512;

    private static int Words(int instances) => (instances + 63) >> 6;

    /// <summary>Select the frame's visible instances and LODs without materializing records.</summary>
    /// <remarks>The result stays valid for WriteFrameReferences until the next selection or owner mutation.</remarks>
    internal int SelectFramePacked(PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, PropCellKey? required,
        out bool requiredIncluded)
    {
        var packed = _packed ?? throw new InvalidOperationException("Packed prop selection is not enabled.");
        var frame = ActiveFrame();
        if (!eye.IsValid || frustum.Length != 6)
            throw new ArgumentException("A finite eye and six frustum planes are required.");
        foreach (var plane in frustum)
            if (!plane.IsValid)
                throw new ArgumentException("Frustum planes must have unit normals.", nameof(frustum));

        requiredIncluded = required is null;
        _selectionOrder.Prepare(frame);
        var total = 0;
        var offset = 0;
        foreach (var slot in _selectionOrder.Slots)
        {
            packed.VisibleCounts[slot] = 0;
            var cell = _cells[slot]!;
            var replacing = frame.Replacements[slot];
            if ((replacing ? cell.StagedPacked : cell.Packed) is not { Index.Length: > 0 } columns)
                continue;
            if (replacing)
            {
                // Matching ordinals keep their hysteresis state. The resident state can change until this
                // replacement commits, so derive it again for every frame.
                RetainNear(cell);
                columns.LoadNear(cell.StagedNear!);
                columns.NearCurrent = false;
            }
            else if (!columns.NearCurrent)
                columns.LoadNear(cell.Near);

            packed.WordOffsets[slot] = offset;
            var near = packed.Near.AsSpan(offset, columns.Near.Length);
            var visible = packed.Visible.AsSpan(offset, columns.Near.Length);
            offset += near.Length;
            near.Clear();
            var center = (replacing ? cell.StagedOrigin : cell.Origin).RelativeTo(eye);
            var radius = replacing ? cell.StagedRadius : cell.Radius;
            var cellVisible = Classify(center, radius, frustum, out var planes);
            var (allFar, outOfRange) = CellDistance(center, radius);
            if (allFar && (!cellVisible || outOfRange))
                continue;
            var count = 0;
            if (allFar && cellVisible && planes == 0 && IsCellWithin(center, radius, packed.MinimumRange))
            {
                // Every instance test could only pass, and none can be near.
                visible.Fill(ulong.MaxValue);
                visible[^1] >>= -columns.Index.Length;
                foreach (ref readonly var run in columns.Runs.AsSpan())
                    _selectionOrder.MutableCounts[_selectionOrder.ModelGroups[run.Model] + 1] += run.End - run.Start;
                count = columns.Index.Length;
            }
            else
            {
                visible.Clear();
                foreach (ref readonly var run in columns.Runs.AsSpan())
                    count += EvaluateRun(columns, run, packed.Models[run.Model], center, frustum, planes, cellVisible, allFar,
                        visible, near, ref _selectionOrder.MutableCounts[_selectionOrder.ModelGroups[run.Model]]);
            }
            packed.VisibleCounts[slot] = count;
            total += count;
            requiredIncluded |= count != 0 && cell.Key == required;
        }
        frame.Selected = true;
        frame.Packed = true;
        return total;
    }

    // Upper bound on every instance distance, with the same rounding allowance as CellDistance.
    private static bool IsCellWithin(PropPoint center, double radius, double range)
    {
        var length = Math.Sqrt(center.LengthSquared);
        return length + radius + (length + radius + 1) * 1e-9 < range;
    }

    // Same operations and order as the scalar path: widened translation plus cell center, squared length,
    // squared thresholds and plane distances in double. counts addresses the run's near and far groups.
    private static int EvaluateRun(PackedCell cell, in PackedRun run, in PackedModel model, PropPoint center,
        ReadOnlySpan<PropFrustumPlane> frustum, int planes, bool cellVisible, bool allFar,
        Span<ulong> visible, Span<ulong> near, ref int counts)
    {
        ref var columns = ref MemoryMarshal.GetArrayDataReference(cell.Columns);
        var stride = cell.Stride;
        var centerX = Vector256.Create(center.X);
        var centerY = Vector256.Create(center.Y);
        var centerZ = Vector256.Create(center.Z);
        var enter = Vector256.Create(model.Enter);
        var exit = Vector256.Create(model.Exit);
        var range = Vector256.Create(model.Range);
        int nearCount = 0, farCount = 0;
        // Vectors stay aligned to the columns. Lanes of a neighbouring run or the padding are masked off.
        for (var i = run.Start & ~(Lanes - 1); i < run.End; i += Lanes)
        {
            var lanes = 0b1111u;
            if (i < run.Start) lanes &= lanes << (run.Start - i);
            if (i + Lanes > run.End) lanes &= 0b1111u >> (i + Lanes - run.End);
            var x = centerX + Widen(ref columns, i);
            var y = centerY + Widen(ref columns, stride + i);
            var z = centerZ + Widen(ref columns, 2 * stride + i);
            var distance = x * x + y * y + z * z;
            var word = i >> 6;
            var isNear = 0u;
            if (!allFar)
            {
                // Enter never exceeds exit, so a near instance stays near up to exit and any other needs enter.
                isNear = (Vector256.LessThanOrEqual(distance, enter).ExtractMostSignificantBits() |
                    Vector256.LessThanOrEqual(distance, exit).ExtractMostSignificantBits() & (uint)(cell.Near[word] >> i)) & lanes;
                near[word] |= (ulong)isNear << i;
            }
            if (!cellVisible)
                continue;
            var selected = Vector256.LessThanOrEqual(distance, range).ExtractMostSignificantBits() & lanes;
            if (planes != 0 && selected != 0)
            {
                var limit = -(Widen(ref columns, 3 * stride + i) * Vector256.Create(model.Radius)) * Vector256.Create(1.0001);
                for (var rest = planes; rest != 0; rest &= rest - 1)
                {
                    ref readonly var plane = ref frustum[BitOperations.TrailingZeroCount(rest)];
                    var inside = x * Vector256.Create((double)plane.Normal.X) + y * Vector256.Create((double)plane.Normal.Y) +
                        z * Vector256.Create((double)plane.Normal.Z) + Vector256.Create(plane.Offset);
                    selected &= ~Vector256.LessThan(inside, limit).ExtractMostSignificantBits();
                }
            }
            visible[word] |= (ulong)selected << i;
            nearCount += BitOperations.PopCount(selected & isNear);
            farCount += BitOperations.PopCount(selected & ~isNear);
        }
        counts += nearCount;
        Unsafe.Add(ref counts, 1) += farCount;
        return nearCount + farCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Widen(ref float columns, int index) =>
        Vector256.WidenLower(Vector128.LoadUnsafe(ref columns, (nuint)index).ToVector256Unsafe());

    /// <summary>Compare the selected references with the last written ones and update both copies where they differ.</summary>
    /// <remarks>An empty destination only counts. Entries from writtenCount on have no earlier value and always differ.
    /// The destination may be write-combined memory: it is never read.</remarks>
    internal int WriteFrameReferences(PropPoint renderOrigin, ReadOnlySpan<int[]?> payloadBySlot,
        Span<PropFrameReference> written, int writtenCount, Span<PropFrameReference> destination)
    {
        var frame = ActiveFrame();
        if (_packed is not { } packed || !frame.Packed)
            throw new InvalidOperationException("No packed prop selection is available.");
        if (!renderOrigin.IsValid)
            throw new ArgumentException("A finite render origin is required.", nameof(renderOrigin));
        Span<int> cursors = stackalloc int[_selectionOrder.Counts.Length];
        var count = 0;
        for (var group = 0; group < cursors.Length; group++)
        {
            cursors[group] = count;
            count += _selectionOrder.Counts[group];
        }
        if (written.Length < count || !destination.IsEmpty && destination.Length < count || payloadBySlot.Length < _cells.Length)
            throw new ArgumentException("Reference storage must fit the selected instances.", nameof(written));

        var writer = new ReferenceWriter(written, writtenCount, destination);
        foreach (var slot in _selectionOrder.Slots)
        {
            if (packed.VisibleCounts[slot] == 0)
                continue;
            var cell = _cells[slot]!;
            var replacing = frame.Replacements[slot];
            var columns = (replacing ? cell.StagedPacked : cell.Packed)!;
            var payload = payloadBySlot[slot] ??
                throw new InvalidOperationException("Prop visibility references a cell without a payload.");
            var delta = (replacing ? cell.StagedOrigin : cell.Origin).RelativeTo(renderOrigin);
            var reference = Vector128.Create((float)delta.X, (float)delta.Y, (float)delta.Z, 0).AsUInt32();
            var visible = packed.Visible.AsSpan(packed.WordOffsets[slot], columns.Near.Length);
            var near = packed.Near.AsSpan(packed.WordOffsets[slot], columns.Near.Length);
            var uniform = packed.VisibleCounts[slot] == columns.Index.Length && !near.ContainsAnyExcept(0UL);
            foreach (ref readonly var run in columns.Runs.AsSpan())
            {
                var group = _selectionOrder.ModelGroups[run.Model];
                if (uniform)
                {
                    writer.Write(columns.Index.AsSpan(run.Start, run.End - run.Start), payload, reference, ref cursors[group + 1]);
                    continue;
                }
                for (var word = run.Start >> 6; word <= (run.End - 1) >> 6; word++)
                {
                    var selected = visible[word];
                    var first = word << 6;
                    if (first < run.Start) selected &= ulong.MaxValue << run.Start;
                    if (first + 64 > run.End) selected &= ulong.MaxValue >> -run.End;
                    writer.Write(selected & near[word], columns.Index, first, payload, reference, ref cursors[group]);
                    writer.Write(selected & ~near[word], columns.Index, first, payload, reference, ref cursors[group + 1]);
                }
            }
        }
        return writer.Changed;
    }

    private ref struct ReferenceWriter(Span<PropFrameReference> written, int writtenCount, Span<PropFrameReference> destination)
    {
        // Callers size both spans for every selected reference before writing.
        private readonly ref PropFrameReference _written = ref MemoryMarshal.GetReference(written);
        private readonly ref PropFrameReference _destination = ref MemoryMarshal.GetReference(destination);
        private readonly int _writtenCount = writtenCount;
        private readonly bool _store = !destination.IsEmpty;
        internal int Changed;

        internal void Write(ReadOnlySpan<int> index, int[] payload, Vector128<uint> reference, ref int cursor)
        {
            var position = cursor;
            foreach (var instance in index)
                Write(reference.WithElement(3, (uint)payload[instance]), position++);
            cursor = position;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Write(ulong selected, int[] index, int first, int[] payload, Vector128<uint> reference, ref int cursor)
        {
            var position = cursor;
            for (; selected != 0; selected &= selected - 1)
                Write(reference.WithElement(3, (uint)payload[index[first + BitOperations.TrailingZeroCount(selected)]]), position++);
            cursor = position;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Write(Vector128<uint> value, int position)
        {
            ref var last = ref Unsafe.As<PropFrameReference, Vector128<uint>>(ref Unsafe.Add(ref _written, position));
            if (position < _writtenCount)
            {
                // PropFrameReference equality: offsets are finite and compare as floats, so signed zeros match.
                var offsets = Vector128.Equals(last.AsSingle(), value.AsSingle()).AsUInt32() & Vector128.Create(~0u, ~0u, ~0u, 0u);
                if ((offsets | Vector128.Equals(last, value)) == Vector128<uint>.AllBitsSet)
                    return;
            }
            Changed++;
            if (!_store) return;
            last = value;
            Unsafe.As<PropFrameReference, Vector128<uint>>(ref Unsafe.Add(ref _destination, position)) = value;
        }
    }

    // Publish the frame's near bits to the authoritative flags. Only changed instances are touched.
    private bool CommitPackedNear(FrameSelection frame)
    {
        var packed = _packed!;
        var changed = false;
        foreach (var slot in _selectionOrder.Slots)
        {
            var cell = _cells[slot]!;
            var replacing = frame.Replacements[slot];
            if ((replacing ? cell.StagedPacked : cell.Packed) is not { Index.Length: > 0 } columns)
                continue;
            // A replacement's staged flags hold the retained state its bits were evaluated from.
            var flags = replacing ? cell.StagedNear! : cell.Near;
            var selected = packed.Near.AsSpan(packed.WordOffsets[slot], columns.Near.Length);
            for (var word = 0; word < selected.Length; word++)
            {
                var difference = selected[word] ^ columns.Near[word];
                if (difference == 0) continue;
                changed = true;
                for (; difference != 0; difference &= difference - 1)
                {
                    var position = (word << 6) + BitOperations.TrailingZeroCount(difference);
                    flags[columns.Index[position]] = (selected[word] >> position & 1) != 0;
                }
                columns.Near[word] = selected[word];
            }
            columns.NearCurrent = true;
        }
        return changed;
    }

    // Another selection path is about to change this cell's authoritative near flags.
    private static void InvalidatePackedNear(Cell cell)
    {
        if (cell.Packed is { } packed)
            packed.NearCurrent = false;
    }
}

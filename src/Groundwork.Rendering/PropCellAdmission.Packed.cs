using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Rendering;

// WP16 packed frame selection (#114). Each staged cell also keeps its translations and
// scales as columns, grouped into one run per model in ordinal order. A frame evaluates four
// instances at a time in the same double arithmetic as SelectFrame and records one visibility and
// one near bit per instance, but only for runs whose bounding box crosses a limit. The box decides
// every other run as a whole. WriteFrameReferences then writes each selected reference once, at its
// final model/material/LOD, cell-key, ordinal position, and only where it differs from the last
// written one. A cell whose references cannot have changed is skipped. Cell.Near stays authoritative, so the other selection paths can be mixed freely.
public sealed partial class PropCellAdmission
{
    private const int Lanes = 4;
    private const float HorizonPadding = 0.01f;
    // A new terrain window turns the axes of every box. The cells above this limit wait for the next frame and stay visible.
    private const int HorizonBoxesPerFrame = 8192;

    private readonly record struct PackedRun(int Model, int Start, int End);

    // Extent of a run's translations and scales. Every value is one of the run's own column values.
    private readonly record struct PackedBounds(Vector3 Minimum, Vector3 Maximum, float MinimumScale, float MaximumScale);

    // Where a run's near and far references begin in the last written table, and how many there are.
    private readonly record struct PackedPlacement(int NearStart, int NearCount, int FarStart, int FarCount);

    private readonly record struct PackedModel(double Enter, double Exit, double Range, double Radius);

    private sealed class PackedCell
    {
        // X, Y, Z and scale columns of Stride entries each, padded to whole vectors.
        internal readonly float[] Columns;
        internal readonly int Stride;
        internal readonly int[] Index; // Packed position to instance index.
        internal readonly PackedRun[] Runs;
        internal readonly PackedBounds[] Bounds; // Per run.
        internal readonly ulong[] Near; // Mirrors the cell's near flags in packed order while NearCurrent.
        internal bool NearCurrent;
        // The inputs of this cell's references in the table that carries WrittenStamp.
        internal readonly ulong[] WrittenVisible, WrittenNear, WrittenBlend; // No blend words without mesh blending.
        internal readonly PackedPlacement[] WrittenPlacements; // Per run.
        internal long WrittenStamp;
        internal int[]? WrittenPayload;
        internal Vector128<uint> WrittenOffset;
        // The box of all props from the cell's origin in the axes of a horizon, with the radius of every model.
        internal GroundFrame? HorizonFrame;
        internal Vector3 HorizonMinimum, HorizonMaximum;

        internal PackedCell(Instance[] instances, int models, bool blend)
        {
            Stride = (instances.Length + Lanes - 1) & ~(Lanes - 1);
            Columns = new float[4 * Stride];
            Index = new int[instances.Length];
            Near = new ulong[Words(instances.Length)];
            WrittenVisible = new ulong[Near.Length];
            WrittenNear = new ulong[Near.Length];
            WrittenBlend = blend ? new ulong[Near.Length] : [];
            Span<int> next = stackalloc int[models];
            next.Clear();
            foreach (ref readonly var instance in instances.AsSpan())
                next[instance.Model]++;
            var used = 0;
            foreach (var count in next)
                if (count != 0) used++;
            Runs = new PackedRun[used];
            Bounds = new PackedBounds[used];
            WrittenPlacements = new PackedPlacement[used];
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
            for (var run = 0; run < used; run++)
            {
                var (_, start, end) = Runs[run];
                var x = Extent(0, start, end);
                var y = Extent(1, start, end);
                var z = Extent(2, start, end);
                var scale = Extent(3, start, end);
                Bounds[run] = new(new(x.Minimum, y.Minimum, z.Minimum), new(x.Maximum, y.Maximum, z.Maximum),
                    scale.Minimum, scale.Maximum);
            }
        }

        private (float Minimum, float Maximum) Extent(int column, int start, int end)
        {
            var values = Columns.AsSpan(column * Stride + start, end - start);
            float minimum = values[0], maximum = values[0];
            foreach (var value in values)
            {
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
            }
            return (minimum, maximum);
        }

        internal void MeasureHorizonBox(GroundFrame frame, ReadOnlySpan<PackedModel> models)
        {
            var (minimum, maximum) = (new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));
            foreach (ref readonly var run in Runs.AsSpan())
            {
                // Rounding of a position stays below a millimetre.
                var radius = (float)models[run.Model].Radius * 1.0001f;
                for (var i = run.Start; i < run.End; i++)
                {
                    var place = new Vector3(Columns[i], Columns[Stride + i], Columns[2 * Stride + i]);
                    place = new(Vector3.Dot(place, frame.East), Vector3.Dot(place, frame.North), Vector3.Dot(place, frame.Up));
                    var reach = new Vector3(Columns[3 * Stride + i] * radius + HorizonPadding);
                    minimum = Vector3.Min(minimum, place - reach);
                    maximum = Vector3.Max(maximum, place + reach);
                }
            }
            (HorizonFrame, HorizonMinimum, HorizonMaximum) = (frame, minimum, maximum);
        }

        internal long ArrayBytes => (long)(Columns.Length + Index.Length) * 4 +
            (long)Runs.Length * (Unsafe.SizeOf<PackedRun>() + Unsafe.SizeOf<PackedBounds>() + Unsafe.SizeOf<PackedPlacement>()) +
            (3L * Near.Length + WrittenBlend.Length) * sizeof(ulong);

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

    // Columns, index, near and last written bits per resident and pending instance, run tables, padding,
    // objects and array headers per cell, and the frame bit sets.
    internal static long PackedSelectionUpperBoundBytes(PropCellLimits limits, int models) =>
        21L * ((long)limits.ResidentInstances + limits.PendingInstances) +
        ((long)limits.Cells + limits.PendingCells) * (60L * models + 640) +
        limits.ResidentInstances / 4L + 24L * limits.Cells + 32L * models + 512;

    private static int Words(int instances) => (instances + 63) >> 6;

    /// <summary>Select the frame's visible instances and LODs without materializing records.</summary>
    /// <param name="horizon">Skips every cell that the ground hides from this eye, except the required one.</param>
    /// <remarks>The result stays valid for WriteFrameReferences until the next selection or owner mutation.
    /// A hidden cell keeps its near flags up to date, like a cell outside the view.</remarks>
    internal int SelectFramePacked(PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, PropCellKey? required,
        out bool requiredIncluded, ulong blended = 0, GroundHorizon? horizon = null)
    {
        (HiddenCells, HiddenInstances) = (0, 0);
        var boxes = HorizonBoxesPerFrame;
        var packed = _packed ?? throw new InvalidOperationException("Packed prop selection is not enabled.");
        var frame = ActiveFrame();
        if (!eye.IsValid || frustum.Length != 6)
            throw new ArgumentException("A finite eye and six frustum planes are required.");
        foreach (var plane in frustum)
            if (!plane.IsValid)
                throw new ArgumentException("Frustum planes must have unit normals.", nameof(frustum));

        requiredIncluded = required is null;
        _selectionOrder.Prepare(frame);
        var blending = _blend;
        blending?.Begin(blended);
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
            var blend = blending is null ? default : blending.Words.AsSpan(packed.WordOffsets[slot], near.Length);
            blend.Clear();
            var center = (replacing ? cell.StagedOrigin : cell.Origin).RelativeTo(eye);
            var radius = replacing ? cell.StagedRadius : cell.Radius;
            var cellVisible = Classify(center, radius, frustum, out var planes);
            var (allFar, outOfRange) = CellDistance(center, radius);
            if (cellVisible && !outOfRange && horizon?.Frame is { } axes && cell.Key != required &&
                IsHidden(columns, center, horizon, axes, packed.Models, ref boxes))
            {
                cellVisible = false;
                HiddenCells++;
                HiddenInstances += columns.Index.Length;
            }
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
                for (var index = 0; index < columns.Runs.Length; index++)
                {
                    ref readonly var run = ref columns.Runs[index];
                    count += SelectRun(columns, run, columns.Bounds[index], packed.Models[run.Model], center, frustum, planes,
                        cellVisible, allFar, visible, near, blending is not null && blending.Includes(run.Model) ? blend : default,
                        ref _selectionOrder.MutableCounts[_selectionOrder.ModelGroups[run.Model]]);
                }
            }
            packed.VisibleCounts[slot] = count;
            total += count;
            requiredIncluded |= count != 0 && cell.Key == required;
        }
        if (blending is { Admitted: not 0 })
            total += AdmitBlend(blending, packed, total);
        frame.Selected = true;
        frame.Packed = true;
        return total;
    }

    /// <summary>Cells in the view that the last packed selection skipped because the ground hides them.</summary>
    internal int HiddenCells { get; private set; }
    /// <summary>All props of these cells, also those beyond their range.</summary>
    internal int HiddenInstances { get; private set; }

    private static bool IsHidden(PackedCell cell, PropPoint center, GroundHorizon horizon, GroundFrame axes,
        ReadOnlySpan<PackedModel> models, ref int boxes)
    {
        if (cell.HorizonFrame != axes)
        {
            if (boxes <= 0)
                return false;
            boxes -= cell.Index.Length;
            cell.MeasureHorizonBox(axes, models);
        }
        var place = axes.Project(center);
        return horizon.Hides(place + cell.HorizonMinimum, place + cell.HorizonMaximum);
    }

    // Upper bound on every instance distance, with the same rounding allowance as CellDistance.
    private static bool IsCellWithin(PropPoint center, double radius, double range)
    {
        var length = Math.Sqrt(center.LengthSquared);
        return length + radius + (length + radius + 1) * 1e-9 < range;
    }

    // Decides a whole run from its box, or evaluates its instances if they can differ. Every rounded sum
    // and product below repeats the instance test on extreme inputs. IEEE rounding is monotone, so the
    // results bound those of every instance and no tolerance is needed.
    private static int SelectRun(PackedCell cell, in PackedRun run, in PackedBounds bounds, in PackedModel model,
        PropPoint center, ReadOnlySpan<PropFrustumPlane> frustum, int planes, bool cellVisible, bool allFar,
        Span<ulong> visible, Span<ulong> near, Span<ulong> blend, ref int counts)
    {
        double x0 = center.X + bounds.Minimum.X, x1 = center.X + bounds.Maximum.X;
        double y0 = center.Y + bounds.Minimum.Y, y1 = center.Y + bounds.Maximum.Y;
        double z0 = center.Z + bounds.Minimum.Z, z1 = center.Z + bounds.Maximum.Z;
        var (nearX, farX) = Squares(x0, x1);
        var (nearY, farY) = Squares(y0, y1);
        var (nearZ, farZ) = Squares(z0, z1);
        double nearest = nearX + nearY + nearZ, farthest = farX + farY + farZ;

        allFar |= nearest > model.Exit;
        var allNear = !allFar && farthest <= model.Enter;
        var keepsNear = !allFar && nearest > model.Enter && farthest <= model.Exit;
        var runVisible = cellVisible && nearest <= model.Range;
        var crossed = 0;
        for (var rest = runVisible ? planes : 0; rest != 0; rest &= rest - 1)
        {
            var index = BitOperations.TrailingZeroCount(rest);
            ref readonly var plane = ref frustum[index];
            double normalX = plane.Normal.X, normalY = plane.Normal.Y, normalZ = plane.Normal.Z;
            var most = (normalX < 0 ? x0 : x1) * normalX + (normalY < 0 ? y0 : y1) * normalY +
                (normalZ < 0 ? z0 : z1) * normalZ + plane.Offset;
            if (most < -(bounds.MaximumScale * model.Radius) * 1.0001)
            {
                runVisible = false;
                break;
            }
            var least = (normalX < 0 ? x1 : x0) * normalX + (normalY < 0 ? y1 : y0) * normalY +
                (normalZ < 0 ? z1 : z0) * normalZ + plane.Offset;
            if (!(least >= -(bounds.MinimumScale * model.Radius) * 1.0001))
                crossed |= 1 << index;
        }
        if (!(allFar || allNear || keepsNear) || runVisible && (crossed != 0 || !(farthest <= model.Range)))
            return EvaluateRun(cell, run, model, center, frustum, crossed, runVisible, allFar, visible, near, blend, ref counts);

        var nearCount = 0;
        for (var word = run.Start >> 6; word <= (run.End - 1) >> 6; word++)
        {
            var mask = RunMask(run, word);
            var isNear = allNear ? mask : keepsNear ? cell.Near[word] & mask : 0;
            near[word] |= isNear;
            if (!runVisible) continue;
            visible[word] |= mask;
            // Between both distances every instance shows both meshes.
            if (keepsNear && !blend.IsEmpty) blend[word] |= mask;
            nearCount += BitOperations.PopCount(isNear);
        }
        if (!runVisible) return 0;
        var count = run.End - run.Start;
        counts += nearCount;
        Unsafe.Add(ref counts, 1) += count - nearCount;
        return count;
    }

    // Smallest and largest square between two ordered coordinates.
    private static (double Minimum, double Maximum) Squares(double from, double to)
    {
        double first = from * from, second = to * to;
        return (from <= 0 && to >= 0 ? 0 : Math.Min(first, second), Math.Max(first, second));
    }

    // The run's instances inside one word of the cell's bit sets.
    private static ulong RunMask(in PackedRun run, int word)
    {
        var mask = ulong.MaxValue;
        var first = word << 6;
        if (first < run.Start) mask &= ulong.MaxValue << run.Start;
        if (first + 64 > run.End) mask &= ulong.MaxValue >> -run.End;
        return mask;
    }

    // Same operations and order as the scalar path: widened translation plus cell center, squared length,
    // squared thresholds and plane distances in double. counts addresses the run's near and far groups.
    private static int EvaluateRun(PackedCell cell, in PackedRun run, in PackedModel model, PropPoint center,
        ReadOnlySpan<PropFrustumPlane> frustum, int planes, bool cellVisible, bool allFar,
        Span<ulong> visible, Span<ulong> near, Span<ulong> blend, ref int counts)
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
            if (!blend.IsEmpty && !allFar)
                blend[word] |= (ulong)(selected & Vector256.LessThanOrEqual(distance, exit).ExtractMostSignificantBits() &
                    ~Vector256.LessThanOrEqual(distance, enter).ExtractMostSignificantBits()) << i;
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
    /// The destination may be write-combined memory: it is never read. The stamp belongs to the written table and its
    /// destination: zero it whenever anything else changes either of them or the contents of a payload array.</remarks>
    internal int WriteFrameReferences(PropPoint renderOrigin, ReadOnlySpan<int[]?> payloadBySlot,
        Span<PropFrameReference> written, int writtenCount, Span<PropFrameReference> destination, ref long stamp)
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

        var store = !destination.IsEmpty;
        var previous = stamp;
        var next = 0L;
        if (store)
        {
            next = Interlocked.Increment(ref s_referenceStamp);
            stamp = 0; // A write that stops half way leaves no cell to skip.
        }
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
            var blend = _blend is { } blending ? blending.Words.AsSpan(packed.WordOffsets[slot], columns.Near.Length) : default;
            if (previous != 0 && columns.WrittenStamp == previous && ReferenceEquals(columns.WrittenPayload, payload) &&
                columns.WrittenOffset == reference && TrySkip(columns, visible, near, blend, cursors))
            {
                // The last write stored these references here, and since then only other cells' positions changed.
                if (store) columns.WrittenStamp = next;
                continue;
            }
            var uniform = packed.VisibleCounts[slot] == columns.Index.Length && !near.ContainsAnyExcept(0UL) &&
                !blend.ContainsAnyExcept(0UL);
            for (var index = 0; index < columns.Runs.Length; index++)
            {
                ref readonly var run = ref columns.Runs[index];
                var group = _selectionOrder.ModelGroups[run.Model];
                int nearStart = cursors[group], farStart = cursors[group + 1];
                if (uniform)
                    writer.Write(columns.Index.AsSpan(run.Start, run.End - run.Start), payload, reference, ref cursors[group + 1]);
                else for (var word = run.Start >> 6; word <= (run.End - 1) >> 6; word++)
                {
                    var selected = visible[word] & RunMask(run, word);
                    var first = word << 6;
                    var both = blend.IsEmpty ? 0 : blend[word];
                    writer.Write(selected & (near[word] | both), columns.Index, first, payload, reference, ref cursors[group]);
                    writer.Write(selected & (~near[word] | both), columns.Index, first, payload, reference, ref cursors[group + 1]);
                }
                if (store)
                    columns.WrittenPlacements[index] = new(nearStart, cursors[group] - nearStart, farStart, cursors[group + 1] - farStart);
            }
            if (!store) continue;
            visible.CopyTo(columns.WrittenVisible);
            near.CopyTo(columns.WrittenNear);
            blend.CopyTo(columns.WrittenBlend);
            columns.WrittenPayload = payload;
            columns.WrittenOffset = reference;
            columns.WrittenStamp = next;
        }
        if (store) stamp = next;
        return writer.Changed;
    }

    // Distinguishes every stored table of every owner.
    private static long s_referenceStamp;

    // Advances past the cell's references if the last write put the same ones at the same positions.
    private bool TrySkip(PackedCell cell, ReadOnlySpan<ulong> visible, ReadOnlySpan<ulong> near, ReadOnlySpan<ulong> blend,
        Span<int> cursors)
    {
        for (var index = 0; index < cell.Runs.Length; index++)
        {
            var group = _selectionOrder.ModelGroups[cell.Runs[index].Model];
            ref readonly var last = ref cell.WrittenPlacements[index];
            if (last.NearCount != 0 && last.NearStart != cursors[group] || last.FarCount != 0 && last.FarStart != cursors[group + 1])
                return false;
        }
        if (!visible.SequenceEqual(cell.WrittenVisible) || !near.SequenceEqual(cell.WrittenNear) ||
            !blend.SequenceEqual(cell.WrittenBlend))
            return false;
        for (var index = 0; index < cell.Runs.Length; index++)
        {
            var group = _selectionOrder.ModelGroups[cell.Runs[index].Model];
            cursors[group] += cell.WrittenPlacements[index].NearCount;
            cursors[group + 1] += cell.WrittenPlacements[index].FarCount;
        }
        return true;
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
                _shadowTable?.NearChanged(slot);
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
    private void InvalidatePackedNear(int slot, Cell cell)
    {
        _shadowTable?.NearChanged(slot);
        if (cell.Packed is { } packed)
            packed.NearCurrent = false;
    }
}

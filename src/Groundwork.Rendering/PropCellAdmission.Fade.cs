namespace Groundwork.Rendering;

/// <summary>A run of selected references that a fade or a mesh blend can change. Progress is the time part of the fade.</summary>
/// <remarks>Lower and Upper bound the part of the pixels that the run shows of its props. The two meshes of a blended
/// instance meet at the same bound, so together they show every pixel once.</remarks>
internal readonly record struct PropFadeSpan(int Start, int Count, float Progress, float Lower = 0, float Upper = 1) : IComparable<PropFadeSpan>
{
    public int CompareTo(PropFadeSpan other) => Start.CompareTo(other.Start);
}

// Opt-in prop fade (#114). The selected references are ordered by group, then by cell, so every cell is one
// contiguous run inside each group. A fade therefore only splits draws. It changes no reference and no instance.
public sealed partial class PropCellAdmission
{
    // Largest accepted scaled radius per model. It only grows, so the end of a distance fade never moves outwards.
    private double[]? _fadeRadius;

    internal void EnableFade()
    {
        if (_generation != 0)
            throw new InvalidOperationException("Prop fading must be enabled before cells are requested.");
        _fadeRadius ??= new double[_models.Length];
    }

    private void RecordFadeRadius(ReadOnlySpan<PropPlacement> placements)
    {
        if (_fadeRadius is not { } radius) return;
        foreach (ref readonly var item in placements)
            radius[item.ModelIndex] = Math.Max(radius[item.ModelIndex], (double)item.Scale * _models[item.ModelIndex].Radius);
    }

    /// <summary>The eye distances between which the model of a selected group fades out.</summary>
    /// <remarks>The range limits instance origins. Ending one scaled radius earlier hides every part of an instance
    /// before its origin leaves the range.</remarks>
    internal (double Begin, double End) FadeDistances(int group, double fraction) =>
        ModelFadeDistances(_selectionOrder.GroupModel(group), fraction);

    private (double Begin, double End) ModelFadeDistances(int model, double fraction)
    {
        double range = _models[model].Range, end = range - _fadeRadius![model];
        // A model that is larger than its range cannot fade by distance.
        return fraction > 0 && end > 0 ? (Math.Max(0, end - range * fraction), end) : (double.MaxValue, double.MaxValue);
    }

    /// <summary>Find the runs of the last packed reference write that are fading, in table order.</summary>
    /// <remarks>Progress has one entry per cell slot. Returns -1 if the runs do not fit the output. Without fade only the
    /// blended instances are found. They need at most two runs each.</remarks>
    internal int CollectFadeSpans(PropPoint eye, double fraction, ReadOnlySpan<float> progress, Span<PropFadeSpan> output, bool fade = true)
    {
        var frame = ActiveFrame();
        if (_packed is not { } packed || !frame.Packed)
            throw new InvalidOperationException("No packed prop selection is available.");
        Span<int> last = stackalloc int[_selectionOrder.Counts.Length];
        last.Fill(-1);
        var count = 0;
        foreach (var slot in _selectionOrder.Slots)
        {
            if (packed.VisibleCounts[slot] == 0) continue;
            var cell = _cells[slot]!;
            var replacing = frame.Replacements[slot];
            var columns = (replacing ? cell.StagedPacked : cell.Packed)!;
            var offset = packed.WordOffsets[slot];
            var blends = _blend is { Admitted.IsEmpty: false } blending &&
                blending.Words.AsSpan(offset, columns.Near.Length).ContainsAnyExcept(0UL);
            var center = (replacing ? cell.StagedOrigin : cell.Origin).RelativeTo(eye);
            for (var index = 0; index < columns.Runs.Length; index++)
            {
                var model = columns.Runs[index].Model;
                ref readonly var placement = ref columns.WrittenPlacements[index];
                if (placement.NearCount + placement.FarCount == 0) continue;
                var fading = fade && IsFading(cell, replacing, eye, model, fraction, progress[slot]);
                var group = _selectionOrder.ModelGroups[model];
                if (blends && _blend!.Includes(model))
                {
                    ref readonly var run = ref columns.Runs[index];
                    var shown = fade ? progress[slot] : 1;
                    if (!AddBlendSpans(columns, run, offset, far: false, placement.NearStart, center, fading, shown,
                            ref last[group], output, ref count) ||
                        !AddBlendSpans(columns, run, offset, far: true, placement.FarStart, center, fading, shown,
                            ref last[group + 1], output, ref count))
                        return -1;
                    continue;
                }
                if (!fading) continue;
                if (!AddFadeSpan(new(placement.NearStart, placement.NearCount, progress[slot]), ref last[group], output, ref count) ||
                    !AddFadeSpan(new(placement.FarStart, placement.FarCount, progress[slot]), ref last[group + 1], output, ref count))
                    return -1;
            }
        }
        output[..count].Sort();
        return count;
    }

    /// <summary>The same runs for a selection that returned its records.</summary>
    internal int CollectFadeSpans(ReadOnlySpan<VisibleProp> selected, PropPoint eye, double fraction,
        ReadOnlySpan<float> progress, Span<PropFadeSpan> output)
    {
        var frame = ActiveFrame();
        var count = 0;
        for (int group = 0, start = 0; group < _selectionOrder.Counts.Length; group++)
        {
            var end = start + _selectionOrder.Counts[group];
            var model = end == start ? 0 : _selectionOrder.GroupModel(group);
            var last = -1;
            while (start < end)
            {
                var slot = (int)selected[start].CellSlot;
                var next = start + 1;
                while (next < end && selected[next].CellSlot == (uint)slot) next++;
                if (IsFading(_cells[slot]!, frame.Replacements[slot], eye, model, fraction, progress[slot]) &&
                    !AddFadeSpan(new(start, next - start, progress[slot]), ref last, output, ref count))
                    return -1;
                start = next;
            }
        }
        return count;
    }

    private bool IsFading(Cell cell, bool replacing, PropPoint eye, int model, double fraction, float progress) =>
        progress < 1 || !IsCellWithin((replacing ? cell.StagedOrigin : cell.Origin).RelativeTo(eye),
            replacing ? cell.StagedRadius : cell.Radius, ModelFadeDistances(model, fraction).Begin);

    // Joins neighbouring cells of one group that share their progress into one draw.
    private static bool AddFadeSpan(PropFadeSpan span, ref int last, Span<PropFadeSpan> output, ref int count)
    {
        if (span.Count == 0) return true;
        if (last >= 0 && output[last] is var previous && previous.Start + previous.Count == span.Start &&
            previous.Progress == span.Progress && previous.Lower == span.Lower && previous.Upper == span.Upper)
        {
            output[last] = previous with { Count = previous.Count + span.Count };
            return true;
        }
        if (count == output.Length) return false;
        last = count;
        output[count++] = span;
        return true;
    }
}

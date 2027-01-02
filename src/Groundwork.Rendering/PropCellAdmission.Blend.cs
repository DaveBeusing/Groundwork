using System.Numerics;

namespace Groundwork.Rendering;

// Opt-in blending between the two meshes of a model (#114). Between NearEnter and NearExit an instance is selected for
// both meshes, and the draw gives every pixel to one of them. The share depends only on the distance, so the picture and
// the shadow agree without any state. The near flags keep their hysteresis for every frame and model that does not blend.
public sealed partial class PropCellAdmission
{
    /// <summary>Instances that one frame may draw with both meshes. Each of them costs two draws of its own.</summary>
    internal const int MaximumBlendedInstances = 256;

    private sealed class MeshBlend(PropCellLimits limits, int models)
    {
        internal readonly ulong[] Words = new ulong[limits.ResidentInstances / 64 + limits.Cells]; // Offsets as in PackedSelection.
        internal PropModelSet Admitted;

        internal long ArrayBytes => (long)Words.Length * sizeof(ulong);
        internal void Begin(PropModelSet requested) => Admitted = requested & PropModelSet.First(models);
        internal bool Includes(int model) => Admitted.Contains(model);
    }

    private MeshBlend? _blend;

    /// <summary>Models whose instances showed both meshes between their distances in the last selection.</summary>
    internal PropModelSet BlendedModels => _blend?.Admitted ?? default;

    /// <summary>Allow packed selections to select both meshes. Call once, before the first request.</summary>
    internal void EnableMeshBlend()
    {
        if (_generation != 0 || _packed is null)
            throw new InvalidOperationException("Mesh blending needs packed selection and must be enabled before cells are requested.");
        _blend ??= new(_limits, _models.Length);
    }

    // One frame bit per instance, one written bit per resident and pending instance, padding and array headers.
    internal static long MeshBlendUpperBoundBytes(PropCellLimits limits) =>
        ((long)limits.ResidentInstances * 2 + limits.PendingInstances) / 8 +
        48L * ((long)limits.Cells + limits.PendingCells) + 8L * limits.Cells + 128;

    /// <summary>The share of the near mesh at a distance. The far mesh has the rest.</summary>
    internal static double NearMeshShare(in PropModel model, double distance) => distance <= model.NearEnter ? 1 :
        distance >= model.NearExit ? 0 : (model.NearExit - distance) / ((double)model.NearExit - model.NearEnter);

    // Counts the additional references. The model with the most of them switches its mesh at once until the rest fits.
    private int AdmitBlend(MeshBlend blending, PackedSelection packed, int selected)
    {
        Span<int> both = stackalloc int[_models.Length], near = stackalloc int[_models.Length];
        both.Clear();
        near.Clear();
        foreach (var slot in _selectionOrder.Slots)
        {
            if (packed.VisibleCounts[slot] == 0) continue;
            var columns = SelectedColumns(slot);
            var offset = packed.WordOffsets[slot];
            if (!blending.Words.AsSpan(offset, columns.Near.Length).ContainsAnyExcept(0UL)) continue;
            foreach (ref readonly var run in columns.Runs.AsSpan())
                if (blending.Includes(run.Model))
                    for (var word = run.Start >> 6; word <= (run.End - 1) >> 6; word++)
                    {
                        var bits = blending.Words[offset + word] & RunMask(run, word);
                        both[run.Model] += BitOperations.PopCount(bits);
                        near[run.Model] += BitOperations.PopCount(bits & packed.Near[offset + word]);
                    }
        }
        var total = 0;
        foreach (var count in both) total += count;
        var limit = Math.Min(MaximumBlendedInstances, _limits.ResidentInstances - selected);
        while (total > limit)
        {
            var most = 0;
            for (var model = 1; model < both.Length; model++)
                if (both[model] > both[most]) most = model;
            total -= both[most];
            both[most] = 0;
            blending.Admitted = blending.Admitted.Without(most);
            ClearBlend(blending, packed, most);
        }
        for (var model = 0; model < both.Length; model++)
        {
            if (both[model] == 0) continue;
            // An instance that counts as near gets a far reference, and the other way round.
            var group = _selectionOrder.ModelGroups[model];
            _selectionOrder.MutableCounts[group] += both[model] - near[model];
            _selectionOrder.MutableCounts[group + 1] += near[model];
        }
        return total;
    }

    private void ClearBlend(MeshBlend blending, PackedSelection packed, int model)
    {
        foreach (var slot in _selectionOrder.Slots)
        {
            if (packed.VisibleCounts[slot] == 0) continue;
            foreach (ref readonly var run in SelectedColumns(slot).Runs.AsSpan())
                if (run.Model == model)
                    for (var word = run.Start >> 6; word <= (run.End - 1) >> 6; word++)
                        blending.Words[packed.WordOffsets[slot] + word] &= ~RunMask(run, word);
        }
    }

    private PackedCell SelectedColumns(int slot) =>
        (_frame!.Replacements[slot] ? _cells[slot]!.StagedPacked : _cells[slot]!.Packed)!;

    // The runs of one mesh of one cell. Every blended instance gets its own share, and the instances between them only
    // need a run if the cell fades.
    private bool AddBlendSpans(PackedCell columns, in PackedRun run, int offset, bool far, int start, PropPoint center,
        bool fading, float progress, ref int last, Span<PropFadeSpan> output, ref int count)
    {
        ref readonly var model = ref _models[run.Model];
        int position = start, settled = start;
        for (var word = run.Start >> 6; word <= (run.End - 1) >> 6; word++)
        {
            var both = _blend!.Words[offset + word];
            var near = _packed!.Near[offset + word];
            var drawn = _packed.Visible[offset + word] & RunMask(run, word) & ((far ? ~near : near) | both);
            for (; drawn != 0; drawn &= drawn - 1, position++)
            {
                var bit = BitOperations.TrailingZeroCount(drawn);
                if ((both >> bit & 1) == 0) continue;
                var i = (word << 6) + bit;
                double x = center.X + columns.Columns[i], y = center.Y + columns.Columns[columns.Stride + i],
                    z = center.Z + columns.Columns[2 * columns.Stride + i];
                var share = (float)NearMeshShare(model, Math.Sqrt(x * x + y * y + z * z));
                if (fading && !AddFadeSpan(new(settled, position - settled, progress), ref last, output, ref count) ||
                    !AddFadeSpan(far ? new(position, 1, progress, share) : new(position, 1, progress, 0, share),
                        ref last, output, ref count))
                    return false;
                settled = position + 1;
            }
        }
        return !fading || AddFadeSpan(new(settled, position - settled, progress), ref last, output, ref count);
    }
}

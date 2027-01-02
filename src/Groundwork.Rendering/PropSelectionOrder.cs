using System.Runtime.CompilerServices;

namespace Groundwork.Rendering;

public sealed partial class PropCellAdmission
{
    // Same validity window as the selected references: until the next selection.
    // Counts retain stable model/material/LOD order, including empty groups.
    internal ReadOnlySpan<int> SelectedGroupCounts => _selectionOrder.Counts;

    internal static long SelectionOrderUpperBoundBytes(PropCellLimits limits, int models) =>
        (long)limits.ResidentInstances * (Unsafe.SizeOf<VisibleProp>() + 1) +
        8L * limits.Cells + 20L * models + 7 * 32 + 2 * 128;

    // Cells have immutable keys and staged instances have strictly increasing ordinals.
    // Visit cells in key order, then stable-count by the at most 256 model/material/LOD
    // groups. This preserves the complete public order without N log N large-record comparisons.
    private sealed class SelectionOrder
    {
        private readonly PropCellAdmission _owner;
        private readonly VisibleProp[] _scratch;
        private readonly byte[] _groups;
        private readonly int[] _slots, _nearOffsets, _modelGroups, _counts, _starts;
        private readonly Comparison<int> _compareSlots;
        private int _slotCount;
        private bool _dirty = true;

        internal SelectionOrder(PropCellAdmission owner)
        {
            _owner = owner;
            // Passing IComparer<int> to Array.Sort creates a method-group adapter
            // on each dirty cut. Retain the delegate once instead.
            _compareSlots = CompareSlots;
            _scratch = new VisibleProp[owner._limits.ResidentInstances];
            _groups = new byte[owner._limits.ResidentInstances];
            _slots = new int[owner._limits.Cells];
            _nearOffsets = new int[owner._limits.Cells];
            _modelGroups = new int[owner._models.Length];
            _counts = new int[owner._models.Length * 2];
            _starts = new int[_counts.Length];
            // Model identities are unique and immutable; rank them once at admission creation.
            for (var i = 0; i < owner._models.Length; i++)
                for (var j = 0; j < owner._models.Length; j++)
                    if (owner._models[j].Model < owner._models[i].Model ||
                        owner._models[j].Model == owner._models[i].Model &&
                        owner._models[j].Material < owner._models[i].Material)
                        _modelGroups[i] += 2;
        }

        internal long OwnedArrayBytes => (long)_scratch.Length * Unsafe.SizeOf<VisibleProp>() + _groups.Length +
            (long)(_slots.Length + _nearOffsets.Length + _modelGroups.Length + _counts.Length + _starts.Length) * sizeof(int);
        internal ReadOnlySpan<int> Slots => _slots.AsSpan(0, _slotCount);
        internal ReadOnlySpan<int> Counts => _counts;
        internal int NearOffset(int slot) => _nearOffsets[slot];
        internal void Invalidate() => _dirty = true;
        // Compact frame path (#114): reuse the VisibleProp scratch as 16-byte references.
        internal Span<PropFrameReference> ReferenceScratch => System.Runtime.InteropServices.MemoryMarshal.Cast<VisibleProp, PropFrameReference>(_scratch.AsSpan());
        internal byte[] Groups => _groups;
        internal int[] MutableCounts => _counts;
        internal int[] ModelGroups => _modelGroups;

        internal int GroupModel(int group)
        {
            for (var model = 0; model < _modelGroups.Length; model++)
                if (_modelGroups[model] == (group & ~1))
                    return model;
            throw new ArgumentOutOfRangeException(nameof(group));
        }

        internal void Prepare(FrameSelection? frame)
        {
            Array.Clear(_counts);
            if (frame is not null)
            {
                frame.Packed = false; // Every selection starts here; the packed one sets it when complete.
                _owner._blend?.Begin(default);
            }
            var offset = 0;
            if (_dirty) _slotCount = 0;
            for (var slot = 0; slot < _owner._cells.Length; slot++)
            {
                if (_owner._cells[slot] is not { } cell) continue;
                _nearOffsets[slot] = offset;
                offset += frame?.Replacements[slot] == true ? cell.Staged!.Length : cell.Instances.Length;
                if (_dirty) _slots[_slotCount++] = slot;
            }
            if (_dirty)
            {
                _slots.AsSpan(0, _slotCount).Sort(_compareSlots);
                _dirty = false;
            }
        }

        private int CompareSlots(int x, int y) => _owner._cells[x]!.Key.CompareTo(_owner._cells[y]!.Key);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Record(int index, int model, byte lod, VisibleProp visible)
        {
            var group = _modelGroups[model] + lod;
            _scratch[index] = visible;
            _groups[index] = (byte)group;
            _counts[group]++;
        }

        internal void SortGroups(Span<VisibleProp> output, int count)
        {
            var offset = 0;
            for (var group = 0; group < _counts.Length; group++)
            {
                _starts[group] = offset;
                offset += _counts[group];
            }
            for (var i = 0; i < count; i++)
                output[_starts[_groups[i]]++] = _scratch[i];
        }

        internal void ScatterReferences(Span<PropFrameReference> output, int count)
        {
            var offset = 0;
            for (var group = 0; group < _counts.Length; group++)
            {
                _starts[group] = offset;
                offset += _counts[group];
            }
            ReadOnlySpan<PropFrameReference> scratch = ReferenceScratch;
            var groups = _groups;
            var starts = _starts;
            for (var i = 0; i < count; i++)
                output[starts[groups[i]]++] = scratch[i];
        }
    }
}

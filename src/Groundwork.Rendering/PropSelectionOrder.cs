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
    // Visit cells in key order, then stable-count by the at most 96 model/material/LOD
    // groups. This preserves the complete public order without N log N large-record comparisons.
    private sealed class SelectionOrder
    {
        private readonly PropCellAdmission _owner;
        private readonly record struct Reference(int Slot, int InstanceIndex);
        private readonly Reference[] _scratch;
        private readonly byte[] _groups;
        private readonly int[] _slots, _nearOffsets, _modelGroups, _counts, _starts;
        private readonly Comparison<int> _compareSlots;
        private int _slotCount;
        private bool _dirty = true;
        private FrameSelection? _frame;

        internal SelectionOrder(PropCellAdmission owner)
        {
            _owner = owner;
            // Passing IComparer<int> to Array.Sort creates a method-group adapter
            // on each dirty cut. Retain the delegate once instead.
            _compareSlots = CompareSlots;
            _scratch = new Reference[owner._limits.ResidentInstances];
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

        internal long OwnedArrayBytes => (long)_scratch.Length * Unsafe.SizeOf<Reference>() + _groups.Length +
            (long)(_slots.Length + _nearOffsets.Length + _modelGroups.Length + _counts.Length + _starts.Length) * sizeof(int);
        internal ReadOnlySpan<int> Slots => _slots.AsSpan(0, _slotCount);
        internal ReadOnlySpan<int> Counts => _counts;
        internal int NearOffset(int slot) => _nearOffsets[slot];
        internal void Invalidate() => _dirty = true;

        internal void Prepare(FrameSelection? frame)
        {
            _frame = frame;
            Array.Clear(_counts);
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
        internal void Record(int index, int model, byte lod, int slot, int instanceIndex)
        {
            var group = _modelGroups[model] + lod;
            _scratch[index] = new(slot, instanceIndex);
            _groups[index] = (byte)group;
            _counts[group]++;
        }

        internal void RecordCell(int index, int model, byte lod, int slot, int count)
        {
            var group = _modelGroups[model] + lod;
            _groups.AsSpan(index, count).Fill((byte)group);
            _counts[group] += count;
            for (var i = 0; i < count; i++) _scratch[index + i] = new(slot, i);
        }

        internal void SortGroups(Span<VisibleProp> output, int count)
            => SortGroupsCore(output, default, count);

        internal void SortFrameGroups(Span<PropFrameReference> output, int count)
            => SortGroupsCore(default, output, count);

        private void SortGroupsCore(Span<VisibleProp> output, Span<PropFrameReference> compact, int count)
        {
            var offset = 0;
            for (var group = 0; group < _counts.Length; group++)
            {
                _starts[group] = offset;
                offset += _counts[group];
            }
            if (!compact.IsEmpty)
            {
                // Every group already identifies one immutable model/material.
                // Invert its rank once (at most 48 ints / 192 stack bytes), instead
                // of rereading cell, staged and 40-byte instance arrays per output.
                Span<int> modelByRank = stackalloc int[_modelGroups.Length];
                for (var modelIndex = 0; modelIndex < _modelGroups.Length; modelIndex++)
                    modelByRank[_modelGroups[modelIndex] >> 1] = modelIndex;
                for (var i = 0; i < count; i++)
                {
                    var reference = _scratch[i];
                    var group = _groups[i];
                    var model = _owner._models[modelByRank[group >> 1]];
                    compact[_starts[group]++] = new(model.Model, model.Material, (byte)(group & 1),
                        (uint)reference.Slot, reference.InstanceIndex);
                }
                return;
            }
            var previousSlot = -1;
            Instance[] instances = [];
            PropCellKey key = default;
            var seed = _owner._seed;
            var recipe = _owner._recipe;
            for (var i = 0; i < count; i++)
            {
                var reference = _scratch[i];
                if (reference.Slot != previousSlot)
                {
                    previousSlot = reference.Slot;
                    var cell = _owner._cells[reference.Slot]!;
                    instances = _frame?.Replacements[reference.Slot] == true ? cell.Staged! : cell.Instances;
                    key = cell.Key;
                }
                ref readonly var instance = ref instances[reference.InstanceIndex];
                var model = _owner._models[instance.Model];
                var group = _groups[i];
                output[_starts[group]++] = new(new(seed, recipe, key, instance.Ordinal),
                    model.Model, model.Material, (byte)(group & 1), (uint)reference.Slot, reference.InstanceIndex);
            }
        }
    }
}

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

        // Keep the bulk-only branch out of scalar selection's generated hot loop.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void RecordCell(int index, int model, byte lod, int slot, int count)
        {
            if (count == 0) return;
            if (count == 1) { Record(index, model, lod, slot, 0); return; }
            var group = _modelGroups[model] + lod;
            // A whole, uniformly classified cell is one logical run. Only its
            // head is initialized; expansion skips the reserved tail exactly.
            _groups[index] = (byte)group;
            _scratch[index] = new(slot, -count);
            _counts[group] += count;
        }

        private static int ReadRunLength(int marker, int remaining, int cellLength)
        {
            var length = checked(-marker);
            if (length <= 0 || length > remaining || length > cellLength)
                throw new InvalidOperationException("Invalid whole-cell selection run.");
            return length;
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
                var previous = -1;
                Instance[] selected = [];
                for (var i = 0; i < count;)
                {
                    var reference = _scratch[i];
                    if (reference.Slot != previous)
                    {
                        previous = reference.Slot;
                        var cell = _owner._cells[previous]!;
                        selected = _frame?.Replacements[previous] == true ? cell.Staged! : cell.Instances;
                    }
                    var group = _groups[i];
                    if (reference.InstanceIndex < 0)
                    {
                        var length = ReadRunLength(reference.InstanceIndex, count - i, selected.Length);
                        var model = _owner._models[selected[0].Model];
                        var destination = compact.Slice(_starts[group], length);
                        for (var instance = 0; instance < length; instance++)
                            destination[instance] = new(model.Model, model.Material, (byte)(group & 1),
                                (uint)reference.Slot, instance);
                        _starts[group] += length;
                        i += length;
                        continue;
                    }
                    var scalarModel = _owner._models[selected[reference.InstanceIndex].Model];
                    compact[_starts[group]++] = new(scalarModel.Model, scalarModel.Material, (byte)(group & 1),
                        (uint)reference.Slot, reference.InstanceIndex);
                    i++;
                }
                return;
            }
            var previousSlot = -1;
            Instance[] instances = [];
            PropCellKey key = default;
            var seed = _owner._seed;
            var recipe = _owner._recipe;
            for (var i = 0; i < count;)
            {
                var reference = _scratch[i];
                if (reference.Slot != previousSlot)
                {
                    previousSlot = reference.Slot;
                    var cell = _owner._cells[reference.Slot]!;
                    instances = _frame?.Replacements[reference.Slot] == true ? cell.Staged! : cell.Instances;
                    key = cell.Key;
                }
                var group = _groups[i];
                if (reference.InstanceIndex < 0)
                {
                    var length = ReadRunLength(reference.InstanceIndex, count - i, instances.Length);
                    var model = _owner._models[instances[0].Model];
                    var destination = output.Slice(_starts[group], length);
                    for (var index = 0; index < length; index++)
                        destination[index] = new(new(seed, recipe, key, instances[index].Ordinal),
                            model.Model, model.Material, (byte)(group & 1), (uint)reference.Slot, index);
                    _starts[group] += length;
                    i += length;
                    continue;
                }
                ref readonly var instance = ref instances[reference.InstanceIndex];
                var scalarModel = _owner._models[instance.Model];
                output[_starts[group]++] = new(new(seed, recipe, key, instance.Ordinal),
                    scalarModel.Model, scalarModel.Material, (byte)(group & 1), (uint)reference.Slot, reference.InstanceIndex);
                i++;
            }
        }
    }
}

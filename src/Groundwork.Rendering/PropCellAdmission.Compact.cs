using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>16-byte native prop reference: cell offset from the render origin and payload record index.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct PropFrameReference(Vector3 Offset, uint Payload)
{
    public bool Equals(PropFrameReference other) => Offset.Equals(other.Offset) && Payload == other.Payload;
    public override int GetHashCode() => unchecked(Offset.GetHashCode() * -1521134295 + Payload.GetHashCode());
}

public sealed partial class PropCellAdmission
{
    // Opt-in WP16 compact frame selection (#114). Same cells, planes, hysteresis, range and
    // stable model/material/LOD, cell-key, ordinal order as SelectFrame, but each accepted
    // instance is written once as its final 16-byte native reference instead of a 64-byte
    // VisibleProp that the renderer then reads back per instance. Scratch reuses the existing
    // selection scratch, so retained memory and its charged bound are unchanged.
    internal int SelectFrameReferences(PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, PropPoint renderOrigin,
        ReadOnlySpan<int[]?> payloadBySlot, PropCellKey? required, Span<PropFrameReference> output, out bool requiredIncluded)
    {
        var frame = ActiveFrame();
        if (!eye.IsValid || !renderOrigin.IsValid || frustum.Length != 6)
            throw new ArgumentException("A finite eye, render origin and six frustum planes are required.");
        foreach (var plane in frustum)
            if (!plane.IsValid)
                throw new ArgumentException("Frustum planes must have unit normals.", nameof(frustum));
        if (output.Length < frame.Residents || payloadBySlot.Length < _cells.Length)
            throw new ArgumentException("Reference scratch must fit the resident instance count.", nameof(output));

        requiredIncluded = required is null;
        var count = 0;
        _selectionOrder.Prepare(frame);
        var scratch = _selectionOrder.ReferenceScratch;
        var groups = _selectionOrder.Groups;
        var counts = _selectionOrder.MutableCounts;
        var modelGroups = _selectionOrder.ModelGroups;
        // Per-model squared thresholds, exactly as the default path evaluates them in double.
        Span<double> enter = stackalloc double[_models.Length], exit = stackalloc double[_models.Length],
            range = stackalloc double[_models.Length], bound = stackalloc double[_models.Length];
        for (var model = 0; model < _models.Length; model++)
        {
            var descriptor = _models[model];
            enter[model] = (double)descriptor.NearEnter * descriptor.NearEnter;
            exit[model] = (double)descriptor.NearExit * descriptor.NearExit;
            range[model] = (double)descriptor.Range * descriptor.Range;
            bound[model] = descriptor.Radius;
        }
        foreach (var slot in _selectionOrder.Slots)
        {
            if (_cells[slot] is not { } cell)
                continue;
            var replacing = frame.Replacements[slot];
            var instances = replacing ? cell.Staged! : cell.Instances;
            if (instances.Length == 0)
                continue;
            var cellOrigin = replacing ? cell.StagedOrigin : cell.Origin;
            var center = cellOrigin.RelativeTo(eye);
            var radius = replacing ? cell.StagedRadius : cell.Radius;
            var cellVisible = Classify(center, radius, frustum, out var planes);
            var near = frame.Near.AsSpan(_selectionOrder.NearOffset(slot), instances.Length);
            var (allFar, outOfRange) = CellDistance(center, radius);
            if (allFar)
            {
                near.Clear();
                if (!cellVisible || outOfRange)
                    continue;
            }
            var payload = payloadBySlot[slot];
            var delta = cellOrigin.RelativeTo(renderOrigin);
            var offset = new Vector3((float)delta.X, (float)delta.Y, (float)delta.Z);
            var first = count;
            var resident = 0;
            var previous = cell.Near;
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var model = instance.Model;
                var t = instance.Data.Translation;
                double x = center.X + t.X, y = center.Y + t.Y, z = center.Z + t.Z;
                var distance = x * x + y * y + z * z;
                var isNear = false;
                if (!allFar)
                {
                    var wasNear = replacing ? WasNear(cell, instance, ref resident) : previous[i];
                    near[i] = isNear = distance <= (wasNear ? exit[model] : enter[model]);
                }
                if (cellVisible && distance <= range[model] &&
                    (planes == 0 || Intersects(new(x, y, z), (double)instance.Data.Scale * bound[model], frustum, planes)))
                {
                    if (payload is null)
                        throw new InvalidOperationException("Prop visibility references a cell without a payload.");
                    var group = modelGroups[model] + (isNear ? 0 : 1);
                    scratch[count] = new(offset, (uint)payload[i]);
                    groups[count++] = (byte)group;
                    counts[group]++;
                }
            }
            if (count != first && required is { } key && cell.Key == key)
                requiredIncluded = true;
        }
        _selectionOrder.ScatterReferences(output, count);
        frame.Selected = true;
        return count;
    }

    // The selected group index identifies the drawn model descriptor and LOD.
    internal (uint Model, uint Material, byte Lod) SelectedGroupKey(int group)
    {
        var model = _selectionOrder.GroupModel(group);
        return (_models[model].Model, _models[model].Material, (byte)(group & 1));
    }
}

using System.Numerics;

namespace Groundwork.Rendering;

// Renderer-derived immutable geometry metadata. Descriptor-only callers cannot
// supply arbitrary bounds, and default never constitutes a geometry proof.
internal readonly struct PropOpticalModelBounds
{
    internal bool Available { get; }
    internal Vector3 Minimum { get; }
    internal Vector3 Maximum { get; }

    private PropOpticalModelBounds(Vector3 minimum, Vector3 maximum)
    {
        Available = true;
        Minimum = minimum;
        Maximum = maximum;
    }

    internal static bool TryCreate(RenderMesh near, RenderMesh far, out PropOpticalModelBounds bounds)
    {
        bounds = default;
        if (near is null || far is null || near.Positions.IsEmpty || far.Positions.IsEmpty ||
            near.Indices.IsEmpty || far.Indices.IsEmpty) return false;
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        // Include every registered position in both LODs, even unused vertices.
        for (var lod = 0; lod < 2; lod++)
        {
            var mesh = lod == 0 ? near : far;
            foreach (var position in mesh.Positions)
            {
                if (!RenderMesh.IsFinite(position)) return false;
                minimum = Vector3.Min(minimum, position);
                maximum = Vector3.Max(maximum, position);
            }
        }
        bounds = new(minimum, maximum);
        return true;
    }

    /// <summary>A plant in the wind can reach every place inside this sphere.</summary>
    internal PropOpticalModelBounds Enclosing(float radius) =>
        Available ? new(Vector3.Min(Minimum, new(-radius)), Vector3.Max(Maximum, new(radius))) : default;

    internal static long RetainedUpperBoundBytes(int count) =>
        count == 0 ? 0 : 32L + (long)count * System.Runtime.CompilerServices.Unsafe.SizeOf<PropOpticalModelBounds>();
}

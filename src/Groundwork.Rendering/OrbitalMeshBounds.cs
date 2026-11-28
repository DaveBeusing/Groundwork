using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Scene-space bounds for an immutable orbital mesh group.</summary>
public readonly struct OrbitalMeshBounds
{
    private OrbitalMeshBounds(Vector3 minimum, Vector3 maximum)
    {
        Minimum = minimum;
        Maximum = maximum;
        IsValid = true;
    }

    public Vector3 Minimum { get; }
    public Vector3 Maximum { get; }
    public bool IsValid { get; }

    /// <summary>Bounds the translated float positions used by the renderer, including relief.</summary>
    public static bool TryCreate(ReadOnlySpan<Vector3> positions, Vector3 translation, out OrbitalMeshBounds bounds)
    {
        bounds = default;
        if (positions.IsEmpty || !IsFinite(translation))
            return false;

        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var local in positions)
        {
            var position = local + translation;
            if (!IsFinite(position))
                return false;
            minimum = Vector3.Min(minimum, position);
            maximum = Vector3.Max(maximum, position);
        }

        bounds = new OrbitalMeshBounds(minimum, maximum);
        return true;
    }

    internal static bool IsFinite(Vector3 position) =>
        float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
}

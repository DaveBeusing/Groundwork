using System.Numerics;

namespace Groundwork.Rendering.Materials;

/// <summary>An orthonormal basis for a UV-mapped material's tangent-space normal.</summary>
/// <remarks>Positive green follows Bitangent = handedness * cross(Normal, Tangent).</remarks>
public readonly struct MaterialTangentBasis
{
    private MaterialTangentBasis(Vector3 normal, Vector3 tangent, Vector3 bitangent)
    {
        Normal = normal;
        Tangent = tangent;
        Bitangent = bitangent;
        IsValid = true;
    }

    /// <summary>False for the default value and failed creation results.</summary>
    public bool IsValid { get; }
    public Vector3 Normal { get; }
    public Vector3 Tangent { get; }
    public Vector3 Bitangent { get; }

    /// <summary>Normalizes the normal and orthogonalizes the tangent, preserving its orientation.</summary>
    /// <remarks>Rejects nonfinite, zero or parallel vectors and handedness other than +1 or -1.</remarks>
    public static bool TryCreate(Vector3 normal, Vector3 tangent, float handedness, out MaterialTangentBasis basis)
    {
        basis = default;
        if (handedness is not (1f or -1f) || !RenderMesh.IsFinite(normal) || !RenderMesh.IsFinite(tangent))
            return false;

        // Float inputs have products representable in double without overflow or underflow.
        // Cross before normalization also identifies exactly parallel float vectors without
        // introducing a spurious residual through separate normalization and subtraction.
        var x = (double)normal.Y * tangent.Z - (double)normal.Z * tangent.Y;
        var y = (double)normal.Z * tangent.X - (double)normal.X * tangent.Z;
        var z = (double)normal.X * tangent.Y - (double)normal.Y * tangent.X;
        if (!TryNormalize(x, y, z, out var cross) ||
            !TryNormalize(normal.X, normal.Y, normal.Z, out var unitNormal))
            return false;

        var orthogonalTangent = Cross(cross, unitNormal);
        if (!TryNormalize(orthogonalTangent.X, orthogonalTangent.Y, orthogonalTangent.Z, out var unitTangent))
            return false;
        var bitangent = Cross(unitNormal, unitTangent);
        if (!TryNormalize(bitangent.X, bitangent.Y, bitangent.Z, out var unitBitangent))
            return false;

        basis = new(unitNormal, unitTangent, handedness * unitBitangent);
        return true;
    }

    private static Vector3 Cross(Vector3 left, Vector3 right) => new(
        (float)((double)left.Y * right.Z - (double)left.Z * right.Y),
        (float)((double)left.Z * right.X - (double)left.X * right.Z),
        (float)((double)left.X * right.Y - (double)left.Y * right.X));

    private static bool TryNormalize(double x, double y, double z, out Vector3 unit)
    {
        var scale = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
        if (scale == 0)
        {
            unit = default;
            return false;
        }
        x /= scale;
        y /= scale;
        z /= scale;
        var length = Math.Sqrt(x * x + y * y + z * z);
        unit = new((float)(x / length), (float)(y / length), (float)(z / length));
        return true;
    }
}

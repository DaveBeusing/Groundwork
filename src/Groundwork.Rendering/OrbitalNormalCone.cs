using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>
/// A conservative cone containing the outward face normals of one fixed orbital group (#212).
/// </summary>
/// <remarks>The cone describes winding normals of the exact translated float positions, the same
/// orientation that <c>OrbitalShellCertificate</c> proves outward. It certifies no visibility on its own:
/// <see cref="OrbitalHorizon.IsBackFacing"/> uses it only where the horizon was admitted, so the camera is
/// outside a proven closed, opaque, outward shell. There every back-facing triangle lies behind a
/// front-facing part of the same shell. A cone of 90 degrees or more, a nonfinite position or a triangle
/// whose normal cannot be resolved leaves the cone invalid, and an invalid cone never rejects.</remarks>
public readonly struct OrbitalNormalCone
{
    // Normals are computed in binary64 from exact float inputs; this is far above their rounding.
    private const double NormalTolerance = 1e-9;
    // Narrower cones than about 89.9 degrees are useful; wider ones cannot reject from outside a shell.
    private const double MinimumCosine = 1e-3;

    private OrbitalNormalCone(double x, double y, double z, double sine)
    {
        AxisX = x;
        AxisY = y;
        AxisZ = z;
        Sine = sine;
        IsValid = true;
    }

    internal double AxisX { get; }
    internal double AxisY { get; }
    internal double AxisZ { get; }
    /// <summary>Sine of the inflated half-angle.</summary>
    internal double Sine { get; }
    public bool IsValid { get; }

    /// <summary>Bounds the winding normals of every non-degenerate triangle of one group.</summary>
    public static bool TryCreate(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, Vector3 translation,
        out OrbitalNormalCone cone)
    {
        cone = default;
        if (indices.IsEmpty || indices.Length % 3 != 0 || !OrbitalMeshBounds.IsFinite(translation))
            return false;

        // Two passes: the axis is the normalized sum of unit normals, then the widest normal
        // sets the half-angle. Neither pass allocates.
        double sumX = 0, sumY = 0, sumZ = 0;
        var faces = 0;
        for (var index = 0; index < indices.Length; index += 3)
        {
            var status = Normal(positions, indices, index, translation, out var x, out var y, out var z);
            if (status < 0)
                return false;
            if (status == 0)
                continue;
            sumX += x;
            sumY += y;
            sumZ += z;
            faces++;
        }
        var length = Math.Sqrt(sumX * sumX + sumY * sumY + sumZ * sumZ);
        if (faces == 0 || !(length > faces * NormalTolerance))
            return false;
        sumX /= length;
        sumY /= length;
        sumZ /= length;

        var cosine = 1d;
        for (var index = 0; index < indices.Length; index += 3)
        {
            if (Normal(positions, indices, index, translation, out var x, out var y, out var z) == 0)
                continue;
            cosine = Math.Min(cosine, sumX * x + sumY * y + sumZ * z);
        }
        // Inflate the angle for rounding in the normals, the axis and this dot product.
        cosine -= NormalTolerance;
        if (!(cosine > MinimumCosine))
            return false;
        var sine = Math.Min(1, Math.Sqrt((1 - cosine) * (1 + cosine)) + NormalTolerance);
        cone = new OrbitalNormalCone(sumX, sumY, sumZ, sine);
        return true;
    }

    // 1: unit winding normal; 0: exactly degenerate (covers no pixels); -1: unresolved or nonfinite.
    private static int Normal(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, int index,
        Vector3 translation, out double x, out double y, out double z)
    {
        x = y = z = 0;
        if ((uint)indices[index] >= (uint)positions.Length || (uint)indices[index + 1] >= (uint)positions.Length ||
            (uint)indices[index + 2] >= (uint)positions.Length)
            return -1;
        var a = positions[(int)indices[index]] + translation;
        var b = positions[(int)indices[index + 1]] + translation;
        var c = positions[(int)indices[index + 2]] + translation;
        if (!OrbitalMeshBounds.IsFinite(a) || !OrbitalMeshBounds.IsFinite(b) || !OrbitalMeshBounds.IsFinite(c))
            return -1;
        var abX = (double)b.X - a.X;
        var abY = (double)b.Y - a.Y;
        var abZ = (double)b.Z - a.Z;
        var acX = (double)c.X - a.X;
        var acY = (double)c.Y - a.Y;
        var acZ = (double)c.Z - a.Z;
        x = abY * acZ - abZ * acY;
        y = abZ * acX - abX * acZ;
        z = abX * acY - abY * acX;
        if (x == 0 && y == 0 && z == 0)
            return 0;
        // Bound cancellation in the cross product rather than trusting a tiny result.
        var magnitude = Math.Abs(abY * acZ) + Math.Abs(abZ * acY) + Math.Abs(abZ * acX) +
            Math.Abs(abX * acZ) + Math.Abs(abX * acY) + Math.Abs(abY * acX);
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (!double.IsFinite(length) || length <= magnitude * NormalTolerance)
            return -1;
        x /= length;
        y /= length;
        z /= length;
        return 1;
    }
}

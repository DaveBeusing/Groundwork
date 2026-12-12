namespace Groundwork.Voxels;

/// <summary>Certificate of an identical axis plane produced by the existing shifted-triangle arithmetic.</summary>
/// <remarks>Failure to certify leaves the original per-triangle test authoritative.</remarks>
internal readonly record struct VolumeCollisionPlane(byte Axis, double Sign, double Coordinate)
{
    internal bool Valid => Axis is >= 1 and <= 3 && (Sign == 1 || Sign == -1) &&
        double.IsFinite(Coordinate) && Math.Abs(Coordinate) <= 1024;

    internal static VolumeCollisionPlane Create(ReadOnlySpan<VolumeTriangle> triangles, CollisionVector offset)
    {
        if (triangles.IsEmpty) return default;
        var certificate = default(VolumeCollisionPlane);
        foreach (var triangle in triangles)
        {
            // Keep the same addition, subtraction, cross product, length and normalization as Sweep.
            var x = Shift(offset, triangle.A.Position);
            var y = Shift(offset, triangle.B.Position);
            var z = Shift(offset, triangle.C.Position);
            if (!Bounded(x) || !Bounded(y) || !Bounded(z)) return default;
            var face = CollisionVector.Cross(y - x, z - x);
            var faceLength = face.Length;
            if (!(faceLength > 1e-12)) return default;
            face /= faceLength;
            byte axis;
            double sign;
            if ((face.X == 1 || face.X == -1) && face.Y == 0 && face.Z == 0)
            {
                axis = 1; sign = face.X;
            }
            else if (face.X == 0 && (face.Y == 1 || face.Y == -1) && face.Z == 0)
            {
                axis = 2; sign = face.Y;
            }
            else if (face.X == 0 && face.Y == 0 && (face.Z == 1 || face.Z == -1))
            {
                axis = 3; sign = face.Z;
            }
            else return default;
            var coordinate = Component(x, axis);
            if (!SameBits(coordinate, Component(y, axis)) || !SameBits(coordinate, Component(z, axis))) return default;
            var current = new VolumeCollisionPlane(axis, sign, coordinate);
            if (certificate.Axis == 0) certificate = current;
            else if (!certificate.SameAs(in current)) return default;
        }
        return certificate;
    }

    internal bool SameAs(in VolumeCollisionPlane other) => Valid && other.Valid && Axis == other.Axis &&
        SameBits(Sign, other.Sign) && SameBits(Coordinate, other.Coordinate);

    internal bool Rejects(CollisionVector currentA, CollisionVector currentB, CollisionVector lastA,
        CollisionVector lastB, double frontLimit, double backLimit)
    {
        // Sweep validates finite endpoints. A malformed diagnostic call must fall back, never certify rejection.
        if (!Valid || !currentA.Finite || !currentB.Finite || !lastA.Finite || !lastB.Finite) return false;
        var fromA = (Component(currentA, Axis) - Coordinate) * Sign;
        var fromB = (Component(currentB, Axis) - Coordinate) * Sign;
        var toA = (Component(lastA, Axis) - Coordinate) * Sign;
        var toB = (Component(lastB, Axis) - Coordinate) * Sign;
        // Inactive unit-normal components contribute only signed zeros to the original dot product.
        // Their zero sign cannot affect these ordered comparisons, including a signed-zero threshold.
        return Math.Min(Math.Min(fromA, fromB), Math.Min(toA, toB)) >= frontLimit ||
            Math.Max(Math.Max(fromA, fromB), Math.Max(toA, toB)) <= backLimit;
    }

    private static CollisionVector Shift(CollisionVector offset, System.Numerics.Vector3 p) =>
        new(offset.X + p.X, offset.Y + p.Y, offset.Z + p.Z);

    private static bool Bounded(CollisionVector p) => p.Finite &&
        Math.Abs(p.X) <= 1024 && Math.Abs(p.Y) <= 1024 && Math.Abs(p.Z) <= 1024;

    private static double Component(CollisionVector p, byte axis) => axis == 1 ? p.X : axis == 2 ? p.Y : p.Z;
    private static bool SameBits(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
}

namespace Groundwork.Voxels;

internal static class AggregateMath
{
    internal static PlanetVector Add(PlanetVector a, PlanetVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    internal static PlanetVector Subtract(PlanetVector a, PlanetVector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    internal static PlanetVector Scale(PlanetVector v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    internal static double Dot(PlanetVector a, PlanetVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    internal static PlanetVector Cross(PlanetVector a, PlanetVector b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    internal static bool IsFinite(PlanetVector v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    internal static double Length(PlanetVector v)
    {
        double scale = Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        if (scale == 0) return 0;
        PlanetVector n = new(v.X / scale, v.Y / scale, v.Z / scale);
        return scale * Math.Sqrt(Dot(n, n));
    }

    internal static PlanetVector Rotate(PlanetFlightOrientation q, PlanetVector v)
    {
        PlanetVector axis = new(q.X, q.Y, q.Z);
        PlanetVector t = Scale(Cross(axis, v), 2);
        return Add(v, Add(Scale(t, q.W), Cross(axis, t)));
    }

    internal static PlanetVector InverseRotate(PlanetFlightOrientation q, PlanetVector v) => Rotate(new(-q.X, -q.Y, -q.Z, q.W), v);
    internal static PlanetFlightOrientation Multiply(PlanetFlightOrientation a, PlanetFlightOrientation b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    internal static PlanetFlightOrientation Normalize(PlanetFlightOrientation q)
    {
        double scale = Math.Max(Math.Max(Math.Abs(q.X), Math.Abs(q.Y)), Math.Max(Math.Abs(q.Z), Math.Abs(q.W)));
        double x = q.X / scale, y = q.Y / scale, z = q.Z / scale, w = q.W / scale;
        double length = Math.Sqrt(x * x + y * y + z * z + w * w);
        return new(x / length, y / length, z / length, w / length);
    }

    internal static PlanetFlightOrientation Rotation(PlanetVector rotationVector)
    {
        double angle = Length(rotationVector);
        if (angle == 0) return PlanetFlightOrientation.Identity;
        double half = angle * 0.5;
        // The small-angle expression avoids losing the vector part at zero.
        double factor = angle < 1e-8 ? 0.5 - angle * angle / 48 : Math.Sin(half) / angle;
        return new(rotationVector.X * factor, rotationVector.Y * factor, rotationVector.Z * factor, Math.Cos(half));
    }
}

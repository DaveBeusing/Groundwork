namespace Groundwork.Voxels;

/// <summary>A symmetric tensor in local metric axes (kg m² for inertia).</summary>
public readonly record struct AggregateTensor(double XX, double YY, double ZZ, double XY, double XZ, double YZ)
{
    public static AggregateTensor Diagonal(double x, double y, double z) => new(x, y, z, 0, 0, 0);
    public PlanetVector Multiply(PlanetVector v) => new(XX * v.X + XY * v.Y + XZ * v.Z, XY * v.X + YY * v.Y + YZ * v.Z, XZ * v.X + YZ * v.Y + ZZ * v.Z);
    public bool IsPositiveDefinite => TryInverse(out _);

    /// <summary>Inverts a finite SPD tensor using scaled Cholesky pivots bounded away from zero.</summary>
    public bool TryInverse(out AggregateTensor inverse)
    {
        inverse = default;
        if (!double.IsFinite(XX) || !double.IsFinite(YY) || !double.IsFinite(ZZ) || !double.IsFinite(XY) || !double.IsFinite(XZ) || !double.IsFinite(YZ)) return false;
        double scale = Math.Max(XX, Math.Max(YY, ZZ));
        if (!(scale > 0)) return false;
        double a = XX / scale, b = XY / scale, c = XZ / scale, d = YY / scale, e = YZ / scale, f = ZZ / scale;
        const double pivotFloor = 1e-12;
        if (!(a > pivotFloor)) return false;
        double l00 = Math.Sqrt(a), l10 = b / l00, l20 = c / l00;
        double p1 = d - l10 * l10;
        if (!(p1 > pivotFloor)) return false;
        double l11 = Math.Sqrt(p1), l21 = (e - l20 * l10) / l11;
        double p2 = f - l20 * l20 - l21 * l21;
        if (!(p2 > pivotFloor)) return false;
        double l22 = Math.Sqrt(p2);
        // Inverse lower factor B, then A^-1 = B^T B / scale.
        double b00 = 1 / l00, b11 = 1 / l11, b22 = 1 / l22;
        double b10 = -l10 * b00 * b11, b21 = -l21 * b11 * b22;
        double b20 = -(l20 * b00 + l21 * b10) * b22;
        AggregateTensor result = new(
            (b00 * b00 + b10 * b10 + b20 * b20) / scale,
            (b11 * b11 + b21 * b21) / scale,
            b22 * b22 / scale,
            (b10 * b11 + b20 * b21) / scale,
            b20 * b22 / scale, b21 * b22 / scale);
        if (!double.IsFinite(result.XX) || !double.IsFinite(result.YY) || !double.IsFinite(result.ZZ) || !double.IsFinite(result.XY) || !double.IsFinite(result.XZ) || !double.IsFinite(result.YZ)) return false;
        inverse = result;
        return true;
    }

    /// <summary>Returns R I Rᵀ for the supplied unit orientation.</summary>
    public AggregateTensor Rotate(PlanetFlightOrientation orientation)
    {
        PlanetVector x = AggregateMath.InverseRotate(orientation, new(1, 0, 0));
        PlanetVector y = AggregateMath.InverseRotate(orientation, new(0, 1, 0));
        PlanetVector z = AggregateMath.InverseRotate(orientation, new(0, 0, 1));
        return new(AggregateMath.Dot(x, Multiply(x)), AggregateMath.Dot(y, Multiply(y)), AggregateMath.Dot(z, Multiply(z)),
            AggregateMath.Dot(x, Multiply(y)), AggregateMath.Dot(x, Multiply(z)), AggregateMath.Dot(y, Multiply(z)));
    }
}

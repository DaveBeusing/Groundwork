using System.Numerics;
using System.Reflection;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class HorizonConeComparisonTests
{
    private static readonly Func<double, double, bool> ConeComparison =
        (typeof(OrbitalHorizon).GetMethod("IsOutsideHorizonCone", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("The production cone predicate was not found."))
        .CreateDelegate<Func<double, double, bool>>();

    [TestMethod]
    public void SquaredConeComparisonPreservesAdjacentRepresentableThresholds()
    {
        var comparisons = 0;
        for (var exponent = -500; exponent <= 500; exponent += 25)
        foreach (var significand in new[] { 1d, 1.25, 1.9999999999999998 })
        {
            var radius = Math.ScaleB(significand, exponent);
            var squared = radius * radius;
            var band = squared * 1e-14;
            foreach (var distance in Adjacent(squared, 64)
                .Concat(Adjacent(squared - band, 16))
                .Concat(Adjacent(squared + band, 16)))
            {
                ComparePredicate(distance, radius);
                comparisons++;
            }
        }
        Assert.IsGreaterThan(20_000, comparisons);
    }

    [TestMethod]
    public void SquaredConeComparisonPreservesExceptionalAndUnderflowFallbacks()
    {
        double[] radii =
        [
            double.NegativeInfinity, -double.MaxValue, -1, -double.Epsilon, -0d, 0,
            double.Epsilon, Math.ScaleB(1, -1000), Math.ScaleB(1, -800),
            Math.ScaleB(1, -600), Math.ScaleB(1, -530), Math.ScaleB(1, -511),
            1, Math.ScaleB(1, 500), Math.ScaleB(1, 512), Math.ScaleB(1, 800),
            double.MaxValue, double.PositiveInfinity, double.NaN,
        ];
        double[] distances =
        [
            double.NegativeInfinity, -1, -double.Epsilon, -0d, 0, double.Epsilon,
            Math.ScaleB(1, -1022), Math.ScaleB(1, -1000), 1,
            Math.ScaleB(1, 1000), double.MaxValue, double.PositiveInfinity, double.NaN,
        ];
        foreach (var radius in radii)
        {
            foreach (var distance in distances)
                ComparePredicate(distance, radius);
            foreach (var distance in Adjacent(radius * radius, 16))
                ComparePredicate(distance, radius);
        }
    }

    [TestMethod]
    public void PublicHorizonMatchesOriginalForReliefCutsRebasesAndScales()
    {
        float[] scales = [1e-30f, .001f, 1, 4096, 1e10f, 1e20f, 1e30f];
        var comparisons = 0;
        var rejected = 0;
        for (var index = 0; index < 84; index++)
        {
            var scale = scales[index % scales.Length];
            var center = (index & 1) == 0 ? Vector3.Zero : new Vector3(8192, -4096, 128) * scale;
            var direction = Vector3.Normalize(new Vector3(1 + index % 7, 2 + index % 5, 3 + index % 11));
            if ((index & 2) != 0) direction = -direction;
            var eye = center + direction * (30 * scale);
            Assert.IsTrue(OrbitalHorizon.TryCreate(eye, center, 9.5 * scale, 14d * scale,
                .25 * scale, out var horizon));
            var reference = OriginalHorizon.From(horizon);
            ComparePublic(horizon, reference, default);
            for (var x = -15; x <= 15; x += 5)
            for (var y = -15; y <= 15; y += 5)
            for (var z = -15; z <= 15; z += 5)
            {
                var minimum = new Vector3(x, y, z) * scale;
                // Include extended relief as well as small ordinary groups.
                var extent = new Vector3(1, (x + y + z) % 3 == 0 ? 8 : 1, 1) * scale;
                var bounds = Bounds(minimum, minimum + extent, center);
                if (ComparePublic(horizon, reference, bounds)) rejected++;
                comparisons++;
            }
        }
        Assert.IsGreaterThan(28_000, comparisons);
        Assert.IsGreaterThan(100, rejected);
        var validBounds = Bounds(new(-1, -1, -1), new(1, 1, 1));
        Assert.IsFalse(ComparePublic(default, OriginalHorizon.From(default), validBounds));
    }

    [TestMethod]
    public void PublicHorizonMatchesOriginalAtAdjacentRadiusTangents()
    {
        var point = Bounds(new(4, 0, 0), new(4, 0, 0));
        var lower = 1d;
        var upper = 9d;
        Assert.IsFalse(OriginalDecision(lower));
        Assert.IsTrue(OriginalDecision(upper));
        // Locate the actual rounded public-API decision boundary, including its
        // existing margin, rather than assuming an ideal unrounded cone radius.
        for (var iteration = 0; iteration < 128 && Math.BitIncrement(lower) < upper; iteration++)
        {
            var middle = lower + (upper - lower) * .5;
            if (OriginalDecision(middle)) upper = middle;
            else lower = middle;
        }
        var visible = 0;
        var hidden = 0;
        foreach (var radius in Adjacent(lower, 32).Concat(Adjacent(upper, 32)))
        {
            Assert.IsTrue(OrbitalHorizon.TryCreate(new(0, 0, 30), Vector3.Zero,
                radius, 10, .25, out var horizon));
            var reference = OriginalHorizon.From(horizon);
            if (ComparePublic(horizon, reference, point)) hidden++;
            else visible++;
            // Nondegenerate boxes straddling nearby float coordinates retain
            // the same all-eight-corner containment requirement.
            ComparePublic(horizon, reference,
                Bounds(new(MathF.BitDecrement(4), -.00001f, -.00001f),
                    new(MathF.BitIncrement(4), .00001f, .00001f)));
        }
        Assert.IsGreaterThan(0, visible);
        Assert.IsGreaterThan(0, hidden);

        bool OriginalDecision(double radius)
        {
            Assert.IsTrue(OrbitalHorizon.TryCreate(new(0, 0, 30), Vector3.Zero,
                radius, 10, .25, out var horizon));
            return OriginalHorizon.From(horizon).IsOccluded(point);
        }
    }

    private static void ComparePredicate(double squaredDistance, double radius)
    {
        Assert.AreEqual(Math.Sqrt(squaredDistance) >= radius, ConeComparison(squaredDistance, radius),
            $"Squared distance {squaredDistance:R}, radius {radius:R}.");
    }

    private static bool ComparePublic(in OrbitalHorizon candidate, in OriginalHorizon reference,
        in OrbitalMeshBounds bounds)
    {
        var expected = reference.IsOccluded(bounds);
        Assert.AreEqual(expected, candidate.IsOccluded(bounds));
        return expected;
    }

    private static OrbitalMeshBounds Bounds(Vector3 minimum, Vector3 maximum, Vector3 translation = default)
    {
        Assert.IsTrue(OrbitalMeshBounds.TryCreate([minimum, maximum], translation, out var bounds));
        return bounds;
    }

    private static IEnumerable<double> Adjacent(double center, int count)
    {
        yield return center;
        var lower = center;
        var upper = center;
        for (var index = 0; index < count; index++)
        {
            lower = Math.BitDecrement(lower);
            upper = Math.BitIncrement(upper);
            yield return lower;
            yield return upper;
        }
    }

    private readonly record struct OriginalHorizon(Vector3 Center, double AxisX, double AxisY,
        double AxisZ, double CameraDistance, double TangentPlane, double ConeSlope, double Radius)
    {
        public static OriginalHorizon From(OrbitalHorizon horizon) => new(
            Read<Vector3>("_center", horizon), Read<double>("_axisX", horizon), Read<double>("_axisY", horizon), Read<double>("_axisZ", horizon),
            Read<double>("_cameraDistance", horizon), Read<double>("_tangentPlane", horizon), Read<double>("_coneSlope", horizon), Read<double>("_radius", horizon));

        private static T Read<T>(string name, OrbitalHorizon horizon) =>
            (T)(typeof(OrbitalHorizon).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(horizon) ?? throw new InvalidOperationException("Missing horizon field."));

        // Frozen original IsOccluded arithmetic; only field names differ.
        public bool IsOccluded(in OrbitalMeshBounds bounds)
        {
            const double relativeMargin = 1e-12;
            if (Radius <= 0 || !bounds.IsValid)
                return false;
            for (var corner = 0; corner < 8; corner++)
            {
                var x = (double)((corner & 1) == 0 ? bounds.Minimum.X : bounds.Maximum.X) - Center.X;
                var y = (double)((corner & 2) == 0 ? bounds.Minimum.Y : bounds.Maximum.Y) - Center.Y;
                var z = (double)((corner & 4) == 0 ? bounds.Minimum.Z : bounds.Maximum.Z) - Center.Z;
                var depth = x * AxisX + y * AxisY + z * AxisZ;
                var margin = Math.Max(CameraDistance, Math.Abs(x) + Math.Abs(y) + Math.Abs(z)) * relativeMargin;
                if (depth >= TangentPlane - margin)
                    return false;
                var px = x - AxisX * depth;
                var py = y - AxisY * depth;
                var pz = z - AxisZ * depth;
                var lateral = Math.Sqrt(px * px + py * py + pz * pz);
                if (lateral >= (CameraDistance - depth) * ConeSlope - margin)
                    return false;
            }
            return true;
        }
    }
}

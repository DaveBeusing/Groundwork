using System.Numerics;
using System.Reflection;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class HorizonConeComparisonTests
{
    private static readonly MethodInfo ConeCertificate =
        typeof(OrbitalHorizon).GetMethod("BoundsInsideHorizonCone", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("The production box certificate was not found.");

    [TestMethod]
    public void PublicHorizonMatchesOriginalForReliefCutsRebasesAndScales()
    {
        float[] scales = [1e-30f, .001f, 1, 4096, 1e10f, 1e20f, 1e30f];
        var comparisons = 0;
        var rejected = 0;
        var certified = 0;
        var uncertain = 0;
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
                var extent = (Math.Abs((x + y + z) / 5) % 4) switch
                {
                    0 => new Vector3(8, 1, 1),
                    1 => new Vector3(1, 8, 1),
                    2 => new Vector3(1, 1, 8),
                    _ => Vector3.One,
                };
                extent *= scale;
                var bounds = Bounds(minimum, minimum + extent, center);
                if (ComparePublic(horizon, reference, bounds, out var certificate)) rejected++;
                if (certificate) certified++;
                else uncertain++;
                comparisons++;
            }
        }
        Assert.IsGreaterThan(28_000, comparisons);
        Assert.IsGreaterThan(100, rejected);
        Assert.IsGreaterThan(100, certified, "The whole-box certificate must admit actual hidden groups.");
        Assert.IsGreaterThan(100, uncertain, "Limb, visible and extended-relief boxes must retain the corner path.");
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

    private static bool ComparePublic(in OrbitalHorizon candidate, in OriginalHorizon reference,
        in OrbitalMeshBounds bounds) => ComparePublic(candidate, reference, bounds, out _);

    private static bool ComparePublic(in OrbitalHorizon candidate, in OriginalHorizon reference,
        in OrbitalMeshBounds bounds, out bool certified)
    {
        var expected = reference.IsOccluded(bounds);
        Assert.AreEqual(expected, candidate.IsOccluded(bounds));
        // The private certificate is called only after valid bounds and an
        // admitted horizon reach the original first-corner test.
        certified = bounds.IsValid && reference.Radius > 0 &&
            (bool)(ConeCertificate.Invoke(candidate, [bounds])
                ?? throw new InvalidOperationException("No certificate result."));
        if (certified)
            Assert.IsTrue(expected, "A whole-box certificate must imply all original corners are hidden.");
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

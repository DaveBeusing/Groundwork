using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class AuroraSheetTests
{
    private const float Radius = 4096;
    private static readonly RenderAurora Profile = new(Quaternion.Identity, 100, 7, 1, 128, 96, 4);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void OctaveIsPeriodicKeepsUnitMeanAndFadesToOneBelowTheFootprint()
    {
        foreach (var cells in new[] { 512u, 2048u, 8192u })
        {
            double sum = 0;
            for (var index = 0; index < cells * 4; index++)
            {
                var turns = (index + 0.5) / (cells * 4);
                var value = AuroraField.Octave(turns, cells, 42, 0, 0.7);
                Assert.IsTrue(value is >= 0.3 - 1e-9 and <= 2.4 + 1e-9);
                Assert.AreEqual(value, AuroraField.Octave(turns + 3, cells, 42, 0, 0.7), 1e-6);
                sum += value;
            }
            Assert.AreEqual(1, sum / (cells * 4), 0.1);
            Assert.AreEqual(1d, AuroraField.Octave(0.123, cells, 42, 1.5 / cells, 0.7));
        }
        Assert.AreEqual(AuroraField.Octave(1 - 1e-12, 512, 42, 0, 0.7), AuroraField.Octave(0, 512, 42, 0, 0.7), 1e-6);
    }

    [TestMethod]
    public void OvalCentreFollowsTheBrightestLatitudeInBothHemispheres()
    {
        for (var longitude = -3f; longitude < 3; longitude += 0.7f)
        {
            var centre = (float)AuroraField.OvalCentreSine(Profile, longitude);
            var peak = Green(centre, longitude);
            Assert.IsGreaterThan(Green(centre - 0.0009f, longitude), peak);
            Assert.IsGreaterThan(Green(centre + 0.0009f, longitude), peak);
            Assert.AreEqual(peak, Green(-centre, longitude), peak * 0.001f);
        }

        // High in the sheet, where the emission stays below its upper bound.
        static float Green(float latitude, float longitude)
        {
            Assert.IsTrue(AuroraField.TrySample(Profile, Radius, Direction(latitude, longitude) * (Radius + 128 + 62), out var sample));
            return sample.SourceRadiancePerMeter.Y;
        }
    }

    /// <summary>A surface view with the 64-step budget must neither skip a sheet nor show its steps.</summary>
    [TestMethod]
    public void CoarseMarchMatchesAFineMarchAndTheMeanOfThePointField()
    {
        double difference = 0, fineSum = 0, pointSum = 0, coarseSum = 0, pointDifference = 0;
        var eye = Direction(0.766f, 0) * (Radius + 10);
        var up = Vector3.Normalize(eye);
        var north = Vector3.Normalize(Vector3.UnitY - up * up.Y);
        var east = Vector3.Cross(north, up);
        for (var yaw = -1.2f; yaw <= 1.2f; yaw += 0.04f)
        for (var pitch = 0.35f; pitch <= 1.3f; pitch += 0.05f)
        {
            var horizontal = north * MathF.Cos(yaw) + east * MathF.Sin(yaw);
            var ray = Vector3.Normalize(horizontal * MathF.Cos(pitch) + up * MathF.Sin(pitch));
            var coarse = Integrate(eye, ray, 32, true);
            var fine = Integrate(eye, ray, 1024, true);
            var coarsePoint = Integrate(eye, ray, 32, false);
            var finePoint = Integrate(eye, ray, 1024, false);
            difference += Math.Abs(coarse - fine);
            pointDifference += Math.Abs(coarsePoint - finePoint);
            fineSum += fine;
            coarseSum += coarse;
            pointSum += finePoint;
        }
        TestContext.WriteLine($"Relative L1 error of 32 steps: segment={difference / fineSum:F4}; point={pointDifference / pointSum:F4}; " +
            $"mean emission coarse/fine={coarseSum / fineSum:F4}; segment/point={fineSum / pointSum:F4}.");
        Assert.IsGreaterThan(0, fineSum);
        Assert.IsLessThan(0.05, difference / fineSum);
        Assert.IsLessThan(pointDifference / pointSum, difference / fineSum);
        Assert.AreEqual(1, coarseSum / fineSum, 0.02);
        Assert.AreEqual(1, fineSum / pointSum, 0.08);
    }

    [TestMethod]
    public void InvalidSegmentsFailWithoutInventingRadiance()
    {
        var point = Direction(0.766f, 0) * (Radius + 150);
        foreach (var length in new[] { double.NaN, double.PositiveInfinity, -1 })
        {
            Assert.IsFalse(AuroraField.TrySampleSegment(Profile, Radius, point, Vector3.UnitY, length, 0, out var first));
            Assert.IsFalse(AuroraField.TrySampleSegment(Profile, Radius, point, Vector3.UnitY, 1, length, out var second));
            Assert.AreEqual(default, first);
            Assert.AreEqual(default, second);
        }
        foreach (var ray in new[] { Vector3.UnitY * 2, new Vector3(float.NaN, 0, 0) })
            Assert.IsFalse(AuroraField.TrySampleSegment(Profile, Radius, point, ray, 1, 0, out _));
    }

    private static double Integrate(Vector3 eye, Vector3 ray, int steps, bool segment)
    {
        var start = Exit(eye, ray, Radius + Profile.BaseAltitudeMeters);
        var length = (Exit(eye, ray, Radius + Profile.BaseAltitudeMeters + Profile.ThicknessMeters) - start) / steps;
        double sum = 0;
        for (var step = 0; step < steps; step++)
        {
            var point = eye + ray * (float)(start + (step + 0.5) * length);
            Assert.IsTrue(segment
                ? AuroraField.TrySampleSegment(Profile, Radius, point, ray, length, 0, out var sample)
                : AuroraField.TrySample(Profile, Radius, point, out sample));
            sum += sample.SourceRadiancePerMeter.Y * length;
        }
        return sum;
    }

    private static double Exit(Vector3 eye, Vector3 ray, double radius)
    {
        var along = (double)Vector3.Dot(eye, ray);
        return -along + Math.Sqrt(along * along - eye.LengthSquared() + radius * radius);
    }

    private static Vector3 Direction(float latitudeSine, float longitude)
    {
        var radial = MathF.Sqrt(1 - latitudeSine * latitudeSine);
        return new(radial * MathF.Cos(longitude), latitudeSine, radial * MathF.Sin(longitude));
    }
}

using static Groundwork.Voxels.Tests.VolumeCollisionCertificateTests;

namespace Groundwork.Voxels.Tests;

// Separate class: the protected diagnostic CI step counts VolumeCollisionCertificateTests cases exactly.
[TestClass]
public sealed class VolumeCollisionProjectedContactTests
{
    [TestMethod]
    public void ProjectedContactEscapesRecordedSlopeStallWithoutPenetratingPlane()
    {
        using var fixture = new Fixture(Slope());
        var origin = fixture.Generation.Selection.Minimum.Vertex(0, 0, 0);
        var p = new PlanetVector(origin.X + FaceStart.X, origin.Y + FaceStart.Y, origin.Z + FaceStart.Z);
        var original = new LooseBodyHoldTrace(false);
        var baseline = Sweep(fixture, FaceStart, FaceMotion, VolumeQueryLimits.Default, original);
        Assert.AreEqual(64, original.IterationCount, "The fixture must reproduce the recorded grazing stall.");
        var trace = new LooseBodyHoldTrace(false);
        var manifold = default(VolumeCollisionContactManifold);
        var result = VolumeCollision.Sweep(fixture.Generation, new(p, p, Radius), FaceMotion.Planet,
            VolumeQueryLimits.Default, ref manifold, trace: trace, projectedContact: true);
        Assert.AreEqual(VolumeQueryStatus.Contact, result.Status);
        Assert.IsLessThanOrEqualTo(VolumeCollision.ProjectedStallIterations, trace.IterationCount);
        Assert.IsLessThan(baseline.TriangleTests, result.TriangleTests);
        var q = FaceStart + FaceMotion * result.Fraction;
        double distance = (q.Z - 56 - q.X / 8) / Math.Sqrt(1 + 1d / 64);
        Assert.IsTrue(distance >= Radius && distance <= Radius + Skin, $"Plane distance {distance:R}");
        // The projected bound may only lengthen the safe step: it never stops before the
        // original certificate, and the affine plane distance above proves it stays outside.
        Assert.IsGreaterThanOrEqualTo(baseline.Fraction, result.Fraction);
    }
}

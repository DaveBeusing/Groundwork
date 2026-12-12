using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionPlaneTests
{
    [TestMethod]
    public void CertificatesRequireOneExactShiftedOrientedPlaneAcrossEveryTriangle()
    {
        foreach (byte axis in (ReadOnlySpan<byte>)[1, 2, 3])
        foreach (int sign in (ReadOnlySpan<int>)[-1, 1])
        {
            var triangle = Triangle(axis, sign, 7);
            var offset = new CollisionVector(11, 13, 17);
            var plane = VolumeCollisionPlane.Create([triangle, triangle], offset);
            Assert.IsTrue(plane.Valid);
            Assert.AreEqual(axis, plane.Axis);
            Assert.AreEqual((double)sign, plane.Sign);
            Assert.AreEqual(7 + Component(offset, axis), plane.Coordinate);
            Assert.IsTrue(plane.SameAs(in plane));
            Assert.AreEqual(default, VolumeCollisionPlane.Create([triangle, Triangle(axis, -sign, 7)], offset));
            Assert.AreEqual(default, VolumeCollisionPlane.Create([triangle, Triangle(axis, sign, MathF.BitIncrement(7))], offset));
            var otherAxis = axis == 3 ? (byte)1 : (byte)(axis + 1);
            Assert.AreEqual(default, VolumeCollisionPlane.Create([triangle, Triangle(otherAxis, sign, 7)], offset));
        }
        Assert.AreEqual(default, VolumeCollisionPlane.Create([], default));
        Assert.IsFalse(default(VolumeCollisionPlane).SameAs(default));
        Assert.IsFalse(new VolumeCollisionPlane(4, 1, 0).Valid);
        Assert.IsFalse(new VolumeCollisionPlane(1, 0, 0).Valid);
        Assert.IsFalse(new VolumeCollisionPlane(1, double.NaN, 0).Valid);
        Assert.IsFalse(new VolumeCollisionPlane(1, 1, double.NaN).Valid);
        var positiveZero = new VolumeCollisionPlane(3, 1, 0d);
        var negativeZero = new VolumeCollisionPlane(3, 1, -0d);
        Assert.IsFalse(positiveZero.SameAs(in negativeZero));
    }

    [TestMethod]
    public void CertificationUsesPostOffsetRoundingAndTheOriginalFaceLengthThreshold()
    {
        var triangle = Triangle(3, 1, 0);
        var tinyTilt = triangle with { B = triangle.B with { Position = new(1, 0, float.Epsilon) } };
        Assert.AreEqual(default, VolumeCollisionPlane.Create([tinyTilt], default));
        // The shifted input really is flat: do not certify an unshifted or approximate normal instead.
        var rounded = VolumeCollisionPlane.Create([tinyTilt], new(0, 0, 64));
        Assert.IsTrue(rounded.Valid);
        Assert.AreEqual(64d, rounded.Coordinate);
        Assert.IsTrue(rounded.Rejects(new(0, 0, 65), new(1, 1, 65), new(0, 0, 66), new(1, 1, 66), .2, -.2));
        var degenerate = triangle with { C = triangle.B };
        Assert.AreEqual(default, VolumeCollisionPlane.Create([degenerate], default));
        float small = MathF.ScaleB(1, -20), larger = MathF.ScaleB(1, -19);
        var belowThreshold = triangle with { B = triangle.B with { Position = new(small, 0, 0) }, C = triangle.C with { Position = new(0, small, 0) } };
        var aboveThreshold = triangle with { B = triangle.B with { Position = new(larger, 0, 0) }, C = triangle.C with { Position = new(0, larger, 0) } };
        Assert.AreEqual(default, VolumeCollisionPlane.Create([belowThreshold], default));
        Assert.IsTrue(VolumeCollisionPlane.Create([aboveThreshold], default).Valid);
        // A non-axis face never becomes an axis certificate merely because it is close.
        Assert.AreEqual(default, VolumeCollisionPlane.Create([triangle with { C = triangle.C with { Position = new(0, 1, 1e-5f) } }], default));
        var signedZero = triangle with { B = triangle.B with { Position = new(1, 0, -0f) } };
        Assert.AreEqual(default, VolumeCollisionPlane.Create([signedZero], new(0, 0, -0d)));
    }

    [TestMethod]
    public void NonfiniteOrOutOfRangeShiftedVerticesAndMalformedCallsNeverReject()
    {
        var triangle = Triangle(3, 1, 0);
        foreach (float invalid in (ReadOnlySpan<float>)[float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1025])
        {
            var changed = triangle with { A = triangle.A with { Position = new(invalid, 0, 0) } };
            Assert.AreEqual(default, VolumeCollisionPlane.Create([changed], default));
        }
        Assert.AreEqual(default, VolumeCollisionPlane.Create([triangle], new(double.NaN, 0, 0)));
        Assert.AreEqual(default, VolumeCollisionPlane.Create([triangle], new(0, double.PositiveInfinity, 0)));
        Assert.AreEqual(default, VolumeCollisionPlane.Create([triangle], new(1024, 0, 0)));
        Assert.IsTrue(VolumeCollisionPlane.Create([triangle], new(1023, 0, 0)).Valid);
        var plane = VolumeCollisionPlane.Create([triangle], default);
        var good = new CollisionVector(1, 2, 3);
        foreach (double invalid in (ReadOnlySpan<double>)[double.NaN, double.PositiveInfinity, double.NegativeInfinity])
        foreach (byte axis in (ReadOnlySpan<byte>)[1, 2, 3])
        {
            var bad = SetComponent(good, axis, invalid);
            Assert.IsFalse(plane.Rejects(bad, good, good, good, .25, -.25));
            Assert.IsFalse(plane.Rejects(good, bad, good, good, .25, -.25));
            Assert.IsFalse(plane.Rejects(good, good, bad, good, .25, -.25));
            Assert.IsFalse(plane.Rejects(good, good, good, bad, .25, -.25));
        }
        Assert.IsFalse(default(VolumeCollisionPlane).Rejects(good, good, good, good, .25, -.25));
    }

    [TestMethod]
    public void FourEndpointThresholdPredicatesMatchTheOriginalDotProductsForEveryAxisAndWinding()
    {
        const double front = .25 - 1e-4, back = -.25 + 1e-4;
        ReadOnlySpan<double> distances = [Math.BitDecrement(back), back, Math.BitIncrement(back),
            0, Math.BitDecrement(front), front, Math.BitIncrement(front)];
        foreach (byte axis in (ReadOnlySpan<byte>)[1, 2, 3])
        foreach (int sign in (ReadOnlySpan<int>)[-1, 1])
        {
            var triangle = Triangle(axis, sign, 0);
            var plane = VolumeCollisionPlane.Create([triangle], default);
            Assert.IsTrue(plane.Valid);
            foreach (double fromA in distances)
            foreach (double fromB in distances)
            foreach (double toA in distances)
            foreach (double toB in distances)
            {
                var a = SetComponent(new(3, 5, 7), axis, fromA * sign);
                var b = SetComponent(new(-9, 2, -4), axis, fromB * sign);
                var c = SetComponent(new(11, -8, 6), axis, toA * sign);
                var d = SetComponent(new(-1, -3, 13), axis, toB * sign);
                Assert.AreEqual(OriginalRejects(triangle, default, a, b, c, d, front, back), plane.Rejects(a, b, c, d, front, back));
            }
            var zero = SetComponent(default, axis, -0d);
            Assert.AreEqual(OriginalRejects(triangle, default, zero, zero, zero, zero, -0d, 0d),
                plane.Rejects(zero, zero, zero, zero, -0d, 0d));
        }
    }

    [TestMethod]
    public void PlanOriginMismatchFallsBackToTheActualContactPlane()
    {
        var source = new VoidSource();
        var originalSelection = VolumeStreamingSelection.Select(source.Descriptor, new(0, 0, 16), new(1, 0, 0));
        var movedSelection = VolumeStreamingSelection.Select(source.Descriptor, new(0, 0, 48), new(1, 0, 0));
        if (movedSelection.Minimum == originalSelection.Minimum)
            movedSelection = VolumeStreamingSelection.Select(source.Descriptor, new(0, 0, 80), new(1, 0, 0));
        Assert.AreNotEqual(originalSelection.Minimum, movedSelection.Minimum);
        var store = new PlanetBrickStore(source,
            (long)originalSelection.Requests.Length * PlanetBrickStore.BrickPayloadBytes, originalSelection.Requests.Length);
        foreach (var request in originalSelection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
        var plan = VolumeMeshPlan.TryCreate(store, originalSelection.Requests, 1, long.MaxValue);
        Assert.IsNotNull(plan);
        var a = new VolumeVertex(new(-4, -4, 16), Vector3.UnitZ, 1);
        var b = a with { Position = new(4, -4, 16) };
        var c = a with { Position = new(4, 4, 16) };
        var d = a with { Position = new(-4, 4, 16) };
        using var artifacts = new VolumeArtifacts(store, plan,
            [new PlanetVolumeMesh(source.Descriptor, default, 1, 0, plan.Identity, [new(a, b, c), new(a, c, d)])]);
        var cachedPlane = artifacts.CollisionHierarchy[0][0].Plane;
        Assert.IsTrue(cachedPlane.Valid);
        // Construction must certify the coordinates actually shifted by the retained plan origin.
        Assert.AreEqual(16d - originalSelection.Minimum.Vertex(0, 0, 0).Z, cachedPlane.Coordinate);
        var body = new VolumeCapsule(new(0, 0, 20), new(0, 0, 20), .25);
        var displacement = new PlanetVector(0, 0, -8);
        var matching = new VolumeGeneration(1, VolumeWorkClass.Movement, originalSelection, 0, 1, default,
            100000, default, source) { Artifacts = artifacts };
        var mismatched = new VolumeGeneration(2, VolumeWorkClass.Movement, movedSelection, 0, 1, default,
            100000, default, source) { Artifacts = artifacts };
        var current = VolumeCollision.Local(mismatched, body.A);
        var end = VolumeCollision.Local(mismatched, new(0, 0, 12));
        // This is the dangerous optimization: using the old certificate under the new origin
        // would reject the entire range and incorrectly return Clear.
        Assert.IsTrue(cachedPlane.Rejects(current, current, end, end, .25 - 1e-4, -.25 + 1e-4));
        foreach (var generation in (VolumeGeneration[])[matching, mismatched])
        {
            var exhaustive = VolumeCollision.Sweep(generation, body, displacement, VolumeQueryLimits.Default, exhaustive: true);
            var accelerated = VolumeCollision.Sweep(generation, body, displacement, VolumeQueryLimits.Default);
            Assert.AreEqual(VolumeQueryStatus.Contact, exhaustive.Status);
            Assert.AreEqual(exhaustive, accelerated);
            Assert.AreEqual(3.75 / 8, accelerated.Fraction, 2e-4);
            Assert.AreEqual(new PlanetVector(0, 0, 1), accelerated.Normal);
        }
    }

    private sealed class VoidSource : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor { get; } = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
        public long SampleDensity(LatticeCoordinate p) => 1;
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }

    private static VolumeTriangle Triangle(byte axis, int sign, float coordinate)
    {
        Vector3 a, b, c;
        if (axis == 1) { a = new(coordinate, 0, 0); b = new(coordinate, 1, 0); c = new(coordinate, 0, 1); }
        else if (axis == 2) { a = new(0, coordinate, 0); b = new(0, coordinate, 1); c = new(1, coordinate, 0); }
        else { a = new(0, 0, coordinate); b = new(1, 0, coordinate); c = new(0, 1, coordinate); }
        if (sign < 0) (b, c) = (c, b);
        return new(new(a, Vector3.UnitZ, 1), new(b, Vector3.UnitZ, 1), new(c, Vector3.UnitZ, 1));
    }

    private static bool OriginalRejects(VolumeTriangle triangle, CollisionVector offset, CollisionVector currentA,
        CollisionVector currentB, CollisionVector lastA, CollisionVector lastB, double front, double back)
    {
        var x = new CollisionVector(offset.X + triangle.A.Position.X, offset.Y + triangle.A.Position.Y, offset.Z + triangle.A.Position.Z);
        var y = new CollisionVector(offset.X + triangle.B.Position.X, offset.Y + triangle.B.Position.Y, offset.Z + triangle.B.Position.Z);
        var z = new CollisionVector(offset.X + triangle.C.Position.X, offset.Y + triangle.C.Position.Y, offset.Z + triangle.C.Position.Z);
        var face = CollisionVector.Cross(y - x, z - x);
        var length = face.Length;
        if (!(length > 1e-12)) return false;
        face /= length;
        double a = CollisionVector.Dot(currentA - x, face), b = CollisionVector.Dot(currentB - x, face);
        double c = CollisionVector.Dot(lastA - x, face), d = CollisionVector.Dot(lastB - x, face);
        return Math.Min(Math.Min(a, b), Math.Min(c, d)) >= front || Math.Max(Math.Max(a, b), Math.Max(c, d)) <= back;
    }

    private static double Component(CollisionVector p, byte axis) => axis == 1 ? p.X : axis == 2 ? p.Y : p.Z;
    private static CollisionVector SetComponent(CollisionVector p, byte axis, double value) => axis == 1 ? p with { X = value } :
        axis == 2 ? p with { Y = value } : p with { Z = value };
}

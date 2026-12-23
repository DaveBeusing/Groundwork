using System.Runtime.Intrinsics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionTriangleLanesTests
{
    private const double Skin = 1e-4;

    [TestMethod]
    public void RoundingStepsMatchBitIncrementAndDecrement()
    {
        var random = new Random(116);
        void Compare(double value)
        {
            long up = Bits(Math.BitIncrement(value)), down = Bits(Math.BitDecrement(value));
            Assert.AreEqual(up, Bits(VolumeCollision.Up(value)), $"{value:R}");
            Assert.AreEqual(down, Bits(VolumeCollision.Down(value)), $"{value:R}");
            var lanes = Vector256.Create(value, -value, value, 1);
            Assert.AreEqual(up, Bits(VolumeCollision.Up(lanes).GetElement(0)), $"{value:R}");
            Assert.AreEqual(Bits(Math.BitIncrement(-value)), Bits(VolumeCollision.Up(lanes).GetElement(1)), $"{value:R}");
            Assert.AreEqual(down, Bits(VolumeCollision.Down(lanes).GetElement(2)), $"{value:R}");
        }
        foreach (double value in new[] { 0d, -0d, double.Epsilon, -double.Epsilon, 2.2250738585072014E-308, 1, -1, 2, .1, 1e300, -1e300 })
            Compare(value);
        for (int i = 0; i < 4096; i++) Compare((random.NextDouble() * 2 - 1) * Math.Pow(10, random.Next(-300, 300)));
    }

    [TestMethod]
    public void PointTriangleMatchesTheScalarDistanceBitForBit()
    {
        var random = new Random(423);
        double Next(double scale) => (random.NextDouble() * 2 - 1) * scale;
        for (int i = 0; i < 40000; i++)
        {
            var x = Grid(new(64 + Next(32), 64 + Next(32), 64 + Next(32)));
            var y = Grid(x + new CollisionVector(Next(2), Next(2), Next(2)));
            var z = Grid(x + new CollisionVector(Next(2), Next(2), Next(2)));
            // Slivers, segments and points as well as ordinary triangles.
            if (i % 11 == 1) z = x + (y - x) * .5;
            if (i % 11 == 2) y = x;
            if (i % 11 == 3) y = z = x;
            // Every region of the triangle, its edges and corners, and points on them.
            double u = Next(1.5), v = Next(1.5);
            if (i % 5 == 1) u = 0;
            if (i % 5 == 2) v = 1 - u;
            if (i % 5 == 3) u = v = 0;
            var p = x + (y - x) * u + (z - x) * v;
            if (i % 3 != 0) p += new CollisionVector(Next(1), Next(1), Next(1)) * Math.Pow(10, -random.Next(0, 14));
            var corners = new VolumeCollision.TriangleLanes(x, y, z);
            Assert.IsTrue(corners.Bounded);
            double expected = VolumeCollision.SegmentTriangle(p, p, x, y, z, out var expectedSeparation, pointFastPath: true);
            double actual = VolumeCollision.PointTriangle(p, x, y, z, in corners, out var separation);
            Assert.AreEqual(Bits(expected), Bits(actual), $"Case {i}");
            Assert.AreEqual((Bits(expectedSeparation.X), Bits(expectedSeparation.Y), Bits(expectedSeparation.Z)),
                (Bits(separation.X), Bits(separation.Y), Bits(separation.Z)), $"Case {i}");
        }

        // The mesh stores its positions as floats.
        static CollisionVector Grid(CollisionVector value) => new((float)value.X, (float)value.Y, (float)value.Z);
    }

    [TestMethod]
    public void LaneProofMakesTheDecisionsOfTheIntervalProof()
    {
        var random = new Random(116423);
        double Next(double scale) => (random.NextDouble() * 2 - 1) * scale;
        int accepted = 0, rejected = 0, close = 0;
        for (int i = 0; i < 60000; i++)
        {
            double radius = (i % 4) switch { 0 => .25, 1 => .5, 2 => 1.75, _ => .1 + random.NextDouble() };
            var normal = new CollisionVector(Next(1), Next(1), Next(1)); normal /= normal.Length;
            if (i % 13 == 0) normal = new(0, 1, 0);
            var tangent = CollisionVector.Cross(normal, new(Next(1), Next(1), Next(1))); tangent /= tangent.Length;
            var side = CollisionVector.Cross(normal, tangent);
            var foot = new CollisionVector(64 + Next(32), 64 + Next(32), 64 + Next(32));
            var x = foot - tangent - side; var y = foot + tangent * 2 - side; var z = foot + side * 2;
            if (i % 17 == 0) z = x + (y - x) * .5;
            if (i % 19 == 0) z = x + (y - x) * .5 + side * 1e-13;
            double distance = radius + (i % 6) switch { 0 => 0, 1 => Skin * .5, 2 => -Skin, 3 => -Skin + Next(1e-9), 4 => -Skin * .5, _ => random.NextDouble() * .1 };
            var a = foot + normal * distance;
            // Inward motion that ends within a few roundings of the proof's threshold separates the two forms most easily.
            double climb = (i % 7) switch
            {
                0 => 0, 1 => Next(1e-15), 2 => Next(1e-9), 3 => Next(1e-4), 4 => Next(.2),
                _ => radius - Skin - distance + 2e-10 + Next(4e-13)
            };
            var d = tangent * (random.NextDouble() * .25) + normal * climb;
            double fraction = i % 8 == 0 ? random.NextDouble() : 0;
            var separation = i % 23 == 0 ? normal * -distance : normal * distance;
            var query = new VolumeCollision.CoherentMotion(a, d, a + d, a + d * fraction, fraction, radius, Skin, d.Length);
            var corners = new VolumeCollision.TriangleLanes(x, y, z);
            bool expected = VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, fraction, radius, Skin, x, y, z, distance, separation, proofOnly: true);
            var motion = default(VolumeCollision.SeparatingSkinLanes);
            Assert.AreEqual(expected, VolumeCollision.TryExcludeSeparatingSkinLanes(ref motion, in query, x, y, z, in corners, distance, separation), $"Case {i}");
            Assert.AreEqual(d.Length > 0, motion.Valid, $"Case {i}");
            if (expected) Assert.IsFalse(VolumeCollision.SkinPrefixFails(query.Last, in corners, separation, separation.Length, radius - Skin), $"Case {i}");
            if (expected) accepted++; else rejected++;
            if (i % 7 > 4 && expected) close++;
        }
        Assert.IsGreaterThan(5000, accepted); Assert.IsGreaterThan(5000, rejected); Assert.IsGreaterThan(500, close);
    }

    [TestMethod]
    public void LaneMotionHoldsTheBoundsOfTheScalarMotionAtItsDecisionBoundary()
    {
        // One face at a time: walk the end of the motion through the threshold in single roundings.
        var random = new Random(51);
        for (int i = 0; i < 200; i++)
        {
            double height = 64 + random.NextDouble(), radius = .25 + random.NextDouble();
            CollisionVector x = new(60, height, 60), y = new(70, height, 60), z = new(60, height, 70);
            double distance = radius, start = height + distance;
            var a = new CollisionVector(63, start, 63);
            double low = radius - Skin - distance - 1e-9, high = low + 2e-9;
            // Bisect the smallest accepted climb of the reference, then compare its neighbours.
            for (int step = 0; step < 80; step++)
            {
                double middle = low + (high - low) / 2;
                if (Reference(middle)) high = middle; else low = middle;
            }
            double climb = high;
            for (int step = 0; step < 32; step++) climb = Math.BitDecrement(climb);
            for (int step = 0; step < 64; step++, climb = Math.BitIncrement(climb))
            {
                var d = new CollisionVector(.01, climb, 0);
                var query = new VolumeCollision.CoherentMotion(a, d, a + d, a, 0, radius, Skin, d.Length);
                var corners = new VolumeCollision.TriangleLanes(x, y, z);
                var motion = default(VolumeCollision.SeparatingSkinLanes);
                Assert.AreEqual(Reference(climb), VolumeCollision.TryExcludeSeparatingSkinLanes(ref motion, in query, x, y, z,
                    in corners, distance, new(0, distance, 0)), $"Case {i}, climb {climb:R}");
            }
            Assert.IsTrue(Reference(high)); Assert.IsFalse(Reference(low));

            bool Reference(double value) => VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, new(.01, value, 0), new(.01, value, 0),
                0, radius, Skin, x, y, z, distance, new(0, distance, 0), proofOnly: true);
        }
    }

    [TestMethod]
    public void QueriesOutsideTheLaneDomainKeepTheIntervalProof()
    {
        CollisionVector x = new(60, 64, 60), y = new(70, 64, 60), z = new(60, 64, 70), a = new(63, 64.25, 63);
        var corners = new VolumeCollision.TriangleLanes(x, y, z);
        foreach (var d in new CollisionVector[] { default, new(0, 1e-40, 0), new(0, 2048, 0), new(0, .1, 0), new(0, -.1, 0) })
        {
            var query = new VolumeCollision.CoherentMotion(a, d, a + d, a, 0, .25, Skin, d.Length);
            var motion = default(VolumeCollision.SeparatingSkinLanes);
            Assert.AreEqual(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, 0, .25, Skin, x, y, z, .25, new(0, .25, 0), proofOnly: true),
                VolumeCollision.TryExcludeSeparatingSkinLanes(ref motion, in query, x, y, z, in corners, .25, new(0, .25, 0)), $"{d}");
        }
        Assert.IsFalse(new VolumeCollision.TriangleLanes(new(double.NaN, 0, 0), y, z).Bounded);
        Assert.IsFalse(new VolumeCollision.TriangleLanes(x, new(0, double.PositiveInfinity, 0), z).Bounded);
        Assert.IsFalse(new VolumeCollision.TriangleLanes(x, y, new(0, 0, -2e6)).Bounded);
    }

    private static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);
}

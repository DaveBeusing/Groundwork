namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionProofRejectionTests
{
    private const double Radius = .25, Skin = 1e-4;

    [TestMethod]
    public void EarlyPrefixRejectionNeverChangesTheIntervalProof()
    {
        var random = new Random(420);
        double Next(double scale) => (random.NextDouble() * 2 - 1) * scale;
        int accepted = 0, rejected = 0;
        for (int i = 0; i < 20000; i++)
        {
            // A sphere at the contact band moves along a tilted face, from clearly inward over exactly tangent to outward.
            var normal = new CollisionVector(Next(1), Next(1), Next(1)); normal /= normal.Length;
            var tangent = CollisionVector.Cross(normal, new(Next(1), Next(1), Next(1))); tangent /= tangent.Length;
            var side = CollisionVector.Cross(normal, tangent);
            var foot = new CollisionVector(64 + Next(32), 64 + Next(32), 64 + Next(32));
            var x = foot - tangent - side; var y = foot + tangent * 2 - side; var z = foot + side * 2;
            double distance = Radius + Skin * (i % 3 - 1) * .5;
            var a = foot + normal * distance;
            double climb = (i % 5) switch { 0 => 0, 1 => Next(1e-15), 2 => Next(1e-9), 3 => Next(1e-4), _ => Next(.2) };
            var d = tangent * (random.NextDouble() * .25) + normal * climb;
            double fraction = i % 7 == 0 ? random.NextDouble() : 0;
            bool expected = VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, fraction, Radius, Skin, x, y, z, distance, normal * distance, proofOnly: true);
            Assert.AreEqual(expected, VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, fraction, Radius, Skin, x, y, z, distance, normal * distance), $"Case {i}");
            if (expected) accepted++; else rejected++;
        }
        Assert.IsGreaterThan(2000, accepted); Assert.IsGreaterThan(2000, rejected);
    }
}

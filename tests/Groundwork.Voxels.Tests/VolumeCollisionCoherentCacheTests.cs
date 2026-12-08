namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    [TestMethod]
    public void CoherentLeafCachePreservesWholeSweepAcrossTiesBudgetsAndInitialOverlap()
    {
        var far = Triangle(new(110,110,110),new(120,110,110),new(110,120,110));
        var triangles = Enumerable.Repeat(far, 130).ToArray();
        triangles[35] = Slope(); triangles[66] = Slope() with { IsTransition = true };
        using var fixture = new Fixture(triangles);
        var cache = new VolumeCollisionCoherentCache[1];
        // First query builds the cache, later queries consume it at iteration zero.
        EqualCoherent(fixture, FaceStart, FaceMotion, Radius, VolumeQueryLimits.Default, cache);
        Assert.AreEqual(fixture.Generation.CollisionIdentity, cache[0].CollisionIdentity);
        Assert.IsTrue(cache[0].Count > 0);
        foreach (int budget in new[] {1,35,36,64,65,66,67,129,130,131,259,260,261,2_000_000})
        foreach (var motion in new[] {FaceMotion, default, new CollisionVector(0,0,.03)})
            EqualCoherent(fixture, FaceStart, motion, Radius, new(budget,64), cache);
        // An existing cached envelope must not bypass exact early overlap processing.
        EqualCoherent(fixture, new(63,63,64), default, Radius, VolumeQueryLimits.Default, cache);
        // Multiple nearby calls exercise changing endpoints, speed and radius eligibility.
        for (int i=0;i<32;i++)
            EqualCoherent(fixture, FaceStart + new CollisionVector(i*.001,0,0), FaceMotion,
                i==16 ? .251 : Radius, VolumeQueryLimits.Default, cache);
    }

    [TestMethod]
    public void CoherentLeafCacheRebuildsForEnvelopeSpeedRadiusAndGenerationChanges()
    {
        using var fixture = new Fixture(Slope()); using var other = new Fixture(Slope());
        var cache = new VolumeCollisionCoherentCache[1];
        EqualCoherent(fixture, FaceStart, FaceMotion, Radius, VolumeQueryLimits.Default, cache);
        var old = cache[0];
        // Current endpoints exactly on the stored envelope are eligible and still exact.
        EqualCoherent(fixture, old.Maximum, default, Radius, VolumeQueryLimits.Default, cache);
        EqualCoherent(fixture, FaceStart+new CollisionVector(2,0,0), FaceMotion, Radius, VolumeQueryLimits.Default, cache);
        Assert.IsTrue(cache[0].Minimum.X > old.Minimum.X);
        EqualCoherent(fixture, FaceStart, FaceMotion*16, Radius, VolumeQueryLimits.Default, cache);
        Assert.IsTrue(cache[0].SpeedCap >= (FaceMotion*16).Length);
        EqualCoherent(fixture, FaceStart, FaceMotion, .3, VolumeQueryLimits.Default, cache);
        Assert.AreEqual(.3,cache[0].Radius);
        EqualCoherent(other, FaceStart, FaceMotion, Radius, VolumeQueryLimits.Default, cache);
        Assert.AreEqual(other.Generation.CollisionIdentity,cache[0].CollisionIdentity);
        Assert.AreNotEqual(fixture.Generation.CollisionIdentity,cache[0].CollisionIdentity);
        var before = cache[0].CollisionIdentity;
        EqualCoherent(other, new(-1,0,0), default, Radius, VolumeQueryLimits.Default, cache);
        Assert.AreEqual(before,cache[0].CollisionIdentity,"Missing coverage cannot publish new metadata.");
    }

    [TestMethod]
    public void FailedCoherentCollectionPublishesNoPartialOrNegativeMetadata()
    {
        using var fixture = new Fixture(Enumerable.Repeat(Slope(),545).ToArray());
        var identity=Guid.NewGuid();
        var cache=new VolumeCollisionCoherentCache { Body=new(7,9),CollisionIdentity=identity,Count=3 };
        Span<VolumeCollision.LeafRangeRef> leaves=stackalloc VolumeCollision.LeafRangeRef[16];
        Assert.IsFalse(VolumeCollision.TryCoherentLeafRanges(fixture.Generation,FaceStart,
            FaceStart+FaceMotion,Radius,Skin,FaceMotion.Length,VolumeQueryLimits.Default,
            ref cache,leaves,out int count));
        Assert.AreEqual(0,count); Assert.AreEqual(identity,cache.CollisionIdentity);
        Assert.AreEqual(new LooseBodyId(7,9),cache.Body); Assert.AreEqual(3,cache.Count);
    }

    private static void EqualCoherent(Fixture fixture, CollisionVector start, CollisionVector motion,
        double radius, VolumeQueryLimits limits, VolumeCollisionCoherentCache[] cache)
    {
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+start.X,origin.Y+start.Y,origin.Z+start.Z);
        var body=new VolumeCapsule(position,position,radius);
        var expected=VolumeCollision.Sweep(fixture.Generation,body,motion.Planet,limits,reuseLeafCache:false);
        var actual=VolumeCollision.Sweep(fixture.Generation,body,motion.Planet,limits,coherentCache:cache);
        Assert.AreEqual(expected,actual,$"{start} / {motion} / {radius} / {limits}");
    }
}

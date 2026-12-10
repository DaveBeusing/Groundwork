namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    [TestMethod]
    public void ExactCoherentEnvelopeBoundaryRoundTripsAndReusesTheExistingCache()
    {
        using var fixture=new Fixture(Slope());
        var cache=PrimeEnvelopeCache(fixture); var before=cache[0];
        var boundary=FaceStart with {Y=before.Maximum.Y};
        var roundTrip=VolumeCollision.Local(fixture.Generation,EnvelopeBody(fixture,boundary).A);
        Assert.AreEqual(before.Maximum.Y,roundTrip.Y,"The real world/local conversion must retain the exact stored boundary.");
        AssertEnvelopeContains(before.Minimum,before.Maximum,roundTrip);
        CompareEnvelopeOracle(fixture,cache,boundary,default,VolumeQueryLimits.Default);
        SameCoherent(before,cache[0]);
    }

    [TestMethod]
    public void FirstRepresentablePointOutsideCoherentEnvelopeSurvivesRoundTripAndRefreshes()
    {
        using var fixture=new Fixture(Slope());
        var cache=PrimeEnvelopeCache(fixture); var before=cache[0];
        double outsideY=Math.BitIncrement(before.Maximum.Y);
        var outside=FaceStart with {Y=outsideY};
        var roundTrip=VolumeCollision.Local(fixture.Generation,EnvelopeBody(fixture,outside).A);
        Assert.AreEqual(outsideY,roundTrip.Y,"The intended one-ULP outside point must not round back onto the boundary.");
        Assert.IsGreaterThan(before.Maximum.Y,roundTrip.Y);
        CompareEnvelopeOracle(fixture,cache,outside,default,VolumeQueryLimits.Default);
        Assert.IsGreaterThan(before.Maximum.Y,cache[0].Maximum.Y);
        Assert.IsGreaterThan(before.Minimum.Y,cache[0].Minimum.Y);
        Assert.AreEqual(before.CollisionIdentity,cache[0].CollisionIdentity);
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(before.Radius),BitConverter.DoubleToInt64Bits(cache[0].Radius));
        Assert.AreEqual(before.SpeedCap,cache[0].SpeedCap);
        AssertEnvelopeContains(cache[0].Minimum,cache[0].Maximum,roundTrip);
    }

    [TestMethod]
    public void MotionWithContainedStartButOutsideEndpointRefreshesWithoutAChangedSpeedCap()
    {
        using var fixture=new Fixture(Slope());
        var cache=PrimeEnvelopeCache(fixture); var before=cache[0];
        var start=FaceStart with {Y=before.Maximum.Y-.01};
        var motion=new CollisionVector(0,.02,0);
        var body=EnvelopeBody(fixture,start);
        var localStart=VolumeCollision.Local(fixture.Generation,body.A);
        var actualLocalEnd=localStart+motion;
        var worldEnd=new PlanetVector(body.A.X+motion.X,body.A.Y+motion.Y,body.A.Z+motion.Z);
        var endRoundTrip=VolumeCollision.Local(fixture.Generation,worldEnd);
        AssertEnvelopeContains(before.Minimum,before.Maximum,localStart);
        Assert.IsGreaterThan(before.Maximum.Y,actualLocalEnd.Y);
        Assert.IsGreaterThan(before.Maximum.Y,endRoundTrip.Y);
        Assert.IsLessThanOrEqualTo(before.SpeedCap,motion.Length,"Only the endpoint containment check should require refresh.");
        CompareEnvelopeOracle(fixture,cache,start,motion,VolumeQueryLimits.Default);
        Assert.IsGreaterThan(before.Maximum.Y,cache[0].Maximum.Y);
        Assert.AreEqual(before.SpeedCap,cache[0].SpeedCap);
        AssertEnvelopeContains(cache[0].Minimum,cache[0].Maximum,localStart);
        AssertEnvelopeContains(cache[0].Minimum,cache[0].Maximum,actualLocalEnd);
    }

    [TestMethod]
    public void ShiftInsidePreviousHalfCellEnvelopeRefreshesTheSmallerEnvelopeWithOracleParity()
    {
        using var fixture=new Fixture(Slope());
        var cache=PrimeEnvelopeCache(fixture); var before=cache[0];
        var shifted=FaceStart+new CollisionVector(0,.3,0);
        var local=VolumeCollision.Local(fixture.Generation,EnvelopeBody(fixture,shifted).A);
        var end=local+FaceMotion;
        // These are analytic comparison bounds only, never installed as cache metadata.
        var earlierMinimum=before.Minimum-new CollisionVector(.375,.375,.375);
        var earlierMaximum=before.Maximum+new CollisionVector(.375,.375,.375);
        AssertEnvelopeContains(earlierMinimum,earlierMaximum,local);
        AssertEnvelopeContains(earlierMinimum,earlierMaximum,end);
        Assert.IsGreaterThan(before.Maximum.Y,local.Y);
        CompareEnvelopeOracle(fixture,cache,shifted,FaceMotion,VolumeQueryLimits.Default);
        Assert.IsGreaterThan(before.Maximum.Y,cache[0].Maximum.Y);
        Assert.AreEqual(before.CollisionIdentity,cache[0].CollisionIdentity);
        Assert.AreEqual(before.SpeedCap,cache[0].SpeedCap);
        AssertEnvelopeContains(cache[0].Minimum,cache[0].Maximum,local);
        AssertEnvelopeContains(cache[0].Minimum,cache[0].Maximum,end);
    }

    [TestMethod]
    public void OutsideEnvelopeRefreshWithInsufficientBudgetKeepsEveryOldCacheFieldAndUsesUncachedFallback()
    {
        const int triangles=33;
        using var fixture=new Fixture(Enumerable.Repeat(Slope(),triangles).ToArray());
        var cache=PrimeEnvelopeCache(fixture); var before=cache[0];
        Assert.IsGreaterThan(0,before.Count);
        var shifted=FaceStart+new CollisionVector(0,.3,0);
        var local=VolumeCollision.Local(fixture.Generation,EnvelopeBody(fixture,shifted).A);
        Assert.IsGreaterThan(before.Maximum.Y,local.Y);
        Assert.IsLessThanOrEqualTo(before.SpeedCap,FaceMotion.Length);
        Span<VolumeCollision.LeafRangeRef> leaves=stackalloc VolumeCollision.LeafRangeRef[16];
        foreach(int budget in new[]{1,16,32})
        {
            var limits=new VolumeQueryLimits(budget,64);
            Assert.IsLessThan(triangles,budget,"The refresh budget is strictly smaller than the genuine triangle count.");
            Assert.IsFalse(VolumeCollision.TryCoherentLeafRanges(fixture.Generation,local,local+FaceMotion,
                Radius,Skin,FaceMotion.Length,limits,ref cache[0],leaves,out int count));
            Assert.AreEqual(0,count); SameCoherent(before,cache[0]);
            var actual=CompareEnvelopeOracle(fixture,cache,shifted,FaceMotion,limits);
            Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,actual.Status);
            Assert.AreEqual(budget,actual.TriangleTests); SameCoherent(before,cache[0]);
        }
        // The same real geometry/query can refresh once its original admission budget is available.
        CompareEnvelopeOracle(fixture,cache,shifted,FaceMotion,VolumeQueryLimits.Default);
        Assert.IsGreaterThan(before.Maximum.Y,cache[0].Maximum.Y);
    }

    private static VolumeCollisionCoherentCache[] PrimeEnvelopeCache(Fixture fixture)
    {
        var cache=new VolumeCollisionCoherentCache[1];
        EqualCoherent(fixture,FaceStart,FaceMotion,Radius,VolumeQueryLimits.Default,cache);
        Assert.AreEqual(fixture.Generation.CollisionIdentity,cache[0].CollisionIdentity);
        return cache;
    }

    private static VolumeCapsule EnvelopeBody(Fixture fixture,CollisionVector local)
    {
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        double cell=fixture.Generation.Selection.Descriptor.CellSizeMeters;
        var position=new PlanetVector((origin.X+local.X)*cell,(origin.Y+local.Y)*cell,(origin.Z+local.Z)*cell);
        return new(position,position,Radius*cell);
    }

    private static VolumeSweepResult CompareEnvelopeOracle(Fixture fixture,VolumeCollisionCoherentCache[] cache,
        CollisionVector start,CollisionVector motion,VolumeQueryLimits limits)
    {
        var body=EnvelopeBody(fixture,start);
        var expected=VolumeCollision.Sweep(fixture.Generation,body,motion.Planet,limits,reuseLeafCache:false);
        var actual=VolumeCollision.Sweep(fixture.Generation,body,motion.Planet,limits,coherentCache:cache);
        Assert.AreEqual(expected,actual,"The smaller envelope may change reuse/refresh frequency, never the canonical query result.");
        return actual;
    }

    private static void AssertEnvelopeContains(CollisionVector minimum,CollisionVector maximum,CollisionVector point)
    {
        Assert.IsTrue(point.X>=minimum.X && point.X<=maximum.X && point.Y>=minimum.Y && point.Y<=maximum.Y &&
            point.Z>=minimum.Z && point.Z<=maximum.Z,"Actual query endpoint must be inside every stored envelope dimension.");
    }
}
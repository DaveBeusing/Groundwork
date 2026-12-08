namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionValidatedBoundsTests
{
    [TestMethod]
    public void RootDomainRejectsUnprovedBoundsAndAcceptsExactTranslatedLimits()
    {
        var root=new VolumeCollisionBlock(new(-512,-512,-512),new(512,512,512));
        Assert.IsTrue(root.HasFiniteTranslatedDomain(new(512,512,512)));
        // One increment lands on the rounded 1024 boundary; two exceed it.
        Assert.IsTrue(root.HasFiniteTranslatedDomain(new(Math.BitIncrement(512d),512,512)));
        Assert.IsFalse(root.HasFiniteTranslatedDomain(new(Math.BitIncrement(Math.BitIncrement(512d)),512,512)));
        Assert.IsFalse(root.HasFiniteTranslatedDomain(new(double.NaN,0,0)));
        Assert.IsFalse(root.HasFiniteTranslatedDomain(new(double.PositiveInfinity,0,0)));
        Assert.IsFalse(new VolumeCollisionBlock(new(1,0,0),new(0,1,1)).HasFiniteTranslatedDomain(default));
        Assert.IsFalse(new VolumeCollisionBlock(new(double.NaN,0,0),new(1,1,1)).HasFiniteTranslatedDomain(default));
    }

    [TestMethod]
    public void ValidatedDescendantsMatchOriginalPredicatesIncludingExceptionalThresholds()
    {
        var random=new Random(116);
        double Next()=>random.NextDouble()*256-128;
        for(int i=0;i<2048;i++)
        {
            var low=new CollisionVector(Next(),Next(),Next());
            var high=low+new CollisionVector(random.NextDouble()*128,random.NextDouble()*128,random.NextDouble()*128);
            var offset=new CollisionVector(Next(),Next(),Next());
            var root=new VolumeCollisionBlock(low,high);
            Assert.IsTrue(root.HasFiniteTranslatedDomain(offset));
            var childLow=low+(high-low)*.25;
            var childHigh=low+(high-low)*.75;
            var child=new VolumeCollisionBlock(childLow,childHigh);
            var query=VolumeCollisionQueryBounds.Create(new(Next(),Next(),Next()),new(Next(),Next(),Next()));
            foreach(double nearest in new[] {0d,.25d,512d,double.NaN,double.NegativeInfinity,double.PositiveInfinity})
                Assert.AreEqual(child.CannotImprove(offset,in query,nearest,.2499),
                    child.CannotImproveValidated(offset,in query,nearest,.2499),$"Case {i}, nearest {nearest:R}");
        }
        // Stored float extrema convert exactly to double; exercise the compact triangle route.
        var triangle=new VolumeCollisionTriangleBounds(new(-128,-64,-32),new(128,64,32));
        var translated=new CollisionVector(512,512,512);
        var q=VolumeCollisionQueryBounds.Create(new(10,20,30),new(15,25,35));
        foreach(double nearest in new[] {0d,.25d,512d,double.NaN,double.PositiveInfinity})
            Assert.AreEqual(triangle.CannotImprove(translated,in q,nearest,.2499),
                triangle.CannotImproveValidated(translated,in q,nearest,.2499));
    }
}

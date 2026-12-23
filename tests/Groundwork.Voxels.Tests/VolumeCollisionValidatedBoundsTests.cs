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
    [TestMethod]
    public void AxisEarlyRejectionMatchesScalarAtUlpsAndUnprovedQueryDomains()
    {
        const double nearest=.25, radius=.2499;
        double threshold=Math.Max(nearest+1e-10,radius)+1e-7;
        double guard=threshold+1e-10;
        double[] gaps=[0d,1e-200,1e-7,Math.BitDecrement(threshold),threshold,Math.BitIncrement(threshold),
            Math.BitDecrement(guard),guard,Math.BitIncrement(guard),1d,1024d];
        CollisionVector[] points=[default,new(-0d,0d,-0d),new(double.NaN,0,0),new(0,double.PositiveInfinity,0),new(1e300,0,0)];
        foreach(var point in points)
        {
            var query=VolumeCollisionQueryBounds.Create(point,point);
            foreach(int axis in new[] {0,1,2})
            foreach(double gap in gaps)
            {
                var p=axis==0?new CollisionVector(gap,0,0):axis==1?new CollisionVector(0,gap,0):new CollisionVector(0,0,gap);
                var bound=new VolumeCollisionBlock(p,p);
                foreach(double n in new[] {nearest,-1d,0d,double.NaN,double.NegativeInfinity,double.PositiveInfinity})
                    Assert.AreEqual(bound.CannotImprove(default,in query,n,radius),
                        bound.CannotImproveValidated(default,in query,n,radius),$"Axis{axis},gap{gap:R},nearest{n:R},query{point}");
            }
        }
        // No single axis proves rejection here; the unchanged Euclidean sum must decide.
        var diagonal=new VolumeCollisionBlock(new(.2,.2,.2),new(.2,.2,.2));
        var zero=VolumeCollisionQueryBounds.Create(default,default);
        Assert.IsTrue(diagonal.CannotImprove(default,in zero,nearest,radius));
        Assert.AreEqual(diagonal.CannotImprove(default,in zero,nearest,radius),
            diagonal.CannotImproveValidated(default,in zero,nearest,radius));
    }

    [TestMethod]
    public void TriangleQueryMatchesScalarPredicatesAtThresholdsAndDomainLimits()
    {
        var random=new Random(420);
        double Next()=>random.NextDouble()*256-128;
        void Compare(VolumeCollisionTriangleBounds bounds,CollisionVector offset,VolumeCollisionQueryBounds query,double nearest,double radius)
        {
            var box=new VolumeCollisionBlock(new(bounds.Minimum.X,bounds.Minimum.Y,bounds.Minimum.Z),
                new(bounds.Maximum.X,bounds.Maximum.Y,bounds.Maximum.Z));
            var triangles=new VolumeCollisionTriangleQuery(offset,in query);
            double threshold=VolumeCollisionTriangleQuery.Threshold(nearest,radius);
            bool finite=bounds.TryCannotImprove(in triangles,threshold,out bool collected);
            Assert.AreEqual(box.HasFiniteTranslatedDomain(offset),finite,$"{bounds} {offset}");
            Assert.AreEqual(finite && box.CannotImprove(offset,in query,nearest,radius),collected,$"{bounds} {offset} {nearest:R}");
            if(!finite) return;
            bool expected=box.CannotImproveValidated(offset,in query,nearest,radius);
            Assert.AreEqual(expected,bounds.CannotImproveValidated(in triangles,threshold),$"{bounds} {offset} {nearest:R}");
            Assert.AreEqual(expected,box.CannotImproveValidated(in triangles,threshold),$"{bounds} {offset} {nearest:R}");
            // Every extremum comes from a different corner.
            var low=bounds.Minimum; var high=bounds.Maximum;
            var triangle=new VolumeTriangle(new(new(low.X,high.Y,low.Z),default,0),new(new(high.X,low.Y,low.Z),default,0),new(new(low.X,low.Y,high.Z),default,0));
            Assert.AreEqual(expected,VolumeCollisionTriangleBounds.CannotImproveValidated(in triangle,in triangles,threshold),$"{bounds} {offset} {nearest:R}");
        }
        for(int i=0;i<4096;i++)
        {
            var low=new System.Numerics.Vector3((float)Next(),(float)Next(),(float)Next());
            var bounds=new VolumeCollisionTriangleBounds(low,low+new System.Numerics.Vector3(random.NextSingle(),random.NextSingle(),random.NextSingle()));
            var offset=new CollisionVector(Next(),Next(),Next());
            var point=new CollisionVector(low.X,low.Y,low.Z)+offset+new CollisionVector(Next()/64,Next()/64,Next()/64);
            var query=VolumeCollisionQueryBounds.Create(point,point);
            foreach(double nearest in new[] {0d,.25d,1.5d,512d}) Compare(bounds,offset,query,nearest,.2499);
            // The exact lower bound of this pair and its neighbours sit on both sides of the comparison.
            double x=Gap(point.X,low.X+offset.X,bounds.Maximum.X+offset.X),y=Gap(point.Y,low.Y+offset.Y,bounds.Maximum.Y+offset.Y),
                z=Gap(point.Z,low.Z+offset.Z,bounds.Maximum.Z+offset.Z);
            double edge=Math.Sqrt(x*x+y*y+z*z)-1e-7-1e-10;
            foreach(double nearest in new[] {Math.BitDecrement(edge),edge,Math.BitIncrement(edge)}) Compare(bounds,offset,query,nearest,0);
        }
        var origin=VolumeCollisionQueryBounds.Create(default,default);
        var unit=new VolumeCollisionTriangleBounds(new(-512,-512,-512),new(512,512,512));
        foreach(double shift in new[] {512d,Math.BitIncrement(512d),Math.BitIncrement(Math.BitIncrement(512d)),double.NaN,double.PositiveInfinity})
            foreach(var offset in new CollisionVector[] {new(shift,0,0),new(0,-shift,0),new(0,0,shift)}) Compare(unit,offset,origin,.25,.2499);
        foreach(var bad in new VolumeCollisionTriangleBounds[] {new(new(float.NaN,0,0),new(1,1,1)),new(default,new(1,float.PositiveInfinity,1)),new(new(1,0,0),new(0,1,1))})
            Compare(bad,default,origin,.25,.2499);

        static double Gap(double p,double low,double high)=>Math.Max(0,Math.Max(low-p,p-high));
    }
}

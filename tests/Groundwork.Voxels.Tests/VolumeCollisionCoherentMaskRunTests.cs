namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    [TestMethod]
    [DataRow(2)]
    [DataRow(17)]
    [DataRow(32)]
    public void EmptyCoherentMaskRunChargesInteriorAndExactLeafBudgets(int triangleCount)
    {
        using var fixture=new Fixture(ZeroRunOutsideTriangles(triangleCount));
        var cache=PrimeZeroRunCache(fixture);
        Assert.AreEqual(1,cache[0].Count);
        Assert.AreEqual(triangleCount,cache[0].Leaves[0].TriangleCount);
        Assert.AreEqual(0u,cache[0].Leaves[0].EligibilityMask,
            "Real left/right geometry must produce an empty mask while its union bounds still contain the query.");
        foreach(int budget in new[]{1,triangleCount/2,triangleCount-1,triangleCount,triangleCount+1}.Distinct())
        {
            var actual=CompareZeroRunQuery(fixture,cache,FaceStart,default,new(budget,64),
                budget<triangleCount?"TriangleBudgetCachedMask":"ZeroSpeedOrNoCandidate");
            Assert.AreEqual(Math.Min(budget,triangleCount),actual.TriangleTests);
            Assert.AreEqual(budget<triangleCount?VolumeQueryStatus.BudgetExceeded:VolumeQueryStatus.Clear,actual.Status);
        }
    }

    [TestMethod]
    [DataRow(5)]
    [DataRow(17)]
    [DataRow(31)]
    public void CoherentZeroRunStopsAtTheNextSetBitWithoutBorrowingItsBudget(int activeIndex)
    {
        var triangles=Enumerable.Repeat(ZeroRunFarTriangle(),32).ToArray();
        triangles[activeIndex]=Slope();
        using var fixture=new Fixture(triangles);
        var cache=PrimeZeroRunCache(fixture);
        Assert.AreEqual(1,cache[0].Count);
        Assert.AreEqual(1u<<activeIndex,cache[0].Leaves[0].EligibilityMask);
        foreach(int budget in new[]{activeIndex-1,activeIndex,31,32,33}.Distinct())
        {
            string? reason=budget<activeIndex?"TriangleBudgetCachedMask":budget==activeIndex?"TriangleBudget":null;
            var actual=CompareZeroRunQuery(fixture,cache,FaceStart,default,new(budget,64),reason);
            Assert.AreEqual(Math.Min(budget,32),actual.TriangleTests);
            if(budget<32) Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,actual.Status);
            else Assert.AreNotEqual(VolumeQueryStatus.BudgetExceeded,actual.Status);
        }
    }

    [TestMethod]
    public void TrailingZeroRunThroughBit31StopsBeforeNextLeafTransitionContact()
    {
        var triangles=Enumerable.Repeat(ZeroRunFarTriangle(),33).ToArray();
        triangles[0]=Slope(); triangles[32]=Slope() with {IsTransition=true};
        using var fixture=new Fixture(triangles);
        var cache=PrimeZeroRunCache(fixture);
        Assert.AreEqual(2,cache[0].Count);
        Assert.AreEqual(1u,cache[0].Leaves[0].EligibilityMask);
        Assert.AreEqual(1u,cache[0].Leaves[1].EligibilityMask);
        var start=FaceStart+new CollisionVector(0,0,-.00005);
        CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(31,64),"TriangleBudgetCachedMask");
        CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(32,64),"TriangleBudget");
        var contact=CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(33,64),"ContactDistance");
        Assert.AreEqual(VolumeQueryStatus.Contact,contact.Status);
        Assert.AreEqual(0d,contact.Fraction); Assert.AreEqual(33,contact.TriangleTests);
        Assert.IsTrue(contact.IsTransition,"The eligible next-leaf tie must still contribute its transition flag.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ZeroMaskLeafThenBit31ThenPartialLeafPreservesContactTraceAndManifold(bool separateMeshes)
    {
        var triangles=Enumerable.Repeat(ZeroRunFarTriangle(),65).ToArray();
        ZeroRunOutsideTriangles(32).CopyTo(triangles,0);
        triangles[63]=Slope(); triangles[64]=Slope() with {IsTransition=true};
        using var fixture=separateMeshes?new Fixture(new[]{triangles[..32],triangles[32..]}):new Fixture(triangles);
        var cache=PrimeZeroRunCache(fixture);
        Assert.AreEqual(3,cache[0].Count);
        Assert.AreEqual(0u,cache[0].Leaves[0].EligibilityMask);
        Assert.AreEqual(1u<<31,cache[0].Leaves[1].EligibilityMask);
        Assert.AreEqual(1u,cache[0].Leaves[2].EligibilityMask);
        Assert.AreEqual(1,cache[0].Leaves[2].TriangleCount);
        var start=FaceStart+new CollisionVector(0,0,-.00005);
        foreach(int budget in new[]{1,31,32,33,62,63,64,65})
        {
            string reason=budget<63?"TriangleBudgetCachedMask":budget<65?"TriangleBudget":"ContactDistance";
            var actual=CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(budget,64),reason);
            Assert.AreEqual(budget,actual.TriangleTests);
            if(budget<65) Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,actual.Status);
            else
            {
                Assert.AreEqual(VolumeQueryStatus.Contact,actual.Status);
                Assert.AreEqual(0d,actual.Fraction); Assert.IsTrue(actual.IsTransition);
            }
        }
        // The independent geometry oracle remains eligible without a coherent mask.
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+start.X,origin.Y+start.Y,origin.Z+start.Z);
        var exhaustive=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,
            new(65,64),exhaustive:true);
        var cached=CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(65,64),"ContactDistance");
        Assert.AreEqual(exhaustive,cached);
    }

    private static VolumeCollisionCoherentCache[] PrimeZeroRunCache(Fixture fixture)
    {
        var cache=new VolumeCollisionCoherentCache[1];
        EqualCoherent(fixture,FaceStart,FaceMotion,Radius,VolumeQueryLimits.Default,cache);
        Assert.AreEqual(fixture.Generation.CollisionIdentity,cache[0].CollisionIdentity);
        return cache;
    }

    private static VolumeTriangle ZeroRunFarTriangle() =>
        Triangle(new(110,110,110),new(120,110,110),new(110,120,110));

    private static VolumeTriangle[] ZeroRunOutsideTriangles(int count)
    {
        var left=Triangle(new(60,61,64),new(60,64,64),new(60,61,65));
        var right=Triangle(new(66,61,64),new(66,64,64),new(66,61,65));
        // Each actual triangle is distant, but their leaf's union intersects the query.
        // Different plane constants prevent an earlier shared-plane leaf rejection.
        return Enumerable.Range(0,count).Select(i=>i%2==0?left:right).ToArray();
    }

    private static VolumeSweepResult CompareZeroRunQuery(Fixture fixture,VolumeCollisionCoherentCache[] cache,
        CollisionVector start,CollisionVector motion,VolumeQueryLimits limits,string? expectedCachedReason)
    {
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+start.X,origin.Y+start.Y,origin.Z+start.Z);
        var body=new VolumeCapsule(position,position,Radius);
        Span<VolumeContactProposal> expectedStorage=stackalloc VolumeContactProposal[VolumeCollisionContactManifold.Capacity];
        Span<VolumeContactProposal> actualStorage=stackalloc VolumeContactProposal[VolumeCollisionContactManifold.Capacity];
        var expectedManifold=new VolumeCollisionContactManifold(expectedStorage);
        var actualManifold=new VolumeCollisionContactManifold(actualStorage);
        var expectedTrace=new LooseBodyHoldTrace(false); var actualTrace=new LooseBodyHoldTrace(false);
        var expected=VolumeCollision.Sweep(fixture.Generation,body,motion.Planet,limits,ref expectedManifold,
            trace:expectedTrace,reuseLeafCache:false);
        var actual=VolumeCollision.Sweep(fixture.Generation,body,motion.Planet,limits,ref actualManifold,
            trace:actualTrace,coherentCache:cache);
        Assert.AreEqual(expected,actual,$"Real geometry result and logical charge: {limits}");
        if(expectedCachedReason is not null) Assert.AreEqual(expectedCachedReason,actualTrace.Sweeps[0].ReturnReason);
        Assert.AreEqual(expectedManifold.Available,actualManifold.Available);
        Assert.AreEqual(expectedManifold.Count,actualManifold.Count);
        Assert.AreEqual(expectedManifold.Dropped,actualManifold.Dropped);
        Assert.AreEqual(expectedManifold.Truncated,actualManifold.Truncated);
        if(actualManifold.Available)
        {
            Assert.IsTrue(actualManifold.Matches(fixture.Generation.CollisionIdentity,fixture.Generation.Info,body,motion.Planet,limits,actual.Fraction));
            for(int i=0;i<actualManifold.Count;i++) Assert.AreEqual(expectedManifold.Get(i),actualManifold.Get(i));
        }
        Assert.AreEqual(expectedTrace.IterationCount,actualTrace.IterationCount);
        for(int i=0;i<actualTrace.IterationCount;i++)
        {
            var expectedIteration=expectedTrace.Iterations[i]; var actualIteration=actualTrace.Iterations[i];
            Assert.AreEqual(expectedIteration.Fraction,actualIteration.Fraction);
            Assert.AreEqual(expectedIteration.Nearest,actualIteration.Nearest);
            Assert.AreEqual(expectedIteration.Normal,actualIteration.Normal);
            Assert.AreEqual(expectedIteration.Mesh,actualIteration.Mesh);
            Assert.AreEqual(expectedIteration.Triangle,actualIteration.Triangle);
            Assert.AreEqual(expectedIteration.NearestTransition,actualIteration.NearestTransition);
            Assert.AreEqual(expectedIteration.TieCount,actualIteration.TieCount);
            Assert.AreEqual(expectedIteration.TransitionTieMesh,actualIteration.TransitionTieMesh);
            Assert.AreEqual(expectedIteration.TransitionTieTriangle,actualIteration.TransitionTieTriangle);
            Assert.AreEqual(expectedIteration.TriangleTests,actualIteration.TriangleTests);
        }
        return actual;
    }
}
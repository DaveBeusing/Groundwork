namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void WholeOmittedCoherentMeshPreservesFirstMiddleLastBudgetAndContactTie(int omittedMesh)
    {
        var meshes=new VolumeTriangle[3][];
        int relevant=0;
        for(int mesh=0;mesh<meshes.Length;mesh++)
            meshes[mesh]=mesh==omittedMesh?Enumerable.Repeat(ZeroRunFarTriangle(),3).ToArray():
                new[]{Slope() with { IsTransition=++relevant==2 }};
        using var fixture=new Fixture(meshes);
        var start=FaceStart+new CollisionVector(0,0,-.00005);
        var cache=new VolumeCollisionCoherentCache[1];
        var prime=CompareZeroRunQuery(fixture,cache,start,FaceMotion,VolumeQueryLimits.Default,"ContactDistance");
        Assert.AreEqual(VolumeQueryStatus.Contact,prime.Status); Assert.IsTrue(prime.IsTransition);
        Assert.AreEqual(2,cache[0].Count);
        Assert.AreEqual(fixture.Generation.CollisionIdentity,cache[0].CollisionIdentity);
        for(int leaf=0;leaf<cache[0].Count;leaf++)
            Assert.AreNotEqual(omittedMesh,cache[0].Leaves[leaf].MeshIndex,
                "Only real generation-certified collection may prove this mesh has no relevant leaves.");
        var before=cache[0];
        foreach(int budget in new[]{1,2,3,4,5,6})
        {
            var actual=CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(budget,64),
                budget>=5?"ContactDistance":null);
            Assert.AreEqual(Math.Min(budget,5),actual.TriangleTests);
            Assert.AreEqual(budget<5?VolumeQueryStatus.BudgetExceeded:VolumeQueryStatus.Contact,actual.Status);
            if(budget>=5)
            { Assert.IsTrue(actual.IsTransition); Assert.AreEqual(prime.Fraction,actual.Fraction); Assert.AreEqual(prime.Normal,actual.Normal); }
            SameCoherent(before,cache[0]);
        }
        // Independent exhaustive geometry oracle covers the next relevant duplicate/transition contact too.
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+start.X,origin.Y+start.Y,origin.Z+start.Z);
        var exhaustive=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,
            new(5,64),exhaustive:true);
        Assert.AreEqual(exhaustive,prime);
    }

    [TestMethod]
    public void EmptyRealCoherentLeafSetChargesEveryOmittedMeshAndExactBudgets()
    {
        using var fixture=new Fixture(new[]{Enumerable.Repeat(ZeroRunFarTriangle(),3).ToArray(),
            Enumerable.Repeat(ZeroRunFarTriangle(),4).ToArray(),Enumerable.Repeat(ZeroRunFarTriangle(),2).ToArray()});
        var cache=PrimeZeroRunCache(fixture);
        Assert.AreEqual(0,cache[0].Count); Assert.AreEqual(fixture.Generation.CollisionIdentity,cache[0].CollisionIdentity);
        var before=cache[0];
        foreach(int budget in new[]{1,2,3,4,6,7,8,9,10})
        {
            var actual=CompareZeroRunQuery(fixture,cache,FaceStart,default,new(budget,64),
                budget<9?"TriangleBudgetCachedGap":"ZeroSpeedOrNoCandidate");
            Assert.AreEqual(Math.Min(budget,9),actual.TriangleTests);
            Assert.AreEqual(budget<9?VolumeQueryStatus.BudgetExceeded:VolumeQueryStatus.Clear,actual.Status);
            SameCoherent(before,cache[0]);
        }
    }

    [TestMethod]
    public void WholeOmittedMeshChargesStrictCachedGapReasonBeforeTheNextRelevantMesh()
    {
        using var fixture=new Fixture(new[]{Enumerable.Repeat(ZeroRunFarTriangle(),4).ToArray(),new[]{Slope()}});
        var start=FaceStart+new CollisionVector(0,0,-.00005);
        var cache=new VolumeCollisionCoherentCache[1];
        CompareZeroRunQuery(fixture,cache,start,FaceMotion,VolumeQueryLimits.Default,"ContactDistance");
        Assert.AreEqual(1,cache[0].Count); Assert.AreEqual(1,cache[0].Leaves[0].MeshIndex);
        foreach(int budget in new[]{1,3,4,5,6})
        {
            string reason=budget<4?"TriangleBudgetCachedGap":budget==4?"TriangleBudget":"ContactDistance";
            var result=CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(budget,64),reason);
            Assert.AreEqual(Math.Min(budget,5),result.TriangleTests);
        }
    }

    [TestMethod]
    public void EmptyMeshDoesNotConsumeOrSkipTheFollowingAuthenticCoherentLeaf()
    {
        using var fixture=new Fixture(new[]{Array.Empty<VolumeTriangle>(),new[]{Slope()},Array.Empty<VolumeTriangle>(),
            new[]{Slope() with { IsTransition=true }},Array.Empty<VolumeTriangle>()});
        var start=FaceStart+new CollisionVector(0,0,-.00005);
        var cache=new VolumeCollisionCoherentCache[1];
        var prime=CompareZeroRunQuery(fixture,cache,start,FaceMotion,VolumeQueryLimits.Default,"ContactDistance");
        Assert.AreEqual(2,cache[0].Count); Assert.AreEqual(1,cache[0].Leaves[0].MeshIndex);
        Assert.AreEqual(3,cache[0].Leaves[1].MeshIndex);
        var actual=CompareZeroRunQuery(fixture,cache,start,FaceMotion,new(2,64),"ContactDistance");
        Assert.AreEqual(prime,actual); Assert.AreEqual(2,actual.TriangleTests); Assert.IsTrue(actual.IsTransition);
#if WP18_COLLISION_WORK_DIAGNOSTIC
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+start.X,origin.Y+start.Y,origin.Z+start.Z);
        var work=new VolumeCollisionWorkCounters();
        var counted=VolumeCollision.Sweep(fixture.Generation,new(position,position,Radius),FaceMotion.Planet,
            new(2,64),coherentCache:cache,work:work);
        var expected=actual; // Ordinary baseline; keep expected/observed intent explicit for the analyzer.
        Assert.AreEqual(expected,counted); Assert.AreEqual(0L,work.Values.GapEvents);
        Assert.AreEqual(0L,work.Values.GapOrdinals); Assert.AreEqual(5L,work.Values.MeshVisits);
#endif
    }
}

#if WP18_COLLISION_WORK_DIAGNOSTIC
using System.Numerics;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    [TestMethod]
    public void CollisionWorkCountersDoNotChangeRefreshHitFallbackOrCacheValues()
    {
        using var fixture=new Fixture(new[]{Slope(),Slope() with { IsTransition=true }});
        var nullCache=new VolumeCollisionCoherentCache[1];
        var countedCache=new VolumeCollisionCoherentCache[1];
        var work=new VolumeCollisionWorkCounters();
        WorkParity(fixture,FaceStart,FaceMotion,VolumeQueryLimits.Default,nullCache,countedCache,work);
        Assert.AreEqual(1L,work.Values.CacheAttempts); Assert.AreEqual(1L,work.Values.CacheRefreshAttempts);
        Assert.AreEqual(1L,work.Values.CacheRefreshSuccesses); Assert.AreEqual(0L,work.Values.CacheFastHits);
        work.Reset();
        WorkParity(fixture,FaceStart,FaceMotion,VolumeQueryLimits.Default,nullCache,countedCache,work);
        Assert.AreEqual(1L,work.Values.CacheAttempts); Assert.AreEqual(1L,work.Values.CacheFastHits);
        Assert.AreEqual(0L,work.Values.CacheRefreshAttempts);
        work.Reset();
        var before=countedCache[0];
        WorkParity(fixture,FaceStart+new CollisionVector(2,0,0),FaceMotion,new(1,64),nullCache,countedCache,work);
        Assert.AreEqual(1L,work.Values.CacheRefreshAttempts); Assert.AreEqual(1L,work.Values.CacheFallbacks);
        Assert.AreEqual(0L,work.Values.CacheRefreshSuccesses); SameCoherent(before,countedCache[0]);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(31)]
    [DataRow(32)]
    public void CollisionWorkZeroMaskCountsOnlyAdmittedLogicalOrdinals(int budget)
    {
        using var fixture=new Fixture(ZeroRunOutsideTriangles(32));
        var nullCache=PrimeZeroRunCache(fixture); var countedCache=new[]{nullCache[0]};
        var work=new VolumeCollisionWorkCounters();
        var result=WorkParity(fixture,FaceStart,default,new(budget,64),nullCache,countedCache,work);
        Assert.AreEqual(Math.Min(budget,32),result.TriangleTests);
        Assert.AreEqual(1L,work.Values.MaskEvents); Assert.AreEqual((long)budget,work.Values.MaskOrdinals);
        Assert.AreEqual(0L,work.Values.OrdinarySegmentTriangleCalls);
        Assert.AreEqual(1L,work.Values.CacheFastHits);
    }

    [TestMethod]
    public void CollisionWorkMissingCoherentSpanPreservesOrdinaryResultAndGateOrder()
    {
        using var fixture=new Fixture(new[]{Slope(),Slope() with { IsTransition=true }});
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+FaceStart.X,origin.Y+FaceStart.Y,origin.Z+FaceStart.Z);
        var body=new VolumeCapsule(position,position,Radius);
        var expected=VolumeCollision.Sweep(fixture.Generation,body,FaceMotion.Planet,VolumeQueryLimits.Default);
        var work=new VolumeCollisionWorkCounters();
        var actual=VolumeCollision.Sweep(fixture.Generation,body,FaceMotion.Planet,VolumeQueryLimits.Default,work:work);
        Assert.AreEqual(expected,actual); Assert.AreEqual(1L,work.Values.SweepEntries);
        Assert.AreEqual(1L,work.Values.CoherentGateNotAttempted); Assert.AreEqual(0L,work.Values.CacheAttempts);
        Assert.IsGreaterThan(0L,work.Values.OrdinaryIterations); Assert.IsGreaterThan(0L,work.Values.MeshVisits);
        Assert.IsGreaterThan(0L,work.Values.OrdinarySegmentTriangleCalls);
    }

    [TestMethod]
    public void CollisionWorkActualSpherePathDoesNotAlterResultOrCoherentMetadata()
    {
        using var fixture=new Fixture(new[]{Slope(),Slope() with { IsTransition=true }});
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+FaceStart.X,origin.Y+FaceStart.Y,origin.Z+FaceStart.Z);
        var state=new LooseSphereState(position,Quaternion.Identity,(FaceMotion*(1/LooseSpherePhysics.StepSeconds)).Planet,default);
        var settings=new LooseSphereSettings(Radius,0,0);
        var terrain=new VolumePhysicsRead(fixture.Generation,default);
        var nullCache=new VolumeCollisionCoherentCache[1]; var countedCache=new VolumeCollisionCoherentCache[1];
        var work=new VolumeCollisionWorkCounters();
        var expected=LooseSpherePhysics.Step(terrain,state,settings,VolumeQueryLimits.Default,null,coherentCache:nullCache);
        var actual=LooseSpherePhysics.Step(terrain,state,settings,VolumeQueryLimits.Default,null,coherentCache:countedCache,work:work);
        Assert.AreEqual(expected,actual); SameCoherent(nullCache[0],countedCache[0]);
        Assert.AreEqual((long)actual.Sweeps,work.Values.SphereSweepCalls);
        Assert.AreEqual(work.Values.SphereSweepCalls,work.Values.SweepEntries);
        Assert.AreEqual(0L,work.Values.ActualStepBodies,"A direct kernel query must not invent a Fleet StepBody call.");
    }

    [TestMethod]
    public void CollisionWorkScalarSlotAccountingExposesMissingDuplicateAndOtherCalls()
    {
        var work=new VolumeCollisionWorkCounters();
        for(int slot=1024;slot<1152;slot++) work.ActualBody(new(slot,1));
        Assert.AreEqual(128L,work.Values.ActualStepBodies);
        Assert.AreEqual(ulong.MaxValue,work.Values.ActiveSlotsLow); Assert.AreEqual(ulong.MaxValue,work.Values.ActiveSlotsHigh);
        Assert.AreEqual(0L,work.Values.OtherBodyCalls); Assert.AreEqual(0L,work.Values.DuplicateBodyCalls);
        work.ActualBody(new(1024,1)); work.ActualBody(new(1024,2)); work.ActualBody(new(3,1));
        Assert.AreEqual(1L,work.Values.DuplicateBodyCalls); Assert.AreEqual(2L,work.Values.OtherBodyCalls);
        work.Reset(); Assert.AreEqual(default(VolumeCollisionWorkSnapshot),work.Values);
    }

    [TestMethod]
    public void CollisionWorkWholeMeshGapPartitionRetainsPartialRefusalOrdinals()
    {
        using var fixture=new Fixture(new[]{Enumerable.Repeat(ZeroRunFarTriangle(),3).ToArray(),
            Enumerable.Repeat(ZeroRunFarTriangle(),4).ToArray()});
        var nullCache=PrimeZeroRunCache(fixture); var countedCache=new[]{nullCache[0]};
        var work=new VolumeCollisionWorkCounters(); work.Reset(0); work.ActualBody(new(1024,1));
        var result=WorkParity(fixture,FaceStart,default,new(5,64),nullCache,countedCache,work);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,result.Status);
        Assert.AreEqual(5,result.TriangleTests);
        Assert.AreEqual(2L,work.Values.GapEvents); Assert.AreEqual(5L,work.Values.GapOrdinals);
        Assert.AreEqual(work.Values.GapEvents,work.Values.WholeMeshGapEvents);
        Assert.AreEqual(work.Values.GapOrdinals,work.Values.WholeMeshGapOrdinals);
        Assert.AreEqual(0L,work.Values.IntraMeshGapEvents); Assert.AreEqual(0L,work.Values.IntraMeshGapOrdinals);
        Assert.AreEqual(1L,work.Values.SampleFirstIterations); Assert.AreEqual(0L,work.Values.SampleSubsequentIterations);
    }

    [TestMethod]
    public void CollisionWorkIntraMeshGapPartitionRetainsPartialRefusalOrdinals()
    {
        using var fixture=new Fixture(Enumerable.Repeat(ZeroRunFarTriangle(),32).Concat(new[]{Slope()}).ToArray());
        var nullCache=PrimeZeroRunCache(fixture); var countedCache=new[]{nullCache[0]};
        Assert.AreEqual(1,nullCache[0].Count);
        Assert.AreEqual(32,nullCache[0].Leaves[0].FirstTriangle);
        var work=new VolumeCollisionWorkCounters();
        var result=WorkParity(fixture,FaceStart,default,new(20,64),nullCache,countedCache,work);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,result.Status);
        Assert.AreEqual(20,result.TriangleTests);
        Assert.AreEqual(1L,work.Values.GapEvents); Assert.AreEqual(20L,work.Values.GapOrdinals);
        Assert.AreEqual(work.Values.GapEvents,work.Values.IntraMeshGapEvents);
        Assert.AreEqual(work.Values.GapOrdinals,work.Values.IntraMeshGapOrdinals);
        Assert.AreEqual(0L,work.Values.WholeMeshGapEvents); Assert.AreEqual(0L,work.Values.WholeMeshGapOrdinals);
        Assert.AreEqual(0L,work.Values.SampleFirstIterations); Assert.AreEqual(0L,work.Values.SampleSubsequentIterations);
    }

    [TestMethod]
    public void CollisionWorkSelectedIterationsRemainIndependentOfTimingAndReset()
    {
        var work=new VolumeCollisionWorkCounters { StageTimingEnabled=false };
        work.Reset(1); work.ActualBody(new(1025,1));
        work.Iteration(0); work.Iteration(1); work.Iteration(2);
        work.ActualBody(new(1024,1)); work.Iteration(0);
        Assert.AreEqual(4L,work.Values.OrdinaryIterations);
        Assert.AreEqual(1L,work.Values.SampleFirstIterations); Assert.AreEqual(2L,work.Values.SampleSubsequentIterations);
        Assert.AreEqual(0L,work.Values.Stages.StageEntries);
        work.Skip(VolumeCollisionWorkSkip.WholeMeshGap,3,1);
        work.Skip(VolumeCollisionWorkSkip.IntraMeshGap,4,0);
        Assert.AreEqual(2L,work.Values.GapEvents); Assert.AreEqual(1L,work.Values.GapOrdinals);
        Assert.AreEqual(work.Values.GapEvents,work.Values.WholeMeshGapEvents+work.Values.IntraMeshGapEvents);
        Assert.AreEqual(work.Values.GapOrdinals,work.Values.WholeMeshGapOrdinals+work.Values.IntraMeshGapOrdinals);
        work.Reset(); Assert.AreEqual(default(VolumeCollisionWorkSnapshot),work.Values);
    }

    private static VolumeSweepResult WorkParity(Fixture fixture,CollisionVector start,CollisionVector motion,VolumeQueryLimits limits,
        VolumeCollisionCoherentCache[] nullCache,VolumeCollisionCoherentCache[] countedCache,VolumeCollisionWorkCounters work)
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
            trace:expectedTrace,coherentCache:nullCache);
        var actual=VolumeCollision.Sweep(fixture.Generation,body,motion.Planet,limits,ref actualManifold,
            trace:actualTrace,coherentCache:countedCache,work:work);
        Assert.AreEqual(expected,actual); SameCoherent(nullCache[0],countedCache[0]);
        Assert.AreEqual(expectedManifold.Available,actualManifold.Available); Assert.AreEqual(expectedManifold.Count,actualManifold.Count);
        Assert.AreEqual(expectedManifold.Dropped,actualManifold.Dropped); Assert.AreEqual(expectedManifold.Truncated,actualManifold.Truncated);
        if(actualManifold.Available)
            for(int i=0;i<actualManifold.Count;i++) Assert.AreEqual(expectedManifold.Get(i),actualManifold.Get(i));
        Assert.AreEqual(expectedTrace.IterationCount,actualTrace.IterationCount);
        Assert.AreEqual(expectedTrace.Sweeps[0].ReturnReason,actualTrace.Sweeps[0].ReturnReason);
        for(int i=0;i<actualTrace.IterationCount;i++)
        {
            var a=actualTrace.Iterations[i]; var e=expectedTrace.Iterations[i];
            Assert.AreEqual(e.Fraction,a.Fraction); Assert.AreEqual(e.Nearest,a.Nearest); Assert.AreEqual(e.Normal,a.Normal);
            Assert.AreEqual(e.Mesh,a.Mesh); Assert.AreEqual(e.Triangle,a.Triangle); Assert.AreEqual(e.TriangleTests,a.TriangleTests);
            Assert.AreEqual(e.NearestTransition,a.NearestTransition); Assert.AreEqual(e.TieCount,a.TieCount);
            Assert.AreEqual(e.TransitionTieMesh,a.TransitionTieMesh); Assert.AreEqual(e.TransitionTieTriangle,a.TransitionTieTriangle);
        }
        return actual;
    }
}
#endif

using System.Runtime.CompilerServices;
using System.Reflection;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingFirstUncertifiedFeatureTests
{
    [TestMethod]
    public void FullCandidatePoolKeepsTrueSmallestTwentyUnionWithDeduplication()
    {
        Span<double> pool=stackalloc double[20];
        var first=Enumerable.Range(0,20).Select(i=>.4+i*.01).ToArray();first.CopyTo(pool);
        var second=Enumerable.Range(0,20).Select(i=>.1+i*.01).Reverse().ToArray();
        var count=VolumeCollision.MergeWalkingBlockCandidates(pool,20,second,0);
        Assert.AreEqual(20,count);
        var expected=first.Concat(second).Distinct().OrderBy(x=>x).Take(20).ToArray();
        for(var i=0;i<20;i++)Bits(expected[i],pool[i]);
        var duplicates=pool.ToArray();count=VolumeCollision.MergeWalkingBlockCandidates(pool,count,duplicates,0);
        Assert.AreEqual(20,count);for(var i=0;i<20;i++)Bits(expected[i],pool[i]);
        var invalid=new[]{double.NaN,double.NegativeInfinity,double.PositiveInfinity,-1d,0d,1.1};
        count=VolumeCollision.MergeWalkingBlockCandidates(pool,count,invalid,0);
        Assert.AreEqual(20,count);for(var i=0;i<20;i++)Bits(expected[i],pool[i]);
        Assert.AreEqual(0,VolumeCollision.MergeWalkingBlockCandidates(pool[..19],count,second,0));
    }

    [TestMethod]
    public void MissingInvalidAndDuplicateFeatureHintsAreRejectedBeforeProposalCharging()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge(),WalkingNoPolicyIterationTests.Wall());
        var g=fixture.Generation;
        Assert.IsFalse(VolumeCollision.WalkingBlockDistinctFeature(g,0,0,false,0,1));
        Assert.IsFalse(VolumeCollision.WalkingBlockDistinctFeature(g,0,0,true,-1,1));
        Assert.IsFalse(VolumeCollision.WalkingBlockDistinctFeature(g,0,0,true,1,0));
        Assert.IsFalse(VolumeCollision.WalkingBlockDistinctFeature(g,0,0,true,0,-1));
        Assert.IsFalse(VolumeCollision.WalkingBlockDistinctFeature(g,0,0,true,0,2));
        Assert.IsFalse(VolumeCollision.WalkingBlockDistinctFeature(g,0,0,true,0,0));
        Assert.IsTrue(VolumeCollision.WalkingBlockDistinctFeature(g,0,0,true,0,1));
    }

    [TestMethod]
    public void ExactProposalCreditBoundariesReserveFiveFullScansAndFallbackToOneFeature()
    {
        const int n=7,consumed=13;
        Assert.AreEqual(0,VolumeCollision.WalkingBlockProposalFeatureCount(n,consumed,consumed+21+5*n-1,true));
        Assert.AreEqual(1,VolumeCollision.WalkingBlockProposalFeatureCount(n,consumed,consumed+21+5*n,true));
        Assert.AreEqual(1,VolumeCollision.WalkingBlockProposalFeatureCount(n,consumed,consumed+42+5*n-1,true));
        Assert.AreEqual(2,VolumeCollision.WalkingBlockProposalFeatureCount(n,consumed,consumed+42+5*n,true));
        Assert.AreEqual(1,VolumeCollision.WalkingBlockProposalFeatureCount(n,consumed,consumed+42+5*n,false));
        Assert.AreEqual(0,VolumeCollision.WalkingBlockProposalFeatureCount(long.MaxValue,consumed,int.MaxValue,true));
        Assert.AreEqual(0,VolumeCollision.WalkingBlockProposalFeatureCount(0,consumed,int.MaxValue,true));
        Assert.AreEqual(0,VolumeCollision.WalkingBlockProposalFeatureCount(n,-1,int.MaxValue,true));
    }

    [TestMethod]
    public void GenuineDistinctH1HintIsIndependentOfObservationSpanAndReferenceDerivesBothFeatures()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge(),WalkingNoPolicyIterationTests.Wall());
        var start=new CollisionVector(31.6,31.6,32.2);var body=fixture.Body(start,start+new CollisionVector(.65,.65,4.8));
        var motion=new PlanetVector(.25,-.25,0);var limits=new VolumeQueryLimits(100,64);
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        var expected=WalkingHorizontalBlockPolicyReference.Evaluate(fixture.Generation,body,motion,limits);
        var withObservation=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,motion,limits,observed);
        var withoutObservation=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,motion,limits);
        WalkingHorizontalBlockPolicyReference.Compare(expected,withObservation,observed[0]);
        WalkingHorizontalBlockPolicyReference.CompareBlock(withObservation.Block,withoutObservation.Block);
        WalkingWholeMotionPolicyReference.CompareResult(withObservation.Ordinary,withoutObservation.Ordinary);
        Assert.AreEqual(2,expected.Block.ProposalFeatures,$"first={expected.H1.First} H1fail={expected.H1.Proof?.FirstFailTriangle}");Assert.HasCount(2,expected.Features);
        Assert.AreNotEqual(expected.Features[0].Triangle,expected.Features[1].Triangle);
        Assert.AreEqual(expected.H1.Proof!.FirstFailTriangle,expected.Features[1].Triangle);
        Assert.AreEqual(expected.Block.ConsumedBefore+42+43*expected.Block.BoundaryProposalFeatures+expected.Candidates.Sum(row=>row.After-row.Before),expected.Block.ConsumedAfter);
        var fallback=0;var two=0;
        for(var budget=20;budget<=100;budget++)
        {
            var bounded=new VolumeQueryLimits(budget,64);
            var reference=WalkingHorizontalBlockPolicyReference.Evaluate(fixture.Generation,body,motion,bounded);
            var actual=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,motion,bounded,observed);
            WalkingHorizontalBlockPolicyReference.Compare(reference,actual,observed[0]);
            if(reference.H1.Proof?.FirstFailTriangle!=reference.H1.First.Triangle)
            {
                if(reference.Block.ProposalFeatures==1)fallback++;
                if(reference.Block.ProposalFeatures==2)two++;
            }
        }
        Assert.IsGreaterThan(0,fallback);Assert.IsGreaterThan(0,two);
    }

    [TestMethod]
    public void UsedFeatureWithoutRootsStillRetainsItsUpfrontCharge()
    {
        var upperWall=WalkingNoPolicyIterationTests.Triangle(new(32.6f,39,35),new(32.6f,41,35),new(32.6f,40,39));
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(upperWall);
        var body=fixture.Body(new(31.6,31.6,32.2),new(32.25,40,37));var motion=new PlanetVector(.25,-.25,0);
        var expected=WalkingHorizontalBlockPolicyReference.Evaluate(fixture.Generation,body,motion,new(10000,64));
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        var actual=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,motion,new(10000,64),observed);
        WalkingHorizontalBlockPolicyReference.Compare(expected,actual,observed[0]);
        Assert.AreEqual(WalkingHorizontalBlockReason.NoCandidate,expected.Block.Reason);
        Assert.HasCount(0,expected.Proposals);Assert.AreEqual(1,expected.Block.ProposalFeatures);
        Assert.AreEqual(expected.Block.ConsumedBefore+21+43*expected.Block.BoundaryProposalFeatures,expected.Block.ConsumedAfter);
    }

    [TestMethod]
    public void TwoFeatureAcceptedOrRefusedQueriesKeepZeroWarmManagedAllocationAndBoundedStorage()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge(),WalkingNoPolicyIterationTests.Wall());
        var body=fixture.Body(new(31.6,31.6,32.2),new(32.25,32.25,37));var motion=new PlanetVector(.25,-.25,0);
        for(var i=0;i<32;i++)_ = VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,motion,new(100,64));
        var before=GC.GetAllocatedBytesForCurrentThread();var features=0;
        for(var i=0;i<64;i++)features+=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,motion,new(100,64)).Block.ProposalFeatures;
        var bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.AreEqual(128,features);Assert.AreEqual(0L,bytes);
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<WalkingHorizontalBlockDecision>());
        var hintType=typeof(VolumeCollision).GetNestedType("WalkingFirstUncertifiedFeature",BindingFlags.NonPublic)!;
        var sizeOf=typeof(Unsafe).GetMethods().Single(method=>method.Name==nameof(Unsafe.SizeOf)&&method.IsGenericMethodDefinition);
        var hintBytes=(int)sizeOf.MakeGenericMethod(hintType).Invoke(null,null)!;
        Assert.AreEqual(12,hintBytes);
        Console.WriteLine($"PrivateHint={hintBytes}B BlockDecision={Unsafe.SizeOf<WalkingHorizontalBlockDecision>()} QueryResult={Unsafe.SizeOf<WalkingHorizontalQueryResult>()} proposalScratchMax=320B old160B+temporary160B warmBytes={bytes}; values/buffer payloads, not a JIT frame-size claim");
    }
    private static void Bits(double a,double b)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(a),BitConverter.DoubleToInt64Bits(b));
}

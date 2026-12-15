using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingBoundaryProposalTests
{
    // Portable geometry copied as float vertices from the captured retained mesh; no game dependency.
    private static readonly CollisionVector A=new(49.946127325640646,72.51517517437333,46.9309958426527);
    private static readonly CollisionVector B=new(49.95137398780371,73.71515576497859,46.93536101233656);
    private static readonly CollisionVector DA=new(.05691748292447585,.000013481282621796709,.03471648928347548);
    private static readonly CollisionVector DB=new(.05693412260628605,.000013371451132115908,.0347266384506284);
    private static readonly CollisionVector X=new(51,72.31349182128906,46);
    private static readonly CollisionVector Y=new(50,72.29481506347656,46);
    private static readonly CollisionVector Z=new(50,72.26400756835938,47);
    private static VolumeTriangle[] Geometry()=>
    [
        WalkingNoPolicyIterationTests.Triangle(new(51,72.313492f,46),new(50,72.294815f,46),new(50,72.264008f,47)),
        WalkingNoPolicyIterationTests.Triangle(new(51,72.313492f,46),new(50,72.264008f,47),new(51,72.28f,47))
    ];

    [TestMethod]
    public void BranchEventProposalFindsOriginalContactBeforeThePlaneExcludesItsFeature()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Geometry());
        var body=fixture.Body(A,B);var endA=fixture.Position(A+DA);var endB=fixture.Position(B+DB);
        var motion=new PlanetVector(.05691401632409019,.000013504164252352489,.03471437487365007);
        Span<double> candidates=stackalloc double[20];
        Span<double> scratch=stackalloc double[20];
        var oldCount=VolumeCollision.WalkingBlockCandidates(candidates,A,DA,X,Y,Z,.25,0);
        Assert.AreEqual(2,oldCount);
        var old=candidates[..oldCount].ToArray();
        var count=VolumeCollision.AppendWalkingBoundaryCandidates(candidates,oldCount,scratch,A,DA,X,Y,Z,.25,0);
        Assert.IsGreaterThan(oldCount,count);
        for(var i=0;i<oldCount;i++)Bits(old[i],candidates[i]);
        var proposed=candidates[oldCount];
        Assert.IsTrue(proposed> .6887021590955 && proposed< .7106386698508);
        var prefix=VolumeCollision.CertifyWalkingPhysicalPrefix(fixture.Generation,A,B,DA,DB,.25,proposed,
            WalkingPhysicalPrefixMode.ExistingSkinTolerance,6);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified,prefix.Status);
        var contact=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,motion,new(2,64),proposed,endA,endB);
        Assert.AreEqual(VolumeQueryStatus.Contact,contact.TerminalStatus);
        Assert.AreEqual(WalkingScanTerminal.ContactDistance,contact.Terminal);
        Assert.IsTrue(contact.Nearest>=.25&&contact.Nearest<=.2501);
        var outside=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,motion,new(2,64),old[0],endA,endB);
        Assert.AreEqual(WalkingScanOutcome.WouldAdvance,outside.Outcome);
        var expected=WalkingHorizontalBlockPolicyReference.Evaluate(fixture.Generation,body,motion,VolumeQueryLimits.Default,endA,endB);
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        var actual=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,motion,VolumeQueryLimits.Default,observed,endA,endB);
        WalkingHorizontalBlockPolicyReference.Compare(expected,actual,observed[0]);
        Assert.IsTrue(actual.Block.Blocked);
        Assert.AreEqual(1,actual.Block.BoundaryProposalFeatures);
        Assert.AreEqual(3,actual.Block.CandidatesAttempted);
        Bits(proposed,actual.Block.CandidateScan!.Value.Fraction);
    }

    [TestMethod]
    public void BoundaryCreditPreservesTheContinuationAndNeverDisplacesAnOldSlot()
    {
        const int n=7,spent=13;
        Assert.IsFalse(VolumeCollision.WalkingBoundaryCredit(n,spent,spent+86+5*n-1,2,2));
        Assert.IsTrue(VolumeCollision.WalkingBoundaryCredit(n,spent,spent+86+5*n,2,2));
        Assert.IsFalse(VolumeCollision.WalkingBoundaryCredit(n,spent,int.MaxValue,2,20));
        Assert.IsFalse(VolumeCollision.WalkingBoundaryCredit(n,-1,int.MaxValue,2,2));
        Assert.IsFalse(VolumeCollision.WalkingBoundaryCredit(int.MaxValue,spent,int.MaxValue,2,2));
        Assert.IsFalse(VolumeCollision.WalkingBoundaryCredit(n,spent,int.MaxValue,3,2));
        Span<double> scratch=stackalloc double[20];
        Span<double> full=stackalloc double[20];for(var i=0;i<20;i++)full[i]=i/20d;
        var old=full.ToArray();
        Assert.AreEqual(20,VolumeCollision.AppendWalkingBoundaryCandidates(full,20,scratch,A,DA,X,Y,Z,.25,0));
        CollectionAssert.AreEqual(old,full.ToArray());
        Assert.AreEqual(0,VolumeCollision.AppendWalkingBoundaryCandidates(full,0,scratch[..19],A,DA,X,Y,Z,.25,0));
        Assert.AreEqual(19,VolumeCollision.AppendWalkingBoundaryCandidates(full,19,full,A,DA,X,Y,Z,.25,0));
        CollectionAssert.AreEqual(old,full.ToArray());
        Assert.AreEqual(0,VolumeCollision.AppendWalkingBoundaryCandidates(full[..19],0,scratch,A,DA,X,Y,Z,.25,0));
        Assert.AreEqual(0,VolumeCollision.AppendWalkingBoundaryCandidates(full,0,scratch,A,DA,X,X,X,.25,0));
        Assert.AreEqual(0,VolumeCollision.AppendWalkingBoundaryCandidates(full,0,scratch,A,DA,X,Y,Z,double.NaN,0));
        Assert.AreEqual(0,VolumeCollision.AppendWalkingBoundaryCandidates(full,0,scratch,A,DA,X,Y,Z,.25,1));
    }

    [TestMethod]
    public void OldAcceptedBlockDoesNotSpendAnyBoundaryProposalCredit()
    {
        var wall=WalkingNoPolicyIterationTests.Triangle(new(32,20,20),new(32,44,20),new(32,32,48));
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(wall);
        var a=new CollisionVector(31.6,32,32.2);var body=fixture.Body(a,a+new CollisionVector(0,0,1.2));
        var actual=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,new(.5,0,0),VolumeQueryLimits.Default);
        Assert.IsTrue(actual.Block.Blocked);Assert.AreEqual(0,actual.Block.BoundaryProposalFeatures);
    }

    [TestMethod]
    public void BoundarySuggestionsKeepZeroWarmManagedAllocationAndValueOnlyState()
    {
        Span<double> values=stackalloc double[20];
        Span<double> scratch=stackalloc double[20];
        for(var i=0;i<32;i++)_ = VolumeCollision.AppendWalkingBoundaryCandidates(values,0,scratch,A,DA,X,Y,Z,.25,0);
        var before=GC.GetAllocatedBytesForCurrentThread();var count=0;
        for(var i=0;i<64;i++)count+=VolumeCollision.AppendWalkingBoundaryCandidates(values,0,scratch,A,DA,X,Y,Z,.25,0);
        Assert.AreEqual(0L,GC.GetAllocatedBytesForCurrentThread()-before);
        Assert.IsGreaterThan(0,count);Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<WalkingHorizontalBlockDecision>());
    }

    private static void Bits(double expected,double actual)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected),BitConverter.DoubleToInt64Bits(actual));
}
using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingHorizontalBlockPolicyConformanceTests
{
    private static readonly CollisionVector Start=new(31.6,32,32.2);
    private static readonly CollisionVector Axis=new(0,0,1.2);
    private static readonly PlanetVector Motion=new(.5,0,0);
    private static VolumeTriangle Wall()=>WalkingNoPolicyIterationTests.Triangle(new(32,20,20),new(32,44,20),new(32,32,48));

    [TestMethod]
    public void R2MatchesAcceptedBlockAndFrozenProposalBitsWithoutProductionProofExpectations()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var expected=Check(fixture.Generation,fixture.Body(Start,Start+Axis),Motion,VolumeQueryLimits.Default);
        Assert.IsTrue(expected.Block.Blocked);Assert.IsFalse(expected.Policy.Applied);
        Assert.IsNotEmpty(expected.Candidates);Assert.IsTrue(expected.Candidates[^1].Accepted);
        Assert.AreEqual(VolumeQueryStatus.Invalid,expected.Result.Status);
        Span<double> actual=stackalloc double[20];
        var count=VolumeCollision.WalkingBlockCandidates(actual,Start,new(Motion),new(32,20,20),new(32,44,20),new(32,32,48),.25,0);
        var proposals=WalkingHorizontalBlockPolicyReference.Propose(new(Start.X,Start.Y,Start.Z),new(Motion),
            new(32,20,20),new(32,44,20),new(32,32,48),.25,0);
        Assert.AreEqual(proposals.Length,count);
        for(var i=0;i<count;i++)Bits(proposals[i],actual[i]);
        Assert.AreEqual(expected.Block.ConsumedBefore+21*expected.Block.ProposalFeatures+expected.Candidates.Sum(row=>row.After-row.Before),
            expected.Block.ConsumedAfter);
        Assert.HasCount(expected.Block.CandidatesAttempted,expected.Candidates);
    }

    [TestMethod]
    public void R2MatchesAllSmallBudgetsAndH1SuccessAndEarlierTerminalGates()
    {
        using var wall=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var body=wall.Body(Start,Start+Axis);var attempts=0;var noCredit=0;
        for(var limit=1;limit<=120;limit++)
        {
            var expected=Check(wall.Generation,body,Motion,new(limit,64));
            if(expected.Block.Attempted)attempts++;
            if(expected.Block.Reason==WalkingHorizontalBlockReason.NoCredit)noCredit++;
            Assert.IsLessThanOrEqualTo(limit,expected.Result.TriangleTests);
        }
        Assert.IsGreaterThan(0,attempts);Assert.IsGreaterThan(0,noCredit);
        Check(wall.Generation,body,Motion,new(1000,1));
        Check(wall.Generation,body,default,VolumeQueryLimits.Default);
        Check(wall.Generation,body,new(double.NaN,0,0),VolumeQueryLimits.Default);
        Check(wall.Generation,wall.Body(new(31.9,32,32.2),new(31.9,32,33.4)),default,VolumeQueryLimits.Default);
        Check(wall.Generation,wall.Body(Start,Start),Motion,VolumeQueryLimits.Default);
        using var edge=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge());
        var success=Check(edge.Generation,edge.Body(new(31.6,31.6,32.2),new(32.25,32.25,37)),
            new(.25,-.25,0),VolumeQueryLimits.Default);
        Assert.IsTrue(success.Policy.Applied);Assert.IsFalse(success.Block.Attempted);
    }

    [TestMethod]
    public void R2RetainsDeepCandidateAndLaterPrefixDeclinesAsSeparateRawRows()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var body=fixture.Body(Start,Start+Axis);
        var expected=Check(fixture.Generation,body,Motion,VolumeQueryLimits.Default,
            fixture.Position(Start+new CollisionVector(Motion)),fixture.Position(Start+Axis+new CollisionVector(.5003,0,0)));
        Assert.IsFalse(expected.Block.Blocked);Assert.IsGreaterThan(0,expected.Block.DeepContactRefusals);
        Assert.IsTrue(expected.Candidates.Any(row=>row.Scan is {Nearest:<.25,TerminalStatus:VolumeQueryStatus.Contact}));
        Assert.IsTrue(expected.Candidates.Any(row=>row.Prefix.Status==WalkingPhysicalPrefixStatus.Refused));
        var originalCount=expected.Features.SelectMany(feature=>feature.Proposals).Distinct().OrderBy(value=>value).Take(20).Count();
        var originalRows=expected.Candidates.Where(row=>row.Index<originalCount).ToArray();
        Assert.IsTrue(originalRows.Any(deep=>deep.Scan is {Nearest:<.25,TerminalStatus:VolumeQueryStatus.Contact}&&
            originalRows.Any(later=>later.Index>deep.Index&&later.Prefix.Status==WalkingPhysicalPrefixStatus.Refused)));
        Assert.AreEqual(expected.Candidates[^1].Prefix,expected.Block.Prefix!.Value);
        Assert.AreEqual(expected.Candidates.Last(row=>row.Scan.HasValue).Scan!.Value,expected.Block.CandidateScan!.Value);
        foreach(var row in expected.Candidates)
        {
            Assert.IsGreaterThan(row.Before,row.After);
            Assert.AreEqual(row.Prefix.Charged,row.Meshes.Sum(mesh=>mesh.Raw.Charged));
            Assert.AreEqual(row.Prefix.ScanOrdinals,row.Meshes.Sum(mesh=>mesh.Raw.Scan));
        }
    }

    [TestMethod]
    public void R2SharedStepEquationsCheckAcceptedBlockRadialRefusalAndLaterFailure()
    {
        using var accepted=StepFixture(true);
        using var refused=StepFixture(false);
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        var high=CheckStep(accepted.Generation,state,VolumeQueryLimits.Default);
        Assert.IsTrue(high.Block.Blocked);Assert.AreEqual(VolumeQueryStatus.Clear,high.Status);
        var radial=CheckStep(refused.Generation,state,VolumeQueryLimits.Default);
        Assert.IsFalse(radial.Block.Blocked);Assert.AreEqual(WalkingHorizontalBlockReason.PrefixRefused,radial.Block.Reason);
        // Fixed finite budget table; requires a real H2 acceptance followed by a later old-stage refusal.
        var laterFailures=0;
        for(var limit=20;limit<=100;limit++)
        {
            var result=CheckStep(accepted.Generation,state,new(limit,64));
            if(result.Block.Blocked&&result.Status!=VolumeQueryStatus.Clear)
            {
                laterFailures++;Assert.AreEqual(state,result.Result.State);
                Assert.IsTrue(result.Stages[(int)WalkingStageRole.DestinationSupport].Reached);
            }
        }
        Assert.IsGreaterThan(0,laterFailures);
    }

    [TestMethod]
    public void R2ComparisonRejectsTamperedEvidenceChargesSignedZerosAndConsumerState()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var body=fixture.Body(Start,Start+Axis);
        var expected=WalkingHorizontalBlockPolicyReference.Evaluate(fixture.Generation,body,Motion,VolumeQueryLimits.Default);
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingHorizontalBlockPolicyReference.CompareBlock(expected.Block,
            expected.Block with {ConsumedAfter=expected.Block.ConsumedAfter-1}));
        var prefix=expected.Block.Prefix!.Value;
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingHorizontalBlockPolicyReference.CompareBlock(expected.Block,
            expected.Block with {Prefix=prefix with {Threshold=prefix.Threshold+1e-12}}));
        var scan=expected.Block.CandidateScan!.Value;
        var negativeZero=BitConverter.Int64BitsToDouble(long.MinValue);
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingHorizontalBlockPolicyReference.CompareBlock(expected.Block,
            expected.Block with {CandidateScan=scan with {Normal=scan.Normal with {Y=negativeZero}}}));
        using var step=StepFixture(true);var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        var actual=CheckStep(step.Generation,state,VolumeQueryLimits.Default);
        var moved=actual.Result with {State=actual.Result.State with {Velocity=new(1,0,0)}};
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingStepConformance.VerifyHorizontalBlock(step.Generation,state,1,0,
            VolumeQueryLimits.Default,actual.Stages,actual.Policy,actual.Block,moved,actual.Status));
        var changed=(WalkingStageObservation[])actual.Stages.Clone();changed[3]=changed[3] with {RemainingAfter=0};
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingStepConformance.VerifyHorizontalBlock(step.Generation,state,1,0,
            VolumeQueryLimits.Default,changed,actual.Policy,actual.Block,actual.Result,actual.Status));
    }

    private static WalkingHorizontalBlockPolicyReference.Evaluation Check(VolumeGeneration generation,VolumeCapsule body,
        PlanetVector delta,VolumeQueryLimits limits,PlanetVector? endA=null,PlanetVector? endB=null)
    {
        var expected=WalkingHorizontalBlockPolicyReference.Evaluate(generation,body,delta,limits,endA,endB);
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        var actual=VolumeCollision.QueryWalkingHorizontalBlock(generation,body,delta,limits,observed,endA,endB);
        WalkingHorizontalBlockPolicyReference.Compare(expected,actual,observed[0]);return expected;
    }
    private sealed record StepResult(PlanetWalkResult Result,VolumeQueryStatus Status,WalkingStageObservation[] Stages,
        WalkingPolicyObservation Policy,WalkingHorizontalBlockDecision Block);
    private static StepResult CheckStep(VolumeGeneration generation,PlanetWalkState state,VolumeQueryLimits limits)
    {
        var stages=new WalkingStageObservation[6];var policy=new WalkingPolicyObservation[1];var block=new WalkingHorizontalBlockDecision[1];
        var result=VolumeWalker.StepWithHorizontalBlockPolicy(generation,state,1,0,limits,out var status,block,policy,stages);
        WalkingStepConformance.VerifyHorizontalBlock(generation,state,1,0,limits,stages,policy[0],block[0],result,status);
        return new(result,status,stages,policy[0],block[0]);
    }
    private static WalkingNoPolicyIterationTests.Fixture StepFixture(bool sloped)
    {
        using var origin=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var foot=VolumeCollision.Local(origin.Generation,new(0,0,16));var wx=(float)(foot.X+.26);
        var wy=(float)foot.Y;var wz=(float)foot.Z;
        var wall=WalkingNoPolicyIterationTests.Triangle(new(wx-(sloped?.8f:0),wy-12,wz-8),
            new(wx-(sloped?.8f:0),wy+12,wz-8),new(wx+(sloped?1.6f:0),wy,wz+16));
        return new(WalkingNoPolicyIterationTests.Floor().Append(wall).ToArray());
    }
    private static void Bits(double a,double b)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(a),BitConverter.DoubleToInt64Bits(b));
}

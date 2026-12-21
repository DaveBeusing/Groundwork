using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingHorizontalBlockTests
{
    private static readonly CollisionVector Start=new(31.6,32,32.2);
    private static readonly CollisionVector Axis=new(0,0,1.2);
    private static readonly PlanetVector Motion=new(.5,0,0);
    private static VolumeTriangle Wall()=>WalkingNoPolicyIterationTests.Triangle(new(32,20,20),new(32,44,20),new(32,32,48));

    [TestMethod]
    public void BlockRequiresTolerancePrefixAndActualOriginalContactWithoutExposingContactResult()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var body=fixture.Body(Start,Start+Axis);
        var result=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,Motion,VolumeQueryLimits.Default);
        var block=result.Block;
        Assert.IsTrue(block.Attempted&&block.Blocked,block.ToString());
        Assert.AreEqual(WalkingHorizontalBlockReason.Blocked,block.Reason);
        Assert.AreEqual(VolumeQueryStatus.Invalid,result.Ordinary.Status);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified,block.Prefix!.Value.Status);
        var candidate=block.CandidateScan!.Value;
        Assert.AreEqual(VolumeQueryStatus.Contact,candidate.TerminalStatus);
        Assert.IsTrue(candidate.Nearest>=.25&&candidate.Nearest<=.2501);
        Assert.AreEqual(block.ConsumedAfter,result.Ordinary.TriangleTests);
        var fresh=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,Motion,
            VolumeQueryLimits.Default,candidate.Fraction);
        Assert.AreEqual(candidate,fresh);
        var strict=VolumeCollision.CertifyWalkingPhysicalPrefix(fixture.Generation,Start,Start+Axis,
            new(Motion),new(Motion),.25,candidate.Fraction,WalkingPhysicalPrefixMode.StrictRadius,100);
        // This simple wall also proves strict clearance; H2 still uses its separately named obligation.
        Assert.AreEqual(WalkingPhysicalPrefixStatus.StrictRadiusCertified,strict.Status);
    }

    [TestMethod]
    public void EveryCreditBoundaryRetainsChargesAndDoesNotExceedCeiling()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var body=fixture.Body(Start,Start+Axis);
        for(var limit=1;limit<=120;limit++)
        {
            var result=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,Motion,new(limit,64));
            Assert.IsLessThanOrEqualTo(limit,result.Ordinary.TriangleTests);
            var block=result.Block;
            if(block.Attempted)
            {
                Assert.IsGreaterThanOrEqualTo(block.ConsumedBefore+21,block.ConsumedAfter);
                Assert.IsLessThanOrEqualTo(limit-block.TriangleCount,block.ConsumedAfter);
            }
            else if(block.Reason==WalkingHorizontalBlockReason.NoCredit)
                Assert.AreEqual(block.ConsumedBefore,block.ConsumedAfter);
        }
    }

    [TestMethod]
    public void FullAxisPrefixCanPassWhileDeepOriginalContactStillDeclines()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var body=fixture.Body(Start,Start+Axis);
        var endA=fixture.Position(Start+new CollisionVector(Motion));
        var endB=fixture.Position(Start+Axis+new CollisionVector(.5003,0,0));
        var result=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,Motion,
            VolumeQueryLimits.Default,endA:endA,endB:endB);
        Assert.IsTrue(result.Block.Attempted);Assert.IsFalse(result.Block.Blocked);
        Assert.IsGreaterThan(0,result.Block.CandidateRefusals);
        Assert.IsGreaterThan(0,result.Block.DeepContactRefusals);
        Assert.AreEqual(VolumeQueryStatus.Contact,result.Block.CandidateScan!.Value.TerminalStatus);
        Assert.IsLessThan(.25,result.Block.CandidateScan.Value.Nearest);
        Assert.IsGreaterThan(result.Block.ConsumedBefore+21,result.Block.ConsumedAfter);
    }

    [TestMethod]
    public void EarlierOriginalTerminalsAndH1SuccessRemainUnchanged()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        foreach(var body in new[]{fixture.Body(Start,Start+Axis),fixture.Body(new(31.9,32,32.2),new(31.9,32,33.4))})
        {
            var original=VolumeCollision.Sweep(fixture.Generation,body,default,VolumeQueryLimits.Default);
            var opt=VolumeCollision.QueryWalkingHorizontalBlock(fixture.Generation,body,default,VolumeQueryLimits.Default);
            Assert.AreEqual(original,opt.Ordinary);
            Assert.IsFalse(opt.Block.Attempted);
        }
        using var edge=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge());
        var source=edge.Body(new(31.6,31.6,32.2),new(32.25,32.25,37));
        var motion=new PlanetVector(.25,-.25,0);
        var h1=VolumeCollision.SweepWalkingHorizontal(edge.Generation,source,motion,VolumeQueryLimits.Default);
        var h2=VolumeCollision.QueryWalkingHorizontalBlock(edge.Generation,source,motion,VolumeQueryLimits.Default);
        Assert.AreEqual(h1,h2.Ordinary);Assert.IsFalse(h2.Block.Attempted);
    }

    [TestMethod]
    public void PrivateWalkingConsumerZerosAllLateralMotionAndRetainsStaticRefusal()
    {
        using var originFixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var foot=VolumeCollision.Local(originFixture.Generation,new(0,0,16));
        var wx=(float)(foot.X+.26);var wy=(float)foot.Y;var wz=(float)foot.Z;
        var wall=WalkingNoPolicyIterationTests.Triangle(new(wx-.8f,wy-12,wz-8),new(wx-.8f,wy+12,wz-8),new(wx+1.6f,wy,wz+16));
        var triangles=WalkingNoPolicyIterationTests.Floor().Append(wall).ToArray();
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(triangles);
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingHorizontalBlockDecision> block=stackalloc WalkingHorizontalBlockDecision[1];
        Span<WalkingStageObservation> stages=stackalloc WalkingStageObservation[6];
        var result=VolumeWalker.StepWithHorizontalBlockPolicy(fixture.Generation,state,1,0,
            VolumeQueryLimits.Default,out var status,block,stages:stages);
        Assert.IsTrue(block[0].Blocked,$"{block[0]} status={status} stages={string.Join(" | ",stages.ToArray())}");
        Assert.AreEqual(VolumeQueryStatus.Clear,status);
        Assert.AreEqual(state.Position.X,result.State.Position.X);
        Assert.AreEqual(state.Position.Y,result.State.Position.Y);
        Assert.AreEqual(0d,result.State.Velocity.X);Assert.AreEqual(0d,result.State.Velocity.Y);
        Assert.IsTrue(stages[(int)WalkingStageRole.DestinationSupport].Reached);
        Assert.IsTrue(stages[(int)WalkingStageRole.Fall].Reached);
        Assert.IsTrue(stages[(int)WalkingStageRole.Clearance].Reached);
        for(var i=0;i<32;i++)_ = VolumeWalker.StepWithHorizontalBlockPolicy(fixture.Generation,state,1,0,
            VolumeQueryLimits.Default,out _,block);
        var before=GC.GetAllocatedBytesForCurrentThread();var blockedCount=0;
        for(var i=0;i<64;i++)
        {
            _ = VolumeWalker.StepWithHorizontalBlockPolicy(fixture.Generation,state,1,0,
                VolumeQueryLimits.Default,out _,block);
            if(block[0].Blocked)blockedCount++;
        }
        var bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.AreEqual(64,blockedCount);
        if(bytes!=0)
        {
            // Failure-only follow-up: never changes or rescues the original zero assertion.
            try { ReportWarmAllocationFailure(fixture.Generation,state,block,bytes); }
            catch(Exception) { /* Diagnostic failure must not replace the original raw-byte failure below. */ }
        }
        Assert.AreEqual(0L,bytes);
        var staticCalls=0;
        VolumeSweepResult Static(VolumeCapsule from,VolumeCapsule to)
        {
            staticCalls++;
            return new(staticCalls==3?VolumeQueryStatus.CoverageUnavailable:VolumeQueryStatus.Clear,0,default,fixture.Generation.Info,0);
        }
        var refused=VolumeWalker.StepWithHorizontalBlockPolicy(fixture.Generation,state,1,0,
            VolumeQueryLimits.Default,out var refusedStatus,block,sweepStatic:Static);
        Assert.AreEqual(3,staticCalls);
        Assert.AreEqual(WalkingHorizontalBlockReason.StaticRefused,block[0].Reason);
        Assert.IsFalse(block[0].Blocked);
        Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable,refusedStatus);
        Assert.AreEqual(state,refused.State);
    }

    [TestMethod]
    public void RadiallyTiltingUpperAxisRefusesUnsafeLowerAProposalAndRetainsOrdinaryContact()
    {
        using var originFixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var foot=VolumeCollision.Local(originFixture.Generation,new(0,0,16));
        var wx=(float)(foot.X+.26);var wy=(float)foot.Y;var wz=(float)foot.Z;
        var wall=WalkingNoPolicyIterationTests.Triangle(new(wx,wy-12,wz-8),new(wx,wy+12,wz-8),new(wx,wy,wz+16));
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor().Append(wall).ToArray());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingHorizontalBlockDecision> block=stackalloc WalkingHorizontalBlockDecision[1];
        var result=VolumeWalker.StepWithHorizontalBlockPolicy(fixture.Generation,state,1,0,
            VolumeQueryLimits.Default,out var status,block);
        Assert.IsTrue(block[0].Attempted);Assert.IsFalse(block[0].Blocked);
        Assert.AreEqual(WalkingHorizontalBlockReason.PrefixRefused,block[0].Reason);
        Assert.AreEqual(VolumeQueryStatus.Clear,status);
        Assert.AreEqual(state.Position,result.State.Position);
        Assert.IsGreaterThan(0,block[0].Prefix!.Value.Charged);
    }

    [TestMethod]
    public void BoundedProposalScratchRejectsInvalidInputsAndKeepsSortedFiniteRoots()
    {
        Span<double> scratch=stackalloc double[20];
        var count=VolumeCollision.WalkingBlockCandidates(scratch,Start,new(Motion),new(32,20,20),new(32,44,20),new(32,32,48),.25,0);
        Assert.IsTrue(count>0&&count<=20);
        for(var i=0;i<count;i++)
        {
            Assert.IsTrue(double.IsFinite(scratch[i])&&scratch[i]>0&&scratch[i]<=1);
            if(i>0)Assert.IsGreaterThan(scratch[i-1],scratch[i]);
        }
        Assert.AreEqual(0,VolumeCollision.WalkingBlockCandidates(scratch,Start,new(Motion),default,default,default,double.NaN,0));
        Assert.AreEqual(0,VolumeCollision.WalkingBlockCandidates(scratch[..19],Start,new(Motion),default,default,default,.25,0));
    }

    [TestMethod]
    public void ValuesHaveNoReferencesAndWarmAcceptedAndDeclinedQueriesAllocateNothing()
    {
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<WalkingHorizontalBlockDecision>());
        // The wrapper retains the existing Sweep result's VolumeGenerationInfo reference fields.
        Assert.AreEqual(RuntimeHelpers.IsReferenceOrContainsReferences<VolumeSweepResult>(),
            RuntimeHelpers.IsReferenceOrContainsReferences<WalkingHorizontalQueryResult>());
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(Wall());
        var body=fixture.Body(Start,Start+Axis);
        for(var i=0;i<32;i++)Batch(fixture.Generation,body);
        var before=GC.GetAllocatedBytesForCurrentThread();var sum=0;
        for(var i=0;i<64;i++)sum+=Batch(fixture.Generation,body);
        var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.IsGreaterThan(0,sum);Assert.AreEqual(0L,allocated);
        Console.WriteLine($"BlockDecision={Unsafe.SizeOf<WalkingHorizontalBlockDecision>()} QueryResult={Unsafe.SizeOf<WalkingHorizontalQueryResult>()} proposalScratch=320B(max;nearest160+hint160) callerBlockScratch={Unsafe.SizeOf<WalkingHorizontalBlockDecision>()}B warmBytes={allocated}");
    }
    private static object? _failurePositiveEscape;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReportWarmAllocationFailure(VolumeGeneration generation,PlanetWalkState state,
        Span<WalkingHorizontalBlockDecision> block,long originalBytes)
    {
        var deltas=new long[64]; // Post-failure allocation, before every follow-up bracket.
        for(var i=0;i<64;i++)
        {
            var before=GC.GetAllocatedBytesForCurrentThread();
            _=VolumeWalker.StepWithHorizontalBlockPolicy(generation,state,1,0,VolumeQueryLimits.Default,out _,block);
            deltas[i]=GC.GetAllocatedBytesForCurrentThread()-before;
        }
        var emptyBefore=GC.GetAllocatedBytesForCurrentThread();var scalar=0;
        for(var i=0;i<64;i++)scalar+=i;
        var emptyBytes=GC.GetAllocatedBytesForCurrentThread()-emptyBefore;
        var positiveBefore=GC.GetAllocatedBytesForCurrentThread();
        AllocateFailurePositiveControl();
        var positiveBytes=GC.GetAllocatedBytesForCurrentThread()-positiveBefore;
        Console.WriteLine(WalkingWarmAllocationReport.Format(originalBytes,deltas,emptyBytes,scalar,positiveBytes));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AllocateFailurePositiveControl()=>Volatile.Write(ref _failurePositiveEscape,new object());
    private static int Batch(VolumeGeneration generation,VolumeCapsule body)=>
        VolumeCollision.QueryWalkingHorizontalBlock(generation,body,Motion,VolumeQueryLimits.Default).Ordinary.TriangleTests+
        VolumeCollision.QueryWalkingHorizontalBlock(generation,body,Motion,new(3,64)).Ordinary.TriangleTests;
}

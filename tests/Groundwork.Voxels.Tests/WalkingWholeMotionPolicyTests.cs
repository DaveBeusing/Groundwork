using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingWholeMotionPolicyTests
{
    private static readonly CollisionVector Start=new(31.6,31.6,32.2);
    private static readonly CollisionVector Axis=new(.65,.65,4.8);
    private static readonly PlanetVector Tangent=new(.25,-.25,0);

    [TestMethod]
    public void WholeMotionPolicyExecutesOriginalEndpointScanAfterARealProof()
    {
        using var fixture=new Fixture(Edge());
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        var trace=new LooseBodyHoldTrace(false);
        var result=VolumeCollision.SweepWalkingHorizontal(fixture.Generation,fixture.Body(Start,Start+Axis),
            Tangent,VolumeQueryLimits.Default,observed,trace:trace);
        var decision=observed[0];
        Assert.IsTrue(decision.Attempted&&decision.Applied,decision.ToString());
        Assert.IsTrue(decision.Certificate.HasValue);
        Assert.AreEqual(WalkingCertificateStatus.Proven,decision.Certificate.Value.Status);
        Assert.AreEqual(VolumeQueryStatus.Clear,result.Status);
        Assert.AreEqual(2,trace.IterationCount);
        Assert.AreEqual(1d,trace.Iterations[1].Fraction);
        Assert.AreEqual(1d,decision.EffectiveNextFraction);
        Bits(decision.OriginalNext,trace.Iterations[0].NextFraction);
        Assert.IsLessThan(1d,decision.OriginalNext);
        Assert.AreEqual(1,decision.ScanReserve);
        Assert.AreEqual(decision.ConsumedBefore+decision.ProofCharged,decision.ConsumedAfter);
        Assert.AreEqual(decision.ConsumedAfter+decision.ScanReserve,result.TriangleTests);
        Assert.IsTrue(trace.Sweeps[0].ReturnReason is "AdvanceBeyondEnd" or "ZeroSpeedOrNoCandidate");
    }

    [TestMethod]
    public void FailedProofRetainsChargesAndOriginalAdvanceWithoutSpendingReserve()
    {
        using var fixture=new Fixture(Edge(),Wall());
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        var result=VolumeCollision.SweepWalkingHorizontal(fixture.Generation,fixture.Body(Start,Start+Axis),
            Tangent,new(1000,64),observed);
        var decision=observed[0];
        Assert.IsTrue(decision.Attempted&&!decision.Applied);
        Assert.AreEqual(WalkingCertificateStatus.Refused,decision.Certificate!.Value.Status);
        Assert.AreEqual(WalkingCertificateFailure.Support,decision.Certificate.Value.Reason);
        Assert.IsGreaterThan(0,decision.ProofCharged);
        Bits(decision.OriginalNext,decision.EffectiveNextFraction);
        Assert.AreEqual(decision.ConsumedBefore+decision.ProofCharged,decision.ConsumedAfter);
        Assert.IsLessThanOrEqualTo(1000-decision.ScanReserve,decision.ConsumedAfter);
        Assert.IsTrue(result.TriangleTests>=decision.ConsumedAfter&&result.TriangleTests<=1000);
    }

    [TestMethod]
    public void LowBudgetsReserveNextScanAndKeepEveryReachedProofCharge()
    {
        using var fixture=new Fixture(Edge());
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        foreach(var limit in new[]{1,2,3,805,806})
        {
            var result=VolumeCollision.SweepWalkingHorizontal(fixture.Generation,fixture.Body(Start,Start+Axis),
                Tangent,new(limit,64),observed);
            var decision=observed[0];
            Assert.IsLessThanOrEqualTo(limit,result.TriangleTests);
            if(limit<=2)
            {
                Assert.IsFalse(decision.Attempted);
                Assert.IsFalse(decision.Certificate.HasValue);
                Assert.AreEqual(WalkingPolicySkip.NoProofCredit,decision.SkipReason);
            }
            else
            {
                Assert.IsTrue(decision.Attempted);
                Assert.AreEqual(limit-decision.ConsumedBefore-decision.ScanReserve,decision.ProofAllowance);
                Assert.AreEqual(decision.ConsumedBefore+decision.ProofCharged,decision.ConsumedAfter);
                Assert.IsLessThanOrEqualTo(limit-decision.ScanReserve,decision.ConsumedAfter);
                Assert.AreEqual(limit==806,decision.Applied);
            }
        }
        var oneIteration=VolumeCollision.SweepWalkingHorizontal(fixture.Generation,fixture.Body(Start,Start+Axis),
            Tangent,new(1000,1),observed);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,oneIteration.Status);
        Assert.IsFalse(observed[0].Attempted);
        Assert.AreEqual(WalkingPolicySkip.NoFollowingIteration,observed[0].SkipReason);
    }

    [TestMethod]
    public void OriginalTerminalResultsRunBeforeAnyPolicyAttempt()
    {
        using var fixture=new Fixture(Edge());
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        foreach(var request in new[]
        {
            (fixture.Body(Start,Start+Axis),default(PlanetVector)),
            (fixture.Body(new(32.25,32.25,32.1),new(32.25,32.25,33.3)),Tangent),
            (fixture.Body(new(32.25,32.25,33),new(32.25,32.25,34.2)),new PlanetVector(.001,0,0))
        })
        {
            var ordinary=VolumeCollision.Sweep(fixture.Generation,request.Item1,request.Item2,VolumeQueryLimits.Default);
            var policy=VolumeCollision.SweepWalkingHorizontal(fixture.Generation,request.Item1,request.Item2,
                VolumeQueryLimits.Default,observed);
            Assert.AreEqual(ordinary,policy);
            Assert.IsFalse(observed[0].Attempted);
            Assert.IsFalse(observed[0].Certificate.HasValue);
        }
    }

    [TestMethod]
    public void InitialPointCallerStaysOnOriginalPointPolicyEvenWithMovingEndpoints()
    {
        using var fixture=new Fixture(Edge());
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        var body=fixture.Body(Start,Start);
        var endA=fixture.Position(Start+new CollisionVector(.5,-.5,0));
        var endB=fixture.Position(Start+new CollisionVector(.5,-.5,1.2));
        var ordinary=VolumeCollision.Sweep(fixture.Generation,body,Tangent,new(1000,64),endA,endB);
        var policy=VolumeCollision.SweepWalkingHorizontal(fixture.Generation,body,Tangent,new(1000,64),
            observed,endA,endB);
        Assert.AreEqual(ordinary,policy);
        Assert.IsFalse(observed[0].Attempted);
        Assert.IsFalse(observed[0].Certificate.HasValue);
        Assert.AreEqual(WalkingPolicySkip.InitialPointAxis,observed[0].SkipReason);
    }

    [TestMethod]
    public void ExistingSweepSignaturesAndExhaustiveOracleRemainOrdinary()
    {
        using var fixture=new Fixture(Edge());
        var body=fixture.Body(new(32.25,32.25,33),new(32.25,32.25,34.2));
        var motion=new PlanetVector(.01,0,0);
        var ordinary=VolumeCollision.Sweep(fixture.Generation,body,motion,VolumeQueryLimits.Default);
        var oracle=VolumeCollision.Sweep(fixture.Generation,body,motion,VolumeQueryLimits.Default,exhaustive:true);
        var manifold=default(VolumeCollisionContactManifold);
        Span<VolumeCollisionCoherentCache> coherent=stackalloc VolumeCollisionCoherentCache[1];
        var second=VolumeCollision.Sweep(fixture.Generation,body,motion,VolumeQueryLimits.Default,ref manifold,
            coherentCache:coherent);
        Assert.AreEqual(ordinary,second);
        Assert.AreEqual(ordinary,oracle);
        Assert.AreEqual(VolumeQueryStatus.Clear,ordinary.Status);
    }

    [TestMethod]
    public void StepOptInPreservesPortableSuccessfulStatesAndStaticBlocking()
    {
        using var fixture=new Fixture(Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        foreach(var direction in new[]{(0d,0d),(1d,0d),(-1d,0d),(0d,1d)})
        {
            var ordinary=VolumeWalker.Step(fixture.Generation,state,direction.Item1,direction.Item2,
                VolumeQueryLimits.Default,out var oldStatus);
            var policy=VolumeWalker.StepWithWholeMotionPolicy(fixture.Generation,state,direction.Item1,direction.Item2,
                VolumeQueryLimits.Default,out var newStatus,observed);
            Assert.AreEqual(VolumeQueryStatus.Clear,oldStatus);
            Assert.AreEqual(oldStatus,newStatus);
            Assert.AreEqual(ordinary,policy);
            StateBits(ordinary.State,policy.State);
            Assert.IsFalse(observed[0].Attempted);
        }
        var blocked=VolumeWalker.Step(fixture.Generation,state,1,0,VolumeQueryLimits.Default,out var blockedStatus,StaticBlock);
        var blockedPolicy=VolumeWalker.StepWithWholeMotionPolicy(fixture.Generation,state,1,0,
            VolumeQueryLimits.Default,out var blockedPolicyStatus,observed,StaticBlock);
        Assert.AreEqual(blockedStatus,blockedPolicyStatus);
        Assert.AreEqual(blocked,blockedPolicy);
        StateBits(blocked.State,blockedPolicy.State);
        Assert.AreEqual(PlanetWalkStatus.Held,blockedPolicy.Status);
        var invalid=VolumeWalker.StepWithWholeMotionPolicy(fixture.Generation,state,double.NaN,0,
            VolumeQueryLimits.Default,out var invalidStatus,observed);
        Assert.AreEqual(VolumeQueryStatus.Invalid,invalidStatus);
        Assert.AreEqual(PlanetWalkStatus.Held,invalid.Status);
        Assert.IsFalse(observed[0].Attempted);
        Assert.IsFalse(observed[0].Certificate.HasValue);
    }

    [TestMethod]
    public void PolicySuccessRefusalAndBudgetPathsAllocateNoWarmedManagedBytes()
    {
        using var success=new Fixture(Edge());
        using var refusal=new Fixture(Edge(),Wall());
        var body=success.Body(Start,Start+Axis);
        for(var i=0;i<32;i++)_ = Batch(success.Generation,refusal.Generation,body);
        var before=GC.GetAllocatedBytesForCurrentThread();
        var checksum=0L;
        for(var i=0;i<64;i++)checksum+=Batch(success.Generation,refusal.Generation,body);
        var bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.IsGreaterThan(0L,checksum);
        Assert.AreEqual(0L,bytes);
    }

    private static long Batch(VolumeGeneration success,VolumeGeneration refusal,VolumeCapsule body)
    {
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        long value=VolumeCollision.SweepWalkingHorizontal(success,body,Tangent,VolumeQueryLimits.Default,observed).TriangleTests;
        value+=VolumeCollision.SweepWalkingHorizontal(refusal,body,Tangent,new(1000,64),observed).TriangleTests;
        value+=VolumeCollision.SweepWalkingHorizontal(success,body,Tangent,new(3,64),observed).TriangleTests;
        value+=VolumeCollision.SweepWalkingHorizontal(success,new(body.A,body.A,body.Radius),
            Tangent,new(1000,64),observed).TriangleTests;
        return value;
    }
    private static VolumeSweepResult StaticBlock(VolumeCapsule start,VolumeCapsule end)=>
        start==end?new(VolumeQueryStatus.Clear,1,default,default,0):
            new(VolumeQueryStatus.Contact,.5,new(0,0,1),default,0);
    private static void Bits(double a,double b)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(a),BitConverter.DoubleToInt64Bits(b));
    private static void StateBits(PlanetWalkState a,PlanetWalkState b)
    {
        Bits(a.Position.X,b.Position.X);Bits(a.Position.Y,b.Position.Y);Bits(a.Position.Z,b.Position.Z);
        Bits(a.Heading.X,b.Heading.X);Bits(a.Heading.Y,b.Heading.Y);Bits(a.Heading.Z,b.Heading.Z);
        Bits(a.Velocity.X,b.Velocity.X);Bits(a.Velocity.Y,b.Velocity.Y);Bits(a.Velocity.Z,b.Velocity.Z);
    }
    private static VolumeTriangle Edge()=>Triangle(new(32,32,32),new(33,32,32),new(32,33,32));
    private static VolumeTriangle Wall()=>Triangle(new(32.5f,28,30),new(32.5f,36,30),new(32.5f,32,36));
    private static VolumeTriangle[] Floor()=>
        [Triangle(new(0,0,48),new(128,0,48),new(128,128,48)),Triangle(new(0,0,48),new(128,128,48),new(0,128,48))];
    private static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>
        new(new(a,Vector3.UnitZ,1),new(b,Vector3.UnitZ,1),new(c,Vector3.UnitZ,1));

    private sealed class Fixture:IDisposable
    {
        private readonly VolumeArtifacts artifacts;
        internal VolumeGeneration Generation {get;}
        internal Fixture(params VolumeTriangle[] triangles)
        {
            var source=new VoidSource();
            var selection=VolumeStreamingSelection.Select(source.Descriptor,new(0,0,32),new(-1,0,0));
            var store=new PlanetBrickStore(source,(long)selection.Requests.Length*PlanetBrickStore.BrickPayloadBytes,selection.Requests.Length);
            foreach(var request in selection.Requests)Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan=VolumeMeshPlan.TryCreate(store,selection.Requests,1,long.MaxValue);
            Assert.IsNotNull(plan);
            artifacts=new(store,plan,[new PlanetVolumeMesh(source.Descriptor,selection.Minimum.Vertex(0,0,0),1,0,plan.Identity,triangles)]);
            Generation=new(1,VolumeWorkClass.Movement,selection,0,1,default,100000,default,source){Artifacts=artifacts};
        }
        internal PlanetVector Position(CollisionVector local)
        {
            var origin=Generation.Selection.Minimum.Vertex(0,0,0);
            return new(origin.X+local.X,origin.Y+local.Y,origin.Z+local.Z);
        }
        internal VolumeCapsule Body(CollisionVector a,CollisionVector b)=>new(Position(a),Position(b),.25);
        public void Dispose()=>artifacts.Dispose();
    }
    private sealed class VoidSource:IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor {get;}=new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),42,1,1,1,new string('a',64),128);
        public long SampleDensity(LatticeCoordinate point)=>1;
        public ushort SampleMaterial(LatticeCoordinate point)=>1;
    }
}

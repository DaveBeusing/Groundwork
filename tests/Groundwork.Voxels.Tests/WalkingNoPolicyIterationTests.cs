using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingNoPolicyIterationTests
{
    [TestMethod]
    public void FreshZeroAndEndpointMatchActualH1ScansWithOriginalFullMotionContext()
    {
        using var fixture=new Fixture(Edge());
        var start=new CollisionVector(31.6,31.6,32.2);
        var body=fixture.Body(start,start+new CollisionVector(.65,.65,4.8));
        var displacement=new PlanetVector(.25,-.25,0);
        // Explicit distinct endpoints exercise original affine setup, not rebasing at f1.
        var endA=fixture.Position(start+new CollisionVector(displacement));
        var endB=fixture.Position(start+new CollisionVector(.65,.65,4.8)+new CollisionVector(displacement));
        var trace=new LooseBodyHoldTrace(false);
        Span<WalkingPolicyObservation> policy=stackalloc WalkingPolicyObservation[1];
        var result=VolumeCollision.SweepWalkingHorizontal(fixture.Generation,body,displacement,
            VolumeQueryLimits.Default,policy,endA,endB,trace);
        Assert.IsTrue(policy[0].Applied);
        Assert.AreEqual(2,trace.IterationCount);
        for(var i=0;i<2;i++)
        {
            var actual=trace.Iterations[i];
            var fresh=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,displacement,
                VolumeQueryLimits.Default,actual.Fraction,endA,endB);
            Assert.IsTrue(fresh.ScanOccurred&&fresh.ScanCompleted);
            Assert.AreEqual(actual.CurrentA,fresh.CurrentA);Assert.AreEqual(actual.CurrentB,fresh.CurrentB);
            Bits(actual.Speed,fresh.Speed);Bits(actual.Nearest,fresh.Nearest);
            Assert.AreEqual(actual.Normal,fresh.Normal);Assert.AreEqual(actual.Mesh,fresh.Mesh);
            Assert.AreEqual(actual.Triangle,fresh.Triangle);Assert.AreEqual(actual.TieCount,fresh.TieCount);
            Assert.AreEqual(actual.TransitionTieMesh,fresh.TieMesh);Assert.AreEqual(actual.TransitionTieTriangle,fresh.TieTriangle);
            Assert.AreEqual(actual.NearestTransition,fresh.IsTransition);
            Assert.AreEqual(1,fresh.TriangleTests); // Fresh scan excludes the earlier scan and proof charges.
            if(i==0)
            {
                Assert.AreEqual(WalkingScanOutcome.WouldAdvance,fresh.Outcome);
                Assert.IsFalse(fresh.TerminalStatus.HasValue);
                Bits(actual.Advance,fresh.Advance);Bits(actual.NextFraction,fresh.NextFraction);
            }
            else
            {
                Assert.AreEqual(WalkingScanOutcome.Terminal,fresh.Outcome);
                Assert.AreEqual(result.Status,fresh.TerminalStatus);
            }
        }
    }

    [TestMethod]
    public void InvalidPointCoverageAndBudgetAreTypedAndNeverBecomeClearObservations()
    {
        using var fixture=new Fixture(Edge(),Edge());
        var body=fixture.Body(new(31.6,31.6,32.2),new(32.25,32.25,37));
        foreach(var fraction in new[]{double.NaN,double.NegativeInfinity,-.01,1.01})
        {
            var scan=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,default,VolumeQueryLimits.Default,fraction);
            Assert.IsFalse(scan.ScanOccurred);Assert.AreEqual(VolumeQueryStatus.Invalid,scan.TerminalStatus);
        }
        var point=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,new(body.A,body.A,.25),default,VolumeQueryLimits.Default,0);
        Assert.IsFalse(point.ScanOccurred);Assert.AreEqual(VolumeQueryStatus.Invalid,point.TerminalStatus);
        var uncovered=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,new(10000,0,0),VolumeQueryLimits.Default,1);
        Assert.IsFalse(uncovered.ScanOccurred);Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable,uncovered.TerminalStatus);
        var limited=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,new(.25,-.25,0),new(1,64),0);
        Assert.IsTrue(limited.ScanOccurred);Assert.IsFalse(limited.ScanCompleted);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,limited.TerminalStatus);Assert.AreEqual(1,limited.TriangleTests);
    }

    [TestMethod]
    public void NonzeroTransitionTiesAndLocallyCollapsedAxisAreObservedExactly()
    {
        using var fixture=new Fixture(Edge(),Edge() with { IsTransition=true });
        var body=fixture.Body(new(31.6,31.6,32.2),new(32.25,32.25,37));
        var trace=new LooseBodyHoldTrace(false);
        _=VolumeCollision.Sweep(fixture.Generation,body,new(.25,-.25,0),VolumeQueryLimits.Default,trace:trace);
        var scan=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,new(.25,-.25,0),VolumeQueryLimits.Default,0);
        var first=trace.Iterations[0];
        Assert.AreEqual(1,first.TieCount);Assert.AreEqual(first.TieCount,scan.TieCount);
        Assert.AreEqual(first.TransitionTieTriangle,scan.TieTriangle);Assert.IsTrue(scan.IsTransition);
        Assert.AreEqual(first.Normal,scan.Normal);Bits(first.Nearest,scan.Nearest);
        var collapsed=new VolumeCapsule(default,new(double.Epsilon,0,0),.25);
        Assert.AreNotEqual(collapsed.A,collapsed.B);
        Assert.AreEqual(VolumeCollision.Local(fixture.Generation,collapsed.A),VolumeCollision.Local(fixture.Generation,collapsed.B));
        var rejected=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,collapsed,default,VolumeQueryLimits.Default,0);
        Assert.AreEqual(VolumeQueryStatus.Invalid,rejected.TerminalStatus);Assert.IsFalse(rejected.ScanOccurred);
        Assert.IsFalse(default(WalkingStageResult).Status.HasValue);
    }

    [TestMethod]
    public void SharedScanAndStageTranscriptsContainNoReferencesAndAllocateNoWarmBytes()
    {
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<WalkingScanObservation>());
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<WalkingStageObservation>());
        using var fixture=new Fixture(Edge());
        var body=fixture.Body(new(31.6,31.6,32.2),new(32.25,32.25,37));
        for(var i=0;i<32;i++)_ = VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,new(.25,-.25,0),VolumeQueryLimits.Default,0);
        var before=GC.GetAllocatedBytesForCurrentThread();var sum=0;
        for(var i=0;i<64;i++)sum+=VolumeCollision.ObserveWalkingNoPolicyIteration(fixture.Generation,body,new(.25,-.25,0),VolumeQueryLimits.Default,i%2).TriangleTests;
        var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.AreEqual(64,sum);Assert.AreEqual(0L,allocated);
    }
    private static void Bits(double a,double b)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(a),BitConverter.DoubleToInt64Bits(b));
    internal static VolumeTriangle Edge()=>Triangle(new(32,32,32),new(33,32,32),new(32,33,32));
    internal static VolumeTriangle Wall()=>Triangle(new(32.5f,28,30),new(32.5f,36,30),new(32.5f,32,36));
    internal static VolumeTriangle[] Floor()=>
        [Triangle(new(0,0,48),new(128,0,48),new(128,128,48)),Triangle(new(0,0,48),new(128,128,48),new(0,128,48))];
    internal static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>
        new(new(a,Vector3.UnitZ,1),new(b,Vector3.UnitZ,1),new(c,Vector3.UnitZ,1));

    internal sealed class Fixture:IDisposable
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

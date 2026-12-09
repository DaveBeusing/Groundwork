using System.Numerics;
using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    private static VolumeTriangle[] IncompleteContactTriangles() =>
    [
        // Actual Body1033 secondary feature in mesh0, then primary feature in mesh1.
        Triangle(new(63,62,63.875f),new(64,62,63.99998474121094f),new(64,63,63.99998474121094f)),
        Triangle(new(64,62,63.99998474121094f),new(64.00001525878906f,62,64),new(64.00001525878906f,63,64)),
    ];
    private static LooseSphereState IncompleteContactInput() => new(
        new(-.03304692735936928,-1.1540453866583995,32.24785458306653),
        new Quaternion(0,0,.5368228f,.84369504f),
        new(-1.5156435778819695,.4436163230198868,-.18943232034961163),new(0,0,1));
    private static VolumePhysicsRead ManifoldRead(VolumeGeneration generation) =>
        new(generation,new(new(1),307,BarrierKind.BeginTick,613,306));

    private static LooseSphereState PrecedingIncompleteContactInput() => new(
        new(-.032515311828991686,-1.15420336630984,32.24798000865021),
        new Quaternion(0,0,.5226873f,.85252446f),
        new(-1.4732960308142529,.431920776688866,-.1841648139838431),new(0,0,1));

    [TestMethod]
    public void ActualPrecedingSkinContactScanProvidesReturnedFractionProposalsAndSecondQueryProgresses()
    {
        using var fixture=new Fixture(IncompleteContactTriangles());
        var input=PrecedingIncompleteContactInput(); var settings=new LooseSphereSettings(Radius,0,0);
        var trace=new LooseBodyHoldTrace(false);
        var result=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,settings,VolumeQueryLimits.Default,trace);
        Assert.AreEqual("SkinContactCertificate",trace.Sweeps[0].ReturnReason);
        Assert.IsGreaterThan(0d,trace.Sweeps[0].Result.Fraction);
        Assert.IsGreaterThanOrEqualTo(2,trace.Sweeps[0].ProposalCount);
        Assert.AreEqual(VolumeQueryStatus.Clear,trace.Sweeps[1].Result.Status);
        Assert.AreEqual(VolumeQueryStatus.Contact,result.Status); Assert.AreEqual(2,result.Sweeps);
        Assert.AreNotEqual(input.Position,result.State.Position);
        var oracle=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,settings,VolumeQueryLimits.Default,null,exhaustive:true);
        Assert.AreEqual(oracle,result); Assert.IsTrue(LooseBodyFailedStepKey.SameState(oracle.State,result.State));
    }

    [TestMethod]
    public void SuccessfulSkinCandidateScanKeepsPublicPrimaryCostsAndExactOriginalQueryAnchor()
    {
        using var fixture=new Fixture(IncompleteContactTriangles()); var input=PrecedingIncompleteContactInput();
        var p=new CollisionVector(input.Position);
        var velocity=new CollisionVector(input.Velocity)-p/p.Length*(PlanetSurfaceWalker.GravityStrength*LooseSpherePhysics.StepSeconds);
        var delta=(velocity*LooseSpherePhysics.StepSeconds).Planet;
        var body=new VolumeCapsule(input.Position,input.Position,Radius);
        var plain=VolumeCollision.Sweep(fixture.Generation,body,delta,VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Contact,plain.Status); Assert.IsGreaterThan(0d,plain.Fraction);
        Span<VolumeContactProposal> storage=stackalloc VolumeContactProposal[8];
        var manifold=new VolumeCollisionContactManifold(storage);
        foreach(int budget in new[]{1,127,128,129,plain.TriangleTests-1,plain.TriangleTests,2_000_000})
        {
            var limits=new VolumeQueryLimits(budget,64);
            var original=VolumeCollision.Sweep(fixture.Generation,body,delta,limits);
            var captured=VolumeCollision.Sweep(fixture.Generation,body,delta,limits,ref manifold);
            Assert.AreEqual(original,captured,$"Same final scan, budget {budget}");
            if(captured.Status==VolumeQueryStatus.Contact)
            {
                Assert.IsTrue(manifold.Matches(fixture.Generation.CollisionIdentity,fixture.Generation.Info,body,delta,limits,captured.Fraction));
                Assert.IsFalse(manifold.Matches(fixture.Generation.CollisionIdentity,fixture.Generation.Info,body,delta,limits,0));
            }
            else Assert.IsFalse(manifold.Available);
        }
    }

    [TestMethod]
    public void RecordedTwoFeatureContactUsesOneQuerySidecarAndSecondQueryAuthorizesProgress()
    {
        using var fixture=new Fixture(IncompleteContactTriangles());
        var input=IncompleteContactInput(); var settings=new LooseSphereSettings(Radius,0,0);
        var trace=new LooseBodyHoldTrace(false);
        var result=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,settings,VolumeQueryLimits.Default,trace);
        Assert.AreEqual(VolumeQueryStatus.Contact,result.Status);
        Assert.AreEqual(2,result.Sweeps);
        Assert.AreNotEqual(input.Position,result.State.Position,"Two real inward zero-TOI features cannot silently discard the whole remaining tick.");
        Assert.AreEqual(VolumeQueryStatus.Contact,trace.Sweeps[0].Result.Status);
        Assert.AreEqual(0d,trace.Sweeps[0].Result.Fraction);
        Assert.AreEqual(VolumeQueryStatus.Clear,trace.Sweeps[1].Result.Status,"Only the second full query authorizes movement.");
        Assert.IsGreaterThanOrEqualTo(2,trace.Sweeps[0].ProposalCount);
        Assert.IsFalse(trace.Sweeps[0].Truncated);
        var oracle=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,settings,VolumeQueryLimits.Default,null,exhaustive:true);
        Assert.AreEqual(oracle,result);
    }

    [TestMethod]
    public void SidecarCannotChangePublicPrimaryNormalTransitionTieOrTriangleBudget()
    {
        var triangles=IncompleteContactTriangles();
        using var fixture=new Fixture([..triangles,triangles[1] with {IsTransition=true}]);
        var input=IncompleteContactInput();
        var velocity=new CollisionVector(input.Velocity);
        var p=new CollisionVector(input.Position);
        velocity-=p/p.Length*(PlanetSurfaceWalker.GravityStrength*LooseSpherePhysics.StepSeconds);
        var delta=(velocity*LooseSpherePhysics.StepSeconds).Planet;
        var body=new VolumeCapsule(input.Position,input.Position,Radius);
        Span<VolumeContactProposal> storage=stackalloc VolumeContactProposal[8];
        var manifold=new VolumeCollisionContactManifold(storage);
        foreach(int budget in new[]{1,2,3,4,2_000_000})
        {
            var limits=new VolumeQueryLimits(budget,64);
            var plain=VolumeCollision.Sweep(fixture.Generation,body,delta,limits);
            var captured=VolumeCollision.Sweep(fixture.Generation,body,delta,limits,ref manifold);
            Assert.AreEqual(plain,captured,$"Primary/tie/charge budget {budget}");
            if(captured.Status==VolumeQueryStatus.Contact)
            {
                Assert.IsTrue(captured.IsTransition);
                Assert.IsTrue(manifold.Matches(fixture.Generation.CollisionIdentity,fixture.Generation.Info,body,delta,limits,captured.Fraction));
            }
            else Assert.IsFalse(manifold.Available);
        }
    }

    [TestMethod]
    public void ManifoldAnchorRejectsForeignTerrainNonceInputRadiusLimitsAndFraction()
    {
        Span<VolumeContactProposal> storage=stackalloc VolumeContactProposal[8];
        var manifold=new VolumeCollisionContactManifold(storage);
        Guid nonce=Guid.NewGuid();
        var terrain=new VolumePublicationInfo(1,2,new(3,4,PlanetLocalFrame.Create(default)),default,4,new string('a',64));
        var body=new VolumeCapsule(new(1,2,3),new(1,2,3),Radius); var d=new PlanetVector(.01,0,-.01);
        manifold.Bind(nonce,terrain,body,d,VolumeQueryLimits.Default); manifold.BeginIteration(.25);
        manifold.Consider(new(new(0,0,1),0,1,.25005,false)); manifold.Confirm(.25);
        Assert.IsTrue(manifold.Matches(nonce,terrain,body,d,VolumeQueryLimits.Default,.25));
        Assert.IsFalse(manifold.Matches(Guid.NewGuid(),terrain,body,d,VolumeQueryLimits.Default,.25));
        Assert.IsFalse(manifold.Matches(nonce,terrain with {TerrainRevision=3},body,d,VolumeQueryLimits.Default,.25));
        Assert.IsFalse(manifold.Matches(nonce,terrain with {View=terrain.View with {RendererEpoch=9}},body,d,VolumeQueryLimits.Default,.25));
        Assert.IsFalse(manifold.Matches(nonce,terrain,body with {Radius=Math.BitIncrement(Radius)},d,VolumeQueryLimits.Default,.25));
        Assert.IsFalse(manifold.Matches(nonce,terrain,body with {A=new(2,2,3)},d,VolumeQueryLimits.Default,.25));
        Assert.IsFalse(manifold.Matches(nonce,terrain,body,new(.02,0,-.01),VolumeQueryLimits.Default,.25));
        Assert.IsFalse(manifold.Matches(nonce,terrain,body,d,new(1,64),.25));
        Assert.IsFalse(manifold.Matches(nonce,terrain,body,d,VolumeQueryLimits.Default,.5));
        manifold.BeginIteration(.5);
        Assert.AreEqual(0,manifold.Count); Assert.IsFalse(manifold.Available);
        manifold.Invalidate(); Assert.IsFalse(manifold.Available);
    }

    [TestMethod]
    public void BoundedProposalOverflowAndApproximateDuplicatesRemainVisibleWithoutACompletenessClaim()
    {
        Span<VolumeContactProposal> storage=stackalloc VolumeContactProposal[8];
        var manifold=new VolumeCollisionContactManifold(storage);
        manifold.Bind(Guid.NewGuid(),default,default,default,VolumeQueryLimits.Default); manifold.BeginIteration(0);
        for(int i=0;i<9;i++)
        {
            double angle=i*.2;
            manifold.Consider(new(new(Math.Cos(angle),Math.Sin(angle),0),0,i,.25005,false));
        }
        Assert.AreEqual(8,manifold.Count); Assert.AreEqual(1,manifold.Dropped); Assert.IsTrue(manifold.Truncated);
        manifold.Confirm(0);
        Assert.IsTrue(manifold.Available,"Available proposals are not a complete manifold or a movement certificate.");
        Assert.AreEqual(0,manifold.Get(0).Triangle);
        manifold.BeginIteration(0);
        manifold.Consider(new(new(0,0,1),0,1,.25005,false));
        manifold.Consider(new(new(1e-6,0,Math.Sqrt(1-1e-12)),0,2,.25005,true));
        manifold.Confirm(0);
        Assert.AreEqual(1,manifold.Count); Assert.AreEqual(1,manifold.Dropped); Assert.IsFalse(manifold.Truncated);
        Assert.AreEqual(new CollisionVector(0,0,1),manifold.Get(0).Normal,"Keep an original normal rather than averaging near duplicates.");
    }

    [TestMethod]
    public void UnresolvedCornerAfterTwoContactsReturnsEntireOriginalStateWithoutGravityCommit()
    {
        var wall=Triangle(new(64,40,40),new(64,100,40),new(64,40,100));
        var diagonal=Triangle(new(40,40,40),new(100,100,40),new(40,40,100));
        using var fixture=new Fixture(wall,diagonal);
        var local=new CollisionVector(64+Radius+Skin/2,64+(Radius+Skin/2)*(1+Math.Sqrt(2)),64);
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var input=new LooseSphereState(new(origin.X+local.X,origin.Y+local.Y,origin.Z+local.Z),Quaternion.Identity,
            new(-1,-1,0),new(.1,.2,.3),7);
        var result=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,new(Radius,0,0));
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,result.Status); Assert.AreEqual(2,result.Sweeps);
        Assert.AreEqual(input,result.State,"Unverified residual motion must retain position, orientation, velocity, spin and rest together.");
    }

    [TestMethod]
    public void DuplicateContactFeaturesDoNotApplyFrictionOrSpinImpulseTwice()
    {
        var floor=FlatSeparatingTriangle();
        using var one=new Fixture(floor); using var duplicates=new Fixture(Enumerable.Repeat(floor,5).ToArray());
        var input=new LooseSphereState(new(0,0,32+Radius+Skin/2),Quaternion.Identity,new(.5,0,-.1),new(0,0,2));
        var settings=new LooseSphereSettings(Radius,.7,.2);
        var trace=new LooseBodyHoldTrace(false);
        var plain=LooseSpherePhysics.Step(ManifoldRead(one.Generation),input,settings);
        var repeated=LooseSpherePhysics.Step(ManifoldRead(duplicates.Generation),input,settings,VolumeQueryLimits.Default,trace);
        Assert.AreEqual(plain,repeated);
        Assert.AreEqual(1,trace.Sweeps[0].ProposalCount); Assert.AreEqual(4,trace.Sweeps[0].Dropped);
        Assert.IsFalse(trace.Sweeps[0].Truncated);
    }

    [TestMethod]
    public void ExactlyStationarySupportedResponseCanConsumeTimeAndSleepWithoutAThirdQuery()
    {
        using var fixture=new Fixture(FlatSeparatingTriangle());
        var input=new LooseSphereState(new(0,0,32+Radius+Skin/2),Quaternion.Identity,default,default,LooseSpherePhysics.TicksToSleep-1);
        var result=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,new(Radius,1,0));
        Assert.AreEqual(VolumeQueryStatus.Contact,result.Status); Assert.IsTrue(result.State.Sleeping);
        Assert.AreEqual(1,result.Sweeps); Assert.AreEqual(input.Position,result.State.Position);
        Assert.AreEqual(default,result.State.Velocity); Assert.AreEqual(default,result.State.AngularVelocity);
    }

    [TestMethod]
    public void FailureBeforeCompleteFirstScanLeavesNoUsableSidecarOrPartialState()
    {
        using var fixture=new Fixture(IncompleteContactTriangles());
        var input=IncompleteContactInput();
        var result=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,new(Radius,0,0),new(1,64));
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,result.Status); Assert.AreEqual(input,result.State); Assert.AreEqual(1,result.Sweeps);
    }

    [TestMethod]
    public void LaterWallStillRequiresSecondQueryAndUnconsumedMotionCannotCommitPartially()
    {
        var wall=Triangle(new(63.7f,60,60),new(63.7f,70,60),new(63.7f,60,70));
        using var fixture=new Fixture([..IncompleteContactTriangles(),wall]);
        var input=IncompleteContactInput(); var trace=new LooseBodyHoldTrace(false);
        var result=LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,new(Radius,0,0),VolumeQueryLimits.Default,trace);
        Assert.AreEqual(2,result.Sweeps);
        Assert.AreEqual(VolumeQueryStatus.Contact,trace.Sweeps[1].Result.Status);
        Assert.IsGreaterThan(0d,trace.Sweeps[1].Result.Fraction);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,result.Status);
        Assert.AreEqual(input,result.State,"A response proposal cannot authorize the nonzero motion remaining after the second wall contact.");
    }

    [TestMethod]
    public void FaceContactCertificateDoesNotExposeStaleIterationProposals()
    {
        using var fixture=new Fixture(Slope());
        var origin=fixture.Generation.Selection.Minimum.Vertex(0,0,0);
        var position=new PlanetVector(origin.X+FaceStart.X,origin.Y+FaceStart.Y,origin.Z+FaceStart.Z);
        var body=new VolumeCapsule(position,position,Radius);
        Span<VolumeContactProposal> storage=stackalloc VolumeContactProposal[8];
        var manifold=new VolumeCollisionContactManifold(storage);
        var trace=new LooseBodyHoldTrace(false);
        var plain=VolumeCollision.Sweep(fixture.Generation,body,FaceMotion.Planet,VolumeQueryLimits.Default);
        var captured=VolumeCollision.Sweep(fixture.Generation,body,FaceMotion.Planet,VolumeQueryLimits.Default,ref manifold,trace:trace);
        Assert.AreEqual(plain,captured); Assert.AreEqual(VolumeQueryStatus.Contact,captured.Status);
        Assert.AreEqual("FaceCertificate",trace.Sweeps[0].ReturnReason);
        Assert.IsFalse(manifold.Available); Assert.AreEqual(0,manifold.Count);
    }

    [TestMethod]
    public void SeededShortTrajectoriesKeepCompleteCoherentAndExhaustiveStepParity()
    {
        const int seeds=16, ticks=64;
        var features=IncompleteContactTriangles();
        var wall=Triangle(new(63.7f,60,60),new(63.7f,70,60),new(63.7f,60,70));
        bool observedInitializedCache=false;
        for(int variant=0;variant<2;variant++)
        {
            using var fixture=variant==0
                ? new Fixture(features)
                : new Fixture([..features,features[1] with {IsTransition=true},wall]);
            var read=ManifoldRead(fixture.Generation);
            for(int seed=0;seed<seeds;seed++)
            {
                uint random=unchecked(0x9e3779b9u*(uint)(seed+1));
                var basis=IncompleteContactInput();
                double dx=(ManifoldNextUnit(ref random)-.5)*.0004;
                double dy=(ManifoldNextUnit(ref random)-.5)*.01;
                double dz=(ManifoldNextUnit(ref random)-.5)*.00004;
                var initial=basis with
                {
                    Position=new(basis.Position.X+dx,basis.Position.Y+dy,basis.Position.Z+dz),
                    Orientation=Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ,(seed-8)*.07f)),
                    Velocity=new(-.4-2*ManifoldNextUnit(ref random),(ManifoldNextUnit(ref random)-.5)*1.5,
                        -.4+.5*ManifoldNextUnit(ref random)),
                    AngularVelocity=new((ManifoldNextUnit(ref random)-.5)*2,(ManifoldNextUnit(ref random)-.5)*2,
                        (ManifoldNextUnit(ref random)-.5)*4),
                    RestTicks=0,
                };
                var settings=new LooseSphereSettings(Radius,(seed%4)/3d,((seed/4)%4)/3d);
                var optimizedState=initial; var oracleState=initial;
                // Persistent, independently owned query metadata; no oracle cache or output feedback.
                var cache=new VolumeCollisionCoherentCache[1]; cache[0].Body=new(1024+seed,1);
                for(int tick=0;tick<ticks;tick++)
                {
                    var optimized=LooseSpherePhysics.Step(read,optimizedState,settings,VolumeQueryLimits.Default,null,
                        coherentCache:cache);
                    var oracle=LooseSpherePhysics.Step(read,oracleState,settings,VolumeQueryLimits.Default,null,
                        exhaustive:true);
                    Assert.AreEqual(oracle,optimized,$"Fixture {variant}, seed {seed}, tick {tick}: full state/status/sweep count");
                    Assert.IsTrue(LooseBodyFailedStepKey.SameState(oracle.State,optimized.State),
                        $"Fixture {variant}, seed {seed}, tick {tick}: exact scalar state bits including signed zero");
                    optimizedState=optimized.State;
                    oracleState=oracle.State;
                    observedInitializedCache|=cache[0].CollisionIdentity==fixture.Generation.CollisionIdentity && cache[0].Count>0;
                }
            }
        }
        Assert.IsTrue(observedInitializedCache,"The fixed trajectory matrix must actually exercise persistent coherent metadata.");
    }

    // Explicit xorshift32 sequence, independent of framework Random implementations.
    private static double ManifoldNextUnit(ref uint state)
    {
        state^=state<<13; state^=state>>17; state^=state<<5;
        return (state&0xffffu)/65535d;
    }
}

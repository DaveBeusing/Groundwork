using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingPolicyCoordinatorTests
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
    private static PlanetVector P(double x, double y, double z) => new(x, y, z);
    private static PlanetWalkState Airborne => new(P(0,0,20),P(1,0,0),default);
    private static VolumeSweepResult Clear => new(VolumeQueryStatus.Clear,1,default,default,0);

    [TestMethod]
    public async Task LegacyAndExplicitNoneKeepResultsAndStaticCallbackOrder()
    {
        using var run=new Run(p=>p.Z-16); await run.Publish(); using var frame=await run.Open();
        var legacy=run.Coordinator.TryPlanMovement(Airborne,1,0,out var oldStatus);
        var explicitNone=run.Coordinator.TryPlanMovement(Airborne,1,0,VolumeWalkingPolicy.None,out var status);
        Assert.IsNotNull(legacy);Assert.IsNotNull(explicitNone);
        Assert.AreEqual(oldStatus,status);Assert.AreEqual(legacy.Result,explicitNone.Result);
        var oldCalls=new List<(VolumeCapsule,VolumeCapsule)>();
        var newCalls=new List<(VolumeCapsule,VolumeCapsule)>();
        legacy=run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
            (a,b)=>{oldCalls.Add((a,b));return Clear;},out oldStatus,new(16_000_000,256));
        explicitNone=run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
            (a,b)=>{newCalls.Add((a,b));return Clear;},VolumeWalkingPolicy.None,out status,new(16_000_000,256));
        Assert.IsNotNull(legacy);Assert.IsNotNull(explicitNone);
        Assert.AreEqual(oldStatus,status);Assert.AreEqual(legacy.Result,explicitNone.Result);
        CollectionAssert.AreEqual(oldCalls,newCalls);Assert.HasCount(6,newCalls);
    }

    [TestMethod]
    public async Task UnknownPolicyIsInvalidBeforeAdmissionOrCallbacks()
    {
        using var run=new Run(p=>p.Z-16);
        foreach(var admitted in new[]{false,true})
        {
            using var frame=admitted?await PublishAndOpen(run):null;
            var root=run.World.Publication.Committed.Read().Root;var calls=0;
            Assert.IsNull(run.Coordinator.TryPlanMovement(Airborne,1,0,(VolumeWalkingPolicy)3,out var status,new(1,1)));
            Assert.AreEqual(VolumeQueryStatus.Invalid,status);
            Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
                (_,_)=>{calls++;return Clear;},(VolumeWalkingPolicy)(-1),out status));
            Assert.AreEqual(VolumeQueryStatus.Invalid,status);Assert.AreEqual(0,calls);
            Assert.AreSame(root,run.World.Publication.Committed.Read().Root);
        }
        static async Task<VolumeFrameRegistration> PublishAndOpen(Run run){await run.Publish();return await run.Open();}
    }

    [TestMethod]
    public async Task ExactSlidePolicyPlansThroughTheCoordinatorAndKeepsStaticRefusal()
    {
        using var run=new Run(p=>p.Z-16);await run.Publish();using var frame=await run.Open();
        var draft=run.Coordinator.TryPlanMovement(Airborne,1,0,VolumeWalkingPolicy.ExactSlide,out var status);
        Assert.IsNotNull(draft);Assert.AreEqual(VolumeQueryStatus.Clear,status);
        Assert.AreEqual(PlanetWalkStatus.Moved,draft.Result.Status);
        var calls=0;
        Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
            (a,b)=>{calls++;return new(VolumeQueryStatus.Contact,.5,new(0,0,2),default,0);},VolumeWalkingPolicy.ExactSlide,out status));
        Assert.AreEqual(VolumeQueryStatus.Invalid,status);Assert.IsGreaterThan(0,calls);
    }

    [TestMethod]
    [DataRow(VolumeWalkingPolicy.CertifiedHorizontalBlock)]
    [DataRow(VolumeWalkingPolicy.ExactSlide)]
    public async Task ExplicitPolicyUsesAdmittedFrameAndPublishesOnlyAtCoreCommit(VolumeWalkingPolicy policy)
    {
        using var run=new Run(p=>p.Z-16);await run.Publish();
        Assert.IsNull(run.Coordinator.TryPlanMovement(Airborne,1,0,policy,out _));
        using var frame=await run.Open();
        var draft=run.Coordinator.TryPlanMovement(Airborne,1,0,policy,out var status,new(16_000_000,256));
        Assert.IsNotNull(draft);Assert.AreEqual(VolumeQueryStatus.Clear,status);
        Assert.IsNull(((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
        var cut=await CoreRuntimeFixture.SealAsync(run.World,run.Tick,BarrierKind.CommitResults);
        var prepared=run.Coordinator.TryPrepareMovement(draft,cut,[]);Assert.IsNotNull(prepared);
        Assert.AreEqual(BarrierStatus.Committed,run.World.Publication.Finalization.TryFinalize(prepared).Status);
        Assert.AreEqual(draft.Result.State,((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
        CoreRuntimeFixture.PublishObserver(run.World,run.World.Publication.Committed.Read().Stamp,(int)run.Tick);
        await run.Begin();
        Assert.IsNull(run.Coordinator.TryPlanMovement(Airborne,1,0,policy,out status));
        Assert.AreEqual(VolumeQueryStatus.Invalid,status);
        var next=run.Coordinator.TryPlanMovement(draft.Result.State,0,0,policy,out _);Assert.IsNotNull(next);
        cut=await CoreRuntimeFixture.SealAsync(run.World,run.Tick,BarrierKind.CommitResults);
        Assert.IsNull(run.Coordinator.TryPrepareMovement(draft,cut,[]));
        Assert.IsNotNull(run.Coordinator.TryPrepareMovement(next,cut,[]));
    }

    [TestMethod]
    [DataRow(VolumeWalkingPolicy.CertifiedHorizontalBlock)]
    [DataRow(VolumeWalkingPolicy.ExactSlide)]
    public async Task StaticRefusalMalformedContactAndFinalClearanceNeverCreateDrafts(VolumeWalkingPolicy policy)
    {
        using var run=new Run(p=>p.Z-16);await run.Publish();using var frame=await run.Open();
        var root=run.World.Publication.Committed.Read().Root;
        foreach(var failure in new[]{new VolumeSweepResult(VolumeQueryStatus.CoverageUnavailable,0,default,default,0),
            new(VolumeQueryStatus.Contact,double.NaN,P(1,0,0),default,0),
            new(VolumeQueryStatus.Contact,.5,default,default,0),
            new(VolumeQueryStatus.Contact,.5,P(2,0,0),default,0)})
        {
            var calls=0;
            Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
                (_,_)=>++calls==3?failure:Clear,policy,out var status));
            Assert.AreEqual(failure.Status==VolumeQueryStatus.Contact?VolumeQueryStatus.Invalid:failure.Status,status);
            Assert.AreEqual(3,calls);Assert.AreSame(root,run.World.Publication.Committed.Read().Root);
        }
        var finalCalls=0;
        Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
            (_,_)=>++finalCalls==6?new(VolumeQueryStatus.Contact,0,P(0,0,1),default,0):Clear,policy,out var finalStatus));
        Assert.AreEqual(VolumeQueryStatus.Contact,finalStatus);Assert.AreEqual(6,finalCalls);
        Assert.AreSame(root,run.World.Publication.Committed.Read().Root);
    }

    [TestMethod]
    [DataRow(VolumeWalkingPolicy.CertifiedHorizontalBlock)]
    [DataRow(VolumeWalkingPolicy.ExactSlide)]
    public async Task SharedAllowanceIsNotRestartedAfterValidation(VolumeWalkingPolicy policy)
    {
        using var run=new Run(p=>p.Z-16);await run.Publish();using var frame=await run.Open();
        using var read=run.Coordinator.TryRead();Assert.IsNotNull(read);
        var validation=read.Sweep(new(P(0,0,20.25),P(0,0,20+PlanetSurfaceWalker.BodyHeight-PlanetSurfaceWalker.BodyRadius),.25),default);
        Assert.AreEqual(VolumeQueryStatus.Clear,validation.Status);Assert.IsGreaterThan(0,validation.TriangleTests);
        var calls=0;var root=run.World.Publication.Committed.Read().Root;
        Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
            (_,_)=>{calls++;return Clear;},policy,out var status,new(validation.TriangleTests,64)));
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,status);Assert.AreEqual(1,calls);
        Assert.AreSame(root,run.World.Publication.Committed.Read().Root);
    }

    [TestMethod]
    [DataRow(VolumeWalkingPolicy.CertifiedHorizontalBlock)]
    [DataRow(VolumeWalkingPolicy.ExactSlide)]
    public async Task StopAndViewChangeRevokeExplicitPolicyPreparedPublication(VolumeWalkingPolicy policy)
    {
        foreach(var stop in new[]{false,true})
        {
            using var run=new Run(p=>p.Z-16);await run.Publish();using var frame=await run.Open();
            var draft=run.Coordinator.TryPlanMovement(Airborne,1,0,policy,out _);Assert.IsNotNull(draft);
            var cut=await CoreRuntimeFixture.SealAsync(run.World,run.Tick,BarrierKind.CommitResults);
            var prepared=run.Coordinator.TryPrepareMovement(draft,cut,[]);Assert.IsNotNull(prepared);
            if(stop)run.Coordinator.Stop();else run.Coordinator.ChangeView(PlanetLocalFrame.Create(default),2);
            Assert.AreEqual(BarrierStatus.Unchanged,run.World.Publication.Finalization.TryFinalize(prepared).Status);
            Assert.IsNull(((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
        }
    }

    [TestMethod]
    [DataRow(VolumeWalkingPolicy.CertifiedHorizontalBlock)]
    [DataRow(VolumeWalkingPolicy.ExactSlide)]
    public async Task InitialOverlapNeverCreatesOrPublishesAMovementDraft(VolumeWalkingPolicy policy)
    {
        using var run=new Run(p=>p.Z-16);await run.Publish();using var frame=await run.Open();
        var root=run.World.Publication.Committed.Read().Root;
        var calls=0;
        Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(Airborne,1,0,
            (_,_)=>{calls++;return new(VolumeQueryStatus.InitialOverlap,0,default,default,0);},policy,out var status));
        Assert.AreEqual(VolumeQueryStatus.InitialOverlap,status);Assert.AreEqual(1,calls);
        Assert.AreSame(root,run.World.Publication.Committed.Read().Root);

        // The lower cap penetrates the floor; movement must not bypass initial validation.
        var overlapping=Airborne with { Position=P(0,0,15.9) };
        calls=0;
        Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(overlapping,1,0,
            (_,_)=>{calls++;return Clear;},policy,out status));
        Assert.AreEqual(VolumeQueryStatus.InitialOverlap,status);Assert.AreEqual(0,calls);
        Assert.AreSame(root,run.World.Publication.Committed.Read().Root);
    }

    private sealed class Source(Func<LatticeCoordinate, long> density) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => WalkingPolicyCoordinatorTests.Descriptor;
        public long SampleDensity(LatticeCoordinate p) => density(p);
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }
    private sealed class Clock : CoreRuntimeFixture.TestClock { }
    private sealed class Run : IDisposable
    {
        public CoreRuntimeFixture Fixture { get; } = new(new Clock());
        public WorldSafetyPorts World { get; }
        public VolumeStreamingCoordinator Coordinator { get; }
        public ulong Tick { get; private set; }
        private readonly Source _source;
        private readonly VolumeStreamingSelection _selection;
        private readonly VolumeResources _unit;
        private ulong _generation;
        private ulong _frame;
        public Run(Func<LatticeCoordinate, long> density)
        {
            World = Fixture.OpenWorld(); _source = new Source(density);
            _selection = VolumeStreamingSelection.Select(_source.Descriptor, default, P(1,0,0));
            _unit = new(VolumeStreamingCoordinator.RequiredCpuBytes(_selection, 10_000_000), 100, 20, 100, 1, 1, 1, 64, 1);
            var baseline = _unit.Retained + _unit.Retained; baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 16 };
            var limits = new VolumeStreamingLimits(baseline + _unit + _unit + _unit + _unit, baseline, _unit, _unit, _unit, _unit, 16, 16, 1024);
            Coordinator = new(World, _source.Descriptor, limits);
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
        }
        public async Task Publish(Source? source = null, ulong sourceRevision = 0, ulong targetRevision = 1)
        {
            if (Tick != 0 && World.Publication.Committed.Read().Stamp.Kind == BarrierKind.BeginTick)
            {
                var completed = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, Tick, BarrierKind.CommitResults);
                CoreRuntimeFixture.PublishObserver(World, completed, (int)Tick);
            }
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, _selection, sourceRevision, targetRevision, 10_000_000, _unit, source ?? _source, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute()); _generation = work.Generation;
                await Begin();
                var candidates = await CoreRuntimeFixture.SealAsync(World, Tick, BarrierKind.CommitResults);
                var prepared = Coordinator.TryPreparePublication(work.Generation, candidates, []); Assert.IsNotNull(prepared);
                var outcome = World.Publication.Finalization.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
                CoreRuntimeFixture.PublishObserver(World, outcome.Stamp!.Value, (int)Tick);
            }
        }
        public async Task Begin() => await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
        public async Task<VolumeFrameRegistration> Open()
        {
            var frame = Coordinator.TryRegisterFrame(_generation, Coordinator.View, ++_frame); Assert.IsNotNull(frame);
            Assert.IsTrue(Coordinator.AcknowledgeFrame(frame)); await Begin();
            Assert.IsTrue(Coordinator.BeginTick(World.Publication.Committed.Read().Stamp)); return frame;
        }
        public void Dispose() { Coordinator.Stop(); Fixture.Dispose(); }
    }
}

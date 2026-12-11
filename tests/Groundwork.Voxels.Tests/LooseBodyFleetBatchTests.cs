using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    // These are adapter/kernel tests, not proof of Jobs/Core dispatch or performance.
    [TestMethod]
    public async Task BatchedAdapterMatchesSerialForGeneralSlotsAcrossContactAndSleepTransitions()
    {
        using var run=new Run(); using var oracleRun=new Run();
        await run.Publish(); await oracleRun.Publish();
        using var frame=await run.Open(); using var oracleFrame=await oracleRun.Open();
        var fleet=new LooseBodyFleet(); var oracle=new LooseBodyFleet();
        var records=Enumerable.Range(0,128).Select(i=>new LooseBodySnapshot(new(i*7+1,3),
            Body(false,(i%8)*.1,16.3+(i%3)*.1),Settings,1,false,VolumeQueryStatus.Clear)).ToArray();
        Assert.IsTrue(fleet.TryQueueRestore(records)); Assert.IsTrue(oracle.TryQueueRestore(records));
        var adapter=fleet.CreateBatchAdapter(run.Coordinator); var dispatch=new AdapterDispatcher(adapter);
        var a=new LooseBodySnapshot[128]; var b=new LooseBodySnapshot[128];
        for(int tick=0;tick<64;tick++)
        {
            if(tick>0) { await run.Begin(); await oracleRun.Begin(); }
            var proposal=PlanAdapter(run,fleet,adapter,dispatch,out bool prepared);
            Assert.IsTrue(prepared); await run.Commit(fleet,proposal); await oracleRun.Commit(oracle,oracleRun.Plan(oracle));
            Assert.IsTrue(fleet.CopySnapshot(fleet.Publication,a,out _)); Assert.IsTrue(oracle.CopySnapshot(oracle.Publication,b,out _));
            CollectionAssert.AreEqual(b,a); Assert.AreEqual(oracle.Statistics,fleet.Statistics);
        }
        Assert.AreEqual(64,dispatch.Executions);
    }

    [TestMethod]
    public async Task CancelledOrForeignReadDiscardsEveryProvisionalBodyAndCache()
    {
        using var run=new Run(); await run.Publish(); using var frame=await run.Open();
        var fleet=new LooseBodyFleet();
        for(int i=0;i<70;i++) Assert.IsTrue(fleet.TryQueueAdd(Body(false,0,20),Settings,out _));
        await run.Commit(fleet,run.Plan(fleet)); await run.Begin();
        var before=new LooseBodySnapshot[70]; var after=new LooseBodySnapshot[70];
        Assert.IsTrue(fleet.CopySnapshot(fleet.Publication,before,out _));
        var committed=Caches(fleet,"_collisionCaches").ToArray();
        var adapter=fleet.CreateBatchAdapter(run.Coordinator);
        foreach(int failure in new[]{1,2})
        {
            var dispatch=new AdapterDispatcher(adapter) { Failure=failure,Generation=(ulong)failure*10 };
            var proposal=PlanAdapter(run,fleet,adapter,dispatch,out bool prepared);
            Assert.IsFalse(prepared); Assert.IsFalse(proposal.IsValid);
            Assert.IsTrue(fleet.CopySnapshot(fleet.Publication,after,out _)); CollectionAssert.AreEqual(before,after);
            Assert.IsTrue(System.Runtime.InteropServices.MemoryMarshal.AsBytes(committed.AsSpan()).SequenceEqual(
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(Caches(fleet,"_collisionCaches").AsSpan())));
        }
    }

    [TestMethod]
    public async Task BatchMemoHitLeavesCacheUntouchedAndCanceledProposalCannotPromoteIt()
    {
        using var run=new Run(); await run.Publish(); using var frame=await run.Open();
        var fleet=new LooseBodyFleet(); Assert.IsTrue(fleet.TryQueueAdd(Body(false,100000),Settings,out _));
        await run.Commit(fleet,run.Plan(fleet)); await run.Begin();
        var committed=Caches(fleet,"_collisionCaches").ToArray();
        var adapter=fleet.CreateBatchAdapter(run.Coordinator); var dispatch=new AdapterDispatcher(adapter);
        var proposal=PlanAdapter(run,fleet,adapter,dispatch,out bool prepared);
        Assert.IsTrue(prepared);
        var touched=(bool[])typeof(LooseBodyFleet).GetField("_proposalCollisionCacheTouched",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(fleet)!;
        Assert.IsFalse(touched.Any(static value=>value),"An exact failed memo hit must not stage cache metadata");
        Assert.IsTrue(fleet.Cancel(proposal));
        Assert.IsTrue(System.Runtime.InteropServices.MemoryMarshal.AsBytes(committed.AsSpan()).SequenceEqual(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(Caches(fleet,"_collisionCaches").AsSpan())));
        var next=PlanAdapter(run,fleet,adapter,dispatch,out prepared);
        Assert.IsTrue(prepared); await run.Commit(fleet,next);
        Assert.AreEqual(1,fleet.Statistics.CachedHolds); Assert.AreEqual(0,fleet.Statistics.ExecutedSweeps);
    }
    [TestMethod]
    public async Task HoldDiagnosticsRefuseBeforeDispatchAndFrozenLayoutsMatch()
    {
        using var run=new Run(); await run.Publish(); using var frame=await run.Open();
        var fleet=new LooseBodyFleet(); Assert.IsTrue(fleet.TryQueueAdd(Body(),Settings,out _));
        var adapter=fleet.CreateBatchAdapter(run.Coordinator); var dispatch=new AdapterDispatcher(adapter);
        fleet.HoldTrace=new(false);
        _=PlanAdapter(run,fleet,adapter,dispatch,out bool prepared);
        Assert.IsFalse(prepared); Assert.AreEqual(0,dispatch.Executions);
        Assert.AreEqual(152,System.Runtime.CompilerServices.Unsafe.SizeOf<LooseBodyFleet.BatchBodyInput>());
        Assert.AreEqual(136,System.Runtime.CompilerServices.Unsafe.SizeOf<LooseBodyFleet.BatchBodyOutput>());
    }

    private static LooseBodyFleetProposal PlanAdapter(Run run,LooseBodyFleet fleet,LooseBodyFleet.BatchAdapter adapter,
        AdapterDispatcher dispatcher,out bool prepared)
    {
        var state=(Fleet:fleet,Adapter:adapter,Dispatcher:dispatcher,Proposal:default(LooseBodyFleetProposal),Prepared:false);
        var result=run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp,ref state,
            static(scoped VolumePhysicsRead read,ref (LooseBodyFleet Fleet,LooseBodyFleet.BatchAdapter Adapter,
                AdapterDispatcher Dispatcher,LooseBodyFleetProposal Proposal,bool Prepared) local)=>
            { local.Prepared=local.Fleet.PrepareBatch(read,local.Adapter,local.Dispatcher,out local.Proposal); });
        Assert.AreEqual(VolumePhysicsReadStatus.Completed,result);
        Assert.IsTrue(adapter.ReleaseAfterOuterRead());
        prepared=state.Prepared; return state.Proposal;
    }
    private sealed class AdapterDispatcher(LooseBodyFleet.BatchAdapter adapter) : ILooseBodyBatchDispatcher
    {
        private static readonly Func<bool> AlwaysCancelled=static()=>true,NeverCancelled=static()=>false;
        internal int Failure,Executions;
        internal ulong Generation;
        public bool Execute(BarrierStamp stamp,Guid collisionIdentity,int count)
        {
            Executions++; Generation++;
            var first=adapter.ExecuteLane(Generation,stamp,collisionIdentity,0,0,Math.Min(64,count),static()=>false);
            var second=adapter.ExecuteLane(Generation,stamp,Failure==2?Guid.NewGuid():collisionIdentity,1,64,
                Math.Max(0,count-64),Failure==1?AlwaysCancelled:NeverCancelled);
            return first==LooseBodyBatchLaneOutcome.Succeeded && second==LooseBodyBatchLaneOutcome.Succeeded;
        }
    }
}
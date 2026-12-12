using Groundwork.Core;
namespace Groundwork.Voxels.Tests;

public sealed partial class LooseBodyFleetTests
{
    [TestMethod]
    public async Task CoherentMetadataPromotesOnlyWithActualCoreAdoptionAndCannotCrossSlotReuse()
    {
        using var run=new Run(); await run.Publish(); using var frame=await run.Open();
        var fleet=new LooseBodyFleet(); Assert.IsTrue(fleet.TryQueueAdd(Body(),Settings,out var id));
        var committed=Caches(fleet,"_collisionCaches"); var proposed=Caches(fleet,"_proposalCollisionCaches");
        var first=run.Plan(fleet);
        Assert.AreNotEqual(Guid.Empty,proposed[id.Slot].CollisionIdentity);
        Assert.AreEqual(Guid.Empty,committed[id.Slot].CollisionIdentity);
        Assert.IsTrue(fleet.Cancel(first));
        Assert.AreEqual(Guid.Empty,committed[id.Slot].CollisionIdentity);
        var rejected=run.Plan(fleet);
        Assert.IsFalse(fleet.TryAdopt(rejected,run.Coordinator,new(BarrierStatus.Committed,rejected.Stamp)));
        Assert.AreEqual(Guid.Empty,committed[id.Slot].CollisionIdentity);
        Assert.IsTrue(fleet.Cancel(rejected));
        await run.Commit(fleet,run.Plan(fleet));
        await run.Begin();
        var warm=run.Plan(fleet); Assert.IsTrue(fleet.Cancel(warm));
        _=GC.GetAllocatedBytesForCurrentThread(); long before=GC.GetAllocatedBytesForCurrentThread();
        var warmAgain=run.Plan(fleet);
        long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.AreEqual(0L,allocated); await run.Commit(fleet,warmAgain);
        Assert.AreEqual(id,committed[id.Slot].Body);
        Assert.AreNotEqual(Guid.Empty,committed[id.Slot].CollisionIdentity);
        Assert.IsTrue(fleet.TryQueueRemove(id)); await run.Begin(); await run.Commit(fleet,run.Plan(fleet));
        // The removed slot is no longer queried. Poisoned provisional metadata from a
        // cancelled proposal must neither replace its retained committed cache nor leak
        // into a later slot-generation reuse.
        var retainedIdentity=committed[id.Slot].CollisionIdentity;
        proposed[id.Slot].CollisionIdentity=Guid.NewGuid();
        await run.Begin(); var empty=run.Plan(fleet); Assert.IsTrue(fleet.Cancel(empty));
        proposed[id.Slot].CollisionIdentity=Guid.NewGuid();
        var emptyAgain=run.Plan(fleet);
        Assert.IsFalse(fleet.TryAdopt(emptyAgain,run.Coordinator,new(BarrierStatus.Committed,emptyAgain.Stamp)));
        Assert.IsTrue(fleet.Cancel(emptyAgain));
        await run.Commit(fleet,run.Plan(fleet));
        Assert.AreEqual(retainedIdentity,committed[id.Slot].CollisionIdentity);
        Assert.AreEqual(id,committed[id.Slot].Body);
        Assert.IsTrue(fleet.TryQueueAdd(Body(),Settings,out var replacement));
        Assert.AreEqual(id.Slot,replacement.Slot); Assert.AreNotEqual(id.Generation,replacement.Generation);
        await run.Begin(); var next=run.Plan(fleet);
        Assert.AreEqual(replacement,proposed[replacement.Slot].Body);
        Assert.AreEqual(id,committed[id.Slot].Body);
        await run.Commit(fleet,next); Assert.AreEqual(replacement,committed[replacement.Slot].Body);
    }

    [TestMethod]
    public async Task CoherentAndUncachedFleetHaveIdenticalAdoptedStatesAcrossSecondSweepsAndTerrainReplacement()
    {
        using var run=new Run(); using var oracleRun=new Run(); await run.Publish(); await oracleRun.Publish();
        var cached=new LooseBodyFleet(true,true); var oracle=new LooseBodyFleet(true,false);
        foreach(var body in new[]{Body(false,0,16.3),Body(false,1,18),Body(false,2,20)})
        { Assert.IsTrue(cached.TryQueueAdd(body,Settings,out _)); Assert.IsTrue(oracle.TryQueueAdd(body,Settings,out _)); }
        var a=new LooseBodySnapshot[3]; var b=new LooseBodySnapshot[3];
        int ticksWithSecondSweep=0;
        for(int epoch=0;epoch<3;epoch++)
        {
            using(await run.Open()) using(await oracleRun.Open())
            for(int tick=0;tick<32;tick++)
            {
                if(tick>0){ await run.Begin(); await oracleRun.Begin(); }
                await run.Commit(cached,run.Plan(cached)); await oracleRun.Commit(oracle,oracleRun.Plan(oracle));
                Assert.IsTrue(cached.CopySnapshot(cached.Publication,a,out _));
                Assert.IsTrue(oracle.CopySnapshot(oracle.Publication,b,out _));
                CollectionAssert.AreEqual(b,a); Assert.AreEqual(oracle.Statistics,cached.Statistics);
                // Only three bodies can step. More than three executed sweeps proves
                // at least one actual Step used its second sweep (not merely eligibility).
                if(epoch<2 && cached.Statistics.ExecutedSweeps>3) ticksWithSecondSweep++;
            }
            if(epoch==0){ await run.ReplaceTerrain(0,1); await oracleRun.ReplaceTerrain(0,1); }
            if(epoch==1){ await run.ReplaceTerrain(1,2); await oracleRun.ReplaceTerrain(1,2); }
        }
        Assert.IsGreaterThan(0,ticksWithSecondSweep,"The trajectory must actually exercise second-sweep cache reuse.");
        Assert.IsLessThanOrEqualTo(8L*1024*1024,LooseBodyFleet.FixedStorageBytes);
    }

    private static VolumeCollisionCoherentCache[] Caches(LooseBodyFleet fleet,string name) =>
        (VolumeCollisionCoherentCache[])typeof(LooseBodyFleet).GetField(name,
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(fleet)!;
}

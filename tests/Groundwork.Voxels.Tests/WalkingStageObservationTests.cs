namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingStageObservationTests
{
    [TestMethod]
    public void SixActualStagesPreserveOldAndEmptySpanStatesAndAccountTerrainDebits()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingStageObservation> stages=stackalloc WalkingStageObservation[6];
        foreach(var input in new[]{(0d,0d),(1d,0d),(-1d,0d),(0d,1d)})
        {
            var old=VolumeWalker.Step(fixture.Generation,state,input.Item1,input.Item2,VolumeQueryLimits.Default,out var oldStatus);
            var empty=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,input.Item1,input.Item2,VolumeQueryLimits.Default,out var emptyStatus,default);
            var observed=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,input.Item1,input.Item2,VolumeQueryLimits.Default,out var status,stages);
            Assert.AreEqual(oldStatus,status);Assert.AreEqual(oldStatus,emptyStatus);
            Assert.AreEqual(old,observed);Assert.AreEqual(old,empty);
            var remaining=VolumeQueryLimits.Default.TriangleTests;
            for(var i=0;i<6;i++)
            {
                var stage=stages[i];Assert.AreEqual((WalkingStageRole)i,stage.Role);
                Assert.IsTrue(stage.Reached&&stage.InputsAvailable&&stage.TerrainQueryInvoked&&stage.DebitApplied);
                Assert.AreEqual(remaining,stage.RemainingBefore);
                Assert.AreEqual(remaining,stage.Limits.TriangleTests);
                remaining-=stage.Terrain.TriangleTests;Assert.AreEqual(remaining,stage.RemainingAfter);
                Assert.AreEqual(stage.Terrain,stage.Combined);Assert.IsFalse(stage.StaticInvoked);
                var replay=VolumeCollision.Sweep(fixture.Generation,stage.Body,stage.Displacement,stage.Limits,stage.ExplicitEndpoints?stage.EndA:null,stage.ExplicitEndpoints?stage.EndB:null);
                Assert.AreEqual(WalkingStageResult.From(replay),stage.Terrain);
            }
        }
    }

    [TestMethod]
    public void ValidationStaticFailureRetainsActualTerrainWithoutDebitingOrInventingLaterStages()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingStageObservation> stages=stackalloc WalkingStageObservation[6];
        _=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,1,0,VolumeQueryLimits.Default,out var status,stages,
            sweepStatic:static (a,b)=>new(VolumeQueryStatus.Contact,.5,new(0,0,1),default,123));
        Assert.AreEqual(VolumeQueryStatus.Contact,status);
        var first=stages[0];Assert.AreEqual(VolumeQueryStatus.Clear,first.Terrain.Status);
        Assert.AreEqual(VolumeQueryStatus.Contact,first.Combined.Status);Assert.IsTrue(first.StaticInvoked);
        Assert.AreEqual(first.Terrain.TriangleTests,first.Combined.TriangleTests);
        Assert.IsFalse(first.DebitApplied);Assert.AreEqual(first.RemainingBefore,first.RemainingAfter);
        for(var i=1;i<6;i++)
        {
            Assert.IsFalse(stages[i].Reached);Assert.AreEqual((WalkingStageRole)i,stages[i].Role);
            Assert.IsFalse(stages[i].Terrain.Status.HasValue);Assert.IsFalse(stages[i].Combined.Status.HasValue);
        }
        _=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,double.NaN,0,VolumeQueryLimits.Default,out status,stages);
        Assert.AreEqual(VolumeQueryStatus.Invalid,status);
        foreach(var slot in stages)Assert.IsFalse(slot.Reached);
    }

    [TestMethod]
    public void ExhaustedNextStageHasNoFabricatedBodyAndObservedPathHasZeroWarmAllocation()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingStageObservation> stages=stackalloc WalkingStageObservation[6];
        _=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,0,0,new(2,64),out var status,stages);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,status);
        Assert.IsTrue(stages[1].Reached);Assert.IsFalse(stages[1].InputsAvailable);
        Assert.IsFalse(stages[1].TerrainQueryInvoked);Assert.IsFalse(stages[1].DebitApplied);
        Assert.AreEqual(0,stages[1].RemainingBefore);
        for(var i=0;i<32;i++)_ = VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,0,0,VolumeQueryLimits.Default,out _,stages);
        var before=GC.GetAllocatedBytesForCurrentThread();var sum=0;
        for(var i=0;i<64;i++)sum+=(int)VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,0,0,VolumeQueryLimits.Default,out _,stages).Status;
        var bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.AreEqual(0L,bytes);GC.KeepAlive(sum);
    }
}

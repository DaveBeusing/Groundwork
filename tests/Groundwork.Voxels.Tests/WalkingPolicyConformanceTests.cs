namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingPolicyConformanceTests
{
    [TestMethod]
    public void IndependentSchedulerMatchesProvenRefusalBudgetAndEveryReachedNoAttemptGate()
    {
        using var success=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge());
        using var refusal=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge(),WalkingNoPolicyIterationTests.Wall());
        var start=new CollisionVector(31.6,31.6,32.2);var axis=new CollisionVector(.65,.65,4.8);
        var body=success.Body(start,start+axis);var motion=new PlanetVector(.25,-.25,0);
        Span<WalkingPolicyObservation> observed=stackalloc WalkingPolicyObservation[1];
        foreach(var request in new[]
        {
            (success.Generation,new VolumeQueryLimits(2000000,64)),
            (refusal.Generation,new VolumeQueryLimits(1000,64)),
            (success.Generation,new VolumeQueryLimits(3,64)),
            (success.Generation,new VolumeQueryLimits(1,64)),
            (success.Generation,new VolumeQueryLimits(2,64)),
            (success.Generation,new VolumeQueryLimits(1000,1))
        })
        {
            var expected=WalkingWholeMotionPolicyReference.Evaluate(request.Item1,body,motion,request.Item2);
            var actual=VolumeCollision.SweepWalkingHorizontal(request.Item1,body,motion,request.Item2,observed);
            WalkingWholeMotionPolicyReference.Compare(expected,actual,observed[0]);
        }
        var proven=WalkingWholeMotionPolicyReference.Evaluate(success.Generation,body,motion,VolumeQueryLimits.Default);
        Assert.IsTrue(proven.Policy.Applied);Assert.AreEqual(WalkingScanOutcome.Terminal,proven.Endpoint.Outcome);
        var refused=WalkingWholeMotionPolicyReference.Evaluate(refusal.Generation,body,motion,new(1000,64));
        Assert.AreEqual(WalkingCertificateStatus.Refused,refused.Policy.Certificate!.Value.Status);
        Assert.IsGreaterThan(0,refused.Policy.ProofCharged);Assert.IsNotNull(refused.Proof);
        var budget=WalkingWholeMotionPolicyReference.Evaluate(success.Generation,body,motion,new(3,64));
        Assert.AreEqual(WalkingCertificateStatus.BudgetExhausted,budget.Policy.Certificate!.Value.Status);
        foreach(var delta in new[]{default(PlanetVector),new PlanetVector(double.NaN,0,0)})
        {
            var expected=WalkingWholeMotionPolicyReference.Evaluate(success.Generation,body,delta,VolumeQueryLimits.Default);
            var actual=VolumeCollision.SweepWalkingHorizontal(success.Generation,body,delta,VolumeQueryLimits.Default,observed);
            WalkingWholeMotionPolicyReference.Compare(expected,actual,observed[0]);Assert.IsFalse(expected.Policy.Attempted);
        }
        var point=success.Body(start,start);
        var endA=success.Position(start+new CollisionVector(.5,-.5,0));
        var endB=success.Position(start+new CollisionVector(.5,-.5,1.2));
        var pointExpected=WalkingWholeMotionPolicyReference.Evaluate(success.Generation,point,motion,new(1000,64),endA,endB);
        var pointActual=VolumeCollision.SweepWalkingHorizontal(success.Generation,point,motion,new(1000,64),observed,endA,endB);
        WalkingWholeMotionPolicyReference.Compare(pointExpected,pointActual,observed[0]);
        Assert.AreEqual(WalkingPolicySkip.InitialPointAxis,observed[0].SkipReason);
    }

    [TestMethod]
    public void StageCompositionChecksExactPhysicalStateAndAllActualQueryDebits()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingStageObservation> stages=stackalloc WalkingStageObservation[6];
        Span<WalkingPolicyObservation> policy=stackalloc WalkingPolicyObservation[1];
        foreach(var input in new[]{(0d,0d),(1d,0d),(-1d,0d),(0d,1d)})
        {
            var result=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,input.Item1,input.Item2,
                VolumeQueryLimits.Default,out var status,stages,policy);
            WalkingStepConformance.Verify(fixture.Generation,state,input.Item1,input.Item2,VolumeQueryLimits.Default,
                stages,policy[0],result,status);
            Assert.AreEqual(VolumeQueryStatus.Clear,status);
        }
    }

    [TestMethod]
    public void EarlyAndLaterStageFailuresPreserveOriginalStateAndCannotInventLaterQueries()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        Span<WalkingStageObservation> stages=stackalloc WalkingStageObservation[6];
        Span<WalkingPolicyObservation> policy=stackalloc WalkingPolicyObservation[1];
        foreach(var limit in new[]{1,2,6})
        {
            var limits=new VolumeQueryLimits(limit,64);
            var result=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,0,0,limits,
                out var status,stages,policy);
            WalkingStepConformance.Verify(fixture.Generation,state,0,0,limits,stages,policy[0],result,status);
            Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,status);Assert.AreEqual(state,result.State);
            if(limit==6){Assert.IsTrue(stages[2].Reached);Assert.IsTrue(stages[3].Reached);Assert.IsFalse(stages[4].Reached);}
        }
        var invalid=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,double.NaN,0,
            VolumeQueryLimits.Default,out var invalidStatus,stages,policy);
        WalkingStepConformance.Verify(fixture.Generation,state,double.NaN,0,VolumeQueryLimits.Default,
            stages,policy[0],invalid,invalidStatus);
    }

    [TestMethod]
    public void ConformanceRejectsChangedBodiesChargesAndFinalState()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        var stages=new WalkingStageObservation[6];var policy=new WalkingPolicyObservation[1];
        var result=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,0,0,VolumeQueryLimits.Default,
            out var status,stages,policy);
        var changed=(WalkingStageObservation[])stages.Clone();
        changed[2]=changed[2] with { Body=changed[2].Body with { Radius=.2 } };
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingStepConformance.Verify(fixture.Generation,state,0,0,
            VolumeQueryLimits.Default,changed,policy[0],result,status));
        changed=(WalkingStageObservation[])stages.Clone();changed[4]=changed[4] with { RemainingAfter=0 };
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingStepConformance.Verify(fixture.Generation,state,0,0,
            VolumeQueryLimits.Default,changed,policy[0],result,status));
        var moved=result with { State=result.State with { Position=new(1,0,16) } };
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingStepConformance.Verify(fixture.Generation,state,0,0,
            VolumeQueryLimits.Default,stages,policy[0],moved,status));
        var negativeZero=BitConverter.Int64BitsToDouble(long.MinValue);
        var signedPolicy=policy[0] with { OriginalFraction=negativeZero };
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingWholeMotionPolicyReference.ComparePolicy(policy[0],signedPolicy));
        var zeroResult=new VolumeSweepResult(VolumeQueryStatus.Clear,0,default,fixture.Generation.Info,0);
        var signedResult=zeroResult with { Fraction=negativeZero };
        Assert.ThrowsExactly<AssertFailedException>(()=>WalkingWholeMotionPolicyReference.CompareResult(zeroResult,signedResult));

        var guardedStages=new WalkingStageObservation[6];var guardedPolicy=new WalkingPolicyObservation[1];
        var guardedLimits=new VolumeQueryLimits(2,64);
        var guardedResult=VolumeWalker.StepWithWholeMotionPolicyObserved(fixture.Generation,state,0,0,guardedLimits,
            out var guardedStatus,guardedStages,guardedPolicy);
        Assert.IsTrue(guardedStages[1].Reached);Assert.IsFalse(guardedStages[1].TerrainQueryInvoked);
        foreach(var changedGuard in new[]
        {
            guardedStages[1].Terrain with { Fraction=negativeZero },
            guardedStages[1].Terrain with { Normal=new(1,0,0) },
            guardedStages[1].Terrain with { IsTransition=true }
        })
        {
            var tampered=(WalkingStageObservation[])guardedStages.Clone();
            tampered[1]=tampered[1] with { Terrain=changedGuard,Combined=changedGuard };
            Assert.ThrowsExactly<AssertFailedException>(()=>WalkingStepConformance.Verify(fixture.Generation,state,0,0,
                guardedLimits,tampered,guardedPolicy[0],guardedResult,guardedStatus));
        }

    }
}

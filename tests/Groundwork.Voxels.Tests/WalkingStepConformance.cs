using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

// Fixed six-role composition checks for static-null H1/H2 tests/replays. This does not
// implement collision traversal or a second movement engine; real query records are
// checked against independent pose equations and trusted ordinary scan primitives.
internal static class WalkingStepConformance
{
    internal static void Verify(VolumeGeneration generation,PlanetWalkState initial,double forward,double right,
        VolumeQueryLimits limits,ReadOnlySpan<WalkingStageObservation> stages,WalkingPolicyObservation policy,
        PlanetWalkResult actual,VolumeQueryStatus status)
        =>VerifyCore(generation,initial,forward,right,limits,stages,policy,actual,status,null);

    internal static void VerifyHorizontalBlock(VolumeGeneration generation,PlanetWalkState initial,double forward,double right,
        VolumeQueryLimits limits,ReadOnlySpan<WalkingStageObservation> stages,WalkingPolicyObservation policy,
        WalkingHorizontalBlockDecision block,PlanetWalkResult actual,VolumeQueryStatus status)
    {
        var expectedBlock=default(WalkingHorizontalBlockDecision);
        HorizontalResult Model(VolumeGeneration g,VolumeCapsule body,PlanetVector delta,VolumeQueryLimits queryLimits,
            PlanetVector endA,PlanetVector endB)
        {
            var evaluation=WalkingHorizontalBlockPolicyReference.Evaluate(g,body,delta,queryLimits,endA,endB);
            expectedBlock=evaluation.Block;
            return new(evaluation.Result,evaluation.Policy,evaluation.Block.Blocked);
        }
        VerifyCore(generation,initial,forward,right,limits,stages,policy,actual,status,Model);
        WalkingHorizontalBlockPolicyReference.CompareBlock(expectedBlock,block);
    }

    private readonly record struct HorizontalResult(VolumeSweepResult Result,WalkingPolicyObservation Policy,bool Blocked);
    private delegate HorizontalResult HorizontalModel(VolumeGeneration generation,VolumeCapsule body,
        PlanetVector delta,VolumeQueryLimits limits,PlanetVector endA,PlanetVector endB);

    private static void VerifyCore(VolumeGeneration generation,PlanetWalkState initial,double forward,double right,
        VolumeQueryLimits limits,ReadOnlySpan<WalkingStageObservation> stages,WalkingPolicyObservation policy,
        PlanetWalkResult actual,VolumeQueryStatus status,HorizontalModel? model)
    {
        Assert.AreEqual(6,stages.Length);
        var held=new PlanetWalkResult(initial,PlanetWalkStatus.Held,false);
        var expectedPolicy=new WalkingPolicyObservation(true,false,false,WalkingPolicySkip.NotReached,0,0,0,0,0,0,0,0,0,null);
        var remaining=limits.TriangleTests;var cursor=0;
        if(!LimitsValid(limits)||!Valid(initial)||!double.IsFinite(forward)||!double.IsFinite(right)||Math.Abs(forward)>1||Math.Abs(right)>1)
        {
            Empty(stages,0);Assert.AreEqual(VolumeQueryStatus.Invalid,status);ResultBits(held,actual);
            WalkingWholeMotionPolicyReference.ComparePolicy(expectedPolicy,policy);return;
        }
        var up=Up(initial.Position);var heading=new ReferenceVector(initial.Heading);
        heading-=up*ReferenceVector.Dot(heading,up);
        if(heading.Length<1e-9)
        {
            Empty(stages,0);Assert.AreEqual(VolumeQueryStatus.Invalid,status);ResultBits(held,actual);
            WalkingWholeMotionPolicyReference.ComparePolicy(expectedPolicy,policy);return;
        }
        heading/=heading.Length;
        var valid=Check(generation,stages[cursor++],WalkingStageRole.Validation,initial,default,
            limits,remaining,false,out var validationPolicy,out _);
        Assert.IsNull(validationPolicy);
        if(valid.Status!=VolumeQueryStatus.Clear)
        {Failure(stages,cursor,held,actual,status,valid.Status,expectedPolicy,policy);return;}
        remaining-=valid.TriangleTests;
        var support=Check(generation,stages[cursor++],WalkingStageRole.InitialSupport,initial,(up*-.02).Planet,
            limits,remaining,false,out _,out _);
        remaining-=support.TriangleTests;
        if(!Continues(support.Status))
        {Failure(stages,cursor,held,actual,status,support.Status,expectedPolicy,policy);return;}
        var grounded=support.Status==VolumeQueryStatus.Contact&&ReferenceVector.Dot(new(support.Normal),up)>=.7071067811865476;
        var input=Math.Sqrt(forward*forward+right*right);
        var tangent=(heading*forward+ReferenceVector.Cross(heading,up)*right)*(4/Math.Max(1,input));
        if(grounded)
        {var normal=new ReferenceVector(support.Normal);tangent-=normal*ReferenceVector.Dot(tangent,normal);}
        var travel=tangent*(1d/60);
        if(grounded)
        {
            var normal=new ReferenceVector(support.Normal);var destinationUp=Up((new ReferenceVector(initial.Position)+travel).Planet);
            var capShift=ReferenceVector.Dot((destinationUp-up)*.25,normal);
            travel+=up*Math.Max(0,-capShift/ReferenceVector.Dot(up,normal));
        }
        var horizontal=Check(generation,stages[cursor++],WalkingStageRole.Horizontal,initial,travel.Planet,
            limits,remaining,true,out var horizontalPolicy,out var horizontalBlocked,model);
        expectedPolicy=horizontalPolicy??expectedPolicy;remaining-=horizontal.TriangleTests;
        if(!horizontalBlocked&&!Continues(horizontal.Status))
        {Failure(stages,cursor,held,actual,status,horizontal.Status,expectedPolicy,policy);return;}
        if(horizontalBlocked||horizontal.Status==VolumeQueryStatus.Contact){travel=default;tangent=default;}
        var next=initial with { Position=(new ReferenceVector(initial.Position)+travel).Planet };
        support=Check(generation,stages[cursor++],WalkingStageRole.DestinationSupport,next,(up*-.02).Planet,
            limits,remaining,false,out _,out _);
        remaining-=support.TriangleTests;
        if(!Continues(support.Status))
        {Failure(stages,cursor,held,actual,status,support.Status,expectedPolicy,policy);return;}
        grounded=support.Status==VolumeQueryStatus.Contact&&ReferenceVector.Dot(new(support.Normal),up)>=.7071067811865476;
        var radial=ReferenceVector.Dot(new(initial.Velocity),up);
        var vertical=grounded&&radial<=0?0:radial-9.81*(1d/60);
        var fall=Check(generation,stages[cursor++],WalkingStageRole.Fall,next,(up*(vertical*(1d/60))).Planet,
            limits,remaining,false,out _,out _);
        remaining-=fall.TriangleTests;
        if(!Continues(fall.Status))
        {Failure(stages,cursor,held,actual,status,fall.Status,expectedPolicy,policy);return;}
        var fraction=fall.Status==VolumeQueryStatus.Contact?fall.Fraction:1;
        next=next with { Position=(new ReferenceVector(next.Position)+up*(vertical*(1d/60)*fraction)).Planet };
        if(fall.Status==VolumeQueryStatus.Contact)
        {grounded=vertical<0&&ReferenceVector.Dot(new(fall.Normal),up)>=.7071067811865476;vertical=0;}
        var clearance=Check(generation,stages[cursor++],WalkingStageRole.Clearance,next,default,
            limits,remaining,false,out _,out _);
        if(clearance.Status!=VolumeQueryStatus.Clear)
        {Failure(stages,cursor,held,actual,status,clearance.Status,expectedPolicy,policy);return;}
        var nextUp=Up(next.Position);heading-=nextUp*ReferenceVector.Dot(heading,nextUp);
        if(heading.Length<1e-9)
        {Failure(stages,cursor,held,actual,status,VolumeQueryStatus.Invalid,expectedPolicy,policy);return;}
        next=next with { Heading=(heading/heading.Length).Planet,Velocity=(tangent+up*vertical).Planet };
        var expected=new PlanetWalkResult(next,next.Position==initial.Position?PlanetWalkStatus.Held:PlanetWalkStatus.Moved,grounded);
        Assert.AreEqual(VolumeQueryStatus.Clear,status);ResultBits(expected,actual);WalkingWholeMotionPolicyReference.ComparePolicy(expectedPolicy,policy);
    }

    private static WalkingStageResult Check(VolumeGeneration generation,WalkingStageObservation stage,WalkingStageRole role,
        PlanetWalkState pose,PlanetVector delta,VolumeQueryLimits original,int before,bool policy,
        out WalkingPolicyObservation? decision,out bool blocked,HorizontalModel? model=null)
    {
        decision=null;blocked=false;Assert.AreEqual(role,stage.Role);Assert.IsTrue(stage.Reached);Assert.IsFalse(stage.StaticInvoked);
        Assert.AreEqual(before,stage.RemainingBefore);WalkingWholeMotionPolicyReference.CompareStage(stage.Terrain,stage.Combined);
        VectorBits(delta,stage.Displacement);
        var validation=role==WalkingStageRole.Validation;
        var target=validation?pose:pose with { Position=(new ReferenceVector(pose.Position)+new ReferenceVector(delta)).Planet };
        if(!validation&&(before<=0||!Valid(target)||ReferenceVector.Dot(Up(pose.Position),Up(target.Position))<=0))
        {
            Assert.IsFalse(stage.InputsAvailable);Assert.IsFalse(stage.TerrainQueryInvoked);Assert.IsFalse(stage.DebitApplied);
            Assert.AreEqual(before,stage.RemainingAfter);
            var guarded=new WalkingStageResult(before<=0?VolumeQueryStatus.BudgetExceeded:VolumeQueryStatus.Invalid,
                0,default,0,false);
            WalkingWholeMotionPolicyReference.CompareStage(guarded,stage.Terrain);
            return stage.Terrain;
        }
        var body=Body(pose);var destination=validation?body:Body(target);
        Assert.IsTrue(stage.InputsAvailable&&stage.TerrainQueryInvoked);Assert.AreEqual(!validation,stage.ExplicitEndpoints);
        CapsuleBits(body,stage.Body);VectorBits(destination.A,stage.EndA);VectorBits(destination.B,stage.EndB);
        var queryLimits=new VolumeQueryLimits(before,original.Iterations);Assert.AreEqual(queryLimits,stage.Limits);
        VolumeSweepResult result;
        if(policy)
        {
            if(model is not null)
            {
                var expected=model(generation,body,delta,queryLimits,destination.A,destination.B);
                decision=expected.Policy;result=expected.Result;blocked=expected.Blocked;
            }
            else
            {
                var expected=WalkingWholeMotionPolicyReference.Evaluate(generation,body,delta,queryLimits,destination.A,destination.B);
                decision=expected.Policy;result=expected.Result;
            }
        }
        else result=VolumeCollision.Sweep(generation,body,delta,queryLimits,
            validation?null:destination.A,validation?null:destination.B);
        WalkingWholeMotionPolicyReference.CompareStage(WalkingStageResult.From(result),stage.Terrain);
        var debit=!validation||result.Status==VolumeQueryStatus.Clear;
        Assert.AreEqual(debit,stage.DebitApplied);Assert.AreEqual(debit?before-result.TriangleTests:before,stage.RemainingAfter);
        return stage.Terrain;
    }

    private static void Failure(ReadOnlySpan<WalkingStageObservation> stages,int cursor,PlanetWalkResult held,
        PlanetWalkResult actual,VolumeQueryStatus status,VolumeQueryStatus? expected,
        WalkingPolicyObservation expectedPolicy,WalkingPolicyObservation actualPolicy)
    {
        Empty(stages,cursor);Assert.AreEqual(expected,status);ResultBits(held,actual);WalkingWholeMotionPolicyReference.ComparePolicy(expectedPolicy,actualPolicy);
    }
    private static void Empty(ReadOnlySpan<WalkingStageObservation> stages,int from)
    {for(var i=from;i<6;i++){Assert.IsFalse(stages[i].Reached);Assert.IsFalse(stages[i].Terrain.Status.HasValue);}}
    private static bool LimitsValid(VolumeQueryLimits limits)=>limits.TriangleTests is >0 and <=16000000&&limits.Iterations is >0 and <=256;
    private static bool Continues(VolumeQueryStatus? status)=>status is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact;
    private static ReferenceVector Up(PlanetVector p){var v=new ReferenceVector(p);return v/v.Length;}
    private static bool Valid(PlanetWalkState state)=>new ReferenceVector(state.Position).Finite&&new ReferenceVector(state.Velocity).Finite&&
        new ReferenceVector(state.Heading).Finite&&Up(state.Position).Finite&&new ReferenceVector(state.Heading).Length>0&&double.IsFinite(new ReferenceVector(state.Velocity).Length);
    private static VolumeCapsule Body(PlanetWalkState state)
    {var up=Up(state.Position);var foot=new ReferenceVector(state.Position);return new((foot+up*.25).Planet,(foot+up*(1.7-.25)).Planet,.25);}
    private static void CapsuleBits(VolumeCapsule a,VolumeCapsule b){VectorBits(a.A,b.A);VectorBits(a.B,b.B);Bits(a.Radius,b.Radius);}
    private static void ResultBits(PlanetWalkResult a,PlanetWalkResult b)
    {Assert.AreEqual(a.Status,b.Status);Assert.AreEqual(a.Grounded,b.Grounded);VectorBits(a.State.Position,b.State.Position);VectorBits(a.State.Heading,b.State.Heading);VectorBits(a.State.Velocity,b.State.Velocity);}
    private static void VectorBits(PlanetVector a,PlanetVector b){Bits(a.X,b.X);Bits(a.Y,b.Y);Bits(a.Z,b.Z);}
    private static void Bits(double a,double b)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(a),BitConverter.DoubleToInt64Bits(b));
}

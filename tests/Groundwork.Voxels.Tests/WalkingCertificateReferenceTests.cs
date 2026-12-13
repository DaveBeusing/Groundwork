using System.Numerics;
using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingCertificateReferenceTests
{
    private static readonly VolumeTriangle Unit=Triangle(new(0,0,0),new(1,0,0),new(0,1,0));
    private static readonly CollisionVector Origin=new(.25,.25,.5);
    private static readonly CollisionVector Axis=new(0,0,1.2);
    private static readonly CollisionVector Slow=new(.01,0,0);

    [TestMethod]
    public void FullMotionOutcomesAndEveryChargeMatchFrozenRawInterpreter()
    {
        foreach(var budget in new[]{0,1,2,3,4,803,804,805,1607,1608})
        {
            Compare("one/"+budget,Origin,Origin+Axis,Slow,Slow,[Unit],budget);
            Compare("two/"+budget,Origin,Origin+Axis,Slow,Slow,[Unit,Unit],budget);
        }
        var wall=Triangle(new(.75f,-2,-1),new(.75f,2,-1),new(.75f,0,3));
        Compare("later-wall",Origin,Origin+Axis,new(1,0,0),new(1,0,0),[Unit,wall],1608);
    }

    [TestMethod]
    public void UnsupportedAndLatePieceFailureRetainWholeReservation()
    {
        var stationary=Compare("stationary",Origin,Origin+Axis,default,default,[Unit]);
        Assert.AreEqual(WalkingCertificateStatus.Unsupported,stationary.Status);
        var point=Compare("point",Origin,Origin,Slow,Slow,[Unit]);
        Assert.AreEqual(WalkingCertificateStatus.Unsupported,point.Status);
        var late=Compare("late-collapse",Origin,Origin+Axis,new(0,0,1.2),new(0,0,-1.2),[Unit]);
        Assert.AreEqual(800,late.NumericUnits);
        Assert.AreEqual(16,late.PiecesChecked);
        Assert.AreEqual(15,late.PiecesCompleted);
        Assert.AreEqual(0,late.ComputedCertified);
    }

    [TestMethod]
    public void RawFloatVerticesAndNonzeroOffsetKeepGenuineCheckedBoundAuthority()
    {
        // Global doubles are deliberately not re-encoded as float vertices.
        var raw=Triangle(new(100.1f,.1f,-.2f),new(100.1f,1.1f,-.2f),new(100.1f,.1f,.8f));
        var offset=new CollisionVector(32.1,-48.3,64.7);
        foreach(bool? metadata in new bool?[]{true,false,null})
        foreach(bool? perTriangle in new bool?[]{true,false,null})
        {
            var result=Compare("raw-offset/"+metadata+"/"+perTriangle,Origin+offset,Origin+Axis+offset,
                Slow,Slow,[raw],804,offset,metadata,perTriangle);
            Assert.AreEqual(metadata==true?1:0,result.CheckedBoundCertified);
            if(metadata==true)Assert.AreEqual(2,result.Charged);
        }
    }

    [TestMethod]
    public void QueryAndTranslatedDomainLimitsMatchWithoutUncheckedShortcuts()
    {
        var far=Triangle(new(100,0,0),new(100,1,0),new(100,0,1));
        foreach(var x in new[]{1024d,-1024d,Math.BitIncrement(1024d),Math.BitDecrement(-1024d)})
        {
            var a=new CollisionVector(x,0,.5);
            var result=Compare("query-domain/"+x,a,a+Axis,Slow,Slow,[far],804,default,true,false);
            Assert.AreEqual(0,result.CheckedBoundCertified);
        }
        var translated=new CollisionVector(1100,0,0);
        var inDomain=Compare("translated-triangle-outside-domain",Origin,Origin+Axis,Slow,Slow,[far],
            804,translated,true,false);
        Assert.AreEqual(0,inDomain.CheckedBoundCertified);
        Compare("speed-outside-A0",Origin,Origin+Axis,new(1025,0,0),new(1025,0,0),[far],804,default,true,false);
    }

    [TestMethod]
    public void InvalidAndUncertainInputsMatchFrozenFailureStage()
    {
        Compare("nan-motion",Origin,Origin+Axis,new(double.NaN,0,0),Slow,[Unit]);
        Compare("nan-offset",Origin,Origin+Axis,Slow,Slow,[Unit],804,new(double.NaN,0,0));
        Compare("negative-budget",Origin,Origin+Axis,Slow,Slow,[Unit],-1);
        Compare("over-budget",Origin,Origin+Axis,Slow,Slow,[Unit],16_000_001);
        Compare("too-long-axis",Origin,Origin+new CollisionVector(0,0,65),Slow,Slow,[Unit]);
        Compare("whole-ulp-overflow",new(double.MaxValue,0,.5),new(double.MaxValue,1,.5),Slow,Slow,[Unit]);
        var invalidRaw=Triangle(new(float.NaN,0,0),new(1,0,0),new(0,1,0));
        Compare("nan-raw-triangle",Origin,Origin+Axis,Slow,Slow,[invalidRaw]);
    }

    [TestMethod]
    public void GenuineEndpointC25AndTemporalImprovementMatchStructuredTranscript()
    {
        var skew=new CollisionVector(.25,-.25,0);
        NumericCompare("genuine-C25",new(-.5,-.5,.3),new(.25,.25,5),skew,skew,false);
        var a=new CollisionVector(.25,.25,.3);
        NumericCompare("whole-time-refusal",a,a+Axis,skew,skew,false);
        NumericCompare("thirty-two-piece-proof",a,a+Axis,skew,skew,true);
        var result=Compare("temporal-improvement",a,a+Axis,skew,skew,[Unit]);
        Assert.AreEqual(WalkingCertificateStatus.Proven,result.Status);
        Assert.AreEqual(32,result.PiecesCompleted);
    }

    [TestMethod]
    public void UnsupportedNumericTranscriptsMatchBeforeAnyPrimitiveReturn()
    {
        NumericCompare("zero-speed",Origin,Origin+Axis,default,default,true);
        NumericCompare("late-axis-collapse",Origin,Origin+Axis,new(0,0,1.2),new(0,0,-1.2),true);
        NumericCompare("point-axis",Origin,Origin,Slow,Slow,false);
    }

    private static WalkingWholeMotionCertificateResult Compare(string name,CollisionVector a,CollisionVector b,
        CollisionVector da,CollisionVector db,VolumeTriangle[] triangles,int budget=804,CollisionVector offset=default,
        bool? metadata=false,bool? plane=false)
    {
        var expected=WalkingCertificateReference.Evaluate(a,b,da,db,.25,triangles,offset,metadata,plane,budget);
        var actual=VolumeCollision.CertifyWalkingTriangles(a,b,da,db,.25,triangles,offset,metadata,plane,budget);
        Assert.AreEqual(Status(expected.Status),actual.Status,name);
        Assert.AreEqual(Failure(expected),actual.Reason,name+": "+expected.Reason);
        Assert.AreEqual(expected.AdditionalTriangleInspections,actual.Charged,name);
        Assert.AreEqual(expected.ScanOrdinals,actual.ScanOrdinals,name);
        Assert.AreEqual(expected.ProofA0Inspections,actual.CheckedBoundInspections,name);
        Assert.AreEqual(expected.ProofAInspections,actual.PlaneInspections,name);
        Assert.AreEqual(expected.ProofBInspections,actual.SupportInspections,name);
        Assert.AreEqual(expected.NumericUnits,actual.NumericUnits,name);
        Assert.AreEqual(expected.BoundCertified,actual.CheckedBoundCertified,name);
        Assert.AreEqual(expected.PlaneCertified,actual.PlaneCertified,name);
        Assert.AreEqual(expected.ComputedNoContactCertified,actual.ComputedCertified,name);
        Assert.AreEqual(expected.TemporalAttempts,actual.NumericAttempts,name);
        Assert.AreEqual(expected.TemporalPiecesChecked,actual.PiecesChecked,name);
        Assert.AreEqual(expected.TemporalCompletedPieces,actual.PiecesCompleted,name);
        Assert.AreEqual(expected.FirstFailMesh,actual.FirstFailMesh,name);
        Assert.AreEqual(expected.FirstFailTriangle,actual.FirstFailTriangle,name);
        return actual;
    }

    private static void NumericCompare(string name,CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,bool temporal)
    {
        var expected=WalkingCertificateReference.Numeric(a,b,da,db,.25,in Unit,temporal);
        var numeric=expected.Numeric;
        var actual=VolumeCollision.InspectWalkingNumericTriangle(a,b,da,db,.25,in Unit,temporal);
        Assert.AreEqual(Status(numeric.Status),actual.Status,name);
        Assert.AreEqual(NumericFailure(numeric.Reason),actual.Reason,name+": "+numeric.Reason);
        Assert.AreEqual(numeric.CandidateCount,actual.CandidateCount,name);
        Assert.AreEqual(numeric.IntersectLobes,actual.IntersectLobes,name);
        Assert.AreEqual(numeric.SegmentsDenominatorBranchMasks[0],actual.SegmentMask0,name);
        Assert.AreEqual(numeric.SegmentsDenominatorBranchMasks[1],actual.SegmentMask1,name);
        Assert.AreEqual(numeric.SegmentsDenominatorBranchMasks[2],actual.SegmentMask2,name);
        Assert.AreEqual(Mask(numeric.ClosestReturnsA),actual.ClosestMaskA,name);
        Assert.AreEqual(Mask(numeric.ClosestReturnsB),actual.ClosestMaskB,name);
        Assert.AreEqual(expected.EndpointACandidateEnd??0,actual.EndpointACandidateEnd,name);
        Assert.AreEqual(expected.EndpointBCandidateEnd??0,actual.EndpointBCandidateEnd,name);
        Bits(numeric.DistanceLow??double.NaN,actual.DistanceLow,name);
        Bits(numeric.DistanceHigh??double.NaN,actual.DistanceHigh,name);
        Bits(numeric.AdvanceLow??double.NaN,actual.AdvanceLow,name);
    }

    private static WalkingCertificateStatus Status(string status)=>status switch
    {
        "AllTrianglesDefaultBoundPlaneOrTemporalComputedNoContactPrefixCertified" or "ComputedNoContactProven"=>WalkingCertificateStatus.Proven,
        "Rejected"=>WalkingCertificateStatus.Refused,
        "Unsupported"=>WalkingCertificateStatus.Unsupported,
        "BudgetExceeded"=>WalkingCertificateStatus.BudgetExhausted,
        "Invalid"=>WalkingCertificateStatus.Invalid,
        _=>throw new AssertFailedException("Unmapped frozen status: "+status)
    };

    private static WalkingCertificateFailure Failure(WalkingTemporalBoundPrefixResult result)
    {
        if(Status(result.Status)==WalkingCertificateStatus.Proven)return WalkingCertificateFailure.None;
        if(result.Status=="Invalid")return WalkingCertificateFailure.InvalidInput;
        if(result.Status=="BudgetExceeded")return result.Reason switch
        {
            "ScanOrdinalBudget"=>WalkingCertificateFailure.ScanBudget,
            "ProofA0Budget"=>WalkingCertificateFailure.CheckedBoundBudget,
            "ProofABudget"=>WalkingCertificateFailure.PlaneBudget,
            "ProofBBudget"=>WalkingCertificateFailure.SupportBudget,
            "TemporalGuardBudget"=>WalkingCertificateFailure.NumericBudget,
            _=>throw new AssertFailedException("Unmapped frozen budget stage: "+result.Reason)
        };
        if(result.Reason=="UncertainPrefixMotion")return WalkingCertificateFailure.InputMotion;
        // The shipping value result deliberately collapses all B-kernel refusals to Support.
        if(result.NumericUnits==0&&result.ProofBInspections>0)return WalkingCertificateFailure.Support;
        return NumericFailure(result.Reason);
    }

    private static WalkingCertificateFailure NumericFailure(string reason)
    {
        if(reason.StartsWith("EndpointASupportNotProven:",StringComparison.Ordinal)||
            reason.StartsWith("EndpointBSupportNotProven:",StringComparison.Ordinal))return WalkingCertificateFailure.EndpointSupport;
        return reason switch
        {
            "EveryPossibleEndpointSpecificPrimitiveCandidateAboveOriginalContactGuards"=>WalkingCertificateFailure.None,
            "EveryPossiblePrimitiveCandidateAboveOriginalContactGuards"=>WalkingCertificateFailure.None,
            "RawSupportNotProven"=>WalkingCertificateFailure.Support,
            "NonpositiveOrNonfiniteOriginalSpeed"=>WalkingCertificateFailure.OriginalSpeed,
            "NonpointAxisNotUniformlySeparated"=>WalkingCertificateFailure.AxisNotUniformlySeparated,
            "CandidateInventoryOutsideFiveToNineteen"=>WalkingCertificateFailure.CandidateInventory,
            "NonpositiveOrUnboundedComputedSquaredNorm"=>WalkingCertificateFailure.ComputedSquaredNorm,
            "DistanceNotAboveOuterContact"=>WalkingCertificateFailure.ContactDistance,
            "AdvanceNotAboveMinimum"=>WalkingCertificateFailure.AdvanceTolerance,
            "UncertainTemporalPieceMotion"=>WalkingCertificateFailure.InputMotion,
            "InvalidRawInput"=>WalkingCertificateFailure.InvalidInput,
            _=>Enum.TryParse<WalkingCertificateFailure>(reason,out var mapped)?mapped:
                throw new AssertFailedException("Unmapped frozen numeric reason: "+reason)
        };
    }

    private static byte Mask(IEnumerable<string> branches)
    {
        byte value=0;
        foreach(var branch in branches)value|=branch switch
        {
            "VertexX"=>1,"VertexY"=>2,"EdgeXY"=>4,"VertexZ"=>8,"EdgeXZ"=>16,"EdgeYZ"=>32,
            "DegenerateVertexX"=>64,"Face"=>128,
            _=>throw new AssertFailedException("Unmapped frozen Closest branch: "+branch)
        };
        return value;
    }
    private static void Bits(double expected,double actual,string name)=>
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected),BitConverter.DoubleToInt64Bits(actual),name);
    private static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>
        new(new(a,default,0),new(b,default,0),new(c,default,0));
}

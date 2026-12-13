using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingWholeMotionCertificateTests
{
    private static readonly VolumeTriangle Unit = Triangle(new(0,0,0),new(1,0,0),new(0,1,0));
    private static readonly CollisionVector Origin = new(.25,.25,.5);
    private static readonly CollisionVector Axis = new(0,0,1.2);
    private static readonly CollisionVector Slow = new(.01,0,0);

    [TestMethod]
    public void EndpointSpecificFixtureMatchesFrozenC25Bounds()
    {
        // The independently reviewed C23/common-support guard refused this same geometry.
        // These are the frozen C25 outputs, not caller-supplied support or a new radius.
        var a=new CollisionVector(-.5,-.5,.3);
        var b=new CollisionVector(.25,.25,5);
        var skew=new CollisionVector(.25,-.25,0);
        var result=VolumeCollision.InspectWalkingNumericTriangle(a,b,skew,skew,.25,in Unit,false);
        Assert.AreEqual(WalkingCertificateStatus.Proven,result.Status);
        Assert.AreEqual(6,result.CandidateCount);
        Assert.AreEqual(1,result.EndpointACandidateEnd);
        Assert.AreEqual(3,result.EndpointBCandidateEnd);
        Assert.AreNotEqual((byte)0,result.ClosestMaskA);
        Assert.AreNotEqual((byte)0,result.ClosestMaskB);
        SameBits(.48450424440303275,result.DistanceLow);
        SameBits(9.148784351051573,result.DistanceHigh);
        SameBits(.6629953230251727,result.AdvanceLow);
    }

    [TestMethod]
    public void UniformPiecesTightenGenuineWholeTimeRefusal()
    {
        var a=new CollisionVector(.25,.25,.3);
        var b=a+Axis;var skew=new CollisionVector(.25,-.25,0);
        var whole=VolumeCollision.InspectWalkingNumericTriangle(a,b,skew,skew,.25,in Unit,false);
        var pieces=VolumeCollision.InspectWalkingNumericTriangle(a,b,skew,skew,.25,in Unit,true);
        Assert.AreEqual(WalkingCertificateStatus.Refused,whole.Status);
        Assert.AreEqual(WalkingCertificateStatus.Proven,pieces.Status);
        var result=Evaluate(a,b,skew,skew,[Unit]);
        CompleteNumeric(result);
    }

    [TestMethod]
    public void NumericReservationIsAtomicAndEveryStageRetainsItsCharge()
    {
        foreach(var test in new (int Budget,int Charged,WalkingCertificateFailure Failure)[]
        {
            (0,0,WalkingCertificateFailure.ScanBudget),
            (1,1,WalkingCertificateFailure.CheckedBoundBudget),
            (2,2,WalkingCertificateFailure.PlaneBudget),
            (3,3,WalkingCertificateFailure.SupportBudget),
            (803,4,WalkingCertificateFailure.NumericBudget)
        })
        {
            var result=Evaluate(Origin,Origin+Axis,Slow,Slow,[Unit],test.Budget);
            Assert.AreEqual(WalkingCertificateStatus.BudgetExhausted,result.Status);
            Assert.AreEqual(test.Charged,result.Charged);
            Assert.AreEqual(test.Failure,result.Reason);
            Assert.AreEqual(0,result.NumericUnits);
            Assert.AreEqual(0,result.NumericAttempts);
            Accounting(result);
        }
        CompleteNumeric(Evaluate(Origin,Origin+Axis,Slow,Slow,[Unit],804));
    }

    [TestMethod]
    public void LaterAxisCollapseInvalidatesAllEarlierPiecesWithoutRefund()
    {
        var result=Evaluate(Origin,Origin+Axis,new(0,0,1.2),new(0,0,-1.2),[Unit]);
        Assert.AreEqual(WalkingCertificateStatus.Unsupported,result.Status);
        Assert.AreEqual(WalkingCertificateFailure.AxisNotUniformlySeparated,result.Reason);
        Assert.AreEqual(804,result.Charged);
        Assert.AreEqual(800,result.NumericUnits);
        Assert.AreEqual(16,result.PiecesChecked);
        Assert.AreEqual(15,result.PiecesCompleted);
        Assert.AreEqual(0,result.ComputedCertified);
        Accounting(result);
    }

    [TestMethod]
    public void ZeroSpeedAndPointAxisRemainUnsupportedAfterFullReservation()
    {
        var stationary=Evaluate(Origin,Origin+Axis,default,default,[Unit]);
        var point=Evaluate(Origin,Origin,Slow,Slow,[Unit]);
        Assert.AreEqual(WalkingCertificateFailure.OriginalSpeed,stationary.Reason);
        Assert.AreEqual(WalkingCertificateFailure.AxisNotUniformlySeparated,point.Reason);
        foreach(var result in new[]{stationary,point})
        {
            Assert.AreEqual(WalkingCertificateStatus.Unsupported,result.Status);
            Assert.AreEqual(804,result.Charged);
            Assert.AreEqual(800,result.NumericUnits);
            Assert.AreEqual(1,result.PiecesChecked);
            Assert.AreEqual(0,result.PiecesCompleted);
            Assert.AreEqual(0,result.ComputedCertified);
            Accounting(result);
        }
    }

    [TestMethod]
    public void FirstCompleteTriangleCannotHideLaterWall()
    {
        var ground=Triangle(new(-10,-10,0),new(10,-10,0),new(-10,10,0));
        var wall=Triangle(new(.75f,-2,-1),new(.75f,2,-1),new(.75f,0,3));
        var across=new CollisionVector(1,0,0);
        var result=Evaluate(Origin,Origin+Axis,across,across,[ground,wall],1608);
        Assert.AreEqual(WalkingCertificateStatus.Refused,result.Status);
        Assert.AreEqual(1,result.FirstFailTriangle);
        Assert.AreEqual(809,result.Charged);
        Assert.AreEqual(3,result.SupportInspections);
        Assert.AreEqual(1,result.ComputedCertified);
        Assert.AreEqual(32,result.PiecesCompleted);
        Accounting(result);
    }

    [TestMethod]
    public void CheckedBoundRequiresOriginalMetadataAndFiniteEnvelope()
    {
        var far=Triangle(new(100,0,0),new(100,1,0),new(100,0,1));
        var result=Evaluate(Origin,Origin+Axis,Slow,Slow,[far],2,true);
        Assert.AreEqual(WalkingCertificateStatus.Proven,result.Status);
        Assert.AreEqual(2,result.Charged);
        Assert.AreEqual(1,result.CheckedBoundCertified);
        foreach(bool? metadata in new bool?[]{false,null})
        {
            result=Evaluate(Origin,Origin+Axis,Slow,Slow,[far],804,metadata);
            Assert.AreEqual(0,result.CheckedBoundCertified);
            Assert.AreEqual(1,result.CheckedBoundInspections);
            Accounting(result);
        }
        var edge=new CollisionVector(1024,0,.5);
        result=Evaluate(edge,edge+Axis,new(0,.01,0),new(0,.01,0),[far],804,true,true);
        Assert.AreEqual(0,result.CheckedBoundCertified);
        Assert.AreEqual(1,result.CheckedBoundInspections);
        Accounting(result);
    }

    [TestMethod]
    public void ContactAndUnsafeGlobalHullsCannotReserveNumericWork()
    {
        var contact=new CollisionVector(.25,.25,.25+1e-4);
        var wall=Triangle(new(.75f,-2,-1),new(.75f,2,-1),new(.75f,0,3));
        var a=Evaluate(contact,contact+Axis,Slow,Slow,[Unit]);
        var b=Evaluate(Origin,Origin+Axis,new(1,0,0),new(1,0,0),[wall]);
        foreach(var result in new[]{a,b})
        {
            Assert.AreEqual(WalkingCertificateStatus.Refused,result.Status);
            Assert.AreEqual(WalkingCertificateFailure.Support,result.Reason);
            Assert.AreEqual(0,result.NumericUnits);
            Assert.AreEqual(0,result.NumericAttempts);
            Accounting(result);
        }
    }

    [TestMethod]
    public void InvalidInputsConsumeNoWork()
    {
        var invalid=Evaluate(Origin,Origin+Axis,new(double.NaN,0,0),Slow,[Unit]);
        Assert.AreEqual(WalkingCertificateStatus.Invalid,invalid.Status);
        Assert.AreEqual(0,invalid.Charged);
        invalid=Evaluate(Origin,Origin+Axis,Slow,Slow,[Unit],-1);
        Assert.AreEqual(WalkingCertificateStatus.Invalid,invalid.Status);
        Assert.AreEqual(0,invalid.Charged);
    }

    [TestMethod]
    public void StorageIsBoundedAndReturnedWorkRetainsNoReferences()
    {
        var storage=VolumeCollision.MeasureWalkingCertificateStorage();
        Assert.IsGreaterThan(0,storage.MotionBytes);
        Assert.IsLessThanOrEqualTo(512,storage.MotionBytes);
        Assert.IsGreaterThan(0,storage.HullBytes);
        Assert.IsLessThanOrEqualTo(256,storage.HullBytes);
        Assert.IsGreaterThan(0,storage.NumericStateBytes);
        Assert.IsLessThanOrEqualTo(64,storage.NumericStateBytes);
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<WalkingWholeMotionCertificateResult>());
        Console.WriteLine($"Value payloads: motion={storage.MotionBytes}; hull={storage.HullBytes}; numericState={storage.NumericStateBytes}; boundaries={storage.BoundariesBytes}; candidates={storage.CandidatesBytes}. Total live stack is a separate measurement.");
    }

    [TestMethod]
    public void WarmSuccessRefusalUnsupportedAndBudgetPathsAllocateNoManagedBytes()
    {
        VolumeTriangle[] triangles=[Unit];
        var contact=new CollisionVector(.25,.25,.25+1e-4);
        var checksum=0L;
        for(var i=0;i<32;i++)checksum+=Batch(triangles,contact);
        var before=GC.GetAllocatedBytesForCurrentThread();
        for(var i=0;i<64;i++)checksum+=Batch(triangles,contact);
        var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.IsGreaterThan(0L,checksum);
        Assert.AreEqual(0L,allocated);
    }

    private static long Batch(VolumeTriangle[] triangles,CollisionVector contact)
    {
        var total=(long)Evaluate(Origin,Origin+Axis,Slow,Slow,triangles).Charged;
        total+=Evaluate(contact,contact+Axis,Slow,Slow,triangles).Charged;
        total+=Evaluate(Origin,Origin+Axis,default,default,triangles).Charged;
        total+=Evaluate(Origin,Origin+Axis,Slow,Slow,triangles,803).Charged;
        total+=Evaluate(Origin,Origin+Axis,new(0,0,1.2),new(0,0,-1.2),triangles).Charged;
        return total;
    }

    private static WalkingWholeMotionCertificateResult Evaluate(CollisionVector a,CollisionVector b,
        CollisionVector da,CollisionVector db,ReadOnlySpan<VolumeTriangle> triangles,int budget=804,
        bool? metadata=false,bool? plane=false)=>
        VolumeCollision.CertifyWalkingTriangles(a,b,da,db,.25,triangles,default,metadata,plane,budget);

    private static void CompleteNumeric(WalkingWholeMotionCertificateResult result)
    {
        Assert.AreEqual(WalkingCertificateStatus.Proven,result.Status);
        Assert.AreEqual(804,result.Charged);
        Assert.AreEqual(800,result.NumericUnits);
        Assert.AreEqual(32,result.PiecesChecked);
        Assert.AreEqual(32,result.PiecesCompleted);
        Assert.AreEqual(1,result.ComputedCertified);
        Accounting(result);
    }

    private static void Accounting(WalkingWholeMotionCertificateResult result)=>
        Assert.AreEqual(result.Charged,result.ScanOrdinals+result.CheckedBoundInspections+
            result.PlaneInspections+result.SupportInspections+result.NumericUnits);
    private static void SameBits(double expected,double actual)=>
        Assert.AreEqual(BitConverter.DoubleToInt64Bits(expected),BitConverter.DoubleToInt64Bits(actual));
    private static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>
        new(new(a,default,0),new(b,default,0),new(c,default,0));
}

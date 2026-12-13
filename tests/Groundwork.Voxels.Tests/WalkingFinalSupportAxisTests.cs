using System.Numerics;
using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingFinalSupportAxisTests
{
    // Exact local doubles and float vertices from retained ordinary8/left H1 refusal mesh0/6382.
    // This is one triangle, not a reconstruction or qualification of the complete retained world.
    private static readonly CollisionVector A=new(49.98441238970914,62.77223043849426,48.101729800509986);
    private static readonly CollisionVector B=new(49.99894501203273,63.97206093310615,48.11571504588712);
    private static readonly CollisionVector Da=new(7.245286376189597e-06,-.0011010220341631793,-.06663513739927396);
    private static readonly CollisionVector Db=new(7.254001310741387e-06,-.0011007965504177264,-.06665450475407653);
    private static readonly VolumeTriangle Actual=Triangle(new(50,62.44032287597656f,47),new(49,62.520660400390625f,48),new(50,62.520660400390625f,48));
    private static readonly VolumeTriangle Unit=Triangle(new(0,0,0),new(1,0,0),new(0,1,0));

    [TestMethod]
    public void Actual6382UsesOneChargedAlternativeAndUnchangedCompleteC25()
    {
        var legacy=Reference(A,B,Da,Db,Actual,805,false);
        Assert.AreEqual("Rejected",legacy.Status);Assert.AreEqual(4,legacy.AdditionalTriangleInspections);
        Assert.AreEqual(1,legacy.ProofBInspections);Assert.AreEqual(0,legacy.NumericUnits);
        var actual=Evaluate(A,B,Da,Db,Actual,805);
        var current=Reference(A,B,Da,Db,Actual,805,true);
        Assert.AreEqual(WalkingCertificateStatus.Proven,actual.Status,actual.ToString());
        Assert.AreEqual(805,actual.Charged);Assert.AreEqual(2,actual.SupportInspections);
        Assert.AreEqual(800,actual.NumericUnits);Assert.AreEqual(1,actual.NumericAttempts);
        Assert.AreEqual(32,actual.PiecesChecked);Assert.AreEqual(32,actual.PiecesCompleted);
        Assert.AreEqual(1,actual.ComputedCertified);
        Compare(actual,current);
    }

    [TestMethod]
    public void FallbackAndNumericReservationHaveExactCreditBoundaries()
    {
        foreach(var budget in new[]{3,4,5,803,804,805})
        {
            var actual=Evaluate(A,B,Da,Db,Actual,budget);
            Compare(actual,Reference(A,B,Da,Db,Actual,budget,true));
            Assert.IsLessThanOrEqualTo(budget,actual.Charged);
            if(budget<=4)
            {
                Assert.AreEqual(WalkingCertificateStatus.BudgetExhausted,actual.Status);
                Assert.AreEqual(WalkingCertificateFailure.SupportBudget,actual.Reason);
                Assert.AreEqual(budget,actual.Charged);Assert.AreEqual(budget-3,actual.SupportInspections);
            }
            else if(budget<805)
            {
                Assert.AreEqual(WalkingCertificateStatus.BudgetExhausted,actual.Status);
                Assert.AreEqual(WalkingCertificateFailure.NumericBudget,actual.Reason);
                Assert.AreEqual(5,actual.Charged);Assert.AreEqual(2,actual.SupportInspections);
                Assert.AreEqual(0,actual.NumericUnits);Assert.AreEqual(0,actual.NumericAttempts);
            }
            else Assert.AreEqual(WalkingCertificateStatus.Proven,actual.Status);
        }
    }

    [TestMethod]
    public void RefusedAlternativeRetainsItsInspectionAndCannotEnterNumericWork()
    {
        var a=new CollisionVector(.25,.25,.3);var b=a+new CollisionVector(0,0,1.2);
        var d=new CollisionVector(0,0,-.1);
        var actual=Evaluate(a,b,d,d,Unit,805);
        Assert.AreEqual(WalkingCertificateStatus.Refused,actual.Status);
        Assert.AreEqual(WalkingCertificateFailure.Support,actual.Reason);
        Assert.AreEqual(5,actual.Charged);Assert.AreEqual(2,actual.SupportInspections);
        Assert.AreEqual(0,actual.NumericUnits);Assert.AreEqual(0,actual.NumericAttempts);
        Compare(actual,Reference(a,b,d,d,Unit,805,true));
    }

    [TestMethod]
    public void ExistingSuccessfulSupportKeepsOriginalChargesAndPhysicalResult()
    {
        var a=new CollisionVector(.25,.25,.5);var b=a+new CollisionVector(0,0,1.2);
        var d=new CollisionVector(.01,0,0);
        var old=Reference(a,b,d,d,Unit,804,false);var current=Reference(a,b,d,d,Unit,804,true);
        Assert.AreEqual(old.Status,current.Status);Assert.AreEqual(old.Reason,current.Reason);
        Assert.AreEqual(old.AdditionalTriangleInspections,current.AdditionalTriangleInspections);
        Assert.AreEqual(old.ProofBInspections,current.ProofBInspections);Assert.AreEqual(old.NumericUnits,current.NumericUnits);
        Assert.AreEqual(old.TemporalPiecesChecked,current.TemporalPiecesChecked);Assert.AreEqual(old.TemporalCompletedPieces,current.TemporalCompletedPieces);
        Assert.AreEqual(old.OuterWitness,current.OuterWitness);
        var actual=Evaluate(a,b,d,d,Unit,804);
        Assert.AreEqual(WalkingCertificateStatus.Proven,actual.Status);
        Assert.AreEqual(804,actual.Charged);Assert.AreEqual(1,actual.SupportInspections);
        Compare(actual,current);
    }

    [TestMethod]
    public void AlternativeSupportAddsNoWarmManagedAllocation()
    {
        for(var i=0;i<32;i++)_ = Evaluate(A,B,Da,Db,Actual,805);
        var before=GC.GetAllocatedBytesForCurrentThread();
        for(var i=0;i<32;i++)_ = Evaluate(A,B,Da,Db,Actual,805);
        Assert.AreEqual(0L,GC.GetAllocatedBytesForCurrentThread()-before);
    }

    private static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>new(new(a,default,1),new(b,default,1),new(c,default,1));
    private static WalkingWholeMotionCertificateResult Evaluate(CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,
        VolumeTriangle triangle,int budget)=>VolumeCollision.CertifyWalkingTriangles(a,b,da,db,.25,[triangle],default,false,false,budget);
    private static WalkingTemporalBoundPrefixResult Reference(CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,
        VolumeTriangle triangle,int budget,bool fallback)=>FrozenCertificate.EvaluateRaw(new(a.X,a.Y,a.Z),new(b.X,b.Y,b.Z),
            new(da.X,da.Y,da.Z),new(db.X,db.Y,db.Z),.25,[triangle],default,false,false,budget,finalLowerASupport:fallback);
    private static void Compare(WalkingWholeMotionCertificateResult actual,WalkingTemporalBoundPrefixResult expected)
    {
        Assert.AreEqual(expected.AdditionalTriangleInspections,actual.Charged);Assert.AreEqual(expected.ProofBInspections,actual.SupportInspections);
        Assert.AreEqual(expected.NumericUnits,actual.NumericUnits);Assert.AreEqual(expected.TemporalAttempts,actual.NumericAttempts);
        Assert.AreEqual(expected.TemporalPiecesChecked,actual.PiecesChecked);Assert.AreEqual(expected.TemporalCompletedPieces,actual.PiecesCompleted);
        Assert.AreEqual(expected.ComputedNoContactCertified,actual.ComputedCertified);
        Assert.AreEqual(expected.Status switch {"AllTrianglesDefaultBoundPlaneOrTemporalComputedNoContactPrefixCertified"=>WalkingCertificateStatus.Proven,
            "BudgetExceeded"=>WalkingCertificateStatus.BudgetExhausted,"Unsupported"=>WalkingCertificateStatus.Unsupported,
            "Invalid"=>WalkingCertificateStatus.Invalid,_=>WalkingCertificateStatus.Refused},actual.Status);
    }
}

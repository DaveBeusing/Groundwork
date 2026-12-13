using System.Numerics;
using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingPrefixEndpointSupportTests
{
    // Exact retained ordinary8/back-left local motion and triangle mesh0/6449; one-triangle only.
    private static readonly CollisionVector A=new(49.98441238970914,62.77223043849426,48.101729800509986);
    private static readonly CollisionVector B=new(49.99894501203273,63.97206093310615,48.11571504588712);
    private static readonly CollisionVector Da=new(-.04713183568233603,-.0009594313551133382,-.047099093953860915);
    private static readonly CollisionVector Db=new(-.04714553162624213,-.0009591060907041538,-.04711278065398261);
    private const double Candidate=.5797637990800996;
    private static readonly VolumeTriangle Actual=Triangle(new(50,62.520660400390625f,48),new(49,62.520660400390625f,48),new(49,62.53334045410156f,49));
    private static readonly VolumeTriangle Floor=Triangle(new(0,0,0),new(1,0,0),new(0,1,0));

    [TestMethod]
    public void Actual6449CertifiesFullCandidatePrefixWithOneChargedEndpointProposal()
    {
        var legacy=Reference(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.ExistingSkinTolerance,3,false);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.Refused,legacy.Status);Assert.AreEqual(2,legacy.Charged);
        var actual=Evaluate(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.ExistingSkinTolerance,3);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified,actual.Status,actual.ToString());
        Assert.AreEqual(3,actual.Charged);Assert.AreEqual(1,actual.ScanOrdinals);Assert.AreEqual(2,actual.SupportInspections);
        Assert.AreEqual(1,actual.CompletedTriangles);Assert.AreEqual(Candidate,actual.Candidate);
        Assert.IsNotNull(actual.CompleteProjectionLower);Assert.IsNotNull(actual.Threshold);
        Assert.IsGreaterThan(actual.Threshold.Value,actual.CompleteProjectionLower.Value);
        Compare(actual,Reference(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.ExistingSkinTolerance,3,true));
    }

    [TestMethod]
    public void EveryCreditBoundaryChargesBeforeFallbackWork()
    {
        for(var budget=0;budget<=3;budget++)
        {
            var actual=Evaluate(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.ExistingSkinTolerance,budget);
            Assert.AreEqual(budget,actual.Charged);
            Assert.AreEqual(budget==3?WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified:WalkingPhysicalPrefixStatus.BudgetExhausted,actual.Status);
            Assert.AreEqual(budget<2?0:budget-1,actual.SupportInspections);
            if(budget<3)Assert.IsNull(actual.CompleteProjectionLower);
            if(budget==2)Assert.AreEqual(WalkingPhysicalPrefixFailure.ProjectionBudget,actual.Reason);
            Compare(actual,Reference(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.ExistingSkinTolerance,budget,true));
        }
    }

    [TestMethod]
    public void StrictRadiusRetainsLegacyResultsAtAllCreditBoundaries()
    {
        foreach(var budget in new[]{0,1,2,3,6})
        {
            var strict=Evaluate(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.StrictRadius,budget);
            var old=Reference(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.StrictRadius,budget,false);
            var current=Reference(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.StrictRadius,budget,true);
            Assert.AreEqual(old,current);Compare(strict,old);
            Assert.IsLessThanOrEqualTo(1,strict.SupportInspections);
        }
    }

    [TestMethod]
    public void RefusedEndpointRetainsChargeAndInitialSuccessKeepsOriginalCost()
    {
        var a=new CollisionVector(.25,.25,.3);var b=a+new CollisionVector(0,0,1.2);
        var d=new CollisionVector(0,0,-.2);
        var refused=Evaluate(a,b,d,d,.5,Floor,WalkingPhysicalPrefixMode.ExistingSkinTolerance,3);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.Refused,refused.Status);Assert.AreEqual(3,refused.Charged);
        Assert.AreEqual(2,refused.SupportInspections);Assert.IsNull(refused.CompleteProjectionLower);
        Compare(refused,Reference(a,b,d,d,.5,Floor,WalkingPhysicalPrefixMode.ExistingSkinTolerance,3,true));
        d=new(.01,0,0);
        var success=Evaluate(a,b,d,d,.5,Floor,WalkingPhysicalPrefixMode.ExistingSkinTolerance,2);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified,success.Status);
        Assert.AreEqual(2,success.Charged);Assert.AreEqual(1,success.SupportInspections);
        Compare(success,Reference(a,b,d,d,.5,Floor,WalkingPhysicalPrefixMode.ExistingSkinTolerance,2,false));
    }

    [TestMethod]
    public void CandidateEndpointProposalAddsNoWarmManagedAllocation()
    {
        for(var i=0;i<32;i++)_=Evaluate(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.ExistingSkinTolerance,3);
        var before=GC.GetAllocatedBytesForCurrentThread();
        for(var i=0;i<32;i++)_=Evaluate(A,B,Da,Db,Candidate,Actual,WalkingPhysicalPrefixMode.ExistingSkinTolerance,3);
        Assert.AreEqual(0L,GC.GetAllocatedBytesForCurrentThread()-before);
    }

    private static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>new(new(a,default,1),new(b,default,1),new(c,default,1));
    private static WalkingPhysicalPrefixResult Evaluate(CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,
        double candidate,VolumeTriangle triangle,WalkingPhysicalPrefixMode mode,int budget)=>
        VolumeCollision.CertifyWalkingPhysicalTriangles(a,b,da,db,.25,candidate,mode,[triangle],default,budget);
    private static ReferencePhysicalPrefixResult Reference(CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,
        double candidate,VolumeTriangle triangle,WalkingPhysicalPrefixMode mode,int budget,bool fallback)=>
        FrozenCertificate.PhysicalRaw(new(a.Planet),new(b.Planet),new(da.Planet),new(db.Planet),.25,candidate,mode,[triangle],default,budget,prefixEndASupport:fallback);
    private static void Compare(WalkingPhysicalPrefixResult actual,ReferencePhysicalPrefixResult expected)
    {
        Assert.AreEqual(expected.Status,actual.Status);Assert.AreEqual(expected.Charged,actual.Charged);
        Assert.AreEqual(expected.Scan,actual.ScanOrdinals);Assert.AreEqual(expected.Support,actual.SupportInspections);
        Assert.AreEqual(expected.Completed,actual.CompletedTriangles);Assert.AreEqual(expected.FailTriangle,actual.FirstFailTriangle);
        Assert.AreEqual(expected.Threshold,actual.Threshold);Assert.AreEqual(expected.Lower,actual.CompleteProjectionLower);
    }
}

using System.Numerics;
using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingContactPrefixTests
{
    private static readonly VolumeTriangle Floor=Triangle(0);
    private static readonly CollisionVector Axis=new(0,0,1.2);
    private static readonly CollisionVector Slow=new(.01,0,0);

    [TestMethod]
    public void DefaultResultNeverCarriesCertificateAuthority()
    {
        var result=default(WalkingPhysicalPrefixResult);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.Invalid,result.Status);
        Assert.IsNull(result.CompleteProjectionLower);
    }

    [TestMethod]
    public void StrictAndExistingToleranceAreDistinctWithoutChangingRadius()
    {
        var a=new CollisionVector(.25,.25,.24995);
        VolumeTriangle[] triangles=[Floor];
        var strict=Evaluate(a,triangles,WalkingPhysicalPrefixMode.StrictRadius);
        var tolerance=Evaluate(a,triangles,WalkingPhysicalPrefixMode.ExistingSkinTolerance);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.Refused,strict.Status);
        Assert.IsNull(strict.CompleteProjectionLower);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified,tolerance.Status);
        Assert.AreEqual(.25,strict.ActualRadius);
        Assert.AreEqual(strict.ActualRadius,tolerance.ActualRadius);
        Assert.IsNotNull(tolerance.CompleteProjectionLower);
        Compare(a,triangles,WalkingPhysicalPrefixMode.StrictRadius,default,2);
        Compare(a,triangles,WalkingPhysicalPrefixMode.ExistingSkinTolerance,default,2);
    }

    [TestMethod]
    public void WholeAxisAndLaterObstaclesCannotBeSkipped()
    {
        var a=new CollisionVector(.25,.25,.5);
        VolumeTriangle[] triangles=[Floor,Triangle(1)];
        foreach(var mode in Enum.GetValues<WalkingPhysicalPrefixMode>())
        {
            var allowance=mode==WalkingPhysicalPrefixMode.ExistingSkinTolerance?5:4;
            var result=Evaluate(a,triangles,mode,allowance);
            Assert.AreEqual(WalkingPhysicalPrefixStatus.Refused,result.Status);
            Assert.AreEqual(1,result.CompletedTriangles);
            Assert.AreEqual(1,result.FirstFailTriangle);
            Assert.AreEqual(allowance,result.Charged);
            Assert.IsNull(result.CompleteProjectionLower);
            Compare(a,triangles,mode,default,allowance);
        }
    }

    [TestMethod]
    public void AllBudgetBoundariesRetainSpentOrdinalsAndProjectionWork()
    {
        var a=new CollisionVector(.25,.25,.5);
        VolumeTriangle[] triangles=[Floor,Floor];
        for(var budget=0;budget<=4;budget++)
        {
            var result=Evaluate(a,triangles,WalkingPhysicalPrefixMode.StrictRadius,budget);
            Assert.AreEqual(budget,result.Charged);
            Assert.AreEqual(result.Charged,result.ScanOrdinals+result.SupportInspections);
            Assert.AreEqual(budget==4?WalkingPhysicalPrefixStatus.StrictRadiusCertified:WalkingPhysicalPrefixStatus.BudgetExhausted,result.Status);
            if(budget<4)Assert.IsNull(result.CompleteProjectionLower);
            Compare(a,triangles,WalkingPhysicalPrefixMode.StrictRadius,default,budget);
        }
    }

    [TestMethod]
    public void DeepAndDegenerateGeometryRefusesWithoutClaimingACompleteMinimum()
    {
        VolumeTriangle[] triangles=[Floor];
        var deep=new CollisionVector(.25,.25,.2498);
        foreach(var mode in Enum.GetValues<WalkingPhysicalPrefixMode>())
        {
            var allowance=mode==WalkingPhysicalPrefixMode.ExistingSkinTolerance?3:2;
            var result=Evaluate(deep,triangles,mode,allowance);
            Assert.AreEqual(WalkingPhysicalPrefixStatus.Refused,result.Status);
            Assert.IsNull(result.CompleteProjectionLower);
            Compare(deep,triangles,mode,default,allowance);
        }
        var degenerate=new VolumeTriangle(Floor.A,Floor.A,Floor.A);
        var invalid=Evaluate(new(.25,.25,.5),[degenerate],WalkingPhysicalPrefixMode.StrictRadius);
        Assert.AreEqual(WalkingPhysicalPrefixStatus.Refused,invalid.Status);
        Assert.AreEqual(2,invalid.Charged);
    }

    [TestMethod]
    public void InvalidInputsAndModesFailBeforeAnyWork()
    {
        var a=new CollisionVector(.25,.25,.5);
        foreach(var result in new[]
        {
            VolumeCollision.CertifyWalkingPhysicalTriangles(a,a+Axis,Slow,Slow,.25,double.NaN,WalkingPhysicalPrefixMode.StrictRadius,[Floor],default,2),
            VolumeCollision.CertifyWalkingPhysicalTriangles(a,a+Axis,Slow,Slow,.25,.09375,(WalkingPhysicalPrefixMode)99,[Floor],default,2),
            Evaluate(a,[Floor],WalkingPhysicalPrefixMode.StrictRadius,-1),
            Evaluate(new(double.NaN,.25,.5),[Floor],WalkingPhysicalPrefixMode.StrictRadius)
        })
        {
            Assert.AreEqual(WalkingPhysicalPrefixStatus.Invalid,result.Status);
            Assert.AreEqual(0,result.Charged);
            Assert.IsNull(result.CompleteProjectionLower);
        }
    }

    [TestMethod]
    public void RawVerticesAndNonzeroOffsetMatchFrozenPrefixInterpreter()
    {
        var offset=new CollisionVector(16,-8,2);
        var a=new CollisionVector(16.25,-7.75,2.5);
        VolumeTriangle[] triangles=[Floor];
        foreach(var mode in Enum.GetValues<WalkingPhysicalPrefixMode>())Compare(a,triangles,mode,offset,2);
    }

    [TestMethod]
    public void WarmedSuccessRefusalAndBudgetPathsAllocateNoManagedBytes()
    {
        VolumeTriangle[] triangles=[Floor];
        for(var index=0;index<32;index++)_ = Batch(triangles);
        var before=GC.GetAllocatedBytesForCurrentThread();
        long checksum=0;
        for(var index=0;index<64;index++)checksum+=Batch(triangles);
        var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Assert.IsGreaterThan(0,checksum);
        Assert.AreEqual(0L,allocated);
    }

    private static long Batch(VolumeTriangle[] triangles)=>
        Evaluate(new(.25,.25,.5),triangles,WalkingPhysicalPrefixMode.StrictRadius).Charged+
        Evaluate(new(.25,.25,.24995),triangles,WalkingPhysicalPrefixMode.StrictRadius).Charged+
        Evaluate(new(.25,.25,.24995),triangles,WalkingPhysicalPrefixMode.ExistingSkinTolerance).Charged+
        Evaluate(new(.25,.25,.5),triangles,WalkingPhysicalPrefixMode.StrictRadius,1).Charged;

    private static void Compare(CollisionVector a,VolumeTriangle[] triangles,WalkingPhysicalPrefixMode mode,
        CollisionVector offset,int budget)
    {
        var actual=VolumeCollision.CertifyWalkingPhysicalTriangles(a,a+Axis,Slow,Slow,.25,.09375,mode,triangles,offset,budget);
        var reference=FrozenCertificate.PhysicalRaw(new(a.Planet),new((a+Axis).Planet),new(Slow.Planet),new(Slow.Planet),
            .25,.09375,mode,triangles,new(offset.Planet),budget,prefixEndASupport:true);
        Assert.AreEqual(reference.Status,actual.Status);
        Assert.AreEqual(reference.Charged,actual.Charged);
        Assert.AreEqual(reference.Scan,actual.ScanOrdinals);
        Assert.AreEqual(reference.Support,actual.SupportInspections);
        Assert.AreEqual(reference.Completed,actual.CompletedTriangles);
        Assert.AreEqual(reference.FailTriangle,actual.FirstFailTriangle);
        Assert.AreEqual(reference.Threshold,actual.Threshold);
        Assert.AreEqual(reference.Lower,actual.CompleteProjectionLower);
    }
    private static WalkingPhysicalPrefixResult Evaluate(CollisionVector a,ReadOnlySpan<VolumeTriangle> triangles,
        WalkingPhysicalPrefixMode mode,int budget=2)=>VolumeCollision.CertifyWalkingPhysicalTriangles(a,a+Axis,
            Slow,Slow,.25,.09375,mode,triangles,default,budget);
    private static VolumeTriangle Triangle(float z)=>new(new(new Vector3(0,0,z),default,0),
        new(new Vector3(1,0,z),default,0),new(new Vector3(0,1,z),default,0));
}

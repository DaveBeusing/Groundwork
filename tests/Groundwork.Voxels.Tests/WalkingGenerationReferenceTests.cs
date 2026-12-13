using System.Numerics;
using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class WalkingGenerationReferenceTests
{
    [TestMethod]
    public void MultipleMeshOffsetsCarryBudgetAndGlobalFailureOrdinals()
    {
        using var fixture=new Fixture();
        var a=new CollisionVector(63.6,31.6,32.2);var b=a+new CollisionVector(.65,.65,4.8);
        foreach(var budget in new[]{0,1,2,3,4,5,6,7,805,806,807,808,1608})
            Compare(fixture.Generation,a,b,new(.25,-.25,0),new(.25,-.25,0),.25,budget);
        var expected=Compare(fixture.Generation,a,b,new(.25,-.25,0),new(.25,-.25,0),.25,1608);
        Assert.HasCount(2,expected.Meshes);
        Assert.AreEqual(0d,expected.Meshes[0].Offset.X);
        Assert.AreEqual(32d,expected.Meshes[1].Offset.X);
        Assert.IsTrue(expected.Meshes.All(x=>x.Metadata==true));
    }

    [TestMethod]
    public void WorldInputsRetainIndependentCellAndAffineEndpointConversion()
    {
        using var fixture=new Fixture(cellSize:2.5);
        var generation=fixture.Generation;var origin=generation.Selection.Minimum.Vertex(0,0,0);
        var cell=generation.Selection.Descriptor.CellSizeMeters;
        PlanetVector World(CollisionVector p)=>new((origin.X+p.X)*cell,(origin.Y+p.Y)*cell,(origin.Z+p.Z)*cell);
        var a=new CollisionVector(63.6,31.6,32.2);var b=a+new CollisionVector(.65,.65,4.8);
        var body=new VolumeCapsule(World(a),World(b),.25*cell);
        var delta=new PlanetVector(.25*cell,-.25*cell,0);
        // Both independently supplied radial endpoints differ from a simple translation.
        var endA=World(a+new CollisionVector(.25,-.25,.00001));
        var endB=World(b+new CollisionVector(.25,-.25,.00002));
        var expected=WalkingGenerationReference.EvaluateWorld(generation,body,delta,1608,endA,endB);
        var localA=VolumeCollision.Local(generation,body.A);var localB=VolumeCollision.Local(generation,body.B);
        var actual=VolumeCollision.CertifyWalkingWholeMotion(generation,localA,localB,
            VolumeCollision.Local(generation,endA)-localA,VolumeCollision.Local(generation,endB)-localB,body.Radius/cell,1608);
        AssertEquivalent(expected,actual);
    }

    [TestMethod]
    public void PlanOriginMismatchChangesPlaneEligibilityWithoutDisablingA0Metadata()
    {
        using var fixture=new Fixture(mismatchSelection:true);
        var g=fixture.Generation;
        Assert.AreNotEqual(g.Artifacts!.Plan.Minimum,g.Selection.Minimum);
        var expected=Compare(g,new(63.6,31.6,32.2),new(64.25,32.25,37),new(.25,-.25,0),new(.25,-.25,0),.25,1608);
        Assert.IsTrue(expected.Meshes.All(x=>x.Metadata==true&&x.PerTriangle==true));
    }

    [TestMethod]
    public void InvalidInputAndEmptyInventoryDoNotFabricateMeshWork()
    {
        using var fixture=new Fixture(empty:true);
        foreach(var budget in new[]{-1,0,1,16_000_001})
        {
            var expected=Compare(fixture.Generation,new(32,32,32),new(32,32,33),new(.1,0,0),new(.1,0,0),.25,budget);
            Assert.AreEqual(0,expected.Charged);
            Assert.IsEmpty(expected.Meshes);
        }
        Compare(fixture.Generation,new(double.NaN,32,32),new(32,32,33),new(.1,0,0),new(.1,0,0),.25,100);
        Compare(fixture.Generation,new(32,32,32),new(32,32,33),new(.1,0,0),new(.1,0,0),0,100);
    }

    private static WalkingGenerationReference.Evaluation Compare(VolumeGeneration generation,CollisionVector a,
        CollisionVector b,CollisionVector da,CollisionVector db,double radius,int budget)
    {
        var expected=WalkingGenerationReference.EvaluateLocal(generation,Vector(a),Vector(b),Vector(da),Vector(db),radius,budget);
        var actual=VolumeCollision.CertifyWalkingWholeMotion(generation,a,b,da,db,radius,budget);
        AssertEquivalent(expected,actual);return expected;
    }

    private static void AssertEquivalent(WalkingGenerationReference.Evaluation expected,WalkingWholeMotionCertificateResult actual)
    {
        var status=expected.Status switch
        {
            "AllTrianglesDefaultBoundPlaneOrTemporalComputedNoContactPrefixCertified"=>WalkingCertificateStatus.Proven,
            "Rejected"=>WalkingCertificateStatus.Refused,"Unsupported"=>WalkingCertificateStatus.Unsupported,
            "BudgetExceeded"=>WalkingCertificateStatus.BudgetExhausted,"Invalid"=>WalkingCertificateStatus.Invalid,
            _=>throw new AssertFailedException("Unmapped frozen generation status: "+expected.Status)
        };
        Assert.AreEqual(status,actual.Status,expected.Reason);
        Assert.AreEqual(expected.Charged,actual.Charged);
        Assert.AreEqual(expected.ScanOrdinals,actual.ScanOrdinals);
        Assert.AreEqual(expected.CheckedBounds,actual.CheckedBoundInspections);
        Assert.AreEqual(expected.Planes,actual.PlaneInspections);
        Assert.AreEqual(expected.Supports,actual.SupportInspections);
        Assert.AreEqual(expected.Numeric,actual.NumericUnits);
        Assert.AreEqual(expected.BoundCertified,actual.CheckedBoundCertified);
        Assert.AreEqual(expected.PlaneCertified,actual.PlaneCertified);
        Assert.AreEqual(expected.ComputedCertified,actual.ComputedCertified);
        Assert.AreEqual(expected.NumericAttempts,actual.NumericAttempts);
        Assert.AreEqual(expected.PiecesChecked,actual.PiecesChecked);
        Assert.AreEqual(expected.PiecesCompleted,actual.PiecesCompleted);
        Assert.AreEqual(expected.FirstFailMesh,actual.FirstFailMesh);
        Assert.AreEqual(expected.FirstFailTriangle,actual.FirstFailTriangle);
    }

    private static ReferenceVector Vector(CollisionVector p)=>new(p.X,p.Y,p.Z);
    private static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>
        new(new(a,Vector3.UnitZ,1),new(b,Vector3.UnitZ,1),new(c,Vector3.UnitZ,1));

    private sealed class Fixture:IDisposable
    {
        private readonly VolumeArtifacts artifacts;
        internal VolumeGeneration Generation {get;}
        internal Fixture(bool mismatchSelection=false,bool empty=false,double cellSize=1)
        {
            var source=new VoidSource(cellSize);
            var selection=VolumeStreamingSelection.Select(source.Descriptor,new(0,0,32),new(-1,0,0));
            var store=new PlanetBrickStore(source,(long)selection.Requests.Length*PlanetBrickStore.BrickPayloadBytes,selection.Requests.Length);
            foreach(var request in selection.Requests)Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan=VolumeMeshPlan.TryCreate(store,selection.Requests,1,long.MaxValue);
            Assert.IsNotNull(plan);
            var origin=selection.Minimum.Vertex(0,0,0);
            var shifted=origin with {X=origin.X+32};
            var far=Triangle(new(100,0,0),new(100,1,0),new(100,0,1));
            var near=Triangle(new(32,32,32),new(33,32,32),new(32,33,32));
            artifacts=new(store,plan,empty?[]:
                [new PlanetVolumeMesh(source.Descriptor,origin,1,0,plan.Identity,[far]),
                 new PlanetVolumeMesh(source.Descriptor,shifted,1,0,plan.Identity,[near])]);
            var querySelection=mismatchSelection
                ?VolumeStreamingSelection.Select(source.Descriptor,new(0,0,96),new(-1,0,0)):selection;
            Generation=new(1,VolumeWorkClass.Movement,querySelection,0,1,default,100000,default,source){Artifacts=artifacts};
        }
        public void Dispose()=>artifacts.Dispose();
    }
    private sealed class VoidSource(double cellSize):IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor {get;}=new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),42,1,1,1,new string('a',64),128,cellSize);
        public long SampleDensity(LatticeCoordinate point)=>1;
        public ushort SampleMaterial(LatticeCoordinate point)=>1;
    }
}

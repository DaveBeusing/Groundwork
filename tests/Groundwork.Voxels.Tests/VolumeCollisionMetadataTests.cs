using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionMetadataTests
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),42,1,1,1,new string('a',64),128);

    [TestMethod]
    public void FingerprintsIncludeOrderedExactPositionsNormalsMaterialsAndTransitionsWithoutPublicationIdentity()
    {
        var a = new VolumeVertex(Vector3.Zero,Vector3.UnitZ,1);
        var b = a with { Position=Vector3.UnitX };
        var c = a with { Position=Vector3.UnitY };
        var triangle = new VolumeTriangle(a,b,c);
        var reference = Capture([triangle]);
        Assert.AreEqual(reference.Region.Fingerprint,Capture([triangle], revision:2).Region.Fingerprint);
        Assert.AreNotEqual(reference.Region.Fingerprint,Capture([triangle with { A=a with { Material=2 } }]).Region.Fingerprint);
        Assert.AreNotEqual(reference.Region.Fingerprint,Capture([triangle with { A=a with { Normal=Vector3.UnitY } }]).Region.Fingerprint);
        Assert.AreNotEqual(reference.Region.Fingerprint,Capture([triangle with { B=b with { Position=Vector3.UnitX*2 } }]).Region.Fingerprint);
        Assert.AreNotEqual(reference.Region.Fingerprint,Capture([triangle with { IsTransition=true }]).Region.Fingerprint);
        Assert.AreNotEqual(Capture([triangle,triangle with { IsTransition=true }]).Region.Fingerprint,
            Capture([triangle with { IsTransition=true },triangle]).Region.Fingerprint);
        Assert.AreEqual(new PlanetVector(0,0,0),reference.Region.Minimum);
        Assert.AreEqual(new PlanetVector(1,1,0),reference.Region.Maximum);
        Assert.IsTrue(reference.Valid);
        Assert.IsFalse(Capture([triangle with { C=b }]).Valid);
        Assert.IsFalse(Capture([triangle with { A=a with { Position=new(float.NaN,0,0) } }]).Valid);
        Assert.IsFalse(Capture([triangle with { A=a with { Position=new(float.PositiveInfinity,0,0) } }]).Valid);
    }

    [TestMethod]
    public void MetadataQuotaAccountsForFullAdmittedTriangleCapacityAndEveryOverlappingGeneration()
    {
        const int meshCount=64; const int triangles=100003;
        long bytes=VolumeCollisionMeshMetadata.RequiredBytes(meshCount,(long)triangles*PlanetVolumeMesher.TrianglePayloadBytes);
        long actual=96L+meshCount*(System.Runtime.CompilerServices.Unsafe.SizeOf<VolumeCollisionMeshMetadata>()+2*IntPtr.Size+64)+
            ((triangles+31L)/32+meshCount-1)*System.Runtime.CompilerServices.Unsafe.SizeOf<VolumeCollisionBlock>();
        Assert.IsGreaterThanOrEqualTo(actual,bytes);
        Assert.AreEqual(VolumeQueryStatus.Invalid,default(VolumePhysicsRead).CopyMeshRegions(new VolumePhysicsMeshRegion[64]).Status);
    }

    [TestMethod]
    public void SkippedDistantInvalidTrianglesStillFailAtOriginalBudgetPosition()
    {
        var source = new Source();
        var selection = VolumeStreamingSelection.Select(Descriptor,default,new(1,0,0));
        var store = new PlanetBrickStore(source,(long)selection.Requests.Length*PlanetBrickStore.BrickPayloadBytes,selection.Requests.Length);
        foreach(var request in selection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
        var plan=VolumeMeshPlan.TryCreate(store,selection.Requests,1,long.MaxValue); Assert.IsNotNull(plan);
        var a=new VolumeVertex(new(-1,-1,16),Vector3.UnitZ,1);
        var b=a with { Position=new(1,-1,16) }; var c=a with { Position=new(0,1,16) };
        var triangle=new VolumeTriangle(a,b,c);
        // The distant malformed triangle is outside the requested box, but remains authoritative failure.
        var bad=triangle with { A=a with { Position=new(50,50,50) },B=b with { Position=new(50,50,50) },C=c with { Position=new(50,50,50) } };
        using var artifacts=new VolumeArtifacts(store,plan,[new PlanetVolumeMesh(Descriptor,default,1,0,"plan",[triangle,bad])]);
        var generation=new VolumeGeneration(1,VolumeWorkClass.Movement,selection,0,1,default,100000,default,source) { Artifacts=artifacts };
        var read=new VolumePhysicsRead(generation,default);
        var output=new VolumePhysicsTriangle[4]; var oracle=new VolumePhysicsTriangle[4];
        foreach(int budget in (ReadOnlySpan<int>)[1,2,3])
        {
            var actual=read.CopyTriangles(new(-2,-2,15),new(2,2,17),output,budget);
            Assert.AreEqual(read.CopyTrianglesCore(new(-2,-2,15),new(2,2,17),oracle,budget,true),actual);
            Assert.AreEqual(budget==1?VolumeQueryStatus.BudgetExceeded:VolumeQueryStatus.Invalid,actual.Status);
            Assert.AreEqual(default,output[0]);
        }
        Assert.AreEqual(VolumeQueryStatus.Invalid,read.CopyMeshRegions(new VolumePhysicsMeshRegion[64]).Status);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(4)]
    public void HandedOverMeshesTakeTheirCollisionDataAndRebuiltMeshesDoNot(int workers)
    {
        var source = new Source();
        var selection = VolumeStreamingSelection.Select(Descriptor, default, new(1, 0, 0));
        using var donor = Build(null, null, workers);
        Assert.IsGreaterThan(1, donor.Meshes.Count(static mesh => mesh.Triangles.Length != 0));
        var rebuilt = Array.FindIndex(donor.Meshes, static mesh => mesh.Triangles.Length != 0);
        using var cold = Build(null, null, 1);
        using var warm = Build(donor, rebuilt, workers);
        CollectionAssert.AreEqual(cold.CollisionMetadata, warm.CollisionMetadata);
        Assert.AreEqual(cold.CollisionTriangleCount, warm.CollisionTriangleCount);
        CollectionAssert.AreEqual(cold.CollisionMetadata, donor.CollisionMetadata);
        for (var index = 0; index < cold.Meshes.Length; index++)
        {
            CollectionAssert.AreEqual(cold.CollisionBlocks[index], donor.CollisionBlocks[index]);
            CollectionAssert.AreEqual(cold.CollisionHierarchy[index], donor.CollisionHierarchy[index]);
            CollectionAssert.AreEqual(cold.CollisionBlocks[index], warm.CollisionBlocks[index]);
            CollectionAssert.AreEqual(cold.CollisionHierarchy[index], warm.CollisionHierarchy[index]);
            Assert.AreEqual(index != rebuilt, ReferenceEquals(donor.CollisionBlocks[index], warm.CollisionBlocks[index]));
            Assert.AreEqual(index != rebuilt, ReferenceEquals(donor.CollisionHierarchy[index], warm.CollisionHierarchy[index]));
        }

        VolumeArtifacts Build(VolumeArtifacts? from, int? fresh, int threads)
        {
            var store = new PlanetBrickStore(source, (long)selection.Requests.Length * PlanetBrickStore.BrickPayloadBytes, selection.Requests.Length);
            foreach (var request in selection.Requests)
                Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
            Assert.IsNotNull(plan);
            var meshes = new List<PlanetVolumeMesh>();
            for (var z = 0; z < plan.Depth; z += 2)
            for (var y = 0; y < plan.Height; y += 2)
            for (var x = 0; x < plan.Width; x += 2)
                meshes.Add(from is not null && meshes.Count != fresh
                    ? from.Meshes[meshes.Count].ForPlan(plan)
                    : PlanetVolumeMesher.Build(plan, new(plan.Minimum.X + x, plan.Minimum.Y + y, plan.Minimum.Z + z), long.MaxValue)!);
            return new(store, plan, [.. meshes], from, threads);
        }
    }

    private sealed class Source : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => VolumeCollisionMetadataTests.Descriptor;
        public long SampleDensity(LatticeCoordinate p)=>p.Z-16;
        public ushort SampleMaterial(LatticeCoordinate p)=>1;
    }

    private static VolumeCollisionMeshMetadata Capture(VolumeTriangle[] triangles, ulong revision=1) =>
        VolumeCollisionMeshMetadata.Build(new PlanetVolumeMesh(Descriptor,default,revision,0,"plan",triangles));
}

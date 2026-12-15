using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    [TestMethod]
    public async Task OpticalGroundFogRegistrationRequiresExplicitPreparationAndCopiesWithoutAllocation()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial(); run.Hold(); await run.StreamAt(new(0,128,0),1);
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        using var registration = run.Coordinator.TryRegisterFrame(lease.Info.Generation, run.Coordinator.View,100);
        Assert.IsNotNull(registration);
        var values = new float[18]; Array.Fill(values,123f);
        var before = run.Coordinator.Statistics.Used;
        Assert.IsFalse(registration.TryCopyPreparedGroundFogCoverage(values, out var footprint, out var mask));
        Assert.AreEqual(default,footprint); Assert.AreEqual((ushort)0,mask);
        Assert.AreEqual(before,run.Coordinator.Statistics.Used,"Read must not prepare or charge metadata.");
        CollectionAssert.AreEqual(Enumerable.Repeat(123f,18).ToArray(),values);
        var request = RegistrationFogFootprint(registration.Meshes);
        Assert.IsTrue(registration.TryPrepareGroundFogCoverage(request));
        Assert.AreEqual(before.CpuBytes+1024+4096,run.Coordinator.Statistics.Used.CpuBytes);
        Assert.IsTrue(registration.TryCopyPreparedGroundFogCoverage(values,out footprint,out mask));
        Assert.AreEqual(request,footprint); Assert.AreEqual(ushort.MaxValue,mask);
        for (int i=0;i<16;i++) Assert.IsTrue(float.IsFinite(values[i]));
        Assert.AreEqual(123f,values[16]); Assert.AreEqual(123f,values[17]);
        var expected = (float[])values.Clone();
        Assert.IsFalse(registration.TryCopyPreparedGroundFogCoverage(values.AsSpan(0,15),out _,out mask));
        Assert.AreEqual((ushort)0,mask); CollectionAssert.AreEqual(expected,values);
        Assert.IsFalse(registration.TryPrepareGroundFogCoverage(request with { MaximumU=request.MaximumU+1e-8 }));
        Assert.IsTrue(registration.TryPrepareGroundFogCoverage(request));
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0;i<1024;i++)
            if (!registration.TryCopyPreparedGroundFogCoverage(values,out _,out _)) throw new InvalidOperationException();
        Assert.AreEqual(allocated,GC.GetAllocatedBytesForCurrentThread());
        CollectionAssert.AreEqual(expected,values);
        registration.Dispose();
        Assert.IsFalse(registration.TryCopyPreparedGroundFogCoverage(values,out _,out mask));
        Assert.AreEqual((ushort)0,mask);
        Assert.IsFalse(registration.TryPrepareGroundFogCoverage(request));
        Assert.AreEqual(before.CpuBytes,run.Coordinator.Statistics.Used.CpuBytes);
    }

    [TestMethod]
    public async Task OpticalGroundFogRegistrationRetainsMetadataButNeverCurrentAuthorityAcrossReplacementAndStop()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial(); run.Hold(); await run.StreamAt(new(0,128,0),1);
        using var reader = run.Coordinator.TryRead(); Assert.IsNotNull(reader);
        using var registration = run.Coordinator.TryRegisterFrame(reader.Info.Generation,run.Coordinator.View,100);
        Assert.IsNotNull(registration);
        var request = RegistrationFogFootprint(registration.Meshes);
        Assert.IsTrue(registration.TryPrepareGroundFogCoverage(request));
        var values = new float[16];
        Assert.IsTrue(run.Coordinator.IsCurrentFrame(registration));
        run.Hold(); await run.StreamAt(new(0,160,0),1);
        using var replacement = run.Coordinator.TryRead(); Assert.IsNotNull(replacement);
        using var next = run.Coordinator.TryRegisterFrame(replacement.Info.Generation,run.Coordinator.View,101);
        Assert.IsNotNull(next);
        Assert.IsFalse(registration.Lease.TryCopyPreparedGroundFogCoverage(next.Generation,values,out _,out var mask));
        Assert.AreEqual((ushort)0,mask);
        Assert.IsFalse(registration.Lease.TryPrepareGroundFogCoverage(next.Generation,request));
        Assert.IsFalse(run.Coordinator.IsCurrentFrame(registration));
        Assert.IsTrue(registration.TryCopyPreparedGroundFogCoverage(values,out _,out mask),"Live retained metadata is not current authority.");
        Assert.AreEqual(ushort.MaxValue,mask);
        Assert.IsFalse(next.TryCopyPreparedGroundFogCoverage(values,out _,out _),"New registration has a different lease and no prepared field.");
        run.Coordinator.Stop();
        Assert.IsFalse(run.Coordinator.IsCurrentFrame(next));
        Assert.IsFalse(run.Coordinator.IsCurrentFrame(registration));
        Assert.IsTrue(registration.TryCopyPreparedGroundFogCoverage(values,out _,out _));
        registration.Dispose(); reader.Dispose(); next.Dispose(); replacement.Dispose();
        Assert.IsFalse(registration.TryCopyPreparedGroundFogCoverage(values,out _,out mask));
        Assert.AreEqual((ushort)0,mask);
        Assert.AreEqual(default,run.Coordinator.Statistics.Used,"Stop plus final readers retires all charges.");
    }

    [TestMethod]
    public async Task OpticalGroundFogPreparedLeaseTransfersExactCacheAndReaderChargeToRegistration()
    {
        var density = (PlanetDensityField)CoreField(1);
        using var run = new EditRun(density:density);
        var view = run.Coordinator.View;
        var authority = run.Coordinator.TryBindRenderer(view.RendererEpoch); Assert.IsNotNull(authority);
        Assert.IsTrue(run.Coordinator.ConfirmMask(view,authority,1));
        var selection = VolumeStreamingSelection.Select(density.Descriptor,new(0,128,0),new(-1,0,0));
        const long meshBytes=8_000_000;
        var resources = new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(selection,meshBytes)+256*64L+4096,
            0,0,0,1,1,1,64,1);
        Assert.AreEqual(VolumeAdmission.Accepted,run.Coordinator.TryStage(VolumeWorkClass.Movement,selection,
            0,1,meshBytes,resources,density,out var work)); Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute());
            using var donor = run.Coordinator.TryAcquirePreparedGeometry(authority,work.Generation,out _,out _);
            Assert.IsNotNull(donor);
            var generation=FogGeneration(donor);
            var request=RegistrationFogFootprint(donor.Meshes);
            var unprepared=run.Coordinator.Statistics.Used;
            Assert.IsFalse(VolumeOpticalCoverage.TryCreate(generation,out _));
            Assert.IsFalse(donor.TryGetOpticalCoverage(out _));
            Assert.IsTrue(donor.TryPrepareGroundFogCoverage(request));
            Assert.AreEqual(unprepared.CpuBytes+1024+4096,run.Coordinator.Statistics.Used.CpuBytes);
            Assert.IsFalse(donor.TryGetOpticalCoverage(out _),"Prepared geometry must not expose uncommitted optical coverage.");
            Assert.IsNull(run.Coordinator.TryRegisterPreparedFrame(authority,donor,2));
            var expected=new float[16];
            Assert.IsTrue(donor.TryCopyPreparedGroundFogCoverage(generation,expected,out _,out var expectedMask));
            Assert.AreEqual(ushort.MaxValue,expectedMask);
            Assert.IsTrue(run.Coordinator.ConfirmPreparedGeometry(authority,donor.Info));
            await run.Begin();
            var tick=run.World.Publication.Committed.Read().Stamp.Tick;
            var candidates=await CoreRuntimeFixture.SealAsync(run.World,tick,BarrierKind.CommitResults);
            var prepared=run.Coordinator.TryPreparePublication(work.Generation,candidates,[],null,authority);
            Assert.IsNotNull(prepared); run.FinalizeTerrain(prepared,work.Generation);
            var before=run.Coordinator.Statistics.Used;
            Assert.IsTrue(donor.TryGetOpticalCoverage(out var committedCoverage));
            Assert.IsNotNull(committedCoverage);
            Assert.IsTrue(donor.TryPrepareGroundFogCoverage(request));
            var committedHeights=new float[16];
            Assert.IsTrue(donor.TryCopyPreparedGroundFogCoverage(generation,committedHeights,out _,out var committedMask));
            CollectionAssert.AreEqual(expected,committedHeights);
            Assert.AreEqual(expectedMask,committedMask);
            Assert.AreEqual(before,run.Coordinator.Statistics.Used,"Commit and repeat preparation must reuse the charged immutable cache.");
            int readers=run.Coordinator.Statistics.Readers;
            using var registration=run.Coordinator.TryRegisterPreparedFrame(authority,donor,2);
            Assert.IsNotNull(registration);
            Assert.AreEqual(before,run.Coordinator.Statistics.Used);
            Assert.AreEqual(readers,run.Coordinator.Statistics.Readers);
            var actual=new float[16];
            Assert.IsFalse(donor.TryCopyPreparedGroundFogCoverage(generation,actual,out _,out var mask));
            Assert.AreEqual((ushort)0,mask);
            Assert.IsFalse(donor.TryPrepareGroundFogCoverage(generation,request));
            donor.Dispose();
            Assert.IsTrue(registration.TryCopyPreparedGroundFogCoverage(actual,out var footprint,out mask));
            Assert.AreEqual(request,footprint); Assert.AreEqual(expectedMask,mask);
            CollectionAssert.AreEqual(expected,actual);
            Assert.IsTrue(run.Coordinator.IsCurrentFrame(registration));
            registration.Dispose();
            Assert.IsFalse(registration.TryCopyPreparedGroundFogCoverage(actual,out _,out _));
            Assert.AreEqual(readers-1,run.Coordinator.Statistics.Readers);
            Assert.AreEqual(before.CpuBytes-1024-4096,run.Coordinator.Statistics.Used.CpuBytes);
        }
        run.Coordinator.Stop();
        Assert.AreEqual(default,run.Coordinator.Statistics.Used);
    }

    [TestMethod]
    public void OpticalGroundFogUncommittedCandidateStopRetainsNoAuthorityAndReleasesAllCharges()
    {
        var density=(PlanetDensityField)CoreField(1);
        using var run=new EditRun(density:density);
        var view=run.Coordinator.View;
        var authority=run.Coordinator.TryBindRenderer(view.RendererEpoch); Assert.IsNotNull(authority);
        Assert.IsTrue(run.Coordinator.ConfirmMask(view,authority,1));
        var selection=VolumeStreamingSelection.Select(density.Descriptor,new(0,128,0),new(-1,0,0));
        const long meshBytes=8_000_000;
        var resources=new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(selection,meshBytes)+256*64L+4096,
            0,0,0,1,1,1,64,1);
        Assert.AreEqual(VolumeAdmission.Accepted,run.Coordinator.TryStage(VolumeWorkClass.Movement,selection,
            0,1,meshBytes,resources,density,out var work)); Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute());
            using var donor=run.Coordinator.TryAcquirePreparedGeometry(authority,work.Generation,out _,out _);
            Assert.IsNotNull(donor);
            var generation=FogGeneration(donor);
            var request=RegistrationFogFootprint(donor.Meshes);
            var before=run.Coordinator.Statistics.Used;
            Assert.IsTrue(donor.TryPrepareGroundFogCoverage(request));
            Assert.AreEqual(before.CpuBytes+1024+4096,run.Coordinator.Statistics.Used.CpuBytes,
                "Only retained metadata remains charged after scratch preparation finishes.");
            Assert.IsFalse(donor.TryGetOpticalCoverage(out _));
            Assert.IsFalse(VolumeOpticalCoverage.TryCreate(generation,out _));
            Assert.IsNull(run.Coordinator.TryRegisterPreparedFrame(authority,donor,2));
            run.Coordinator.Stop();
            Assert.IsFalse(donor.TryGetOpticalCoverage(out _));
            Assert.IsNull(run.Coordinator.TryRegisterPreparedFrame(authority,donor,2));
            donor.Dispose();
            Assert.IsFalse(donor.TryPrepareGroundFogCoverage(request));
            Assert.AreEqual(0,run.Coordinator.Statistics.Readers);
            Assert.AreEqual(default,run.Coordinator.Statistics.Used,"Aborted candidate plus final lease disposal retires every charge.");
        }
    }

    private static NorthGroundFogFootprint RegistrationFogFootprint(ReadOnlySpan<PlanetVolumeMesh> meshes)
    {
        foreach (var mesh in meshes)
        foreach (var triangle in mesh.Triangles)
        {
            double x=mesh.Origin.X+((double)triangle.A.Position.X+triangle.B.Position.X+triangle.C.Position.X)/3;
            double y=mesh.Origin.Y+((double)triangle.A.Position.Y+triangle.B.Position.Y+triangle.C.Position.Y)/3;
            double z=mesh.Origin.Z+((double)triangle.A.Position.Z+triangle.B.Position.Z+triangle.C.Position.Z)/3;
            if (y<125 || Math.Abs(x)>20 || Math.Abs(z)>20) continue;
            return new(x/y-1e-8,x/y+1e-8,z/y-1e-8,z/y+1e-8,120);
        }
        throw new InvalidOperationException("Genuine north terrain triangle required.");
    }
}

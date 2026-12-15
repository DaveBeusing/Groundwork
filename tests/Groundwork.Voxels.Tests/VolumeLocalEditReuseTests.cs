using System.Diagnostics;
using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

// Portable screening of existing private-donor reuse; no runtime activation or GPU metric.
public sealed partial class VolumeEditTests
{
    [TestMethod]
    [DataRow(9)]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(31)]
    [DataRow(32)]
    public async Task LocalEditReuseSequenceMatchesCompleteRebuildAndPublishedCollision(int x)
    {
        var cold = await LocalEditSequence(x, false);
        var reused = await LocalEditSequence(x, true);
        for (int step = 0; step < cold.Length; step++)
        {
            var a = cold[step]; var b = reused[step];
            VolumeReuseAssertions.SameGeometry(a.Profile, b.Profile);
            Assert.AreEqual(a.Identity, b.Identity);
            CollectionAssert.AreEqual(a.Overlay, b.Overlay);
            Assert.AreEqual(a.RayStatus, b.RayStatus);
            CollectionAssert.AreEqual(a.Hits, b.Hits);
            Assert.IsFalse(a.Profile.Bricks.ToArray().Any(v => v.Reused));
            Assert.IsTrue(b.Profile.Bricks.ToArray().Any(v => v.Reused));
            Assert.IsLessThanOrEqualTo(a.RebuiltTriangleBytes, b.RebuiltTriangleBytes);
            // This output is a single diagnostic sample, never a p95/p99 or GPU-upload claim.
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
                x, step, coldTicks=a.Ticks, reuseTicks=b.Ticks, donorTicks=b.DonorTicks,
                coldThreadBytes=a.ThreadBytes, reuseThreadBytes=b.ThreadBytes,
                coldRebuiltTriangleBytes=a.RebuiltTriangleBytes, reuseRebuiltTriangleBytes=b.RebuiltTriangleBytes,
                rebuiltBricks=b.Profile.Bricks.ToArray().Count(v=>!v.Reused),
                reusedMeshes=b.Profile.Meshes.ToArray().Count(v=>v.Reused),
                scope="portable exact-parity screening; donor cost separate; no native upload/hold-time qualification"
            }));
        }
        // Opposite stamps are not exact undo at natural zero density. Reversion is
        // tested by reopening the captured baseline overlay, preserving its revision.
        using var baseline = new EditRun();
        await baseline.BuildInitial();
        using var original = baseline.Coordinator.TryRead();
        Assert.IsNotNull(original);
        var baselineBytes = Overlay(original);
        using var restored = new EditRun(restored: baselineBytes, restoredRevision: 4);
        await restored.BuildInitial();
        using var reopened = restored.Coordinator.TryRead();
        Assert.IsNotNull(reopened);
        CollectionAssert.AreEqual(baselineBytes, Overlay(reopened));
        Assert.AreEqual(4UL, reopened.Info.TerrainRevision);
        var beforeHits = new VolumeRayHit[8]; var afterHits = new VolumeRayHit[8];
        var before = original.Raycast(new(x,10,16),new(x,10,4),beforeHits);
        var after = reopened.Raycast(new(x,10,16),new(x,10,4),afterHits);
        Assert.AreEqual(before.Status,after.Status);
        CollectionAssert.AreEqual(beforeHits[..before.Count],afterHits[..after.Count]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LocalEditReuseGeologySequenceMatchesCompleteRebuild(bool connected)
    {
        var flat=new PlanetLandformRecipe(61,0,0,new(17,0),new(11,0),new(5,0),13,7,19);
        var recipe=new PlanetGeologyRecipe(flat,12,100,19,0,7,0,8,112,65536,0,21,22,23,24);
        var relief=new PlanetConnectedRecipe(recipe,2,512,384,256,128);
        var descriptor=new PlanetDescriptor(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),42,connected ? 3u : 2u,1,2,
            connected ? relief.ParameterSha256 : recipe.ParameterSha256,128);
        var field=connected ? PlanetTerrainGenerator.CreateConnected(descriptor,relief) : new PlanetGeologyField(descriptor,recipe);
        var cold=await LocalEditSequence(63,false,field);
        var reuse=await LocalEditSequence(63,true,field);
        for(int step=0;step<cold.Length;step++)
        {
            VolumeReuseAssertions.SameGeometry(cold[step].Profile,reuse[step].Profile);
            CollectionAssert.AreEqual(cold[step].Overlay,reuse[step].Overlay);
            Assert.AreEqual(cold[step].Identity,reuse[step].Identity);
            Assert.AreEqual(cold[step].RayStatus,reuse[step].RayStatus);
            CollectionAssert.AreEqual(cold[step].Hits,reuse[step].Hits);
            Assert.IsLessThanOrEqualTo(cold[step].RebuiltTriangleBytes,reuse[step].RebuiltTriangleBytes);
        }
    }

    [TestMethod]
    public async Task LocalEditReuseHasNonemptyLodAndTransitionWitness()
    {
        var reused=await LocalEditSequence(31,true);
        Assert.IsTrue(reused.Any(sample=>sample.MixedLod && sample.Transitions),
            "The boundary fixture must actually retain mixed LODs and nonempty Transvoxel geometry.");
    }

    private static bool HasTransitions(VolumeStreamingLease lease)
    {
        foreach(var mesh in lease.Meshes)
            foreach(var triangle in mesh.Triangles)
                if(triangle.IsTransition)return true;
        return false;
    }

    private static async Task<LocalEditSample[]> LocalEditSequence(int x, bool reuse, PlanetGeologyField? geology=null)
    {
        using var run = new EditRun(geology:geology);
        await run.BuildInitial();
        var samples = new LocalEditSample[3];
        for (int step=0; step<samples.Length; step++)
        {
            ulong revision=(ulong)step+1;
            var begin=await run.OpenTick();
            var operation=step==1 ? VolumeBrushOperation.Remove : VolumeBrushOperation.Add;
            var minimum=geology is null ? new LatticeCoordinate(x,9,8) : new LatticeCoordinate(x,32,31);
            var maximum=geology is null ? new LatticeCoordinate(x,11,9) : new LatticeCoordinate(x+1,33,32);
            var brush=new VolumeBrushIntent(begin.Tick,1,revision,minimum,maximum,operation,
                operation==VolumeBrushOperation.Add ? (geology is null ? (ushort)11 : (ushort)21) : (ushort)0);
            Assert.AreEqual(VolumeAdmission.Accepted,run.Coordinator.SealEditTick(begin.Tick,run.Selection.Descriptor,[brush]));
            run.Hold();
            VolumeStreamingWork? donor=null;
            long donorTicks=0;
            try
            {
                if(reuse)
                {
                    Assert.AreEqual(VolumeAdmission.Accepted,run.StageAheadRecovery(out donor,revision));
                    Assert.IsNotNull(donor);
                    long donorStart=Stopwatch.GetTimestamp();
                    Assert.IsTrue(donor.ExecuteDetailedProfiled(out _));
                    donorTicks=Stopwatch.GetTimestamp()-donorStart;
                }
                Assert.AreEqual(VolumeAdmission.Accepted,run.Stage(brush,out var edit));
                Assert.IsNotNull(edit);
                using(edit)
                {
                    long bytes=GC.GetAllocatedBytesForCurrentThread();
                    long start=Stopwatch.GetTimestamp();
                    VolumeStreamingWorkDetailedProfile profile;
                    bool success=donor is null ? edit.ExecuteDetailedProfiled(out profile) : edit.ExecuteDetailedProfiled(donor,out profile);
                    long ticks=Stopwatch.GetTimestamp()-start;
                    bytes=GC.GetAllocatedBytesForCurrentThread()-bytes;
                    Assert.IsTrue(success);
                    if(donor is not null) Assert.AreEqual(donor.Generation,profile.ReuseSourceGeneration);
                    donor?.Dispose(); donor=null;
                    await run.Commit(edit,edit:true);
                    using var lease=run.Coordinator.TryRead();
                    Assert.IsNotNull(lease);
                    Assert.AreEqual(revision+1,lease.Info.TerrainRevision);
                    Assert.IsTrue(lease.Meshes.ToArray().All(m=>m.PlanIdentity==lease.Info.PlanIdentity && m.TerrainRevision==lease.Info.TerrainRevision));
                    var hits=new VolumeRayHit[8];
                    double rayY=geology is null ? 10 : 32.5;
                    var ray=lease.Raycast(new(x,rayY,geology is null ? 16 : 40),new(x,rayY,geology is null ? 4 : 16),hits);
                    if(operation==VolumeBrushOperation.Add)
                    {
                        Assert.AreEqual(VolumeQueryStatus.Contact,ray.Status,"Add requires an actual published collision witness.");
                        Assert.IsTrue(hits[..ray.Count].Any(hit=>hit.Material==brush.Material &&
                            hit.Position.X>=minimum.X-1 && hit.Position.X<=maximum.X+1 &&
                            hit.Position.Y>=minimum.Y-1 && hit.Position.Y<=maximum.Y+1 &&
                            hit.Position.Z>=minimum.Z-1 && hit.Position.Z<=maximum.Z+1),
                            "No published hit with edited material and a position in the brush dependency neighborhood.");
                    }
                    samples[step]=new(profile,lease.Info.PlanIdentity,Overlay(lease),ray.Status,hits[..ray.Count],
                        profile.Meshes.ToArray().Where(m=>!m.Reused).Sum(m=>(long)m.TriangleCount*PlanetVolumeMesher.TrianglePayloadBytes),ticks,donorTicks,bytes,
                        lease.Meshes.ToArray().Any(mesh=>mesh.LodMask!=0) && lease.Meshes.ToArray().Any(mesh=>mesh.LodMask!=255),
                        HasTransitions(lease));
                }
            }
            finally { donor?.Dispose(); }
        }
        return samples;
    }

    private sealed record LocalEditSample(VolumeStreamingWorkDetailedProfile Profile,string Identity,byte[] Overlay,
        VolumeQueryStatus RayStatus,VolumeRayHit[] Hits,long RebuiltTriangleBytes,long Ticks,long DonorTicks,long ThreadBytes,bool MixedLod,bool Transitions);
}

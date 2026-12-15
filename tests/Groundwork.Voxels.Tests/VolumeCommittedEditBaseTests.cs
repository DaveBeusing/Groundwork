using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    [TestMethod]
    public async Task CommittedEditBaseReusesWithoutPrivateDonorAndMatchesFullPublication()
    {
        var cold = await CommittedBaseSequence(false);
        var reused = await CommittedBaseSequence(true);
        for (var index = 0; index < cold.Length; index++)
        {
            VolumeReuseAssertions.SameGeometry(cold[index].Profile, reused[index].Profile);
            CollectionAssert.AreEqual(cold[index].Overlay, reused[index].Overlay);
            CollectionAssert.AreEqual(cold[index].Hits, reused[index].Hits);
            Assert.AreEqual(cold[index].Status, reused[index].Status);
            Assert.AreEqual(cold[index].Identity, reused[index].Identity);
            Assert.IsFalse(cold[index].Profile.Bricks.ToArray().Any(v => v.Reused));
            Assert.IsTrue(reused[index].Profile.Bricks.ToArray().Any(v => v.Reused));
            Assert.IsTrue(reused[index].Profile.Meshes.ToArray().Any(v => v.Reused));
        }
    }

    [TestMethod]
    public async Task CommittedEditBaseReaderRefusalFallsBackToCompleteBuild()
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var brush = await StageCommittedBaseEdit(run);
        var leases = new List<VolumeStreamingLease>();
        try
        {
            while (run.Coordinator.TryRead() is { } lease) leases.Add(lease);
            Assert.IsTrue(leases.Count > 0);
            Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(brush, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.ExecuteDetailedProfiledReusingCommittedEditBase(out var profile));
                Assert.AreEqual(0UL, profile.ReuseSourceGeneration);
                Assert.IsFalse(profile.Bricks.ToArray().Any(v => v.Reused));
                Assert.IsFalse(profile.Meshes.ToArray().Any(v => v.Reused));
                Assert.AreEqual(leases.Count, run.Coordinator.Statistics.Readers);
                foreach (var lease in leases) lease.Dispose();
                leases.Clear();
                await run.Commit(work, edit: true);
                using var published = run.Coordinator.TryRead();
                Assert.IsNotNull(published);
                Assert.AreEqual(2UL, published.Info.TerrainRevision);
            }
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CommittedEditBaseCannotAdoptStoppedOrSupersededWork(bool stop)
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var brush = await StageCommittedBaseEdit(run);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(brush, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            if (stop) run.Coordinator.Stop(); else run.Hold();
            Assert.IsFalse(work.ExecuteDetailedProfiledReusingCommittedEditBase(out var profile));
            Assert.AreEqual(0UL, profile.ReuseSourceGeneration);
            Assert.AreEqual(0, run.Coordinator.Statistics.Readers);
        }
    }

    private static async Task<VolumeBrushIntent> StageCommittedBaseEdit(EditRun run, ulong revision = 1,
        VolumeBrushOperation operation = VolumeBrushOperation.Add)
    {
        var begin = await run.OpenTick();
        var brush = new VolumeBrushIntent(begin.Tick, 1, revision, new(9,9,8), new(9,11,9), operation,
            operation == VolumeBrushOperation.Add ? (ushort)11 : (ushort)0);
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Selection.Descriptor, [brush]));
        run.Hold();
        return brush;
    }

    private static async Task<CommittedBaseSample[]> CommittedBaseSequence(bool reuse)
    {
        using var run = new EditRun();
        await run.BuildInitial();
        var samples = new CommittedBaseSample[3];
        for (int step = 0; step < samples.Length; step++)
        {
            ulong source;
            using (var before = run.Coordinator.TryRead())
            {
                Assert.IsNotNull(before);
                source = before.Info.Generation;
            }
            var operation = step == 1 ? VolumeBrushOperation.Remove : VolumeBrushOperation.Add;
            var brush = await StageCommittedBaseEdit(run, (ulong)step + 1, operation);
            Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(brush, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                VolumeStreamingWorkDetailedProfile profile;
                Assert.IsTrue(reuse ? work.ExecuteDetailedProfiledReusingCommittedEditBase(out profile)
                    : work.ExecuteDetailedProfiled(out profile));
                Assert.AreEqual(reuse ? source : 0UL, profile.ReuseSourceGeneration);
                Assert.IsFalse(profile.ReusedMeshPlan);
                Assert.AreEqual(0, run.Coordinator.Statistics.Readers);
                Assert.IsTrue(run.Coordinator.Statistics.MovementHeld);
                await run.Commit(work, edit: true);
                using var lease = run.Coordinator.TryRead();
                Assert.IsNotNull(lease);
                Assert.AreEqual((ulong)step + 2, lease.Info.TerrainRevision);
                var hits = new VolumeRayHit[8];
                var ray = lease.Raycast(new(9,10,16), new(9,10,4), hits);
                if (operation == VolumeBrushOperation.Add)
                {
                    Assert.AreEqual(VolumeQueryStatus.Contact, ray.Status);
                    Assert.IsTrue(hits[..ray.Count].Any(v => v.Material == 11));
                }
                samples[step] = new(profile, Overlay(lease), hits[..ray.Count], ray.Status, lease.Info.PlanIdentity);
            }
        }
        return samples;
    }

    private sealed record CommittedBaseSample(VolumeStreamingWorkDetailedProfile Profile, byte[] Overlay,
        VolumeRayHit[] Hits, VolumeQueryStatus Status, string Identity);
}

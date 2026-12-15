using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    // Explicit diagnostic entrypoint only: never discovered as a test or activated by the game.
    public static async Task RunCommittedEditBaseCostPilot(string outputDirectory, CancellationToken cancellationToken)
    {
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory))
            throw new IOException("Fresh pilot output required.");
        Directory.CreateDirectory(outputDirectory);
        var warmFull = await CostArm(false, false, cancellationToken);
        var warmReuse = await CostArm(true, false, cancellationToken);
        SameCostWitnesses(warmFull, warmReuse);
        var pairs = new List<CostPair>();
        for (int pair = 0; pair < 4; pair++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var firstReuse = (pair & 1) != 0;
            var first = await CostArm(firstReuse, true, cancellationToken);
            var second = await CostArm(!firstReuse, true, cancellationToken);
            var full = firstReuse ? second : first;
            var reuse = firstReuse ? first : second;
            pairs.Add(new(pair, firstReuse ? "B/A" : "A/B", full, reuse));
            File.WriteAllText(Path.Combine(outputDirectory, "raw-pairs.json"), JsonSerializer.Serialize(pairs));
        }
        var fullCpu = pairs.Select(v => v.Full.EditTotal.CpuTicks).ToArray();
        var reuseCpu = pairs.Select(v => v.Reuse.EditTotal.CpuTicks).ToArray();
        var fullWall = pairs.Select(v => v.Full.EditTotal.WallTicks).ToArray();
        var reuseWall = pairs.Select(v => v.Reuse.EditTotal.WallTicks).ToArray();
        File.WriteAllText(Path.Combine(outputDirectory, "result.json"), JsonSerializer.Serialize(new {
            status = "COMPLETED", measuredPairs = 4, unmeasuredWarmupPairs = 1,
            scope = "Portable CPU publication with fake frame acknowledgement; native GPU upload UNKNOWN and unchanged whole-window path; no p95/p99 or combined 30% qualification",
            proofScope = "Geometry, overlay and hit parity observed only in the separate unmeasured warmup pair; measured arms collect no geometry fingerprints",
            warmupFullWitnesses = warmFull.Witnesses, warmupReuseWitnesses = warmReuse.Witnesses,
            clockFrequency = Stopwatch.Frequency, cpuTickFrequency = TimeSpan.TicksPerSecond,
            allocationScope = "GC.GetTotalAllocatedBytes process-wide bookends; no detailed profiling or observer subtraction",
            fullCpu, reuseCpu, fullWall, reuseWall,
            fullCpuSummary = CostSummary(fullCpu), reuseCpuSummary = CostSummary(reuseCpu),
            fullWallSummary = CostSummary(fullWall), reuseWallSummary = CostSummary(reuseWall), pairs
        }));
    }

    private static async Task<CostArmResult> CostArm(bool reuse, bool measure, CancellationToken cancellationToken)
    {
        using var process = Process.GetCurrentProcess();
        CostStamp Stamp()
        {
            if (!measure) return default;
            process.Refresh();
            return new(Stopwatch.GetTimestamp(), process.TotalProcessorTime.Ticks, GC.GetTotalAllocatedBytes(true));
        }
        var baselineStart = Stamp();
        var run = new EditRun();
        var steps = new List<CostDelta>();
        var witnesses = new List<CostWitness>();
        CostDelta baseline = default, cleanup;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await run.BuildInitial();
            var begin = await run.OpenTick();
            baseline = CostDifference(baselineStart, Stamp());
            for (int step = 0; step < 3; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var start = Stamp();
                var operation = step == 1 ? VolumeBrushOperation.Remove : VolumeBrushOperation.Add;
                var brush = new VolumeBrushIntent(begin.Tick, 1, (ulong)step + 1,
                    new(9,9,8), new(9,11,9), operation,
                    operation == VolumeBrushOperation.Add ? (ushort)11 : (ushort)0);
                Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.SealEditTick(begin.Tick, run.Selection.Descriptor, [brush]));
                run.Hold();
                Assert.AreEqual(VolumeAdmission.Accepted, run.Stage(brush, out var work));
                Assert.IsNotNull(work);
                using (work)
                {
                    Assert.IsTrue(reuse ? work.ExecuteReusingCommittedEditBase(cancellationToken) : work.Execute(cancellationToken));
                    await run.Commit(work, edit: true);
                }
                begin = await run.OpenTick(); // Fake provider ack plus real Core next-BeginTick admission.
                Assert.IsFalse(run.Coordinator.Statistics.MovementHeld);
                Assert.AreEqual(0, run.Coordinator.Statistics.Readers);
                while (run.Coordinator.TryReadEvent(out _)) { }
                steps.Add(CostDifference(start, Stamp()));
                if (!measure) witnesses.Add(CaptureCostWitness(run, operation)); // Unmeasured warmup only.
            }
        }
        finally
        {
            var cleanupStart = Stamp();
            run.Dispose(); // Includes retirement/release, not an uncharged retained donor.
            cleanup = CostDifference(cleanupStart, Stamp());
        }
        var editTotal = new CostDelta(steps.Sum(v => v.WallTicks) + cleanup.WallTicks,
            steps.Sum(v => v.CpuTicks) + cleanup.CpuTicks, steps.Sum(v => v.AllocatedBytes) + cleanup.AllocatedBytes);
        return new(reuse, baseline, steps.ToArray(), cleanup, editTotal,
            new(baseline.WallTicks + editTotal.WallTicks, baseline.CpuTicks + editTotal.CpuTicks,
                baseline.AllocatedBytes + editTotal.AllocatedBytes), witnesses.ToArray());
    }

    private static CostWitness CaptureCostWitness(EditRun run, VolumeBrushOperation operation)
    {
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var options = new JsonSerializerOptions { IncludeFields = true };
        foreach (var mesh in lease.Meshes)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(mesh.Triangles.ToArray(), options);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        var hits = new VolumeRayHit[8];
        var ray = lease.Raycast(new(9,10,16), new(9,10,4), hits);
        if (operation == VolumeBrushOperation.Add)
        {
            Assert.AreEqual(VolumeQueryStatus.Contact, ray.Status);
            Assert.IsTrue(hits[..ray.Count].Any(v => v.Material == 11));
        }
        return new(lease.Info.TerrainRevision, lease.Info.PlanIdentity, Convert.ToHexString(hash.GetHashAndReset()),
            Convert.ToHexString(SHA256.HashData(Overlay(lease))), ray.Status,
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(hits[..ray.Count], options))));
    }

    private static void SameCostWitnesses(CostArmResult full, CostArmResult reuse)
    {
        Assert.AreEqual(3, full.Witnesses.Length);
        Assert.AreEqual(3, reuse.Witnesses.Length);
        CollectionAssert.AreEqual(full.Witnesses, reuse.Witnesses);
    }
    private static CostDelta CostDifference(CostStamp before, CostStamp after) =>
        new(after.WallTicks - before.WallTicks, after.CpuTicks - before.CpuTicks, after.AllocatedBytes - before.AllocatedBytes);
    private static object CostSummary(long[] values)
    {
        var ordered = values.Order().ToArray();
        return new { minimum = ordered[0], median = ordered[1] / 2d + ordered[2] / 2d, maximum = ordered[3] };
    }
    private readonly record struct CostStamp(long WallTicks, long CpuTicks, long AllocatedBytes);
    private readonly record struct CostDelta(long WallTicks, long CpuTicks, long AllocatedBytes);
    private sealed record CostWitness(ulong Revision, string PlanIdentity, string GeometryHash, string OverlayHash,
        VolumeQueryStatus RayStatus, string HitHash);
    private sealed record CostArmResult(bool Reuse, CostDelta Baseline, CostDelta[] Steps, CostDelta Cleanup,
        CostDelta EditTotal, CostDelta BaselineInclusiveTotal, CostWitness[] Witnesses);
    private sealed record CostPair(int Pair, string Order, CostArmResult Full, CostArmResult Reuse);
}

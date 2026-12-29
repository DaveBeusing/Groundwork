namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    private static async Task<EditRun> UnionNorthRun()
    {
        var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        try { await run.BuildInitial(); run.Hold(); await run.StreamAt(new(0, 128, 0), 1); return run; }
        catch { run.Dispose(); throw; }
    }

    [TestMethod]
    public async Task OpticalGroundFogUnionRealNorthProducesCoarseCoverageAndRetiresScratch()
    {
        using var run = await UnionNorthRun();
        long baseBytes = run.Coordinator.Statistics.Used.CpuBytes;
        using (var lease = run.Coordinator.TryRead())
        {
            Assert.IsNotNull(lease);
            Assert.IsTrue(lease.TryGetOpticalCoverage(out _));
            long before = run.Coordinator.Statistics.Used.CpuBytes;
            int triangles = UnionTriangleCount(lease);
            long scratch = GroundFogTriangleUnion.ScratchBytes(triangles);
            var footprint = new NorthGroundFogFootprint(-.02, .02, -.02, .02, 120);
            Assert.IsTrue(lease.TryGetGroundFogCoverage(footprint, out var proof));
            Assert.IsNotNull(proof);
            var generation = FogGeneration(lease); var raw = new double[16]; var rounded = new float[16];
            Assert.IsTrue(proof.TryExportCoarse(generation, raw, rounded, out var actual, out var mask));
            int fine = 0;
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++) if (proof.TryGetUpperAltitude(generation, x, y, out _)) fine++;
            Console.WriteLine($"ACTUAL UNION NORTH Y128/5.12m: triangles={triangles}; scratchBytes={scratch}; fine={fine}/256; coarse={System.Numerics.BitOperations.PopCount(mask)}/16; mask=0x{mask:X4}; retainedDelta={run.Coordinator.Statistics.Used.CpuBytes - before}B.");
            Assert.AreEqual(footprint, actual);
            Assert.AreNotEqual((ushort)0, mask, "The genuine several-meter footprint must now yield usable geometric coarse cells; do not loosen bounds if zero.");
            VerifyRealCoarseChildren(proof, generation, raw, rounded, mask);
            Assert.AreEqual(before + 4096, run.Coordinator.Statistics.Used.CpuBytes, "Scratch must retire before returning the retained proof.");
            Assert.IsGreaterThanOrEqualTo(before + 4096 + scratch, run.Coordinator.Statistics.Peak.CpuBytes);
        }
        Assert.AreEqual(baseBytes, run.Coordinator.Statistics.Used.CpuBytes, "Lease disposal releases both retained metadata charges.");
    }

    // Recorded with the exhaustive scan of every triangle against every cell. The footprint only selects
    // which triangles matter, so any faster selection must reproduce each height, proof bit and visit.
    [TestMethod]
    [DataRow(0d, 0d, .02, 120d, "06700fa8 True 1234 060535b9")]
    [DataRow(.031, -.017, .02, 120d, "1e16b071 True 1105 af961376")]
    [DataRow(-.05, .04, .004, 124d, "1de2e7be True 578 af961376")]
    [DataRow(0d, 0d, .3, 110d, "373a239f True 24024 5e125a74")]
    [DataRow(.01, .02, .00002, 120d, "d177fbc4 True 512 af961376")]
    [DataRow(.5, .5, .02, 120d, "56203d51 True 893 af961376")]
    public async Task OpticalGroundFogSelectionMatchesTheExhaustiveScan(double u, double v, double half, double minimumRadius,
        string expected)
    {
        using var run = await UnionNorthRun();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        var footprint = new NorthGroundFogFootprint(u - half, u + half, v - half, v + half, minimumRadius);
        var generation = FogGeneration(lease);
        var proof = "none";
        if (lease.TryGetGroundFogCoverage(footprint, out var coverage) && coverage is not null)
        {
            var heights = new double[256];
            for (int index = 0; index < heights.Length; index++)
                heights[index] = coverage.TryGetUpperAltitude(generation, index % 16, index / 16, out var altitude) ? altitude : double.NaN;
            proof = Digest<double>(heights);
        }

        int triangles = UnionTriangleCount(lease);
        var cellSize = lease.Meshes[0].Descriptor.CellSizeMeters;
        var words = new uint[8];
        var covered = GroundFogTriangleUnion.TryCover(lease.Meshes, footprint, cellSize, words,
            new GroundFogTriangleUnion.BoundaryEdge[triangles * 3], VolumeGroundFogCoverage.MaximumVisits, out var visits);
        Assert.AreEqual(expected, $"{proof} {covered} {visits} {Digest<uint>(words)}");
        // The budget still counts exactly the overlapped cells and fails closed one visit short.
        if (covered && visits > 0)
        {
            Assert.IsTrue(GroundFogTriangleUnion.TryCover(lease.Meshes, footprint, cellSize, words,
                new GroundFogTriangleUnion.BoundaryEdge[triangles * 3], visits, out _));
            Assert.IsFalse(GroundFogTriangleUnion.TryCover(lease.Meshes, footprint, cellSize, words,
                new GroundFogTriangleUnion.BoundaryEdge[triangles * 3], visits - 1, out _));
        }

        static string Digest<T>(T[] values) where T : struct => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan())))[..8];
    }

    [TestMethod]
    public async Task OpticalGroundFogUnionQuotaRefusalPreservesGenuineSparseTriangleProof()
    {
        using var run = await UnionNorthRun();
        long baseBytes = run.Coordinator.Statistics.Used.CpuBytes;
        using (var lease = run.Coordinator.TryRead())
        {
            Assert.IsNotNull(lease); Assert.IsTrue(lease.TryGetOpticalCoverage(out _));
            var generation = FogGeneration(lease);
            var footprint = UnionTinyRealFootprint(lease);
            long before = run.Coordinator.Statistics.Used.CpuBytes;
            int reservations = 0;
            try
            {
                while (reservations < 65536 && run.Coordinator.TryChargeGroundFogMetadata(generation)) reservations++;
                Assert.IsLessThan(65536, reservations); Assert.IsGreaterThan(0, reservations);
                run.Coordinator.ReleaseGroundFogMetadata(); reservations--;
                long metadataOnlyCredit = run.Coordinator.Statistics.Used.CpuBytes;
                Assert.IsTrue(lease.TryGetGroundFogCoverage(footprint, out var proof), "Precharged metadata still permits the original single-triangle witness.");
                Assert.IsNotNull(proof);
                Assert.AreEqual(metadataOnlyCredit + 4096, run.Coordinator.Statistics.Used.CpuBytes);
                long actualScratch = GroundFogTriangleUnion.ScratchBytes(UnionTriangleCount(lease));
                long deniedBefore = run.Coordinator.Statistics.Used.CpuBytes;
                Assert.IsFalse(run.Coordinator.TryChargeGroundFogScratch(generation, actualScratch));
                Assert.AreEqual(deniedBefore, run.Coordinator.Statistics.Used.CpuBytes);
                int valid = 0;
                for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++) if (proof.TryGetUpperAltitude(generation, x, y, out _)) valid++;
                Assert.IsGreaterThan(0, valid);
                Console.WriteLine($"ACTUAL UNION CREDIT REFUSAL: scratchBytes={actualScratch}; sparseFine={valid}/256; reservations={reservations}; retainedMetadata4096B; no quota override.");
            }
            finally { for (int n = 0; n < reservations; n++) run.Coordinator.ReleaseGroundFogMetadata(); }
            Assert.AreEqual(before + 4096, run.Coordinator.Statistics.Used.CpuBytes);
        }
        Assert.AreEqual(baseBytes, run.Coordinator.Statistics.Used.CpuBytes);
    }

    [TestMethod]
    public async Task OpticalGroundFogUnionScratchBoundariesPeakAndStoppedLeaseSettleExactly()
    {
        VolumeStreamingCoordinator? coordinator = null;
        using (var run = await UnionNorthRun())
        {
            coordinator = run.Coordinator;
            using var lease = coordinator.TryRead(); Assert.IsNotNull(lease);
            var generation = FogGeneration(lease);
            long before = coordinator.Statistics.Used.CpuBytes;
            long maximum = GroundFogTriangleUnion.ScratchBytes(65536);
            foreach (long invalid in new[] { -1L, 0, 4095, maximum + 1, long.MaxValue })
                Assert.IsFalse(coordinator.TryChargeGroundFogScratch(generation, invalid));
            Assert.AreEqual(before, coordinator.Statistics.Used.CpuBytes);
            bool held = false;
            try
            {
                Assert.IsTrue(coordinator.TryChargeGroundFogScratch(generation, maximum)); held = true;
                Assert.AreEqual(before + maximum, coordinator.Statistics.Used.CpuBytes);
                Assert.IsGreaterThanOrEqualTo(before + maximum, coordinator.Statistics.Peak.CpuBytes);
                coordinator.Stop();
                Assert.IsFalse(generation.Released, "The real lease continues to retain the stopped generation.");
                Assert.IsFalse(coordinator.TryChargeGroundFogScratch(generation, 4096));
            }
            finally
            {
                if (held) coordinator.ReleaseGroundFogScratch(maximum);
            }
            long afterRelease = coordinator.Statistics.Used.CpuBytes;
            Assert.IsGreaterThanOrEqualTo(0L, afterRelease);
            Assert.IsFalse(coordinator.TryChargeGroundFogScratch(generation, 4096));
            lease.Dispose();
            Assert.IsTrue(generation.Released);
            Assert.IsFalse(coordinator.TryChargeGroundFogScratch(generation, 4096));
        }
        Assert.IsNotNull(coordinator);
        Assert.AreEqual(default, coordinator.Statistics.Used, "Actual stop, worker settlement and lease disposal leave no ledger residue.");
    }

    private static int UnionTriangleCount(VolumeStreamingLease lease)
    {
        int count = 0; foreach (var mesh in lease.Meshes) count = checked(count + mesh.Triangles.Length);
        return count;
    }

    private static NorthGroundFogFootprint UnionTinyRealFootprint(VolumeStreamingLease lease)
    {
        foreach (var mesh in lease.Meshes)
        foreach (var t in mesh.Triangles)
        {
            double x = mesh.Origin.X + ((double)t.A.Position.X + t.B.Position.X + t.C.Position.X) / 3;
            double y = mesh.Origin.Y + ((double)t.A.Position.Y + t.B.Position.Y + t.C.Position.Y) / 3;
            double z = mesh.Origin.Z + ((double)t.A.Position.Z + t.B.Position.Z + t.C.Position.Z) / 3;
            if (y >= 125 && Math.Abs(x) <= 20 && Math.Abs(z) <= 20)
                return new(x / y - 1e-8, x / y + 1e-8, z / y - 1e-8, z / y + 1e-8, 120);
        }
        throw new InvalidOperationException("The existing real north triangle fixture produced no interior witness.");
    }
}

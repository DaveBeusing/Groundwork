using System.Reflection;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    private static VolumeGeneration FogGeneration(VolumeStreamingLease lease) =>
        (VolumeGeneration)typeof(VolumeStreamingLease).GetField("_generation", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lease)!;

    [TestMethod]
    public async Task OpticalGroundFogAuthenticatesRealNorthMeshAndReleasesCache()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        run.Hold();
        await run.StreamAt(new(0, 128, 0), 1);
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out _));
        var before = run.Coordinator.Statistics.Used.CpuBytes;
        NorthGroundFogFootprint footprint = default;
        bool found = false;
        double witnessUpper = double.NegativeInfinity;
        foreach (var mesh in lease.Meshes)
        {
            foreach (var triangle in mesh.Triangles)
            {
                var a = triangle.A.Position; var b = triangle.B.Position; var c = triangle.C.Position;
                double x = mesh.Origin.X + ((double)a.X + b.X + c.X) / 3;
                double y = mesh.Origin.Y + ((double)a.Y + b.Y + c.Y) / 3;
                double z = mesh.Origin.Z + ((double)a.Z + b.Z + c.Z) / 3;
                if (y < 125 || Math.Abs(x) > 20 || Math.Abs(z) > 20) continue;
                double u = x / y, v = z / y;
                footprint = new(u - 1e-8, u + 1e-8, v - 1e-8, v + 1e-8, 120);
                foreach (var vertex in new[] { a, b, c })
                {
                    double vx = mesh.Origin.X + (double)vertex.X;
                    double vy = mesh.Origin.Y + (double)vertex.Y;
                    double vz = mesh.Origin.Z + (double)vertex.Z;
                    witnessUpper = Math.Max(witnessUpper, Math.Sqrt(vx * vx + vy * vy + vz * vz) - mesh.Descriptor.RadiusMeters);
                }
                found = true; break;
            }
            if (found) break;
        }
        Assert.IsTrue(found);
        Assert.IsTrue(lease.TryGetGroundFogCoverage(footprint, out var proof));
        Assert.IsNotNull(proof);
        Assert.AreEqual(before + 4096, run.Coordinator.Statistics.Used.CpuBytes);
        Assert.IsTrue(lease.TryGetGroundFogCoverage(footprint, out var cached));
        Assert.AreSame(proof, cached);
        Assert.IsFalse(lease.TryGetGroundFogCoverage(footprint with { MinimumRadiusMeters = 119 }, out _));
        var generation = FogGeneration(lease);
        int covered = 0;
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            if (proof.TryGetUpperAltitude(generation, x, y, out var altitude))
            {
                covered++;
                Assert.IsTrue(double.IsFinite(altitude));
                Assert.IsTrue(altitude > -8 && altitude < 8);
                Assert.IsGreaterThanOrEqualTo(witnessUpper, altitude, "Upper bounds include every vertex of the overlapping actual witness triangle.");
            }
        Assert.IsGreaterThan(0, covered);
        Assert.IsFalse(proof.TryGetUpperAltitude(generation, -1, 0, out _));
        Assert.IsFalse(proof.TryGetUpperAltitude(generation, 0, 16, out _));
        lease.Dispose();
        using var unprepared = run.Coordinator.TryRead();
        Assert.IsNotNull(unprepared);
        Assert.IsTrue(unprepared.TryGetOpticalCoverage(out _));
        Assert.AreEqual(before, run.Coordinator.Statistics.Used.CpuBytes, "Successful fog cache releases exactly its4096-byte charge.");
        run.Hold(); await run.StreamAt(new(0, 160, 0), 1);
        using var next = run.Coordinator.TryRead();
        Assert.IsNotNull(next);
        Assert.IsFalse(proof.Matches(FogGeneration(next)));
        lease.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.TryGetGroundFogCoverage(footprint, out _));
    }

    [TestMethod]
    public async Task OpticalGroundFogRejectsUnknownAndMalformedFootprintsWithoutRetainedCharge()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out _));
        var before = run.Coordinator.Statistics.Used.CpuBytes;
        Assert.IsFalse(lease.TryGetGroundFogCoverage(new(double.NaN, 1, 0, 1, 120), out _));
        Assert.AreEqual(before, run.Coordinator.Statistics.Used.CpuBytes);
        // Failed preparation pins the request, never allocating an expanding cache.
        Assert.IsFalse(lease.TryGetGroundFogCoverage(new(0, .1, 0, .1, 120), out _));
        Assert.AreEqual(before, run.Coordinator.Statistics.Used.CpuBytes);
        lease.Dispose();
        using var fresh = run.Coordinator.TryRead();
        Assert.IsNotNull(fresh);
        Assert.IsTrue(fresh.TryGetOpticalCoverage(out _));
        Assert.AreEqual(before, run.Coordinator.Statistics.Used.CpuBytes);
    }
    [TestMethod]
    public async Task OpticalGroundFogPrechargeRefusesExhaustedEnvelopeAndBalancesFailure()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out _));
        var generation = FogGeneration(lease);
        long before = run.Coordinator.Statistics.Used.CpuBytes;
        int reservations = 0;
        try
        {
            while (reservations < 65536 && run.Coordinator.TryChargeGroundFogMetadata(generation)) reservations++;
            Assert.IsLessThan(65536, reservations, "The finite baseline envelope must exhaust.");
            long exhausted = run.Coordinator.Statistics.Used.CpuBytes;
            Assert.IsFalse(lease.TryGetGroundFogCoverage(new(0, .01, 0, .01, 120), out _));
            Assert.AreEqual(exhausted, run.Coordinator.Statistics.Used.CpuBytes);
        }
        finally
        {
            for (int i = 0; i < reservations; i++) run.Coordinator.ReleaseGroundFogMetadata();
        }
        Assert.AreEqual(before, run.Coordinator.Statistics.Used.CpuBytes);
        // Retry after admission failure is permitted; failed geometric preparation releases its charge.
        Assert.IsFalse(lease.TryGetGroundFogCoverage(new(0, .01, 0, .01, 120), out _));
        Assert.AreEqual(before, run.Coordinator.Statistics.Used.CpuBytes);
    }

}



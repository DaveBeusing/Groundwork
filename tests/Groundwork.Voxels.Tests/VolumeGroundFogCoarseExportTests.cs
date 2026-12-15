using System.Reflection;
using System.Runtime.InteropServices;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    [TestMethod]
    public void OpticalGroundFogCoarseUpwardF32ConversionRejectsNonfiniteAndOverflow()
    {
        double[] values = [0, -0d, 1, -1, Math.BitIncrement(1d), Math.BitIncrement(-1d),
            float.Epsilon / 2d, -float.Epsilon / 2d, float.MaxValue, -float.MaxValue];
        foreach (double value in values)
        {
            Assert.IsTrue(VolumeGroundFogCoverage.TryRoundUpperAltitude(value, out var rounded));
            Assert.IsTrue(float.IsFinite(rounded) && (double)rounded >= value);
            if ((double)rounded != value)
                Assert.IsLessThan(value, (double)MathF.BitDecrement(rounded), "Use the nearest representable upper F32.");
        }
        foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity,
            double.MaxValue, -double.MaxValue, Math.BitIncrement((double)float.MaxValue) })
        {
            Assert.IsFalse(VolumeGroundFogCoverage.TryRoundUpperAltitude(value, out var rounded));
            Assert.IsTrue(float.IsNaN(rounded));
        }
    }

    [TestMethod]
    public async Task OpticalGroundFogCoarseExportDiagnosesRealNorthCoverageAndRetainsGenerationBinding()
    {
        VolumeGroundFogCoverage? retained = null;
        VolumeGeneration? oldGeneration = null;
        var raw = new double[16]; var rounded = new float[16];
        using (var run = new EditRun(density: (PlanetDensityField)CoreField(1)))
        {
            await run.BuildInitial(); run.Hold(); await run.StreamAt(new(0, 128, 0), 1);
            // Same genuine north generation as the existing coverage tests, now a5.12m-wide chart.
            using (var broad = run.Coordinator.TryRead())
            {
                Assert.IsNotNull(broad);
                var generation = FogGeneration(broad);
                var request = new NorthGroundFogFootprint(-.02, .02, -.02, .02, 120);
                bool issued = broad.TryGetGroundFogCoverage(request, out var proof);
                int fine = 0; ushort mask = 0;
                if (issued)
                {
                    Assert.IsNotNull(proof);
                    Assert.IsTrue(proof.TryExportCoarse(generation, raw, rounded, out var footprint, out mask));
                    Assert.AreEqual(request, footprint);
                    for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++) if (proof.TryGetUpperAltitude(generation, x, y, out _)) fine++;
                    VerifyRealCoarseChildren(proof, generation, raw, rounded, mask);
                }
                Console.WriteLine($"ACTUAL NORTH fog chart span=5.12m atY128; issued={issued}; fine={fine}/256; coarse={System.Numerics.BitOperations.PopCount(mask)}/16; mask=0x{mask:X4}. Geometric metadata only; no usable WorldFog/density-bound claim.");
            }
            // Small real triangle-interior control from the existing recipe, never invented coverage bits.
            using (var lease = run.Coordinator.TryRead())
            {
                Assert.IsNotNull(lease);
                NorthGroundFogFootprint request = default; bool found = false;
                foreach (var mesh in lease.Meshes)
                {
                    foreach (var t in mesh.Triangles)
                    {
                        double x = mesh.Origin.X + ((double)t.A.Position.X + t.B.Position.X + t.C.Position.X) / 3;
                        double y = mesh.Origin.Y + ((double)t.A.Position.Y + t.B.Position.Y + t.C.Position.Y) / 3;
                        double z = mesh.Origin.Z + ((double)t.A.Position.Z + t.B.Position.Z + t.C.Position.Z) / 3;
                        if (y < 125 || Math.Abs(x) > 20 || Math.Abs(z) > 20) continue;
                        request = new(x / y - 1e-8, x / y + 1e-8, z / y - 1e-8, z / y + 1e-8, 120);
                        found = true; break;
                    }
                    if (found) break;
                }
                Assert.IsTrue(found);
                Assert.IsTrue(lease.TryGetOpticalCoverage(out _));
                long before = run.Coordinator.Statistics.Used.CpuBytes;
                Assert.IsTrue(lease.TryGetGroundFogCoverage(request, out var proof));
                Assert.IsNotNull(proof); retained = proof; oldGeneration = FogGeneration(lease);
                Assert.AreEqual(before + 4096, run.Coordinator.Statistics.Used.CpuBytes);
                Assert.IsTrue(proof.TryExportCoarse(oldGeneration, raw, rounded, out var footprint, out var mask));
                Assert.AreEqual(request, footprint, "Keep exact double chart boundaries; no F32 membership authorization.");
                Assert.AreEqual(ushort.MaxValue, mask, "The genuine tiny triangle-interior control covers every child.");
                VerifyRealCoarseChildren(proof, oldGeneration, raw, rounded, mask);
                Assert.IsFalse(proof.TryExportCoarse(oldGeneration, raw.AsSpan(0, 15), rounded, out _, out var denied));
                Assert.AreEqual((ushort)0, denied);
                var overlapping = new byte[128];
                Assert.IsFalse(proof.TryExportCoarse(oldGeneration, MemoryMarshal.Cast<byte, double>(overlapping.AsSpan()),
                    MemoryMarshal.Cast<byte, float>(overlapping.AsSpan()), out _, out denied));
                Assert.AreEqual((ushort)0, denied);
                // Negative corruption tests can only REMOVE existing issued coverage, never create it.
                var bits = (uint[])typeof(VolumeGroundFogCoverage).GetField("_valid", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(proof)!;
                var heights = (double[])typeof(VolumeGroundFogCoverage).GetField("_heights", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(proof)!;
                for (int cell = 0; cell < 16; cell++)
                {
                    int child = (cell / 4 * 4) * 16 + cell % 4 * 4;
                    uint originalBits = bits[child >> 5]; double originalHeight = heights[child];
                    try
                    {
                        bits[child >> 5] &= ~(1u << (child & 31));
                        Assert.IsTrue(proof.TryExportCoarse(oldGeneration, raw, rounded, out _, out mask));
                        Assert.AreEqual((ushort)(ushort.MaxValue & ~(1 << cell)), mask);
                        Assert.IsTrue(double.IsNaN(raw[cell]) && float.IsNaN(rounded[cell]));
                        bits[child >> 5] = originalBits;
                        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue })
                        {
                            heights[child] = invalid;
                            Assert.IsTrue(proof.TryExportCoarse(oldGeneration, raw, rounded, out _, out mask));
                            Assert.AreEqual((ushort)(ushort.MaxValue & ~(1 << cell)), mask);
                        }
                    }
                    finally { bits[child >> 5] = originalBits; heights[child] = originalHeight; }
                }
                Assert.IsTrue(proof.TryExportCoarse(oldGeneration, raw, rounded, out _, out _));
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1024; i++)
                    if (!proof.TryExportCoarse(oldGeneration, raw, rounded, out _, out _)) throw new InvalidOperationException("Live export unexpectedly refused.");
                Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread(), "No export allocations or retained array cache.");
                Assert.AreEqual(before + 4096, run.Coordinator.Statistics.Used.CpuBytes);
            }
            // A new real generation cannot authorize the old proof; no fabricated lifetime flags.
            run.Hold(); await run.StreamAt(new(0, 160, 0), 1);
            using var next = run.Coordinator.TryRead(); Assert.IsNotNull(next);
            Assert.IsNotNull(retained);
            Assert.IsFalse(retained.TryExportCoarse(FogGeneration(next), raw, rounded, out _, out var stale));
            Assert.AreEqual((ushort)0, stale);
        }
        Assert.IsNotNull(oldGeneration); Assert.IsNotNull(retained);
        Assert.IsTrue(oldGeneration.Released, "The actual coordinator stop releases the original generation.");
        Assert.IsFalse(retained.TryExportCoarse(oldGeneration, raw, rounded, out _, out var released));
        Assert.AreEqual((ushort)0, released);
    }

    private static void VerifyRealCoarseChildren(VolumeGroundFogCoverage proof, VolumeGeneration generation,
        double[] raw, float[] rounded, ushort mask)
    {
        for (int y = 0; y < 4; y++)
        for (int x = 0; x < 4; x++)
        {
            bool all = true; double maximum = double.NegativeInfinity;
            for (int cy = 0; cy < 4; cy++)
            for (int cx = 0; cx < 4; cx++)
            {
                bool known = proof.TryGetUpperAltitude(generation, x * 4 + cx, y * 4 + cy, out var value);
                all &= known && double.IsFinite(value); maximum = Math.Max(maximum, value);
            }
            int index = y * 4 + x;
            Assert.AreEqual(all, (mask & (1 << index)) != 0);
            if (all) { Assert.AreEqual(maximum, raw[index]); Assert.IsGreaterThanOrEqualTo(maximum, (double)rounded[index]); }
            else Assert.IsTrue(double.IsNaN(raw[index]) && float.IsNaN(rounded[index]));
        }
    }
}

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class LooseBodyFleetRegionEqualityTests
{
    [TestMethod]
    public void EveryRegionFieldMatchesTheUnchangedPublicRecordOracle()
    {
        var random = new Random(0x302176);
        for (int sample = 0; sample < 256; sample++)
        {
            var region = new VolumePhysicsMeshRegion(
                new(unchecked((long)NextBits(random)), unchecked((long)NextBits(random)), unchecked((long)NextBits(random))),
                (byte)random.Next(256),
                new(random.NextDouble(), random.NextDouble(), random.NextDouble()),
                new(random.NextDouble(), random.NextDouble(), random.NextDouble()),
                unchecked((int)NextBits(random)),
                new(NextBits(random), NextBits(random), NextBits(random), NextBits(random)));
            Verify(region, region with { });
            foreach (var mutant in Mutants(region))
            {
                Assert.IsFalse(region == mutant, "The independent record oracle must distinguish each field mutant.");
                Verify(region, mutant);
                Verify(mutant, region);
            }
        }
    }

    [TestMethod]
    public void FloatingPointComponentsPreserveRecordNaNInfinityAndSignedZeroSemantics()
    {
        double[] values = [0d, -0d, 1d, -1d, double.Epsilon, double.MaxValue,
            double.PositiveInfinity, double.NegativeInfinity, double.NaN,
            BitConverter.Int64BitsToDouble(unchecked((long)0x7ff8000000000001UL)),
            BitConverter.Int64BitsToDouble(unchecked((long)0xfff8000000000042UL))];
        var baseline = new VolumePhysicsMeshRegion(new(1, 2, 3), 255, new(4, 5, 6), new(7, 8, 9), 10,
            new(11, 12, 13, 14));
        for (int component = 0; component < 6; component++)
        foreach (double left in values)
        foreach (double right in values)
        {
            var a = WithComponent(baseline, component, left);
            var b = WithComponent(baseline, component, right);
            Assert.AreEqual(left.Equals(right), a == b);
            Verify(a, b);
            Verify(b, a);
        }
    }

    [TestMethod]
    public void IntegerExtremesAndEveryFingerprintBitRemainSignificant()
    {
        long[] origins = [long.MinValue, long.MaxValue, -1, 0, 1];
        foreach (long value in origins)
        {
            var region = new VolumePhysicsMeshRegion(new(value, value, value), byte.MaxValue,
                default, default, int.MinValue, new(ulong.MaxValue, 0, 1UL << 63, 1));
            Verify(region, region with { });
            foreach (var mutant in Mutants(region)) Verify(region, mutant);
            Verify(region, region with { TriangleCount = int.MaxValue });
            for (int bit = 0; bit < 64; bit++)
            {
                ulong mask = 1UL << bit;
                var fingerprint = region.Fingerprint;
                Verify(region, region with { Fingerprint = fingerprint with { A = fingerprint.A ^ mask } });
                Verify(region, region with { Fingerprint = fingerprint with { B = fingerprint.B ^ mask } });
                Verify(region, region with { Fingerprint = fingerprint with { C = fingerprint.C ^ mask } });
                Verify(region, region with { Fingerprint = fingerprint with { D = fingerprint.D ^ mask } });
            }
        }
    }

    private static void Verify(VolumePhysicsMeshRegion a, VolumePhysicsMeshRegion b) =>
        Assert.AreEqual(a == b, LooseBodyFleet.RegionValuesEqual(in a, in b));

    private static ulong NextBits(Random random)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        random.NextBytes(bytes);
        return BitConverter.ToUInt64(bytes);
    }

    private static VolumePhysicsMeshRegion WithComponent(VolumePhysicsMeshRegion region, int component, double value) => component switch
    {
        0 => region with { Minimum = region.Minimum with { X = value } },
        1 => region with { Minimum = region.Minimum with { Y = value } },
        2 => region with { Minimum = region.Minimum with { Z = value } },
        3 => region with { Maximum = region.Maximum with { X = value } },
        4 => region with { Maximum = region.Maximum with { Y = value } },
        5 => region with { Maximum = region.Maximum with { Z = value } },
        _ => throw new ArgumentOutOfRangeException(nameof(component))
    };

    private static IEnumerable<VolumePhysicsMeshRegion> Mutants(VolumePhysicsMeshRegion region)
    {
        yield return region with { Origin = region.Origin with { X = region.Origin.X ^ 1 } };
        yield return region with { Origin = region.Origin with { Y = region.Origin.Y ^ 1 } };
        yield return region with { Origin = region.Origin with { Z = region.Origin.Z ^ 1 } };
        yield return region with { LodMask = (byte)(region.LodMask ^ 1) };
        for (int component = 0; component < 6; component++)
            yield return WithComponent(region, component, component + 100d);
        yield return region with { TriangleCount = region.TriangleCount ^ 1 };
        yield return region with { Fingerprint = region.Fingerprint with { A = region.Fingerprint.A ^ 1 } };
        yield return region with { Fingerprint = region.Fingerprint with { B = region.Fingerprint.B ^ 1 } };
        yield return region with { Fingerprint = region.Fingerprint with { C = region.Fingerprint.C ^ 1 } };
        yield return region with { Fingerprint = region.Fingerprint with { D = region.Fingerprint.D ^ 1 } };
    }
}

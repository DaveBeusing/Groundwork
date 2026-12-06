using System.Buffers.Binary;
using Groundwork.Core;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    private static readonly PlanetLandformRecipe CoreLandform =
        new(61, -512, 1280, new(17, 1536), new(11, 1024), new(5, 192), 13, 7, 19);

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task SolidCoreCertificateUsesKnownGeneratorAndExactPublication(int version)
    {
        var field = CoreField(version);
        using var run = CoreRun(field);
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetSolidCoreCertificate(out var proof));
        Assert.IsNotNull(proof);
        var root = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
        Assert.IsTrue(proof.Matches(field.Descriptor, root.Terrain));
        Assert.IsFalse(proof.Matches(field.Descriptor, root.Terrain with { TerrainRevision = 2 }));
        Assert.IsFalse(proof.Matches(field.Descriptor, root.Terrain with { Generation = root.Terrain.Generation + 1 }));
        Assert.IsFalse(proof.Matches(field.Descriptor, root.Terrain with { View = root.Terrain.View with { RendererEpoch = 2 } }));
        var d = field.Descriptor;
        Assert.IsFalse(proof.Matches(new(Guid.NewGuid(), d.PlanetId, d.Seed, d.GeneratorVersion,
            d.TerrainSchemaVersion, d.MaterialCatalogVersion, d.ParameterSha256, d.RadiusMeters), root.Terrain));
        Assert.IsGreaterThan(0d, proof.RadiusMeters);
        Assert.IsLessThan(128d, proof.RadiusMeters);
        Assert.HasCount(64, proof.OverlaySha256!);
        // Every incident lattice corner of deterministic points throughout the ball is solid.
        for (var x = -128; x <= 128; x += 7)
        for (var y = -128; y <= 128; y += 11)
        for (var z = -128; z <= 128; z += 13)
        {
            if ((double)x * x + (double)y * y + (double)z * z > proof.RadiusMeters * proof.RadiusMeters) continue;
            for (var dz = -1; dz <= 1; dz++)
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
                Assert.IsLessThan(0L, field.SampleDensity(new(x + dx, y + dy, z + dz)));
        }
        lease.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.TryGetSolidCoreCertificate(out _));
        Assert.IsTrue(proof.Matches(field.Descriptor, root.Terrain)); // immutable proof remains scoped to retained cut
    }

    [TestMethod]
    public async Task SolidCoreUnknownGeneratorFailsOpenEvenWithMatchingDescriptor()
    {
        using var run = new EditRun();
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsFalse(lease.TryGetSolidCoreCertificate(out var proof));
        Assert.IsNull(proof);
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(8, true)]
    [DataRow(127, true)]
    public async Task SolidCoreUsesEveryFinalDestructiveOverlayWrite(int x, bool expected)
    {
        var field = (PlanetDensityField)CoreField(1);
        // Canonical restored density row: a positive write destroys every incident cell.
        var overlay = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(overlay, 1);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(8), -x);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(32), 128);
        using var run = new EditRun(density: field, restored: overlay, restoredRevision: 7);
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.AreEqual(expected, lease.TryGetSolidCoreCertificate(out var proof));
        if (!expected) { Assert.IsNull(proof); return; }
        Assert.IsNotNull(proof);
        Assert.AreEqual(7UL, proof.Terrain.TerrainRevision);
        Assert.IsLessThan(x - Math.Sqrt(3), proof.RadiusMeters);
        Assert.AreEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(overlay)), proof.OverlaySha256);
    }

    [TestMethod]
    public async Task SolidCoreRefillPreservesCoreWhileMaterialWritesBindTheExactOverlay()
    {
        var field = (PlanetDensityField)CoreField(1);
        using var baseline = new EditRun(density: field);
        await baseline.BuildInitial();
        using var original = baseline.Coordinator.TryRead();
        Assert.IsNotNull(original);
        Assert.IsTrue(original.TryGetSolidCoreCertificate(out var before));
        Assert.IsNotNull(before);
        // A final solid write is a refill even if an earlier revision removed this vertex.
        var overlay = new byte[72];
        BinaryPrimitives.WriteInt32LittleEndian(overlay, 1);
        BinaryPrimitives.WriteInt32LittleEndian(overlay.AsSpan(4), 1);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(8), -8);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(32), -128);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(40), -8);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(64), field.SampleMaterial(new(-8, 0, 0)) == 7 ? 19 : 7);
        using var restored = new EditRun(density: field, restored: overlay, restoredRevision: 8);
        await restored.BuildInitial();
        using var lease = restored.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetSolidCoreCertificate(out var after));
        Assert.IsNotNull(after);
        Assert.AreEqual(before.RadiusMeters, after.RadiusMeters);
        Assert.AreNotEqual(before.OverlaySha256, after.OverlaySha256);
        Assert.AreEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(overlay)), after.OverlaySha256);
        Assert.IsFalse(before.Matches(field.Descriptor, after.Terrain));
    }

    [TestMethod]
    [DataRow(0.5)]
    [DataRow(2.0)]
    public async Task SolidCoreConvertsCellScaleAndQuantizedRadiusConservatively(double cellSize)
    {
        var field = (PlanetDensityField)CoreField(1, radius: 128.001, cellSize: cellSize);
        using var run = new EditRun(density: field);
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetSolidCoreCertificate(out var proof));
        Assert.IsNotNull(proof);
        var units = Math.Round(128.001 / cellSize * 256, MidpointRounding.ToEven);
        var expected = ((units - 512 - 1024 - 192 - 1) / 256 - Math.Sqrt(3)) * cellSize;
        expected -= expected * 1e-12;
        Assert.AreEqual(expected, proof.RadiusMeters, 1e-10);
    }

    [TestMethod]
    public void SolidCoreFieldBoundRemainsWithinTheCanonicalDomainAtExtremeDescriptorScale()
    {
        // Largest legal radius/cell ratio, with maximal positive base elevation.
        var recipe = new PlanetLandformRecipe(1, int.MaxValue, int.MaxValue,
            new(1, 0), new(1, 0), new(1, 0), 1, 7, 19);
        var cells = Math.BitDecrement((double)(1L << 52));
        var descriptor = new PlanetDescriptor(Guid.NewGuid(), Guid.NewGuid(), 42, 1, 1, 1,
            recipe.ParameterSha256, 1, 1 / cells);
        var field = new PlanetDensityField(descriptor, recipe);
        var bound = (double)typeof(PlanetDensityField).GetProperty("SolidCoreRadiusCells",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(field)!;
        Assert.IsTrue(double.IsFinite(bound));
        Assert.IsGreaterThan(0d, bound);
        Assert.IsLessThan((double)PlanetDensityField.MaximumCoordinate, bound + Math.Sqrt(3));
    }

    [TestMethod]
    public async Task SolidCoreRequiresChargedLeaseAndRetainsExactOverlayThroughStop()
    {
        var field = (PlanetDensityField)CoreField(1);
        var overlay = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(overlay, 1);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(8), -8);
        BinaryPrimitives.WriteInt64LittleEndian(overlay.AsSpan(32), 128);
        using var run = new EditRun(density: field, restored: overlay, restoredRevision: 7);
        await run.BuildInitial();
        var root = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
        Assert.IsNull(typeof(VolumeWorldRoot).GetMethod("TryGetSolidCoreCertificate"));
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetSolidCoreCertificate(out var before));
        Assert.IsNotNull(before);
        run.Coordinator.Stop();
        Assert.IsTrue(lease.TryGetSolidCoreCertificate(out var after));
        Assert.IsNotNull(after);
        Assert.AreEqual(before.RadiusMeters, after.RadiusMeters);
        Assert.AreEqual(before.OverlaySha256, after.OverlaySha256);
        Assert.AreEqual(1, run.Coordinator.Statistics.Readers);
        lease.Dispose();
        Assert.AreEqual(0, run.Coordinator.Statistics.Readers);
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.TryGetSolidCoreCertificate(out _));
        Assert.IsTrue(before.Matches(field.Descriptor, root.Terrain));
    }

    [TestMethod]
    public async Task SolidCoreNonSolidOrTinyPlanetHasNoCertificate()
    {
        var field = (PlanetDensityField)CoreField(1, radius: 1);
        using var run = new EditRun(density: field);
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsFalse(lease.TryGetSolidCoreCertificate(out _));
    }

    private static EditRun CoreRun(IPlanetBrickSource source) => source is PlanetDensityField density
        ? new EditRun(density: density) : new EditRun(geology: (PlanetGeologyField)source);

    private static IPlanetBrickSource CoreField(int version, double radius = 128, double cellSize = 1)
    {
        var geology = new PlanetGeologyRecipe(CoreLandform, 12, 100, 19, 0, 7, 0,
            8, 64, 65536, 65536, 21, 22, 23, 24);
        var connected = new PlanetConnectedRecipe(geology, 2, 512, 384, 256, 128);
        var digest = version == 1 ? CoreLandform.ParameterSha256 : version == 2 ? geology.ParameterSha256 : connected.ParameterSha256;
        var descriptor = new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, (uint)version, 1, version == 1 ? 1u : 2u, digest, radius, cellSize);
        return version switch
        {
            1 => new PlanetDensityField(descriptor, CoreLandform),
            2 => new PlanetGeologyField(descriptor, geology),
            _ => PlanetTerrainGenerator.CreateConnected(descriptor, connected),
        };
    }
}

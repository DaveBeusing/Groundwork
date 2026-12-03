using System.Reflection;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class DensityIntervalIntegrationTests
{
    [TestMethod]
    public void AnalyticProofAndUncertainFallbackRetainExactPayloadAndMeshIdentity()
    {
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        foreach (var minimum in new[] { new LatticeBrick(-1, -1, -1), new(3, -1, -1), new(2, 2, -1), new(2, 2, 2) })
            Compare(Field(seed), minimum);
    }

    [TestMethod]
    public void SharedUpperFaceAndHaloEditsInvalidateBaselineProofWithoutChangingExactResults()
    {
        var field = Field(42);
        var overlay = Overlay(field);
        Compare(overlay, new(-1, -1, -1), expectedProofs: 8);
        // All eight baseline bricks are solid. A removal on their common upper
        // corner must defeat every proof, including bricks owning only its halo.
        var edited = Apply(overlay, new(1, 1, 0, default, default, VolumeBrushOperation.Remove));
        Compare(edited, new(-1, -1, -1), expectedProofs: 0);
        // The write is outside the tested brick box; its baseline proof is valid.
        var distant = Apply(overlay, new(1, 1, 0, new(90, 90, 90), new(90, 90, 90), VolumeBrushOperation.Remove));
        Compare(distant, new(-1, -1, -1), expectedProofs: 8);
        // A placed sample in air must also widen the interval across zero.
        var placed = Apply(overlay, new(1, 1, 0, new(320, 320, 320), new(320, 320, 320), VolumeBrushOperation.Add, 7));
        // This isolated far-air point fails the existing outward-winding guard.
        // The interval path must preserve the same fail-closed outcome.
        Compare(placed, new(9, 9, 9), expectedProofs: 0, rejected: true);
    }

    [TestMethod]
    public void CancellationQuotaAndRetirementPreserveLeaseAccountingWithAnalyticProofs()
    {
        var field = Field(42);
        var key = new LatticeBrick();
        var store = new PlanetBrickStore(field, PlanetBrickStore.BrickPayloadBytes, 1);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => store.TryGenerate(key, canceled.Token));
        Assert.AreEqual(0L, store.ChargedPayloadBytes);
        Assert.AreEqual(1, Generate(store, key).IntervalProvenBricks);
        Assert.IsFalse(store.TryGenerate(new(1, 0, 0)));
        var lease = store.TryAcquire(key);
        Assert.IsNotNull(lease);
        Assert.IsNull(store.TryAcquire(key));
        Assert.IsTrue(store.Evict(key));
        Assert.AreEqual(field.SampleDensity(default(LatticeCoordinate)), lease.ReadDensity(0, 0, 0));
        Assert.AreEqual((long)PlanetBrickStore.BrickPayloadBytes, store.ChargedPayloadBytes);
        lease.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.ReadDensity(0, 0, 0));
        Assert.AreEqual(0L, store.ChargedPayloadBytes);
    }

    private static void Compare(IPlanetBrickSource source, LatticeBrick minimum, int? expectedProofs = null, bool rejected = false)
    {
        var reference = new ScalarSource(source);
        var actual = new PlanetBrickStore(source, 8L * PlanetBrickStore.BrickPayloadBytes, 8);
        var full = new PlanetBrickStore(reference, 8L * PlanetBrickStore.BrickPayloadBytes, 8);
        var requests = new VolumeMeshRequest[8];
        var proofs = 0;
        var skipped = 0;
        for (var index = 0; index < 8; index++)
        {
            var key = new LatticeBrick(minimum.X + (index & 1), minimum.Y + ((index >> 1) & 1), minimum.Z + (index >> 2));
            var timing = Generate(actual, key);
            var baselineTiming = Generate(full, key);
            proofs += timing.IntervalProvenBricks;
            skipped += timing.SurfaceFreeBricks;
            Assert.AreEqual(0, baselineTiming.IntervalProvenBricks);
            Assert.AreEqual(timing.SurfaceFreeBricks, baselineTiming.SurfaceFreeBricks);
            requests[index] = new(key, index == 0 ? 1 : 2);
            using var a = actual.TryAcquire(key);
            using var b = full.TryAcquire(key);
            Assert.IsNotNull(a);
            Assert.IsNotNull(b);
            for (var z = 0; z <= 32; z++)
            for (var y = 0; y <= 32; y++)
            for (var x = 0; x <= 32; x++)
            {
                Assert.AreEqual(b.ReadDensity(x, y, z), a.ReadDensity(x, y, z));
                if (x < 32 && y < 32 && z < 32)
                    Assert.AreEqual(b.ReadMaterial(x, y, z), a.ReadMaterial(x, y, z));
            }
        }
        if (expectedProofs.HasValue)
            Assert.AreEqual(expectedProofs.Value, proofs);
        Assert.IsLessThanOrEqualTo(skipped, proofs);
        if (rejected)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => VolumeMeshPlan.TryCreate(actual, requests, 7, long.MaxValue));
            Assert.ThrowsExactly<InvalidOperationException>(() => VolumeMeshPlan.TryCreate(full, requests, 7, long.MaxValue));
            Assert.AreEqual(full.ChargedPayloadBytes, actual.ChargedPayloadBytes);
            return;
        }
        using var plan = VolumeMeshPlan.TryCreate(actual, requests, 7, long.MaxValue);
        using var baseline = VolumeMeshPlan.TryCreate(full, requests, 7, long.MaxValue);
        Assert.IsNotNull(plan);
        Assert.IsNotNull(baseline);
        Assert.AreEqual(baseline.Identity, plan.Identity);
        var mesh = PlanetVolumeMesher.Build(plan, minimum, long.MaxValue);
        var fullMesh = PlanetVolumeMesher.Build(baseline, minimum, long.MaxValue);
        Assert.IsNotNull(mesh);
        Assert.IsNotNull(fullMesh);
        Assert.AreEqual(fullMesh.LodMask, mesh.LodMask);
        CollectionAssert.AreEqual(fullMesh.Triangles.ToArray(), mesh.Triangles.ToArray());
        Assert.AreEqual(full.ChargedPayloadBytes, actual.ChargedPayloadBytes);
    }

    private static VolumeBrickGenerationTiming Generate(PlanetBrickStore store, LatticeBrick key)
    {
        var method = typeof(PlanetBrickStore).GetMethod("TryGenerateProfiled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object?[] args = [key, null, CancellationToken.None];
        Assert.IsTrue((bool)method.Invoke(store, args)!);
        return (VolumeBrickGenerationTiming)args[1]!;
    }

    private static IPlanetBrickSource Overlay(IPlanetBrickSource source) => (IPlanetBrickSource)Activator.CreateInstance(
        typeof(PlanetBrickStore).Assembly.GetType("Groundwork.Voxels.VolumeEditOverlay")!,
        BindingFlags.Instance | BindingFlags.NonPublic, null, [source], null)!;

    private static IPlanetBrickSource Apply(IPlanetBrickSource overlay, VolumeBrushIntent brush) =>
        (IPlanetBrickSource)overlay.GetType().GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [brush, 4096, (Action)(() => { }), null])!;

    private static PlanetDensityField Field(ulong seed)
    {
        var recipe = new PlanetLandformRecipe(1024, -512, 1280, new(192, 1536), new(96, 1024), new(24, 192), 48, 7, 19);
        return new(new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("10213243-5465-7687-98a9-bacbdcedfe0f"), seed, 1, 1, 1, recipe.ParameterSha256, 128), recipe);
    }

    private sealed class ScalarSource(IPlanetBrickSource source) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => source.Descriptor;
        public long SampleDensity(LatticeCoordinate vertex) => source.SampleDensity(vertex);
        public ushort SampleMaterial(LatticeCoordinate cell) => source.SampleMaterial(cell);
    }
}

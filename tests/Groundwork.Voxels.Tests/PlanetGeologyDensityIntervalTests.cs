using System.Reflection;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetGeologyDensityIntervalTests
{
    private static readonly Guid World = new("00112233-4455-6677-8899-aabbccddeeff");
    private static readonly Guid Planet = new("10213243-5465-7687-98a9-bacbdcedfe0f");

    // The portable cold-brick cohort cave recipe: every portal and shaft admitted.
    private static readonly PlanetLandformRecipe Cohort =
        new(1024, -513, 1281, new(192, 1537), new(96, 1025), new(24, 193), 48, 7, 19);
    private static readonly PlanetLandformRecipe Relief =
        new(83, -777, 1253, new(61, 901), new(53, 503), new(23, 149), 19, 7, 19);

    [TestMethod]
    public void LocalIntervalsContainEveryCarvedSample()
    {
        var random = new Random(338);
        foreach (var (name, field) in Fields())
        {
            // Cube-sphere faces, edges and corners, the cave shell and random boxes around it.
            var centers = new List<LatticeCoordinate>
            {
                new(128, 0, 0), new(-128, 0, 0), new(0, 0, -128), new(91, 91, 0), new(-91, 0, 91),
                new(74, 74, 74), new(-74, 74, -74), new(96, 32, 32), new(64, -32, 0), new(0, 0, 0)
            };
            for (var i = 0; i < 14; i++)
                centers.Add(new(random.Next(-140, 141), random.Next(-140, 141), random.Next(-140, 141)));
            foreach (var center in centers)
            {
                var size = random.Next(1, 34);
                var minimum = new LatticeCoordinate(center.X - size / 2, center.Y - size / 3, center.Z - size / 4);
                var maximum = new LatticeCoordinate(minimum.X + size, minimum.Y + random.Next(0, 17), minimum.Z + random.Next(0, 17));
                var bound = field.GetLocalDensityInterval(minimum, maximum);
                for (var z = minimum.Z; z <= maximum.Z; z++)
                for (var y = minimum.Y; y <= maximum.Y; y++)
                for (var x = minimum.X; x <= maximum.X; x++)
                {
                    var density = field.SampleDensity(new LatticeCoordinate(x, y, z));
                    Assert.IsTrue(bound.Minimum <= density && density <= bound.Maximum,
                        $"{name} ({x}, {y}, {z}): {density} outside [{bound.Minimum}, {bound.Maximum}]");
                }
            }
        }
    }

    [TestMethod]
    public void EverySubBlockBoundContainsTheRowPathBrickSamples()
    {
        // The store samples rows; every 8- and 16-cell bound used by the hierarchy must hold for them.
        foreach (var (name, field) in Fields())
        foreach (var key in new LatticeBrick[] { new(2, -1, -1), new(3, 0, -1), new(1, 1, 1), new(-3, -1, 0), new(0, 2, 2) })
        {
            var store = new PlanetBrickStore(field, PlanetBrickStore.BrickPayloadBytes, 1, DensityIntervalMode.FullSignScan);
            Assert.IsTrue(store.TryGenerate(key));
            using var lease = store.TryAcquire(key)!;
            foreach (var edge in new[] { 8, 16, 32 })
            for (var bz = 0; bz < 32; bz += edge)
            for (var by = 0; by < 32; by += edge)
            for (var bx = 0; bx < 32; bx += edge)
            {
                var bound = field.GetLocalDensityInterval(key.Vertex(bx, by, bz), key.Vertex(bx + edge, by + edge, bz + edge));
                for (var z = bz; z <= bz + edge; z++)
                for (var y = by; y <= by + edge; y++)
                for (var x = bx; x <= bx + edge; x++)
                {
                    var density = lease.ReadDensity(x, y, z);
                    Assert.IsTrue(bound.Minimum <= density && density <= bound.Maximum, $"{name} {key} ({x}, {y}, {z})");
                }
            }
        }
    }

    [TestMethod]
    public void CaveShellSubBlocksAwayFromFeaturesAreProven()
    {
        // The cohort cave window lies entirely in the cave depth window; only geometry proves it.
        var field = Geology(Cohort, 42, connected: false);
        var store = new PlanetBrickStore(field, PlanetBrickStore.BrickPayloadBytes, 1);
        Assert.IsTrue(store.TryGenerateProfiled(new LatticeBrick(2, -1, -1), out var timing));
        Assert.IsGreaterThan(0, timing.ProvenSubBlocks);
        Assert.IsLessThan(64, timing.ProvenSubBlocks);
    }

    [TestMethod]
    public void CaveCohortMeshesAndPayloadsMatchTheFullSignScanOracle()
    {
        long proven = 0;
        foreach (var (name, field) in Fields())
        foreach (var minimum in new LatticeBrick[] { new(2, -1, -1), new(3, -1, -1), new(-1, -1, -1), new(2, 2, -1), new(1, 1, 1) })
        {
            var requests = Requests(minimum, i => i == 0 ? 1 : 2);
            var proof = Mesh(field, DensityIntervalMode.ConservativeProof, requests, minimum, out var proofStore, out var provenBlocks);
            var control = Mesh(field, DensityIntervalMode.FullSignScan, requests, minimum, out var controlStore, out var controlBlocks);
            Assert.AreEqual(0L, controlBlocks);
            Assert.HasCount(control.Length, proof, $"{name} {minimum}");
            for (var i = 0; i < proof.Length; i++)
                Assert.AreEqual(control[i], proof[i], $"{name} {minimum} triangle {i}");
            foreach (var request in requests)
                Assert.AreEqual(controlStore.Fingerprint(request.Brick), proofStore.Fingerprint(request.Brick), $"{name} {request.Brick}");
            proven += provenBlocks;
        }
        Assert.IsGreaterThan(0L, proven);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EditedCavesMeshIdenticallyToTheFullSignScanOracle(bool connected)
    {
        // Carve and fill across block and brick boundaries inside the cave shell, including
        // a fill inside a proven air block and a carve inside proven rock.
        var source = (IPlanetBrickSource)Geology(Cohort, 42, connected);
        var overlayType = typeof(PlanetBrickStore).Assembly.GetType("Groundwork.Voxels.VolumeEditOverlay")!;
        source = (IPlanetBrickSource)Activator.CreateInstance(overlayType,
            BindingFlags.Instance | BindingFlags.NonPublic, null, [source], null)!;
        var apply = overlayType.GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var edits = new (LatticeCoordinate Minimum, LatticeCoordinate Maximum, VolumeBrushOperation Operation)[]
        {
            (new(70, -9, -9), new(78, -1, 1), VolumeBrushOperation.Remove),
            (new(90, -20, -20), new(94, -15, -15), VolumeBrushOperation.Add),
            (new(95, 6, -30), new(97, 9, -25), VolumeBrushOperation.Remove),
            (new(118, -2, 7), new(121, 2, 9), VolumeBrushOperation.Add),
        };
        ulong revision = 0;
        foreach (var (minimumEdit, maximumEdit, operation) in edits)
        {
            source = (IPlanetBrickSource)apply.Invoke(source, [new VolumeBrushIntent(revision + 1, revision + 1, revision,
                minimumEdit, maximumEdit, operation, operation == VolumeBrushOperation.Add ? (ushort)21 : (ushort)0),
                4096, (Action)(() => { }), null])!;
            revision++;
        }
        var minimum = new LatticeBrick(2, -1, -1);
        var requests = Requests(minimum, i => i < 4 ? 1 : 2);
        var proof = Mesh(source, DensityIntervalMode.ConservativeProof, requests, minimum, out var proofStore, out var provenBlocks);
        var control = Mesh(source, DensityIntervalMode.FullSignScan, requests, minimum, out var controlStore, out _);
        Assert.IsGreaterThan(0L, provenBlocks);
        Assert.HasCount(control.Length, proof);
        for (var i = 0; i < proof.Length; i++)
            Assert.AreEqual(control[i], proof[i], $"triangle {i}");
        foreach (var request in requests)
            Assert.AreEqual(controlStore.Fingerprint(request.Brick), proofStore.Fingerprint(request.Brick));
    }

    private static IEnumerable<(string Name, PlanetGeologyField Field)> Fields()
    {
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        {
            yield return ($"v2-cohort-{seed}", Geology(Cohort, seed, connected: false));
            yield return ($"v3-cohort-{seed}", Geology(Cohort, seed, connected: true));
        }
        // Short-scale relief, sparse portals and no shafts.
        yield return ("v2-relief-sparse", Geology(Relief, 7, connected: false, portalChance: 20000, shaftChance: 0));
        yield return ("v3-relief-shafts", Geology(Relief, 7, connected: true, portalChance: 0, shaftChance: 65536));
    }

    private static PlanetGeologyField Geology(PlanetLandformRecipe landform, ulong seed, bool connected,
        int portalChance = 65536, int shaftChance = 65536)
    {
        var geology = new PlanetGeologyRecipe(landform, 4, 92, 19, 1, 7, 0, 8, 104, portalChance, shaftChance, 21, 22, 24, 26);
        if (!connected)
            return (PlanetGeologyField)PlanetTerrainGenerator.Create(new PlanetDescriptor(World, Planet, seed,
                PlanetGeologyField.GeneratorVersion, 1, 1, geology.ParameterSha256, 128), geology: geology);
        var relief = new PlanetConnectedRecipe(geology, 59, 5632, 4096, 2560, 1024);
        return PlanetTerrainGenerator.CreateConnected(new PlanetDescriptor(World, Planet, seed,
            PlanetGeologyField.ConnectedGeneratorVersion, 1, 1, relief.ParameterSha256, 128), relief);
    }

    private static VolumeMeshRequest[] Requests(LatticeBrick minimum, Func<int, int> stride)
    {
        var requests = new VolumeMeshRequest[8];
        for (var i = 0; i < requests.Length; i++)
            requests[i] = new(new(minimum.X + (i & 1), minimum.Y + ((i >> 1) & 1), minimum.Z + (i >> 2)), stride(i));
        return requests;
    }

    private static VolumeTriangle[] Mesh(IPlanetBrickSource field, DensityIntervalMode mode, VolumeMeshRequest[] requests,
        LatticeBrick minimum, out PlanetBrickStore store, out long provenBlocks)
    {
        store = new(field, (long)requests.Length * PlanetBrickStore.BrickPayloadBytes, 2 * requests.Length, mode);
        provenBlocks = 0;
        foreach (var request in requests)
        {
            Assert.IsTrue(store.TryGenerateProfiled(request.Brick, out var timing));
            provenBlocks += timing.ProvenSubBlocks;
        }
        using var plan = VolumeMeshPlan.TryCreate(store, requests, 1, 1_000_000)!;
        Assert.IsNotNull(plan);
        var mesh = PlanetVolumeMesher.Build(plan, minimum, 128L * 1024 * 1024);
        Assert.IsNotNull(mesh);
        return mesh.Triangles.ToArray();
    }
}

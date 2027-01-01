namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetLocalDensityIntervalTests
{
    private static readonly Guid World = new("00112233-4455-6677-8899-aabbccddeeff");
    private static readonly Guid Planet = new("10213243-5465-7687-98a9-bacbdcedfe0f");

    // The portable cold-brick cohort recipe and a short-scale relief that crosses many noise cells.
    private static readonly PlanetLandformRecipe Cohort =
        new(1024, -513, 1281, new(192, 1537), new(96, 1025), new(24, 193), 48, 7, 19);
    private static readonly PlanetLandformRecipe Relief =
        new(61, -512, 1280, new(17, 1536), new(11, 1024), new(5, 192), 13, 7, 19);

    [TestMethod]
    public void LocalIntervalsContainEverySampleAndStayInsideTheRecipeEnvelope()
    {
        var random = new Random(211);
        var recipes = new List<PlanetLandformRecipe> { Cohort, Relief };
        for (var i = 0; i < 6; i++)
        {
            // Includes scale 1-3 layers, zero amplitudes and continent spans of either width.
            var low = random.Next(-4000, 1);
            recipes.Add(new(random.Next(1, 2048), low, low + random.Next(0, 5000),
                new(random.Next(1, 300), random.Next(0, 3) * random.Next(0, 3000)),
                new(random.Next(1, 300), random.Next(0, 3) * random.Next(0, 3000)),
                new(random.Next(1, 40), random.Next(0, 400)), random.Next(1, 64), 7, 19));
        }
        foreach (var recipe in recipes)
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        {
            var field = Field(recipe, seed);
            // Cube-sphere faces, edges and corners at the surface, plus random boxes around it.
            var centers = new List<LatticeCoordinate>
            {
                new(128, 0, 0), new(-128, 0, 0), new(0, 0, -128), new(91, 91, 0), new(-91, 0, 91),
                new(74, 74, 74), new(-74, 74, -74), new(0, 0, 0), new(300, -300, 300)
            };
            for (var i = 0; i < 12; i++)
                centers.Add(new(random.Next(-140, 141), random.Next(-140, 141), random.Next(-140, 141)));
            foreach (var center in centers)
            {
                var size = random.Next(1, 34);
                var minimum = new LatticeCoordinate(center.X - size / 2, center.Y - size / 3, center.Z - size / 4);
                var maximum = new LatticeCoordinate(minimum.X + size, minimum.Y + random.Next(0, 9), minimum.Z + random.Next(0, 9));
                var local = field.GetLocalDensityInterval(minimum, maximum);
                var global = field.GetDensityInterval(minimum, maximum);
                Assert.IsTrue(global.Minimum <= local.Minimum && local.Maximum <= global.Maximum,
                    $"{minimum}..{maximum}: local [{local.Minimum}, {local.Maximum}] exceeds [{global.Minimum}, {global.Maximum}]");
                for (var z = minimum.Z; z <= maximum.Z; z++)
                for (var y = minimum.Y; y <= maximum.Y; y++)
                for (var x = minimum.X; x <= maximum.X; x++)
                {
                    var density = field.SampleDensity(new LatticeCoordinate(x, y, z));
                    Assert.IsTrue(local.Minimum <= density && density <= local.Maximum,
                        $"({x}, {y}, {z}): {density} outside [{local.Minimum}, {local.Maximum}]");
                }
            }
        }
    }

    [TestMethod]
    public void LocalIntervalsContainEveryRowPathBrickSample()
    {
        // The store samples with the row/SIMD brick path; the bound must hold for those values too.
        foreach (var recipe in new[] { Cohort, Relief })
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        {
            var field = Field(recipe, seed);
            foreach (var key in new LatticeBrick[] { new(3, -1, -1), new(2, 2, -1), new(1, 1, 1), new(-5, -1, 0), new(-3, -3, -3) })
            {
                var store = new PlanetBrickStore(field, PlanetBrickStore.BrickPayloadBytes, 1, DensityIntervalMode.FullSignScan);
                Assert.IsTrue(store.TryGenerate(key));
                using var lease = store.TryAcquire(key)!;
                var local = field.GetLocalDensityInterval(key.Vertex(0, 0, 0), key.Vertex(32, 32, 32));
                for (var z = 0; z < PlanetBrickStore.VertexEdge; z++)
                for (var y = 0; y < PlanetBrickStore.VertexEdge; y++)
                for (var x = 0; x < PlanetBrickStore.VertexEdge; x++)
                {
                    var density = lease.ReadDensity(x, y, z);
                    Assert.IsTrue(local.Minimum <= density && density <= local.Maximum, $"{key} ({x}, {y}, {z})");
                }
            }
        }
    }

    [TestMethod]
    public void WideBoxesFallBackToTheRecipeEnvelope()
    {
        var field = Field(Relief);
        var minimum = new LatticeCoordinate(-4096, -4096, -4096);
        var maximum = new LatticeCoordinate(4096, 4096, 4096);
        Assert.AreEqual(field.GetDensityInterval(minimum, maximum), field.GetLocalDensityInterval(minimum, maximum));
        Assert.ThrowsExactly<ArgumentException>(() => field.GetLocalDensityInterval(new(1, 0, 0), default));
    }

    [TestMethod]
    public void LocalProofCoversSurfaceBandBricksTheRecipeEnvelopeCannot()
    {
        var localOnly = 0;
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        {
            var field = Field(Cohort, seed);
            for (var z = -5; z <= 4; z++)
            for (var y = -5; y <= 4; y++)
            for (var x = -5; x <= 4; x++)
            {
                var key = new LatticeBrick(x, y, z);
                var minimum = key.Vertex(0, 0, 0);
                var maximum = key.Vertex(32, 32, 32);
                var global = field.GetDensityInterval(minimum, maximum).IsSurfaceFree;
                var local = field.GetLocalDensityInterval(minimum, maximum).IsSurfaceFree;
                Assert.IsTrue(local || !global, $"{key}: the local proof must cover every envelope proof.");
                if (local && !global)
                    localOnly++;
            }
        }
        Assert.IsGreaterThan(0, localOnly);
    }

    [TestMethod]
    public void ProvenBricksDeferSamplingAndMaterializeIdenticalPayloadsOnce()
    {
        var field = Field(Cohort, 42);
        var key = new LatticeBrick(-1, -1, -1);
        var proof = Store(field, DensityIntervalMode.ConservativeProof, 2);
        var control = Store(field, DensityIntervalMode.FullSignScan, 2);
        Assert.IsTrue(proof.TryGenerateProfiled(key, out var timing));
        Assert.IsTrue(control.TryGenerate(key));
        Assert.AreEqual(1, timing.DeferredPayloadBricks);
        Assert.AreEqual(1, timing.IntervalProvenBricks);
        Assert.AreEqual(0, timing.FullSignScanBricks);
        Assert.AreEqual(0L, timing.MaterialTicks);
        Assert.AreEqual((long)PlanetBrickStore.BrickPayloadBytes, proof.ChargedPayloadBytes, "The charge is reserved up front.");
        Assert.AreEqual(0L, proof.DeferredSubBlockSamples);

        using (var a = proof.TryAcquire(key)!)
        using (var b = proof.TryAcquire(key)!)
        {
            var barrier = new Barrier(2);
            var reads = new long[2][];
            Parallel.For(0, 2, i =>
            {
                barrier.SignalAndWait();
                var lease = i == 0 ? a : b;
                var values = new long[PlanetBrickStore.VertexCount];
                for (var n = 0; n < values.Length; n++)
                    values[n] = lease.ReadDensity(n % 33, n / 33 % 33, n / (33 * 33));
                reads[i] = values;
            });
            CollectionAssert.AreEqual(reads[0], reads[1]);
            // Each of the 64 deferred sub-blocks is sampled exactly once, also under contention.
            Assert.AreEqual(64L, proof.DeferredSubBlockSamples);
            using var reference = control.TryAcquire(key)!;
            for (var n = 0; n < PlanetBrickStore.VertexCount; n++)
                Assert.AreEqual(reference.ReadDensity(n % 33, n / 33 % 33, n / (33 * 33)), reads[0][n]);
            Assert.AreEqual(reference.ReadMaterial(31, 0, 17), a.ReadMaterial(31, 0, 17));
        }
        Assert.AreEqual(control.Fingerprint(key), proof.Fingerprint(key));
        Assert.AreEqual(64L, proof.DeferredSubBlockSamples);
        Assert.IsTrue(proof.Evict(key));
        Assert.AreEqual(0L, proof.ChargedPayloadBytes);
    }

    [TestMethod]
    public void DeferredDonorsImportWithoutSamplingAndKeepCanonicalValues()
    {
        var field = Field(Cohort, 0);
        var key = new LatticeBrick(6, -1, -1);
        var donor = Store(field, DensityIntervalMode.ConservativeProof, 1);
        Assert.IsTrue(donor.TryGenerate(key));
        var recipient = Store(field, DensityIntervalMode.ConservativeProof, 1);
        Assert.IsTrue(recipient.TryImport(key, donor));
        Assert.AreEqual(0L, donor.DeferredSubBlockSamples);
        Assert.AreEqual(0L, recipient.DeferredSubBlockSamples);
        Assert.AreEqual((long)PlanetBrickStore.BrickPayloadBytes, recipient.ChargedPayloadBytes);
        using var lease = recipient.TryAcquire(key)!;
        Assert.AreEqual(field.SampleDensity(key.Vertex(32, 5, 0)), lease.ReadDensity(32, 5, 0));
        Assert.AreEqual(field.SampleMaterial(key.Vertex(3, 4, 5)), lease.ReadMaterial(3, 4, 5));
        Assert.AreEqual(2L, recipient.DeferredSubBlockSamples, "Only the two sub-blocks read are sampled.");
        Assert.AreEqual(0L, donor.DeferredSubBlockSamples);
    }

    [TestMethod]
    public void PartialDonorsImportTheirSampledBlocksAndKeepCanonicalValues()
    {
        var field = Field(Cohort, 42);
        var key = new LatticeBrick(3, -1, -1);
        var donor = Store(field, DensityIntervalMode.ConservativeProof, 1);
        Assert.IsTrue(donor.TryGenerateProfiled(key, out var timing));
        Assert.AreEqual(0, timing.DeferredPayloadBricks);
        Assert.IsTrue(timing.ProvenSubBlocks is > 0 and < 64, $"{timing.ProvenSubBlocks}");
        var recipient = Store(field, DensityIntervalMode.ConservativeProof, 1);
        Assert.IsTrue(recipient.TryImport(key, donor));
        Assert.AreEqual(0L, recipient.DeferredSubBlockSamples);
        var control = Store(field, DensityIntervalMode.FullSignScan, 1);
        Assert.IsTrue(control.TryGenerate(key));
        Assert.AreEqual(control.Fingerprint(key), recipient.Fingerprint(key));
        Assert.AreEqual((long)timing.ProvenSubBlocks, recipient.DeferredSubBlockSamples,
            "Only the donor's proven blocks are sampled by the recipient.");
        Assert.AreEqual(control.Fingerprint(key), donor.Fingerprint(key));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PartialImportsShareArraysUntilEitherStoreSamplesMore(bool recipientFirst)
    {
        var field = Field(Cohort, 42);
        var key = new LatticeBrick(3, -1, -1);
        var donor = Store(field, DensityIntervalMode.ConservativeProof, 1);
        Assert.IsTrue(donor.TryGenerateProfiled(key, out var timing));
        Assert.IsTrue(timing.ProvenSubBlocks is > 0 and < 64, $"{timing.ProvenSubBlocks}");
        var recipient = Store(field, DensityIntervalMode.ConservativeProof, 1);
        Assert.IsTrue(recipient.TryImport(key, donor));
        var shared = donor.ReadPayload(key);
        Assert.AreSame(shared.Density, recipient.ReadPayload(key).Density);
        Assert.AreSame(shared.Materials, recipient.ReadPayload(key).Materials);
        var density = (long[])shared.Density!.Clone();
        var materials = (ushort[])shared.Materials!.Clone();

        var control = Store(field, DensityIntervalMode.FullSignScan, 1);
        Assert.IsTrue(control.TryGenerate(key));
        var expected = control.Fingerprint(key);
        var (first, second) = recipientFirst ? (recipient, donor) : (donor, recipient);
        Assert.AreEqual(expected, first.Fingerprint(key));
        Assert.AreNotSame(shared.Density, first.ReadPayload(key).Density);
        Assert.AreSame(shared.Density, second.ReadPayload(key).Density);
        Assert.AreEqual(0L, second.DeferredSubBlockSamples);
        Assert.AreEqual(expected, second.Fingerprint(key));
        CollectionAssert.AreEqual(density, shared.Density, "Shared arrays must never be written.");
        CollectionAssert.AreEqual(materials, shared.Materials, "Shared arrays must never be written.");
    }

    [TestMethod]
    public void NeighborsSampledAfterAnImportAreStillCompared()
    {
        var field = Field(Cohort, 42);
        var key = new LatticeBrick(3, -1, -1);
        var neighbor = new LatticeBrick(3, 0, -1);
        var donor = Store(field, DensityIntervalMode.ConservativeProof, 2);
        Assert.IsTrue(donor.TryGenerate(key));
        Assert.IsTrue(donor.TryGenerate(neighbor));
        var recipient = Store(field, DensityIntervalMode.ConservativeProof, 2);
        Assert.IsTrue(recipient.TryImport(key, donor));
        _ = recipient.Fingerprint(key);
        // The recipient sampled the rest of this brick itself, so its donor never compared these vertices.
        var own = recipient.ReadPayload(key).Density!;
        for (var index = 0; index < own.Length; index++)
            own[index]++;
        Assert.ThrowsExactly<InvalidOperationException>(() => recipient.TryImport(neighbor, donor));
    }

    [TestMethod]
    public void CohortMeshesAndPayloadsMatchTheFullSignScanOracle()
    {
        // The portable cold-brick cohort: surface, inside, outside, cube edge and corner windows.
        long haloSamples = 0;
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        {
            var field = Field(Cohort, seed);
            foreach (var minimum in new LatticeBrick[] { new(3, -1, -1), new(-1, -1, -1), new(6, -1, -1), new(2, 2, -1), new(1, 1, 1) })
            {
                var requests = new VolumeMeshRequest[8];
                for (var i = 0; i < requests.Length; i++)
                    requests[i] = new(new(minimum.X + (i & 1), minimum.Y + ((i >> 1) & 1), minimum.Z + (i >> 2)), i == 0 ? 1 : 2);
                var proof = Mesh(field, DensityIntervalMode.ConservativeProof, requests, minimum, out var proofStore, out _, out _);
                var control = Mesh(field, DensityIntervalMode.FullSignScan, requests, minimum, out var controlStore, out _, out var controlBlocks);
                Assert.AreEqual(0, controlBlocks);
                Assert.HasCount(control.Length, proof, $"{seed} {minimum}");
                for (var i = 0; i < proof.Length; i++)
                    Assert.AreEqual(control[i], proof[i], $"{seed} {minimum} triangle {i}");
                // Planning and meshing sample no proven sub-block: halo values are point samples (#211).
                Assert.AreEqual(0L, proofStore.DeferredSubBlockSamples, $"{seed} {minimum}");
                haloSamples += proofStore.HaloPointSamples;
                foreach (var request in requests)
                    Assert.AreEqual(controlStore.Fingerprint(request.Brick), proofStore.Fingerprint(request.Brick));
            }
        }
        Assert.IsGreaterThan(0L, haloSamples, "The cohort must exercise halo reads into proven sub-blocks.");
    }

    [TestMethod]
    public void CountingTrianglesEvaluatesNoSingleVertexOfAProvenNeighbor()
    {
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        {
            var field = Field(Cohort, seed);
            foreach (var minimum in new LatticeBrick[] { new(3, -1, -1), new(-1, -1, -1), new(2, 2, -1), new(1, 1, 1) })
            {
                var store = Store(field, DensityIntervalMode.ConservativeProof, 8);
                var requests = new VolumeMeshRequest[8];
                for (var i = 0; i < requests.Length; i++)
                {
                    requests[i] = new(new(minimum.X + (i & 1), minimum.Y + ((i >> 1) & 1), minimum.Z + (i >> 2)), 1);
                    Assert.IsTrue(store.TryGenerate(requests[i].Brick));
                }
                using var plan = VolumeMeshPlan.TryCreate(store, requests, 1, 1_000_000);
                Assert.IsNotNull(plan);
                // Every cell brick holds its closed range, also the face that the next brick owns.
                Assert.AreEqual(0L, store.HaloPointSamples, $"{seed} {minimum}");
                Assert.AreEqual(0L, store.DeferredSubBlockSamples, $"{seed} {minimum}");
            }
        }
    }

    [TestMethod]
    public void EditedSubBlocksMeshIdenticallyToTheFullSignScanOracle()
    {
        // Carve and fill boxes that cross block and brick boundaries near the surface,
        // including a fill deep inside proven air and a carve inside proven rock.
        var field = Field(Cohort, 42);
        var overlayType = typeof(PlanetBrickStore).Assembly.GetType("Groundwork.Voxels.VolumeEditOverlay")!;
        var source = (IPlanetBrickSource)Activator.CreateInstance(overlayType,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [field], null)!;
        var apply = overlayType.GetMethod("Apply", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var edits = new (LatticeCoordinate Minimum, LatticeCoordinate Maximum, VolumeBrushOperation Operation)[]
        {
            (new(118, -9, -9), new(126, -1, 1), VolumeBrushOperation.Remove),
            (new(150, -20, -20), new(154, -15, -15), VolumeBrushOperation.Add),
            (new(100, 6, -30), new(104, 9, -25), VolumeBrushOperation.Remove),
            (new(127, -2, 7), new(129, 2, 9), VolumeBrushOperation.Add),
        };
        ulong revision = 0;
        foreach (var (minimumEdit, maximumEdit, operation) in edits)
            source = (IPlanetBrickSource)apply.Invoke(source, [new VolumeBrushIntent(revision + 1, revision + 1, revision,
                minimumEdit, maximumEdit, operation, operation == VolumeBrushOperation.Add ? (ushort)7 : (ushort)0),
                4096, (Action)(() => { }), null])!;
        var minimum = new LatticeBrick(3, -1, -1);
        var requests = new VolumeMeshRequest[8];
        for (var i = 0; i < requests.Length; i++)
            requests[i] = new(new(minimum.X + (i & 1), minimum.Y + ((i >> 1) & 1), minimum.Z + (i >> 2)), i < 4 ? 1 : 2);
        var proof = Mesh(source, DensityIntervalMode.ConservativeProof, requests, minimum, out var proofStore, out _, out var provenBlocks);
        var control = Mesh(source, DensityIntervalMode.FullSignScan, requests, minimum, out var controlStore, out _, out _);
        Assert.IsGreaterThan(0L, provenBlocks);
        Assert.AreEqual(0L, proofStore.DeferredSubBlockSamples);
        Assert.HasCount(control.Length, proof);
        for (var i = 0; i < proof.Length; i++)
            Assert.AreEqual(control[i], proof[i], $"triangle {i}");
        foreach (var request in requests)
            Assert.AreEqual(controlStore.Fingerprint(request.Brick), proofStore.Fingerprint(request.Brick));
    }

    [TestMethod]
    public void FlatGroundOnABrickFaceSamplesItsHaloInBlocks()
    {
        // At the pole of a smooth sphere the surface lies just below the face X = 8192 of proven air bricks.
        var recipe = new PlanetLandformRecipe(1, 0, 0, new(1, 0), new(1, 0), new(1, 0), 1, 7, 19);
        var field = new PlanetDensityField(new PlanetDescriptor(World, Planet, 42, PlanetDensityField.GeneratorVersion,
            PlanetDensityField.TerrainSchemaVersion, 1, recipe.ParameterSha256, 8192), recipe);
        var minimum = new LatticeBrick(255, -1, -1);
        var requests = new VolumeMeshRequest[8];
        for (var i = 0; i < requests.Length; i++)
            requests[i] = new(new(minimum.X + (i & 1), minimum.Y + ((i >> 1) & 1), minimum.Z + (i >> 2)), 1);
        var proof = Mesh(field, DensityIntervalMode.ConservativeProof, requests, minimum, out var proofStore, out var deferred, out _);
        var control = Mesh(field, DensityIntervalMode.FullSignScan, requests, minimum, out var controlStore, out _, out _);

        Assert.AreEqual(4, deferred, "The four bricks above the ground are proven air.");
        Assert.HasCount(8192, control);
        CollectionAssert.AreEqual(control, proof);
        Assert.IsLessThanOrEqualTo(8L * PlanetBrickStore.MaximumHaloReads, proofStore.HaloPointSamples);
        // Only the lowest layer of the four bricks is read.
        Assert.AreEqual(4L * 16, proofStore.DeferredSubBlockSamples);
        foreach (var request in requests)
            Assert.AreEqual(controlStore.Fingerprint(request.Brick), proofStore.Fingerprint(request.Brick));
    }

    [TestMethod]
    public void AllProvenWindowsMeshWithoutSamplingAnyPayload()
    {
        var field = Field(Cohort, 42);
        var minimum = new LatticeBrick(-1, -1, -1);
        var requests = new VolumeMeshRequest[8];
        for (var i = 0; i < requests.Length; i++)
            requests[i] = new(new(minimum.X + (i & 1), minimum.Y + ((i >> 1) & 1), minimum.Z + (i >> 2)), 1);
        var triangles = Mesh(field, DensityIntervalMode.ConservativeProof, requests, minimum, out var store, out var deferred, out _);
        Assert.AreEqual(8, deferred);
        Assert.IsEmpty(triangles);
        Assert.AreEqual(0L, store.DeferredSubBlockSamples);
    }

    private static VolumeTriangle[] Mesh(IPlanetBrickSource field, DensityIntervalMode mode, VolumeMeshRequest[] requests,
        LatticeBrick minimum, out PlanetBrickStore store, out int deferred, out long provenBlocks)
    {
        store = Store(field, mode, requests.Length);
        deferred = 0;
        provenBlocks = 0;
        foreach (var request in requests)
        {
            Assert.IsTrue(store.TryGenerateProfiled(request.Brick, out var timing));
            deferred += timing.DeferredPayloadBricks;
            provenBlocks += timing.ProvenSubBlocks;
        }
        using var plan = VolumeMeshPlan.TryCreate(store, requests, 1, 1_000_000)!;
        Assert.IsNotNull(plan);
        var mesh = PlanetVolumeMesher.Build(plan, minimum, 128L * 1024 * 1024);
        Assert.IsNotNull(mesh);
        return mesh.Triangles.ToArray();
    }

    private static PlanetBrickStore Store(IPlanetBrickSource source, DensityIntervalMode mode, int bricks) =>
        new(source, (long)bricks * PlanetBrickStore.BrickPayloadBytes, 2 * bricks, mode);

    private static PlanetDensityField Field(PlanetLandformRecipe recipe, ulong seed = 42) =>
        new(new PlanetDescriptor(World, Planet, seed, PlanetDensityField.GeneratorVersion,
            PlanetDensityField.TerrainSchemaVersion, 1, recipe.ParameterSha256, 128), recipe);
}

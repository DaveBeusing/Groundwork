using System.Reflection;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetBrickRowParityTests
{
    // A wrapper deliberately hides the concrete field/overlay type from brick-store dispatch.
    // Its public calls remain the independent scalar oracle, including Euclidean negative grids.
    [TestMethod]
    [DataRow(0L, 1, false)]
    [DataRow(42L, 2, true)]
    [DataRow(-1L, 17, false)]
    [DataRow(long.MinValue, 31, true)]
    [DataRow(937L, 97, false)]
    [DataRow(123456789L, int.MaxValue, true)]
    public void ColdBrickRowsMatchEveryScalarDensityAndMaterial(long seed, int scale, bool profiled)
    {
        var field = Field(unchecked((ulong)seed), scale);
        AssertPayloadParity(field, new LatticeBrick(-2, -1, 0), profiled);
        AssertPayloadParity(field, new LatticeBrick(0, 0, -1), !profiled);
    }

    [TestMethod]
    public void CanonicalBrickReuseMatchesScalarAcrossNegativeAndPositiveCoarseCells()
    {
        var recipe = new PlanetLandformRecipe(1024, -513, 1281,
            new TerrainReliefLayer(192, 1537), new TerrainReliefLayer(96, 1025),
            new TerrainReliefLayer(24, 193), 48, 7, 19);
        var field = Field(0xDEADBEEF12345678UL, recipe);
        AssertPayloadParity(field, new LatticeBrick(-1, -1, -1), profiled: true);
        AssertPayloadParity(field, new LatticeBrick(2, -2, 2), profiled: false);
        var edge = PlanetDensityField.MaximumCoordinate / PlanetDescriptor.BrickEdge;
        AssertPayloadParity(field, new LatticeBrick(edge - 1, -edge, edge - 1), profiled: false);

        var overlaid = Apply(Overlay(field), new VolumeBrushIntent(1, 1, 0,
            new LatticeCoordinate(-2, -1, -1), new LatticeCoordinate(1, 1, 1),
            VolumeBrushOperation.Add, 23));
        AssertPayloadParity(overlaid, new LatticeBrick(-1, -1, -1), profiled: true);
    }

    [TestMethod]
    public void RowsAtBothDensityDomainEdgesMatchScalarSampling()
    {
        var field = Field(ulong.MaxValue, 17);
        var edge = PlanetDensityField.MaximumCoordinate / PlanetDescriptor.BrickEdge;
        AssertPayloadParity(field, new LatticeBrick(-edge, edge - 1, -edge), profiled: true);
        AssertPayloadParity(field, new LatticeBrick(edge - 1, -edge, edge - 1), profiled: false);
    }

    [TestMethod]
    [DataRow(PlanetGeologyField.GeneratorVersion)]
    [DataRow(PlanetGeologyField.ConnectedGeneratorVersion)]
    [DataRow(PlanetGeologyField.SeamGeneratorVersion)]
    public void GeologyRowsMatchScalarWithCavesAndIndependentEdits(uint version)
    {
        var landform = new PlanetLandformRecipe(83, -777, 1253,
            new(61, 901), new(53, 503), new(23, 149), 19, 7, 19);
        var geology = new PlanetGeologyRecipe(landform, 4, 92, 19, 1, 7, 0, 8, 104,
            65536, 65536, 21, 22, 24, 26);
        var relief = new PlanetConnectedRecipe(geology, 59, 5632, 4096, 2560, 1024);
        var seam = new PlanetSeamRecipe(relief, 5, 4000, 6, 27);
        PlanetDescriptor Describe(string recipe) => new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, version, 1, 1, recipe, 128);
        var field = version switch
        {
            PlanetGeologyField.SeamGeneratorVersion =>
                PlanetTerrainGenerator.CreateSeamed(Describe(seam.ParameterSha256), seam),
            PlanetGeologyField.ConnectedGeneratorVersion =>
                PlanetTerrainGenerator.CreateConnected(Describe(relief.ParameterSha256), relief),
            _ => PlanetTerrainGenerator.Create(Describe(geology.ParameterSha256), geology: geology),
        };
        var added = Apply(Overlay(field), new VolumeBrushIntent(1, 1, 0,
            new LatticeCoordinate(95, -1, -1), new LatticeCoordinate(97, 1, 1),
            VolumeBrushOperation.Add, 21));
        var removed = Apply(added, new VolumeBrushIntent(2, 2, 1,
            new LatticeCoordinate(97, 0, 0), new LatticeCoordinate(98, 1, 1), VolumeBrushOperation.Remove));

        AssertPayloadParity(field, new LatticeBrick(-3, -1, 0), profiled: false);
        AssertPayloadParity(added, new LatticeBrick(2, 0, 0), profiled: true);
        AssertPayloadParity(removed, new LatticeBrick(3, 0, 0), profiled: false);
    }

    [TestMethod]
    public void LandscapeRowsMatchScalarWithEdits()
    {
        var field = PlanetLandscapeTests.Field(42);
        var ground = 8192 + (long)field.SampleDistantElevation(new(0, 8192, 0));
        var key = new LatticeBrick(0, ground >> 5, 0);
        var minimum = new LatticeCoordinate(3, ground - 2, 5);
        var maximum = new LatticeCoordinate(6, ground + 1, 7);
        var added = Apply(Overlay(field), new VolumeBrushIntent(1, 1, 0, minimum, maximum, VolumeBrushOperation.Add, 23));
        var removed = Apply(added, new VolumeBrushIntent(2, 2, 1, minimum, new(4, ground, 6), VolumeBrushOperation.Remove));
        AssertPayloadParity(field, key, profiled: true);
        AssertPayloadParity(added, key, profiled: false);
        AssertPayloadParity(removed, key, profiled: true);
    }

    [TestMethod]
    public void DepositRowsMatchScalarWithEdits()
    {
        var field = PlanetDepositTests.Field(42);
        foreach (var deposit in PlanetDepositTests.Sample(field, 6))
        {
            var middle = PlanetDepositTests.Middle(deposit);
            var key = middle.Locate().Brick;
            var minimum = new LatticeCoordinate(middle.X - 2, middle.Y - 2, middle.Z - 2);
            var removed = Apply(Overlay(field), new VolumeBrushIntent(1, 1, 0, minimum, middle, VolumeBrushOperation.Remove));
            var added = Apply(removed, new VolumeBrushIntent(2, 2, 1, middle, middle, VolumeBrushOperation.Add, 7));
            AssertPayloadParity(field, key, profiled: true);
            AssertPayloadParity(removed, key, profiled: false);
            AssertPayloadParity(added, key, profiled: true);
            foreach (var partial in new[] { field, removed, added })
                AssertRowsMatchScalar(partial, minimum);
        }

        static void AssertRowsMatchScalar(IPlanetBrickSource source, LatticeCoordinate middle)
        {
            Span<ushort> materials = stackalloc ushort[24];
            for (var y = -6; y <= 6; y += 3)
            {
                var row = new LatticeCoordinate(middle.X - 12, middle.Y + y, middle.Z);
                var method = source.GetType().GetMethod(source is PlanetDensityField ? "SampleMaterialRow" : "TrySampleMaterialRow",
                    BindingFlags.Instance | BindingFlags.NonPublic)!;
                if (source is PlanetDensityField)
                    method.CreateDelegate<FieldRowSampler>(source)(row, materials);
                else
                    Assert.IsTrue(method.CreateDelegate<MaterialRowSampler>(source)(row, materials));
                for (var x = 0; x < materials.Length; x++)
                    Assert.AreEqual(source.SampleMaterial(row with { X = row.X + x }), materials[x]);
            }
        }
    }

    private delegate void FieldRowSampler(LatticeCoordinate origin, Span<ushort> values);

    [TestMethod]
    public void ParallelAdjacentBricksUseIndependentRowsAndKeepScalarSharedFaces()
    {
        var field = Field(0xDEADBEEF12345678UL, 11);
        var keys = Enumerable.Range(0, 8).Select(i =>
            new LatticeBrick(-1 + (i & 1), -1 + ((i >> 1) & 1), -1 + (i >> 2))).ToArray();
        var rowStore = new PlanetBrickStore(field, keys.Length * PlanetBrickStore.BrickPayloadBytes, keys.Length);
        var scalar = new ScalarSource(field);
        var scalarStore = new PlanetBrickStore(scalar, keys.Length * PlanetBrickStore.BrickPayloadBytes, keys.Length);
        Parallel.ForEach(keys, key => Assert.IsTrue(Generate(rowStore, key, profiled: true)));
        foreach (var key in keys)
        {
            Assert.IsTrue(scalarStore.TryGenerate(key));
            ComparePayloads(rowStore, scalarStore, key);
        }
        Assert.AreEqual(keys.Length * PlanetBrickStore.VertexCount, scalar.DensityCalls);
        Assert.AreEqual(keys.Length * PlanetBrickStore.CellCount, scalar.MaterialCalls);
    }

    [TestMethod]
    public void AddedThenRemovedOverlayRowsMatchScalarAndDoNotLeakEarlierPayloads()
    {
        var field = Field(42, 13);
        var initial = Overlay(field);
        var added = Apply(initial, new VolumeBrushIntent(1, 1, 0,
            new LatticeCoordinate(-2, -1, -1), new LatticeCoordinate(1, 1, 1),
            VolumeBrushOperation.Add, 23));
        var removed = Apply(added, new VolumeBrushIntent(2, 2, 1,
            new LatticeCoordinate(-1, 0, 0), new LatticeCoordinate(0, 1, 1),
            VolumeBrushOperation.Remove));
        var key = new LatticeBrick(-1, 0, 0);
        AssertPayloadParity(added, key, profiled: true);
        AssertPayloadParity(removed, key, profiled: true);
        AssertPayloadParity(initial, key, profiled: false);

        // Explicit edited values distinguish the snapshots even where the natural surface is solid.
        Assert.AreEqual(Math.Min(field.SampleDensity(new LatticeCoordinate(-1, 0, 0)), -128L),
            added.SampleDensity(new LatticeCoordinate(-1, 0, 0)));
        Assert.AreEqual(128L, removed.SampleDensity(new LatticeCoordinate(-1, 0, 0)));
        Assert.AreEqual((ushort)23, added.SampleMaterial(new LatticeCoordinate(-2, 0, 0)));
        Assert.AreEqual(field.SampleMaterial(new LatticeCoordinate(-2, 0, 0)),
            removed.SampleMaterial(new LatticeCoordinate(-2, 0, 0)));

        // Also exercise an overlay whose baseline is an unsupported concrete source. It must
        // retain the generic scalar fallback rather than assuming a PlanetDensityField.
        var genericOverlay = Apply(Overlay(new ScalarSource(field)),
            new VolumeBrushIntent(1, 1, 0, new LatticeCoordinate(-2, -1, -1),
                new LatticeCoordinate(1, 1, 1), VolumeBrushOperation.Add, 23));
        AssertPayloadParity(genericOverlay, key, profiled: true);
    }

    [TestMethod]
    public void SparseOverlayRowIntersectionsMatchScalarAtBothEditEndpoints()
    {
        var field = Field(42, 13);
        var minimum = new LatticeCoordinate(-2, -1, -1);
        var maximum = new LatticeCoordinate(1, 1, 1);
        var initial = Overlay(field);
        var added = Apply(initial, new VolumeBrushIntent(1, 1, 0, minimum, maximum, VolumeBrushOperation.Add, 23));
        var removed = Apply(initial, new VolumeBrushIntent(1, 1, 0, minimum, maximum, VolumeBrushOperation.Remove));
        var mixed = Apply(added, new VolumeBrushIntent(2, 2, 1, minimum, maximum, VolumeBrushOperation.Remove));
        Assert.AreEqual((ushort)23, added.SampleMaterial(new LatticeCoordinate(-3, 0, 0)));
        Assert.AreEqual((ushort)23, added.SampleMaterial(new LatticeCoordinate(1, 0, 0)));
        Assert.AreEqual(128L, removed.SampleDensity(new LatticeCoordinate(-2, 0, 0)));
        Assert.AreEqual(128L, removed.SampleDensity(new LatticeCoordinate(1, 0, 0)));

        Span<long> density = stackalloc long[8];
        Span<ushort> material = stackalloc ushort[8];
        (int X, int Length)[] intervals = [(-8, 4), (-6, 4), (-6, 5), (-6, 8), (1, 4), (2, 4), (1, 0)];
        foreach (var overlay in new[] { initial, added, removed, mixed })
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var densityRow = overlay.GetType().GetMethod("TrySampleDensityRow", flags);
            var materialRow = overlay.GetType().GetMethod("TrySampleMaterialRow", flags);
            Assert.IsNotNull(densityRow);
            Assert.IsNotNull(materialRow);
            var sampleDensity = densityRow.CreateDelegate<DensityRowSampler>(overlay);
            var sampleMaterial = materialRow.CreateDelegate<MaterialRowSampler>(overlay);

            foreach (var (x, length) in intervals)
            {
                var origin = new LatticeCoordinate(x, 0, 0);
                Assert.IsTrue(sampleDensity(origin, density[..length]));
                Assert.IsTrue(sampleMaterial(origin, material[..length]));
                for (var i = 0; i < length; i++)
                {
                    var key = origin with { X = origin.X + i };
                    Assert.AreEqual(overlay.SampleDensity(key), density[i]);
                    Assert.AreEqual(overlay.SampleMaterial(key), material[i]);
                }
            }
        }
    }

    private delegate bool DensityRowSampler(LatticeCoordinate origin, Span<long> values);
    private delegate bool MaterialRowSampler(LatticeCoordinate origin, Span<ushort> values);

    private static PlanetDensityField Field(ulong seed, int scale)
    {
        var recipe = new PlanetLandformRecipe(scale, -513, 1281,
            new TerrainReliefLayer(Math.Max(1, scale / 2), 1537),
            new TerrainReliefLayer(Math.Max(1, scale / 3), 1025),
            new TerrainReliefLayer(Math.Max(1, scale / 5), 193), scale, 7, 19);
        return Field(seed, recipe);
    }

    private static PlanetDensityField Field(ulong seed, PlanetLandformRecipe recipe)
    {
        var descriptor = new PlanetDescriptor(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), seed, 1, 1, 3,
            recipe.ParameterSha256, 128, cellSizeMeters: 0.5);
        return new PlanetDensityField(descriptor, recipe);
    }

    private static void AssertPayloadParity(IPlanetBrickSource source, LatticeBrick key, bool profiled)
    {
        var rows = new PlanetBrickStore(source, PlanetBrickStore.BrickPayloadBytes, 1);
        var scalar = new ScalarSource(source);
        var baseline = new PlanetBrickStore(scalar, PlanetBrickStore.BrickPayloadBytes, 1);
        Assert.IsTrue(Generate(rows, key, profiled));
        Assert.IsTrue(baseline.TryGenerate(key));
        ComparePayloads(rows, baseline, key);
        Assert.AreEqual(PlanetBrickStore.VertexCount, scalar.DensityCalls);
        Assert.AreEqual(PlanetBrickStore.CellCount, scalar.MaterialCalls);
        Assert.IsTrue(rows.Evict(key));
        Assert.IsTrue(baseline.Evict(key));
        Assert.AreEqual(0L, rows.ChargedPayloadBytes);
        Assert.AreEqual(0L, baseline.ChargedPayloadBytes);
    }

    // Reflection keeps these integration tests outside the production assembly's internals.
    private static bool Generate(PlanetBrickStore store, LatticeBrick key, bool profiled)
    {
        if (!profiled)
            return store.TryGenerate(key);
        var method = typeof(PlanetBrickStore).GetMethod("TryGenerateProfiled", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(method);
        return (bool)method.Invoke(store, [key, null, CancellationToken.None])!;
    }

    private static IPlanetBrickSource Overlay(IPlanetBrickSource source)
    {
        var type = typeof(PlanetBrickStore).Assembly.GetType("Groundwork.Voxels.VolumeEditOverlay");
        Assert.IsNotNull(type);
        var overlay = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [source], culture: null);
        Assert.IsNotNull(overlay);
        return (IPlanetBrickSource)overlay;
    }

    private static IPlanetBrickSource Apply(IPlanetBrickSource overlay, VolumeBrushIntent brush)
    {
        var method = overlay.GetType().GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(method);
        var result = method.Invoke(overlay, [brush, 2048, (Action)(() => { }), null]);
        Assert.IsNotNull(result);
        return (IPlanetBrickSource)result;
    }

    private static void ComparePayloads(PlanetBrickStore rows, PlanetBrickStore scalar, LatticeBrick key)
    {
        using var actual = rows.TryAcquire(key);
        using var expected = scalar.TryAcquire(key);
        Assert.IsNotNull(actual);
        Assert.IsNotNull(expected);
        for (var z = 0; z < PlanetBrickStore.VertexEdge; z++)
        for (var y = 0; y < PlanetBrickStore.VertexEdge; y++)
        for (var x = 0; x < PlanetBrickStore.VertexEdge; x++)
        {
            var reference = expected.ReadDensity(x, y, z);
            var value = actual.ReadDensity(x, y, z);
            if (reference != value)
                Assert.Fail($"Density mismatch at {key.Vertex(x, y, z)}: scalar={reference}, row={value}.");
        }
        for (var z = 0; z < PlanetBrickStore.CellEdge; z++)
        for (var y = 0; y < PlanetBrickStore.CellEdge; y++)
        for (var x = 0; x < PlanetBrickStore.CellEdge; x++)
        {
            var reference = expected.ReadMaterial(x, y, z);
            var value = actual.ReadMaterial(x, y, z);
            if (reference != value)
                Assert.Fail($"Material mismatch at {key.Vertex(x, y, z)}: scalar={reference}, row={value}.");
        }
    }

    private sealed class ScalarSource(IPlanetBrickSource source) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => source.Descriptor;
        public int DensityCalls { get; private set; }
        public int MaterialCalls { get; private set; }

        public long SampleDensity(LatticeCoordinate vertex)
        {
            DensityCalls++;
            return source.SampleDensity(vertex);
        }

        public ushort SampleMaterial(LatticeCoordinate cell)
        {
            MaterialCalls++;
            return source.SampleMaterial(cell);
        }
    }
}

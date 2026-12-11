using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetOpticalEnvelopeTests
{
    private static readonly PlanetLandformRecipe Relief =
        new(61, -512, 1280, new(17, 1536), new(11, 1024), new(5, 192), 13, 7, 19);
    private static readonly BindingFlags InternalStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly Type OverlayType = typeof(PlanetBrickStore).Assembly.GetType("Groundwork.Voxels.VolumeEditOverlay")!;
    private delegate IPlanetBrickSource RestoreOverlay(IPlanetBrickSource baseline, int limit,
        ReadOnlySpan<byte> bytes, Func<ushort, bool> supportsMaterial);

    [TestMethod]
    public void ActualCanonicalSamplesAcrossSeedsDirectionsAndBoundaryStayWithinEnvelope()
    {
        foreach (var seed in new[] { 0UL, 42UL, ulong.MaxValue })
        foreach (var cellSize in new[] { 0.5, 2.0 })
        {
            var field = Field(Relief, seed, 64.25, cellSize);
            var proof = Create(field);
            var negative = 0;
            // Oblique and signed directions traverse inside, relief and exterior vertices.
            for (var x = -76; x <= 76; x += 4)
            for (var y = -76; y <= 76; y += 7)
            for (var z = -76; z <= 76; z += 11)
            {
                var vertex = new LatticeCoordinate(x, y, z);
                if (field.SampleDensity(vertex) >= 0)
                    continue;
                negative++;
                AssertContainsExactly(proof.NegativeVertexRadiusCells, vertex);
            }
            Assert.IsGreaterThan(0, negative);
            Assert.IsGreaterThanOrEqualTo(proof.NegativeVertexRadiusCells * cellSize, proof.NegativeVertexRadiusMeters);
        }
        var flat = Recipe(0);
        foreach (var radius in new[] { 1 + 1.0 / 512, 1 + 3.0 / 512, 32.25 })
        {
            var field = Field(flat, radiusCells: radius);
            var proof = Create(field);
            for (var x = -34; x <= 34; x++)
                if (field.SampleDensity(new LatticeCoordinate(x, 0, 0)) < 0)
                    AssertContainsExactly(proof.NegativeVertexRadiusCells, new(x, 0, 0));
        }
    }

    [TestMethod]
    public void FinalFloatingAdditionExpandsAndFinalRemovalDoesNotRetainHistoricalExpansion()
    {
        var field = Field(Recipe(0));
        var empty = (IPlanetBrickSource)Activator.CreateInstance(OverlayType,
            BindingFlags.Instance | BindingFlags.NonPublic, null, [field], null)!;
        var vertex = new LatticeCoordinate(1000, -2000, 3000);
        var added = Edit(empty, vertex, VolumeBrushOperation.Add);
        var addedProof = Create(added);
        Assert.IsLessThan(0L, added.SampleDensity(vertex));
        AssertContainsExactly(addedProof.NegativeVertexRadiusCells, vertex);
        var removed = Edit(added, vertex, VolumeBrushOperation.Remove);
        Assert.IsGreaterThanOrEqualTo(0L, removed.SampleDensity(vertex));
        Assert.AreEqual(Create(field).NegativeVertexRadiusCells, Create(removed).NegativeVertexRadiusCells);
        AssertContainsExactly(addedProof.NegativeVertexRadiusCells, vertex);
        var match = typeof(PlanetOpticalEnvelope).GetMethod("MatchesSource", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsTrue((bool)match.Invoke(addedProof, [added])!);
        Assert.IsFalse((bool)match.Invoke(addedProof, [removed])!);
        Assert.AreNotEqual(addedProof.OverlaySha256, Create(removed).OverlaySha256);
    }

    [TestMethod]
    public void RestoredMaximumCoordinatesUseOutwardRoundingForEveryFinalNegativeVertex()
    {
        var field = Field(Recipe(0));
        var m = PlanetDensityField.MaximumCoordinate;
        var vertices = new[] { new LatticeCoordinate(-m, -m + 1, m), new(0, m, -m), new(m, m, m) };
        var overlay = Restore(field, vertices.Select(vertex => (vertex, -128L)).ToArray());
        var proof = Create(overlay);
        foreach (var vertex in vertices)
        {
            Assert.AreEqual(-128L, overlay.SampleDensity(vertex));
            AssertContainsExactly(proof.NegativeVertexRadiusCells, vertex);
        }
        Assert.IsTrue(double.IsFinite(proof.NegativeVertexRadiusMeters));
        Assert.AreEqual(field.Descriptor, proof.Descriptor);
    }

    [TestMethod]
    public void EntirelyAirBaselineAndRestoredRemoveHaveZeroNegativeVertexRadius()
    {
        var field = Field(Recipe(-1024), radiusCells: 1);
        Assert.IsGreaterThanOrEqualTo(0L, field.SampleDensity(default(LatticeCoordinate)));
        var baseline = Create(field);
        Assert.AreEqual(0.0, baseline.NegativeVertexRadiusCells);
        Assert.AreEqual(0.0, baseline.NegativeVertexRadiusMeters);
        var vertex = new LatticeCoordinate(900, 0, 0);
        var removed = Restore(field, [(vertex, 128L)]);
        Assert.AreEqual(0.0, Create(removed).NegativeVertexRadiusCells);
    }

    [TestMethod]
    public void UnsupportedCustomAndGeologySourcesCannotBorrowV1Proof()
    {
        var field = Field(Recipe(0));
        Assert.IsNull(TryCreate(new ForwardingSource(field)));
        var geologyRecipe = new PlanetGeologyRecipe(Recipe(0), 12, 32, 19, 3, 7, 32768, 8, 64, 0, 0, 1, 2, 3, 4);
        var descriptor = Descriptor(geologyRecipe.ParameterSha256, PlanetGeologyField.GeneratorVersion);
        Assert.IsNull(TryCreate(new PlanetGeologyField(descriptor, geologyRecipe)));
        Assert.IsEmpty(typeof(PlanetOpticalEnvelope).GetConstructors());
    }

    [TestMethod]
    public void LargestDescriptorAndTinyMetersRemainFiniteAndOutward()
    {
        var flat = Recipe(0);
        var field = new PlanetDensityField(Descriptor(flat.ParameterSha256, 1, radiusMeters: 1,
            cellSize: Math.ScaleB(1, -51)), flat);
        var proof = Create(field);
        Assert.IsTrue(double.IsFinite(proof.NegativeVertexRadiusCells));
        AssertContainsExactly(proof.NegativeVertexRadiusCells, new((1L << 51) - 1, 0, 0));
        var tiny = new PlanetDensityField(Descriptor(flat.ParameterSha256, 1,
            radiusMeters: double.Epsilon, cellSize: double.Epsilon), flat);
        Assert.IsGreaterThan(0.0, Create(tiny).NegativeVertexRadiusMeters);
    }

    private static PlanetOpticalEnvelope Create(IPlanetBrickSource source) =>
        TryCreate(source) ?? throw new AssertFailedException("Expected a supported negative-vertex envelope.");

    private static PlanetOpticalEnvelope? TryCreate(IPlanetBrickSource source)
    {
        object?[] arguments = [source, null];
        var accepted = (bool)typeof(PlanetOpticalEnvelope).GetMethod("TryCreate", InternalStatic)!.Invoke(null, arguments)!;
        if (accepted) Assert.IsNotNull(arguments[1]);
        else Assert.IsNull(arguments[1]);
        return (PlanetOpticalEnvelope?)arguments[1];
    }

    private static IPlanetBrickSource Edit(IPlanetBrickSource overlay, LatticeCoordinate vertex, VolumeBrushOperation operation) =>
        (IPlanetBrickSource)OverlayType.GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [new VolumeBrushIntent(1, 1, 0, vertex, vertex, operation), 64, (Action)(() => { }), null])!;

    private static IPlanetBrickSource Restore(IPlanetBrickSource baseline, (LatticeCoordinate Vertex, long Value)[] rows)
    {
        var bytes = new byte[8 + 32 * rows.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = bytes.AsSpan(8 + 32 * i);
            BinaryPrimitives.WriteInt64LittleEndian(row, rows[i].Vertex.X);
            BinaryPrimitives.WriteInt64LittleEndian(row[8..], rows[i].Vertex.Y);
            BinaryPrimitives.WriteInt64LittleEndian(row[16..], rows[i].Vertex.Z);
            BinaryPrimitives.WriteInt64LittleEndian(row[24..], rows[i].Value);
        }
        return OverlayType.GetMethod("Restore", InternalStatic)!.CreateDelegate<RestoreOverlay>()(
            baseline, VolumeStreamingCoordinator.MaximumOverlaySamples, bytes, _ => true);
    }

    // Independent exact rational comparison of binary64 radius squared against integer norm squared.
    private static void AssertContainsExactly(double radius, LatticeCoordinate vertex)
    {
        Assert.IsTrue(double.IsFinite(radius));
        Assert.IsGreaterThanOrEqualTo(0.0, radius);
        var bits = BitConverter.DoubleToUInt64Bits(radius);
        var exponent = (int)((bits >> 52) & 0x7ff);
        var significand = new BigInteger(bits & ((1UL << 52) - 1));
        if (exponent != 0)
            significand += BigInteger.One << 52;
        var shift = exponent == 0 ? -1074 : exponent - 1023 - 52;
        var squared = significand * significand;
        var norm = (BigInteger)vertex.X * vertex.X + (BigInteger)vertex.Y * vertex.Y + (BigInteger)vertex.Z * vertex.Z;
        if (shift >= 0)
            squared <<= 2 * shift;
        else
            norm <<= -2 * shift;
        Assert.IsGreaterThanOrEqualTo(norm, squared, $"Radius {radius:R} excludes {vertex}.");
    }

    private static PlanetLandformRecipe Recipe(int elevation) =>
        new(61, elevation, elevation, new(17, 0), new(11, 0), new(5, 0), 13, 7, 7);

    private static PlanetDensityField Field(PlanetLandformRecipe recipe, ulong seed = 42,
        double radiusCells = 32, double cellSize = 1) =>
        new(Descriptor(recipe.ParameterSha256, 1, seed, radiusCells * cellSize, cellSize), recipe);

    private static PlanetDescriptor Descriptor(string hash, uint version, ulong seed = 42,
        double radiusMeters = 32, double cellSize = 1) =>
        new(new("00112233-4455-6677-8899-aabbccddeeff"), new("10213243-5465-7687-98a9-bacbdcedfe0f"),
            seed, version, PlanetDensityField.TerrainSchemaVersion, 1, hash, radiusMeters, cellSize);

    private sealed class ForwardingSource(IPlanetBrickSource baseline) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => baseline.Descriptor;
        public long SampleDensity(LatticeCoordinate vertex) => baseline.SampleDensity(vertex);
        public ushort SampleMaterial(LatticeCoordinate cell) => baseline.SampleMaterial(cell);
    }
}

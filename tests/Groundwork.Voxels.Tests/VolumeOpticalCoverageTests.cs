using System.Buffers.Binary;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeEditTests
{
    [TestMethod]
    public async Task OpticalCoverageCachesExactRetainedPublicationAndDoesNotAcquireReaders()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        var readers = run.Coordinator.Statistics.Readers;
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var coverage));
        Assert.IsNotNull(coverage);
        Assert.AreEqual(lease.Info, coverage.Terrain);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var cached));
        Assert.AreSame(coverage, cached);
        Assert.AreEqual(readers, run.Coordinator.Statistics.Readers);
        Assert.IsGreaterThan(coverage.NegativeVertexRadiusMeters, coverage.MeshOuterRadiusMeters);
        Assert.IsTrue(lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), 0.05));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), 4));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(double.NaN, 0, 0), 0));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), double.PositiveInfinity));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), -1));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(0, 0, 0), 0.05));
        run.Coordinator.Stop();
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var stopped)); // Retained cut is not current authority.
        Assert.AreSame(coverage, stopped);
        lease.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.TryGetOpticalCoverage(out _));
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), 0.05));
    }

    [TestMethod]
    public async Task OpticalIncidentCellsAdmitStandingSphereEyeWithoutSamplingUnrelatedHalo()
    {
        var field = (PlanetDensityField)CoreField(1);
        using var run = new EditRun(density: field);
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var coverage));
        Assert.IsNotNull(coverage);
        var readers = run.Coordinator.Statistics.Readers;
        var standingEye = new PlanetVector(129.65, 0, 0);
        var radius = Math.BitIncrement(.2 + 1d / 16);
        // Independent source fact: the old extra halo reaches non-positive terrain
        // although that sample is outside every cell incident to this near ball.
        Assert.IsLessThanOrEqualTo(0L, field.SampleDensity(new LatticeCoordinate(128, 0, 0)));
        Assert.IsTrue(lease.TryProveOpticalNearClearance(coverage, standingEye, radius));
        Assert.AreEqual(readers, run.Coordinator.Statistics.Readers);
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(128, 0, 0), 0),
            "A non-positive terrain sample is never an empty-space proof.");
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(129, 0, 0), 1),
            "Closed lower-boundary touching must retain the adjacent surface cell.");
    }

    [TestMethod]
    public async Task OpticalIncidentGridRetainsFineBoundaryAnd125SampleCaps()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var coverage));
        Assert.IsNotNull(coverage);
        Assert.IsTrue(lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), 1.49),
            "The positive incident grid has exactly five vertices per axis (125 total).");
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(152.5, .5, .5), 1.5),
            "Exact closed integer endpoints require six vertices; caps must refuse, never trim the grid.");
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(coverage.FineMinimum.X, 0, 0), 0));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(coverage.FineMaximum.X, 0, 0), 0));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(double.MaxValue, 0, 0), .2));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), double.MaxValue));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(coverage, new(152, 0, 0), double.NaN));
    }

    [TestMethod]
    public async Task OpticalIncidentProofCannotCrossGenerationButRetainedCutKeepsItsOwnProof()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        using var before = run.Coordinator.TryRead();
        Assert.IsNotNull(before);
        Assert.IsTrue(before.TryGetOpticalCoverage(out var oldProof));
        Assert.IsNotNull(oldProof);
        run.Hold(); // Existing movement publication protocol revokes the active frame first.
        await run.StreamAt(new(160, 0, 0), 1);
        using var after = run.Coordinator.TryRead();
        Assert.IsNotNull(after);
        Assert.AreNotEqual(before.Info.Generation, after.Info.Generation);
        Assert.IsFalse(after.TryProveOpticalNearClearance(oldProof, new(129.65, 0, 0), .2625));
        Assert.IsTrue(before.TryProveOpticalNearClearance(oldProof, new(129.65, 0, 0), .2625),
            "Retained immutable geometry is not current-frame authority, but its own proof remains bound to that cut.");
    }
    [TestMethod]
    public async Task OpticalCacheChargesOnceAndDisposalReleasesOptionalMetadata()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        var before = run.Coordinator.Statistics.Used.CpuBytes;
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var coverage));
        Assert.IsNotNull(coverage);
        Assert.AreEqual(before + 1024, run.Coordinator.Statistics.Used.CpuBytes);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var repeated));
        Assert.AreSame(coverage, repeated);
        Assert.AreEqual(before + 1024, run.Coordinator.Statistics.Used.CpuBytes);
        lease.Dispose();
        // Reader disposal also releases its pre-existing reader charge. Compare against
        // a fresh unprepared lease on the same live publication to isolate metadata.
        using var fresh = run.Coordinator.TryRead();
        Assert.IsNotNull(fresh);
        Assert.AreEqual(before, run.Coordinator.Statistics.Used.CpuBytes);
        Assert.IsTrue(fresh.TryGetOpticalCoverage(out _));
        Assert.AreEqual(before + 1024, run.Coordinator.Statistics.Used.CpuBytes);
    }
    [TestMethod]
    public async Task OpticalRegistrationRetainsMetadataButViewRevocationStillDeniesCurrentFrame()
    {
        using var run = new EditRun(density: (PlanetDensityField)CoreField(1));
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        using var registration = run.Coordinator.TryRegisterFrame(lease.Info.Generation, run.Coordinator.View, 1);
        Assert.IsNotNull(registration);
        Assert.IsTrue(registration.TryGetOpticalCoverage(out var coverage));
        Assert.IsNotNull(coverage);
        Assert.IsTrue(run.Coordinator.IsCurrentFrame(registration));
        Assert.IsTrue(registration.TryProveOpticalNearClearance(coverage, new(152, 0, 0), 0.05));
        run.Hold();
        Assert.IsFalse(run.Coordinator.IsCurrentFrame(registration));
        Assert.IsTrue(registration.TryGetOpticalCoverage(out var retained));
        Assert.AreSame(coverage, retained);
        registration.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => registration.TryGetOpticalCoverage(out _));
    }

    [TestMethod]
    public async Task OpticalCoverageRejectsForeignProofEvenWhenDescriptorsAndPublicationsMatch()
    {
        var field = (PlanetDensityField)CoreField(1);
        using var first = new EditRun(density: field);
        using var second = new EditRun(density: field);
        await first.BuildInitial();
        await second.BuildInitial();
        using var firstLease = first.Coordinator.TryRead();
        using var secondLease = second.Coordinator.TryRead();
        Assert.IsNotNull(firstLease);
        Assert.IsNotNull(secondLease);
        Assert.IsTrue(firstLease.TryGetOpticalCoverage(out var proof));
        Assert.IsNotNull(proof);
        Assert.IsFalse(secondLease.TryProveOpticalNearClearance(proof, new(152, 0, 0), 0.05));
    }

    [TestMethod]
    public async Task OpticalCoverageIncludesFloatingEditAndRejectsPreNearWall()
    {
        var field = (PlanetDensityField)CoreField(1);
        using var baseline = new EditRun(density: field);
        await baseline.BuildInitial();
        using var beforeLease = baseline.Coordinator.TryRead();
        Assert.IsNotNull(beforeLease);
        Assert.IsTrue(beforeLease.TryGetOpticalCoverage(out var before));
        Assert.IsNotNull(before);
        // A supported volumetric addition has an interior large enough for the mesher's
        // gradient stencil. A lone negative vertex can fail existing outward-winding validation.
        const int edge = 5;
        var overlay = new byte[8 + 32 * edge * edge * edge];
        BinaryPrimitives.WriteInt32LittleEndian(overlay, edge * edge * edge);
        var offset = 8;
        // Overlay canonical order is X, then Y, then Z; these are all final density writes.
        for (var x = 150; x <= 154; x++)
        for (var y = -2; y <= 2; y++)
        for (var z = -2; z <= 2; z++)
        {
            var row = overlay.AsSpan(offset, 32);
            BinaryPrimitives.WriteInt64LittleEndian(row, x);
            BinaryPrimitives.WriteInt64LittleEndian(row[8..], y);
            BinaryPrimitives.WriteInt64LittleEndian(row[16..], z);
            BinaryPrimitives.WriteInt64LittleEndian(row[24..], -128);
            offset += 32;
        }
        using var edited = new EditRun(density: field, restored: overlay, restoredRevision: 7);
        await edited.BuildInitial();
        using var lease = edited.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var after));
        Assert.IsNotNull(after);
        Assert.IsGreaterThan(before.NegativeVertexRadiusMeters, after.NegativeVertexRadiusMeters);
        Assert.AreEqual(7UL, after.Terrain.TerrainRevision);
        Assert.AreNotEqual(before.OverlaySha256, after.OverlaySha256);
        Assert.IsFalse(lease.TryProveOpticalNearClearance(after, new(152, 0, 0), 0.05));
        Assert.IsFalse(lease.TryProveOpticalNearClearance(before, new(152, 0, 0), 0.05));
    }

    [TestMethod]
    public async Task OpticalMeshRadiusBoundsDrawnVerticesInsteadOfUnseenMountains()
    {
        // Mountains far away from this window raise the source envelope, not the drawn meshes.
        var recipe = new PlanetLandformRecipe(64, -512, 512, new(96, 4096), new(48, 4096), new(16, 128), 8, 7, 19);
        var field = new PlanetDensityField(new(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, recipe.ParameterSha256, 128, 1), recipe);
        using var run = new EditRun(density: field);
        await run.BuildInitial();
        using var lease = run.Coordinator.TryRead();
        Assert.IsNotNull(lease);
        Assert.IsTrue(lease.TryGetOpticalCoverage(out var coverage));
        Assert.IsNotNull(coverage);

        var outermost = 0d;
        foreach (var mesh in lease.Meshes)
        {
            var radius = 0d;
            foreach (var triangle in mesh.Triangles)
            foreach (var position in new[] { triangle.A.Position, triangle.B.Position, triangle.C.Position })
                radius = Math.Max(radius, Math.Sqrt(Math.Pow(mesh.Origin.X + (double)position.X, 2) +
                    Math.Pow(mesh.Origin.Y + (double)position.Y, 2) + Math.Pow(mesh.Origin.Z + (double)position.Z, 2)));
            Assert.IsGreaterThanOrEqualTo(radius, mesh.OuterRadiusCells);
            Assert.IsLessThan(radius + 1e-6, mesh.OuterRadiusCells);
            outermost = Math.Max(outermost, radius);
        }
        Assert.IsGreaterThan(0d, outermost);
        Assert.IsGreaterThanOrEqualTo(outermost + 4, coverage.MeshOuterRadiusMeters);
        Assert.IsLessThan(outermost + 4.001, coverage.MeshOuterRadiusMeters);
        Assert.IsLessThan(coverage.NegativeVertexRadiusMeters, coverage.MeshOuterRadiusMeters);
    }

    [TestMethod]
    public void OpticalMeshRadiusIsOutwardEmptyIsZeroAndNonFiniteStaysNonFinite()
    {
        var descriptor = ((PlanetDensityField)CoreField(1)).Descriptor;
        PlanetVolumeMesh Mesh(params VolumeTriangle[] triangles) =>
            new(descriptor, new(1L << 40, -3, 5), 1, 0, "plan", triangles);
        VolumeVertex At(float x) => new(new(x, 3, -5), default, 0);
        Assert.AreEqual(0d, Mesh().OuterRadiusCells);
        Assert.IsGreaterThan((1L << 40) + 2.5, Mesh(new VolumeTriangle(At(1), At(2.5f), At(0))).OuterRadiusCells);
        Assert.IsFalse(double.IsFinite(Mesh(new VolumeTriangle(At(1), At(float.NaN), At(0))).OuterRadiusCells));
        Assert.IsFalse(double.IsFinite(Mesh(new VolumeTriangle(At(1), At(0), At(float.PositiveInfinity))).OuterRadiusCells));
    }

    [TestMethod]
    public async Task OpticalCoverageDoesNotTrustMatchingDescriptorOnUnsupportedSource()
    {
        using var custom = new EditRun();
        await custom.BuildInitial();
        using var customLease = custom.Coordinator.TryRead();
        Assert.IsNotNull(customLease);
        Assert.IsFalse(customLease.TryGetOpticalCoverage(out _));
        using var geology = CoreRun(CoreField(2));
        await geology.BuildInitial();
        using var geologyLease = geology.Coordinator.TryRead();
        Assert.IsNotNull(geologyLease);
        Assert.IsFalse(geologyLease.TryGetOpticalCoverage(out _));
        Assert.IsEmpty(typeof(VolumeOpticalCoverage).GetConstructors());
    }
}

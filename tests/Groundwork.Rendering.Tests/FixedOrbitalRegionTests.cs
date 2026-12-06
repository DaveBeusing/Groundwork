using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class FixedOrbitalRegionTests
{
    private static readonly Vector3[] Vertices = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
    private static readonly RenderMeshInstance Marker = new(RenderMesh.Create(Vertices, [0, 1, 2, 2, 1, 0]), Vector3.Zero);

    [TestMethod]
    public void FixedOrbitalRegionKeepsAllTilesAndSeparateMarkerOutsideGenericLimit()
    {
        var tiles = Tiles();
        var first = tiles[0];
        var region = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: false);
        tiles[0] = default;

        Assert.AreEqual(97, region.Instances.Length);
        Assert.AreEqual(first, region.Instances[0]);
        Assert.AreEqual(Marker, region.Instances[^1]);
        Assert.IsFalse(region.UsesOrbitalHorizon);
        var replacement = RendererFrameAdmission.CreateWithMeshRegionReplacement().MeshRegionReplacement!;
        Assert.AreEqual(MeshReplacementSubmissionResult.InvalidRegion, replacement.TrySubmitMeshRegion(1, region));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderMeshRegion(tiles));
    }

    [TestMethod]
    public void FixedOrbitalGroupingOnlyDisablesBothBoundsTestsWithoutChangingGeometry()
    {
        var tiles = ClosedCubeTiles();
        var ordinary = new RenderMeshRegion([tiles[0], Marker]);
        var existing = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: false);
        var uncullable = RenderMeshRegion.CreateFixedOrbital(tiles, Marker,
            enableHorizonCulling: false, enableFrustumCulling: false);
        var culled = RenderMeshRegion.CreateFixedOrbital(tiles, Marker,
            enableHorizonCulling: true, enableFrustumCulling: true);

        Assert.IsTrue(ordinary.UsesFrustumCulling);
        Assert.IsTrue(existing.UsesFrustumCulling, "The existing overload retains its original default.");
        Assert.IsFalse(uncullable.UsesFrustumCulling);
        Assert.IsFalse(uncullable.UsesOrbitalHorizon);
        Assert.IsTrue(culled.UsesFrustumCulling);
        Assert.IsTrue(culled.UsesOrbitalHorizon);
        CollectionAssert.AreEqual(existing.Instances.ToArray(), uncullable.Instances.ToArray());
        CollectionAssert.AreEqual(existing.Instances.ToArray(), culled.Instances.ToArray());
        var replacement = RendererFrameAdmission.CreateWithMeshRegionReplacement().MeshRegionReplacement!;
        Assert.AreEqual(MeshReplacementSubmissionResult.InvalidRegion, replacement.TrySubmitMeshRegion(1, uncullable));
    }

    [TestMethod]
    public void FixedOrbitalRegionRejectsInvalidShapeAndCanKeepHorizonDisabled()
    {
        var tiles = Tiles();
        Assert.IsFalse(RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: false).UsesOrbitalHorizon);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            RenderMeshRegion.CreateFixedOrbital(tiles.AsSpan(1), Marker, enableHorizonCulling: false));
        Assert.ThrowsExactly<ArgumentException>(() =>
            RenderMeshRegion.CreateFixedOrbital(tiles, default, enableHorizonCulling: false));
        tiles[0] = new RenderMeshInstance(tiles[0].Mesh, Vector3.UnitX);
        Assert.ThrowsExactly<ArgumentException>(() =>
            RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: false));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FixedOrbitalRegionProvesExactClosedShellOnlyWhenExplicitlyEnabled(bool projectToReliefSphere)
    {
        var tiles = ClosedCubeTiles();
        if (projectToReliefSphere)
        {
            // Representative cube-sphere relief with identical evaluation at
            // shared positions, as in the consumer's canonical sample table.
            for (var tile = 0; tile < tiles.Length; tile++)
            {
                var mesh = tiles[tile].Mesh;
                var positions = mesh.Positions.ToArray();
                for (var vertex = 0; vertex < positions.Length; vertex++)
                {
                    var point = positions[vertex];
                    var radius = 4_096f + point.X * 512 + point.Y * point.Z * 256;
                    positions[vertex] = Vector3.Normalize(point) * radius;
                }
                tiles[tile] = new(RenderMesh.Create(positions, mesh.Indices), Vector3.Zero);
            }
        }
        Assert.IsFalse(RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: false).UsesOrbitalHorizon);
        Assert.IsTrue(RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: true).UsesOrbitalHorizon);
        // Numerical radius bounds alone cannot prove closure for repeated open patches.
        Assert.IsTrue(OrbitalHorizon.TryGetClosedShellRadiusBounds(Tiles(), Vector3.Zero, out _, out _));
        Assert.IsFalse(RenderMeshRegion.CreateFixedOrbital(Tiles(), Marker, enableHorizonCulling: true).UsesOrbitalHorizon);
    }

    [TestMethod]
    [DataRow("duplicate-tile")]
    [DataRow("duplicate-triangle")]
    [DataRow("reversed-triangle")]
    [DataRow("degenerate-triangle")]
    [DataRow("open-seam")]
    [DataRow("centre-outside")]
    public void UnprovenShellsFailOpenWithoutRejectingGroupedGeometry(string defect)
    {
        var tiles = ClosedCubeTiles();
        var mesh = tiles[0].Mesh;
        var positions = mesh.Positions.ToArray();
        var indices = mesh.Indices.ToArray();
        switch (defect)
        {
            case "duplicate-tile":
                tiles[0] = tiles[1];
                break;
            case "duplicate-triangle":
                indices.AsSpan(3, 3).CopyTo(indices);
                Replace();
                break;
            case "reversed-triangle":
                (indices[0], indices[1]) = (indices[1], indices[0]);
                Replace();
                break;
            case "degenerate-triangle":
                indices[0] = indices[1];
                Replace();
                break;
            case "open-seam":
                // One ULP is still an opening. It must not be welded away.
                positions[0].Z = MathF.BitIncrement(positions[0].Z);
                Replace();
                break;
            case "centre-outside":
                for (var tile = 0; tile < tiles.Length; tile++)
                    tiles[tile] = new(RenderMesh.Create(tiles[tile].Mesh.Positions.ToArray()
                        .Select(position => position + new Vector3(4, 0, 0)).ToArray(), tiles[tile].Mesh.Indices), Vector3.Zero);
                break;
            default:
                Assert.Fail("Unknown fixture defect.");
                break;
        }

        var region = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: true);
        Assert.AreEqual(97, region.Instances.Length);
        Assert.IsFalse(region.UsesOrbitalHorizon, defect);

        void Replace() => tiles[0] = new(RenderMesh.Create(positions, indices), Vector3.Zero);
    }

    [TestMethod]
    public void RebuiltEditedShellRechecksClosureIndependentlyOfPriorImmutableProof()
    {
        var tiles = ClosedCubeTiles();
        var prior = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: true);
        var previousFirst = prior.Instances[0];
        // Apply the same inward relief edit at every occurrence of one shared vertex.
        for (var tile = 0; tile < tiles.Length; tile++)
        {
            var mesh = tiles[tile].Mesh;
            var positions = mesh.Positions.ToArray();
            for (var vertex = 0; vertex < positions.Length; vertex++)
                if (positions[vertex] == Vector3.UnitZ)
                    positions[vertex] *= .5f;
            tiles[tile] = new(RenderMesh.Create(positions, mesh.Indices), Vector3.Zero);
        }
        var edited = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: true);
        Assert.IsTrue(edited.UsesOrbitalHorizon);
        Assert.IsTrue(OrbitalHorizon.TryGetClosedShellRadiusBounds(
            prior.Instances[..RenderMeshRegion.FixedOrbitalTileCount], Vector3.Zero, out var priorInner, out _));
        Assert.IsTrue(OrbitalHorizon.TryGetClosedShellRadiusBounds(
            edited.Instances[..RenderMeshRegion.FixedOrbitalTileCount], Vector3.Zero, out var editedInner, out _));
        Assert.IsLessThan(priorInner, editedInner);

        // Destructive replacement opens the newly supplied revision only.
        tiles[0] = tiles[1];
        var opened = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, enableHorizonCulling: true);
        Assert.IsFalse(opened.UsesOrbitalHorizon);
        Assert.IsTrue(prior.UsesOrbitalHorizon);
        Assert.IsTrue(edited.UsesOrbitalHorizon);
        Assert.AreEqual(previousFirst, prior.Instances[0]);
    }

    [TestMethod]
    public void WorldCoreRadiusCanOnlyReduceTheGeometricOccluder()
    {
        var tiles = ClosedCubeTiles();
        var limited = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, true, true, .25);
        var oversized = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, true, true, 100);
        Assert.IsTrue(limited.UsesOrbitalHorizon);
        Assert.IsTrue(oversized.UsesOrbitalHorizon);
        CollectionAssert.AreEqual(limited.Instances.ToArray(), oversized.Instances.ToArray());
        var shellProperty = typeof(RenderMeshRegion).GetProperty("OrbitalShell",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var limitedShell = ((double Inner, double Outer))shellProperty.GetValue(limited)!;
        var largeShell = ((double Inner, double Outer))shellProperty.GetValue(oversized)!;
        Assert.AreEqual(.25, limitedShell.Inner);
        Assert.IsTrue(largeShell.Inner < 1.01 && largeShell.Inner > .99);
        Assert.AreEqual(largeShell.Outer, limitedShell.Outer);
        // A far-side group hidden by the closed rendered cube remains visible when
        // a shaft/edit means only the smaller world core can be trusted as opaque.
        Assert.IsTrue(OrbitalMeshBounds.TryCreate([new Vector3(.5f, 0, -.9f)], Vector3.Zero, out var group));
        Assert.IsTrue(OrbitalHorizon.TryCreate(new(0, 0, 4), Vector3.Zero,
            largeShell.Inner, largeShell.Outer, 0, out var largeHorizon));
        Assert.IsTrue(OrbitalHorizon.TryCreate(new(0, 0, 4), Vector3.Zero,
            limitedShell.Inner, limitedShell.Outer, 0, out var smallHorizon));
        Assert.IsTrue(largeHorizon.IsOccluded(group));
        Assert.IsFalse(smallHorizon.IsOccluded(group));
    }

    [TestMethod]
    [DataRow(0d)]
    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void UnavailableWorldCoreRetainsAllGeometryAndFrustumPolicy(double radius)
    {
        var tiles = ClosedCubeTiles();
        var region = RenderMeshRegion.CreateFixedOrbital(tiles, Marker, true, false, radius);
        Assert.IsFalse(region.UsesOrbitalHorizon);
        Assert.IsFalse(region.UsesFrustumCulling);
        Assert.AreEqual(97, region.Instances.Length);
        CollectionAssert.AreEqual(tiles, region.Instances[..tiles.Length].ToArray());
    }

    private static RenderMeshInstance[] ClosedCubeTiles()
    {
        const int tilesPerSide = 4, cells = 16, row = cells + 1;
        var tiles = new List<RenderMeshInstance>(RenderMeshRegion.FixedOrbitalTileCount);
        Vector3[] normals = [Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitZ];
        foreach (var normal in normals)
        {
            var axis = MathF.Abs(normal.Y) > .5f ? Vector3.UnitZ : Vector3.UnitY;
            var horizontal = Vector3.Cross(axis, normal);
            var vertical = Vector3.Cross(normal, horizontal);
            for (var tileY = 0; tileY < tilesPerSide; tileY++)
            for (var tileX = 0; tileX < tilesPerSide; tileX++)
            {
                var positions = new Vector3[row * row];
                for (var y = 0; y < row; y++)
                for (var x = 0; x < row; x++)
                {
                    var u = (tileX * cells + x) * (2f / (tilesPerSide * cells)) - 1;
                    var v = (tileY * cells + y) * (2f / (tilesPerSide * cells)) - 1;
                    positions[y * row + x] = normal + u * horizontal + v * vertical;
                }
                var indices = new uint[cells * cells * 6];
                var next = 0;
                for (uint y = 0; y < cells; y++)
                for (uint x = 0; x < cells; x++)
                {
                    var a = y * row + x;
                    indices[next++] = a;
                    indices[next++] = a + 1;
                    indices[next++] = a + row;
                    indices[next++] = a + 1;
                    indices[next++] = a + row + 1;
                    indices[next++] = a + row;
                }
                tiles.Add(new(RenderMesh.Create(positions, indices), Vector3.Zero));
            }
        }
        return tiles.ToArray();
    }

    private static RenderMeshInstance[] Tiles()
    {
        // This artificial fixture exercises bounded admission without claiming a closed shell.
        var indices = new uint[512 * 3];
        for (var index = 0; index < indices.Length; index++)
            indices[index] = (uint)(index % 3);
        var tile = new RenderMeshInstance(RenderMesh.Create(Vertices, indices), Vector3.Zero);
        return Enumerable.Repeat(tile, RenderMeshRegion.FixedOrbitalTileCount).ToArray();
    }
}

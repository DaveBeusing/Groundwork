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

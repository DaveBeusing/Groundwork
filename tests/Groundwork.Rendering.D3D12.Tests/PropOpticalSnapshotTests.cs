using System.Numerics;
using System.Reflection;
using Groundwork.Rendering;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropOpticalSnapshotTests
{
    private static readonly BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Guid World = new("4601ac86-e628-46f1-8b7d-e458ce31618a");
    private static readonly PropPublication Publication = new(World, 1, 1, 1);
    private static readonly VolumePublicationInfo Terrain = new(1, 1, new(1, 1, default), default, 2, new string('a', 64));
    private static readonly PropCellKey Cell = new(0, 0, 0);

    [TestMethod]
    public void EmptyCompletedSceneSnapshotBindsExactStreamPublicationAndMutationVersion()
    {
        var stream = Create();
        CompleteEmpty(stream);
        var snapshot = Snapshot(stream, World, Terrain);
        Assert.IsNotNull(snapshot);
        Assert.IsTrue(Matches(stream, snapshot, World, Terrain));
        var other = Create();
        CompleteEmpty(other);
        Assert.IsFalse(Matches(other, snapshot, World, Terrain));
        Assert.IsFalse(Matches(stream, snapshot, Guid.NewGuid(), Terrain));
        Assert.IsFalse(Matches(stream, snapshot, World, Terrain with { Generation = 2 }));
        var view = typeof(D3D12PropCells).GetField("ViewVersion", Internal)!.GetValue(stream);
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(Cell, 1, out _));
        Assert.AreEqual(view, typeof(D3D12PropCells).GetField("ViewVersion", Internal)!.GetValue(stream));
        Assert.IsFalse(Matches(stream, snapshot, World, Terrain));
        Assert.IsNull(Snapshot(stream, World, Terrain));
    }

    [TestMethod]
    public void UnrequestedTransparentOrDifferentInstalledCutNeverGetsSnapshot()
    {
        var stream = Create();
        Assert.IsNull(Snapshot(stream, World, Terrain));
        CompleteEmpty(stream);
        Assert.IsNull(Snapshot(stream, World, Terrain with { TerrainRevision = 2 }));
        Assert.IsNull(Snapshot(stream, World, Terrain with { View = new(2, 1, default) }));
        Assert.IsNull(Snapshot(stream, Guid.NewGuid(), Terrain));
        var transparent = Create(true);
        CompleteEmpty(transparent);
        Assert.IsNull(Snapshot(transparent, World, Terrain));
    }

    private static D3D12PropCells Create(bool transparent = false)
    {
        var mesh = RenderMesh.Create([new Vector3(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0u, 1u, 2u]);
        var stream = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 10, 15), mesh, mesh) { Transparent = transparent }]);
        stream.Publish(Publication, [Cell]);
        return stream;
    }
    private static void CompleteEmpty(D3D12PropCells stream)
    {
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(Cell, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, default, []));
        var admission = (PropCellAdmission)typeof(D3D12PropCells).GetField("Admission", Internal)!.GetValue(stream)!;
        Assert.AreEqual(PropCellResult.Accepted, admission.TryInstall(request));
    }
    private static object? Snapshot(D3D12PropCells stream, Guid world, VolumePublicationInfo terrain)
    {
        object?[] arguments = [world, terrain, default(PropPoint), 1d, null];
        var success = (bool)typeof(D3D12PropCells).GetMethod("TryGetOpticalOpaqueBounds", Internal)!.Invoke(stream, arguments)!;
        return success ? arguments[4] : null;
    }
    private static bool Matches(D3D12PropCells stream, object snapshot, Guid world, VolumePublicationInfo terrain) =>
        (bool)typeof(D3D12PropCells).GetMethod("MatchesOpticalSnapshot", Internal)!.Invoke(stream, [snapshot, world, terrain])!;
}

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
    public void UnrequestedOrDifferentInstalledCutNeverGetsSnapshotButDormantTransparencyIsAllowed()
    {
        var stream = Create();
        Assert.IsNull(Snapshot(stream, World, Terrain));
        CompleteEmpty(stream);
        Assert.IsNull(Snapshot(stream, World, Terrain with { TerrainRevision = 2 }));
        Assert.IsNull(Snapshot(stream, World, Terrain with { View = new(2, 1, default) }));
        Assert.IsNull(Snapshot(stream, Guid.NewGuid(), Terrain));
        var transparent = Create(true);
        CompleteEmpty(transparent);
        Assert.IsNotNull(Snapshot(transparent, World, Terrain));
    }

    [TestMethod]
    public void PendingStagedAndOffscreenResidentGhostInvalidateSnapshotUntilActualRemoval()
    {
        var mesh = RenderMesh.Create([new Vector3(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0u, 1u, 2u]);
        var ghost = new PropCellKey(1, 0, 0);
        var stream = new D3D12PropCells(new(2, 2, 2, 2, 4), 1, 42, 1,
            [new(new(1, 1, 2, 40, 10, 15), mesh, mesh),
             new(new(2, 2, 2, 40, 10, 15), mesh, mesh) { Transparent = true }]);
        stream.Publish(Publication, [Cell, ghost]);
        CompleteEmpty(stream);
        CompleteEmpty(stream, ghost);
        Assert.IsTrue(stream.HasTransparentAssets, "Legacy capability semantics remain unchanged.");
        var old = Snapshot(stream, World, Terrain);
        Assert.IsNotNull(old);
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(ghost, 1, out var request));
        Assert.IsNull(Snapshot(stream, World, Terrain));
        Assert.IsFalse(Matches(stream, old, World, Terrain));
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, new(1000, 0, 0),
            [new(0, 1, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        Assert.IsNull(Snapshot(stream, World, Terrain));
        InstallForSnapshot(stream, request);
        Assert.IsNull(Snapshot(stream, World, Terrain), "Range and visibility must never hide a resident transparent actor from this proof.");
        Assert.IsTrue(stream.TryReviseCoverage(Publication, [Cell], [ghost], [], 1));
        var removed = Snapshot(stream, World, Terrain);
        Assert.IsNotNull(removed);
        Assert.IsFalse(Matches(stream, old, World, Terrain));
        Assert.IsTrue(Matches(stream, removed, World, Terrain));
    }

    [TestMethod]
    public void NativeModelOpacityComesFromTheCopiedAssetRegistry()
    {
        var mesh = RenderMesh.Create([new Vector3(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0u, 1u, 2u]);
        D3D12PropAsset[] callerAssets = [new(new(1, 1, 2, 40, 10, 15), mesh, mesh)];
        var stream = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, callerAssets);
        callerAssets[0] = callerAssets[0] with { Transparent = true };
        stream.Publish(Publication, [Cell]);
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(Cell, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, new(100, 0, 0),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        InstallForSnapshot(stream, request);
        Assert.IsFalse(stream.HasTransparentAssets);
        Assert.IsFalse(stream.Assets[0].Transparent);
        Assert.IsNotNull(Snapshot(stream, World, Terrain));
    }

    [TestMethod]
    public void DiagnosticDistinguishesPublicationAndMissingDispositionWithoutChangingSnapshotDecision()
    {
        var stream = Create();
        Assert.IsFalse(stream.TryGetOpticalOpaqueBoundsDiagnostic(Guid.NewGuid(), Terrain, default, 1,
            out _, out var mismatch));
        Assert.AreEqual(PropOpticalRefusalReason.PublicationMismatch, mismatch);
        Assert.IsFalse(stream.TryGetOpticalOpaqueBoundsDiagnostic(World, Terrain, default, 1,
            out _, out var missing));
        Assert.AreEqual(PropOpticalRefusalReason.MissingCoveredDisposition, missing);
        CompleteEmpty(stream);
        Assert.IsTrue(stream.TryGetOpticalOpaqueBoundsDiagnostic(World, Terrain, default, 1,
            out var snapshot, out var completed));
        Assert.AreEqual(PropOpticalRefusalReason.None, completed);
        Assert.AreEqual(Publication, snapshot.Publication);
        Assert.IsNotNull(Snapshot(stream, World, Terrain));
    }

    [TestMethod]
    public void InternalFiniteProfileAdmitsRealRadiusClearCameraWhileGenericBoundsStayUnchanged()
    {
        var stream = Create();
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(Cell, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, default,
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        InstallForSnapshot(stream, request);
        var camera = new PropPoint(3, 0, 0); // descriptor R=2, outside real radius, inside old4R=8.
        Assert.IsFalse(stream.TryGetOpticalOpaqueBoundsDiagnostic(World, Terrain, camera, 0, out _, out var old));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, old);
        Assert.IsTrue(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(World, Terrain, camera, 0,
            new PropPrecisePositionContext(default), out var exact, out var refusal));
        Assert.AreEqual(PropOpticalRefusalReason.None, refusal);
        Assert.AreEqual(camera, exact.Camera);
        Assert.IsTrue(stream.MatchesOpticalSnapshot(exact, World, Terrain));
        Assert.IsFalse(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(World, Terrain, camera, 4,
            new PropPrecisePositionContext(default), out _, out var near));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, near);
        // A genuine publication mutation invalidates this exact admitted snapshot.
        stream.Publish(Publication with { CoverageGeneration = 2 }, [Cell]);
        Assert.IsFalse(stream.MatchesOpticalSnapshot(exact, World, Terrain));
    }

    [TestMethod]
    public void FiniteProfileCannotBypassPendingDispositionOrTransparentClassification()
    {
        var stream = Create(transparent: true);
        Assert.IsFalse(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(World, Terrain, new(100, 0, 0), 0,
            new PropPrecisePositionContext(default), out _, out var missing));
        Assert.AreEqual(PropOpticalRefusalReason.MissingCoveredDisposition, missing);
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(Cell, 1, out var request));
        Assert.IsFalse(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(World, Terrain, new(100, 0, 0), 0,
            new PropPrecisePositionContext(default), out _, out var pending));
        Assert.AreEqual(PropOpticalRefusalReason.PendingWork, pending);
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, default,
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        InstallForSnapshot(stream, request);
        Assert.IsFalse(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(World, Terrain, new(100, 0, 0), 0,
            new PropPrecisePositionContext(default), out _, out var transparent));
        Assert.AreEqual(PropOpticalRefusalReason.UnclassifiedModel, transparent);
    }

    [TestMethod]
    public void DrawnBoundsFollowWhatTheNextFrameCanDraw()
    {
        var stream = Create();
        var precise = new PropPrecisePositionContext(default);
        Assert.IsTrue(stream.TryGetDrawnOpaqueBounds(World, Terrain, default, precise, out var missing, out _),
            "A cell without a result draws nothing.");
        Assert.AreEqual(0d, missing.OuterRadiusMeters);
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(Cell, 1, out var request));
        Assert.IsTrue(stream.TryGetDrawnOpaqueBounds(World, Terrain, default, precise, out var pending, out _));
        Assert.AreEqual(0d, pending.OuterRadiusMeters);
        Assert.IsFalse(stream.MatchesOpticalSnapshot(missing, World, Terrain));

        // The next frame may already install and draw a staged cell.
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, new(100, 0, 0),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        Assert.IsFalse(stream.MatchesOpticalSnapshot(pending, World, Terrain));
        Assert.IsTrue(stream.TryGetDrawnOpaqueBounds(World, Terrain, default, precise, out var staged, out _));
        Assert.IsGreaterThan(102d, staged.OuterRadiusMeters);
        Assert.IsGreaterThan(102d, staged.VertexExtentMeters);
        InstallForSnapshot(stream, request);
        Assert.IsFalse(stream.MatchesOpticalSnapshot(staged, World, Terrain));

        // The camera stands inside the instance.
        precise = new(new(100, 0, 0));
        Assert.IsFalse(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(World, Terrain, new(100, 0, 0), 0, precise, out _, out var overlap));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, overlap);
        Assert.IsTrue(stream.TryGetDrawnOpaqueBounds(World, Terrain, new(100, 0, 0), precise, out var inside, out _));
        Assert.IsGreaterThan(102d, inside.OuterRadiusMeters);
        Assert.IsTrue(stream.MatchesOpticalSnapshot(inside, World, Terrain));

        Assert.IsFalse(stream.TryGetDrawnOpaqueBounds(Guid.NewGuid(), Terrain, default, precise, out _, out var mismatch));
        Assert.AreEqual(PropOpticalRefusalReason.PublicationMismatch, mismatch);
    }

    [TestMethod]
    public void DrawnBoundsLeaveOutStagedAndResidentTransparentInstances()
    {
        var stream = Create(transparent: true);
        var precise = new PropPrecisePositionContext(default);
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(Cell, 1, out var request));
        Assert.IsTrue(stream.TryGetDrawnOpaqueBounds(World, Terrain, default, precise, out _, out _));
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, new(100, 0, 0),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        Assert.IsTrue(stream.TryGetDrawnOpaqueBounds(World, Terrain, default, precise, out var staged, out _));
        Assert.AreEqual(0d, staged.OuterRadiusMeters);
        InstallForSnapshot(stream, request);
        Assert.IsFalse(stream.MatchesOpticalSnapshot(staged, World, Terrain));
        Assert.IsTrue(stream.TryGetDrawnOpaqueBounds(World, Terrain, default, precise, out var resident, out _));
        Assert.AreEqual(0d, resident.OuterRadiusMeters);
        Assert.AreEqual(0d, resident.VertexExtentMeters);
    }

    private static D3D12PropCells Create(bool transparent = false)
    {
        var mesh = RenderMesh.Create([new Vector3(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0u, 1u, 2u]);
        var stream = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 10, 15), mesh, mesh) { Transparent = transparent }]);
        stream.Publish(Publication, [Cell]);
        return stream;
    }
    private static void CompleteEmpty(D3D12PropCells stream, PropCellKey cell = default)
    {
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(cell, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, default, []));
        InstallForSnapshot(stream, request);
    }

    private static void InstallForSnapshot(D3D12PropCells stream, PropCellRequest request)
    {
        lock (stream.Gate)
        {
            var ready = Array.FindIndex(stream.Ready, entry => entry.Request == request);
            Assert.AreNotEqual(-1, ready, "This fixture may install only its exact staged native request.");
            Assert.AreEqual(PropCellResult.Accepted, stream.Admission.TryInstall(request));
            // Mirror PublishRecordedProps' installation completion: the CPU-only
            // snapshot fixture has no GPU upload, but must consume this exact
            // staging slot after successful installation, preserving other requests.
            stream.Ready[ready] = default;
        }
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

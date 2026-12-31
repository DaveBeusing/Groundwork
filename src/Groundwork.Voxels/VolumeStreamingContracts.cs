using System.Diagnostics;
using Groundwork.Core;

namespace Groundwork.Voxels;

public readonly record struct VolumeViewIdentity(ulong RendererEpoch, ulong View, PlanetLocalFrame Frame);
public enum VolumeAdmission { Accepted, Backpressure, Stale, Closed, Invalid }
public enum VolumeEventKind { Admitted, Backpressure, WorkReady, Discarded, Commit, Rejected, ViewChanged, Registered, Accepted, Opened, Stopped, MovementCommit, MovementRejected, EditQueued, EditRejected, NativeReady, CheckpointReserved, CheckpointDenied, CheckpointCaptured }
public readonly record struct VolumeMovementEvidence(BarrierStamp AttemptStamp, PlanetWalkState Before, double Forward, double Right, PlanetWalkResult Result)
{
    public PlanetVector? ClimbDisplacement { get; init; }
    /// <summary>The radial speed that the host chose instead of gravity.</summary>
    public double? VerticalSpeed { get; init; }
}
public readonly record struct VolumeStreamingEvent(ulong Sequence, VolumeEventKind Kind, ulong Generation, BarrierStamp? Stamp,
    VolumeViewIdentity View = default, ulong TerrainRevision = 0, ulong Frame = 0, VolumeMovementEvidence? Movement = null, VolumeBrushIntent? Edit = null, VolumeEditStatus? EditStatus = null)
{
    public VolumeOreInventoryConflict? OreInventoryConflict { get; init; }

    /// <summary>Optional Stopwatch timestamp in this process. Zero means no timing was recorded.</summary>
    public long MonotonicTimestamp { get; init; }
}
public readonly record struct VolumeOreInventoryConflict(BatchId Batch, ComponentTarget Inventory, ResourceKey? Scope);
public readonly record struct VolumePublicationInfo(ulong Generation, ulong TerrainRevision,
    VolumeViewIdentity View, LatticeBrick Minimum, int Width, string PlanIdentity);
public readonly record struct VolumeStreamingStatistics(VolumeResources Used, VolumeResources Peak,
    int Generations, int Readers, bool MovementHeld, bool Stopped);

/// <summary>Core's immutable composed root. Gameplay updates preserve the current terrain attachment.</summary>
public sealed class VolumeWorldRoot : IWorldStateRoot
{
    internal VolumeWorldRoot(IWorldStateRoot state, VolumeStreamingCoordinator owner, VolumeGeneration generation, PlanetWalkState? player = null)
    {
        Player = player;
        State = state;
        Owner = owner;
        Generation = generation;
    }
    public PlanetWalkState? Player { get; }
    public IWorldStateRoot State { get; }
    public WorldId World => State.World;
    internal VolumeStreamingCoordinator Owner { get; }
    internal VolumeGeneration Generation { get; }
    public VolumePublicationInfo Terrain => Generation.Info;
    public VolumeBrushIntent? CommittedEdit => Generation.Edit;
    /// <summary>Null when the committed edit consumed no deposit, also when it changed solid points.</summary>
    public VolumeOreDepletion? CommittedOreDepletion => Generation.OreDepletion.IsEmpty ? null : Generation.OreDepletion;
    public VolumeWorldRoot WithState(IWorldStateRoot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.World != World)
            throw new ArgumentException("World identity cannot change.", nameof(state));
        return new VolumeWorldRoot(state, Owner, Generation, Player);
    }
}

internal sealed class VolumeArtifacts : IDisposable
{
    /// <param name="donor">Completed artifacts whose collision data is taken over for every mesh that shares its triangles.</param>
    internal VolumeArtifacts(PlanetBrickStore store, VolumeMeshPlan plan, PlanetVolumeMesh[] meshes, VolumeArtifacts? donor = null,
        int workers = 1)
    {
        Store = store;
        Plan = plan;
        Meshes = meshes;
        long start = GC.GetAllocatedBytesForCurrentThread();
        // The planes of the hierarchy are relative to the plan minimum.
        if (donor is not null && (donor.Plan.Minimum != plan.Minimum || donor.Meshes.Length != meshes.Length))
            donor = null;
        VolumeCollisionMeshMetadata.RequireCapacity(meshes.Length);
        CollisionMetadata = new VolumeCollisionMeshMetadata[meshes.Length];
        CollisionBlocks = new VolumeCollisionBlock[meshes.Length][];
        CollisionHierarchy = new VolumeCollisionRange[meshes.Length][];
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        VolumeWorkers.ForEach(meshes.Length, workers, index =>
        {
            var mesh = meshes[index];
            if (donor?.SharesCollision(index, mesh) == true)
            {
                CollisionMetadata[index] = donor.CollisionMetadata[index];
                CollisionBlocks[index] = donor.CollisionBlocks[index];
                CollisionHierarchy[index] = donor.CollisionHierarchy[index];
                return;
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            CollisionMetadata[index] = VolumeCollisionMeshMetadata.Build(mesh);
            CollisionBlocks[index] = VolumeCollisionBlock.Build(mesh);
            CollisionHierarchy[index] = VolumeCollisionRange.Build(CollisionBlocks[index], mesh, plan.Minimum);
            Interlocked.Add(ref allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        });
        foreach (var mesh in meshes) CollisionTriangleCount += mesh.Triangles.Length;
        CollisionBuildAllocatedBytes = allocated;
    }

    // Metadata, blocks and hierarchy depend only on the immutable triangles, origin, LOD mask, descriptor and plan minimum.
    internal bool SharesCollision(int index, PlanetVolumeMesh mesh)
    {
        var known = Meshes[index];
        return known.SharesTriangles(mesh) && known.Origin == mesh.Origin && known.LodMask == mesh.LodMask &&
            known.Descriptor == mesh.Descriptor;
    }
    internal PlanetBrickStore Store { get; }
    public VolumeMeshPlan Plan { get; }
    public PlanetVolumeMesh[] Meshes { get; }
    // Generation construction only: cumulative raw managed allocations, including temporary
    // builder objects. Diagnostics use this as an upper bound, never as warmed query data.
    internal long CollisionBuildAllocatedBytes { get; }
    internal VolumeCollisionMeshMetadata[] CollisionMetadata { get; }
    internal VolumeCollisionBlock[][] CollisionBlocks { get; }
    internal VolumeCollisionRange[][] CollisionHierarchy { get; }
    internal long CollisionTriangleCount { get; }
    public void Dispose()
    {
        // Eviction revokes new readers while plan leases continue to pin the payload.
        for (var z = 0; z < Plan.Depth; z++)
            for (var y = 0; y < Plan.Height; y++)
                for (var x = 0; x < Plan.Width; x++)
                    Store.Evict(new LatticeBrick(Plan.Minimum.X + x, Plan.Minimum.Y + y, Plan.Minimum.Z + z));
        Plan.Dispose();
    }
}

internal sealed class VolumeGeneration(ulong id, VolumeWorkClass kind, VolumeStreamingSelection selection,
    ulong sourceRevision, ulong targetRevision, VolumeViewIdentity view, long meshLimit, VolumeResources resources,
    IPlanetBrickSource source)
{
    // Value-only cache identity; never reused by a recreated coordinator or retained generation.
    internal Guid CollisionIdentity { get; } = Guid.NewGuid();
    public ulong Id { get; } = id;
    public VolumeWorkClass Kind { get; } = kind;
    public VolumeStreamingSelection Selection { get; } = selection;
    public ulong SourceRevision { get; } = sourceRevision;
    public ulong TargetRevision { get; } = targetRevision;
    public VolumeViewIdentity View { get; } = view;
    public long MeshLimit { get; } = meshLimit;
    public VolumeResources Resources { get; set; } = resources;
    public VolumeWorkClass Envelope { get; set; } = kind;
    public VolumeArtifacts? Artifacts { get; set; }
    public VolumeEditOverlay? Overlay { get; set; }
    public VolumeBrushIntent? Edit { get; set; }
    public VolumeOreDepletion OreDepletion { get; set; }
    public ulong EditReadyTick { get; set; }
    public ulong? NativeReadyTick { get; set; }
    public RootChangePermit? Permit { get; set; }
    public bool Outstanding { get; set; } = true;
    public bool IsPrivate { get; init; }
    public ulong? AheadBaseRevision { get; set; }
    public IPlanetBrickSource Source { get; } = source;
    public volatile bool Cancelled;
    public bool Released { get; set; }
    public bool Retired { get; set; }
    public int Readers { get; set; }
    public VolumePublicationInfo Info { get; set; }
}

/// <summary>One bounded job. Execute outside the authority lock, or Dispose to settle undispatched work.</summary>
public sealed class VolumeStreamingWork : IDisposable
{
    private readonly VolumeStreamingCoordinator _owner;
    private readonly VolumeGeneration _generation;
    private readonly int _overlayLimit;
    private int _state;
    internal VolumeStreamingWork(VolumeStreamingCoordinator owner, VolumeGeneration generation, int overlayLimit)
    {
        _owner = owner;
        _generation = generation;
        _overlayLimit = overlayLimit;
    }
    public ulong Generation => _generation.Id;

    /// <summary>The threads that sample bricks and build meshes, including the calling one. The default is 1.</summary>
    /// <remarks>Set it before the work runs. Terrain, reuse, budgets and failures do not depend on it.</remarks>
    public int MaximumWorkers
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1;

    public bool IsCancellationRequested => _owner.IsCancelled(_generation);

    public bool Execute(CancellationToken cancellationToken = default) =>
        ExecuteCore(false, false, null, out _, cancellationToken);

    /// <summary>Executes with compatible immutable data from completed private work when available.</summary>
    /// <remarks>Keep the private work alive until this call completes. Unavailable or incompatible data is rebuilt.</remarks>
    public bool ExecuteReusing(VolumeStreamingWork privateWork, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(privateWork);
        return ExecuteCore(false, false, privateWork, out _, cancellationToken);
    }

    /// <summary>Executes the job and captures phase timings if the coordinator accepts the result.</summary>
    /// <remarks>The profile is default when execution returns <see langword="false"/> or throws.</remarks>
    public bool ExecuteProfiled(out VolumeStreamingWorkProfile profile, CancellationToken cancellationToken = default)
    {
        profile = default;
        var accepted = ExecuteCore(true, false, null, out var result, cancellationToken);
        profile = result.Timing;
        return accepted;
    }

    /// <summary>Executes the job and captures detailed brick timings and detached output fingerprints on success.</summary>
    /// <remarks>The profile is default when execution returns <see langword="false"/> or throws.</remarks>
    public bool ExecuteDetailedProfiled(out VolumeStreamingWorkDetailedProfile profile,
        CancellationToken cancellationToken = default) => ExecuteCore(true, true, null, out profile, cancellationToken);

    /// <summary>Executes with optional private reuse and reports the work reused by an accepted job.</summary>
    public bool ExecuteDetailedProfiled(VolumeStreamingWork privateWork, out VolumeStreamingWorkDetailedProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(privateWork);
        return ExecuteCore(true, true, privateWork, out profile, cancellationToken);
    }

    /// <summary>Executes and profiles a private build using compatible bricks from the committed terrain when available.</summary>
    /// <remarks>Unavailable bricks are sampled. The build prepares its own mesh plan and meshes.</remarks>
    public bool ExecuteDetailedProfiledReusingPublishedBricks(out VolumeStreamingWorkDetailedProfile profile,
        CancellationToken cancellationToken = default) =>
        ExecuteCore(true, true, null, out profile, cancellationToken, PublishedReuse.Bricks);

    /// <summary>Executes and profiles a private build using compatible committed terrain when available.</summary>
    /// <remarks>An exact request window and complete brick reuse permit reuse of the validated mesh plan and meshes.
    /// Other windows build their own plan and meshes. Missing bricks are sampled.</remarks>
    public bool ExecuteDetailedProfiledReusingPublishedTerrain(out VolumeStreamingWorkDetailedProfile profile,
        CancellationToken cancellationToken = default) =>
        ExecuteCore(true, true, null, out profile, cancellationToken, PublishedReuse.Terrain);

    /// <summary>Executes a movement rebase using compatible committed bricks and meshes in the same renderer epoch.</summary>
    /// <remarks>Unavailable or incompatible data is rebuilt. Publication and the movement permit still require the new view's presentation.</remarks>
    public bool ExecuteReusingPublishedAtRebase(CancellationToken cancellationToken = default) =>
        ExecuteCore(false, false, null, out _, cancellationToken, PublishedReuse.Rebase);

    /// <summary>Executes work staged ahead using compatible committed bricks, meshes and plans when available.</summary>
    /// <remarks>Meshes are taken over where their complete layout is unchanged, everything else is rebuilt. The result equals
    /// a full build and stays a donor. The committed terrain is borrowed until this call returns.</remarks>
    public bool ExecuteReusingPublishedAhead(CancellationToken cancellationToken = default) =>
        ExecuteCore(false, false, null, out _, cancellationToken, PublishedReuse.Ahead);

    /// <summary>Profiles <see cref="ExecuteReusingPublishedAhead"/>, including the borrow and the rebuild fallback.</summary>
    public bool ExecuteDetailedProfiledReusingPublishedAhead(out VolumeStreamingWorkDetailedProfile profile,
        CancellationToken cancellationToken = default) =>
        ExecuteCore(true, true, null, out profile, cancellationToken, PublishedReuse.Ahead);

    /// <summary>Opt-in local edit build using the exact committed pre-edit base when available.</summary>
    /// <remarks>All existing edit dependency and layout checks apply. Missing authority or reader credits
    /// falls back to the full build. This does not reduce native upload work or activate edit reuse by default.</remarks>
    public bool ExecuteReusingCommittedEditBase(CancellationToken cancellationToken = default) =>
        ExecuteCore(false, false, null, out _, cancellationToken, PublishedReuse.CommittedEditBase);

    /// <summary>Profiles the opt-in committed edit-base build, including lease acquisition and rebuild fallback.</summary>
    public bool ExecuteDetailedProfiledReusingCommittedEditBase(out VolumeStreamingWorkDetailedProfile profile,
        CancellationToken cancellationToken = default) =>
        ExecuteCore(true, true, null, out profile, cancellationToken, PublishedReuse.CommittedEditBase);

    private enum PublishedReuse { None, Bricks, Terrain, Rebase, CommittedEditBase, Ahead }

    private bool ExecuteCore(bool measure, bool captureDetails, VolumeStreamingWork? privateWork,
        out VolumeStreamingWorkDetailedProfile profile,
        CancellationToken cancellationToken, PublishedReuse publishedReuse = PublishedReuse.None)
    {
        profile = default;
        if (Interlocked.CompareExchange(ref _state, 1, 0) != 0)
            return false;
        VolumeArtifacts? artifacts = null;
        try
        {
            var started = measure ? Stopwatch.GetTimestamp() : 0;
            Check(cancellationToken);
            VolumeArtifacts? donor = null;
            VolumeArtifacts? published = null;
            VolumeStreamingSelection? publishedSelection = null;
            using var borrow = publishedReuse == PublishedReuse.CommittedEditBase
                ? _owner.TryBorrowCommittedEditBase(_generation, out donor)
                : publishedReuse == PublishedReuse.Ahead
                    ? _owner.TryBorrowPublishedAhead(_generation, out donor, out publishedSelection)
                : publishedReuse != PublishedReuse.None
                    ? _owner.TryBorrowPublished(_generation, publishedReuse == PublishedReuse.Rebase, out published, out publishedSelection)
                : privateWork is not null && ReferenceEquals(_owner, privateWork._owner)
                    ? _owner.TryBorrowPrivate(_generation, privateWork._generation, out donor)
                    : null;
            var brickDonor = published?.Store ?? donor?.Store;
            // Matching canonical requests also fix the window bounds used by the shared overlay's Refine.
            // Without an edit, a private donor shares this overlay instance and target revision, so its plan is equally reusable.
            var planSource = publishedReuse is PublishedReuse.Terrain or PublishedReuse.Rebase ? published :
                (privateWork is not null || publishedReuse == PublishedReuse.Ahead) && _generation.Edit is null ? donor : null;
            var planSelection = planSource is null ? null : publishedSelection ?? privateWork!._generation.Selection;
            var canReusePlan = planSelection is not null &&
                _generation.Selection.Requests.SequenceEqual(planSelection.Requests);
            var overlay = _generation.Overlay;
            VolumeOreDepletion depletion = default;
            void CheckEditCancellation()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_generation.Cancelled)
                    throw new OperationCanceledException("Terrain edit was superseded or stopped.");
            }
            if (_generation.Edit is { } edit)
            {
                overlay = overlay!.Apply(edit, _overlayLimit, CheckEditCancellation, out depletion);
                if (overlay is null)
                    return _owner.Complete(_generation, null);
            }
            ReadOnlySpan<VolumeMeshRequest> requests = overlay is { Count: > 0 }
                ? overlay.Refine(_generation.Selection, CheckEditCancellation)
                : _generation.Selection.Requests;
            var overlayPrepared = measure ? Stopwatch.GetTimestamp() : 0;
            var store = new PlanetBrickStore((IPlanetBrickSource?)overlay ?? _generation.Source,
                (long)requests.Length * PlanetBrickStore.BrickPayloadBytes, requests.Length, _owner.IntervalMode);
            VolumeMeshPlan? plan = null;
            long bricksGenerated, planCreated, meshBuilt;
            VolumeBrickGenerationTiming brickTiming = default;
            ReadOnlyMemory<VolumeBrickWorkFingerprint> brickFingerprints = default;
            ReadOnlyMemory<VolumeMeshWorkFingerprint> meshFingerprints = default;
            var brickElapsed = captureDetails ? new long[requests.Length] : null;
            var meshElapsed = captureDetails ? new long[_generation.Selection.MeshCount] : null;
            var brickHits = captureDetails && brickDonor is not null ? new bool[requests.Length] : null;
            var meshHits = captureDetails && (donor is not null || canReusePlan)
                ? new bool[_generation.Selection.MeshCount] : null;
            var reusedMeshPlan = false;
            try
            {
                var bricks = requests.ToArray();
                var brickTimings = captureDetails ? new VolumeBrickGenerationTiming[bricks.Length] : null;
                var generated = 0;
                VolumeWorkers.ForEach(bricks.Length, MaximumWorkers, requestIndex =>
                {
                    Check(cancellationToken);
                    var brick = bricks[requestIndex].Brick;
                    var brickStart = brickElapsed is not null ? Stopwatch.GetTimestamp() : 0;
                    if (brickDonor is not null && !AffectedByEdit(_generation.Edit, brick.Vertex(0, 0, 0), mesh: false) &&
                        store.TryImport(brick, brickDonor))
                    {
                        if (brickHits is not null)
                        {
                            brickHits[requestIndex] = true;
                            brickElapsed![requestIndex] = Stopwatch.GetTimestamp() - brickStart;
                        }
                        return;
                    }

                    Interlocked.Increment(ref generated);
                    if (brickElapsed is not null)
                    {
                        if (!store.TryGenerateProfiled(brick, out brickTimings![requestIndex], cancellationToken))
                            throw new InvalidOperationException("Reserved brick quota is insufficient.");
                        brickElapsed[requestIndex] = Stopwatch.GetTimestamp() - brickStart;
                    }
                    else if (!store.TryGenerate(brick, cancellationToken))
                        throw new InvalidOperationException("Reserved brick quota is insufficient.");
                });
                canReusePlan &= generated == 0;
                foreach (var timing in brickTimings ?? [])
                    brickTiming += timing;
                bricksGenerated = measure ? Stopwatch.GetTimestamp() : 0;
                if (canReusePlan)
                    plan = planSource!.Plan.TryRebind(store, _generation.TargetRevision, long.MaxValue);
                reusedMeshPlan = plan is not null;
                plan ??= VolumeMeshPlan.TryCreate(store, requests, _generation.TargetRevision, long.MaxValue, overlay?.Digest, MaximumWorkers,
                    donor?.Plan, minimum => !AffectedByEdit(_generation.Edit, minimum.Vertex(0, 0, 0), mesh: true))
                    ?? throw new InvalidOperationException("Reserved plan leases are unavailable.");
                planCreated = measure ? Stopwatch.GetTimestamp() : 0;
                var meshes = new PlanetVolumeMesh[_generation.Selection.MeshCount];
                var sealedPlan = plan;
                // The plan has counted every triangle, so each mesh knows what the ones before it leave of the payload.
                var budgets = new long[meshes.Length];
                long remaining = _generation.MeshLimit;
                for (var index = 0; index < budgets.Length; index++)
                {
                    budgets[index] = remaining;
                    if (!plan.TryGetValidatedTriangleCount(plan.MeshRegion(index), out var triangles))
                        throw new InvalidOperationException("The plan has no triangle counts.");
                    remaining -= (long)triangles * PlanetVolumeMesher.TrianglePayloadBytes;
                    if (remaining < 0)
                        throw new InvalidOperationException("Mesh exceeds the reserved payload.");
                }
                VolumeWorkers.ForEach(meshes.Length, MaximumWorkers, index =>
                {
                    Check(cancellationToken);
                    var minimum = sealedPlan.RegionMinimum(index);
                    var meshStart = meshElapsed is not null ? Stopwatch.GetTimestamp() : 0;
                    if (reusedMeshPlan || (donor is not null &&
                        !AffectedByEdit(_generation.Edit, minimum.Vertex(0, 0, 0), mesh: true) &&
                        sealedPlan.HasSameMeshLayout(donor.Plan, minimum)))
                    {
                        meshes[index] = (reusedMeshPlan ? planSource! : donor!).Meshes[index].ForPlan(sealedPlan);
                        if (meshHits is not null)
                            meshHits[index] = true;
                    }
                    else
                    {
                        meshes[index] = PlanetVolumeMesher.Build(sealedPlan, minimum, budgets[index])
                            ?? throw new InvalidOperationException("Mesh exceeds the reserved payload.");
                    }
                    if (meshElapsed is not null)
                        meshElapsed[index] = Stopwatch.GetTimestamp() - meshStart;
                });
                artifacts = new VolumeArtifacts(store, plan, meshes, donor ?? planSource, MaximumWorkers);
                plan = null;
                meshBuilt = measure ? Stopwatch.GetTimestamp() : 0;
                if (brickElapsed is not null && meshElapsed is not null)
                    (brickFingerprints, meshFingerprints) = CaptureFingerprints(store, requests, brickElapsed,
                        meshes, meshElapsed, brickHits, meshHits, cancellationToken);
            }
            finally
            {
                if (plan is not null || artifacts is null)
                {
                    foreach (var request in requests)
                        store.Evict(request.Brick);
                    plan?.Dispose();
                }
            }
            var evidenceFinished = captureDetails ? Stopwatch.GetTimestamp() : 0;
            Check(cancellationToken);
            var accepted = _owner.Complete(_generation, artifacts, overlay, depletion);
            artifacts = null;
            if (measure && accepted)
            {
                var timing = new VolumeStreamingWorkProfile(started, overlayPrepared, bricksGenerated,
                    planCreated, meshBuilt, Stopwatch.GetTimestamp());
                profile = new(timing, brickTiming, evidenceFinished, brickFingerprints, meshFingerprints)
                {
                    ReuseSourceGeneration = borrow?.Info.Generation ?? 0,
                    ReusedMeshPlan = reusedMeshPlan
                };
            }
            return accepted;
        }
        catch (OperationCanceledException) when (_generation.Cancelled && !cancellationToken.IsCancellationRequested)
        {
            artifacts?.Dispose();
            artifacts = null;
            _owner.Complete(_generation, null);
            return false;
        }
        catch
        {
            artifacts?.Dispose();
            artifacts = null;
            _owner.Complete(_generation, null);
            throw;
        }
        finally
        {
            artifacts?.Dispose();
            Volatile.Write(ref _state, 2);
        }
    }

    private (VolumeBrickWorkFingerprint[] Bricks, VolumeMeshWorkFingerprint[] Meshes) CaptureFingerprints(
        PlanetBrickStore store, ReadOnlySpan<VolumeMeshRequest> requests, long[] brickElapsed,
        PlanetVolumeMesh[] meshes, long[] meshElapsed, bool[]? brickHits, bool[]? meshHits,
        CancellationToken cancellationToken)
    {
        var bricks = new VolumeBrickWorkFingerprint[requests.Length];
        for (var index = 0; index < requests.Length; index++)
        {
            Check(cancellationToken);
            var request = requests[index];
            var (density, material) = store.Fingerprint(request.Brick);
            bricks[index] = new(request.Brick, request.Stride, density, material, brickElapsed[index])
            {
                Reused = brickHits?[index] == true
            };
        }
        var geometry = new VolumeMeshWorkFingerprint[meshes.Length];
        for (var index = 0; index < meshes.Length; index++)
        {
            Check(cancellationToken);
            geometry[index] = VolumeMeshWorkFingerprint.Capture(meshes[index], meshElapsed[index], cancellationToken) with
            {
                Reused = meshHits?[index] == true
            };
        }
        return (bricks, geometry);
    }

    private static bool AffectedByEdit(VolumeBrushIntent? edit, LatticeCoordinate origin, bool mesh)
    {
        if (edit is not { } brush)
            return false;

        // Bricks own the upper density face and half-open material cells. Meshing also samples
        // boundary materials and reads a one-vertex halo for gradients. The donor has the pre-edit
        // overlay, so only this brush and the cells incident to its vertices can differ.
        var cells = mesh ? 2 * PlanetBrickStore.CellEdge : PlanetBrickStore.CellEdge;
        var halo = mesh ? 1 : 0;
        return Intersects(Offset(origin, -halo), Offset(origin, cells + halo), brush.Minimum, brush.Maximum) ||
            Intersects(origin, Offset(origin, cells - 1 + halo), Offset(brush.Minimum, -1), brush.Maximum);

        static LatticeCoordinate Offset(LatticeCoordinate point, int amount) =>
            new(point.X + amount, point.Y + amount, point.Z + amount);

        static bool Intersects(LatticeCoordinate low, LatticeCoordinate high,
            LatticeCoordinate otherLow, LatticeCoordinate otherHigh) =>
            low.X <= otherHigh.X && otherLow.X <= high.X &&
            low.Y <= otherHigh.Y && otherLow.Y <= high.Y &&
            low.Z <= otherHigh.Z && otherLow.Z <= high.Z;
    }

    private void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_owner.IsCancelled(_generation))
            throw new OperationCanceledException("Terrain work was superseded or stopped.");
    }

    public void Dispose()
    {
        var state = Interlocked.CompareExchange(ref _state, 2, 0);
        if (_generation.IsPrivate)
        {
            _owner.CancelPrivate(_generation);
            if (state == 0)
                _owner.Complete(_generation, null);
            return;
        }
        if (state == 2)
            return;
        _generation.Cancelled = true;
        if (state == 0)
            _owner.Complete(_generation, null);
    }
}

/// <summary>Bounded reader. Density, collision coverage identity, meshes and origin come from one publication.</summary>
public readonly struct VolumeCheckpointCut : IDisposable
{
    internal VolumeCheckpointCut(CommittedWorldView publication, VolumeStreamingLease terrain) =>
        (Publication, Terrain) = (publication, terrain);

    public CommittedWorldView Publication { get; }
    public VolumeStreamingLease? Terrain { get; }

    public void Dispose() => Terrain?.Dispose();
}
public sealed class VolumeCheckpointReservation : IDisposable
{
    private readonly VolumeStreamingCoordinator _owner;

    internal VolumeCheckpointReservation(VolumeStreamingCoordinator owner, CommittedCut cut)
    {
        _owner = owner;
        Cut = cut;
        Lease = new VolumeStreamingLease(owner);
    }

    internal VolumeStreamingLease Lease { get; }
    internal CommittedCut Cut { get; }
    internal CommittedWorldView? Bound { get; set; }

    /// <summary>Takes the finalized cut before the next tick, for transfer to the save worker.</summary>
    public VolumeCheckpointCut? TryTake() => _owner.TakeCheckpoint(this, out var publication) is { } terrain
        ? new VolumeCheckpointCut(publication, terrain) : null;

    public void Dispose() => _owner.CancelCheckpoint(this);
}
public sealed class VolumeStreamingLease : IDisposable
{
    private VolumeGroundFogCoverage? _groundFogCoverage;
    private NorthGroundFogFootprint? _groundFogFootprint;
    private bool _groundFogMetadataReserved;
    private VolumeOpticalCoverage? _opticalCoverage;
    private bool _opticalCoveragePrepared;
    private bool _opticalMetadataReserved;
    private readonly object _gate = new();
    private readonly VolumeStreamingCoordinator _owner;
    private VolumeGeneration? _generation;
    public PlanetDescriptor? EditLineage { get; private set; }
    internal VolumeStreamingLease(VolumeStreamingCoordinator owner, VolumeGeneration generation)
    {
        _owner = owner;
        Attach(generation);
    }

    internal VolumeStreamingLease(VolumeStreamingCoordinator owner) => _owner = owner;

    internal void Attach(VolumeGeneration generation)
    {
        if (_groundFogMetadataReserved) throw new InvalidOperationException("Ground fog metadata still belongs to the attached lease.");
        _groundFogCoverage = null;
        _groundFogFootprint = null;
        if (_opticalMetadataReserved) throw new InvalidOperationException("Optical metadata still belongs to the attached lease.");
        _opticalCoverage = null;
        _opticalCoveragePrepared = false;
        _generation = generation;
        Info = generation.Info;
        if (generation.Permit?.Status == RootChangeStatus.Committed)
        {
            EditLineage = generation.Overlay?.Descriptor;
            if (generation.Overlay is { } overlay)
                EditOverlayBytes = 8 + 32 * overlay.Count;
        }
    }
    public VolumePublicationInfo Info { get; private set; }

    public ReadOnlySpan<PlanetVolumeMesh> Meshes
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_generation is null, this);
                return _generation.Artifacts!.Meshes;
            }
        }
    }

    /// <summary>Proves a solid core for this retained committed revision, which may no longer be current.</summary>
    /// <remarks>Explicit bounded proof construction, outside protected work. Opacity and draw coverage remain caller policy.</remarks>
    public bool TryGetSolidCoreCertificate(out PlanetSolidCoreCertificate? certificate)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            return PlanetSolidCoreCertificate.TryCreate(_generation, out certificate);
        }
    }

    /// <summary>Explicitly prepares and caches bounded optical metadata outside protected work.</summary>
    /// <remarks>Retained metadata is not current-frame authority; the renderer must check IsCurrentFrame.</remarks>
    public bool TryGetOpticalCoverage(out VolumeOpticalCoverage? coverage)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            if (_generation.Permit?.Status != RootChangeStatus.Committed)
            {
                coverage = null;
                return false;
            }
            return TryGetOpticalGeometryMetadata(out coverage);
        }
    }

    // Called only under this live lease's gate. Geometry may be precomputed on
    // a private candidate; the public accessor above checks commit on every read.
    private bool TryGetOpticalGeometryMetadata(out VolumeOpticalCoverage? coverage)
    {
        if (!_opticalCoveragePrepared)
        {
            if (!_owner.TryChargeOpticalMetadata(_generation!)) { coverage = null; return false; }
            try
            {
                _opticalCoveragePrepared = true;
                VolumeOpticalCoverage.TryCreateGeometryMetadata(_generation!, out _opticalCoverage);
                _opticalMetadataReserved = _opticalCoverage is not null;
            }
            finally
            {
                if (!_opticalMetadataReserved) _owner.ReleaseOpticalMetadata();
            }
        }
        coverage = _opticalCoverage;
        return coverage is not null && coverage.Matches(_generation!);
    }

    // Explicit preparation only. A request reserves at most one footprint per lease.
    // The returned proof remains internal until a native consumer independently authenticates it.
    internal bool TryGetGroundFogCoverage(NorthGroundFogFootprint footprint, out VolumeGroundFogCoverage? coverage)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            coverage = null;
            if (_groundFogFootprint is { } previous)
            {
                if (previous != footprint) return false;
                coverage = _groundFogCoverage;
                return coverage is not null && coverage.Matches(_generation);
            }
            if (!TryGetOpticalGeometryMetadata(out var optical) || optical is null ||
                !_owner.TryChargeGroundFogMetadata(_generation)) return false;
            _groundFogFootprint = footprint;
            try
            {
                VolumeGroundFogCoverage.TryCreate(_generation, optical, footprint, out _groundFogCoverage, _owner);
                _groundFogMetadataReserved = _groundFogCoverage is not null;
            }
            finally
            {
                if (!_groundFogMetadataReserved) _owner.ReleaseGroundFogMetadata();
            }
            coverage = _groundFogCoverage;
            return coverage is not null && coverage.Matches(_generation);
        }
    }

    // Explicit preparation may scan metadata; reads below only copy its immutable 16-value result.
    /// <summary>Explicitly prepares bounded optional heights on this retained lease before staging.</summary>
    /// <remarks>Call outside protected frame work. This uses existing metadata/scratch credits,
    /// requests no terrain and grants no current-frame or empty-space authority.</remarks>
    public bool TryPrepareGroundFogCoverage(NorthGroundFogFootprint request)
    {
        lock (_gate)
            return _generation is { } generation && TryPrepareGroundFogCoverage(generation, request);
    }

    internal bool TryPrepareGroundFogCoverage(VolumeGeneration expected, NorthGroundFogFootprint request,
        VolumeFrameRegistration? registration = null)
    {
        lock (_gate)
        {
            if (!GroundFogLeaseMatches(expected, registration)) return false;
            return TryGetGroundFogCoverage(request, out var coverage) && coverage is not null &&
                coverage.TryPrepareCoarse(expected) && GroundFogLeaseMatches(expected, registration);
        }
    }

    internal bool TryCopyPreparedGroundFogCoverage(VolumeGeneration expected, Span<float> upperAltitudes,
        out NorthGroundFogFootprint footprint, out ushort validMask, VolumeFrameRegistration? registration = null)
    {
        lock (_gate)
        {
            footprint = default;
            validMask = 0;
            if (upperAltitudes.Length < VolumeGroundFogCoverage.CoarseCount ||
                !GroundFogLeaseMatches(expected, registration) || _groundFogCoverage is not { } coverage ||
                !coverage.TryCopyPreparedCoarse(expected, upperAltitudes, out footprint, out validMask)) return false;
            if (!GroundFogLeaseMatches(expected, registration))
            {
                footprint = default;
                validMask = 0;
                return false;
            }
            return true;
        }
    }

    private bool GroundFogLeaseMatches(VolumeGeneration expected, VolumeFrameRegistration? registration) =>
        ReferenceEquals(_generation, expected) && !expected.Released &&
        (registration is null || !registration.Disposed && ReferenceEquals(registration.Lease, this) &&
            ReferenceEquals(registration.Generation, expected));

    /// <summary>Checks at most 125 immutable source vertices around a planet-centred near-frustum ball.</summary>
    /// <remarks>No reader is acquired. Strictly positive incident vertices and actual fine-plan coverage
    /// are mandatory; props, view admission and material opacity require separate renderer checks.</remarks>
    public bool TryProveOpticalNearClearance(VolumeOpticalCoverage coverage, PlanetVector camera, double radiusMeters)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            return coverage.TryProveNearClearance(_generation, camera, radiusMeters);
        }
    }

    public bool TryReadDensity(PlanetLatticeSample sample, out long density)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            var generation = _generation;
            var descriptor = generation.Selection.Descriptor;
            var origin = generation.Selection.Minimum.Vertex(0, 0, 0);
            var x = (Int128)sample.Vertex.X - origin.X;
            var y = (Int128)sample.Vertex.Y - origin.Y;
            var z = (Int128)sample.Vertex.Z - origin.Z;
            var extent = generation.Selection.Width * 32;
            if (sample.WorldId != descriptor.WorldId || sample.PlanetId != descriptor.PlanetId ||
                x < 0 || y < 0 || z < 0 || x > extent || y > extent || z > extent)
            {
                density = default;
                return false;
            }
            density = generation.Artifacts!.Plan.Read(new System.Numerics.Vector3((float)x, (float)y, (float)z));
            return true;
        }
    }

    /// <summary>Diagnostic query against this retained immutable revision, including old revisions.</summary>
    public VolumeRayResult Raycast(PlanetVector start, PlanetVector end, Span<VolumeRayHit> hits,
        VolumeQueryLimits? limits = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            return VolumeCollision.Ray(_generation, start, end, hits, limits ?? VolumeQueryLimits.Default);
        }
    }

    /// <summary>Diagnostic ray query with representative triangle indices alongside each hit.</summary>
    /// <remarks>The reference span must cover the hit span and output storage must not overlap; either violation returns Invalid without writes.
    /// Only the returned Count prefix is valid, under this retained lease and result.Terrain == Info.
    /// Coincident hits keep the first triangle's payload/reference; IsTransition aggregates contributors.
    /// References add no retention or current-frame authority. Entries outside Count are unspecified.</remarks>
    public VolumeRayResult RaycastWithTriangleRefs(PlanetVector start, PlanetVector end, Span<VolumeRayHit> hits,
        Span<VolumeRayTriangleRef> triangles, VolumeQueryLimits? limits = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            return VolumeCollision.RayWithTriangleRefs(_generation, start, end, hits, triangles, limits ?? VolumeQueryLimits.Default);
        }
    }

    public VolumeSweepResult Sweep(VolumeCapsule capsule, PlanetVector displacement, VolumeQueryLimits? limits = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            return VolumeCollision.Sweep(_generation, capsule, displacement, limits ?? VolumeQueryLimits.Default);
        }
    }

    /// <summary>Byte count of the canonical overlay on this committed lease.</summary>
    public int EditOverlayBytes { get; private set; }
    /// <summary>Writes the committed sparse overlay in canonical order for a checkpoint consumer.</summary>
    public bool TryWriteEditOverlay(Span<byte> destination, out int written)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_generation is null, this);
            written = 0;
            return EditLineage is not null && _generation.Overlay is { } overlay && overlay.TryWrite(destination, out written);
        }
    }

    internal VolumeFrameRegistration? TransferToFrame(VolumeStreamingCoordinator owner,
        VolumeRendererAuthority renderer, ulong frame)
    {
        lock (_gate)
        {
            if (_owner != owner || _generation is not { } generation)
                return null;
            var registration = owner.RegisterRetainedFrame(generation, renderer, frame);
            if (registration is not null)
            {
                // Transfer already prepared metadata with the existing charged reader; do not rescan at recording.
                lock (registration.Lease._gate)
                {
                    registration.Lease._groundFogCoverage = _groundFogCoverage;
                    registration.Lease._groundFogFootprint = _groundFogFootprint;
                    registration.Lease._groundFogMetadataReserved = _groundFogMetadataReserved;
                    registration.Lease._opticalCoverage = _opticalCoverage;
                    registration.Lease._opticalCoveragePrepared = _opticalCoveragePrepared;
                    registration.Lease._opticalMetadataReserved = _opticalMetadataReserved;
                }
                _groundFogCoverage = null;
                _groundFogFootprint = null;
                _groundFogMetadataReserved = false;
                _generation = null; // The registration now owns the existing reader charge.
                _opticalCoverage = null;
                _opticalCoveragePrepared = false;
                _opticalMetadataReserved = false;
            }
            return registration;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_generation is not { } generation)
                return;
            _generation = null;
            _groundFogCoverage = null;
            _groundFogFootprint = null;
            if (_groundFogMetadataReserved)
            {
                _groundFogMetadataReserved = false;
                _owner.ReleaseGroundFogMetadata();
            }
            _opticalCoverage = null;
            _opticalCoveragePrepared = false;
            if (_opticalMetadataReserved)
            {
                _opticalMetadataReserved = false;
                _owner.ReleaseOpticalMetadata();
            }
            _owner.ReleaseReader(generation);
        }
    }
}

/// <summary>Exclusive provider authority for one renderer epoch.</summary>
public sealed class VolumeRendererAuthority
{
    internal VolumeRendererAuthority(ulong epoch) => Epoch = epoch;
    public ulong Epoch { get; }
}

/// <summary>Retains submitted geometry until the provider settles it, independently of view revocation.</summary>
public sealed class VolumeFrameRegistration : IDisposable
{
    internal VolumeFrameRegistration(VolumeStreamingCoordinator owner, VolumeGeneration generation,
        VolumeStreamingLease lease, ulong frame)
    {
        Owner = owner;
        Generation = generation;
        Lease = lease;
        Frame = frame;
    }
    internal VolumeStreamingCoordinator Owner { get; }
    internal VolumeGeneration Generation { get; }
    internal VolumeStreamingLease Lease { get; }
    internal bool Acknowledged { get; set; }
    internal ulong AcknowledgedTick { get; set; }
    internal ulong LastCameraFrame { get; set; }
    private bool _disposed;
    internal bool Disposed { get => Volatile.Read(ref _disposed); set => Volatile.Write(ref _disposed, value); }
    public ulong Frame { get; }
    public VolumePublicationInfo Info => Lease.Info;
    public ReadOnlySpan<PlanetVolumeMesh> Meshes => Lease.Meshes;
    /// <summary>Prepares metadata for this exact retained registration, without asserting current authority.</summary>
    public bool TryGetOpticalCoverage(out VolumeOpticalCoverage? coverage)
    {
        var result = Lease.TryGetOpticalCoverage(out coverage);
        return result && coverage is not null && coverage.Matches(Generation);
    }

    /// <summary>Explicitly prepares one bounded north-chart request on this retained registration.</summary>
    /// <remarks>Call outside command recording. No terrain requests are issued; missing coverage remains missing.
    /// Retained heights do not assert current frame, origin, depth or optical admission.</remarks>
    public bool TryPrepareGroundFogCoverage(NorthGroundFogFootprint request) =>
        Lease.TryPrepareGroundFogCoverage(Generation, request, this);

    /// <summary>Copies 16 engine-prepared upper altitudes in row-major 4x4 order without preparation or allocation.</summary>
    /// <remarks>False means unavailable or expired lease, wrong generation or a destination shorter than 16.
    /// A true result with zero mask is prepared but has no supported cells. Unset cells contain NaN.
    /// These retained metadata are never current-frame, depth, origin or fog-admission authority.</remarks>
    public bool TryCopyPreparedGroundFogCoverage(Span<float> upperAltitudes,
        out NorthGroundFogFootprint footprint, out ushort validMask) =>
        Lease.TryCopyPreparedGroundFogCoverage(Generation, upperAltitudes, out footprint, out validMask, this);

    /// <summary>Bounded near-frustum clearance on this registration's existing retained lease.</summary>
    public bool TryProveOpticalNearClearance(VolumeOpticalCoverage coverage, PlanetVector camera, double radiusMeters) =>
        Lease.TryProveOpticalNearClearance(coverage, camera, radiusMeters);
    public void Dispose() => Owner.ReleaseFrame(this);
}

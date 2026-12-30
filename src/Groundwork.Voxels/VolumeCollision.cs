using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

public enum VolumeQueryStatus { Clear, Contact, InitialOverlap, CoverageUnavailable, BudgetExceeded, Invalid }
public readonly record struct VolumeRayHit(double Distance, PlanetVector Position, PlanetVector Normal, ushort Material, bool IsTransition = false);
public readonly record struct VolumeRayResult(VolumeQueryStatus Status, int Count, VolumePublicationInfo Terrain, int TriangleTests);
/// <summary>Representative triangle indices into the same retained lease's Meshes and Triangles.</summary>
/// <remarks>Only the returned Count prefix is valid. Match result.Terrain to lease.Info; keep that lease alive.
/// Coincident hits retain the first triangle, while IsTransition can include other contributors.</remarks>
public readonly record struct VolumeRayTriangleRef(int MeshIndex, int TriangleIndex);
/// <summary>Axis segment endpoints and radius in planet-centered metres. Equal endpoints form a sphere.</summary>
public readonly record struct VolumeCapsule(PlanetVector A, PlanetVector B, double Radius);
public readonly record struct VolumeSweepResult(VolumeQueryStatus Status, double Fraction,
    PlanetVector Normal, VolumePublicationInfo Terrain, int TriangleTests, bool IsTransition = false);
/// <summary>Hard per-query ceilings. Exhaustion fails closed, never reports empty terrain.</summary>
public readonly record struct VolumeQueryLimits(int TriangleTests = 2_000_000, int Iterations = 64)
{
    public VolumeQueryLimits() : this(2_000_000, 64) { }
    public static VolumeQueryLimits Default => new(2_000_000, 64);
    internal bool Valid => TriangleTests is > 0 and <= 16_000_000 && Iterations is > 0 and <= 256;
}

// All arithmetic is double in the bounded plan-local lattice. No render floats or chart-local IDs.
internal readonly record struct CollisionVector(double X, double Y, double Z)
{
    public CollisionVector(PlanetVector p) : this(p.X, p.Y, p.Z) { }
    public PlanetVector Planet { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => new(X, Y, Z); }
    public double Length { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => Math.Sqrt(Dot(this, this)); }
    public bool Finite { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CollisionVector operator +(CollisionVector a, CollisionVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CollisionVector operator -(CollisionVector a, CollisionVector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CollisionVector operator *(CollisionVector a, double b) => new(a.X * b, a.Y * b, a.Z * b);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CollisionVector operator /(CollisionVector a, double b) => a * (1 / b);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Dot(CollisionVector a, CollisionVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static CollisionVector Cross(CollisionVector a, CollisionVector b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}

internal static partial class VolumeCollision
{
    internal static bool Covers(VolumeGeneration generation, CollisionVector low, CollisionVector high, bool requireFine = false)
    {
        var extent = generation.Selection.Width * 32;
        var inside = low.Finite && high.Finite && low.X >= 0 && low.Y >= 0 && low.Z >= 0 &&
            high.X <= extent && high.Y <= extent && high.Z <= extent;
        if (!inside || (!requireFine && !generation.Selection.RequiresFineCoverage))
            return inside;

        var plan = generation.Artifacts!.Plan;
        for (var z = First(low.Z); z <= Last(high.Z); z++)
        for (var y = First(low.Y); y <= Last(high.Y); y++)
        for (var x = First(low.X); x <= Last(high.X); x++)
            if (plan.Stride((z * plan.Height + y) * plan.Width + x) != 1)
                return false;
        return true;

        static int First(double coordinate) => Math.Max(0, (int)Math.Ceiling(coordinate / 32) - 1);
        int Last(double coordinate) => Math.Min(generation.Selection.Width - 1, (int)(coordinate / 32));
    }
    internal static CollisionVector Local(VolumeGeneration generation, PlanetVector p)
    {
        var origin = generation.Selection.Minimum.Vertex(0, 0, 0);
        var cell = generation.Selection.Descriptor.CellSizeMeters;
        return new(p.X / cell - origin.X, p.Y / cell - origin.Y, p.Z / cell - origin.Z);
    }
    private static CollisionVector MeshOffset(VolumeGeneration g, PlanetVolumeMesh m)
    {
        var origin = g.Selection.Minimum.Vertex(0, 0, 0);
        return new(Difference(m.Origin.X, origin.X), Difference(m.Origin.Y, origin.Y), Difference(m.Origin.Z, origin.Z));

        // Plan-local offsets are small, so the 64-bit difference is normally the exact 128-bit one.
        static double Difference(long value, long origin)
        {
            long difference = unchecked(value - origin);
            return ((value ^ origin) & (value ^ difference)) >= 0 && Math.Abs((double)difference) <= 1L << 52
                ? difference : (double)((Int128)value - origin);
        }
    }
    private static CollisionVector Vertex(VolumeGeneration g, PlanetVolumeMesh m, System.Numerics.Vector3 p) =>
        Vertex(MeshOffset(g, m), p);
    private static CollisionVector Vertex(CollisionVector offset, System.Numerics.Vector3 p) =>
        new(offset.X + p.X, offset.Y + p.Y, offset.Z + p.Z);
    internal static CollisionVector Min(CollisionVector a, CollisionVector b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    internal static CollisionVector Max(CollisionVector a, CollisionVector b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

    internal static VolumeRayResult Ray(VolumeGeneration g, PlanetVector start, PlanetVector end,
        Span<VolumeRayHit> hits, VolumeQueryLimits limits) => RayCore(g, start, end, hits, default, limits);

    internal static VolumeRayResult RayWithTriangleRefs(VolumeGeneration g, PlanetVector start, PlanetVector end,
        Span<VolumeRayHit> hits, Span<VolumeRayTriangleRef> triangles, VolumeQueryLimits limits)
    {
        if (triangles.Length < hits.Length ||
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(hits).Overlaps(System.Runtime.InteropServices.MemoryMarshal.AsBytes(triangles)))
            return new(VolumeQueryStatus.Invalid, 0, g.Info, 0);
        return RayCore(g, start, end, hits, triangles, limits);
    }

    // The exhaustive path is the test oracle: it intersects every triangle.
    internal static VolumeRayResult RayCore(VolumeGeneration g, PlanetVector start, PlanetVector end,
        Span<VolumeRayHit> hits, Span<VolumeRayTriangleRef> triangles, VolumeQueryLimits limits, bool exhaustive = false)
    {
        var a = Local(g, start); var b = Local(g, end); var delta = b - a; var length = delta.Length;
        if (!limits.Valid || hits.Length > 256 || !a.Finite || !b.Finite || !double.IsFinite(length) || length <= 0)
            return new(VolumeQueryStatus.Invalid, 0, g.Info, 0);
        if (!Covers(g, Min(a, b), Max(a, b))) return new(VolumeQueryStatus.CoverageUnavailable, 0, g.Info, 0);
        var count = 0; var tests = 0; var captureTriangles = !triangles.IsEmpty;
        var artifacts = g.Artifacts!;
        var meshes = artifacts.Meshes;
        var ray = new VolumeCollisionRayBounds(a, delta);
        for (var meshIndex = 0; meshIndex < meshes.Length; meshIndex++)
        {
            var mesh = meshes[meshIndex];
            var offset = MeshOffset(g, mesh);
            var hierarchy = artifacts.CollisionHierarchy[meshIndex];
            var nodeIndex = !exhaustive && artifacts.CollisionMetadata[meshIndex].Valid && hierarchy.Length != 0 &&
                hierarchy[0].Bounds.HasFiniteTranslatedDomain(offset) ? 0 : hierarchy.Length;
            for (var triangleIndex = 0; triangleIndex < mesh.Triangles.Length; triangleIndex++)
            {
                var skipped = false;
                while (nodeIndex < hierarchy.Length && hierarchy[nodeIndex].FirstTriangle == triangleIndex)
                {
                    ref readonly var node = ref hierarchy[nodeIndex];
                    if (!ray.Misses(node.Bounds, offset)) { nodeIndex++; continue; }
                    // Skipped triangles keep their charge, so budgets and reported tests do not change.
                    if (node.TriangleCount > limits.TriangleTests - tests)
                        return new(VolumeQueryStatus.BudgetExceeded, 0, g.Info, limits.TriangleTests);
                    tests += node.TriangleCount;
                    triangleIndex += node.TriangleCount - 1;
                    nodeIndex = node.Escape;
                    skipped = true;
                    break;
                }
                if (skipped) continue;
                ref readonly var t = ref mesh.Triangles[triangleIndex];
                if (++tests > limits.TriangleTests) return new(VolumeQueryStatus.BudgetExceeded, 0, g.Info, tests - 1);
                var x = Vertex(offset, t.A.Position); var y = Vertex(offset, t.B.Position); var z = Vertex(offset, t.C.Position);
                if (!Intersect(a, delta, x, y, z, out var fraction)) continue;
                var distance = fraction * length * g.Selection.Descriptor.CellSizeMeters;
                var duplicate = false;
                for (var i = 0; i < count; i++) if (Math.Abs(hits[i].Distance - distance) <= 1e-7 * g.Selection.Descriptor.CellSizeMeters)
                {
                    if (t.IsTransition) hits[i] = hits[i] with { IsTransition = true };
                    duplicate = true; break;
                }
                if (duplicate) continue;
                if (count == hits.Length) return new(VolumeQueryStatus.BudgetExceeded, 0, g.Info, tests);
                var n = CollisionVector.Cross(y - x, z - x); n /= n.Length;
                var point = new CollisionVector(start) + (new CollisionVector(end) - new CollisionVector(start)) * fraction;
                var hit = new VolumeRayHit(distance, point.Planet, n.Planet, t.A.Material, t.IsTransition);
                var slot = count++;
                while (slot > 0 && hits[slot - 1].Distance > distance)
                {
                    hits[slot] = hits[slot - 1];
                    if (captureTriangles) triangles[slot] = triangles[slot - 1];
                    slot--;
                }
                hits[slot] = hit;
                if (captureTriangles) triangles[slot] = new(meshIndex, triangleIndex);
            }
        }
        return new(count == 0 ? VolumeQueryStatus.Clear : VolumeQueryStatus.Contact, count, g.Info, tests);
    }

    internal static VolumeSweepResult Sweep(VolumeGeneration g, VolumeCapsule capsule, PlanetVector displacement,
        VolumeQueryLimits limits, PlanetVector? endA = null, PlanetVector? endB = null, bool requireFine = false, bool exhaustive = false, LooseBodyHoldTrace? trace = null, int traceSweep = 0, bool reuseLeafCache = true, scoped Span<VolumeCollisionCoherentCache> coherentCache = default
#if WP18_COLLISION_WORK_DIAGNOSTIC
        , VolumeCollisionWorkCounters? work = null
#endif
)
    {
        var manifold=default(VolumeCollisionContactManifold);
        return Sweep(g,capsule,displacement,limits,ref manifold,endA,endB,requireFine,exhaustive,trace,traceSweep,reuseLeafCache,coherentCache
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , work: work
#endif
);
    }

    internal static VolumeSweepResult Sweep(VolumeGeneration g, VolumeCapsule capsule, PlanetVector displacement,
        VolumeQueryLimits limits, scoped ref VolumeCollisionContactManifold manifold, PlanetVector? endA = null, PlanetVector? endB = null,
        bool requireFine = false, bool exhaustive = false, LooseBodyHoldTrace? trace = null, int traceSweep = 0,
        bool reuseLeafCache = true, scoped Span<VolumeCollisionCoherentCache> coherentCache = default,
        bool projectedContact = false, bool densityClear = false
#if WP18_COLLISION_WORK_DIAGNOSTIC
        , VolumeCollisionWorkCounters? work = null
#endif
)
    {
        // The common loose-body query. Anything unusual falls through with no work done.
        if (coherentCache.Length == 1 && reuseLeafCache && !exhaustive && trace is null && endA is null && endB is null && !requireFine
#if WP18_COLLISION_WORK_DIAGNOSTIC
            && work is null
#endif
            && TrySweepCoherentPoint(g, in capsule, displacement, limits, ref manifold, ref coherentCache[0],
                projectedContact, densityClear, out var coherent))
            return coherent;
        return SweepCore(WalkingQueryPolicy.None,default,g,capsule,displacement,limits,ref manifold,
            endA,endB,requireFine,exhaustive,trace,traceSweep,reuseLeafCache,coherentCache,projectedContact:projectedContact
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , work:work
#endif
        );
    }

    private static VolumeSweepResult SweepCore(WalkingQueryPolicy walkingPolicy,
        scoped Span<WalkingPolicyObservation> walkingObservation,VolumeGeneration g, VolumeCapsule capsule, PlanetVector displacement,
        VolumeQueryLimits limits, scoped ref VolumeCollisionContactManifold manifold, PlanetVector? endA = null, PlanetVector? endB = null,
        bool requireFine = false, bool exhaustive = false, LooseBodyHoldTrace? trace = null, int traceSweep = 0,
        bool reuseLeafCache = true, scoped Span<VolumeCollisionCoherentCache> coherentCache = default,
        bool observeOne = false, double initialFraction = 0, scoped Span<WalkingScanObservation> scanOutput = default,
        scoped Span<WalkingHorizontalBlockDecision> blockOutput = default, bool projectedContact = false
#if WP18_COLLISION_WORK_DIAGNOSTIC
        , VolumeCollisionWorkCounters? work = null
#endif
)
    {
#if WP18_COLLISION_WORK_DIAGNOSTIC
        using var stageQuery = work?.Enter(work.SampleCurrentBody
            ? VolumeCollisionStage.SampleQuerySetup : VolumeCollisionStage.QueryUnsplit) ?? default;
        if(work is not null) work.Values.SweepEntries++;
#endif
        manifold.Bind(g.CollisionIdentity,g.Info,capsule,displacement,limits);
        var scanState = default(WalkingScanObservation);
        if(scanOutput.Length==1)scanState=scanState with { Fraction=initialFraction };
        var a = Local(g, capsule.A); var b = Local(g, capsule.B);
        var cell = g.Selection.Descriptor.CellSizeMeters;
        var d = new CollisionVector(displacement) / cell; var r = capsule.Radius / cell;
        var da = endA is { } targetA ? Local(g, targetA) - a : d;
        var db = endB is { } targetB ? Local(g, targetB) - b : d;
        var padding = new CollisionVector(r, r, r);
        if (observeOne && a==b)
            return FinishWalkingScan(new(VolumeQueryStatus.Invalid,0,default,g.Info,0),"InvalidInput",trace,traceSweep,scanOutput,in scanState);
        if (!limits.Valid || !a.Finite || !b.Finite || !d.Finite || !double.IsFinite(d.Length) ||
            !da.Finite || !db.Finite || !double.IsFinite(da.Length) || !double.IsFinite(db.Length) || !double.IsFinite(r) || r <= 0 || r > 32 || (b - a).Length > 64)
            return FinishWalkingScan(new(VolumeQueryStatus.Invalid, 0, default, g.Info, 0), "InvalidInput",trace,traceSweep,scanOutput,in scanState);
        var lastA = a + da;
        var lastB = b + db;
        if (!Covers(g, Min(Min(a, b), Min(lastA, lastB)) - padding, Max(Max(a, b), Max(lastA, lastB)) + padding, requireFine))
            return FinishWalkingScan(new(VolumeQueryStatus.CoverageUnavailable, 0, default, g.Info, 0), "CoverageUnavailable",trace,traceSweep,scanOutput,in scanState);
        // Covered equal initial endpoints have the same midpoint. Immutable density needs one probe.
        // Keep the exhaustive oracle on the original three-probe path.
        bool pointAxis = a.X == b.X && a.Y == b.Y && a.Z == b.Z && da == db;
        // Opt-in WP18 projected contact: only ordinary point sweeps; exhaustive oracles keep the original path.
        bool projected = projectedContact && pointAxis && !exhaustive && endA is null && endB is null &&
            walkingPolicy==WalkingQueryPolicy.None && !observeOne && scanOutput.Length==0 && blockOutput.Length==0;
        bool pointInitialAxis = !exhaustive && a.X == b.X && a.Y == b.Y && a.Z == b.Z;
        var tests = 0;
        if (Embedded(g, a, limits, ref tests) || !pointInitialAxis &&
            (Embedded(g, b, limits, ref tests) || Embedded(g, (a + b) * 0.5, limits, ref tests)))
            return FinishWalkingScan(new(VolumeQueryStatus.InitialOverlap, 0, default, g.Info, tests), "DensityInitialOverlap",trace,traceSweep,scanOutput,in scanState);
        var speed = Math.Max(da.Length, db.Length); var fraction = initialFraction;
        const double skin = 1e-4;
        var frontLimit = r - skin;
        var backLimit = -r + skin;
        int finalNearestMesh=-1, finalNearestTriangle=-1;
        // Sixteen20-byte value references, including one32-bit triangle eligibility
        // mask each:320B bounded query-local scratch; capacity remains unchanged.
        Span<LeafRangeRef> leafCache = stackalloc LeafRangeRef[16];
        int leafCount=0;
        bool leafCacheReady=false;
#if WP18_COLLISION_WORK_DIAGNOSTIC
        using (work?.EnterSampled(VolumeCollisionStage.SampleCertificate) ?? default)
        {
#endif
        if (!exhaustive && reuseLeafCache && pointInitialAxis && da == db && coherentCache.Length == 1)
            leafCacheReady = TryCoherentLeafRanges(g, a, lastA, r, skin, speed, limits,
                ref coherentCache[0], leafCache, out leafCount
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , work: work
#endif
);
#if WP18_COLLISION_WORK_DIAGNOSTIC
        else if(work is not null) work.Values.CoherentGateNotAttempted++;
        }
        using var stageScan = work?.EnterSampled(VolumeCollisionStage.SampleScanOther) ?? default;
#endif
        // Query-local values only: the borrowed generation and all builder-owned bounds
        // are immutable for this entire sweep. Exhaustive execution retains its old path.
        int scratchMeshCount=!exhaustive && g.Artifacts!.Meshes.Length<=VolumePhysicsRead.MaximumMeshRegions
            ? g.Artifacts.Meshes.Length : 0;
        Span<CollisionVector> meshOffsets=stackalloc CollisionVector[scratchMeshCount];
        Span<byte> meshBoundsState=stackalloc byte[scratchMeshCount];
        meshBoundsState.Clear(); // bit0: offset cached; bit1: domain checked; bit2: valid domain.
        bool reuseMeshDomains=!exhaustive && g.Artifacts!.Meshes.Length<=meshOffsets.Length;
        for (var iteration = 0; iteration < limits.Iterations; iteration++)
        {
#if WP18_COLLISION_WORK_DIAGNOSTIC
            work?.Iteration(iteration);
#endif
            manifold.BeginIteration(fraction);
            // Pure function of this iteration's fixed inputs. Built only for the first proof
            // attempt of the iteration; an iteration without an attempt never builds it.
            var separatingMotion=default(SeparatingSkinMotion);
            bool separatingMotionReady=false;
            var currentA = a + da * fraction;
            var currentB = b + db * fraction;
            var queryBounds = VolumeCollisionQueryBounds.Create(currentA,currentB);
            // Beyond the remaining maximum endpoint reach, a nearest candidate can only
            // produce the original Clear result. Keep the cap out of contact/advance arithmetic.
            var terminalDistance = speed <= 1024 ? r + skin + speed * Math.Max(0, 1 - fraction) : double.PositiveInfinity;
            var nearest = double.PositiveInfinity; var normal = default(CollisionVector);
            var nearestTransition = false;
            int traceIndex=-1, nearestMesh=-1, nearestTriangle=-1, tieCount=0, tieMesh=-1, tieTriangle=-1;
            if(scanOutput.Length==1)scanState=new(WalkingScanOutcome.Unavailable,true,false,null,
                WalkingScanTerminal.None,fraction,currentA.Planet,currentB.Planet,speed,nearest,default,
                -1,-1,0,-1,-1,false,tests,double.NaN,double.NaN);
            if(trace is not null)
            {
                traceIndex=trace.IterationCount;
                trace.Iteration(new() { Sweep=traceSweep, Iteration=iteration, CurrentA=currentA.Planet, CurrentB=currentB.Planet,
                    Fraction=fraction, Speed=speed, Nearest=nearest, Mesh=-1, Triangle=-1, TransitionTieMesh=-1,
                    TransitionTieTriangle=-1, Advance=double.NaN, NextFraction=double.NaN, TriangleTests=tests });
                if(traceIndex>=trace.Iterations.Length) traceIndex=-1;
            }
            var artifacts = g.Artifacts!;
            int leafCursor=0;
            for (int meshIndex = 0; meshIndex < artifacts.Meshes.Length; meshIndex++)
            {
#if WP18_COLLISION_WORK_DIAGNOSTIC
                if(work is not null) work.Values.MeshVisits++;
#endif
                var mesh = artifacts.Meshes[meshIndex];
                if(leafCacheReady)
                {
                    // A successful immutable leaf collection already excludes this whole mesh.
                    // Keep the original logical ordinal charges before reading mesh-domain metadata.
                    while(leafCursor<leafCount && leafCache[leafCursor].MeshIndex<meshIndex) leafCursor++;
                    if(leafCursor==leafCount || leafCache[leafCursor].MeshIndex!=meshIndex)
                    {
                        int gap=mesh.Triangles.Length;
                        if(gap==0) continue;
#if WP18_COLLISION_WORK_DIAGNOSTIC
                        work?.Skip(VolumeCollisionWorkSkip.WholeMeshGap,gap,limits.TriangleTests-tests);
#endif
                        if(gap>limits.TriangleTests-tests)
                            return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded,0,default,g.Info,limits.TriangleTests),"TriangleBudgetCachedGap",trace,traceSweep,scanOutput,in scanState);
                        tests+=gap;
                        continue;
                    }
                }
                CollisionVector meshOffset;
                if(reuseMeshDomains && (meshBoundsState[meshIndex]&1)!=0) meshOffset=meshOffsets[meshIndex];
                else
                {
                    meshOffset=MeshOffset(g,mesh);
                    if(reuseMeshDomains) { meshOffsets[meshIndex]=meshOffset; meshBoundsState[meshIndex]=1; }
                }
                var hierarchy = artifacts.CollisionHierarchy[meshIndex];
                int nodeIndex = 0;
                bool planeOriginMatches = artifacts.Plan.Minimum == g.Selection.Minimum;
                bool validMetadata = !exhaustive && artifacts.CollisionMetadata[meshIndex].Valid;
                bool validatedBounds=false;
                if(reuseMeshDomains && validMetadata)
                {
                    if((meshBoundsState[meshIndex]&2)==0)
                    {
                        bool rootDomain=hierarchy.Length>0 && hierarchy[0].FirstTriangle==0 &&
                            hierarchy[0].TriangleCount==mesh.Triangles.Length && hierarchy[0].Escape==hierarchy.Length &&
                            hierarchy[0].Bounds.HasFiniteTranslatedDomain(meshOffset);
                        meshBoundsState[meshIndex]|=(byte)(2|(rootDomain?4:0));
                    }
                    validatedBounds=(meshBoundsState[meshIndex]&4)!=0;
                }
                // A whole-mesh certificate proves every triangle uses this exact plane predicate.
                bool sharedPlane = validMetadata && planeOriginMatches && hierarchy.Length > 0 &&
                    hierarchy[0].FirstTriangle == 0 && hierarchy[0].TriangleCount == mesh.Triangles.Length &&
                    hierarchy[0].Escape == hierarchy.Length && hierarchy[0].Plane.Valid;
                bool sharedPlaneRejects = sharedPlane && hierarchy[0].Plane.Rejects(currentA,currentB,lastA,lastB,frontLimit,backLimit);
                for (int triangleIndex = 0; triangleIndex < mesh.Triangles.Length; triangleIndex++)
                {
                    bool skipped = false;
                    if (leafCacheReady)
                    {
                        while(leafCursor<leafCount && (leafCache[leafCursor].MeshIndex<meshIndex ||
                            leafCache[leafCursor].MeshIndex==meshIndex &&
                            leafCache[leafCursor].FirstTriangle+leafCache[leafCursor].TriangleCount<=triangleIndex))
                            leafCursor++;
                        bool hasLeaf=leafCursor<leafCount && leafCache[leafCursor].MeshIndex==meshIndex;
                        int first=hasLeaf?leafCache[leafCursor].FirstTriangle:mesh.Triangles.Length;
                        if(triangleIndex<first)
                        {
                            int gap=first-triangleIndex;
#if WP18_COLLISION_WORK_DIAGNOSTIC
                            work?.Skip(VolumeCollisionWorkSkip.IntraMeshGap,gap,limits.TriangleTests-tests);
#endif
                            if(gap>limits.TriangleTests-tests)
                                return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded,0,default,g.Info,limits.TriangleTests),"TriangleBudgetCachedGap",trace,traceSweep,scanOutput,in scanState);
                            tests+=gap; triangleIndex+=gap-1;
                            continue;
                        }
                        if(triangleIndex==first)
                        {
                            // Ordinal tests above need only cached ints. Read the large immutable
                            // range by reference only at its first original triangle.
                            ref readonly VolumeCollisionRange leaf = ref hierarchy[leafCache[leafCursor].NodeIndex];
                            if((sharedPlane?sharedPlaneRejects:planeOriginMatches && leaf.Plane.Rejects(currentA,currentB,lastA,lastB,frontLimit,backLimit)) ||
                                (validatedBounds ? leaf.Bounds.CannotImproveValidated(meshOffset,in queryBounds,Math.Min(nearest,terminalDistance),r-skin) :
                                    leaf.Bounds.CannotImprove(meshOffset,in queryBounds,Math.Min(nearest,terminalDistance),r-skin)))
                            {
#if WP18_COLLISION_WORK_DIAGNOSTIC
                            work?.Skip(VolumeCollisionWorkSkip.LeafCombined,leaf.TriangleCount,limits.TriangleTests-tests);
#endif
                                if(leaf.TriangleCount>limits.TriangleTests-tests)
                                    return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded,0,default,g.Info,limits.TriangleTests),"TriangleBudgetCachedLeaf",trace,traceSweep,scanOutput,in scanState);
                                tests+=leaf.TriangleCount; triangleIndex+=leaf.TriangleCount-1; leafCursor++;
                                continue;
                            }
                        }
                        int relativeTriangle = triangleIndex - first;
                        if (hasLeaf && (leafCache[leafCursor].EligibilityMask & (1u << relativeTriangle)) == 0)
                        {
                            // Charge the same consecutive omitted ordinals, bounded by this leaf.
                            uint mask=leafCache[leafCursor].EligibilityMask;
                            int remaining=leafCache[leafCursor].TriangleCount-relativeTriangle;
                            int run=Math.Min(remaining,System.Numerics.BitOperations.TrailingZeroCount(mask>>relativeTriangle));
#if WP18_COLLISION_WORK_DIAGNOSTIC
                            work?.Skip(VolumeCollisionWorkSkip.Mask,run,limits.TriangleTests-tests);
#endif
                            if(run>limits.TriangleTests-tests)
                                return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded,0,default,g.Info,limits.TriangleTests),"TriangleBudgetCachedMask",trace,traceSweep,scanOutput,in scanState);
                            tests+=run; triangleIndex+=run-1;
                            continue;
                        }
                    }
                    else if (validMetadata)
                    {
                        while (nodeIndex < hierarchy.Length && hierarchy[nodeIndex].FirstTriangle == triangleIndex)
                        {
                            ref readonly VolumeCollisionRange node = ref hierarchy[nodeIndex];
                            if ((sharedPlane ? sharedPlaneRejects : planeOriginMatches && node.Plane.Rejects(currentA,currentB,lastA,lastB,frontLimit,backLimit)) ||
                                (validatedBounds ? node.Bounds.CannotImproveValidated(meshOffset,in queryBounds,Math.Min(nearest,terminalDistance),r-skin) :
                                    node.Bounds.CannotImprove(meshOffset, in queryBounds, Math.Min(nearest, terminalDistance), r - skin)))
                            {
#if WP18_COLLISION_WORK_DIAGNOSTIC
                            work?.Skip(VolumeCollisionWorkSkip.HierarchyCombined,node.TriangleCount,limits.TriangleTests-tests);
#endif
                                if (node.TriangleCount > limits.TriangleTests - tests)
                                    return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, limits.TriangleTests), "TriangleBudgetSkippedNode",trace,traceSweep,scanOutput,in scanState);
                                tests += node.TriangleCount;
                                triangleIndex += node.TriangleCount - 1;
                                nodeIndex = node.Escape;
                                skipped = true;
                                break;
                            }
                            nodeIndex++;
                        }
                    }
                    if (skipped) continue;
                    if (validMetadata &&
                        (validatedBounds ? VolumeCollisionTriangleBounds.Create(mesh.Triangles[triangleIndex]).CannotImproveValidated(meshOffset,in queryBounds,Math.Min(nearest,terminalDistance),r-skin) :
                            VolumeCollisionTriangleBounds.Create(mesh.Triangles[triangleIndex]).CannotImprove(meshOffset, in queryBounds, Math.Min(nearest, terminalDistance), r - skin)))
                    {
#if WP18_COLLISION_WORK_DIAGNOSTIC
                        work?.Skip(VolumeCollisionWorkSkip.TriangleBound,1,limits.TriangleTests-tests);
#endif
                        if (++tests > limits.TriangleTests) return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, tests - 1), "TriangleBudget",trace,traceSweep,scanOutput,in scanState);
                        continue;
                    }
                    ref readonly var triangle = ref mesh.Triangles[triangleIndex];
                    if (++tests > limits.TriangleTests) return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, tests - 1), "TriangleBudget",trace,traceSweep,scanOutput,in scanState);
#if WP18_COLLISION_WORK_DIAGNOSTIC
                    // Only the selected body's candidates acquire timestamps. Includes plane checks,
                    // exact geometry/proofs and nearest-result aggregation; not a pure narrowphase metric.
                    using var stageGeometry = work?.EnterSampled(VolumeCollisionStage.SampleGeometry) ?? default;
#endif
                    var x = Vertex(meshOffset, triangle.A.Position); var y = Vertex(meshOffset, triangle.B.Position); var z = Vertex(meshOffset, triangle.C.Position);
                    if (!sharedPlane)
                    {
                        var face = CollisionVector.Cross(y - x, z - x);
                        var faceLength = face.Length;
                        if (faceLength > 1e-12)
                        {
                            face /= faceLength;
                            var fromA = CollisionVector.Dot(currentA - x, face);
                            var fromB = CollisionVector.Dot(currentB - x, face);
                            var toA = CollisionVector.Dot(lastA - x, face);
                            var toB = CollisionVector.Dot(lastB - x, face);
                            // Both ends of the remaining sweep must be on the same side of the plane.
#if WP18_COLLISION_WORK_DIAGNOSTIC
                            if (Math.Min(Math.Min(fromA, fromB), Math.Min(toA, toB)) >= frontLimit ||
                                Math.Max(Math.Max(fromA, fromB), Math.Max(toA, toB)) <= backLimit)
                            { work?.Skip(VolumeCollisionWorkSkip.Plane,1,1); continue; }
#else
                            if (Math.Min(Math.Min(fromA, fromB), Math.Min(toA, toB)) >= frontLimit ||
                                Math.Max(Math.Max(fromA, fromB), Math.Max(toA, toB)) <= backLimit) continue;
#endif
                        }
                    }
#if WP18_COLLISION_WORK_DIAGNOSTIC
                    if(work is not null) work.Values.OrdinarySegmentTriangleCalls++;
#endif
                    var distance = SegmentTriangle(currentA, currentB, x, y, z, out var separation, pointFastPath: !exhaustive);
                    bool initialOverlap = fraction == 0 && distance < r - skin;
                    if(pointAxis && endA is null && endB is null && manifold.Wants(distance,r,skin,speed,fraction))
                    {
                        var proposalNormal=distance>1e-12?separation/distance:CollisionVector.Cross(y-x,z-x);
                        if(proposalNormal.Length>0) proposalNormal/=proposalNormal.Length;
                        manifold.Consider(new(proposalNormal,meshIndex,triangleIndex,distance,triangle.IsTransition));
                    }
                    // This triangle alone is irrelevant only after a proof over the whole remaining
                    // motion. Keep its original logical charge and continue testing every other
                    // triangle, including later obstacles and relevant transition/normal ties.
#if WP18_COLLISION_WORK_DIAGNOSTIC
                    if (!initialOverlap && pointAxis &&
                        (distance < nearest - 1e-10 || (Math.Abs(distance - nearest) <= 1e-10 && triangle.IsTransition)))
                    {
                        if(work is not null) work.Values.OrdinarySeparatingProofAttempts++;
                        if(TryExcludeSeparatingSkinTriangle(ref separatingMotion,ref separatingMotionReady,
                            a,b,da,db,fraction,r,skin,x,y,z,distance,separation))
                        { if(work is not null) work.Values.OrdinarySeparatingProofSuccesses++; continue; }
                    }
#else
                    if (!initialOverlap && pointAxis &&
                        (distance < nearest - 1e-10 || (Math.Abs(distance - nearest) <= 1e-10 && triangle.IsTransition)) &&
                        TryExcludeSeparatingSkinTriangle(ref separatingMotion, ref separatingMotionReady,
                        a, b, da, db, fraction, r, skin, x, y, z, distance, separation)) continue;
#endif
                    // A losing/tied candidate never contributes its normal. Retain the exact
                    // normalization arithmetic only when the original result consumes it.
                    if (initialOverlap || distance < nearest - 1e-10)
                    {
                        var n = distance > 1e-12 ? separation / distance : CollisionVector.Cross(y - x, z - x);
                        if (n.Length > 0) n /= n.Length;
                        if(initialOverlap && scanOutput.Length==1)scanState=scanState with { Nearest=distance, Normal=n.Planet, Mesh=meshIndex, Triangle=triangleIndex, TriangleTests=tests };
                        if (initialOverlap) return FinishWalkingScan(new(VolumeQueryStatus.InitialOverlap, 0, n.Planet, g.Info, tests), "MeshInitialOverlap",trace,traceSweep,scanOutput,in scanState);
                        nearest = distance; normal = n; nearestTransition = triangle.IsTransition;
                        nearestMesh=meshIndex; nearestTriangle=triangleIndex;
                        if(trace is not null || scanOutput.Length==1) { tieCount=0; tieMesh=tieTriangle=-1; }
                    }
                    else if (Math.Abs(distance - nearest) <= 1e-10 && triangle.IsTransition)
                    {
                        nearestTransition = true;
                        if(trace is not null || scanOutput.Length==1) { tieCount++; tieMesh=meshIndex; tieTriangle=triangleIndex; }
                    }
                    if(scanOutput.Length==1)scanState=scanState with { Nearest=nearest,Normal=normal.Planet,
                        Mesh=nearestMesh,Triangle=nearestTriangle,TieCount=tieCount,TieMesh=tieMesh,
                        TieTriangle=tieTriangle,IsTransition=nearestTransition,TriangleTests=tests };
                }
            }
            if(scanOutput.Length==1)scanState=scanState with { ScanCompleted=true,TriangleTests=tests };
            if(traceIndex>=0)
            {
                ref var observation=ref trace!.Iterations[traceIndex];
                observation.Nearest=nearest; observation.Normal=normal.Planet; observation.TriangleTests=tests;
                observation.Mesh=nearestMesh; observation.Triangle=nearestTriangle; observation.TieCount=tieCount;
                if(nearestMesh>=0)
                {
                    var selectedMesh=artifacts.Meshes[nearestMesh];
                    var selectedTriangle=selectedMesh.Triangles[nearestTriangle];
                    var selectedOffset=MeshOffset(g,selectedMesh);
                    observation.TriangleA=Vertex(selectedOffset,selectedTriangle.A.Position).Planet;
                    observation.TriangleB=Vertex(selectedOffset,selectedTriangle.B.Position).Planet;
                    observation.TriangleC=Vertex(selectedOffset,selectedTriangle.C.Position).Planet;
                }
                observation.TransitionTieMesh=tieMesh; observation.TransitionTieTriangle=tieTriangle;
                observation.NearestTransition=nearestTransition;
                observation.ReturnReason="Advance";
            }
            if(projected && leafCacheReady && nearest<=r+skin && fraction>0 &&
                TryPassTangentContact(g,a,da,fraction,r,skin,nearestMesh,nearestTriangle,limits,ref tests,leafCache[..leafCount],out var passed))
                return FinishWalkingScan(passed,"TangentSeparatedCertificate",trace,traceSweep,scanOutput,in scanState);
            if (nearest <= r + skin)
            { if(pointAxis && endA is null && endB is null) manifold.Confirm(fraction); return FinishWalkingScan(new(VolumeQueryStatus.Contact, fraction, normal.Planet, g.Info, tests, nearestTransition), "ContactDistance",trace,traceSweep,scanOutput,in scanState); }
            if (speed == 0 || double.IsPositiveInfinity(nearest)) return FinishWalkingScan(new(VolumeQueryStatus.Clear, 1, default, g.Info, tests), "ZeroSpeedOrNoCandidate",trace,traceSweep,scanOutput,in scanState);
            var advance = (nearest - r - skin) / speed;
            if(projected && leafCacheReady)
                advance=Math.Max(advance,ProjectedLeafAdvance(g,currentA,da,r+0.5*skin,leafCache[..leafCount]));
            if(scanOutput.Length==1)scanState=scanState with { Advance=advance,NextFraction=fraction+advance };
            if(traceIndex>=0) { trace!.Iterations[traceIndex].Advance=advance; trace.Iterations[traceIndex].NextFraction=fraction+advance; }
            if (fraction + advance > 1) return FinishWalkingScan(new(VolumeQueryStatus.Clear, 1, default, g.Info, tests), "AdvanceBeyondEnd",trace,traceSweep,scanOutput,in scanState);
            if (advance <= 1e-12)
            { if(pointAxis && endA is null && endB is null) manifold.Confirm(fraction); return FinishWalkingScan(new(VolumeQueryStatus.Contact, fraction, normal.Planet, g.Info, tests, nearestTransition), "AdvanceTolerance",trace,traceSweep,scanOutput,in scanState); }
            if(observeOne)
            {
                scanOutput[0]=scanState with { Outcome=WalkingScanOutcome.WouldAdvance };
                return new(VolumeQueryStatus.Invalid,0,default,g.Info,tests); // Private carrier only; no Sweep result is exposed.
            }
            double walkingNext = default;
            var firstUncertified = default(WalkingFirstUncertifiedFeature);
            var wholeMotionApplied = walkingPolicy is WalkingQueryPolicy.WholeMotionHorizontal or WalkingQueryPolicy.WholeMotionHorizontalBlocked &&
                TryWalkingWholeMotion(walkingPolicy,walkingObservation,g,a,b,da,db,r,limits,
                    exhaustive,pointInitialAxis,iteration,fraction,advance,ref tests,out walkingNext,out firstUncertified);
            if(wholeMotionApplied) fraction=walkingNext;
            else
            {
                if(walkingPolicy==WalkingQueryPolicy.WholeMotionHorizontalBlocked && blockOutput.Length==1 && iteration==0)
                {
                    var blocked=TryWalkingHorizontalBlock(g,capsule,displacement,endA,endB,a,b,da,db,r,
                        limits,pointInitialAxis,iteration,fraction,nearestMesh,nearestTriangle,firstUncertified,ref tests,out var decision);
                    blockOutput[0]=decision;
                    if(blocked)
                        return new(VolumeQueryStatus.Invalid,0,default,g.Info,tests); // Private blocked-only carrier.
                }
                fraction += advance;
            }
            finalNearestMesh=nearestMesh; finalNearestTriangle=nearestTriangle;
            // Without a coherent hit, collect query-local classifications only after the
            // original first advancement. Collection reads no triangle payload/bounds
            // and never changes logical test charges.
            if(iteration==0 && !leafCacheReady && reuseLeafCache && !exhaustive && limits.Iterations>1 &&
                pointInitialAxis && da.X==db.X && da.Y==db.Y && da.Z==db.Z)
#if WP18_COLLISION_WORK_DIAGNOSTIC
                using (work?.EnterSampled(VolumeCollisionStage.SampleCertificate) ?? default)
#endif
                leafCacheReady=TryCollectLeafRanges(g,a,b,da,db,r,skin,speed,leafCache,out leafCount);
            // Projected contact: a sweep still advancing after a few iterations is a grazing case.
            // Apply the unchanged terminal certificates now instead of after the whole ceiling.
            if(projected && iteration+1==ProjectedStallIterations && iteration+1<limits.Iterations &&
                TryFinishStalled(g,a,b,da,db,fraction,r,skin,finalNearestMesh,finalNearestTriangle,limits,
                    ref tests,ref manifold,trace,traceSweep,leafCacheReady?leafCache[..leafCount]:default,out var stalled))
                return stalled;
        }
        // Only a previously exhausted point sweep may use this bounded geometric certificate.
        // It cannot change any earlier Clear/Contact result or raise either query ceiling.
        manifold.Invalidate(); // Only SkinContact's final scan may create fresh returned-fraction proposals.
#if WP18_COLLISION_WORK_DIAGNOSTIC
        using var stageTerminalCertificates = work?.EnterSampled(VolumeCollisionStage.SampleCertificate) ?? default;
#endif
        if (TryFinishFace(g,a,b,da,db,fraction,r,skin,finalNearestMesh,finalNearestTriangle,limits,ref tests,out var certified,exhaustive:exhaustive))
            return FinishWalkingScan(certified,"FaceCertificate",trace,traceSweep,scanOutput,in scanState);
        if (TryFinishSeparated(g,a,b,da,db,fraction,r,skin,limits,ref tests,out var separated,exhaustive:exhaustive,rejectionTrace:trace,rejectionSweep:traceSweep))
            return FinishWalkingScan(separated,"SeparatedCertificate",trace,traceSweep,scanOutput,in scanState);
        if (TryFinishSkinContact(g,a,b,da,db,fraction,r,skin,finalNearestMesh,finalNearestTriangle,limits,ref tests,ref manifold,out var skinContact,exhaustive:exhaustive))
            return FinishWalkingScan(skinContact,"SkinContactCertificate",trace,traceSweep,scanOutput,in scanState);
        return FinishWalkingScan(new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, tests), "IterationBudget",trace,traceSweep,scanOutput,in scanState);
    }

    /// <summary>Iteration after which a projected-contact sweep tries the terminal certificates.</summary>
    internal const int ProjectedStallIterations = 4;

    /// <summary>Separating-plane advancement bound over the collected leaf candidates (projected
    /// contact). For an eligible triangle with closest point q and unit v=(p-q)/|p-q|, the triangle
    /// lies in Dot(x-q,v)&lt;=0, so Dot(p(t)-q,v) is a lower bound on its distance that is linear in
    /// t. Triangles outside the collected leaves cannot reach the contact band during this sweep.
    /// The earliest time any candidate's bound reaches the target is therefore conservative.
    /// A triangle at or inside the target puts no limit on this: the preceding scan would have reported it as a
    /// contact unless it had proved it harmless for the whole remaining motion. That is the usual state of the
    /// ground below a rolling sphere. Returns 0 for non-finite arithmetic.</summary>
    private static double ProjectedLeafAdvance(VolumeGeneration g, CollisionVector p, CollisionVector d,
        double target, scoped ReadOnlySpan<LeafRangeRef> leaves)
    {
        var artifacts=g.Artifacts!;
        double best=double.PositiveInfinity, prune=double.PositiveInfinity, speed=d.Length;
        foreach(var leaf in leaves)
        {
            var mesh=artifacts.Meshes[leaf.MeshIndex];
            var offset=MeshOffset(g,mesh);
            for(int relative=0;relative<leaf.TriangleCount;relative++)
            {
                if((leaf.EligibilityMask&(1u<<relative))==0) continue;
                ref readonly var t=ref mesh.Triangles[leaf.FirstTriangle+relative];
                // A triangle beyond its bounds' distance closes no faster than the full speed.
                // It cannot lower the current minimum, so the exact closest point is not needed.
                if(VolumeCollisionTriangleBounds.Create(in t).DistanceExceeds(offset,p,prune)) continue;
                var x=Vertex(offset,t.A.Position); var y=Vertex(offset,t.B.Position); var z=Vertex(offset,t.C.Position);
                var v=p-Closest(p,x,y,z);
                double distance=v.Length;
                if(!double.IsFinite(distance)) return 0;
                if(!(distance>target)) continue;
                v/=distance;
                double closing=-CollisionVector.Dot(d,v);
                if(!double.IsFinite(closing)) return 0;
                if(closing<=0) continue;
                double time=(distance-target)/closing;
                if(time<best) { best=time; prune=target+best*speed; }
            }
        }
        // Relative guard against rounding in distance, direction and closing rate. Beyond the
        // remaining motion the ordinary AdvanceBeyondEnd rule applies.
        return double.IsFinite(best) ? best*(1-1e-9) : 2;
    }

    // Projected contact only: the bound stops within the contact band, where a triangle the sphere only slides past
    // looks like a contact. Motion that the unchanged separated certificate proves free is not one. Real contacts end
    // closer than the radius, so one distance avoids the certificate for them.
    private static bool TryPassTangentContact(VolumeGeneration g, CollisionVector a, CollisionVector d, double fraction,
        double r, double skin, int nearestMesh, int nearestTriangle, VolumeQueryLimits limits, ref int tests,
        scoped ReadOnlySpan<LeafRangeRef> leaves, out VolumeSweepResult result)
    {
        result=default;
        var mesh=g.Artifacts!.Meshes[nearestMesh];
        ref readonly var t=ref mesh.Triangles[nearestTriangle];
        var offset=MeshOffset(g,mesh);
        var last=a+d;
        double end=(last-Closest(last,Vertex(offset,t.A.Position),Vertex(offset,t.B.Position),Vertex(offset,t.C.Position))).Length;
        return end>=r && TryFinishSeparated(g,a,a,d,d,fraction,r,skin,limits,ref tests,out result,leaves:leaves);
    }

    // Projected contact only: the unchanged terminal certificates at the current certified-free
    // fraction, restricted to the sweep's collected leaves when available.
    private static bool TryFinishStalled(VolumeGeneration g, CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double fraction, double r, double skin, int nearestMesh,
        int nearestTriangle, VolumeQueryLimits limits, ref int tests, scoped ref VolumeCollisionContactManifold manifold,
        LooseBodyHoldTrace? trace, int traceSweep, scoped ReadOnlySpan<LeafRangeRef> leaves, out VolumeSweepResult result)
    {
        Span<WalkingScanObservation> none = default;
        var scanState = default(WalkingScanObservation);
        manifold.Invalidate(); // Same proposal rule as the terminal path.
        if (TryFinishFace(g,a,b,da,db,fraction,r,skin,nearestMesh,nearestTriangle,limits,ref tests,out var certified,leaves:leaves))
        { result=FinishWalkingScan(certified,"StallFaceCertificate",trace,traceSweep,none,in scanState); return true; }
        if (TryFinishSeparated(g,a,b,da,db,fraction,r,skin,limits,ref tests,out var separated,rejectionTrace:trace,rejectionSweep:traceSweep,leaves:leaves))
        { result=FinishWalkingScan(separated,"StallSeparatedCertificate",trace,traceSweep,none,in scanState); return true; }
        if (TryFinishSkinContact(g,a,b,da,db,fraction,r,skin,nearestMesh,nearestTriangle,limits,ref tests,ref manifold,out var skinContact,leaves:leaves))
        { result=FinishWalkingScan(skinContact,"StallSkinContactCertificate",trace,traceSweep,none,in scanState); return true; }
        result=default;
        return false;
    }

    // Next to very uneven densities the trilinear solid can bulge past the committed mesh by more than a body radius.
    // The mesh is the surface that bodies touch, so there it decides: a point is outside when a straight segment
    // reaches an open corner of its mesh cell without crossing a triangle. Without that proof it stays embedded.
    // The proof runs only for a start that trilinear density rejects. The bounds and triangles it looks at count
    // against the query's limits.
    private static bool Embedded(VolumeGeneration g, CollisionVector p, VolumeQueryLimits limits, ref int tests) =>
        Solid(g, p) && !ReachesOpenCorner(g, p, limits, ref tests);

    private static bool ReachesOpenCorner(VolumeGeneration g, CollisionVector p, VolumeQueryLimits limits, ref int tests)
    {
        var plan = g.Artifacts!.Plan;
        // Coarse meshes know only every second vertex. An open vertex between them can lie inside the mesh.
        var stride = plan.Stride(plan.BrickAt(new((int)p.X, (int)p.Y, (int)p.Z)));
        var x = (int)p.X / stride * stride; var y = (int)p.Y / stride * stride; var z = (int)p.Z / stride * stride;
        for (var corner = 0; corner < 8; corner++)
        {
            var i = x + (corner & 1) * stride; var j = y + (corner >> 1 & 1) * stride; var k = z + (corner >> 2) * stride;
            var open = new CollisionVector(i, j, k);
            if (((i | j | k) & 1) != 0 && TouchesCoarseBrick(plan, i, j, k)) continue;
            if (!Covers(g, p, Max(p, open)) || plan.ReadLattice(i, j, k) <= 0) continue;
            if (limits.TriangleTests <= tests) return false;
            var crossed = CrossesTriangle(g, p, open, new(limits.TriangleTests - tests, limits.Iterations), out var charged);
            tests += charged;
            if (!crossed) return true;
        }
        return false;
    }

    // A fine brick shares its faces with coarse neighbors, and there the mesh follows the coarse vertices.
    private static bool TouchesCoarseBrick(VolumeMeshPlan plan, int i, int j, int k)
    {
        for (var z = Math.Max(0, k - 1) / 32; z <= Math.Min(k / 32, plan.Depth - 1); z++)
        for (var y = Math.Max(0, j - 1) / 32; y <= Math.Min(j / 32, plan.Height - 1); y++)
        for (var x = Math.Max(0, i - 1) / 32; x <= Math.Min(i / 32, plan.Width - 1); x++)
            if (plan.Stride((z * plan.Height + y) * plan.Width + x) != 1) return true;
        return false;
    }

    // True also when the budget ends before the whole segment is checked.
    private static bool CrossesTriangle(VolumeGeneration g, CollisionVector from, CollisionVector to,
        VolumeQueryLimits limits, out int tests)
    {
        tests = 0;
        var delta = to - from;
        var ray = new VolumeCollisionRayBounds(from, delta);
        var artifacts = g.Artifacts!;
        for (var meshIndex = 0; meshIndex < artifacts.Meshes.Length; meshIndex++)
        {
            var mesh = artifacts.Meshes[meshIndex];
            var offset = MeshOffset(g, mesh);
            var hierarchy = artifacts.CollisionHierarchy[meshIndex];
            var nodeIndex = artifacts.CollisionMetadata[meshIndex].Valid && hierarchy.Length != 0 &&
                hierarchy[0].Bounds.HasFiniteTranslatedDomain(offset) ? 0 : hierarchy.Length;
            for (var triangleIndex = 0; triangleIndex < mesh.Triangles.Length; triangleIndex++)
            {
                var skipped = 0;
                while (nodeIndex < hierarchy.Length && hierarchy[nodeIndex].FirstTriangle == triangleIndex)
                {
                    if (tests >= limits.TriangleTests) return true;
                    tests++;
                    ref readonly var node = ref hierarchy[nodeIndex];
                    if (!ray.Misses(node.Bounds, offset)) { nodeIndex++; continue; }
                    skipped = node.TriangleCount;
                    nodeIndex = node.Escape;
                    break;
                }
                if (skipped > 0) { triangleIndex += skipped - 1; continue; }
                if (tests >= limits.TriangleTests) return true;
                tests++;
                ref readonly var triangle = ref mesh.Triangles[triangleIndex];
                if (Intersect(from, delta, Vertex(offset, triangle.A.Position), Vertex(offset, triangle.B.Position),
                    Vertex(offset, triangle.C.Position), out _)) return true;
            }
        }
        return false;
    }

    private static bool Solid(VolumeGeneration g, CollisionVector p)
    {
        // Trilinear density only rejects an initially embedded body. Contact geometry is the
        // exact committed mesh, including its Transvoxel transition triangles.
        var x = (int)Math.Floor(p.X); var y = (int)Math.Floor(p.Y); var z = (int)Math.Floor(p.Z);
        var value = 0d;
        var plan = g.Artifacts!.Plan;
        for (var k = 0; k < 2; k++)
            for (var j = 0; j < 2; j++)
                for (var i = 0; i < 2; i++)
                {
                    var weight = (i == 0 ? 1 - (p.X - x) : p.X - x) *
                        (j == 0 ? 1 - (p.Y - y) : p.Y - y) * (k == 0 ? 1 - (p.Z - z) : p.Z - z);
                    if (weight != 0)
                        value += (double)plan.ReadLattice(x + i, y + j, z + k) * weight;
                }
        return value < 0;
    }
    private static bool Intersect(CollisionVector p, CollisionVector d, CollisionVector a, CollisionVector b, CollisionVector c, out double t)
    {
        var e = b - a; var f = c - a; var h = CollisionVector.Cross(d, f); var det = CollisionVector.Dot(e, h);
        t = 0;
        if (Math.Abs(det) < 1e-14) return false;
        var s = p - a; var u = CollisionVector.Dot(s, h) / det;
        var q = CollisionVector.Cross(s, e); var v = CollisionVector.Dot(d, q) / det;
        t = CollisionVector.Dot(f, q) / det;
        return u >= -1e-10 && v >= -1e-10 && u + v <= 1 + 1e-10 && t >= 0 && t <= 1;
    }
    internal static double SegmentTriangle(CollisionVector a, CollisionVector b, CollisionVector x, CollisionVector y, CollisionVector z, out CollisionVector separation, bool pointFastPath = false)
    {
        // Bit-identical finite positive endpoints give an exactly +0 axis. Intersect cannot
        // accept that axis, and repeating Closest at b cannot strictly improve its result.
        var point = pointFastPath && a.Finite && a.X > 0 && a.Y > 0 && a.Z > 0 &&
            BitConverter.DoubleToInt64Bits(a.X) == BitConverter.DoubleToInt64Bits(b.X) &&
            BitConverter.DoubleToInt64Bits(a.Y) == BitConverter.DoubleToInt64Bits(b.Y) &&
            BitConverter.DoubleToInt64Bits(a.Z) == BitConverter.DoubleToInt64Bits(b.Z);
        if (!point && Intersect(a, b - a, x, y, z, out _)) { separation = default; return 0; }
        separation = a - Closest(a, x, y, z);
        var best = CollisionVector.Dot(separation, separation);
        if (point)
        {
            // Rounded edge candidates can still beat Closest, even for a point axis.
            Keep(PointSegment(a, x, y), ref best, ref separation);
            Keep(PointSegment(a, y, z), ref best, ref separation);
            Keep(PointSegment(a, z, x), ref best, ref separation);
        }
        else
        {
            Keep(b - Closest(b, x, y, z), ref best, ref separation);
            Keep(Segments(a, b, x, y), ref best, ref separation);
            Keep(Segments(a, b, y, z), ref best, ref separation);
            Keep(Segments(a, b, z, x), ref best, ref separation);
        }
        return Math.Sqrt(Math.Max(0, best));
    }
    private static CollisionVector PointSegment(CollisionVector a, CollisionVector c, CollisionVector d)
    {
        var u = default(CollisionVector); var v = d - c; var w = a - c;
        var bb = CollisionVector.Dot(u, v); var cc = CollisionVector.Dot(v, v); var ee = CollisionVector.Dot(v, w);
        // Preserve the original signed-zero/NaN arithmetic, including bb * 0 and a + u * 0.
        var t = cc == 0 ? 0 : Math.Clamp((bb * 0d + ee) / cc, 0, 1);
        return a + u * 0d - (c + v * t);
    }
    private static void Keep(CollisionVector v, ref double best, ref CollisionVector result)
    { var squared = CollisionVector.Dot(v, v); if (squared < best) { best = squared; result = v; } }
    private static CollisionVector Closest(CollisionVector p, CollisionVector a, CollisionVector b, CollisionVector c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a; var d1 = CollisionVector.Dot(ab, ap); var d2 = CollisionVector.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b; var d3 = CollisionVector.Dot(ab, bp); var d4 = CollisionVector.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c; var d5 = CollisionVector.Dot(ab, cp); var d6 = CollisionVector.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
        var sum = va + vb + vc;
        if (sum <= 0) return a; // Degenerate input cannot produce an unbounded division.
        return a + ab * (vb / sum) + ac * (vc / sum);
    }
    private static CollisionVector Segments(CollisionVector a, CollisionVector b, CollisionVector c, CollisionVector d)
    {
        var u = b - a; var v = d - c; var w = a - c;
        var aa = CollisionVector.Dot(u, u); var bb = CollisionVector.Dot(u, v); var cc = CollisionVector.Dot(v, v);
        var dd = CollisionVector.Dot(u, w); var ee = CollisionVector.Dot(v, w); var denom = aa * cc - bb * bb;
        var s = aa == 0 ? 0 : Math.Clamp(denom > 1e-20 ? (bb * ee - cc * dd) / denom : -dd / aa, 0, 1);
        var t = cc == 0 ? 0 : Math.Clamp((bb * s + ee) / cc, 0, 1);
        s = aa == 0 ? 0 : Math.Clamp((bb * t - dd) / aa, 0, 1);
        return a + u * s - (c + v * t);
    }
}

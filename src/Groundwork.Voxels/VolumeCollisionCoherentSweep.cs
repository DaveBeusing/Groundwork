using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    /// <summary>
    /// The ordinary point sweep with a coherent leaf set. SweepCore is too large for the JIT to optimize well,
    /// so the common loose-body query runs here. Predicates, triangle order, thresholds, ties, logical triangle
    /// charges and terminal certificates are those of SweepCore, which stays the path for traces, walking
    /// policies, capsules, refused inputs and the exhaustive oracle.
    /// </summary>
    /// <param name="densityClear">The caller's previous sweep already probed this exact start in this generation.</param>
    /// <returns>False before any scan when SweepCore must answer the query.</returns>
    private static bool TrySweepCoherentPoint(VolumeGeneration g, in VolumeCapsule capsule, PlanetVector displacement,
        VolumeQueryLimits limits, scoped ref VolumeCollisionContactManifold manifold, ref VolumeCollisionCoherentCache cache,
        bool projected, bool densityClear, out VolumeSweepResult result)
    {
        result = default;
        const double skin = 1e-4;
        if (capsule.A != capsule.B || !limits.Valid || g.Artifacts!.CollisionTriangleCount > limits.TriangleTests) return false;
        var a = Local(g, capsule.A);
        var cell = g.Selection.Descriptor.CellSizeMeters;
        var d = new CollisionVector(displacement) / cell;
        double r = capsule.Radius / cell, speed = d.Length;
        if (!a.Finite || !d.Finite || !double.IsFinite(speed) || !double.IsFinite(r) || r <= 0 || r > 32) return false;
        var last = a + d;
        var padding = new CollisionVector(r, r, r);
        if (!Covers(g, Min(a, last) - padding, Max(a, last) + padding) || !densityClear && Solid(g, a)) return false;
        // The cache stays unchanged until the next query, so its leaves are read in place.
        if (!CoherentLeafRangesApply(g.CollisionIdentity, a, last, r, speed, in cache) &&
            !TryRefreshCoherentLeafRanges(g, a, last, r, skin, speed, limits, ref cache)) return false;
        ReadOnlySpan<LeafRangeRef> leaves = cache.Leaves[..cache.Count];
        manifold.Bind(g.CollisionIdentity, g.Info, capsule, displacement, limits);
        double fraction = 0; int tests = 0, nearestMesh = -1, nearestTriangle = -1;
        if (SweepCoherentLeaves(g, a, d, r, skin, speed, limits, projected, leaves, ref manifold,
            ref fraction, ref tests, ref nearestMesh, ref nearestTriangle, out result)) return true;
        manifold.Invalidate();
        if (!TryFinishFace(g, a, a, d, d, fraction, r, skin, nearestMesh, nearestTriangle, limits, ref tests, out result) &&
            !TryFinishSeparated(g, a, a, d, d, fraction, r, skin, limits, ref tests, out result) &&
            !TryFinishSkinContact(g, a, a, d, d, fraction, r, skin, nearestMesh, nearestTriangle, limits, ref tests, ref manifold, out result))
            result = new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, tests);
        return true;
    }

    // Returns false only when the iteration ceiling is reached.
    private static bool SweepCoherentLeaves(VolumeGeneration g, CollisionVector a, CollisionVector d, double r,
        double skin, double speed, VolumeQueryLimits limits, bool projected, scoped ReadOnlySpan<LeafRangeRef> leaves,
        scoped ref VolumeCollisionContactManifold manifold, ref double fraction, ref int tests,
        ref int finalNearestMesh, ref int finalNearestTriangle, out VolumeSweepResult result)
    {
        var artifacts = g.Artifacts!;
        var last = a + d;
        for (int iteration = 0; iteration < limits.Iterations; iteration++)
        {
            manifold.BeginIteration(fraction);
            var scan = new CoherentScan
            {
                Motion = new(a, d, last, a + d * fraction, fraction, r, skin, speed),
                Nearest = double.PositiveInfinity, Mesh = -1, Triangle = -1
            };
            // Every scan charges each original triangle once. Only a contact at the start can end one early.
            bool affordable = artifacts.CollisionTriangleCount <= limits.TriangleTests - tests;
            if (affordable && ScanCoherentLeaves(g, leaves, ref scan, ref manifold))
            {
                result = new(VolumeQueryStatus.InitialOverlap, 0, scan.Normal.Planet, g.Info,
                    tests + CoherentOrdinal(artifacts, scan.Mesh, scan.Triangle));
                return true;
            }
            if (!affordable)
            {
                result = new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, limits.TriangleTests);
                return true;
            }
            tests += (int)artifacts.CollisionTriangleCount;
            double nearest = scan.Nearest;
            if (projected && nearest <= r + skin && fraction > 0 && TryPassTangentContact(g, a, d, fraction, r, skin,
                scan.Mesh, scan.Triangle, limits, ref tests, leaves, out result))
                return true;
            if (nearest <= r + skin)
            {
                manifold.Confirm(fraction);
                result = new(VolumeQueryStatus.Contact, fraction, scan.Normal.Planet, g.Info, tests, scan.Transition);
                return true;
            }
            if (speed == 0 || double.IsPositiveInfinity(nearest))
            {
                result = new(VolumeQueryStatus.Clear, 1, default, g.Info, tests);
                return true;
            }
            var advance = (nearest - r - skin) / speed;
            // The projected bound can only lengthen this advance, so a clear end needs no second pass.
            if (projected && fraction + advance <= 1)
                advance = Math.Max(advance, ProjectedLeafAdvance(g, scan.Motion.Current, d, r + 0.5 * skin, leaves));
            if (fraction + advance > 1)
            {
                result = new(VolumeQueryStatus.Clear, 1, default, g.Info, tests);
                return true;
            }
            if (advance <= 1e-12)
            {
                manifold.Confirm(fraction);
                result = new(VolumeQueryStatus.Contact, fraction, scan.Normal.Planet, g.Info, tests, scan.Transition);
                return true;
            }
            fraction += advance;
            finalNearestMesh = scan.Mesh; finalNearestTriangle = scan.Triangle;
            if (projected && iteration + 1 == ProjectedStallIterations && iteration + 1 < limits.Iterations &&
                TryFinishStalled(g, a, a, d, d, fraction, r, skin, finalNearestMesh, finalNearestTriangle, limits,
                    ref tests, ref manifold, null, 0, leaves, out result))
                return true;
        }
        result = default;
        return false;
    }

    internal readonly record struct CoherentMotion(CollisionVector Start, CollisionVector Delta, CollisionVector Last,
        CollisionVector Current, double Fraction, double Radius, double Skin, double Speed);

    private ref struct CoherentScan
    {
        internal CoherentMotion Motion;
        internal SeparatingSkinLanes Separating;
        internal bool Transition;
        internal double Nearest;
        internal CollisionVector Normal;
        internal int Mesh, Triangle;
    }

    // One complete advancement scan. Returns true only for an initial overlap.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ScanCoherentLeaves(VolumeGeneration g, scoped ReadOnlySpan<LeafRangeRef> leaves,
        scoped ref CoherentScan scan, scoped ref VolumeCollisionContactManifold manifold)
    {
        var artifacts = g.Artifacts!;
        var current = scan.Motion.Current; var last = scan.Motion.Last;
        double r = scan.Motion.Radius, skin = scan.Motion.Skin, speed = scan.Motion.Speed;
        double frontLimit = r - skin, backLimit = -r + skin;
        var query = VolumeCollisionQueryBounds.Create(current, current);
        double terminalDistance = speed <= 1024 ? r + skin + speed * Math.Max(0, 1 - scan.Motion.Fraction) : double.PositiveInfinity;
        bool planeOriginMatches = artifacts.Plan.Minimum == g.Selection.Minimum;
        int meshIndex = -1;
        CollisionVector offset = default;
        VolumeCollisionTriangleQuery triangleQuery = default;
        VolumeCollisionRange[] hierarchy = [];
        ReadOnlySpan<VolumeTriangle> triangles = default;
        bool validated = false, sharedPlane = false, sharedPlaneRejects = false;
        double nearest = scan.Nearest, bound = Math.Min(nearest, terminalDistance);
        double threshold = VolumeCollisionTriangleQuery.Threshold(bound, frontLimit);
        foreach (ref readonly var leaf in leaves)
        {
            if (leaf.MeshIndex != meshIndex)
            {
                meshIndex = leaf.MeshIndex;
                offset = MeshOffset(g, artifacts.Meshes[meshIndex]);
                triangleQuery = new(offset, in query);
                hierarchy = artifacts.CollisionHierarchy[meshIndex];
                triangles = artifacts.Meshes[meshIndex].Triangles;
                ref readonly var root = ref hierarchy[0];
                bool complete = root.FirstTriangle == 0 && root.TriangleCount == triangles.Length && root.Escape == hierarchy.Length;
                validated = complete && root.Bounds.HasFiniteTranslatedDomain(offset);
                sharedPlane = planeOriginMatches && complete && root.Plane.Valid;
                sharedPlaneRejects = sharedPlane && root.Plane.Rejects(current, current, last, last, frontLimit, backLimit);
            }
            if (sharedPlaneRejects) continue;
            ref readonly var range = ref hierarchy[leaf.NodeIndex];
            // An infinite bound gives an infinite threshold, which no bounds exceed.
            if (!sharedPlane && planeOriginMatches && range.Plane.Axis != 0 &&
                    range.Plane.Rejects(current, current, last, last, frontLimit, backLimit) ||
                (validated ? range.Bounds.CannotImproveValidated(in triangleQuery, threshold)
                    : range.Bounds.CannotImprove(offset, in query, bound, frontLimit)))
                continue;
            uint mask = leaf.EligibilityMask & (uint.MaxValue >> (VolumeCollisionBlock.Length - leaf.TriangleCount));
            for (; mask != 0; mask &= mask - 1)
            {
                int index = leaf.FirstTriangle + BitOperations.TrailingZeroCount(mask);
                ref readonly var triangle = ref triangles[index];
                if (validated ? VolumeCollisionTriangleBounds.CannotImproveValidated(in triangle, in triangleQuery, threshold)
                        : VolumeCollisionTriangleBounds.Create(in triangle).CannotImprove(offset, in query, bound, frontLimit))
                    continue;
                if (ScanCoherentTriangle(in triangle, offset, meshIndex, index, sharedPlane, ref scan, ref manifold))
                    return true;
                if (scan.Nearest == nearest) continue;
                nearest = scan.Nearest;
                bound = Math.Min(nearest, terminalDistance);
                threshold = VolumeCollisionTriangleQuery.Threshold(bound, frontLimit);
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ScanCoherentTriangle(in VolumeTriangle triangle, CollisionVector offset, int meshIndex, int triangleIndex,
        bool sharedPlane, scoped ref CoherentScan scan, scoped ref VolumeCollisionContactManifold manifold)
    {
        var current = scan.Motion.Current;
        double r = scan.Motion.Radius, skin = scan.Motion.Skin, fraction = scan.Motion.Fraction;
        var x = Vertex(offset, triangle.A.Position); var y = Vertex(offset, triangle.B.Position); var z = Vertex(offset, triangle.C.Position);
        if (!sharedPlane)
        {
            var face = CollisionVector.Cross(y - x, z - x);
            var faceLength = face.Length;
            if (faceLength > 1e-12)
            {
                face /= faceLength;
                var from = CollisionVector.Dot(current - x, face);
                var to = CollisionVector.Dot(scan.Motion.Last - x, face);
                // Both ends of the remaining sweep must be on the same side of the plane.
                if (Math.Min(from, to) >= r - skin || Math.Max(from, to) <= -r + skin) return false;
            }
        }
        var corners = new TriangleLanes(x, y, z);
        bool bounded = corners.Bounded;
        CollisionVector separation;
        var distance = bounded && current.X > 0 && current.Y > 0 && current.Z > 0
            ? PointTriangle(current, x, y, z, in corners, out separation)
            : UnboundedPointTriangle(current, x, y, z, out separation);
        bool initialOverlap = fraction == 0 && distance < r - skin;
        if (manifold.Wants(distance, r, skin, scan.Motion.Speed, fraction))
            manifold.Consider(new(ContactNormal(distance, separation, x, y, z), meshIndex, triangleIndex, distance, triangle.IsTransition));
        bool closer = distance < scan.Nearest - 1e-10;
        bool transitionTie = !closer && Math.Abs(distance - scan.Nearest) <= 1e-10 && triangle.IsTransition;
        if (!initialOverlap)
        {
            if (!closer && !transitionTie) return false;
            // Excluded only after a proof over the whole remaining motion.
            if (bounded
                ? !SkinPrefixFails(scan.Motion.Last, in corners, separation, distance, r - skin) &&
                    TryExcludeSeparatingSkinLanes(ref scan.Separating, in scan.Motion, x, y, z, in corners, distance, separation)
                : TryExcludeSeparatingSkinTriangle(in scan.Motion, x, y, z, distance, separation)) return false;
            if (transitionTie) { scan.Transition = true; return false; }
        }
        scan.Nearest = distance; scan.Normal = ContactNormal(distance, separation, x, y, z); scan.Transition = triangle.IsTransition;
        scan.Mesh = meshIndex; scan.Triangle = triangleIndex;
        return initialOverlap;
    }

    private static CollisionVector ContactNormal(double distance, CollisionVector separation, CollisionVector x,
        CollisionVector y, CollisionVector z)
    {
        var n = distance > 1e-12 ? separation / distance : CollisionVector.Cross(y - x, z - x);
        if (n.Length > 0) n /= n.Length;
        return n;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double UnboundedPointTriangle(CollisionVector p, CollisionVector x, CollisionVector y, CollisionVector z,
        out CollisionVector separation) => SegmentTriangle(p, p, x, y, z, out separation, pointFastPath: true);

    // One-based original position of a triangle, as SweepCore charges it.
    private static int CoherentOrdinal(VolumeArtifacts artifacts, int meshIndex, int triangleIndex)
    {
        int ordinal = triangleIndex + 1;
        for (int i = 0; i < meshIndex; i++) ordinal += artifacts.Meshes[i].Triangles.Length;
        return ordinal;
    }
}

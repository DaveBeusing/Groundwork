using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

// Value metadata only: no borrowed generation, terrain backing, object or lease survives a query.
// The Fleet stages both buffers and promotes this metadata only with its existing Core adoption.
internal struct VolumeCollisionCoherentCache
{
    internal LooseBodyId Body;
    internal Guid CollisionIdentity;
    internal CollisionVector Minimum, Maximum;
    internal double Radius, SpeedCap;
    internal int Count;
    internal CoherentLeafStorage Leaves;
}

[InlineArray(16)]
internal struct CoherentLeafStorage
{
    private VolumeCollision.LeafRangeRef _element0;
}

internal static partial class VolumeCollision
{
    // Only a successful collection stores an identity, a positive radius and bounds, and those bounds lie inside the
    // coordinate domain. A match therefore also proves everything that the collection checks about its input.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool CoherentLeafRangesApply(Guid identity, CollisionVector start, CollisionVector end, double radius,
        double speed, in VolumeCollisionCoherentCache cache) =>
        cache.CollisionIdentity == identity && cache.Count is >= 0 and <= 16 &&
        BitConverter.DoubleToInt64Bits(cache.Radius) == BitConverter.DoubleToInt64Bits(radius) &&
        speed <= cache.SpeedCap && Contains(cache.Minimum, cache.Maximum, start) && Contains(cache.Minimum, cache.Maximum, end);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryRefreshCoherentLeafRanges(VolumeGeneration generation, CollisionVector start, CollisionVector end,
        double radius, double skin, double speed, VolumeQueryLimits limits, ref VolumeCollisionCoherentCache cache)
    {
        Span<LeafRangeRef> leaves = stackalloc LeafRangeRef[16];
        return TryCoherentLeafRanges(generation, start, end, radius, skin, speed, limits, ref cache, leaves, out _);
    }

    internal static bool TryCoherentLeafRanges(VolumeGeneration generation, CollisionVector start,
        CollisionVector end, double radius, double skin, double speed, VolumeQueryLimits limits,
        ref VolumeCollisionCoherentCache cache, Span<LeafRangeRef> destination, out int count
#if WP18_COLLISION_WORK_DIAGNOSTIC
        , VolumeCollisionWorkCounters? work = null
#endif
)
    {
        count = 0;
#if WP18_COLLISION_WORK_DIAGNOSTIC
        if(work is not null) work.Values.CacheAttempts++;
#endif
        var identity = generation.CollisionIdentity;
        if (identity == Guid.Empty || !CacheEndpoint(start) || !CacheEndpoint(end) ||
            !double.IsFinite(speed) || speed < 0 || speed > 1024 || destination.Length < 16)
        {
#if WP18_COLLISION_WORK_DIAGNOSTIC
            if(work is not null) work.Values.CacheFallbacks++;
#endif
            return false;
        }
        if (CoherentLeafRangesApply(identity, start, end, radius, speed, in cache))
        {
#if WP18_COLLISION_WORK_DIAGNOSTIC
            if(work is not null) work.Values.CacheFastHits++;
#endif
            count = cache.Count;
            for (int i = 0; i < count; i++) destination[i] = cache.Leaves[i];
            return true;
        }

        // Avoid collection work for tiny logical budgets. Hits still charge every original
        // ordinal, including omitted gaps, through the unchanged cached-leaf loop.
#if WP18_COLLISION_WORK_DIAGNOSTIC
        if(work is not null) work.Values.CacheRefreshAttempts++;
#endif
        long triangles = 0;
        foreach (var mesh in generation.Artifacts!.Meshes) triangles += mesh.Triangles.Length;
        if (triangles > limits.TriangleTests)
        {
#if WP18_COLLISION_WORK_DIAGNOSTIC
            if(work is not null) work.Values.CacheFallbacks++;
#endif
            return false;
        }
        var margin = new CollisionVector(.5, .5, .5);
        var low = Max(new CollisionVector(0, 0, 0), Min(start, end) - margin);
        var high = Min(new CollisionVector(256, 256, 256), Max(start, end) + margin);
        var cap = Math.Min(1024, Math.Max(.125, speed * 2));
        // Opposed stationary endpoints represent the full envelope. The existing collector
        // omits a node only beyond radius+skin+cap+1e-6 from this envelope. Every later
        // contained sphere endpoint AABB is a subset, and its remaining reach is <=cap.
        // Thus omitted nodes cannot overlap initially or beat any ordinary/terminal reach
        // predicate. The collector's bounded-coordinate 1e-6 slack dominates affine and
        // distance roundoff. Narrowphase, tie order and exhaustive certificates are untouched.
        if (!TryCollectLeafRanges(generation, low, high, default, default, radius, skin, cap,
            destination, out count))
        {
#if WP18_COLLISION_WORK_DIAGNOSTIC
            if(work is not null) work.Values.CacheFallbacks++;
#endif
            return false;
        }
        if (!TryBuildCoherentTriangleMasks(generation, low, high, radius, skin, cap, destination, count))
        {
            count = 0;
#if WP18_COLLISION_WORK_DIAGNOSTIC
            if(work is not null) work.Values.CacheFallbacks++;
#endif
            return false;
        }
        var next = new VolumeCollisionCoherentCache
        {
            Body = cache.Body, CollisionIdentity = identity, Minimum = low, Maximum = high,
            Radius = radius, SpeedCap = cap, Count = count
        };
        for (int i = 0; i < count; i++) next.Leaves[i] = destination[i];
#if WP18_COLLISION_WORK_DIAGNOSTIC
        if(work is not null) work.Values.CacheRefreshSuccesses++;
#endif
        cache = next; // Publish only a wholly successful collection into provisional metadata.
        return true;
    }

    private static bool TryBuildCoherentTriangleMasks(VolumeGeneration generation, CollisionVector low,
        CollisionVector high, double radius, double skin, double speedCap, Span<LeafRangeRef> leaves, int count)
    {
        var artifacts = generation.Artifacts!;
        var envelope = new VolumeCollisionQueryBounds(low, high);
        var threshold = radius + skin + speedCap + 1e-6;
        if (!double.IsFinite(threshold)) return false;
        double limit = VolumeCollisionTriangleQuery.Threshold(threshold, radius - skin);
        int meshIndex = -1;
        CollisionVector offset = default;
        VolumeCollisionTriangleQuery query = default;
        bool validated = false;
        for (int index = 0; index < count; index++)
        {
            var leaf = leaves[index];
            var triangles = artifacts.Meshes[leaf.MeshIndex].Triangles;
            if (leaf.TriangleCount is < 1 or > 32 || leaf.FirstTriangle < 0 ||
                leaf.FirstTriangle > triangles.Length - leaf.TriangleCount) return false;
            if (leaf.MeshIndex != meshIndex)
            {
                meshIndex = leaf.MeshIndex;
                offset = MeshOffset(generation, artifacts.Meshes[meshIndex]);
                query = new(offset, in envelope);
                var hierarchy = artifacts.CollisionHierarchy[meshIndex];
                ref readonly var root = ref hierarchy[0];
                validated = root.FirstTriangle == 0 && root.TriangleCount == triangles.Length &&
                    root.Escape == hierarchy.Length && root.Bounds.HasFiniteTranslatedDomain(offset);
            }
            uint mask = 0, bit = 1;
            foreach (ref readonly var triangle in triangles.Slice(leaf.FirstTriangle, leaf.TriangleCount))
            {
                // The exact same full-envelope lower bound and conservative slack as the
                // leaf collector. A zero bit proves only immutable geometric irrelevance
                // within this envelope/speed cap, never a contact or free-space result.
                bool irrelevant;
                if (validated) irrelevant = VolumeCollisionTriangleBounds.CannotImproveValidated(in triangle, in query, limit);
                else if (!VolumeCollisionTriangleBounds.Create(in triangle).TryCannotImprove(in query, limit, out irrelevant)) return false;
                if (!irrelevant) mask |= bit;
                bit <<= 1;
            }
            leaves[index] = new(leaf.MeshIndex,leaf.NodeIndex,leaf.FirstTriangle,leaf.TriangleCount,mask);
        }
        return true;
    }

    private static bool Contains(CollisionVector low, CollisionVector high, CollisionVector p) =>
        p.X >= low.X && p.X <= high.X && p.Y >= low.Y && p.Y <= high.Y && p.Z >= low.Z && p.Z <= high.Z;
}

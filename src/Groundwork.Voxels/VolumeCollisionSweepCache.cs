namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    internal readonly struct LeafRangeRef(int meshIndex,int nodeIndex,int firstTriangle,int triangleCount,uint eligibilityMask)
    {
        internal int MeshIndex { get; } = meshIndex;
        internal int NodeIndex { get; } = nodeIndex;
        internal int FirstTriangle { get; } = firstTriangle;
        internal int TriangleCount { get; } = triangleCount;
        internal uint EligibilityMask { get; } = eligibilityMask;
    }

    internal enum LeafRangeCollectionStatus
    {
        Success, InputDomain, MetadataArray, InvalidMeshMetadata, RootShape,
        NodeShape, BoundsDomain, VisitLimit, Capacity
    }

    // Query-local memoization of the generation-owned hierarchy, not another geometry index.
    // Call only after the unchanged first advancement iteration needs a subsequent iteration.
    // At most 1,024 existing nodes are inspected; no triangle bounds or payload are read here.
    // The caller must retain all original leaf/triangle predicates and charge omitted original
    // triangle ordinals against the same query budget. Node inspection is not a triangle test.
    internal static bool TryCollectLeafRanges(VolumeGeneration g, CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double r, double skin, double speed,
        Span<LeafRangeRef> storage, out int count) =>
        CollectLeafRanges(g,a,b,da,db,r,skin,speed,storage,out count)==LeafRangeCollectionStatus.Success;

    // The runtime wrapper and the offline diagnostic use this single collector. Failure
    // reasons replace the same false returns; they do not supply another index or authority.
    internal static LeafRangeCollectionStatus CollectLeafRanges(VolumeGeneration g,CollisionVector a,CollisionVector b,
        CollisionVector da,CollisionVector db,double r,double skin,double speed,
        Span<LeafRangeRef> storage,out int count)
    {
        count = 0;
        var artifacts = g.Artifacts;
        if (artifacts is null || !CacheEndpoint(a) || !CacheEndpoint(b) || !da.Finite || !db.Finite ||
            !double.IsFinite(r) || r <= 0 || r > 32 || !double.IsFinite(skin) || skin < 0 || skin > r ||
            !double.IsFinite(speed) || speed < 0 || speed > 1024 || speed < Math.Max(da.Length, db.Length))
            return LeafRangeCollectionStatus.InputDomain;

        var lastA = a + da;
        var lastB = b + db;
        if (!CacheEndpoint(lastA) || !CacheEndpoint(lastB)) return LeafRangeCollectionStatus.InputDomain;
        var query = new VolumeCollisionQueryBounds(Min(Min(a, b), Min(lastA, lastB)),
            Max(Max(a, b), Max(lastA, lastB)));
        // This extra slack only makes cache eligibility stricter. Contact/advance thresholds
        // remain unchanged. All calculations are double over bounded published coordinates;
        // conversion of the stored float extrema to double is exact. The additional 1e-6
        // dominates endpoint-affine and bound-distance roundoff in this restricted domain,
        // on top of CannotImprove's existing 1e-7 expansion and transition-tie allowance.
        var threshold = r + skin + speed + 1e-6;
        if (!double.IsFinite(threshold)) return LeafRangeCollectionStatus.InputDomain;
        var meshes = artifacts.Meshes;
        if (artifacts.CollisionMetadata.Length != meshes.Length ||
            artifacts.CollisionHierarchy.Length != meshes.Length || meshes.Length > VolumePhysicsRead.MaximumMeshRegions)
            return LeafRangeCollectionStatus.MetadataArray;
        for (int meshIndex = 0; meshIndex < meshes.Length; meshIndex++)
        {
            var metadata = artifacts.CollisionMetadata[meshIndex];
            if (!metadata.Valid || metadata.Region.TriangleCount != meshes[meshIndex].Triangles.Length ||
                metadata.Region.Origin != meshes[meshIndex].Origin || metadata.Region.LodMask != meshes[meshIndex].LodMask)
                return LeafRangeCollectionStatus.InvalidMeshMetadata;
        }

        int retained = 0, visits = 0;
        int capacity = Math.Min(storage.Length, 16);
        for (int meshIndex = 0; meshIndex < meshes.Length; meshIndex++)
        {
            var mesh = meshes[meshIndex];
            int triangles = mesh.Triangles.Length;
            var hierarchy = artifacts.CollisionHierarchy[meshIndex];
            long blocks = ((long)triangles + VolumeCollisionBlock.Length - 1) / VolumeCollisionBlock.Length;
            if (hierarchy is null || hierarchy.Length != Math.Max(0L, 2 * blocks - 1)) return LeafRangeCollectionStatus.RootShape;
            if (triangles == 0) continue;
            ref readonly VolumeCollisionRange root = ref hierarchy[0];
            if (root.FirstTriangle != 0 || root.TriangleCount != triangles || root.Escape != hierarchy.Length)
                return LeafRangeCollectionStatus.RootShape;
            var offset = MeshOffset(g, mesh);
            if (!CacheCoordinate(offset)) return LeafRangeCollectionStatus.BoundsDomain;
            int nextTriangle = 0;
            for (int nodeIndex = 0; nodeIndex < hierarchy.Length;)
            {
                if (++visits > 1024) return LeafRangeCollectionStatus.VisitLimit;
                ref readonly VolumeCollisionRange node = ref hierarchy[nodeIndex];
                if (node.FirstTriangle != nextTriangle || node.FirstTriangle < 0 ||
                    node.FirstTriangle % VolumeCollisionBlock.Length != 0 || node.TriangleCount <= 0 ||
                    node.TriangleCount > triangles - node.FirstTriangle || node.Escape <= nodeIndex ||
                    node.Escape > hierarchy.Length)
                    return LeafRangeCollectionStatus.NodeShape;
                if(!CacheBounds(node.Bounds,offset)) return LeafRangeCollectionStatus.BoundsDomain;
                int endTriangle = node.FirstTriangle + node.TriangleCount;
                if (endTriangle != triangles && endTriangle % VolumeCollisionBlock.Length != 0) return LeafRangeCollectionStatus.NodeShape;
                bool leaf = node.Escape == nodeIndex + 1;
                if (leaf && node.TriangleCount > VolumeCollisionBlock.Length ||
                    !leaf && node.TriangleCount <= VolumeCollisionBlock.Length)
                    return LeafRangeCollectionStatus.NodeShape;

                // Builder-owned containment means this full-sweep lower bound also bounds
                // every descendant at every later fraction. The threshold is strictly above
                // every original remaining-reach cap. Omitted descendants are not inspected.
                if (node.Bounds.CannotImprove(offset, in query, threshold, r - skin))
                {
                    nextTriangle = endTriangle;
                    nodeIndex = node.Escape;
                }
                else if (leaf)
                {
                    if (retained == capacity) return LeafRangeCollectionStatus.Capacity;
                    storage[retained++] = new(meshIndex,nodeIndex,node.FirstTriangle,node.TriangleCount,uint.MaxValue);
                    nextTriangle = endTriangle;
                    nodeIndex++;
                }
                else nodeIndex++;
            }
            if (nextTriangle != triangles) return LeafRangeCollectionStatus.NodeShape;
        }
        // Partial writes are never published: every failure leaves the observable count zero.
        count = retained;
        return LeafRangeCollectionStatus.Success;
    }

    private static bool CacheEndpoint(CollisionVector p) => p.Finite &&
        p.X >= 0 && p.X <= 256 && p.Y >= 0 && p.Y <= 256 && p.Z >= 0 && p.Z <= 256;

    private static bool CacheCoordinate(CollisionVector p) => p.Finite &&
        Math.Abs(p.X) <= 1024 && Math.Abs(p.Y) <= 1024 && Math.Abs(p.Z) <= 1024;

    private static bool CacheBounds(VolumeCollisionBlock bounds, CollisionVector offset) =>
        bounds.Minimum.Finite && bounds.Maximum.Finite &&
        bounds.Minimum.X <= bounds.Maximum.X && bounds.Minimum.Y <= bounds.Maximum.Y && bounds.Minimum.Z <= bounds.Maximum.Z &&
        CacheCoordinate(bounds.Minimum + offset) && CacheCoordinate(bounds.Maximum + offset);
}

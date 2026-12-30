namespace Groundwork.Voxels;

// A pre-order tree of contiguous original-order blocks. Escape indices skip whole ranges
// without reordering any surviving triangle or changing logical query work.
internal readonly record struct VolumeCollisionRange(VolumeCollisionBlock Bounds, int FirstTriangle, int TriangleCount, int Escape,
    VolumeCollisionPlane Plane = default)
{
    internal static VolumeCollisionRange[][] Build(VolumeCollisionBlock[][] blocks, PlanetVolumeMesh[] meshes,
        LatticeBrick planMinimum = default, VolumeArtifacts? donor = null)
    {
        var result = new VolumeCollisionRange[meshes.Length][];
        var origin = planMinimum.Vertex(0,0,0);
        for (int mesh = 0; mesh < meshes.Length; mesh++)
        {
            if (donor?.SharesCollision(mesh, meshes[mesh]) == true)
            {
                result[mesh] = donor.CollisionHierarchy[mesh];
                continue;
            }
            var source = blocks[mesh];
            var nodes = new VolumeCollisionRange[Math.Max(0, 2 * source.Length - 1)];
            var offset = new CollisionVector((double)((Int128)meshes[mesh].Origin.X-origin.X),
                (double)((Int128)meshes[mesh].Origin.Y-origin.Y),(double)((Int128)meshes[mesh].Origin.Z-origin.Z));
            int cursor = 0;
            if (source.Length != 0) Emit(0, source.Length);
            result[mesh] = nodes;

            (VolumeCollisionBlock Bounds, VolumeCollisionPlane Plane) Emit(int first, int count)
            {
                int index = cursor++;
                int start = first * VolumeCollisionBlock.Length;
                int triangles = Math.Min(count * VolumeCollisionBlock.Length, meshes[mesh].Triangles.Length - start);
                VolumeCollisionBlock bounds;
                VolumeCollisionPlane plane;
                if (count == 1)
                {
                    bounds = source[first];
                    plane = VolumeCollisionPlane.Create(meshes[mesh].Triangles.Slice(start,triangles),offset);
                }
                else
                {
                    int leftCount = count / 2;
                    var left = Emit(first, leftCount);
                    var right = Emit(first + leftCount, count - leftCount);
                    bounds = new(new(Math.Min(left.Bounds.Minimum.X, right.Bounds.Minimum.X), Math.Min(left.Bounds.Minimum.Y, right.Bounds.Minimum.Y), Math.Min(left.Bounds.Minimum.Z, right.Bounds.Minimum.Z)),
                        new(Math.Max(left.Bounds.Maximum.X, right.Bounds.Maximum.X), Math.Max(left.Bounds.Maximum.Y, right.Bounds.Maximum.Y), Math.Max(left.Bounds.Maximum.Z, right.Bounds.Maximum.Z)));
                    plane = left.Plane.SameAs(right.Plane) ? left.Plane : default;
                }
                nodes[index] = new(bounds, start, triangles, cursor, plane);
                return (bounds,plane);
            }
        }
        return result;
    }
}

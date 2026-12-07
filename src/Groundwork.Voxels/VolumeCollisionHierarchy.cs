namespace Groundwork.Voxels;

// A pre-order tree of contiguous original-order blocks. Escape indices skip whole ranges
// without reordering any surviving triangle or changing logical query work.
internal readonly record struct VolumeCollisionRange(VolumeCollisionBlock Bounds, int FirstTriangle, int TriangleCount, int Escape)
{
    internal static VolumeCollisionRange[][] Build(VolumeCollisionBlock[][] blocks, PlanetVolumeMesh[] meshes)
    {
        var result = new VolumeCollisionRange[meshes.Length][];
        for (int mesh = 0; mesh < meshes.Length; mesh++)
        {
            var source = blocks[mesh];
            var nodes = new VolumeCollisionRange[Math.Max(0, 2 * source.Length - 1)];
            int cursor = 0;
            if (source.Length != 0) Emit(0, source.Length);
            result[mesh] = nodes;

            VolumeCollisionBlock Emit(int first, int count)
            {
                int index = cursor++;
                VolumeCollisionBlock bounds;
                if (count == 1) bounds = source[first];
                else
                {
                    int leftCount = count / 2;
                    var left = Emit(first, leftCount);
                    var right = Emit(first + leftCount, count - leftCount);
                    bounds = new(new(Math.Min(left.Minimum.X, right.Minimum.X), Math.Min(left.Minimum.Y, right.Minimum.Y), Math.Min(left.Minimum.Z, right.Minimum.Z)),
                        new(Math.Max(left.Maximum.X, right.Maximum.X), Math.Max(left.Maximum.Y, right.Maximum.Y), Math.Max(left.Maximum.Z, right.Maximum.Z)));
                }
                int start = first * VolumeCollisionBlock.Length;
                nodes[index] = new(bounds, start, Math.Min(count * VolumeCollisionBlock.Length, meshes[mesh].Triangles.Length - start), cursor);
                return bounds;
            }
        }
        return result;
    }
}

namespace Groundwork.Rendering.Textures;

/// <summary>Widens the roughness of a smaller mip by the slopes that its normals no longer show.</summary>
/// <remarks>Only additions, products, quotients and square roots, which IEEE 754 rounds exactly. So every processor cooks the
/// same bytes.</remarks>
internal static class TextureLostSlopes
{
    // Normals that lean this far away from the mean of their texel would count without limit.
    private const double LeastFacing = 0.25;

    /// <summary>Writes one mip: red gets the widened roughness and green the one without the lost slopes.</summary>
    /// <param name="strength">Strength of the normal map in its material. It scales the slopes as the shader does.</param>
    /// <param name="factor">What the shader multiplies the map with.</param>
    internal static void Widen(ReadOnlySpan<byte> normals, ReadOnlySpan<byte> roughness, TextureMip full, TextureMip mip, double strength,
        double factor, Span<byte> output)
    {
        // The shader multiplies all of the result, so the part of the slopes is divided before.
        var share = factor * factor * factor * factor;
        for (var y = 0; y < mip.Height; y++)
        {
            // Coordinates are scaled by the size of the mip for exact fractional coverage, like in TextureMipFilter.
            long top = (long)y * full.Height, bottom = top + full.Height;
            for (var x = 0; x < mip.Width; x++)
            {
                long left = (long)x * full.Width, right = left + full.Width;
                var texel = mip.Offset + y * mip.RowBytes + x * 4;
                var mean = Decode(normals, texel, strength);
                double lost = 0, own = 0;
                for (var sy = top / mip.Height; sy * mip.Height < bottom; sy++)
                {
                    var vertical = Math.Min(bottom, (sy + 1) * mip.Height) - Math.Max(top, sy * mip.Height);
                    for (var sx = left / mip.Width; sx * mip.Width < right; sx++)
                    {
                        var weight = (double)(vertical * (Math.Min(right, (sx + 1) * mip.Width) - Math.Max(left, sx * mip.Width)));
                        var index = (int)(full.Offset + sy * full.RowBytes + sx * 4);
                        var normal = Decode(normals, index, strength);
                        lost += weight * Lost(mean, normal);
                        var square = roughness[index] / 255d;
                        square *= square;
                        own += weight * (square * square);
                    }
                }
                // A sample between two texels blends their normals and loses a part of their difference too: on average a sixth
                // of its square for each axis, and half of it belongs to each of the two texels. That holds for texels that do
                // not depend on each other. For long waves it is an upper bound, because the loss above holds a part of it.
                // Textures repeat at their edges.
                double blended = 0;
                for (var side = 0; side < 4; side++)
                {
                    var column = (x + (side == 0 ? 1 : side == 1 ? mip.Width - 1 : 0)) % mip.Width;
                    var row = (y + (side == 2 ? 1 : side == 3 ? mip.Height - 1 : 0)) % mip.Height;
                    var next = Decode(normals, mip.Offset + row * mip.RowBytes + column * 4, strength);
                    blended += Lost(mean, next) / 12;
                }
                // GGX alpha is the square of the roughness, and its square is the spread of the slopes along both axes together.
                var alpha = Math.Sqrt((lost / share + own) / ((double)full.Width * full.Height) + blended / share);
                output[texel] = (byte)(Math.Min(Math.Sqrt(alpha), 1) * 255 + 0.5);
                output[texel + 1] = (byte)(Math.Sqrt(Math.Sqrt(own / ((double)full.Width * full.Height))) * 255 + 0.5);
            }
        }
    }

    // The square of the slope of a normal against the plane that the mean normal stands on. Both have unit length.
    private static double Lost((double X, double Y, double Z) mean, (double X, double Y, double Z) normal)
    {
        var facing = Math.Max(mean.X * normal.X + mean.Y * normal.Y + mean.Z * normal.Z, LeastFacing);
        return Math.Max(1 / (facing * facing) - 1, 0);
    }

    // The same scaling as DecodeTerrainNormal in Cube.hlsl. A normal without direction counts as flat.
    private static (double X, double Y, double Z) Decode(ReadOnlySpan<byte> normals, int index, double strength)
    {
        var x = (2 * normals[index] - 255) * strength;
        var y = (2 * normals[index + 1] - 255) * strength;
        double z = 2 * normals[index + 2] - 255;
        var length = Math.Sqrt(x * x + y * y + z * z);
        return (x / length, y / length, z / length);
    }
}

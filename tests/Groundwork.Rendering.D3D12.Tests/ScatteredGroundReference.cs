using System.Numerics;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>CPU reference of ScatterGround in TerrainGround.hlsli for the largest mip.</summary>
internal static class ScatteredGroundReference
{
    private const int Pieces = 2;
    private const double Seam = .25, Relief = .25;

    /// <summary>Slope along both texture axes, lightness and height. The place counts repeats.</summary>
    internal static Vector4 Scattered(CookedTexture texture, uint kind, uint axis, double u, double v, int repeats)
    {
        long count = Pieces * repeats;
        var y = Pieces * v;
        var x = Pieces * u - .5 * y;
        double left = Math.Floor(x), low = Math.Floor(y);
        double a = x - left, b = y - low;
        var upper = a + b < 1 ? 0 : 1;
        var corners = new (double X, double Y, double Weight)[]
        {
            (left + upper, low + upper, upper > 0 ? a + b - 1 : 1 - a - b),
            (left + 1, low, upper > 0 ? 1 - b : a), (left, low + 1, upper > 0 ? 1 - a : b),
        };
        var least = corners[0].Weight <= corners[1].Weight && corners[0].Weight <= corners[2].Weight ? 0 : corners[1].Weight <= corners[2].Weight ? 1 : 2;
        var first = corners[least == 0 ? 1 : 0];
        var second = corners[least == 2 ? 1 : 2];
        double near = first.Weight - corners[least].Weight, other = second.Weight - corners[least].Weight;
        var lead = (near - other) / Math.Max(near + other, 1e-6);
        Vector4 one = Piece(first.X, first.Y), two = Piece(second.X, second.Y);
        var share = (float)(.5 + .5 * Math.Clamp((lead + (one.W - two.W) * Relief) / Seam, -1, 1));
        var mix = Vector4.Lerp(two, one, share);
        return new(new Vector3(mix.X, mix.Y, mix.Z) / MathF.Sqrt(share * share + (1 - share) * (1 - share)), mix.W);

        Vector4 Piece(double cornerX, double cornerY)
        {
            // Two rows shift by one corner, and the pattern repeats with the texture.
            var turns = Math.Floor(cornerY / count);
            var ownX = (long)(cornerX + turns * count / 2);
            var ownY = (long)(cornerY - turns * count);
            ownX -= count * (long)Math.Floor(ownX / (double)count);
            var chance = Hash((uint)ownX, (uint)ownY, kind + GroundTextureSet.Count * axis);
            var (sin, cos) = Math.SinCos(Math.PI * chance.Z);
            double du = u - (cornerX + .5 * cornerY) / Pieces, dv = v - cornerY / Pieces;
            var value = Plain(texture, cos * du - sin * dv + chance.X, sin * du + cos * dv + chance.Y);
            return new((float)(value.X * cos + value.Y * sin), (float)(value.Y * cos - value.X * sin), value.Z, value.W);
        }
    }

    /// <summary>The texture without pieces.</summary>
    internal static Vector4 Plain(CookedTexture texture, double u, double v)
    {
        var size = texture.Width;
        double x = u * size - .5, y = v * size - .5;
        var left = (long)Math.Floor(x);
        var low = (long)Math.Floor(y);
        float a = (float)(x - left), b = (float)(y - low);
        var bytes = texture.Payload;
        var value = Vector4.Lerp(Vector4.Lerp(Texel(bytes, left, low), Texel(bytes, left + 1, low), a),
            Vector4.Lerp(Texel(bytes, left, low + 1), Texel(bytes, left + 1, low + 1), a), b);
        var mean = bytes.Slice(texture.Mips[^1].Offset, 3);
        return new((value.X - mean[0]) / 127, (value.Y - mean[1]) / 127, (value.Z - mean[2]) / 127, value.W / 255);

        Vector4 Texel(ReadOnlySpan<byte> bytes, long column, long row)
        {
            var at = texture.Mips[0].Offset + 4 * (int)((row & (size - 1)) * size + (column & (size - 1)));
            return new(bytes[at], bytes[at + 1], bytes[at + 2], bytes[at + 3]);
        }
    }

    // TerrainGrainHash of TerrainGrain.hlsli.
    private static Vector3 Hash(uint x, uint y, uint z)
    {
        unchecked
        {
            var key = x * 0x8da6b343u + y * 0xd8163841u + z * 0xcb1ab31fu;
            key = (key ^ (key >> 15)) * 0x2c1b3c6du;
            return new((key >> 22 & 1023) / 511.5f - 1, (key >> 12 & 1023) / 511.5f - 1, (key >> 2 & 1023) / 511.5f - 1);
        }
    }
}

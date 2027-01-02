using System.Numerics;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>CPU reference of ScatterGround in TerrainGround.hlsli for the largest mip.</summary>
internal static class ScatteredGroundReference
{
    private const int Pieces = 2;
    private const double Seam = .15, Relief = .2;

    /// <summary>Slope along both texture axes, lightness and height. The place counts repeats.</summary>
    internal static Vector4 Scattered(CookedTexture texture, uint kind, uint axis, double u, double v, int repeats)
    {
        var (first, second, lead) = Find(u, v);
        Vector4 one = Piece(texture, kind, axis, first, u, v, repeats), two = Piece(texture, kind, axis, second, u, v, repeats);
        var share = (float)(.5 + .5 * Math.Clamp((lead + (one.W - two.W) * Relief) / Seam, -1, 1));
        var mix = Vector4.Lerp(two, one, share);
        return new(new Vector3(mix.X, mix.Y, mix.Z) / MathF.Sqrt(share * share + (1 - share) * (1 - share)), mix.W);
    }

    /// <summary>The height near a place in the strongest piece there, and the share of depth that the line to the next one leaves.</summary>
    internal static (Func<double, double, float> Height, float Share) Strongest(CookedTexture texture, uint kind, uint axis, double u, double v, int repeats)
    {
        var (first, _, lead) = Find(u, v);
        return ((x, y) => Piece(texture, kind, axis, first, x, y, repeats).W, (float)Math.Clamp(lead / (Seam + Relief), 0, 1));
    }

    // The corners of the two strongest pieces and the lead of the first one.
    private static ((double X, double Y) First, (double X, double Y) Second, double Lead) Find(double u, double v)
    {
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
        Array.Sort(corners, (one, other) => other.Weight.CompareTo(one.Weight));
        double near = corners[0].Weight - corners[2].Weight, next = corners[1].Weight - corners[2].Weight;
        return ((corners[0].X, corners[0].Y), (corners[1].X, corners[1].Y), (near - next) / Math.Max(near + next, 1e-6));
    }

    private static Vector4 Piece(CookedTexture texture, uint kind, uint axis, (double X, double Y) corner, double u, double v, int repeats)
    {
        // Two rows shift by one corner, and the pattern repeats with the texture.
        long count = Pieces * repeats;
        var turns = Math.Floor(corner.Y / count);
        var ownX = (long)(corner.X + turns * count / 2);
        var ownY = (long)(corner.Y - turns * count);
        ownX -= count * (long)Math.Floor(ownX / (double)count);
        var chance = Hash((uint)ownX, (uint)ownY, kind + GroundTextureSet.Count * axis);
        var (sin, cos) = Math.SinCos(Math.PI * chance.Z);
        double du = u - (corner.X + .5 * corner.Y) / Pieces, dv = v - corner.Y / Pieces;
        var value = Plain(texture, cos * du - sin * dv + chance.X, sin * du + cos * dv + chance.Y);
        return new((float)(value.X * cos + value.Y * sin), (float)(value.Y * cos - value.X * sin), value.Z, value.W);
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

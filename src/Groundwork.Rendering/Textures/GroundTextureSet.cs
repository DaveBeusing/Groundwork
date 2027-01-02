using System.Numerics;

namespace Groundwork.Rendering.Textures;

/// <summary>One kind of ground. The color comes from the terrain, the texture only changes it.</summary>
/// <param name="Texture">Linear RGBA8 data with all mips. Red and green hold the slope along the two texture axes, blue the
/// lightness. In these three 128 is zero, and their mean must be zero. Alpha holds the height from 0 to 255, see <see cref="ReadHeight"/>.</param>
/// <param name="Tone">Relative change of red, green and blue at the full lightness. Different values shift the hue.</param>
/// <param name="Slope">Rise per metre at the full red or green.</param>
/// <param name="Structure">Strength from 0 to 1 of the coarse noise that hides the repeats.</param>
/// <param name="Repeats">Repeats of the texture in <see cref="GroundTextureSet.PeriodMeters"/>.</param>
/// <param name="Larger">Distant ground shows a copy that is this many times larger, so that rock does not turn flat. It divides
/// the repeats. 1 shows none.</param>
/// <param name="Scattered">Shows the texture in pieces, each with its own shift and turn, so that no repeat is left. It needs up to
/// twice the samples and suits ground without a direction.</param>
/// <param name="ReliefMeters">Gives ground near the eye real depth. The height of the surface above its middle at an alpha of about 218,
/// at most <see cref="MaximumReliefMeters"/>. 0 keeps the ground flat.</param>
public readonly record struct GroundTexture(CookedTexture Texture, Vector3 Tone, float Slope, float Structure, int Repeats, int Larger = 1,
    bool Scattered = false, float ReliefMeters = 0)
{
    /// <summary>The relief then stays within three centimetres of the surface on which everything stands.</summary>
    public const float MaximumReliefMeters = .015f;
    internal const float ReliefLimit = 2;

    /// <summary>Height above the middle of the surface, in units of <see cref="ReliefMeters"/>. Alpha holds rare high and deep places
    /// compressed: with a = (alpha - 128) / 127 the height is a / sqrt(1 - a * a), at most 2 and at least -2.</summary>
    /// <param name="alpha">From 0 to 255, also between two steps.</param>
    public static float ReadHeight(float alpha)
    {
        var end = ReliefLimit / MathF.Sqrt(1 + ReliefLimit * ReliefLimit);
        var part = Math.Clamp((alpha - 128) / 127, -end, end);
        return part / MathF.Sqrt(1 - part * part);
    }

    /// <summary>Alpha is an outline for leaves instead of a height. Props that name this texture with their leaves cut away what
    /// lies below 128. The mean must be at least 128, so that distant leaves stay whole. Only a texture after the kinds of ground can.</summary>
    public bool Cutout { get; init; }
}

/// <summary>An immutable set of ground textures. Terrain vertices choose from it with <see cref="Blend"/>.</summary>
public sealed class GroundTextureSet
{
    public const int Count = 6;
    /// <summary>Textures of a set with those that only props show, such as bark. They follow the kinds of ground.</summary>
    public const int MaximumTextures = 8;
    /// <summary>All textures repeat after this distance along the axes of the planet.</summary>
    public const int PeriodMeters = 256;
    public const int MaximumSize = 1024;
    /// <summary>The top byte of a vertex color that shows no texture.</summary>
    public const byte Plain = 255;
    /// <summary>Steps of the share of the second kind.</summary>
    public const int Steps = 16;

    private readonly GroundTexture[] _textures;

    /// <exception cref="ArgumentException">The textures differ in size, lack mips, or change the mean of the ground.</exception>
    public GroundTextureSet(ReadOnlySpan<GroundTexture> textures)
    {
        if (textures.Length is < Count or > MaximumTextures)
            throw new ArgumentException($"A ground set needs {Count} to {MaximumTextures} textures.", nameof(textures));
        for (var index = 0; index < textures.Length; index++)
        {
            ref readonly var ground = ref textures[index];
            ArgumentNullException.ThrowIfNull(ground.Texture, nameof(textures));
            var texture = ground.Texture;
            if (texture is not { Format: TextureFormat.Rgba8, ColorSpace: TextureColorSpace.Linear, Semantic: TextureSemantic.Data } ||
                texture.Width != texture.Height || texture.Width != textures[0].Texture.Width || texture.Width > MaximumSize ||
                !BitOperations.IsPow2(texture.Width) || texture.Mips.Length != BitOperations.Log2((uint)texture.Width) + 1)
                throw new ArgumentException("Ground textures are linear RGBA8 data of one square size with all mips.", nameof(textures));
            var mean = texture.Payload.Slice(texture.Mips[^1].Offset, 3);
            // Distant ground shows the smallest mip. It must look like ground without a texture.
            if (mean.ContainsAnyExceptInRange((byte)126, (byte)130))
                throw new ArgumentException("Slope and lightness of a ground texture need a mean of zero.", nameof(textures));
            if (!InRange(ground.Tone.X, -1, 1) || !InRange(ground.Tone.Y, -1, 1) || !InRange(ground.Tone.Z, -1, 1) ||
                !InRange(ground.Slope, 0, 4) || !InRange(ground.Structure, 0, 1) || ground.Repeats is < 1 or > 1024 ||
                !InRange(ground.ReliefMeters, 0, GroundTexture.MaximumReliefMeters) || ground.Larger < 1 || ground.Repeats % ground.Larger != 0)
                throw new ArgumentException("A ground texture has values out of range.", nameof(textures));
            if (ground.Cutout && (index < Count || texture.Payload[texture.Mips[^1].Offset + 3] < 128))
                throw new ArgumentException("An outline for leaves follows the kinds of ground and has a mean of at least 128.", nameof(textures));
        }
        _textures = textures.ToArray();

        static bool InRange(float value, float least, float most) => value >= least && value <= most;
    }

    public ReadOnlySpan<GroundTexture> Textures => _textures;

    /// <summary>The top byte of a vertex color for ground between two kinds.</summary>
    /// <param name="share">Part of the second kind, from 0 to 1.</param>
    public static byte Blend(int first, int second, float share)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)first, (uint)Count, nameof(first));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)second, (uint)Count, nameof(second));
        var steps = float.IsNaN(share) ? 0 : (int)(Math.Clamp(share, 0, 1) * Steps + .5f);
        if (first == second)
            (second, steps) = (first == 0 ? 1 : 0, 0);
        if (first > second)
            (first, second, steps) = (second, first, Steps - steps);
        // The pairs 01, 02, .. 05, 12, .. 45, as the terrain shader counts them.
        var pair = first * (2 * Count - first - 1) / 2 + second - first - 1;
        return (byte)(pair * (Steps + 1) + steps);
    }

    /// <summary>The kinds and the share that a top byte stands for, or null for <see cref="Plain"/>.</summary>
    public static (int First, int Second, float Share)? Read(byte blend)
    {
        var pair = blend / (Steps + 1);
        for (var first = 0; first < Count - 1; first++)
        {
            var row = Count - 1 - first;
            if (pair < row)
                return (first, first + 1 + pair, blend % (Steps + 1) / (float)Steps);
            pair -= row;
        }
        return null;
    }
}

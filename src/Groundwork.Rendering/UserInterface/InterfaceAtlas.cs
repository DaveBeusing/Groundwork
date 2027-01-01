namespace Groundwork.Rendering.UserInterface;

/// <summary>A part of an <see cref="InterfaceAtlas"/> in whole texels.</summary>
public readonly record struct InterfaceRegion(int Left, int Top, int Width, int Height);

/// <summary>
/// Immutable image with the glyphs and icons of an interface, four bytes per texel without color space. Red, green and blue
/// hold a multi-channel distance field for <see cref="InterfaceQuad.Glyph"/>. Alpha holds a coverage for
/// <see cref="InterfaceQuad.Mask"/>. A renderer uploads an atlas once, so the host keeps one instance and reuses it.
/// </summary>
public sealed class InterfaceAtlas
{
    /// <summary>Largest width and height in texels. A full atlas takes 16 MiB.</summary>
    public const int MaximumExtent = 2048;
    public const int BytesPerTexel = 4;
    public const float MaximumDistanceRange = 64;
    internal static readonly InterfaceAtlas Empty = new(1, 1, new byte[BytesPerTexel]);
    private readonly byte[] _texels;

    /// <param name="width">Width in texels.</param>
    /// <param name="height">Height in texels.</param>
    /// <param name="texels">Rows from top to bottom without padding. The atlas keeps a copy.</param>
    /// <param name="distanceRange">Distance in texels between the field values zero and one. The outline of a glyph is at
    /// one half. Zero declares an atlas without distance fields.</param>
    public InterfaceAtlas(int width, int height, ReadOnlySpan<byte> texels, float distanceRange = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaximumExtent);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaximumExtent);
        ArgumentOutOfRangeException.ThrowIfNotEqual(texels.Length, width * height * BytesPerTexel, nameof(texels));
        if (distanceRange is not (>= 0 and <= MaximumDistanceRange))
            throw new ArgumentOutOfRangeException(nameof(distanceRange));
        (Width, Height, DistanceRange) = (width, height, distanceRange);
        _texels = texels.ToArray();
    }

    public int Width { get; }
    public int Height { get; }
    public float DistanceRange { get; }
    public ReadOnlySpan<byte> Texels => _texels;

    internal bool Contains(InterfaceRegion region) => region.Left >= 0 && region.Top >= 0 &&
        region.Width > 0 && region.Height > 0 && region.Width <= Width - region.Left && region.Height <= Height - region.Top;
}

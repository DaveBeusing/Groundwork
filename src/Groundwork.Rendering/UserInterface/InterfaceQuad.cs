using System.Numerics;

namespace Groundwork.Rendering.UserInterface;

/// <summary>Edges in window pixels. The origin is the upper left corner of the window and Y grows downwards.</summary>
public readonly record struct InterfaceRectangle(float Left, float Top, float Right, float Bottom)
{
    public float Width => Right - Left;
    public float Height => Bottom - Top;

    /// <summary>The common part of both rectangles. Without one, the result covers no pixel.</summary>
    public InterfaceRectangle Intersect(InterfaceRectangle other) =>
        new(MathF.Max(Left, other.Left), MathF.Max(Top, other.Top), MathF.Min(Right, other.Right), MathF.Min(Bottom, other.Bottom));

    internal bool IsValid => IsCoordinate(Left) && IsCoordinate(Top) && IsCoordinate(Right) && IsCoordinate(Bottom);

    private static bool IsCoordinate(float value) => MathF.Abs(value) <= InterfaceList.MaximumCoordinate;
}

public enum InterfaceQuadKind : byte
{
    /// <summary>A filled rectangle or, with a border, its outline.</summary>
    Rectangle,
    /// <summary>A shape from the distance field of the atlas. It stays sharp at every size.</summary>
    Glyph,
    /// <summary>A shape from the coverage in the alpha channel of the atlas. It is sharp at the size it was made for.</summary>
    Mask
}

/// <summary>
/// One element of an <see cref="InterfaceList"/>. Colors are display values with premultiplied alpha, as in an sRGB image
/// file. Exposure and tone curve of the scene do not apply to them. Red, green and blue above alpha add light.
/// </summary>
public readonly record struct InterfaceQuad
{
    public InterfaceQuadKind Kind { get; private init; }
    public InterfaceRectangle Bounds { get; init; }
    public Vector4 Color { get; init; }

    /// <summary>Turns the color into a gradient from <see cref="Color"/> at the left or upper edge to this color.</summary>
    public Vector4? EndColor { get; init; }

    /// <summary>Lets the gradient run from top to bottom instead of left to right.</summary>
    public bool Vertical { get; init; }

    /// <summary>Radius of all four corners of a rectangle. More than half of the shorter side counts as that half.</summary>
    public float CornerRadius { get; init; }

    /// <summary>Width of the outline inside the bounds. Zero fills the rectangle.</summary>
    public float Border { get; init; }

    /// <summary>Hides every pixel whose center is outside.</summary>
    public InterfaceRectangle? Clip { get; init; }

    /// <summary>The part of the atlas that a glyph or mask stretches over its bounds.</summary>
    public InterfaceRegion Source { get; private init; }

    public static InterfaceQuad Rectangle(InterfaceRectangle bounds, Vector4 color) =>
        new() { Kind = InterfaceQuadKind.Rectangle, Bounds = bounds, Color = color };

    public static InterfaceQuad Glyph(InterfaceRectangle bounds, InterfaceRegion source, Vector4 color) =>
        new() { Kind = InterfaceQuadKind.Glyph, Bounds = bounds, Source = source, Color = color };

    public static InterfaceQuad Mask(InterfaceRectangle bounds, InterfaceRegion source, Vector4 color) =>
        new() { Kind = InterfaceQuadKind.Mask, Bounds = bounds, Source = source, Color = color };

    /// <summary>Premultiplies a display color.</summary>
    public static Vector4 Premultiply(Vector3 color, float opacity) => new(color * opacity, opacity);

    internal bool IsValid(InterfaceAtlas? atlas) => Kind <= InterfaceQuadKind.Mask && Bounds.IsValid && Bounds.Width >= 0 && Bounds.Height >= 0 &&
        RenderFrame.IsColor(Color) && (EndColor is not { } end || RenderFrame.IsColor(end)) && (Clip is not { } clip || clip.IsValid) &&
        CornerRadius is >= 0 and <= InterfaceList.MaximumCoordinate && Border is >= 0 and <= InterfaceList.MaximumCoordinate &&
        (Kind == InterfaceQuadKind.Rectangle || CornerRadius == 0 && Border == 0 && atlas is not null && atlas.Contains(Source) &&
            (Kind == InterfaceQuadKind.Mask || atlas.DistanceRange > 0));
}

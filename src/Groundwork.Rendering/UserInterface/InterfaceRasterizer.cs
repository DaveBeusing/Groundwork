using System.Numerics;

namespace Groundwork.Rendering.UserInterface;

/// <summary>Draws an <see cref="InterfaceList"/> into an image in memory. This is the reference for Interface.hlsl and lets a
/// host check its layouts without a GPU. It is not meant for a running game.</summary>
public static class InterfaceRasterizer
{
    /// <param name="list">The quads from back to front.</param>
    /// <param name="pixels">Four bytes per pixel, rows from top to bottom without padding. Alpha stays as it is.</param>
    /// <param name="width">Width of the image in pixels.</param>
    /// <param name="height">Height of the image in pixels.</param>
    public static void Draw(InterfaceList list, Span<byte> pixels, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfNotEqual(pixels.Length, checked(width * height * 4), nameof(pixels));
        foreach (ref readonly var instance in list.Instances)
        {
            var right = Math.Min(instance.Right, width);
            var bottom = Math.Min(instance.Bottom, height);
            for (int y = instance.Top; y < bottom; y++)
            for (int x = instance.Left; x < right; x++)
            {
                var source = Shade(instance, list.Atlas, new(x + 0.5f, y + 0.5f));
                var target = pixels.Slice((y * width + x) * 4, 3);
                for (var channel = 0; channel < 3; channel++)
                    target[channel] = (byte)(Math.Clamp(source[channel] + target[channel] / 255f * (1 - source.W), 0, 1) * 255 + 0.5f);
            }
        }
    }

    private static Vector4 Shade(in InterfaceInstance quad, InterfaceAtlas? atlas, Vector2 position)
    {
        var bounds = quad.Bounds;
        var place = new Vector2((position.X - bounds.Left) / bounds.Width, (position.Y - bounds.Top) / bounds.Height);
        var color = InterfaceInstance.Unpack(quad.Color);
        if ((quad.Flags & InterfaceInstance.Gradient) != 0)
            color = Vector4.Lerp(color, InterfaceInstance.Unpack(quad.EndColor),
                Math.Clamp((quad.Flags & InterfaceInstance.Vertical) != 0 ? place.Y : place.X, 0, 1));
        return color * Coverage(quad, atlas, position, place);
    }

    private static float Coverage(in InterfaceInstance quad, InterfaceAtlas? atlas, Vector2 position, Vector2 place)
    {
        var bounds = quad.Bounds;
        var kind = (InterfaceQuadKind)(quad.Flags & InterfaceInstance.KindMask);
        if (kind == InterfaceQuadKind.Rectangle)
        {
            var outer = Rounded(bounds, quad.CornerRadius, position);
            var inner = new InterfaceRectangle(bounds.Left + quad.Border, bounds.Top + quad.Border, bounds.Right - quad.Border, bounds.Bottom - quad.Border);
            return quad.Border > 0 && inner.Width > 0 && inner.Height > 0
                ? MathF.Max(0, outer - Rounded(inner, MathF.Max(0, quad.CornerRadius - quad.Border), position)) : outer;
        }

        var texel = Sample(quad, atlas!, place);
        var shape = kind == InterfaceQuadKind.Mask ? texel.W : Math.Clamp((Median(texel) - 0.5f) * quad.DistanceRange + 0.5f, 0, 1);
        return shape * Area(bounds, position);
    }

    // The part of the pixel inside the rectangle. Edges between two pixels are exact.
    private static float Area(InterfaceRectangle bounds, Vector2 position) =>
        Span(position.X, bounds.Left, bounds.Right) * Span(position.Y, bounds.Top, bounds.Bottom);

    private static float Span(float center, float low, float high) =>
        Math.Clamp(MathF.Min(center + 0.5f, high) - MathF.Max(center - 0.5f, low), 0, 1);

    private static float Rounded(InterfaceRectangle bounds, float radius, Vector2 position)
    {
        // Distance of the pixel beyond the center of the nearest corner circle.
        var x = MathF.Max(bounds.Left + radius - position.X, position.X - (bounds.Right - radius));
        var y = MathF.Max(bounds.Top + radius - position.Y, position.Y - (bounds.Bottom - radius));
        return radius > 0 && x > 0 && y > 0
            ? Math.Clamp(radius + 0.5f - MathF.Sqrt(x * x + y * y), 0, 1) : Area(bounds, position);
    }

    private static float Median(Vector4 value) =>
        MathF.Max(MathF.Min(value.X, value.Y), MathF.Min(MathF.Max(value.X, value.Y), value.Z));

    // Bilinear. The region bounds the filter, so neighbours in the atlas never show.
    private static Vector4 Sample(in InterfaceInstance quad, InterfaceAtlas atlas, Vector2 place)
    {
        var x = Math.Clamp(quad.SourceLeft + place.X * (quad.SourceRight - quad.SourceLeft), quad.SourceLeft + 0.5f, quad.SourceRight - 0.5f) - 0.5f;
        var y = Math.Clamp(quad.SourceTop + place.Y * (quad.SourceBottom - quad.SourceTop), quad.SourceTop + 0.5f, quad.SourceBottom - 0.5f) - 0.5f;
        int left = (int)x, top = (int)y;
        int right = Math.Min(left + 1, quad.SourceRight - 1), bottom = Math.Min(top + 1, quad.SourceBottom - 1);
        return Vector4.Lerp(Vector4.Lerp(Texel(left, top), Texel(right, top), x - left),
            Vector4.Lerp(Texel(left, bottom), Texel(right, bottom), x - left), y - top);

        Vector4 Texel(int column, int row)
        {
            var texel = atlas.Texels.Slice((row * atlas.Width + column) * InterfaceAtlas.BytesPerTexel, InterfaceAtlas.BytesPerTexel);
            return new Vector4(texel[0], texel[1], texel[2], texel[3]) / 255;
        }
    }
}

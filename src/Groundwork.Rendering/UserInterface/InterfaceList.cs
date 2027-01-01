using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.UserInterface;

/// <summary>
/// Everything an interface draws over one frame, from back to front. The list is immutable. A host that keeps an unchanged
/// list pays for it only once.
/// </summary>
public sealed class InterfaceList
{
    public const int MaximumQuads = 4096;
    /// <summary>Largest distance of an edge from the origin in pixels.</summary>
    public const float MaximumCoordinate = 65536;
    private readonly InterfaceInstance[] _instances;

    private InterfaceList(InterfaceInstance[] instances, InterfaceAtlas? atlas) => (_instances, Atlas) = (instances, atlas);

    /// <summary>The atlas of all glyphs and masks in this list.</summary>
    public InterfaceAtlas? Atlas { get; }

    /// <summary>Quads that can reach a pixel. Empty and completely clipped ones are left out.</summary>
    public int Count => _instances.Length;

    internal ReadOnlySpan<InterfaceInstance> Instances => _instances;

    /// <summary>Checks and packs the quads.</summary>
    /// <returns>False without a list when there are more than <see cref="MaximumQuads"/> or one of them is invalid: a value
    /// that is not finite or too large, a color outside zero and one, or a region outside the atlas.</returns>
    public static bool TryCreate(ReadOnlySpan<InterfaceQuad> quads, InterfaceAtlas? atlas, [NotNullWhen(true)] out InterfaceList? list)
    {
        list = null;
        if (quads.Length > MaximumQuads)
            return false;
        var visible = 0;
        foreach (ref readonly var quad in quads)
        {
            if (!quad.IsValid(atlas))
                return false;
            if (InterfaceInstance.Covers(quad))
                visible++;
        }

        var instances = new InterfaceInstance[visible];
        visible = 0;
        foreach (ref readonly var quad in quads)
            if (InterfaceInstance.Covers(quad))
                instances[visible++] = new(quad, atlas);
        list = new(instances, atlas);
        return true;
    }
}

/// <summary>One quad as Interface.hlsl reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct InterfaceInstance
{
    internal const int Bytes = 56;
    internal const uint KindMask = 3, Gradient = 4, Vertical = 8;
    internal readonly InterfaceRectangle Bounds;
    // The pixels to draw, already clipped. Whole numbers, so the rasterizer covers exactly these.
    internal readonly ushort Left, Top, Right, Bottom;
    internal readonly ushort SourceLeft, SourceTop, SourceRight, SourceBottom;
    internal readonly uint Color, EndColor;
    internal readonly float CornerRadius, Border;
    internal readonly uint Flags;
    // Window pixels between the field values zero and one.
    internal readonly float DistanceRange;

    internal InterfaceInstance(in InterfaceQuad quad, InterfaceAtlas? atlas)
    {
        Bounds = quad.Bounds;
        (Left, Top, Right, Bottom) = Pixels(quad);
        Color = Pack(quad.Color);
        EndColor = Pack(quad.EndColor ?? quad.Color);
        CornerRadius = MathF.Min(quad.CornerRadius, MathF.Min(Bounds.Width, Bounds.Height) / 2);
        Border = quad.Border;
        Flags = (uint)quad.Kind | (quad.EndColor.HasValue ? Gradient : 0) | (quad.Vertical ? Vertical : 0);
        if (quad.Kind == InterfaceQuadKind.Rectangle)
            return;
        var source = quad.Source;
        (SourceLeft, SourceTop) = ((ushort)source.Left, (ushort)source.Top);
        (SourceRight, SourceBottom) = ((ushort)(source.Left + source.Width), (ushort)(source.Top + source.Height));
        // A field that is narrower than one pixel would only blur.
        DistanceRange = MathF.Max(1, atlas!.DistanceRange * MathF.Min(Bounds.Width / source.Width, Bounds.Height / source.Height));
    }

    internal static bool Covers(in InterfaceQuad quad)
    {
        var (left, top, right, bottom) = Pixels(quad);
        return left < right && top < bottom && quad.Bounds.Width > 0 && quad.Bounds.Height > 0;
    }

    private static (ushort Left, ushort Top, ushort Right, ushort Bottom) Pixels(in InterfaceQuad quad)
    {
        float left = MathF.Floor(quad.Bounds.Left), top = MathF.Floor(quad.Bounds.Top);
        float right = MathF.Ceiling(quad.Bounds.Right), bottom = MathF.Ceiling(quad.Bounds.Bottom);
        if (quad.Clip is { } clip)
        {
            // The first pixel whose center is not before the edge.
            (left, top) = (MathF.Max(left, MathF.Ceiling(clip.Left - 0.5f)), MathF.Max(top, MathF.Ceiling(clip.Top - 0.5f)));
            (right, bottom) = (MathF.Min(right, MathF.Ceiling(clip.Right - 0.5f)), MathF.Min(bottom, MathF.Ceiling(clip.Bottom - 0.5f)));
        }
        return (Window(left), Window(top), Window(right), Window(bottom));

        static ushort Window(float value) => (ushort)Math.Clamp(value, 0, RenderPlanLimits.TextureDimension);
    }

    private static uint Pack(Vector4 color) => Channel(color.X) | Channel(color.Y) << 8 | Channel(color.Z) << 16 | Channel(color.W) << 24;

    private static uint Channel(float value) => (uint)(value * 255 + 0.5f);

    internal static Vector4 Unpack(uint color) =>
        new Vector4(color & 255, color >> 8 & 255, color >> 16 & 255, color >> 24) / 255;
}

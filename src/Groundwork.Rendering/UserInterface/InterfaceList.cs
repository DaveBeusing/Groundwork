using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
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

    private InterfaceList(InterfaceInstance[] instances, int count, InterfaceAtlas? atlas) =>
        (_instances, Count, Atlas) = (instances, count, atlas);

    /// <summary>The atlas of all glyphs and masks in this list.</summary>
    public InterfaceAtlas? Atlas { get; }

    /// <summary>Quads that can reach a pixel. Empty and completely clipped ones are left out.</summary>
    public int Count { get; }

    internal ReadOnlySpan<InterfaceInstance> Instances => _instances.AsSpan(0, Count);

    /// <summary>Checks and packs the quads.</summary>
    /// <returns>False without a list when there are more than <see cref="MaximumQuads"/> or one of them is invalid: a value
    /// that is not finite or too large, a color outside zero and one, or a region outside the atlas.</returns>
    public static bool TryCreate(ReadOnlySpan<InterfaceQuad> quads, InterfaceAtlas? atlas, [NotNullWhen(true)] out InterfaceList? list)
    {
        list = null;
        if (quads.Length > MaximumQuads)
            return false;
        // Almost every quad is visible, so there is no first pass to count them.
        var instances = GC.AllocateUninitializedArray<InterfaceInstance>(quads.Length);
        var visible = 0;
        foreach (ref readonly var quad in quads)
        {
            if (!quad.IsValid(atlas))
                return false;
            if (InterfaceInstance.TryPack(quad, atlas, out instances[visible]))
                visible++;
        }
        list = new(instances, visible, atlas);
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

    private InterfaceInstance(in InterfaceQuad quad, in InterfaceRectangle bounds, Vector128<int> pixels, InterfaceAtlas? atlas)
    {
        Bounds = bounds;
        (Left, Top, Right, Bottom) = ((ushort)pixels[0], (ushort)pixels[1], (ushort)pixels[2], (ushort)pixels[3]);
        Color = Pack(quad.Color);
        EndColor = Color;
        Border = quad.Border;
        Flags = (uint)quad.Kind;
        if (quad.EndColor is { } end)
            (EndColor, Flags) = (Pack(end), Flags | Gradient);
        if (quad.Vertical)
            Flags |= Vertical;
        if (quad.Kind == InterfaceQuadKind.Rectangle)
        {
            CornerRadius = MathF.Min(quad.CornerRadius, MathF.Min(bounds.Width, bounds.Height) / 2);
            return;
        }
        var source = quad.Source;
        (SourceLeft, SourceTop) = ((ushort)source.Left, (ushort)source.Top);
        (SourceRight, SourceBottom) = ((ushort)(source.Left + source.Width), (ushort)(source.Top + source.Height));
        // A field that is narrower than one pixel would only blur.
        DistanceRange = MathF.Max(1, atlas!.DistanceRange * MathF.Min(bounds.Width / source.Width, bounds.Height / source.Height));
    }

    /// <summary>Packs a valid quad.</summary>
    /// <returns>False when it reaches no pixel.</returns>
    internal static bool TryPack(in InterfaceQuad quad, InterfaceAtlas? atlas, out InterfaceInstance instance)
    {
        var bounds = quad.Bounds;
        var edges = Edges(bounds);
        // The first two edges are low ones, the last two are high ones.
        var low = Vector128.Create(-1, -1, 0, 0).AsSingle();
        var pixels = Vector128.ConditionalSelect(low, Vector128.Floor(edges), Vector128.Ceiling(edges));
        if (quad.Clip is { } clip)
        {
            // The first pixel whose center is not before the edge.
            var inside = Vector128.Ceiling(Edges(clip) - Vector128.Create(0.5f));
            pixels = Vector128.ConditionalSelect(low, Vector128.Max(pixels, inside), Vector128.Min(pixels, inside));
        }
        var window = Vector128.ConvertToInt32(Vector128.Min(Vector128.Max(pixels, Vector128<float>.Zero),
            Vector128.Create((float)RenderPlanLimits.TextureDimension)));
        if (window[0] >= window[2] || window[1] >= window[3] || !(bounds.Width > 0) || !(bounds.Height > 0))
        {
            instance = default;
            return false;
        }
        instance = new(quad, bounds, window, atlas);
        return true;
    }

    private static Vector128<float> Edges(in InterfaceRectangle rectangle) =>
        Vector128.Create(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);

    private static uint Pack(Vector4 color)
    {
        var channels = Vector128.ConvertToInt32(color.AsVector128() * 255 + Vector128.Create(0.5f));
        return Vector128.Narrow(Vector128.Narrow(channels, channels).AsUInt16(), default).AsUInt32()[0];
    }

    internal static Vector4 Unpack(uint color) =>
        new Vector4(color & 255, color >> 8 & 255, color >> 16 & 255, color >> 24) / 255;
}

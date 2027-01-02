using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>A small volume that replaces the far mesh of a plant.</summary>
/// <remarks>Most triangles of a far crown are narrower than a pixel, so single samples miss them and the crown flickers.
/// The volume holds what such triangles add up to: how much they cover along each axis, their mean color and how their
/// planes are turned. It follows from the near mesh alone. Create it once per model, away from the render thread, and
/// hand it to <c>D3D12PropCells.SetFarVolume</c>.</remarks>
public sealed partial class RenderPropVolume
{
    /// <summary>Changes whenever the same mesh gives other cells.</summary>
    public const int FormatVersion = 2;
    /// <summary>Cells along the longest side of the mesh.</summary>
    internal const int LongestSide = 48;
    /// <summary>Cell counts are multiples of this, so every level halves them exactly.</summary>
    internal const int SideStep = 1 << (LevelCount - 1);
    internal const int LevelCount = 4;
    /// <summary>The fit of each level knows views from the side, from above and between.</summary>
    internal const int ViewCount = 3;
    /// <summary>Optical depth of a cell for the largest stored value. A cell covers at most 99.8 %.</summary>
    internal const float MaximumDepth = 6.25f;
    // A cell that covers less than this is empty.
    private const float EmptyDepth = 0.01f;
    // Light that still passes when the walk through the cells stops.
    private const float Opaque = 0.03f;
    // Cells that are several pixels wide get ragged edges instead of round ones.
    private const float Raggedness = 0.6f;
    // A hit is the mean of several surfaces. The first ones lie in front of it, and a shadow map knows them, but they must not
    // shade it. This number keeps the brightness of four near meshes that shade themselves.
    private const float ShadowCells = 1.75f;

    /// <summary>Corrections for one level and one view: density, sunlight and color.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Fit(Vector3 Color, float Density, float Light);

    internal sealed class Level(int width, int height, int depth, bool leaves)
    {
        internal readonly int Width = width, Height = height, Depth = depth;
        /// <summary>Four bytes per cell: optical depth along x, y and z, then the lean of the planes between x and y.</summary>
        internal readonly byte[] Cover = new byte[4 * width * height * depth];
        /// <summary>Four bytes per cell: linear color, then the lean between x and z.</summary>
        internal readonly byte[] Color = new byte[4 * width * height * depth];
        /// <summary>One byte per cell: the lean between y and z.</summary>
        internal readonly byte[] Lean = new byte[width * height * depth];
        /// <summary>One byte per cell: how much of it is leaves. Empty for a mesh without leaves.</summary>
        internal readonly byte[] Leaf = new byte[leaves ? width * height * depth : 0];
        internal readonly Fit[] Fits = new Fit[ViewCount];
    }

    private readonly Level[] _levels;

    private RenderPropVolume(RenderMesh source, Vector3 minimum, Vector3 maximum, Vector3 origin, float cellSize, Level[] levels) =>
        (Source, Minimum, Maximum, Origin, CellSize, _levels) = (source, minimum, maximum, origin, cellSize, levels);

    /// <summary>The near mesh of which the cells are made.</summary>
    public RenderMesh Source { get; }
    /// <summary>Bytes of all cells and levels, without the padding of a graphics device.</summary>
    public int ByteSize => _levels.Sum(static level => level.Cover.Length + level.Color.Length + level.Lean.Length + level.Leaf.Length);
    /// <summary>The bounds of the mesh. Nothing is drawn outside of them.</summary>
    internal Vector3 Minimum { get; }
    internal Vector3 Maximum { get; }
    /// <summary>Distance from the origin of the mesh to the farthest corner of the bounds.</summary>
    internal float Reach => Vector3.Max(Vector3.Abs(Minimum), Vector3.Abs(Maximum)).Length();
    /// <summary>The corner of the first cell.</summary>
    internal Vector3 Origin { get; }
    internal float CellSize { get; }
    internal ReadOnlySpan<Level> Levels => _levels;
    internal bool HasLeaves => _levels[0].Leaf.Length != 0;

    /// <summary>Filters the cells from a mesh with positions, indices and linear vertex colors.</summary>
    /// <remarks>An alpha below 255 marks leaves, as for <c>VolumeCamera.PropGroundReflectance</c>, and changes nothing else. Keeps one processor core busy for about a second, so call it in the background. The result depends on nothing else than the mesh.</remarks>
    /// <exception cref="ArgumentException">The mesh is flat, or holds normals or terrain materials.</exception>
    public static RenderPropVolume Create(RenderMesh near, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(near);
        if (near.Indices.IsEmpty || !near.PackedNormals.IsEmpty || !near.TerrainAppearance.IsEmpty)
            throw new ArgumentException("A prop volume needs a mesh of plain colored triangles.", nameof(near));
        return new Baker(near, cancellation).Create();
    }

    /// <summary>What a ray sees of the volume.</summary>
    /// <param name="Distance">Mean distance of the visible surfaces, never in front of the bounds.</param>
    /// <param name="Color">Linear vertex color.</param>
    /// <param name="Light">Share of the direct sunlight, like the cosine between a plane and the sun.</param>
    /// <param name="Back">The same for the other side of the surfaces. Leaves let part of it through.</param>
    /// <param name="Height">Cosine between the seen side and the direction up.</param>
    /// <param name="Leaf">How much of the color belongs to leaves.</param>
    /// <param name="ShadowDistance">How far a surface must lie in front of the hit before its shadow counts.</param>
    internal readonly record struct Hit(float Distance, Vector3 Color, float Light, float Back, float Height, float Leaf, float ShadowDistance);

    /// <summary>CPU reference for PropVolume.hlsl.</summary>
    /// <param name="eye">In the space of the mesh, like all other values.</param>
    /// <param name="direction">Unit length.</param>
    /// <param name="pixel">Width of a pixel at a distance of one.</param>
    /// <param name="plant">Differs between plants, so that they do not change their level and their edges alike.</param>
    internal Hit? Trace(Vector3 eye, Vector3 direction, float pixel, uint plant, Vector3 sun, Vector3 up = default)
    {
        // Cells per pixel.
        pixel = MathF.Max(pixel * Vector3.Distance((Minimum + Maximum) / 2, eye) / CellSize, 1e-6f);
        var wanted = MathF.Log2(pixel) - 1 + Random(new(7, 9, 3), plant);
        var level = (int)Math.Clamp(MathF.Ceiling(wanted), 0, LevelCount - 1);
        // Further away the ragged edges would be finer than the pixels.
        var ragged = Raggedness * Math.Clamp(0.5f / pixel - 1, 0, 1);
        return Trace(eye, Oblique(direction), level, ragged, plant, sun, up);
    }

    private Hit? Trace(Vector3 eye, Vector3 direction, int index, float ragged, uint plant, Vector3 sun, Vector3 up = default)
    {
        var first = (Minimum - eye) / direction;
        var last = (Maximum - eye) / direction;
        var (near, far) = (Vector3.Min(first, last), Vector3.Max(first, last));
        var start = MathF.Max(0, MathF.Max(near.X, MathF.Max(near.Y, near.Z)));
        var end = MathF.Min(far.X, MathF.Min(far.Y, far.Z));
        if (!(start < end))
            return null;

        var level = _levels[index];
        var fit = FitOf(level, direction.Y);
        var size = CellSize * (1 << index);
        var steps = (int)MathF.Ceiling((end - start) / size);
        var step = (end - start) / steps;
        float passes = 1, sum = 0, light = 0, back = 0, height = 0, leaf = 0, distance = 0;
        Vector3 color = default;
        for (var number = 0; number < steps && passes > Opaque; number++)
        {
            var at = start + (number + 0.5f) * step;
            var cell = ReadCell(level, (eye + direction * at - Origin) / size);
            if (cell.Depth.X + cell.Depth.Y + cell.Depth.Z < EmptyDepth)
                continue;
            var (depth, lit, behind, upward) = Look(cell, direction, sun, up);
            var share = passes * (1 - MathF.Exp(-depth * fit.Density * step / size));
            passes -= share;
            sum += share;
            distance += share * at;
            color += share * cell.Color;
            light += share * lit;
            back += share * behind;
            height += share * upward;
            leaf += share * cell.Leaf;
        }
        if (sum <= 0)
            return null;
        distance /= sum;
        if (passes > Opaque)
        {
            // Half covered pixels are the edge. One threshold per place, so that the edge stays where it is.
            var place = (eye + direction * distance - Origin) / size * 2;
            if (sum <= 0.5f + ragged * (Random(new((uint)place.X, (uint)place.Y, (uint)place.Z), plant) - 0.5f))
                return null;
        }
        return new(distance, color / sum * fit.Color, light / sum * fit.Light, back / sum * fit.Light, height / sum, leaf / sum,
            ShadowCells * MathF.Sqrt(size * CellSize));
    }

    // A ray inside a side of a cell has no finite distance to the next side.
    private static Vector3 Oblique(Vector3 direction)
    {
        const float least = 1e-6f;
        return new(Side(direction.X), Side(direction.Y), Side(direction.Z));

        static float Side(float value) => MathF.Abs(value) < least ? least : value;
    }

    /// <summary>The views of the fits stand at 3, 30 and 64 degrees.</summary>
    internal static readonly float[] ViewHeights = [0.05f, 0.5f, 0.9f];

    private static Fit FitOf(Level level, float height)
    {
        height = MathF.Abs(height);
        var upper = height < ViewHeights[1] ? 1 : 2;
        var share = Math.Clamp((height - ViewHeights[upper - 1]) / (ViewHeights[upper] - ViewHeights[upper - 1]), 0, 1);
        var (a, b) = (level.Fits[upper - 1], level.Fits[upper]);
        return new(Vector3.Lerp(a.Color, b.Color, share), a.Density + (b.Density - a.Density) * share, a.Light + (b.Light - a.Light) * share);
    }

    /// <param name="Depth">Optical depth of one cell along each axis.</param>
    /// <param name="Lean">How the planes lean between x and y, x and z, y and z, from minus one to one.</param>
    /// <param name="Leaf">Share of leaves.</param>
    internal readonly record struct Cell(Vector3 Depth, Vector3 Lean, Vector3 Color, float Leaf);

    // Filters like a texture unit that clamps at the border.
    private static Cell ReadCell(Level level, Vector3 place)
    {
        place -= new Vector3(0.5f);
        var low = new Vector3(MathF.Floor(place.X), MathF.Floor(place.Y), MathF.Floor(place.Z));
        var high = place - low;
        Vector3 depth = default, lean = default, color = default;
        var leaf = 0f;
        for (var corner = 0; corner < 8; corner++)
        {
            var (x, y, z) = (corner & 1, corner >> 1 & 1, corner >> 2);
            var weight = (x == 0 ? 1 - high.X : high.X) * (y == 0 ? 1 - high.Y : high.Y) * (z == 0 ? 1 - high.Z : high.Z);
            if (weight <= 0)
                continue;
            var cell = level.Width * (level.Height * Math.Clamp((int)low.Z + z, 0, level.Depth - 1) +
                Math.Clamp((int)low.Y + y, 0, level.Height - 1)) + Math.Clamp((int)low.X + x, 0, level.Width - 1);
            var cover = level.Cover.AsSpan(4 * cell, 4);
            var paint = level.Color.AsSpan(4 * cell, 4);
            depth += weight * new Vector3(cover[0], cover[1], cover[2]);
            color += weight * new Vector3(paint[0], paint[1], paint[2]);
            lean += weight * new Vector3(cover[3], paint[3], level.Lean[cell]);
            if (level.Leaf.Length != 0) leaf += weight * level.Leaf[cell];
        }
        return new(depth * (MaximumDepth / 255), (lean - new Vector3(128)) / 127, color / 255, leaf / 255);
    }

    // The planes of a cell are known by the mean square of their normals along every direction. This gives the area that they
    // show to the eye, and the mean of what the sun gives to the side that the eye sees. Both are exact for one plane and
    // for planes in all directions. What the sun gives to the other side, and how far the seen side looks up, follow alike.
    private static (float Depth, float Light, float Back, float Height) Look(in Cell cell, Vector3 direction, Vector3 sun, Vector3 up)
    {
        var total = cell.Depth.LengthSquared();
        var (x, y, z) = (cell.Depth.X, cell.Depth.Y, cell.Depth.Z);
        var mixed = cell.Lean * new Vector3(x * y, x * z, y * z);
        var squares = cell.Depth * cell.Depth;
        var square = Form(direction, direction);
        var seen = MathF.Max(square / total, 1e-4f);
        var lit = MathF.Max(Form(sun, sun) / total, 0);
        var both = -Form(direction, sun) / total;
        // Zero for planes in all directions, one for a single plane.
        var flat = Math.Clamp((3 * (squares.LengthSquared() + 2 * mixed.LengthSquared()) / (total * total) - 1) / 2, 0, 1);
        var spread = (0.405f + 0.595f * flat) * MathF.Max(0, seen * lit - both * both);
        var root = MathF.Sqrt(both * both + spread);
        var scale = 1 / (MathF.Sqrt(seen) * (0.866f + 0.134f * flat));
        return (MathF.Sqrt(MathF.Max(square, 0)), 0.5f * (root + both) * scale, 0.5f * (root - both) * scale, -Form(direction, up) / total * scale);

        float Form(Vector3 a, Vector3 b) => Vector3.Dot(a * b, squares) +
            mixed.X * (a.X * b.Y + a.Y * b.X) + mixed.Y * (a.X * b.Z + a.Z * b.X) + mixed.Z * (a.Y * b.Z + a.Z * b.Y);
    }

    private readonly record struct Place(uint X, uint Y, uint Z);

    private static float Random(Place place, uint plant)
    {
        unchecked
        {
            var bits = place.X * 0x8da6b343u ^ place.Y * 0xd8163841u ^ place.Z * 0xcb1ab31fu ^ plant * 0x9e3779b9u;
            bits = (bits ^ bits >> 13) * 0x5bd1e995u;
            bits = (bits ^ bits >> 15) * 0x5bd1e995u;
            bits ^= bits >> 14;
            return (bits & 0xffff) / 65536f;
        }
    }

    /// <summary>A number that stays with a plant as long as it stands, from its packed rotation and its scale.</summary>
    internal static uint PlantOf(in PropInstanceData instance) =>
        unchecked((uint)instance.Rotation * 31 + (uint)(instance.Rotation >> 32) * 17 + BitConverter.SingleToUInt32Bits(instance.Scale));
}

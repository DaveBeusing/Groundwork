using System.Buffers;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace Groundwork.Rendering;

/// <summary>A cell or a probe on the canonical grid of a planet, in whole steps.</summary>
internal readonly record struct GridPoint(int X, int Y, int Z)
{
    public static GridPoint operator +(GridPoint a, GridPoint b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static GridPoint operator -(GridPoint a, GridPoint b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    internal static GridPoint Floor(Vector3 value) => new((int)MathF.Floor(value.X), (int)MathF.Floor(value.Y), (int)MathF.Floor(value.Z));
    internal static GridPoint Floor(double x, double y, double z) => new((int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Floor(z));
    internal GridPoint Shift(int bits) => new(X >> bits, Y >> bits, Z >> bits);
    internal Vector3 ToVector() => new(X, Y, Z);
}

/// <summary>The drawn surface around the eye in cells of one metre, for the rays of the bounced light. Immutable.</summary>
/// <remarks>
/// A window of 128 cells per axis holds bricks of 8 cells per axis. Only bricks and cells with surface take memory. A cell
/// keeps the mean color and the mean plane of the triangles in it. <see cref="Words"/> is what the shader reads:
/// one word per brick of the window (0 is empty, else its place plus one), then per used brick 16 words of occupancy and
/// 16 words that count the cells before them, then two words per cell. Shaders/BouncedLight.hlsli is the twin.
/// </remarks>
internal sealed class BouncedLightSurface
{
    internal const int WindowCells = 128, BrickCells = 8, WindowBricks = WindowCells / BrickCells;
    internal const int BrickTable = WindowBricks * WindowBricks * WindowBricks;
    internal const int BrickWords = 32, CellWords = 2, MaskWords = 16;
    internal const uint SolidCell = 1u << 24;
    // Six bits for the neighbors below along X, Y and Z, then for those above: rock lies there, if that cell has no surface.
    internal const int RockShift = 25;
    // Two surfaces that face away from each other share a cell. Their mean plane says nothing, so the whole cell stops a ray.
    private const float SolidBelow = 0.35f;
    // Farther apart than this, points on a triangle could skip a cell.
    private const float PointSpacing = 0.4f;
    private const int MaximumPointsPerEdge = 16;

    private readonly ulong[][] _active;

    private BouncedLightSurface(uint[] words, GridPoint minimum, int bricks, int cells, Vector3 albedo, ulong[][] active)
    {
        Words = words;
        Minimum = minimum;
        Bricks = bricks;
        Cells = cells;
        MeanAlbedo = albedo;
        _active = active;
    }

    internal uint[] Words { get; }
    /// <summary>The first cell of the window on the canonical grid. Always the corner of a brick.</summary>
    internal GridPoint Minimum { get; }
    internal int Bricks { get; }
    internal int Cells { get; }
    internal Vector3 MeanAlbedo { get; }
    internal long Bytes => (long)Words.Length * sizeof(uint);

    /// <summary>A run of triangles that share no vertices, in the order of the vertices.</summary>
    internal readonly record struct Part(RenderMesh Mesh, int FirstTriangle, int Triangles)
    {
        internal ReadOnlySpan<Vector3> Positions => Mesh.Positions.Slice(3 * FirstTriangle, 3 * Triangles);
        internal ReadOnlySpan<uint> Colors => Mesh.Colors.Slice(3 * FirstTriangle, 3 * Triangles);
        internal ReadOnlySpan<uint> Normals => Mesh.PackedNormals.IsEmpty ? default : Mesh.PackedNormals.Slice(3 * FirstTriangle, 3 * Triangles);
    }

    private struct Sum
    {
        internal Vector3 Normal, Place, Color;
        internal float Weight, Outward;
        // How close the closest point came to the middle of each neighbor, and on which side of that point the neighbor lies.
        internal Vector128<float> Below, Above;
        internal uint Rock;
    }

    /// <param name="parts">Triangles in metres from <paramref name="origin"/>. Their normals, or else their winding, point into the air.</param>
    /// <param name="origin">Canonical place of the local origin.</param>
    /// <param name="maximumBytes">Above this size there is no surface, and the frame keeps its even light.</param>
    internal static BouncedLightSurface? TryCreate(ReadOnlySpan<Part> parts, (double X, double Y, double Z) origin, long maximumBytes)
    {
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var part in parts)
        {
            foreach (var position in part.Positions)
            {
                minimum = Vector3.Min(minimum, position);
                maximum = Vector3.Max(maximum, position);
            }
        }
        if (!(minimum.X <= maximum.X))
            return null;

        var anchor = GridPoint.Floor(origin.X, origin.Y, origin.Z);
        var fraction = Fraction(origin, anchor);
        var middle = GridPoint.Floor((minimum + maximum) * 0.5f + fraction) + anchor;
        const int half = WindowCells / 2;
        // The corner of a brick. The same ground then falls into the same bricks wherever the window lies.
        var window = new GridPoint((middle.X - half + 4) & ~(BrickCells - 1), (middle.Y - half + 4) & ~(BrickCells - 1),
            (middle.Z - half + 4) & ~(BrickCells - 1));
        var shift = fraction - (window - anchor).ToVector();

        var bricks = new int[BrickTable];
        var places = new List<int[]>();
        // A cave fills more than 70,000 cells. The pool keeps the array, or each ground would leave many MiB to the collector.
        var sums = ArrayPool<Sum>.Shared.Rent(1 << 16);
        var count = 0;
        foreach (var part in parts)
        {
            var positions = part.Positions;
            var colors = part.Colors;
            var normals = part.Normals;
            for (var first = 0; first + 2 < positions.Length; first += 3)
            {
                Vector3 a = positions[first] + shift, b = positions[first + 1] + shift, c = positions[first + 2] + shift;
                Vector3 along = b - a, across = c - a;
                var cross = Vector3.Cross(along, across);
                var area = cross.Length();
                if (!(area > 1e-8f))
                    continue;
                var edge = MathF.Sqrt(MathF.Max(MathF.Max(along.LengthSquared(), across.LengthSquared()), (c - b).LengthSquared()));
                var steps = Math.Clamp((int)MathF.Ceiling(edge / PointSpacing), 1, MaximumPointsPerEdge);
                // The middles of steps * steps equal parts.
                var weight = area / (steps * steps);
                if (!normals.IsEmpty && Vector3.Dot(cross, Outward(normals[first]) + Outward(normals[first + 1]) + Outward(normals[first + 2])) < 0)
                    cross = -cross;
                var normal = cross / (steps * steps);
                Vector3 color = Color(colors[first]), toB = Color(colors[first + 1]) - color, toC = Color(colors[first + 2]) - color;
                for (var row = 0; row < steps; row++)
                {
                    for (var column = 0; column < 2 * (steps - row) - 1; column++)
                    {
                        var third = (column & 1) == 0 ? 1f / 3 : 2f / 3;
                        float u = ((column >> 1) + third) / steps, v = (row + third) / steps;
                        var place = a + along * u + across * v;
                        var cell = GridPoint.Floor(place);
                        if ((uint)cell.X >= WindowCells || (uint)cell.Y >= WindowCells || (uint)cell.Z >= WindowCells)
                            continue;
                        ref var brick = ref bricks[Brick(cell)];
                        if (brick == 0)
                        {
                            places.Add(new int[BrickCells * BrickCells * BrickCells]);
                            brick = places.Count;
                        }
                        ref var index = ref places[brick - 1][InBrick(cell)];
                        if (index == 0)
                        {
                            if (count == sums.Length)
                            {
                                var larger = ArrayPool<Sum>.Shared.Rent(2 * count);
                                sums.CopyTo(larger, 0);
                                ArrayPool<Sum>.Shared.Return(sums);
                                sums = larger;
                            }
                            sums[count] = new() { Below = Vector128.Create(float.MaxValue), Above = Vector128.Create(float.MaxValue) };
                            index = ++count;
                        }
                        ref var sum = ref sums[index - 1];
                        sum.Normal += normal;
                        sum.Place += weight * place;
                        sum.Outward += Vector3.Dot(normal, place);
                        sum.Color += weight * (color + toB * u + toC * v);
                        sum.Weight += weight;
                        AddNeighbors(ref sum, place - cell.ToVector() - new Vector3(0.5f), normal);
                    }
                }
            }
        }

        var words = (long)BrickTable + places.Count * (long)BrickWords + count * (long)CellWords;
        var result = count == 0 || words * sizeof(uint) > maximumBytes ? null : Write(window, bricks, places, sums, (int)words);
        ArrayPool<Sum>.Shared.Return(sums);
        return result;
    }

    // A cell without surface is all rock or all air. The surface point that is closest to its middle tells which.
    private static void AddNeighbors(ref Sum sum, Vector3 inside, Vector3 normal)
    {
        var square = Vector128.Create(inside.LengthSquared());
        var height = Vector128.Create(Vector3.Dot(normal, inside));
        Vector128<float> twice = (2 * inside).AsVector128(), facing = normal.AsVector128();
        sum.Rock = Closer(square + twice, -facing, height, ref sum.Below, sum.Rock, 0);
        sum.Rock = Closer(square - twice, facing, height, ref sum.Above, sum.Rock, 3);

        static uint Closer(Vector128<float> distance, Vector128<float> side, Vector128<float> height, ref Vector128<float> closest, uint rock, int shift)
        {
            var closer = Vector128.LessThan(distance, closest);
            closest = Vector128.ConditionalSelect(closer, distance, closest);
            var bits = closer.ExtractMostSignificantBits() & 7;
            return rock & ~(bits << shift) | (Vector128.LessThan(side, height).ExtractMostSignificantBits() & bits) << shift;
        }
    }

    /// <summary>The part of the origin that is less than a metre.</summary>
    internal static Vector3 Fraction((double X, double Y, double Z) origin, GridPoint anchor) =>
        new((float)(origin.X - anchor.X), (float)(origin.Y - anchor.Y), (float)(origin.Z - anchor.Z));

    private static BouncedLightSurface Write(GridPoint window, int[] bricks, List<int[]> places, Sum[] sums, int length)
    {
        var words = new uint[length];
        var occupied = new ulong[WindowCells * WindowCells * 2];
        var used = 0;
        var cells = 0;
        var albedo = Vector3.Zero;
        float total = 0;
        var firstCell = BrickTable + places.Count * BrickWords;
        for (var brick = 0; brick < BrickTable; brick++)
        {
            if (bricks[brick] == 0)
                continue;
            var map = places[bricks[brick] - 1];
            words[brick] = (uint)++used;
            var start = BrickTable + (used - 1) * BrickWords;
            for (var mask = 0; mask < MaskWords; mask++)
            {
                words[start + MaskWords + mask] = (uint)cells;
                for (var bit = 0; bit < 32; bit++)
                {
                    var inside = mask * 32 + bit;
                    var index = map[inside];
                    if (index == 0)
                        continue;
                    words[start + mask] |= 1u << bit;
                    var cell = new GridPoint(brick % WindowBricks * BrickCells + inside % BrickCells,
                        brick / WindowBricks % WindowBricks * BrickCells + inside / BrickCells % BrickCells,
                        brick / (WindowBricks * WindowBricks) * BrickCells + inside / (BrickCells * BrickCells));
                    occupied[(cell.Z * WindowCells + cell.Y) * 2 + (cell.X >> 6)] |= 1ul << (cell.X & 63);
                    ref readonly var sum = ref sums[index - 1];
                    (words[firstCell + 2 * cells], words[firstCell + 2 * cells + 1]) = Pack(sum, cell);
                    albedo += sum.Color;
                    total += sum.Weight;
                    cells++;
                }
            }
        }
        return new(words, window, used, cells, albedo / total, BouncedLightReach.Create(occupied));
    }

    private static (uint Color, uint Plane) Pack(in Sum sum, GridPoint cell)
    {
        var color = Vector3.Clamp(sum.Color / sum.Weight, Vector3.Zero, Vector3.One) * 255 + new Vector3(0.5f);
        var first = (uint)color.X | (uint)color.Y << 8 | (uint)color.Z << 16 | sum.Rock << RockShift;
        var length = sum.Normal.Length();
        if (length < SolidBelow * sum.Weight)
            return (first | SolidCell, 0);
        var normal = sum.Normal / length;
        var place = sum.Place / sum.Weight;
        // An edge stands out of the mean plane, so rock would look smaller and openings larger than they are.
        var edge = MathF.Max((sum.Outward - Vector3.Dot(sum.Normal, place)) / sum.Weight, 0);
        // Distance of the plane from the middle of the cell. Half the diagonal is 0.87.
        var offset = Vector3.Dot(place - cell.ToVector() - new Vector3(0.5f), normal) + edge;
        return (first, PackPlane(normal, offset));
    }

    /// <summary>A unit vector in two numbers of 10 bits on an octahedron, and a distance from -1 to 1 in 12 bits.</summary>
    internal static uint PackPlane(Vector3 normal, float offset)
    {
        var flat = new Vector2(normal.X, normal.Y) / (MathF.Abs(normal.X) + MathF.Abs(normal.Y) + MathF.Abs(normal.Z));
        if (normal.Z < 0)
            flat = new((1 - MathF.Abs(flat.Y)) * (flat.X < 0 ? -1 : 1), (1 - MathF.Abs(flat.X)) * (flat.Y < 0 ? -1 : 1));
        return (uint)(511 + (int)MathF.Round(flat.X * 511)) | (uint)(511 + (int)MathF.Round(flat.Y * 511)) << 10 |
            (uint)(2047 + (int)MathF.Round(Math.Clamp(offset, -1, 1) * 2047)) << 20;
    }

    internal static Vector4 UnpackPlane(uint plane)
    {
        float x = ((int)(plane & 1023) - 511) / 511f, y = ((int)(plane >> 10 & 1023) - 511) / 511f;
        var normal = new Vector3(x, y, 1 - MathF.Abs(x) - MathF.Abs(y));
        if (normal.Z < 0)
            (normal.X, normal.Y) = ((1 - MathF.Abs(y)) * (x < 0 ? -1 : 1), (1 - MathF.Abs(x)) * (y < 0 ? -1 : 1));
        return new(Vector3.Normalize(normal), ((int)(plane >> 20) - 2047) / 2047f);
    }

    private static int Brick(GridPoint cell) =>
        ((cell.Z >> 3) * WindowBricks + (cell.Y >> 3)) * WindowBricks + (cell.X >> 3);

    private static int InBrick(GridPoint cell) => ((cell.Z & 7) * BrickCells + (cell.Y & 7)) * BrickCells + (cell.X & 7);

    // Three signed numbers of ten bits.
    private static Vector3 Outward(uint packed) => new((int)(packed << 22) >> 22, (int)(packed << 12) >> 22, (int)(packed << 2) >> 22);

    private static Vector3 Color(uint packed) => new((packed & 255) / 255f, (packed >> 8 & 255) / 255f, (packed >> 16 & 255) / 255f);

    /// <summary>Whether a cell of the window has a place in the used bricks.</summary>
    internal bool HasBrick(GridPoint cell) => Words[Brick(cell)] != 0;

    /// <param name="cell">A cell inside the window.</param>
    /// <returns>The place of its two words, or -1 without surface.</returns>
    internal int FindCell(GridPoint cell)
    {
        var brick = Words[Brick(cell)];
        if (brick == 0)
            return -1;
        var start = BrickTable + ((int)brick - 1) * BrickWords;
        var inside = InBrick(cell);
        var mask = Words[start + (inside >> 5)];
        var bit = 1u << (inside & 31);
        return (mask & bit) == 0 ? -1 :
            BrickTable + Bricks * BrickWords + CellWords * ((int)Words[start + MaskWords + (inside >> 5)] + BitOperations.PopCount(mask & (bit - 1)));
    }

    /// <summary>Whether ground close to this probe can ask for its light.</summary>
    /// <param name="probe">On the canonical grid of its cascade.</param>
    internal bool IsActive(int cascade, GridPoint probe)
    {
        var inside = probe - Minimum.Shift(cascade);
        var size = WindowCells >> cascade;
        return (uint)inside.X < (uint)size && (uint)inside.Y < (uint)size && (uint)inside.Z < (uint)size &&
            (_active[cascade][(inside.Z * size + inside.Y) * BouncedLightReach.RowWords(cascade) + (inside.X >> 6)] >> (inside.X & 63) & 1) != 0;
    }

    /// <summary>The bricks whose cells differ from another surface, as the canonical place of their first cell. Bricks outside
    /// either window do not count.</summary>
    internal List<GridPoint> Changed(BouncedLightSurface previous)
    {
        List<GridPoint> changed = [];
        for (var brick = 0; brick < BrickTable; brick++)
        {
            var first = new GridPoint(brick % WindowBricks, brick / WindowBricks % WindowBricks, brick / (WindowBricks * WindowBricks));
            first = new(first.X * BrickCells, first.Y * BrickCells, first.Z * BrickCells);
            var old = first + Minimum - previous.Minimum;
            if ((uint)old.X < WindowCells && (uint)old.Y < WindowCells && (uint)old.Z < WindowCells && !SameBrick(brick, previous, Brick(old)))
                changed.Add(first + Minimum);
        }
        return changed;
    }

    private bool SameBrick(int brick, BouncedLightSurface other, int old)
    {
        var mine = CellsOf(brick, out var masks);
        var others = other.CellsOf(old, out var otherMasks);
        return masks.SequenceEqual(otherMasks) && mine.SequenceEqual(others);
    }

    private ReadOnlySpan<uint> CellsOf(int brick, out ReadOnlySpan<uint> masks)
    {
        masks = default;
        if (Words[brick] == 0)
            return default;
        var start = BrickTable + ((int)Words[brick] - 1) * BrickWords;
        masks = Words.AsSpan(start, MaskWords);
        var count = 0;
        foreach (var mask in masks)
            count += BitOperations.PopCount(mask);
        return Words.AsSpan(BrickTable + Bricks * BrickWords + CellWords * (int)Words[start + MaskWords], CellWords * count);
    }
}

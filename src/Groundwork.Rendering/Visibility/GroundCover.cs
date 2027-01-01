using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>How high the drawn ground is sure to reach, in square tiles around the terrain window. Immutable.</summary>
/// <remarks>
/// The tiles lie in the plane across the up direction of the origin. Every point of a tile below its height lies under the
/// drawn surface. That holds because the signed area of all triangles over a tile equals the tile only if each vertical line
/// starts in rock and ends in the air. Below the lowest point of all its triangles the tile is then solid. A cave, a dug hole or
/// an overhang lowers the height to its deepest floor, and a tile with an open edge has no height at all.
/// Both sides of the ground are drawn. A line from the air through such a point and back into the air meets a drawn triangle.
/// </remarks>
internal sealed class GroundCover
{
    /// <summary>Half the width of the covered square, in metres.</summary>
    internal const int Reach = 512;
    internal const int Levels = 2;
    internal const int FinestTile = 4;
    /// <summary>A tile without a certain height.</summary>
    internal const float Open = float.NegativeInfinity;
    // Rounding of the positions, of the eye and of the lines between them stays far below this.
    private const float Margin = 0.05f;
    private const double AreaTolerance = 1e-4;

    private readonly float[][] _heights;

    private GroundCover(float[][] heights, PropPoint origin, GroundFrame frame, Vector3 minimum, Vector3 maximum)
    {
        _heights = heights;
        Origin = origin;
        Frame = frame;
        Minimum = minimum;
        Maximum = maximum;
    }

    internal PropPoint Origin { get; }
    internal GroundFrame Frame { get; }
    /// <summary>The terrain window in the axes of the planet, from the origin. Only an eye inside has a horizon.</summary>
    internal Vector3 Minimum { get; }
    internal Vector3 Maximum { get; }

    internal static int Tile(int level) => FinestTile << level;
    /// <summary>Tiles per row, with one open tile at each end.</summary>
    internal static int Stride(int level) => 2 * Reach / Tile(level) + 2;
    /// <summary>Heights over the origin, in rows along the first axis. The second axis counts the rows.</summary>
    internal ReadOnlySpan<float> Heights(int level) => _heights[level];
    internal long Bytes => _heights.Sum(static level => (long)level.Length * sizeof(float));

    /// <summary>Triangles that share no vertices, in metres from the origin. Seen from the air they turn to the left.</summary>
    internal readonly record struct Part(RenderMesh Mesh, int FirstTriangle, int Triangles);

    /// <param name="near">The mesh of the whole terrain window.</param>
    /// <param name="sheet">The coarse ground around it. It lies below the near mesh where both meet.</param>
    /// <param name="previous">The cover of an earlier mesh. Its tiles of the same sheet are used again.</param>
    internal static GroundCover Create(ReadOnlySpan<Part> near, ReadOnlySpan<Part> sheet, PropPoint origin, Vector3 minimum,
        Vector3 maximum, GroundCover? previous = null)
    {
        var frame = previous is not null && previous.Origin == origin ? previous.Frame : new GroundFrame(origin);
        var outer = previous is not null && previous.Frame == frame && previous._sheet.AsSpan().SequenceEqual(sheet)
            ? previous._outer : Fill(sheet, frame);
        var inner = Fill(near, frame);
        var heights = new float[Levels][];
        var stride = Stride(0);
        heights[0] = new float[stride * stride];
        for (var index = 0; index < heights[0].Length; index++)
        {
            // Near triangles that do not close a tile leave it open. The sheet may not answer for them.
            ref readonly var layer = ref (inner[index].Any ? ref inner[index] : ref outer[index]);
            heights[0][index] = layer.Any && Math.Abs(layer.Area - 1) <= AreaTolerance ? layer.Height - Margin : Open;
        }
        for (var level = 1; level < Levels; level++)
        {
            var (fine, width) = (heights[level - 1], stride);
            stride = Stride(level);
            var coarse = heights[level] = new float[stride * stride];
            Array.Fill(coarse, Open);
            for (var row = 1; row < stride - 1; row++)
                for (var column = 1; column < stride - 1; column++)
                {
                    var first = (2 * row - 1) * width + 2 * column - 1;
                    coarse[row * stride + column] = Math.Min(Math.Min(fine[first], fine[first + 1]),
                        Math.Min(fine[first + width], fine[first + width + 1]));
                }
        }
        return new(heights, origin, frame, minimum, maximum) { _sheet = sheet.ToArray(), _outer = outer };
    }

    private Part[] _sheet = [];
    private Layer[] _outer = [];

    private struct Layer
    {
        internal double Area; // In tiles, positive where the ground faces up.
        internal float Height;
        internal bool Any;

        internal void Add(double area, double height)
        {
            Height = Any ? Math.Min(Height, (float)height) : (float)height;
            Area += area;
            Any = true;
        }
    }

    // The caller waits for the result, so a large ground is split into bands of rows. The split changes nothing else.
    private static Layer[] Fill(ReadOnlySpan<Part> parts, GroundFrame frame)
    {
        var layers = new Layer[Stride(0) * Stride(0)];
        var triangles = 0;
        foreach (var part in parts)
            triangles += part.Triangles;
        if (triangles < 1024)
        {
            Fill(parts, frame, layers, 1, Stride(0) - 2);
            return layers;
        }
        const int bands = 8;
        var all = parts.ToArray();
        Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = 4 }, band =>
        {
            var rows = (Stride(0) - 2) / bands;
            Fill(all, frame, layers, band * rows + 1, (band + 1) * rows);
        });
        return layers;
    }

    private static void Fill(ReadOnlySpan<Part> parts, GroundFrame frame, Layer[] layers, int lowest, int highest)
    {
        var stride = Stride(0);
        const double scale = 1d / FinestTile;
        const double middle = Reach * scale + 1;
        Span<Corner> row = stackalloc Corner[8], cut = stackalloc Corner[8], spare = stackalloc Corner[8];
        foreach (var part in parts)
        {
            var positions = part.Mesh.Positions.Slice(3 * part.FirstTriangle, 3 * part.Triangles);
            for (var first = 0; first < positions.Length; first += 3)
            {
                Corner a = Project(positions[first]), b = Project(positions[first + 1]), c = Project(positions[first + 2]);
                int left = Floor(Math.Min(a.X, Math.Min(b.X, c.X))), right = Floor(Math.Max(a.X, Math.Max(b.X, c.X)));
                int bottom = Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))), top = Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)));
                if (right < 1 || top < lowest || left > stride - 2 || bottom > highest)
                    continue;
                if (left == right && bottom == top)
                {
                    layers[bottom * stride + left].Add(((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2,
                        Math.Min(a.Z, Math.Min(b.Z, c.Z)));
                    continue;
                }
                for (var y = Math.Max(bottom, lowest); y <= Math.Min(top, highest); y++)
                {
                    (row[0], row[1], row[2]) = (a, b, c);
                    var count = Cut(row, 3, spare, y, 1, true);
                    count = Cut(spare, count, row, y + 1, -1, true);
                    for (var x = Math.Max(left, 1); count > 2 && x <= Math.Min(right, stride - 2); x++)
                    {
                        var corners = Cut(row, count, spare, x, 1, false);
                        corners = Cut(spare, corners, cut, x + 1, -1, false);
                        if (corners < 3)
                            continue;
                        var (area, height) = (0d, cut[0].Z);
                        for (var index = 1; index < corners; index++)
                        {
                            height = Math.Min(height, cut[index].Z);
                            if (index > 1)
                                area += (cut[index - 1].X - cut[0].X) * (cut[index].Y - cut[0].Y) -
                                    (cut[index].X - cut[0].X) * (cut[index - 1].Y - cut[0].Y);
                        }
                        layers[y * stride + x].Add(area / 2, height);
                    }
                }
            }
        }

        Corner Project(Vector3 position) => new(Vector3.Dot(position, frame.East) * scale + middle,
            Vector3.Dot(position, frame.North) * scale + middle, Vector3.Dot(position, frame.Up));

        static int Floor(double value) => (int)Math.Floor(Math.Clamp(value, -1, 1 << 20));
    }

    private readonly record struct Corner(double X, double Y, double Z);

    // Keeps the part of a convex outline on one side of a line across an axis.
    private static int Cut(ReadOnlySpan<Corner> source, int count, Span<Corner> result, double line, double side, bool across)
    {
        var kept = 0;
        for (var index = 0; index < count; index++)
        {
            ref readonly var from = ref source[index];
            ref readonly var to = ref source[index + 1 == count ? 0 : index + 1];
            var (start, end) = (((across ? from.Y : from.X) - line) * side, ((across ? to.Y : to.X) - line) * side);
            if (start >= 0)
                result[kept++] = from;
            if (start > 0 && end < 0 || start < 0 && end > 0)
            {
                var part = start / (start - end);
                result[kept++] = new(from.X + (to.X - from.X) * part, from.Y + (to.Y - from.Y) * part, from.Z + (to.Z - from.Z) * part);
            }
        }
        return kept;
    }
}

/// <summary>Three directions at one place of a planet: two along the ground, then up.</summary>
internal sealed class GroundFrame
{
    internal GroundFrame(PropPoint origin)
    {
        var length = Math.Sqrt(origin.LengthSquared);
        Up = length > 0 ? new((float)(origin.X / length), (float)(origin.Y / length), (float)(origin.Z / length)) : Vector3.UnitY;
        East = Vector3.Normalize(Vector3.Cross(MathF.Abs(Up.Y) < 0.7f ? Vector3.UnitY : Vector3.UnitX, Up));
        North = Vector3.Cross(Up, East);
    }

    internal Vector3 East { get; }
    internal Vector3 North { get; }
    internal Vector3 Up { get; }

    internal Vector3 Project(PropPoint offset) => new((float)Dot(offset, East), (float)Dot(offset, North), (float)Dot(offset, Up));

    private static double Dot(PropPoint a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}

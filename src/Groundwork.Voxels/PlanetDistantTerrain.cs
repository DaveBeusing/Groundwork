using System.Numerics;

namespace Groundwork.Voxels;

/// <summary>Immutable coarse landform sheet around one near window, for drawing only.</summary>
/// <remarks>The sheet samples the uncarved base field. It contains no caves or edits, grants no collision,
/// publication or fine-coverage authority, and changes no canonical data. The result depends only on the
/// source, the window and the range, so a caller can reuse it while the window stays the same.</remarks>
public sealed class PlanetDistantTerrain
{
    /// <summary>Smallest supported range, in cells.</summary>
    public const double MinimumRangeCells = 128;
    /// <summary>Largest supported range, in cells. It is also limited to half of the planet radius.</summary>
    public const double MaximumRangeCells = 1024;

    // Grid spacing grows with the distance from the window centre. Tangent-plane units are cells.
    private const double FinestSpacing = 4;
    private const int FinestStep = 2;
    private const double CoarsestSpacing = 20;
    private const double SpacingPerDistance = 1d / 16;
    // Cells that touch the window lie this far below the landform, so near geometry always covers them.
    internal const double OverlapDepthCells = 1;
    // Close to a water level they lie less deep. Otherwise dry, flat beaches would sink below the water around the window.
    private const double ShoreDepthPerHeight = 0.5;
    private const double ShoreDepthCells = 0.1;
    private const int CancellationRows = 8;
    // Only a cell whose slope changes by more than this, in cells of height per cell, is worth halving. Narrower cells show enough.
    private const double PlainSlopeChange = 0.5;
    private const double NarrowestSplit = 6;

    private PlanetDistantTerrain(VolumeStreamingSelection nearby, double rangeMeters, PlanetVolumeMesh mesh,
        PlanetVector minimum, PlanetVector maximum, int sheetTriangles, bool reachesHorizon)
    {
        SheetTriangles = sheetTriangles;
        ReachesHorizon = reachesHorizon;
        Descriptor = nearby.Descriptor;
        Minimum = nearby.Minimum;
        Width = nearby.Width;
        RangeMeters = rangeMeters;
        Mesh = mesh;
        MinimumMeters = minimum;
        MaximumMeters = maximum;
        OuterRadiusMeters = Math.BitIncrement(mesh.OuterRadiusCells * Descriptor.CellSizeMeters);
    }

    public PlanetDescriptor Descriptor { get; }
    /// <summary>Minimum brick of the near window this sheet surrounds.</summary>
    public LatticeBrick Minimum { get; }
    /// <summary>Width of that near window in bricks.</summary>
    public int Width { get; }
    public double RangeMeters { get; }
    /// <summary>Whether the ground continues to the horizon, so that near window and sheet together are all visible ground.</summary>
    public bool ReachesHorizon { get; }
    /// <summary>The first triangles of the mesh, which lie within the range. Those after them continue the ground to the horizon.</summary>
    public int SheetTriangles { get; }
    /// <summary>Coarse triangles with positions relative to the mesh origin, in cells.</summary>
    public PlanetVolumeMesh Mesh { get; }
    /// <summary>Outward planet-centred bounds of every vertex, in metres.</summary>
    public PlanetVector MinimumMeters { get; }
    public PlanetVector MaximumMeters { get; }
    /// <summary>Outward bound of every vertex distance from the planet centre, in metres.</summary>
    public double OuterRadiusMeters { get; }

    /// <summary>Tests whether this sheet surrounds exactly this window.</summary>
    public bool Surrounds(PlanetDescriptor descriptor, LatticeBrick minimum, int width) =>
        Descriptor == descriptor && Minimum == minimum && Width == width;

    /// <summary>Builds the sheet synchronously. Call it on a worker, outside protected frame work.</summary>
    /// <param name="source">A canonical <see cref="PlanetDensityField"/> or <see cref="PlanetGeologyField"/>.</param>
    public static PlanetDistantTerrain Build(IPlanetBrickSource source, VolumeStreamingSelection nearby,
        double rangeMeters, CancellationToken token = default) =>
        Build(source, nearby, rangeMeters, 0, token);

    /// <summary>Builds the sheet with more triangles where the ground is rough, so that ridges and channels keep their light and shade.
    /// Call it on a worker, outside protected frame work.</summary>
    /// <param name="source">A canonical <see cref="PlanetDensityField"/> or <see cref="PlanetGeologyField"/>.</param>
    /// <param name="maximumTriangles">Cells are halved until the sheet has this many triangles, those that look roughest from the
    /// window first. Level ground keeps its cells. A limit below the size of the plain sheet gives the plain sheet.</param>
    public static PlanetDistantTerrain Build(IPlanetBrickSource source, VolumeStreamingSelection nearby,
        double rangeMeters, int maximumTriangles, CancellationToken token = default) =>
        Build(source, nearby, rangeMeters, maximumTriangles, null, 0, token);

    /// <summary>Builds the sheet and continues it to the horizon, so that far mountains rise behind the curve of the planet.
    /// Call it on a worker, outside protected frame work. The first window computes a few hundred patches, the next ones only new ones.</summary>
    /// <param name="horizon">The patches of the same field.</param>
    /// <param name="rangeMeters">Radius of the fine sheet around the window.</param>
    /// <param name="maximumTriangles">Most triangles of the fine sheet, as in the other overloads.</param>
    /// <param name="horizonTriangles">Most triangles beyond it. They go to rough ground first. The coarsest view needs up to 25,000 on a
    /// planet with 8 km radius and sea, up to 67,500 with 65 km, and as many on a small planet without a <see cref="PlanetLandscapeRecipe"/>
    /// around a sheet of 400 m. With fewer the ground ends with the sheet, see <see cref="ReachesHorizon"/>.</param>
    public static PlanetDistantTerrain Build(PlanetHorizon horizon, VolumeStreamingSelection nearby, double rangeMeters,
        int maximumTriangles, int horizonTriangles, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(horizon);
        ArgumentOutOfRangeException.ThrowIfNegative(horizonTriangles);
        return Build(horizon.Source, nearby, rangeMeters, maximumTriangles, horizon, horizonTriangles, token);
    }

    private static PlanetDistantTerrain Build(IPlanetBrickSource source, VolumeStreamingSelection nearby,
        double rangeMeters, int maximumTriangles, PlanetHorizon? horizon, int horizonTriangles, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(nearby);
        if (source is not (PlanetDensityField or PlanetGeologyField))
            throw new ArgumentException("Distant terrain requires a canonical planet field.", nameof(source));
        if (source.Descriptor != nearby.Descriptor)
            throw new ArgumentException("The source and the near window must describe the same planet.", nameof(nearby));
        var cell = source.Descriptor.CellSizeMeters;
        var range = rangeMeters / cell;
        var radius = source.Descriptor.RadiusMeters / cell;
        if (!(range >= MinimumRangeCells && range <= Math.Min(MaximumRangeCells, radius / 2)))
            throw new ArgumentOutOfRangeException(nameof(rangeMeters));
        ArgumentOutOfRangeException.ThrowIfNegative(maximumTriangles);
        token.ThrowIfCancellationRequested();

        var low = nearby.Minimum.Vertex(0, 0, 0);
        var edge = (double)nearby.Width * PlanetDescriptor.BrickEdge;
        var center = new Point(low.X + edge / 2, low.Y + edge / 2, low.Z + edge / 2);
        if (center.Length < radius / 2)
            throw new ArgumentException("The near window must lie near the planet surface.", nameof(nearby));
        return new Builder(source, nearby, center, edge / 2, radius, range, maximumTriangles, horizon, horizonTriangles).Build(rangeMeters, token);
    }

    private readonly record struct Point(double X, double Y, double Z)
    {
        internal double Length => Math.Sqrt(Dot(this, this));
        internal Point Unit => this * (1 / Length);
        internal static double Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        internal static Point Cross(Point a, Point b) =>
            new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Point operator *(Point a, double scale) => new(a.X * scale, a.Y * scale, a.Z * scale);
    }

    private sealed class Builder(IPlanetBrickSource source, VolumeStreamingSelection nearby, Point center,
        double halfEdge, double radius, double range, int maximumTriangles, PlanetHorizon? horizon, int horizonTriangles)
    {
        private readonly PlanetDensityField? _density = source as PlanetDensityField;
        private readonly PlanetGeologyField? _geology = source as PlanetGeologyField;

        internal PlanetDistantTerrain Build(double rangeMeters, CancellationToken token)
        {
            var up = center.Unit;
            var axis = Math.Abs(up.Y) < 0.9 ? new Point(0, 1, 0) : new Point(1, 0, 0);
            var east = Point.Cross(axis, up).Unit;
            var north = Point.Cross(up, east);
            // With halved cells every second line lies in the middle between two lines of the plain grid.
            var split = maximumTriangles > 0 ? 2 : 1;
            var lines = Lines(range, split);
            var side = lines.Length;
            var reach = range + CoarsestSpacing * Math.Sqrt(0.5) + 1;

            var surface = new Point[side * side];
            var gradients = new Point[side * side];
            for (var row = 0; row < side; row += split)
            {
                if (row % (CancellationRows * split) == 0)
                    token.ThrowIfCancellationRequested();
                var guess = radius;
                for (var column = 0; column < side; column += split)
                {
                    // Kept cells have their centre in range, so every corner lies within one cell diagonal.
                    if (lines[column] * lines[column] + lines[row] * lines[row] > reach * reach)
                        continue;
                    surface[row * side + column] = Solve(Direction(row, column), ref guess, Step(row, column, split), out gradients[row * side + column]);
                }
            }

            // Classify cells first: lowered corners are shared with cells outside the window.
            var lowered = new bool[side * side];
            var kept = new bool[side * side];
            var count = 0;
            for (var row = 0; row + split < side; row += split)
            for (var column = 0; column + split < side; column += split)
            {
                var x = (lines[column] + lines[column + split]) / 2;
                var y = (lines[row] + lines[row + split]) / 2;
                if (x * x + y * y > range * range)
                    continue;
                var first = row * side + column;
                var (right, above) = (first + split, first + split * side);
                var (minimum, maximum) = Bounds(surface[first], surface[right], surface[above], surface[above + split]);
                // Bilinear cells stay inside the box of their corners. One cell covers near-mesh displacement.
                if (Inside(minimum, -1) && Inside(maximum, -1))
                    continue;
                kept[first] = true;
                count += 2;
                if (Touches(minimum, maximum))
                    lowered[first] = lowered[right] = lowered[above] = lowered[above + split] = true;
            }
            token.ThrowIfCancellationRequested();
            // The quick elevation can lie cells above steep ground. Vertices below near geometry need the real one.
            if (_density is { Landscape: not null })
                for (var index = 0; index < lowered.Length; index++)
                    if (lowered[index])
                    {
                        var distance = surface[index].Length;
                        surface[index] = Solve(surface[index].Unit, ref distance, Step(index / side, index % side, split), out gradients[index], ground: true);
                    }
            token.ThrowIfCancellationRequested();
            // Marks every vertex of a halved cell. Those in the middle of an edge belong to the cell beside it too.
            var halved = split == 1 ? null : Halve();
            token.ThrowIfCancellationRequested();

            var origin = nearby.Minimum.Vertex(0, 0, 0);
            var anchor = new Point(origin.X, origin.Y, origin.Z);
            var vertices = new VolumeVertex[side * side];
            var ready = new bool[side * side];
            var triangles = new VolumeTriangle[count];
            var next = 0;
            var low = new Point(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
            var high = low * -1;
            Span<int> rim = stackalloc int[8];
            for (var row = 0; row + split < side; row += split)
            {
                if (halved is not null && row % (CancellationRows * split) == 0)
                    token.ThrowIfCancellationRequested();
                for (var column = 0; column + split < side; column += split)
                {
                    var first = row * side + column;
                    if (!kept[first])
                        continue;
                    if (halved is null)
                    {
                        AddQuad(first, 1);
                        continue;
                    }
                    if (halved[first + side + 1])
                    {
                        AddQuad(first, 1);
                        AddQuad(first + 1, 1);
                        AddQuad(first + side, 1);
                        AddQuad(first + side + 1, 1);
                        continue;
                    }
                    // A whole cell beside halved ones meets their vertices on its edges, or the sheet would have gaps.
                    rim[0] = first;
                    rim[1] = first + 1;
                    rim[2] = first + 2;
                    rim[3] = first + side + 2;
                    rim[4] = first + 2 * side + 2;
                    rim[5] = first + 2 * side + 1;
                    rim[6] = first + 2 * side;
                    rim[7] = first + side;
                    var start = 1;
                    while (start < 8 && !halved[rim[start]])
                        start += 2;
                    if (start > 8)
                    {
                        AddQuad(first, 2);
                        continue;
                    }
                    var previous = -1;
                    for (var turn = 1; turn < 8; turn++)
                    {
                        var index = (start + turn) % 8;
                        if (index % 2 != 0 && !halved[rim[index]])
                            continue;
                        if (previous >= 0)
                            triangles[next++] = new(Vertex(rim[start]), Vertex(previous), Vertex(rim[index]));
                        previous = rim[index];
                    }
                }
            }

            var whole = false;
            var sheetTriangles = triangles.Length;
            if (horizon is not null)
            {
                // Every cell of the sheet has its middle in range, so the sheet is whole up to half a cell diagonal before it.
                var beyond = horizon.Build(center.X, center.Y, center.Z, range - CoarsestSpacing * Math.Sqrt(0.5) - 1, origin, horizonTriangles, token);
                foreach (ref readonly var triangle in beyond.AsSpan())
                {
                    Include(triangle.A.Position);
                    Include(triangle.B.Position);
                    Include(triangle.C.Position);
                }
                triangles = [.. triangles, .. beyond];
                whole = beyond.Length > 0;
            }
            var mesh = new PlanetVolumeMesh(source.Descriptor, origin, 1, 0, "distant", triangles);
            var cell = source.Descriptor.CellSizeMeters;
            return new(nearby, rangeMeters, mesh,
                new(Math.BitDecrement(low.X * cell), Math.BitDecrement(low.Y * cell), Math.BitDecrement(low.Z * cell)),
                new(Math.BitIncrement(high.X * cell), Math.BitIncrement(high.Y * cell), Math.BitIncrement(high.Z * cell)), sheetTriangles, whole);

            // Channels are narrower than the far cells. A slope over half a cell shows their mean instead of a random side.
            int Step(int row, int column, int stride) => _density?.Landscape is { Shape.GullyDepthCells: > 0 }
                ? Math.Max(FinestStep, (int)((Width(row, stride) + Width(column, stride)) / 4)) : FinestStep;

            double Width(int line, int stride) => (lines[Math.Min(line + stride, side - 1)] - lines[Math.Max(line - stride, 0)]) / 2;

            Point Direction(int row, int column) => (up * radius + east * lines[column] + north * lines[row]).Unit;

            void AddQuad(int first, int stride)
            {
                var a = Vertex(first);
                var b = Vertex(first + stride);
                var c = Vertex(first + stride * side + stride);
                var d = Vertex(first + stride * side);
                // The shorter diagonal follows ridges and valleys more closely.
                if (Vector3.DistanceSquared(a.Position, c.Position) <= Vector3.DistanceSquared(b.Position, d.Position))
                {
                    triangles[next++] = new(a, b, c);
                    triangles[next++] = new(a, c, d);
                }
                else
                {
                    triangles[next++] = new(a, b, d);
                    triangles[next++] = new(b, c, d);
                }
            }

            // Updates the count as well.
            bool[] Halve()
            {
                var rough = new List<(double Size, int First)>();
                for (var row = 0; row + 2 < side; row += 2)
                {
                    if (row % (CancellationRows * 2) == 0)
                        token.ThrowIfCancellationRequested();
                    for (var column = 0; column + 2 < side; column += 2)
                    {
                        var first = row * side + column;
                        // Cells at the window stay whole, because near geometry must cover them.
                        if (!kept[first] || lowered[first] || lowered[first + 2] || lowered[first + 2 * side] || lowered[first + 2 * side + 2])
                            continue;
                        var width = Math.Max(lines[column + 2] - lines[column], lines[row + 2] - lines[row]);
                        if (width >= NarrowestSplit && SlopeChange(row, column, width) is var change and > PlainSlopeChange)
                            rough.Add((-change * width / Math.Sqrt(lines[column + 1] * lines[column + 1] + lines[row + 1] * lines[row + 1]), first));
                    }
                }
                rough.Sort();

                var result = new bool[side * side];
                foreach (var (_, first) in rough)
                {
                    // Eight triangles instead of two. A whole cell beside it gets one more, which it gives back when it is halved itself.
                    var more = 6;
                    foreach (var beside in (ReadOnlySpan<int>)[first - 2, first + 2, first - 2 * side, first + 2 * side])
                        if (beside >= 0 && beside < kept.Length && kept[beside])
                            more += result[beside + side + 1] ? -1 : 1;
                    if (count + more > maximumTriangles)
                        break;
                    count += more;
                    for (var y = 0; y <= 2; y++)
                    for (var x = 0; x <= 2; x++)
                        result[first + y * side + x] = true;
                }
                // The corners take their slope over the smaller cells, like the new vertices between them.
                for (var row = 0; row < side; row++)
                {
                    if (row % CancellationRows == 0)
                        token.ThrowIfCancellationRequested();
                    var guess = radius;
                    for (var column = 0; column < side; column++)
                        if (result[row * side + column])
                            surface[row * side + column] = Solve(Direction(row, column), ref guess, Step(row, column, 1), out gradients[row * side + column]);
                }
                return result;
            }

            double SlopeChange(int row, int column, double width)
            {
                var first = row * side + column;
                var (a, b, c, d) = (gradients[first], gradients[first + 2], gradients[first + 2 * side + 2], gradients[first + 2 * side]);
                // A crest or a channel can also run between corners of the same slope.
                var mean = (surface[first].Length + surface[first + 2].Length + surface[first + 2 * side].Length + surface[first + 2 * side + 2].Length) / 4;
                var middle = radius + Elevation(Round(Direction(row + 1, column + 1) * mean), ground: false);
                return Math.Max(Math.Max((a - c).Length, (b - d).Length), Math.Abs(middle - mean) * 4 / width);
            }

            // Bounds the stored float, not the exact point.
            void Include(Vector3 position)
            {
                var stored = new Point(origin.X + (double)position.X, origin.Y + (double)position.Y, origin.Z + (double)position.Z);
                low = new(Math.Min(low.X, stored.X), Math.Min(low.Y, stored.Y), Math.Min(low.Z, stored.Z));
                high = new(Math.Max(high.X, stored.X), Math.Max(high.Y, stored.Y), Math.Max(high.Z, stored.Z));
            }

            VolumeVertex Vertex(int index)
            {
                if (ready[index])
                    return vertices[index];
                var point = surface[index];
                var direction = point.Unit;
                var normal = (direction - gradients[index]).Unit;
                var below = Round(point - direction);
                if (lowered[index])
                    point -= direction * OverlapDepth(point);
                var local = point - anchor;
                var position = new Vector3((float)local.X, (float)local.Y, (float)local.Z);
                Include(position);
                ready[index] = true;
                return vertices[index] = new(position, new((float)normal.X, (float)normal.Y, (float)normal.Z),
                    // A deposit of a few cells would color a whole coarse triangle and come and go with the grid.
                    _density?.SampleRock(below) ?? source.SampleMaterial(below));
            }
        }

        private double OverlapDepth(Point point)
        {
            if (_density is not { Landscape: not null } field)
                return OverlapDepthCells;
            var height = point.Length - radius;
            Span<PlanetLake> lakes = stackalloc PlanetLake[1];
            if (field.FindLakes(Round(point), 0, lakes) != 0)
                height -= lakes[0].LevelCells;
            return Math.Clamp(Math.Abs(height) * ShoreDepthPerHeight, ShoreDepthCells, OverlapDepthCells);
        }

        private static double[] Lines(double range, int split)
        {
            var positive = new List<double>();
            for (var line = 0d; ; )
            {
                positive.Add(line);
                if (line >= range)
                    break;
                line += Math.Clamp(line * SpacingPerDistance, FinestSpacing, CoarsestSpacing);
            }
            var lines = new double[positive.Count * 2 - 1];
            for (var index = 0; index < positive.Count; index++)
            {
                lines[positive.Count - 1 + index] = positive[index];
                lines[positive.Count - 1 - index] = -positive[index];
            }
            if (split == 1)
                return lines;
            var halves = new double[lines.Length * 2 - 1];
            for (var index = 0; index < halves.Length; index++)
                halves[index] = (lines[index / 2] + lines[(index + 1) / 2]) / 2;
            return halves;
        }

        // The landform varies in space, so follow it along the ray and then use its gradient once.
        private Point Solve(Point direction, ref double distance, int step, out Point gradient, bool ground = false)
        {
            for (var iteration = 0; iteration < 8; iteration++)
            {
                var next = radius + Elevation(Round(direction * distance), ground);
                var change = Math.Abs(next - distance);
                distance = next;
                if (change < 1)
                    break;
            }
            var vertex = Round(direction * distance);
            // Four tetrahedral samples give the central gradient of a smooth landform.
            var a = Elevation(new(vertex.X + step, vertex.Y + step, vertex.Z + step), ground);
            var b = Elevation(new(vertex.X + step, vertex.Y - step, vertex.Z - step), ground);
            var c = Elevation(new(vertex.X - step, vertex.Y + step, vertex.Z - step), ground);
            var d = Elevation(new(vertex.X - step, vertex.Y - step, vertex.Z + step), ground);
            gradient = new Point(a + b - c - d, a - b + c - d, a - b - c + d) * (0.25 / step);
            var slope = Point.Dot(gradient, direction);
            if (Math.Abs(slope) < 0.75)
            {
                var sample = new Point(vertex.X, vertex.Y, vertex.Z);
                distance = (radius + Elevation(vertex, ground) - Point.Dot(gradient, sample)) / (1 - slope);
            }
            return direction * distance;
        }

        private double Elevation(LatticeCoordinate vertex, bool ground) =>
            (ground ? _density?.SampleLandform(vertex).Elevation / (double)PlanetDensityField.UnitsPerCell
                : _density?.SampleDistantElevation(vertex)) ??
            _geology!.SampleLandform(vertex).Elevation / (double)PlanetDensityField.UnitsPerCell;

        private static LatticeCoordinate Round(Point point) =>
            new((long)Math.Round(point.X), (long)Math.Round(point.Y), (long)Math.Round(point.Z));

        private bool Inside(Point point, double margin) =>
            Math.Abs(point.X - center.X) <= halfEdge + margin && Math.Abs(point.Y - center.Y) <= halfEdge + margin &&
            Math.Abs(point.Z - center.Z) <= halfEdge + margin;

        private bool Touches(Point minimum, Point maximum) =>
            minimum.X <= center.X + halfEdge + 1 && maximum.X >= center.X - halfEdge - 1 &&
            minimum.Y <= center.Y + halfEdge + 1 && maximum.Y >= center.Y - halfEdge - 1 &&
            minimum.Z <= center.Z + halfEdge + 1 && maximum.Z >= center.Z - halfEdge - 1;

        private static (Point Minimum, Point Maximum) Bounds(Point a, Point b, Point c, Point d) =>
            (new(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)),
                Math.Min(Math.Min(a.Z, b.Z), Math.Min(c.Z, d.Z))),
            new(Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)), Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)),
                Math.Max(Math.Max(a.Z, b.Z), Math.Max(c.Z, d.Z))));
    }
}

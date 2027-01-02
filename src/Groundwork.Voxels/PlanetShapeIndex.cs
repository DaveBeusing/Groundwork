namespace Groundwork.Voxels;

/// <summary>Spheres in a fixed grid, so that a place without one costs a single look. Immutable, and a list of a cell is sorted.</summary>
internal sealed class PlanetShapeIndex
{
    internal const int Edge = 64;
    // A query box is at most one grid cell wide.
    private const double WidestQuery = Edge * 1.7321;
    private readonly Dictionary<(int, int, int), int[]> _cells = [];
    private readonly (double X, double Y, double Z, double Radius)[] _spheres;

    internal PlanetShapeIndex(IReadOnlyList<(double X, double Y, double Z, double Radius)> spheres)
    {
        _spheres = [.. spheres];
        var cells = new Dictionary<(int, int, int), List<int>>();
        for (var index = 0; index < _spheres.Length; index++)
        {
            var (x, y, z, radius) = _spheres[index];
            for (var k = Cell(z - radius); k <= Cell(z + radius); k++)
            for (var j = Cell(y - radius); j <= Cell(y + radius); j++)
            for (var i = Cell(x - radius); i <= Cell(x + radius); i++)
                if (Distance(index, i * (double)Edge, j * (double)Edge, k * (double)Edge, Edge) <= radius)
                {
                    if (!cells.TryGetValue((i, j, k), out var list))
                        cells[(i, j, k)] = list = [];
                    list.Add(index);
                }
        }
        foreach (var (cell, list) in cells)
            _cells[cell] = [.. list];
        // Every query then finds at most this many.
        for (var index = 0; index < _spheres.Length; index++)
            if (Near(index, WidestQuery).Count > PlanetShapeRecipe.MaximumNearbyShapes)
                throw new ArgumentException($"More than {PlanetShapeRecipe.MaximumNearbyShapes} shapes lie close together around {_spheres[index].X:F0}, {_spheres[index].Y:F0}, {_spheres[index].Z:F0}.");
    }

    /// <summary>A sphere and all others whose surface is at most this far from its own.</summary>
    internal HashSet<int> Near(int index, double distance)
    {
        var near = new HashSet<int>();
        var (x, y, z, radius) = _spheres[index];
        var reach = radius + distance;
        for (var k = Cell(z - reach); k <= Cell(z + reach); k++)
        for (var j = Cell(y - reach); j <= Cell(y + reach); j++)
        for (var i = Cell(x - reach); i <= Cell(x + reach); i++)
            foreach (var other in _cells.GetValueOrDefault((i, j, k)) ?? [])
            {
                var (ox, oy, oz, size) = _spheres[other];
                if (Math.Sqrt((ox - x) * (ox - x) + (oy - y) * (oy - y) + (oz - z) * (oz - z)) <= reach + size)
                    near.Add(other);
            }
        return near;
    }

    /// <summary>The largest sum of a value over a sphere and all that touch it. No point is inside of more.</summary>
    internal double MostTogether(Func<int, double> value)
    {
        var most = 0d;
        for (var index = 0; index < _spheres.Length; index++)
        {
            var (x, y, z, radius) = _spheres[index];
            var near = new HashSet<int>();
            for (var k = Cell(z - radius); k <= Cell(z + radius); k++)
            for (var j = Cell(y - radius); j <= Cell(y + radius); j++)
            for (var i = Cell(x - radius); i <= Cell(x + radius); i++)
                near.UnionWith(_cells.GetValueOrDefault((i, j, k)) ?? []);
            most = Math.Max(most, near.Order().Sum(value));
        }
        return most;
    }

    /// <summary>All spheres that can hold a point, and some around it, in order.</summary>
    internal ReadOnlySpan<int> At(double x, double y, double z) =>
        _cells.TryGetValue((Cell(x), Cell(y), Cell(z)), out var found) ? found : [];

    /// <summary>All spheres that touch a box of at most <see cref="Edge"/> cells, in order.</summary>
    internal int Find(LatticeCoordinate minimum, int edge, Span<int> found)
    {
        var count = 0;
        for (var k = Cell(minimum.Z); k <= Cell(minimum.Z + edge); k++)
        for (var j = Cell(minimum.Y); j <= Cell(minimum.Y + edge); j++)
        for (var i = Cell(minimum.X); i <= Cell(minimum.X + edge); i++)
        {
            if (!_cells.TryGetValue((i, j, k), out var list))
                continue;
            foreach (var index in list)
                if (!found[..count].Contains(index) && Distance(index, minimum.X, minimum.Y, minimum.Z, edge) <= _spheres[index].Radius)
                    found[count++] = index;
        }
        found[..count].Sort();
        return count;
    }

    // Distance from the middle of a sphere to a cube.
    private double Distance(int index, double x, double y, double z, double edge)
    {
        var sphere = _spheres[index];
        double dx = sphere.X - Math.Clamp(sphere.X, x, x + edge), dy = sphere.Y - Math.Clamp(sphere.Y, y, y + edge), dz = sphere.Z - Math.Clamp(sphere.Z, z, z + edge);
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    // Saturates far outside of every landscape.
    private static int Cell(double value) => (int)Math.Floor(value * (1d / Edge));
}

using System.Collections.Concurrent;
using System.Numerics;

namespace Groundwork.Voxels;

/// <summary>Ground of a whole planet in patches, for drawing it from the edge of a <see cref="PlanetDistantTerrain"/> to the horizon.</summary>
/// <remarks>The patches lie on a cube whose sides are blown up to a sphere, each with the same grid, and every level halves their width.
/// A patch is a pure function of the field and its place, so a new window reuses those of the last one. Before a patch gives way to a
/// wider one its corners move step by step onto that one, so the ground does not jump from window to window.
/// Keep one instance for each field. It is safe to use from several threads.</remarks>
public sealed class PlanetHorizon
{
    internal const int Edge = 16;
    private const int Side = Edge + 1;
    private const int Samples = Side + 2;
    private const int RimTriangles = 4 * Edge * 2;
    // Wider patches could miss a whole mountain between their points.
    private const int CoarsestLevel = 3;
    internal const int MostPatches = 4096;
    private const double NarrowestCell = 6;
    // The eye may be this much higher than the middle of its window.
    private const double EyeMargin = 128;
    // Ground this far below the sea can still come to the surface between two points of a patch.
    private const double SeaMargin = 4;
    // Error of a patch as a part of its distance. One pixel is about a thousandth in a view of 60 degrees with 1,080 lines.
    private const double FinestError = .002, ErrorStep = 1.25;
    // Halvings of the last step. The limit then changes little between two windows, and with it the ground.
    private const int ErrorHalvings = 5;
    // A patch has its own shape from this many times the limit on, and just before it gives way to the wider one it has the shape of that one.
    private const double Blend = 1.5;

    private readonly IPlanetBrickSource _source;
    private readonly PlanetDensityField? _density;
    private readonly PlanetGeologyField? _geology;
    private readonly double _radius, _lowest, _highest;
    private readonly bool _hasSea;
    private readonly int _deepest;
    private readonly ConcurrentDictionary<Key, Patch> _patches = new();
    private long _uses;

    /// <param name="source">A canonical <see cref="PlanetDensityField"/> or <see cref="PlanetGeologyField"/>.</param>
    /// <param name="hasSea">Whether water is drawn at the reference radius. It hides the ground below it and behind its curve.</param>
    public PlanetHorizon(IPlanetBrickSource source, bool hasSea = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source is not (PlanetDensityField or PlanetGeologyField))
            throw new ArgumentException("The horizon requires a canonical planet field.", nameof(source));
        _source = source;
        _density = source as PlanetDensityField;
        _geology = source as PlanetGeologyField;
        _radius = source.Descriptor.RadiusMeters / source.Descriptor.CellSizeMeters;
        // Nothing lower hides the ground behind it.
        _hasSea = hasSea;
        _lowest = hasSea ? 0 : Math.Min(0, _density?.Landscape is { } landscape
            ? -(double)(landscape.Shape.SeaDepthCells + landscape.Shape.HillHeightCells + landscape.Shape.DetailHeightCells) : -_radius / 64);
        // No ground is higher, or unknown.
        _highest = _density?.Landscape is { Shape: var shape }
            ? shape.PlainHeightCells + shape.HillHeightCells + shape.MountainHeightCells + shape.LedgeHeightCells + shape.DetailHeightCells + 8
            : double.PositiveInfinity;
        _deepest = CoarsestLevel;
        while (_deepest < 20 && Width(_deepest + 1) / Edge >= NarrowestCell)
            _deepest++;
    }

    internal IPlanetBrickSource Source => _source;

    /// <summary>Patches that are kept for the next window.</summary>
    public int PatchCount => _patches.Count;

    private readonly record struct Key(int Face, int Level, int I, int J);

    // Positions are relative to the anchor. The error is the distance of the grid from the ground between its points.
    // Each cell is cut along one diagonal, from its first corner or from its second one.
    private sealed class Patch(LatticeCoordinate anchor, Vector3[] positions, Vector3[] normals, ushort[] materials, bool[] second,
        double x, double y, double z, double reach, double highest, double error)
    {
        internal readonly LatticeCoordinate Anchor = anchor;
        internal readonly Vector3[] Positions = positions, Normals = normals;
        internal readonly ushort[] Materials = materials;
        internal readonly bool[] Second = second;
        internal readonly double X = x, Y = y, Z = z, Reach = reach, Highest = highest, Error = error;
        internal long Used;
    }

    // A patch as one window shows it. The share is that of the wider patch below it in its shape. Highest and error hold for both.
    private sealed record Shown(Key Key, Patch Patch, Shown? Wider, double Share, double Highest, double Error)
    {
        internal Vector3[]? Positions, Normals;
    }

    private double Width(int level) => _radius * (Math.PI / 2) / (1 << level);

    /// <summary>All triangles between the sheet and the horizon, or none if even the coarsest patches need more than the budget.</summary>
    /// <param name="x">Middle of the window, like the other two in cells from the planet centre.</param>
    /// <param name="inner">The sheet reaches this far along the plane that touches the planet below the window.</param>
    /// <param name="budget">Most triangles. Less detail is taken until they suffice.</param>
    internal VolumeTriangle[] Build(double x, double y, double z, double inner, LatticeCoordinate origin, int budget, CancellationToken token)
    {
        var use = Interlocked.Increment(ref _uses);
        var length = Math.Sqrt(x * x + y * y + z * z);
        var up = (X: x / length, Y: y / length, Z: z / length);
        // Every error limit is a fixed factor above the finest, so the choice does not depend on earlier windows.
        var chosen = new List<Shown>();
        var limit = FinestError;
        while (!Fits() && limit <= 1)
            limit *= ErrorStep;
        if (limit > FinestError && limit <= 1)
        {
            var (low, high) = (limit / ErrorStep, limit);
            for (var half = 0; half < ErrorHalvings; half++)
            {
                limit = Math.Sqrt(low * high);
                (low, high) = Fits() ? (low, limit) : (limit, high);
            }
            limit = high;
            Fits();
        }

        var triangles = new List<VolumeTriangle>(Math.Min(budget, chosen.Count * (2 * Edge * Edge + RimTriangles)));
        var hidden = new bool[Side * Side];
        var vertices = new VolumeVertex[Side * Side];
        foreach (var shown in chosen)
        {
            token.ThrowIfCancellationRequested();
            Add(shown);
        }
        Forget(use);
        return triangles.Count <= budget ? [.. triangles] : [];

        bool Fits()
        {
            chosen.Clear();
            for (var face = 0; face < 6; face++)
                Choose(new(face, 0, 0, 0), null, 0);
            return chosen.Count * (long)(2 * Edge * Edge + RimTriangles) <= budget;
        }

        void Choose(Key key, Shown? wider, double share)
        {
            token.ThrowIfCancellationRequested();
            // Most of the planet lies behind its curve, whatever stands there. Its ground is not computed.
            if (Hides(key))
                return;
            if (key.Level < CoarsestLevel)
            {
                Split(key, null, 0);
                return;
            }
            var patch = Read(key);
            Volatile.Write(ref patch.Used, use);
            var distance = Distance(patch);
            var shown = share > 0 && wider is not null
                ? new Shown(key, patch, wider, share, Math.Max(patch.Highest, wider.Highest), Math.Max(patch.Error, wider.Error))
                : new Shown(key, patch, null, 0, patch.Highest, patch.Error);
            if (_hasSea && shown.Highest < -SeaMargin || !Rises(distance - patch.Reach, shown.Highest) || Covered(patch))
                return;
            var near = Math.Max(inner, distance - patch.Reach);
            var need = Math.Max(Width(key.Level) / near, patch.Error / (limit * near));
            // While a wider patch keeps a part in this one, it keeps at least that part in those below.
            if (key.Level < _deepest && need > 1)
                Split(key, shown, Math.Max(share, Math.Min(1, (Blend - need) / (Blend - 1))));
            else
                chosen.Add(shown);
        }

        void Split(Key key, Shown? shown, double share)
        {
            for (var part = 0; part < 4; part++)
                Choose(new(key.Face, key.Level + 1, 2 * key.I + (part & 1), 2 * key.J + (part >> 1)), shown, share);
        }

        // The corners of a side of the cube lie farthest from its middle, and ground is at most as far from the sphere as it is high or low.
        bool Hides(Key key)
        {
            if (double.IsInfinity(_highest))
                return false;
            var middle = Direction(key, Edge / 2, Edge / 2);
            double reach = 0;
            for (var corner = 0; corner < 4; corner++)
            {
                var (cx, cy, cz) = Direction(key, (corner & 1) * Edge, (corner >> 1) * Edge);
                reach = Math.Max(reach, Away(cx - middle.X, cy - middle.Y, cz - middle.Z) * _radius);
            }
            var distance = Away(middle.X * _radius - x, middle.Y * _radius - y, middle.Z * _radius - z);
            return !Rises(distance - reach - _highest, _highest);
        }

        static double Away(double dx, double dy, double dz) => Math.Sqrt(dx * dx + dy * dy + dz * dz);

        double Distance(Patch patch)
        {
            double dx = patch.X - x, dy = patch.Y - y, dz = patch.Z - z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // Whether ground of this height shows from the window across a smooth planet as low as its lowest place.
        bool Rises(double distance, double height)
        {
            var low = _radius + _lowest;
            double eye = Math.Max(length + EyeMargin, low), top = Math.Max(_radius + height, low);
            return distance <= Math.Sqrt(eye * eye - low * low) + Math.Sqrt(top * top - low * low);
        }

        // Distance from the middle on the plane that touches the planet below the window, where the sheet is a disc.
        double Across(double px, double py, double pz)
        {
            var above = px * up.X + py * up.Y + pz * up.Z;
            if (above <= 0)
                return double.PositiveInfinity;
            var scale = _radius / above;
            double dx = px * scale - up.X * _radius, dy = py * scale - up.Y * _radius, dz = pz * scale - up.Z * _radius;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // The plane stretches lengths by less than the square of the radius over the height above the centre.
        bool Covered(Patch patch)
        {
            double above = (patch.X * up.X + patch.Y * up.Y + patch.Z * up.Z) / _radius;
            return above > .5 && Across(patch.X, patch.Y, patch.Z) + patch.Reach / (above * above) * 1.2 < inner;
        }

        void Add(Shown shown)
        {
            var patch = shown.Patch;
            var anchor = patch.Anchor;
            var (positions, normals) = Shape(shown);
            for (var index = 0; index < vertices.Length; index++)
            {
                var place = positions[index];
                double px = anchor.X + (double)place.X, py = anchor.Y + (double)place.Y, pz = anchor.Z + (double)place.Z;
                hidden[index] = Across(px, py, pz) < inner;
                vertices[index] = new(new((float)(px - origin.X), (float)(py - origin.Y), (float)(pz - origin.Z)), normals[index], patch.Materials[index]);
            }
            for (var row = 0; row < Edge; row++)
            for (var column = 0; column < Edge; column++)
            {
                var first = row * Side + column;
                // Cells at the edge of the sheet lie partly below it, so that no gap opens between the two.
                if (hidden[first] && hidden[first + 1] && hidden[first + Side] && hidden[first + Side + 1])
                    continue;
                var (a, b, c, d) = (vertices[first], vertices[first + 1], vertices[first + Side + 1], vertices[first + Side]);
                // The diagonal stays the same while the shape changes, or the ground would jump between the corners.
                if (patch.Second[row * Edge + column])
                    (a, b, c, d) = (b, c, d, a);
                triangles.Add(new(a, b, c));
                triangles.Add(new(a, c, d));
            }
            // A strip hangs down from every edge and closes the gap to a neighbour of another level.
            var depth = (float)(2 * (shown.Error + limit * Math.Max(inner, Distance(patch) + patch.Reach)) + 1);
            for (var step = 0; step < Edge; step++)
            {
                Strip(step + 1, step);
                Strip(Edge * Side + step, Edge * Side + step + 1);
                Strip(step * Side, (step + 1) * Side);
                Strip((step + 1) * Side + Edge, step * Side + Edge);
            }

            void Strip(int a, int b)
            {
                if (hidden[a] && hidden[b])
                    return;
                var (c, d) = (vertices[a], vertices[b]);
                var down = new Vector3((float)patch.X, (float)patch.Y, (float)patch.Z) * (float)(-depth / _radius);
                Quad(c, d, new(d.Position + down, d.Normal, d.Material), new(c.Position + down, c.Normal, c.Material));
            }
        }

        void Quad(in VolumeVertex a, in VolumeVertex b, in VolumeVertex c, in VolumeVertex d)
        {
            if (Vector3.DistanceSquared(a.Position, c.Position) <= Vector3.DistanceSquared(b.Position, d.Position))
            {
                triangles.Add(new(a, b, c));
                triangles.Add(new(a, c, d));
            }
            else
            {
                triangles.Add(new(a, b, d));
                triangles.Add(new(b, c, d));
            }
        }
    }

    // The patch on its way to the wider one. All corners move straight to their places on the triangles of the other.
    private static (Vector3[] Positions, Vector3[] Normals) Shape(Shown shown)
    {
        var patch = shown.Patch;
        if (shown is not { Share: > 0, Wider: { } wider })
            return (patch.Positions, patch.Normals);
        if (shown is { Positions: { } known, Normals: { } also })
            return (known, also);
        var (places, slopes) = Shape(wider);
        var (from, to) = (wider.Patch.Anchor, patch.Anchor);
        var move = new Vector3(from.X - to.X, from.Y - to.Y, from.Z - to.Z);
        var share = (float)shown.Share;
        var positions = new Vector3[Side * Side];
        var normals = new Vector3[Side * Side];
        for (var row = 0; row < Side; row++)
        for (var column = 0; column < Side; column++)
        {
            var index = row * Side + column;
            int x = (shown.Key.I & 1) * Edge + column, y = (shown.Key.J & 1) * Edge + row;
            // The two corners of the wider grid with this one in the middle between them. Inside of a cell they lie on its diagonal.
            var (first, last) = (y / 2 * Side + x / 2, (y + 1) / 2 * Side + (x + 1) / 2);
            if ((x & y & 1) != 0 && wider.Patch.Second[y / 2 * Edge + x / 2])
                (first, last) = (first + 1, last - 1);
            positions[index] = Vector3.Lerp(patch.Positions[index], (places[first] + places[last]) / 2 + move, share);
            normals[index] = Vector3.Normalize(Vector3.Lerp(patch.Normals[index], Vector3.Normalize(slopes[first] + slopes[last]), share));
        }
        return (shown.Positions, shown.Normals) = (positions, normals);
    }

    private Patch Read(Key key) => _patches.TryGetValue(key, out var patch) ? patch : _patches.GetOrAdd(key, Create(key));

    // Keeps the patches of the last windows. Another thread may need one that is dropped here and then computes it again.
    private void Forget(long use)
    {
        if (_patches.Count <= MostPatches)
            return;
        foreach (var (key, _) in _patches.OrderBy(static pair => Volatile.Read(ref pair.Value.Used)).Take(_patches.Count - MostPatches * 3 / 4))
            if (_patches.TryGetValue(key, out var patch) && Volatile.Read(ref patch.Used) < use)
                _patches.TryRemove(key, out _);
    }

    private Patch Create(Key key)
    {
        // One row more on each side for the slopes at the edge.
        var heights = new double[Samples * Samples];
        var directions = new (double X, double Y, double Z)[Samples * Samples];
        for (var row = 0; row < Samples; row++)
        for (var column = 0; column < Samples; column++)
        {
            var index = row * Samples + column;
            var (x, y, z) = directions[index] = Direction(key, column - 1, row - 1);
            var vertex = new LatticeCoordinate((long)Math.Round(x * _radius), (long)Math.Round(y * _radius), (long)Math.Round(z * _radius));
            heights[index] = _density?.SampleDistantElevation(vertex) ?? _geology!.SampleLandform(vertex).Elevation / (double)PlanetDensityField.UnitsPerCell;
        }

        var middle = At(Samples / 2 * Samples + Samples / 2);
        var anchor = new LatticeCoordinate((long)Math.Round(middle.X), (long)Math.Round(middle.Y), (long)Math.Round(middle.Z));
        var positions = new Vector3[Side * Side];
        var normals = new Vector3[Side * Side];
        var materials = new ushort[Side * Side];
        double reach = 0, highest = double.NegativeInfinity, error = 0;
        for (var row = 0; row < Side; row++)
        for (var column = 0; column < Side; column++)
        {
            var at = (row + 1) * Samples + column + 1;
            var index = row * Side + column;
            var place = At(at);
            double dx = place.X - middle.X, dy = place.Y - middle.Y, dz = place.Z - middle.Z;
            reach = Math.Max(reach, Math.Sqrt(dx * dx + dy * dy + dz * dz));
            highest = Math.Max(highest, heights[at]);
            positions[index] = new((float)(place.X - anchor.X), (float)(place.Y - anchor.Y), (float)(place.Z - anchor.Z));
            var (left, right, below, above) = (At(at - 1), At(at + 1), At(at - Samples), At(at + Samples));
            var along = new Vector3((float)(right.X - left.X), (float)(right.Y - left.Y), (float)(right.Z - left.Z));
            var across = new Vector3((float)(above.X - below.X), (float)(above.Y - below.Y), (float)(above.Z - below.Z));
            normals[index] = Vector3.Normalize(Vector3.Cross(along, across));
            // A deposit of a few cells would color a whole coarse triangle.
            var ground = new LatticeCoordinate((long)Math.Round(place.X - directions[at].X), (long)Math.Round(place.Y - directions[at].Y), (long)Math.Round(place.Z - directions[at].Z));
            materials[index] = _density?.SampleRock(ground) ?? _source.SampleMaterial(ground);
            // A grid of twice the width would be this far off. Rough ground halves the error with the width.
            error = Math.Max(error, Math.Abs(heights[at] - (heights[at - 1] + heights[at + 1]) / 2));
            error = Math.Max(error, Math.Abs(heights[at] - (heights[at - Samples] + heights[at + Samples]) / 2));
        }
        // The shorter diagonal follows ridges and valleys more closely. Where the diagonal of a wider cell runs, this patch keeps it,
        // so that it can take the shape of the wider one.
        var second = new bool[Edge * Edge];
        var wide = key.Level > CoarsestLevel ? Read(new(key.Face, key.Level - 1, key.I >> 1, key.J >> 1)).Second : null;
        for (var row = 0; row < Edge; row++)
        for (var column = 0; column < Edge; column++)
        {
            var first = row * Side + column;
            var own = Vector3.DistanceSquared(positions[first], positions[first + Side + 1]) > Vector3.DistanceSquared(positions[first + 1], positions[first + Side]);
            var below = wide is not null && wide[((key.J & 1) * Edge + row) / 2 * Edge + ((key.I & 1) * Edge + column) / 2];
            second[row * Edge + column] = wide is not null && ((row ^ column) & 1) == (below ? 1 : 0) ? below : own;
        }
        var cell = Width(key.Level) / Edge;
        return new(anchor, positions, normals, materials, second, middle.X, middle.Y, middle.Z, reach, highest, error / 2 + cell * cell / (8 * _radius));

        (double X, double Y, double Z) At(int index)
        {
            var (x, y, z) = directions[index];
            var distance = _radius + heights[index];
            return (x * distance, y * distance, z * distance);
        }
    }

    // Seen from outside, columns run to the right and rows upwards on every side of the cube.
    private static (double X, double Y, double Z) Direction(Key key, int column, int row)
    {
        var scale = 2d / ((long)Edge << key.Level);
        // The tangent makes the cells of a side almost equally wide.
        double u = Math.Tan(((key.I * (long)Edge + column) * scale - 1) * (Math.PI / 4)), v = Math.Tan(((key.J * (long)Edge + row) * scale - 1) * (Math.PI / 4));
        var size = 1 / Math.Sqrt(1 + u * u + v * v);
        (u, v) = (u * size, v * size);
        return key.Face switch
        {
            0 => (size, u, v), 1 => (-size, v, u), 2 => (v, size, u), 3 => (u, -size, v), 4 => (u, v, size), _ => (v, u, -size),
        };
    }
}

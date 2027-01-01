using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Voxels;

/// <summary>
/// Solids that add rock to a density field or remove ground from it. Each has the exact distance to its surface, which joins the
/// density with a smooth minimum. It changes no vertex beyond a fixed distance. Every step uses binary64 additions, multiplications,
/// divisions and square roots in a fixed order and rounds to density units after each shape, so a vertex alone and a row agree.
/// </summary>
internal sealed class PlanetSolidShapes
{
    private const double Units = PlanetDensityField.UnitsPerCell;
    private readonly Solid[] _solids;
    // By the place of the solid, and by the direction to it for a ray from the planet centre.
    private readonly PlanetShapeIndex _places, _directions;
    private readonly double _radius;

    private readonly record struct Solid(PlanetShapeKind Kind, bool Adds, double Ax, double Ay, double Az, double Bx, double By, double Bz,
        double Cx, double Cy, double Cz, double First, double Second, double Third, double Blend, double Inverse,
        double X, double Y, double Z, double Around)
    {
        internal double End => 2 * Blend + 4;

        internal double Distance(double x, double y, double z) => Distance(Vector256.Create(x), Vector256.Create(y), Vector256.Create(z))[0];

        /// <summary>Distances to the surface, negative inside. They change by at most the way.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Vector256<double> Distance(Vector256<double> x, Vector256<double> y, Vector256<double> z)
        {
            var (zero, one) = (Vector256<double>.Zero, Vector256<double>.One);
            var (px, py, pz) = (x - Vector256.Create(Ax), y - Vector256.Create(Ay), z - Vector256.Create(Az));
            switch (Kind)
            {
                case PlanetShapeKind.Sphere:
                    return Vector256.Sqrt(px * px + py * py + pz * pz) - Vector256.Create(First);
                case PlanetShapeKind.Capsule:
                {
                    var along = Vector256.Min(Vector256.Max((px * Bx + py * By + pz * Bz) * Inverse, zero), one);
                    (px, py, pz) = (px - along * Bx, py - along * By, pz - along * Bz);
                    return Vector256.Sqrt(px * px + py * py + pz * pz) - Vector256.Create(First);
                }
                case PlanetShapeKind.Box:
                {
                    // The third side is across the other two.
                    double sx = By * Cz - Bz * Cy, sy = Bz * Cx - Bx * Cz, sz = Bx * Cy - By * Cx;
                    var a = Vector256.Abs(px * Bx + py * By + pz * Bz) - Vector256.Create(First);
                    var b = Vector256.Abs(px * Cx + py * Cy + pz * Cz) - Vector256.Create(Second);
                    var c = Vector256.Abs(px * sx + py * sy + pz * sz) - Vector256.Create(Third);
                    var (oa, ob, oc) = (Vector256.Max(a, zero), Vector256.Max(b, zero), Vector256.Max(c, zero));
                    return Vector256.Sqrt(oa * oa + ob * ob + oc * oc) + Vector256.Min(Vector256.Max(a, Vector256.Max(b, c)), zero);
                }
                case PlanetShapeKind.Cone:
                {
                    // In the plane through the axis, with the way along it as a part of its length.
                    var (first, second, half) = (Vector256.Create(First), Vector256.Create(Second), Vector256.Create(.5));
                    var square = Bx * Bx + By * By + Bz * Bz;
                    var along = (px * Bx + py * By + pz * Bz) * Inverse;
                    var across = Vector256.Sqrt(Vector256.Max(zero, px * px + py * py + pz * pz - along * along * square));
                    var change = Second - First;
                    var overEnd = Vector256.Max(zero, across - Vector256.ConditionalSelect(Vector256.LessThan(along, half), first, second));
                    var behind = Vector256.Abs(along - half) - half;
                    var part = Vector256.Min(Vector256.Max(((across - first) * change + along * square) / Vector256.Create(change * change + square), zero), one);
                    var (side, rest) = (across - first - part * change, along - part);
                    var nearest = Vector256.Sqrt(Vector256.Min(overEnd * overEnd + behind * behind * square, side * side + rest * rest * square));
                    return Vector256.ConditionalSelect(Vector256.LessThan(side, zero) & Vector256.LessThan(behind, zero), -nearest, nearest);
                }
                default:
                {
                    var height = px * Bx + py * By + pz * Bz;
                    var across = Vector256.Sqrt(Vector256.Max(zero, px * px + py * py + pz * pz - height * height)) - Vector256.Create(First);
                    return Vector256.Sqrt(across * across + height * height) - Vector256.Create(Second);
                }
            }
        }
    }

    private PlanetSolidShapes(PlanetShape[] shapes, double radiusCells)
    {
        _radius = radiusCells;
        _solids = new Solid[shapes.Length];
        var places = new (double, double, double, double)[shapes.Length];
        var directions = new (double, double, double, double)[shapes.Length];
        (Lowest, Highest) = (double.MaxValue, double.MinValue);
        for (var index = 0; index < shapes.Length; index++)
        {
            var shape = shapes[index];
            var (center, b) = (shape.Center, shape.B);
            var inverse = 0d;
            if (shape.Kind is PlanetShapeKind.Capsule or PlanetShapeKind.Cone)
            {
                b = new(b.X - shape.A.X, b.Y - shape.A.Y, b.Z - shape.A.Z);
                var square = b.X * b.X + b.Y * b.Y + b.Z * b.Z;
                inverse = square == 0 ? 0 : 1 / square;
            }
            var around = shape.Radius;
            var reach = around + shape.FadeEnd;
            _solids[index] = new(shape.Kind, shape.Adds, shape.A.X, shape.A.Y, shape.A.Z, b.X, b.Y, b.Z, shape.C.X, shape.C.Y, shape.C.Z,
                shape.First, shape.Second, shape.Third, shape.Blend, inverse, center.X, center.Y, center.Z, around);
            var length = Math.Sqrt(center.X * center.X + center.Y * center.Y + center.Z * center.Z);
            if (length - reach < radiusCells * .5 || length + reach > radiusCells * 1.5)
                throw new ArgumentException($"Shape {shape.Id} is too far from the surface of the planet.");
            places[index] = (center.X, center.Y, center.Z, reach);
            var wide = radiusCells / length;
            // The sphere seen from the centre, and a cell for rounding.
            directions[index] = (center.X * wide, center.Y * wide, center.Z * wide, reach * radiusCells / (length - reach) + 1);
            if (shape.Adds)
                Highest = Math.Max(Highest, length + around - radiusCells);
            else
                Lowest = Math.Min(Lowest, length - around - radiusCells);
        }
        _places = new(places);
        _directions = new(directions);
        // A smooth join moves the surface by up to a quarter of its width, each on top of the ones before.
        AddedJoin = _places.MostTogether(index => _solids[index].Adds ? _solids[index].Blend * .25 : 0) + 1;
        RemovedJoin = _places.MostTogether(index => _solids[index].Adds ? 0 : _solids[index].Blend * .25) + 1;
    }

    internal static PlanetSolidShapes? Create(IEnumerable<PlanetShape> shapes, double radiusCells)
    {
        var solids = shapes.Where(static shape => !shape.IsGround).ToArray();
        return solids.Length == 0 ? null : new(solids, radiusCells);
    }

    /// <summary>Extreme heights of removed and of added solids above the sea level, without the joins.</summary>
    internal double Lowest { get; }
    internal double Highest { get; }
    internal double AddedJoin { get; }
    internal double RemovedJoin { get; }

    // Equal to the smaller value where both are farther apart than the width.
    private static double SmoothMinimum(double a, double b, double width)
    {
        var apart = Math.Abs(a - b);
        if (apart >= width)
            return Math.Min(a, b);
        var rest = width - apart;
        return Math.Min(a, b) - rest * rest / (4 * width);
    }

    // Adding 1.5 * 2^52 puts a whole number into the low bits of a double and rounds others to even. Near a planet of the
    // largest landscape a density stays far below the 2^51 that this allows.
    private const double Whole = 6755399441055744;
    private const long WholeBits = 0x4338_0000_0000_0000;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<long> Join(in Solid solid, Vector256<long> density, Vector256<double> distance)
    {
        // Removing ground is adding air.
        var sign = Vector256.Create(solid.Adds ? 1 / Units : -1 / Units);
        var ground = ((density + Vector256.Create(WholeBits)).AsDouble() - Vector256.Create(Whole)) * sign;
        var (end, blend) = (Vector256.Create(solid.End), Vector256.Create(solid.Blend));
        var joins = Vector256.LessThan(distance, end) & Vector256.LessThan(distance - ground, blend);
        if (joins == Vector256<double>.Zero)
            return density;
        // The smaller of both values, less where they are closer than the width.
        var least = Vector256.Min(ground, distance);
        var rest = blend - Vector256.Abs(ground - distance);
        var close = Vector256.GreaterThan(rest, Vector256<double>.Zero);
        var joined = close == Vector256<double>.Zero ? least : Vector256.ConditionalSelect(close, least - rest * rest / (4 * blend), least);
        var half = end * .5;
        // Farther out both values are positive or the smaller one is the ground, so the fade moves no surface.
        var far = Vector256.GreaterThan(distance, half);
        if (far != Vector256<double>.Zero)
        {
            var share = (end - distance) / half;
            var faded = ground + (joined - ground) * (share * share * (Vector256.Create(3d) - 2 * share));
            joined = Vector256.ConditionalSelect(far, faded, joined);
        }
        var units = (joined * (sign * (Units * Units)) + Vector256.Create(Whole)).AsInt64() - Vector256.Create(WholeBits);
        return Vector256.ConditionalSelect(joins.AsInt64(), units, density);
    }

    internal long Apply(LatticeCoordinate vertex, long density)
    {
        foreach (var index in _places.At(vertex.X, vertex.Y, vertex.Z))
        {
            ref readonly var solid = ref _solids[index];
            density = Join(solid, Vector256.Create(density), solid.Distance(Vector256.Create((double)vertex.X), Vector256.Create((double)vertex.Y), Vector256.Create((double)vertex.Z)))[0];
        }
        return density;
    }

    // The solids that can change a vertex of an inclusive box of up to 64 cells.
    private int Find(LatticeCoordinate minimum, int edge, Span<int> found) => _places.Find(minimum, edge, found);

    /// <summary>A solid near a brick, with a bit for each of the 64 blocks of eight cells that it can reach.</summary>
    internal readonly record struct Nearby(int Index, ulong Blocks);

    /// <summary>The solids that can change a vertex of a brick.</summary>
    internal int Find(LatticeCoordinate brick, Span<Nearby> nearby)
    {
        const double half = Block * .5, around = half * 1.7321;
        Span<int> found = stackalloc int[PlanetShapeRecipe.MaximumNearbyShapes];
        var count = 0;
        foreach (var index in found[..Find(brick, PlanetDescriptor.BrickEdge, found)])
        {
            ref readonly var solid = ref _solids[index];
            var limit = Vector256.Create(solid.End + around);
            var x = Vector256.Create(brick.X + half) + Vector256.Create(0d, Block, 2 * Block, 3 * Block);
            var blocks = 0UL;
            for (var block = 0; block < 16; block++)
            {
                var distance = solid.Distance(x, Vector256.Create(brick.Y + Block * (block & 3) + half), Vector256.Create(brick.Z + Block * (block >> 2) + half));
                blocks |= (ulong)Vector256.LessThan(distance, limit).ExtractMostSignificantBits() << (4 * block);
            }
            if (blocks != 0)
                nearby[count++] = new(index, blocks);
        }
        return count;
    }

    private const int Block = 8;

    /// <summary>The same values as <see cref="Apply(LatticeCoordinate, long)"/> for a part of a row of a brick.</summary>
    /// <param name="row">The first vertex of the whole row.</param>
    /// <param name="start">Place of the first value in the row, a multiple of eight.</param>
    internal void Apply(ReadOnlySpan<Nearby> nearby, LatticeCoordinate brick, LatticeCoordinate row, int start, Span<long> values)
    {
        // The last vertices of a brick count to the block before them.
        var line = 4 * (Math.Min((int)(row.Y - brick.Y) / Block, 3) + 4 * Math.Min((int)(row.Z - brick.Z) / Block, 3));
        var (y, z) = (Vector256.Create((double)row.Y), Vector256.Create((double)row.Z));
        foreach (var (index, blocks) in nearby)
        {
            ref readonly var solid = ref _solids[index];
            var reached = (int)(blocks >> line) & 15;
            for (var column = start / Block; column < 4 && (column * Block - start) < values.Length; column++)
            {
                if ((reached & 1 << column) == 0)
                    continue;
                var first = column * Block - start;
                var block = values.Slice(first, Math.Min(column == 3 ? Block + 1 : Block, values.Length - first));
                for (var at = 0; at < block.Length; at += 4)
                {
                    var x = Vector256.Create((double)(row.X + start + first + at)) + Vector256.Create(0d, 1, 2, 3);
                    if (block.Length - at >= 4)
                    {
                        Join(solid, Vector256.Create<long>(block.Slice(at, 4)), solid.Distance(x, y, z)).CopyTo(block[at..]);
                        continue;
                    }
                    // The same value in all lanes of a vertex alone.
                    for (; at < block.Length; at++)
                        block[at] = Join(solid, Vector256.Create(block[at]), solid.Distance(Vector256.Create((double)(row.X + start + first + at)), y, z))[0];
                }
            }
        }
    }

    /// <summary>Widens the bounds of the density in an inclusive box so that they hold with the solids.</summary>
    internal void Bound(LatticeCoordinate minimum, LatticeCoordinate maximum, ref long low, ref long high)
    {
        Span<int> found = stackalloc int[PlanetShapeRecipe.MaximumNearbyShapes];
        var edge = (int)Math.Max(maximum.X - minimum.X, Math.Max(maximum.Y - minimum.Y, maximum.Z - minimum.Z));
        double x = (minimum.X + maximum.X) * .5, y = (minimum.Y + maximum.Y) * .5, z = (minimum.Z + maximum.Z) * .5;
        double wx = maximum.X - x, wy = maximum.Y - y, wz = maximum.Z - z;
        var around = Math.Sqrt(wx * wx + wy * wy + wz * wz);
        foreach (var index in found[..Find(minimum, edge, found)])
        {
            ref readonly var solid = ref _solids[index];
            var distance = solid.Distance(x, y, z);
            double near = distance - around, far = distance + around;
            if (near >= solid.End)
                continue;
            var (least, most) = solid.Adds ? (low, high) : (-high, -low);
            // The join grows with both values. Where it fades, it lies between the ground and the whole join.
            var joined = (long)Math.Floor(SmoothMinimum(least / Units, near, solid.Blend) * Units) - 1;
            if (far <= solid.End * .5)
                most = Math.Min(most, (long)Math.Ceiling(SmoothMinimum(most / Units, far, solid.Blend) * Units) + 1);
            least = Math.Min(least, joined);
            (low, high) = solid.Adds ? (least, most) : (-most, -least);
        }
    }

    /// <summary>Height of the outermost ground on the ray from the planet centre through a vertex, above the sea level.</summary>
    /// <param name="ground">Height without the solids.</param>
    internal double Top(LatticeCoordinate vertex, double ground)
    {
        double x = vertex.X, y = vertex.Y, z = vertex.Z;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (length == 0)
            return ground;
        (x, y, z) = (x / length, y / length, z / length);
        var nearby = _directions.At(x * _radius, y * _radius, z * _radius);
        if (nearby.IsEmpty)
            return ground;
        var at = _radius + ground;
        foreach (var index in nearby)
        {
            ref readonly var solid = ref _solids[index];
            if (solid.Adds)
                at = Math.Max(at, x * solid.X + y * solid.Y + z * solid.Z + solid.Around);
        }
        at += AddedJoin;
        // The density changes by at most the way, so a step of its size never passes the surface.
        for (var step = 0; step < 128; step++)
        {
            var density = at - _radius - ground;
            foreach (var index in nearby)
            {
                ref readonly var solid = ref _solids[index];
                // Beyond its end a solid moves no surface, but the step must not pass it.
                var distance = solid.Distance(x * at, y * at, z * at);
                density = solid.Adds ? SmoothMinimum(density, distance, solid.Blend) : -SmoothMinimum(-density, distance, solid.Blend);
            }
            if (density < 1 / Units)
                break;
            at -= density;
        }
        return at - _radius;
    }
}

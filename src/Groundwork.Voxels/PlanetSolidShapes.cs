using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Voxels;

/// <summary>
/// Solids that add rock to a density field or remove ground from it. Each has the exact distance to its surface, which joins the
/// density with a smooth minimum. It changes no vertex beyond a fixed distance. Every step uses additions, multiplications and square
/// roots in a fixed order and rounds to density units after each shape, so a vertex alone and a row agree. Places are relative to
/// the solid in binary32, which is exact for the lattice and off by less than a tenth of a density unit for the distance.
/// </summary>
internal sealed class PlanetSolidShapes
{
    private const double Units = PlanetDensityField.UnitsPerCell;
    private readonly Solid[] _solids;
    // By the place of the solid, and by the direction to it for a ray from the planet centre.
    private readonly PlanetShapeIndex _places, _directions;
    private readonly double _radius;

    private readonly struct Solid
    {
        internal readonly PlanetShapeKind Kind;
        internal readonly bool Adds;
        internal readonly double X, Y, Z, Around, Blend, End;
        internal readonly Joint Joint;
        // Places are relative to a lattice vertex beside the first point. Step is B per length, or the third side of a box.
        private readonly double _originX, _originY, _originZ;
        internal readonly float Ax, Ay, Az, Bx, By, Bz, Cx, Cy, Cz, StepX, StepY, StepZ, First, Second, Third, Axis, Slant;

        /// <param name="later">Widest join of the solids around this one that apply after it.</param>
        internal Solid(PlanetShape shape, double later)
        {
            var (a, b, c) = (shape.A, shape.B, shape.C);
            (Kind, Adds, Around, Blend, End, Joint) = (shape.Kind, shape.Adds, shape.Radius, shape.Blend, Math.Max(shape.FadeEnd, later + PlanetShape.FadeCells), new(shape, later));
            (X, Y, Z) = (shape.Center.X, shape.Center.Y, shape.Center.Z);
            (_originX, _originY, _originZ) = (Math.Floor(a.X), Math.Floor(a.Y), Math.Floor(a.Z));
            (Ax, Ay, Az) = ((float)(a.X - _originX), (float)(a.Y - _originY), (float)(a.Z - _originZ));
            if (Kind is PlanetShapeKind.Capsule or PlanetShapeKind.Cone)
            {
                b = new(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
                var square = b.X * b.X + b.Y * b.Y + b.Z * b.Z;
                var inverse = square == 0 ? 0 : 1 / square;
                (StepX, StepY, StepZ) = ((float)(b.X * inverse), (float)(b.Y * inverse), (float)(b.Z * inverse));
                var change = shape.Second - shape.First;
                (Axis, Slant) = ((float)square, Kind == PlanetShapeKind.Cone ? (float)(1 / (change * change + square)) : 0);
            }
            else if (Kind == PlanetShapeKind.Box)
                (StepX, StepY, StepZ) = ((float)(b.Y * c.Z - b.Z * c.Y), (float)(b.Z * c.X - b.X * c.Z), (float)(b.X * c.Y - b.Y * c.X));
            (Bx, By, Bz, Cx, Cy, Cz) = ((float)b.X, (float)b.Y, (float)b.Z, (float)c.X, (float)c.Y, (float)c.Z);
            (First, Second, Third) = ((float)shape.First, (float)shape.Second, (float)shape.Third);
        }

        /// <summary>A place relative to the solid. Exact for a lattice vertex.</summary>
        internal float AlongX(double x) => (float)(x - _originX);
        internal float AlongY(double y) => (float)(y - _originY) - Ay;
        internal float AlongZ(double z) => (float)(z - _originZ) - Az;

        /// <summary>Distance to the surface, negative inside. It changes by at most the way, apart from <see cref="Slack"/>.</summary>
        internal double Distance(double x, double y, double z) => Distance(Vector256.Create(AlongX(x)), y, z)[0];

        /// <param name="x">Places from <see cref="AlongX"/>.</param>
        internal Vector256<float> Distance(Vector256<float> x, double y, double z) => Kind switch
        {
            PlanetShapeKind.Sphere => new SphereRow(this, AlongY(y), AlongZ(z)).Distance(x),
            PlanetShapeKind.Capsule => new CapsuleRow(this, AlongY(y), AlongZ(z)).Distance(x),
            PlanetShapeKind.Box => new BoxRow(this, AlongY(y), AlongZ(z)).Distance(x),
            PlanetShapeKind.Cone => new ConeRow(this, AlongY(y), AlongZ(z)).Distance(x),
            _ => new RingRow(this, AlongY(y), AlongZ(z)).Distance(x),
        };
    }

    // Covers the rounding of distances.
    private const double Slack = .01;

    // One solid seen from a row of vertices, with everything that does not change along the row.
    private interface IRow
    {
        Vector256<float> Distance(Vector256<float> x);
    }

    private readonly struct SphereRow(in Solid solid, float y, float z) : IRow
    {
        private readonly float _x = solid.Ax, _square = y * y + z * z, _radius = solid.First;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Distance(Vector256<float> x)
        {
            var px = x - Vector256.Create(_x);
            return Vector256.Sqrt(px * px + Vector256.Create(_square)) - Vector256.Create(_radius);
        }
    }

    private readonly struct CapsuleRow(in Solid solid, float y, float z) : IRow
    {
        private readonly float _x = solid.Ax, _y = y, _z = z, _bx = solid.Bx, _by = solid.By, _bz = solid.Bz, _step = solid.StepX,
            _along = y * solid.StepY + z * solid.StepZ, _radius = solid.First;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Distance(Vector256<float> x)
        {
            var px = x - Vector256.Create(_x);
            var along = Vector256.MinNative(Vector256.MaxNative(px * _step + Vector256.Create(_along), Vector256<float>.Zero), Vector256<float>.One);
            var (qx, qy, qz) = (px - along * _bx, Vector256.Create(_y) - along * _by, Vector256.Create(_z) - along * _bz);
            return Vector256.Sqrt(qx * qx + qy * qy + qz * qz) - Vector256.Create(_radius);
        }
    }

    private readonly struct BoxRow(in Solid solid, float y, float z) : IRow
    {
        private readonly float _x = solid.Ax, _bx = solid.Bx, _cx = solid.Cx, _sx = solid.StepX, _b = y * solid.By + z * solid.Bz,
            _c = y * solid.Cy + z * solid.Cz, _s = y * solid.StepY + z * solid.StepZ, _first = solid.First, _second = solid.Second, _third = solid.Third;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Distance(Vector256<float> x)
        {
            var zero = Vector256<float>.Zero;
            var px = x - Vector256.Create(_x);
            var a = Vector256.Abs(px * _bx + Vector256.Create(_b)) - Vector256.Create(_first);
            var b = Vector256.Abs(px * _cx + Vector256.Create(_c)) - Vector256.Create(_second);
            var c = Vector256.Abs(px * _sx + Vector256.Create(_s)) - Vector256.Create(_third);
            var (oa, ob, oc) = (Vector256.MaxNative(a, zero), Vector256.MaxNative(b, zero), Vector256.MaxNative(c, zero));
            return Vector256.Sqrt(oa * oa + ob * ob + oc * oc) + Vector256.MinNative(Vector256.MaxNative(a, Vector256.MaxNative(b, c)), zero);
        }
    }

    private readonly struct ConeRow(in Solid solid, float y, float z) : IRow
    {
        private readonly float _x = solid.Ax, _y = y, _z = z, _bx = solid.Bx, _by = solid.By, _bz = solid.Bz, _step = solid.StepX,
            _along = y * solid.StepY + z * solid.StepZ, _axis = solid.Axis, _first = solid.First, _second = solid.Second,
            _change = solid.Second - solid.First, _slant = solid.Slant;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Distance(Vector256<float> x)
        {
            // In the plane through the axis, with the way along it as a part of its length.
            var (zero, one, half) = (Vector256<float>.Zero, Vector256<float>.One, Vector256.Create(.5f));
            var (first, axis) = (Vector256.Create(_first), Vector256.Create(_axis));
            var px = x - Vector256.Create(_x);
            var along = px * _step + Vector256.Create(_along);
            var (qx, qy, qz) = (px - along * _bx, Vector256.Create(_y) - along * _by, Vector256.Create(_z) - along * _bz);
            var across = Vector256.Sqrt(qx * qx + qy * qy + qz * qz);
            var overEnd = Vector256.MaxNative(zero, across - Vector256.ConditionalSelect(Vector256.LessThan(along, half), first, Vector256.Create(_second)));
            var behind = Vector256.Abs(along - half) - half;
            var part = Vector256.MinNative(Vector256.MaxNative(((across - first) * _change + along * axis) * _slant, zero), one);
            var (side, rest) = (across - first - part * _change, along - part);
            var nearest = Vector256.Sqrt(Vector256.MinNative(overEnd * overEnd + behind * behind * axis, side * side + rest * rest * axis));
            return Vector256.ConditionalSelect(Vector256.LessThan(side, zero) & Vector256.LessThan(behind, zero), -nearest, nearest);
        }
    }

    private readonly struct RingRow(in Solid solid, float y, float z) : IRow
    {
        private readonly float _x = solid.Ax, _y = y, _z = z, _bx = solid.Bx, _by = solid.By, _bz = solid.Bz,
            _height = y * solid.By + z * solid.Bz, _radius = solid.First, _thickness = solid.Second;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Distance(Vector256<float> x)
        {
            var px = x - Vector256.Create(_x);
            var height = px * _bx + Vector256.Create(_height);
            var (qx, qy, qz) = (px - height * _bx, Vector256.Create(_y) - height * _by, Vector256.Create(_z) - height * _bz);
            var across = Vector256.Sqrt(qx * qx + qy * qy + qz * qz) - Vector256.Create(_radius);
            return Vector256.Sqrt(across * across + height * height) - Vector256.Create(_thickness);
        }
    }

    private PlanetSolidShapes(PlanetShape[] shapes, double radiusCells)
    {
        _radius = radiusCells;
        _solids = new Solid[shapes.Length];
        var places = new (double, double, double, double)[shapes.Length];
        var directions = new (double, double, double, double)[shapes.Length];
        var later = WidestLater(shapes);
        (Lowest, Highest) = (double.MaxValue, double.MinValue);
        for (var index = 0; index < shapes.Length; index++)
        {
            var shape = shapes[index];
            var center = shape.Center;
            var around = shape.Radius;
            _solids[index] = new(shape, later[index]);
            var reach = around + _solids[index].End;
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

    private static double[] WidestLater(PlanetShape[] shapes)
    {
        var widest = new double[shapes.Length];
        // A narrow join needs no more than every solid has.
        if (shapes.Max(static shape => shape.Blend) <= PlanetShape.EdgeCells)
            return widest;
        var index = new PlanetShapeIndex([.. shapes.Select(static shape => (shape.Center.X, shape.Center.Y, shape.Center.Z, shape.Radius))]);
        for (var first = 0; first < shapes.Length; first++)
            foreach (var other in index.Near(first, 2 * PlanetShape.MaximumBlendCells))
                if (other > first)
                    widest[first] = Math.Max(widest[first], shapes[other].Blend);
        return widest;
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

    /// <summary>The smooth minimum of ground and solid. Removing ground is adding air.</summary>
    private readonly struct Joint(PlanetShape shape, double later)
    {
        // This deep inside of ground or a solid the exact density decides nothing, also not for the joins that follow. Ground there
        // stays as it is, and a solid has this density.
        internal readonly float Deep = (float)Math.Max(4, later);
        // A join lowers a value by at most a quarter of its width. Where ground and solid are both farther away than this, there is
        // air before and after, so the ground stays as it is.
        internal readonly float Open = (float)Math.Max(shape.Blend * .25 + PlanetShape.EdgeCells, later);

        private const float WholeFloat = 12582912;
        private const int WholeFloatBits = 0x4B40_0000;
        private readonly float _sign = (shape.Adds ? 1 : -1) / (float)Units, _units = (shape.Adds ? 1 : -1) * (float)Units,
            _end = (float)Math.Max(shape.FadeEnd, later + PlanetShape.FadeCells), _blend = (float)shape.Blend, _width = shape.Blend > 0 ? (float)(1 / (4 * shape.Blend)) : 0,
            _outer = 1 / (float)PlanetShape.FadeCells;

        /// <summary>The density of eight vertices in cells. It is exact wherever a solid can change it.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Vector256<float> Ground(Vector256<long> low, Vector256<long> high)
        {
            var (bits, whole) = (Vector256.Create(WholeBits), Vector256.Create(Whole));
            return Vector256.Narrow((low + bits).AsDouble() - whole, (high + bits).AsDouble() - whole) * _sign;
        }

        /// <summary>Whether the solid leaves ground of these values alone.</summary>
        /// <param name="near">Whether the distance can be less than <see cref="Open"/>.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Leaves(Vector256<float> ground, bool near)
        {
            var joins = Vector256.LessThan(Vector256.Create(-Deep), ground);
            if (!near)
                joins &= Vector256.LessThan(ground, Vector256.Create(Open));
            return joins == Vector256<float>.Zero;
        }

        /// <returns>The changed densities in units, and which of them changed.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal (Vector256<int> Units, Vector256<int> Joins) Join(Vector256<float> ground, Vector256<float> distance)
        {
            var (end, blend, deep) = (Vector256.Create(_end), Vector256.Create(_blend), Vector256.Create(-Deep));
            distance = Vector256.MaxNative(distance, deep);
            var apart = distance - ground;
            var joins = Vector256.LessThan(distance, end) & Vector256.LessThan(apart, blend) & Vector256.LessThan(deep, ground) &
                Vector256.LessThan(Vector256.MinNative(distance, ground), Vector256.Create(Open));
            // The smaller of both values, less where they are closer than the width.
            var rest = Vector256.MaxNative(blend - Vector256.Abs(apart), Vector256<float>.Zero);
            var joined = Vector256.MinNative(ground, distance) - rest * rest * _width;
            // Farther out both values are positive or the smaller one is the ground, so the fade moves no surface.
            var share = Vector256.MinNative((end - distance) * _outer, Vector256<float>.One);
            share = share * share * (Vector256.Create(3f) - (share + share));
            joined = ground * (Vector256<float>.One - share) + joined * share;
            return ((joined * _units + Vector256.Create(WholeFloat)).AsInt32() - Vector256.Create(WholeFloatBits), joins.AsInt32());
        }
    }

    internal long Apply(LatticeCoordinate vertex, long density)
    {
        foreach (var index in _places.At(vertex.X, vertex.Y, vertex.Z))
        {
            ref readonly var solid = ref _solids[index];
            var (joint, all) = (solid.Joint, Vector256.Create(density));
            var (units, joins) = joint.Join(joint.Ground(all, all), solid.Distance(Vector256.Create(solid.AlongX(vertex.X)), vertex.Y, vertex.Z));
            if (joins[0] != 0)
                density = units[0];
        }
        return density;
    }

    // The solids that can change a vertex of an inclusive box of up to 64 cells.
    private int Find(LatticeCoordinate minimum, int edge, Span<int> found) => _places.Find(minimum, edge, found);

    /// <summary>A solid near a brick. For each bar of 8 x 4 x 4 cells a bit says whether the solid can change it, and another
    /// whether its surface is close.</summary>
    internal struct Nearby
    {
        internal int Index;
        internal Bars Reached, Near;
    }

    /// <summary>Four bits for the bars of each line along X, by Y and Z.</summary>
    [InlineArray(Lines * Lines)]
    internal struct Bars
    {
        private byte _first;
    }

    /// <summary>The solids that can change a vertex of a brick.</summary>
    internal int Find(LatticeCoordinate brick, Span<Nearby> nearby)
    {
        // From the middle to the corner of a bar.
        const double around = 4.899 + Slack;
        Span<int> found = stackalloc int[PlanetShapeRecipe.MaximumNearbyShapes];
        var count = 0;
        foreach (var index in found[..Find(brick, PlanetDescriptor.BrickEdge, found)])
        {
            ref readonly var solid = ref _solids[index];
            ref var entry = ref nearby[count];
            entry.Index = index;
            var (end, open) = (Vector256.Create((float)(solid.End + around)), Vector256.Create((float)(solid.Joint.Open + around)));
            var x = Vector256.Create(solid.AlongX(brick.X + Block * .5)) + Vector256.Create(0f, Block, 2 * Block, 3 * Block, 0, 0, 0, 0);
            var any = 0;
            for (var line = 0; line < Lines * Lines; line++)
            {
                var distance = solid.Distance(x, brick.Y + Bar * (line % Lines) + Bar * .5, brick.Z + Bar * (line / Lines) + Bar * .5);
                var reached = (int)Vector256.LessThan(distance, end).ExtractMostSignificantBits() & 15;
                any |= reached;
                entry.Reached[line] = (byte)reached;
                entry.Near[line] = (byte)(Vector256.LessThan(distance, open).ExtractMostSignificantBits() & 15);
            }
            if (any != 0)
                count++;
        }
        return count;
    }

    private const int Block = 8, Bar = 4, Lines = PlanetBrickStore.CellEdge / Bar;

    /// <summary>The same values as <see cref="Apply(LatticeCoordinate, long)"/> for a part of a row of a brick.</summary>
    /// <param name="row">The first vertex of the whole row.</param>
    /// <param name="start">Place of the first value in the row, a multiple of eight.</param>
    internal void Apply(ReadOnlySpan<Nearby> nearby, LatticeCoordinate brick, LatticeCoordinate row, int start, Span<long> values)
    {
        // The last vertices of a brick count to the block before them.
        var line = Math.Min((int)(row.Y - brick.Y) / Bar, Lines - 1) + Lines * Math.Min((int)(row.Z - brick.Z) / Bar, Lines - 1);
        foreach (ref readonly var entry in nearby)
        {
            int reached = entry.Reached[line], near = entry.Near[line];
            if (reached == 0)
                continue;
            ref readonly var solid = ref _solids[entry.Index];
            switch (solid.Kind)
            {
                case PlanetShapeKind.Sphere:
                    Apply(new SphereRow(solid, solid.AlongY(row.Y), solid.AlongZ(row.Z)), solid, reached, near, row.X, start, values);
                    break;
                case PlanetShapeKind.Capsule:
                    Apply(new CapsuleRow(solid, solid.AlongY(row.Y), solid.AlongZ(row.Z)), solid, reached, near, row.X, start, values);
                    break;
                case PlanetShapeKind.Box:
                    Apply(new BoxRow(solid, solid.AlongY(row.Y), solid.AlongZ(row.Z)), solid, reached, near, row.X, start, values);
                    break;
                case PlanetShapeKind.Cone:
                    Apply(new ConeRow(solid, solid.AlongY(row.Y), solid.AlongZ(row.Z)), solid, reached, near, row.X, start, values);
                    break;
                default:
                    Apply(new RingRow(solid, solid.AlongY(row.Y), solid.AlongZ(row.Z)), solid, reached, near, row.X, start, values);
                    break;
            }
        }
    }

    private static void Apply<TRow>(in TRow shape, in Solid solid, int reached, int near, long rowX, int start, Span<long> values) where TRow : struct, IRow
    {
        ref readonly var joint = ref solid.Joint;
        for (var column = start / Block; column < 4; column++)
        {
            var at = column * Block - start;
            if (at >= values.Length)
                break;
            if ((reached & 1 << column) == 0)
                continue;
            var close = (near & 1 << column) != 0;
            var x = Vector256.Create(solid.AlongX(rowX + column * Block)) + Vector256.Create(0f, 1, 2, 3, 4, 5, 6, 7);
            if (values.Length - at >= Block)
            {
                ref var first = ref values[at];
                var (low, high) = (Vector256.LoadUnsafe(ref first), Vector256.LoadUnsafe(ref first, 4));
                var ground = joint.Ground(low, high);
                if (!joint.Leaves(ground, close))
                {
                    var (units, joins) = joint.Join(ground, shape.Distance(x));
                    Vector256.ConditionalSelect(Vector256.WidenLower(joins), Vector256.WidenLower(units), low).StoreUnsafe(ref first);
                    Vector256.ConditionalSelect(Vector256.WidenUpper(joins), Vector256.WidenUpper(units), high).StoreUnsafe(ref first, 4);
                }
                // The last vertex of a row counts to the block before it.
                at += Block;
                if (column != 3 || at >= values.Length)
                    continue;
                x += Vector256.Create((float)Block);
            }
            for (; at < values.Length; at++, x += Vector256<float>.One)
            {
                var density = Vector256.Create(values[at]);
                var ground = joint.Ground(density, density);
                if (joint.Leaves(ground, close))
                    continue;
                var (units, joins) = joint.Join(ground, shape.Distance(x));
                if (joins[0] != 0)
                    values[at] = units[0];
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
            var deep = solid.Joint.Deep;
            double near = Math.Max(distance - around - Slack, -deep), far = Math.Max(distance + around + Slack, -deep);
            if (near >= solid.End)
                continue;
            var (least, most) = solid.Adds ? (low, high) : (-high, -low);
            // The join grows with both values. Where it fades, it lies between the ground and the whole join.
            var joined = (long)Math.Floor(SmoothMinimum(least / Units, near, solid.Blend) * Units) - 1;
            if (far <= Math.Min(solid.End - PlanetShape.FadeCells, solid.Joint.Open))
                most = Math.Min(most, Math.Max((long)(-deep * Units), (long)Math.Ceiling(SmoothMinimum(most / Units, far, solid.Blend) * Units) + 1));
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

using System.Buffers.Binary;

namespace Groundwork.Voxels;

internal enum PlanetShapeKind : byte { Crater = 1, Level, Sphere, Capsule, Box, Cone, Ring }

/// <summary>
/// One form that a host adds to the natural ground of a landscape. Lengths and positions are in lattice cells, and positions
/// are measured from the planet centre. Craters and level ground move the surface up or down. The other forms are solids that
/// add rock or remove ground, also below an overhang.
/// </summary>
public sealed class PlanetShape
{
    /// <summary>Most cells from the middle of a shape to the end of its effect.</summary>
    public const int MaximumReachCells = 512;
    /// <summary>Widest smooth join of a solid with the ground.</summary>
    public const int MaximumBlendCells = 32;
    internal const int CanonicalBytes = 4 + 1 + 1 + 13 * 8;
    /// <summary>A crater ends at this many times its radius.</summary>
    internal const double CraterEnd = 2;
    // The ground between control points follows those up to 16 cells away on each axis.
    internal const double SplineReach = 28;

    private readonly double[] _values;

    // The values of a solid: A and B are points, or the middle and an axis.
    private PlanetShape(uint id, PlanetShapeKind kind, bool adds, PlanetVector a, PlanetVector b, PlanetVector c, double first, double second,
        double third, double blend)
    {
        // Adding zero turns -0 into 0, which would otherwise have a digest of its own.
        _values = [a.X + 0d, a.Y + 0d, a.Z + 0d, b.X + 0d, b.Y + 0d, b.Z + 0d, c.X + 0d, c.Y + 0d, c.Z + 0d, first + 0d, second + 0d, third + 0d, blend + 0d];
        foreach (var value in _values)
            if (!double.IsFinite(value))
                throw new ArgumentException("A shape needs finite values.");
        (Id, Kind, Adds) = (id, kind, adds);
        Range(blend, 0, IsGround ? MaximumReachCells : MaximumBlendCells, nameof(blend));
        Range(ReachCells, 0, MaximumReachCells, nameof(ReachCells));
    }

    /// <summary>A bowl with a raised rim. With two different places it becomes a trench with round ends.</summary>
    /// <param name="id">Unique in its recipe. Shapes apply in the order of their numbers, craters and level ground first.</param>
    /// <param name="from">Any point above or below the middle. Only its direction from the planet centre counts.</param>
    /// <param name="radius">Distance from the middle to the crest of the rim, at least 16. The effect ends at twice of it.</param>
    /// <param name="depth">Depth of the middle below the natural ground.</param>
    /// <param name="rim">Height of the crest above the natural ground.</param>
    public static PlanetShape Crater(uint id, PlanetVector from, PlanetVector to, double radius, double depth, double rim)
    {
        // Two control points from the middle to the crest.
        Range(radius, 16, MaximumReachCells, nameof(radius));
        Range(depth, 1, radius, nameof(depth));
        Range(rim, 0, depth, nameof(rim));
        return new(id, PlanetShapeKind.Crater, false, from, to, default, radius, depth, rim, 0);
    }

    /// <summary>Level ground for a building, with a slope around it. Every vertex within the radius has the same height.</summary>
    /// <param name="from">Any point above or below the middle. With another <paramref name="to"/> the ground is level along the way.</param>
    /// <param name="height">Height above the sea level.</param>
    /// <param name="blend">Width of the slope to the natural ground, at least 16.</param>
    public static PlanetShape Level(uint id, PlanetVector from, PlanetVector to, double radius, double height, double blend)
    {
        Range(radius, 1, MaximumReachCells, nameof(radius));
        Range(height, -16384, 16384, nameof(height));
        Range(blend, 16, MaximumReachCells, nameof(blend));
        return new(id, PlanetShapeKind.Level, false, from, to, default, radius, height, 0, blend);
    }

    /// <param name="adds">Whether the shape adds rock. Otherwise it removes ground.</param>
    /// <param name="blend">Width of the smooth join with the ground, 0 for an edge.</param>
    public static PlanetShape Sphere(uint id, bool adds, PlanetVector center, double radius, double blend)
    {
        Range(radius, 1, MaximumReachCells, nameof(radius));
        return new(id, PlanetShapeKind.Sphere, adds, center, default, default, radius, 0, 0, blend);
    }

    /// <summary>A rod with round ends, for tunnels and the parts of an arch.</summary>
    public static PlanetShape Capsule(uint id, bool adds, PlanetVector from, PlanetVector to, double radius, double blend)
    {
        Range(radius, 1, MaximumReachCells, nameof(radius));
        return new(id, PlanetShapeKind.Capsule, adds, from, to, default, radius, 0, 0, blend);
    }

    /// <param name="x">Direction of the first side. Its length does not matter.</param>
    /// <param name="y">Direction of the second side. Only its part across the first counts.</param>
    public static PlanetShape Box(uint id, bool adds, PlanetVector center, PlanetVector x, PlanetVector y, double halfX, double halfY, double halfZ, double blend)
    {
        Range(halfX, .5, MaximumReachCells, nameof(halfX));
        Range(halfY, .5, MaximumReachCells, nameof(halfY));
        Range(halfZ, .5, MaximumReachCells, nameof(halfZ));
        var (first, second) = (new Axis(x), new Axis(y));
        var across = first.Dot(second);
        if (first.IsZero || second.IsZero || Math.Abs(across) > .999)
            throw new ArgumentException("A box needs two different directions.", nameof(y));
        var side = new Axis(new(second.X - across * first.X, second.Y - across * first.Y, second.Z - across * first.Z));
        return new(id, PlanetShapeKind.Box, adds, center, first.Vector, side.Vector, halfX, halfY, halfZ, blend);
    }

    /// <summary>A pillar with flat ends. Its radius changes evenly from one end to the other.</summary>
    public static PlanetShape Cone(uint id, bool adds, PlanetVector from, PlanetVector to, double fromRadius, double toRadius, double blend)
    {
        Range(fromRadius, 0, MaximumReachCells, nameof(fromRadius));
        Range(toRadius, 0, MaximumReachCells, nameof(toRadius));
        if (Math.Max(fromRadius, toRadius) < 1)
            throw new ArgumentOutOfRangeException(nameof(toRadius), "One end needs a radius of at least one cell.");
        if (Length(from, to) < 1)
            throw new ArgumentException("A cone needs two different ends.", nameof(to));
        return new(id, PlanetShapeKind.Cone, adds, from, to, default, fromRadius, toRadius, 0, blend);
    }

    /// <summary>A ring. Half buried it is an arch.</summary>
    /// <param name="axis">Direction through the hole.</param>
    /// <param name="radius">Distance from the middle to the middle of the rock.</param>
    /// <param name="thickness">Half of the thickness of the rock.</param>
    public static PlanetShape Ring(uint id, bool adds, PlanetVector center, PlanetVector axis, double radius, double thickness, double blend)
    {
        Range(thickness, 1, MaximumReachCells, nameof(thickness));
        Range(radius, thickness, MaximumReachCells, nameof(radius));
        var through = new Axis(axis);
        if (through.IsZero)
            throw new ArgumentException("A ring needs an axis.", nameof(axis));
        return new(id, PlanetShapeKind.Ring, adds, center, through.Vector, default, radius, thickness, 0, blend);
    }

    public uint Id { get; }
    internal PlanetShapeKind Kind { get; }
    internal bool Adds { get; }
    internal bool IsGround => Kind is PlanetShapeKind.Crater or PlanetShapeKind.Level;
    internal PlanetVector A => new(_values[0], _values[1], _values[2]);
    internal PlanetVector B => new(_values[3], _values[4], _values[5]);
    internal PlanetVector C => new(_values[6], _values[7], _values[8]);
    internal double First => _values[9];
    internal double Second => _values[10];
    internal double Third => _values[11];
    internal double Blend => _values[12];

    /// <summary>The point halfway between the two places, or the middle.</summary>
    public PlanetVector Center => Kind is PlanetShapeKind.Sphere or PlanetShapeKind.Box or PlanetShapeKind.Ring ? A :
        new((A.X + B.X) * .5, (A.Y + B.Y) * .5, (A.Z + B.Z) * .5);

    /// <summary>No vertex farther from <see cref="Center"/> changes, except beside a solid with a wider join, where this
    /// one goes on up to that width. For craters and level ground it is measured along the sea level,
    /// with both places on it.</summary>
    public double ReachCells => Radius + (Kind switch
    {
        PlanetShapeKind.Crater => SplineReach,
        PlanetShapeKind.Level => SplineReach + SplineReach + Blend,
        _ => FadeEnd,
    });

    // From here on a solid leaves the density alone. In the last cell before it, where the join moves no surface, the effect fades.
    internal double FadeEnd => Math.Max(Blend, EdgeCells) + FadeCells;
    internal const double FadeCells = 1;
    /// <summary>More than the diagonal of a coarse mesh cell. Up to here the vertices beside a surface have its exact distance.</summary>
    internal const double EdgeCells = 3.5;

    /// <summary>Radius of a sphere around the shape itself.</summary>
    internal double Radius => Kind switch
    {
        PlanetShapeKind.Crater => Length(A, B) * .5 + First * CraterEnd,
        PlanetShapeKind.Level => Length(A, B) * .5 + First,
        PlanetShapeKind.Sphere => First,
        PlanetShapeKind.Capsule => Length(A, B) * .5 + First,
        PlanetShapeKind.Box => Math.Sqrt(First * First + Second * Second + Third * Third),
        PlanetShapeKind.Cone => Length(A, B) * .5 + Math.Max(First, Second),
        _ => First + Second,
    };

    // The number, the kind, whether it adds, then the values as binary64, little endian.
    internal void Write(Span<byte> canonical)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(canonical, Id);
        canonical[4] = (byte)Kind;
        canonical[5] = Adds ? (byte)1 : (byte)0;
        for (var index = 0; index < _values.Length; index++)
            BinaryPrimitives.WriteDoubleLittleEndian(canonical[(6 + 8 * index)..], _values[index]);
    }

    private static double Length(PlanetVector a, PlanetVector b)
    {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }

    private static void Range(double value, double minimum, double maximum, string name)
    {
        if (!(value >= minimum && value <= maximum))
            throw new ArgumentOutOfRangeException(name, value, $"Expected {minimum} to {maximum} cells.");
    }

    private readonly struct Axis
    {
        internal Axis(PlanetVector vector)
        {
            var length = Length(vector, default);
            if (length > 0 && double.IsFinite(length))
                (X, Y, Z) = (vector.X / length, vector.Y / length, vector.Z / length);
        }

        internal double X { get; }
        internal double Y { get; }
        internal double Z { get; }
        internal bool IsZero => X == 0 && Y == 0 && Z == 0;
        internal PlanetVector Vector => new(X, Y, Z);
        internal double Dot(Axis other) => X * other.X + Y * other.Y + Z * other.Z;
    }
}

namespace Groundwork.Voxels;

/// <summary>
/// Craters and level ground. They move the control points of a landscape by the direction from the planet centre alone, so the
/// mesh, collision and the distant ground follow them without further work, and a ray from the centre still meets the ground once.
/// Every step uses binary64 additions, multiplications, divisions and square roots in a fixed order.
/// </summary>
internal sealed class PlanetGroundShapes
{
    private readonly Shape[] _shapes;
    private readonly PlanetShapeIndex _index;
    private readonly double _radius;

    private readonly record struct Shape(bool IsCrater, double Ax, double Ay, double Az, double Bx, double By, double Bz, double InverseSquare,
        double Radius, double Height, double Rim, double Blend, double End);

    private PlanetGroundShapes(PlanetShape[] shapes, double radiusCells)
    {
        _radius = radiusCells;
        _shapes = new Shape[shapes.Length];
        var spheres = new (double, double, double, double)[shapes.Length];
        for (var index = 0; index < shapes.Length; index++)
        {
            var shape = shapes[index];
            var (ax, ay, az) = OnSphere(shape.A);
            var (bx, by, bz) = OnSphere(shape.B);
            (bx, by, bz) = (bx - ax, by - ay, bz - az);
            var square = bx * bx + by * by + bz * bz;
            var crater = shape.Kind == PlanetShapeKind.Crater;
            // The ground is exactly level only where all control points around it are.
            var flat = crater ? shape.First : shape.First + PlanetShape.SplineReach;
            var end = crater ? shape.First * PlanetShape.CraterEnd : flat + shape.Blend;
            _shapes[index] = new(crater, ax, ay, az, bx, by, bz, square == 0 ? 0 : 1 / square, flat, shape.Second, shape.Third, shape.Blend, end);
            var reach = Math.Sqrt(square) * .5 + end;
            if (reach > PlanetShape.MaximumReachCells)
                throw new ArgumentException($"The places of shape {shape.Id} are too far apart at the sea level.");
            spheres[index] = (ax + bx * .5, ay + by * .5, az + bz * .5, reach);
        }
        _index = new(spheres);
        // Level ground stays between the natural ground and its own height. Craters that overlap add up.
        Lowest = shapes.Where(static shape => shape.Kind == PlanetShapeKind.Level).Select(static shape => shape.Second).DefaultIfEmpty(0).Min();
        Highest = shapes.Where(static shape => shape.Kind == PlanetShapeKind.Level).Select(static shape => shape.Second).DefaultIfEmpty(0).Max();
        Depth = _index.MostTogether(index => _shapes[index].IsCrater ? _shapes[index].Height : 0);
        Rise = _index.MostTogether(index => _shapes[index].Rim);

        (double, double, double) OnSphere(PlanetVector place)
        {
            var length = Math.Sqrt(place.X * place.X + place.Y * place.Y + place.Z * place.Z);
            if (length == 0)
                throw new ArgumentException("The planet centre has no ground above it.");
            return (place.X / length * _radius, place.Y / length * _radius, place.Z / length * _radius);
        }
    }

    internal static PlanetGroundShapes? Create(IEnumerable<PlanetShape> shapes, double radiusCells)
    {
        var ground = shapes.Where(static shape => shape.IsGround).ToArray();
        return ground.Length == 0 ? null : new(ground, radiusCells);
    }

    /// <summary>Extreme heights of level ground, with the sea level.</summary>
    internal double Lowest { get; }
    internal double Highest { get; }
    /// <summary>Most that craters move any ground.</summary>
    internal double Depth { get; }
    internal double Rise { get; }

    /// <summary>Changes the ground at a place on the sphere of the sea level.</summary>
    internal void Apply(double x, double y, double z, ref float height, ref float rough)
    {
        foreach (var index in _index.At(x, y, z))
        {
            ref readonly var shape = ref _shapes[index];
            double px = x - shape.Ax, py = y - shape.Ay, pz = z - shape.Az;
            var along = Math.Clamp((px * shape.Bx + py * shape.By + pz * shape.Bz) * shape.InverseSquare, 0, 1);
            (px, py, pz) = (px - along * shape.Bx, py - along * shape.By, pz - along * shape.Bz);
            var distance = Math.Sqrt(px * px + py * py + pz * pz);
            if (distance >= shape.End)
                continue;
            if (shape.IsCrater)
            {
                var part = distance / shape.Radius;
                // Within the crest a bowl, outside of it the thrown out ground, which gets thinner quickly.
                var fall = PlanetShape.CraterEnd - part;
                var change = part < 1 ? (shape.Height + shape.Rim) * part * part - shape.Height : shape.Rim * fall * fall;
                height = (float)(height + change);
                continue;
            }
            var share = distance <= shape.Radius ? 1 : 1 - (distance - shape.Radius) / shape.Blend;
            share = share * share * (3 - 2 * share);
            height = (float)(height + (shape.Height - height) * share);
            // Fine detail and ledges end where the ground is level.
            rough = (float)(rough * (1 - share));
        }
    }
}

using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Light at one place near a planet.</summary>
/// <param name="Sunlight">What the air and the planet leave of the sunlight. Use it as <see cref="RenderSunlight.Direct"/>.</param>
/// <param name="Planet">Light from the lit part of the globe below.</param>
public readonly record struct PlanetIllumination(Vector3 Sunlight, RenderPlanetLight Planet);

/// <summary>Light of the sun and of a planet on objects from the ground to far space. It uses the air of a <see cref="RenderSky"/>,
/// so objects turn red and dark where the sky does.</summary>
/// <remarks>
/// The sun is a disc of even brightness. Each of its strips around the center of the planet passes its own way through the air.
/// The globe is the sphere of the sky. Its ground is lit by the sun through the air and by half of the light that the air scatters.
/// The air above it adds its own single scattering, lit from where the sun stands over the brightest part of each ray. Hills, and clouds as bodies, do not stop any light here.
/// Everything that depends on the air alone is in small tables from the constructor. A call allocates nothing and keeps nothing,
/// so the same place and sun always give the same light. Calls from several threads are safe.
/// </remarks>
public sealed class PlanetLighting
{
    private const int DepthEntries = 128, SunEntries = 96, ViewEntries = 24, HeightEntries = 16;
    private const int SunStride = ViewEntries * HeightEntries;
    // Nothing is left of an exponential profile behind this many scale heights.
    private const double Heights = 20;
    private static readonly (double At, double Weight)[] s_path = Gauss(16), s_strips = Gauss(12), s_rings = Gauss(8), s_layer = Gauss(3);
    private const int Spokes = 12;
    private static readonly (float Sine, float Cosine)[] s_spokes =
        [.. Enumerable.Range(0, Spokes).Select(static spoke => MathF.SinCos((spoke + 0.5f) * MathF.Tau / Spokes))];

    private readonly double _radius, _top, _rayleighHeight, _aerosolHeight, _sunAngle;
    private readonly Vector3 _rayleighLoss, _aerosolLoss;
    private readonly PlanetColors _colors;
    private readonly float _lowestSun;
    private readonly double _airHeight; // Above it is next to nothing.
    private readonly float _bounce; // Scattered share of the lost light, and half of it goes down.
    private readonly Vector2[] _depths = new Vector2[DepthEntries];
    // Where on the way up each kind of air scatters most while the sun stands at the horizon.
    private readonly Vector2[] _ways = new Vector2[SunStride];
    private readonly Vector3[] _rayleigh = new Vector3[SunEntries * SunStride], _aerosol = new Vector3[SunEntries * SunStride];

    /// <param name="sky">Only the planet, its air and the size of the sun count. The camera and the direction of the sun do not.</param>
    /// <param name="colors">What the planet sends back.</param>
    public PlanetLighting(in RenderSky sky, PlanetColors colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (!sky.IsValid)
            throw new ArgumentException("The sky has a value outside its limits.", nameof(sky));
        (_radius, _top, _rayleighHeight, _aerosolHeight) =
            (sky.PlanetRadiusMeters, sky.AtmosphereRadiusMeters, sky.RayleighHeightMeters, sky.AerosolHeightMeters);
        (_rayleighLoss, _aerosolLoss, _sunAngle, _colors) = (sky.RayleighExtinction, sky.AerosolExtinction, sky.SunAngularRadius, colors);
        var lost = _rayleighLoss * (float)_rayleighHeight + _aerosolLoss * (float)_aerosolHeight;
        var scattered = sky.RayleighScattering * (float)_rayleighHeight + sky.AerosolScattering * (float)_aerosolHeight;
        _bounce = lost == Vector3.Zero ? 0 : 0.5f * (scattered.X + scattered.Y + scattered.Z) / (lost.X + lost.Y + lost.Z);
        for (var entry = 0; entry < DepthEntries; entry++)
        {
            // The depth changes fastest near the horizon.
            var up = (double)entry / (DepthEntries - 1);
            _depths[entry] = Depth(_radius, up * up);
        }
        _lowestSun = -(float)Math.Sqrt(1 - _radius / _top * (_radius / _top));
        _airHeight = Math.Min(_top - _radius, Math.Max(_rayleighHeight, _aerosolHeight) * Heights);
        FillScattering(sky);
    }

    /// <param name="eye">Place in metres from the center of the planet.</param>
    /// <param name="sunDirection">Unit vector toward the sun.</param>
    /// <param name="sunlight">Sunlight in open space, from 0 to 4.</param>
    public PlanetIllumination At(Vector3 eye, Vector3 sunDirection, Vector3 sunlight)
    {
        var distance = Math.Sqrt((double)eye.X * eye.X + (double)eye.Y * eye.Y + (double)eye.Z * eye.Z);
        if (!(distance >= _radius * 0.5 && distance <= 1e12) || !(MathF.Abs(sunDirection.LengthSquared() - 1) <= 0.0001f) ||
            !(sunlight.X is >= 0 and <= 4 && sunlight.Y is >= 0 and <= 4 && sunlight.Z is >= 0 and <= 4))
            throw new ArgumentOutOfRangeException(nameof(eye), "The place, the direction or the sunlight is outside its limits.");
        sunDirection = Vector3.Normalize(sunDirection);
        var up = eye / (float)distance;
        // Ground below the sphere of the sky counts as level with it, like in the sky.
        distance = Math.Max(distance, _radius);
        return new(sunlight * Sun(distance, Angle(up, sunDirection)), Globe(distance, up, sunDirection, sunlight));
    }

    /// <summary>Visible part of the sun after its way through the air.</summary>
    /// <param name="angle">Between the direction up and the sun.</param>
    private Vector3 Sun(double distance, double angle)
    {
        // Strips of the disc around the center of the planet, counted from straight down. They follow the edge of the planet exactly.
        var middle = Math.PI - angle;
        var ground = Math.Asin(Math.Min(_radius / distance, 1));
        var air = distance > _top ? Math.Asin(_top / distance) : Math.PI;
        double low = Math.Max(Math.Abs(middle - _sunAngle), 0), high = Math.Min(middle + _sunAngle, Math.PI);
        if (middle + _sunAngle <= ground)
            return Vector3.Zero;
        if (middle - _sunAngle >= air)
            return Vector3.One;
        // A disc around the whole planet, or around the direction up, has complete rings there.
        var edge = middle + _sunAngle > Math.PI ? 2 * Math.PI - middle - _sunAngle : Math.Abs(middle - _sunAngle);
        if (middle < _sunAngle)
            low = 0;
        low = Math.Max(low, ground);
        Span<double> cuts = [low, Math.Clamp(edge, low, high), Math.Clamp(air, low, high), high];
        cuts.Sort();
        double red = 0, green = 0, blue = 0;
        for (var part = 1; part < cuts.Length; part++)
        {
            var (from, to) = (cuts[part - 1], cuts[part]);
            if (to <= from)
                continue;
            var clear = from >= air;
            foreach (var (at, weight) in s_strips)
            {
                // The ends of the disc have an infinite slope, which this spacing takes away.
                var place = (1 - Math.Cos(Math.PI * at)) / 2;
                var share = weight * Math.PI / 2 * Math.Sin(Math.PI * at) * (to - from);
                var strip = from + (to - from) * place;
                var size = share * Ring(strip, middle);
                var passes = clear ? Vector3.One : Passes(Depth(distance, -Math.Cos(strip)));
                (red, green, blue) = (red + size * passes.X, green + size * passes.Y, blue + size * passes.Z);
            }
        }
        var half = Math.Sin(_sunAngle / 2);
        var whole = 4 * Math.PI * half * half;
        return Vector3.Min(new((float)(red / whole), (float)(green / whole), (float)(blue / whole)), Vector3.One);
    }

    // Solid angle of the disc in a ring around straight down, for each radian of the ring.
    private double Ring(double strip, double middle)
    {
        var ring = Math.Sin(strip);
        var between = ring * Math.Sin(middle);
        double inside = Math.Sin((_sunAngle - strip + middle) / 2), outside = Math.Sin((_sunAngle + strip - middle) / 2);
        if (between <= 1e-300)
            return strip + middle <= _sunAngle ? 2 * Math.PI * ring : 0;
        // The half of the ring that lies in the disc, from its half angle, stays exact for a small sun.
        return 4 * Math.Asin(Math.Sqrt(Math.Clamp(inside * outside / between, 0, 1))) * ring;
    }

    private RenderPlanetLight Globe(double distance, Vector3 up, Vector3 sun, Vector3 sunlight)
    {
        var ratio = _radius / distance;
        var edge = Math.Sqrt(Math.Max(1 - ratio * ratio, 0));
        // Without this the small part that is seen from far away loses its digits.
        var width = ratio * ratio / (1 + edge);
        if (sunlight == Vector3.Zero)
            return default;
        var aside = sun - up * Vector3.Dot(sun, up);
        var length = aside.Length();
        aside = length > 1e-4f ? aside / length : Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.X) < 0.7f ? Vector3.UnitX : Vector3.UnitY));
        var across = Vector3.Cross(up, aside);
        var height = Math.Max(distance - _radius, 0);
        var below = new Vector2((float)Math.Exp(-height / _rayleighHeight), (float)Math.Exp(-height / _aerosolHeight));
        var layer = Math.Min((int)(Math.Sqrt(height / _airHeight) * (HeightEntries - 1)), HeightEntries - 2);
        var above = (float)Math.Min((height - LayerHeight(layer)) / (LayerHeight(layer + 1) - LayerHeight(layer)), 1);
        Vector3 sum = default, x = default, y = default, z = default, xy = default, yz = default, zx = default, xx = default, yy = default, zz = default;
        foreach (var (at, weight) in s_rings)
        {
            var down = edge + width * at;
            var flat = Math.Sqrt(Math.Max((1 - down) * (1 + down), 0));
            var miss = distance * flat;
            var back = Math.Sqrt(Math.Max((_radius - miss) * (_radius + miss), 0));
            var way = Math.Max(distance * down - back, 0);
            // Both angles to the vertical, at the ground and at the eye.
            var rise = (float)(back / _radius);
            var through = Vector2.Max(Column(rise) - below * Column((float)down), Vector2.Zero);
            var passes = Passes(through);
            // The table counts to space. This takes the part behind the eye away.
            var beyond = Vector3.One / Passes(below * Column((float)down));
            var column = MathF.Sqrt(rise) * (ViewEntries - 1);
            var view = Math.Min((int)column, ViewEntries - 2);
            var ways = Vector2.Lerp(Vector2.Lerp(_ways[view * HeightEntries + layer], _ways[view * HeightEntries + layer + 1], above),
                Vector2.Lerp(_ways[(view + 1) * HeightEntries + layer], _ways[(view + 1) * HeightEntries + layer + 1], above), column - view);
            var solid = (float)(weight * width * (Math.Tau / Spokes));
            foreach (var (sine, cosine) in s_spokes)
            {
                var toward = (aside * cosine + across * sine) * (float)flat - up * (float)down;
                var ground = Vector3.Normalize(up * (float)distance + toward * (float)way);
                var high = Vector3.Dot(ground, sun);
                var light = beyond * Scattered(high, rise, layer, above, ways, Vector3.Dot(toward, sun));
                if (high > 0)
                    light += passes * _colors.Read(ground) * Daylight(high);
                light *= sunlight * solid;
                sum += light;
                Vector3 alongX = light * toward.X, alongY = light * toward.Y, alongZ = light * toward.Z;
                (x, y, z) = (x + alongX, y + alongY, z + alongZ);
                (xy, yz, zx) = (xy + alongX * toward.Y, yz + alongY * toward.Z, zx + alongZ * toward.X);
                (xx, yy, zz) = (xx + alongX * toward.X, yy + alongY * toward.Y, zz + alongZ * toward.Z);
            }
        }
        return new(sum, x, y, z, xy, yz, zx, xx, yy, zz);
    }

    /// <summary>Light on level ground.</summary>
    internal Vector3 Daylight(float high)
    {
        var passes = Passes(Column(high));
        return high * (passes + _bounce * (Vector3.One - passes));
    }

    /// <summary>Light that the air between the ground and a height scatters along a ray from the ground, as it arrives in space.</summary>
    /// <param name="ways">Where on the ray each kind of air scatters most, in metres from the ground.</param>
    /// <param name="cosine">Between the ray, seen from its far end, and the sun. Scattered light goes on with the same cosine.</param>
    private Vector3 Scattered(float high, float rise, int layer, float above, Vector2 ways, float cosine)
    {
        var view = MathF.Sqrt(rise) * (ViewEntries - 1);
        var column = Math.Min((int)view, ViewEntries - 2);
        view -= column;
        return Read(_rayleigh, ways.X) * (3 / 16f * (1 + cosine * cosine)) + Read(_aerosol, ways.Y) * (MathF.PI * AerosolPhase(cosine));

        Vector3 Read(Vector3[] table, float way)
        {
            // Over there the sun stands at another height than over the ground at the start of the ray.
            var radius = (float)_radius;
            var there = (radius * high - way * cosine) / MathF.Sqrt(radius * radius + way * (way + 2 * radius * rise));
            if (there <= _lowestSun)
                return Vector3.Zero;
            var sun = (there - _lowestSun) / (1 - _lowestSun) * (SunEntries - 1);
            var row = Math.Min((int)sun, SunEntries - 2);
            var first = row * SunStride + column * HeightEntries + layer;
            return Vector3.Lerp(Row(table, first), Row(table, first + SunStride), sun - row);
        }

        Vector3 Row(Vector3[] table, int at) => Vector3.Lerp(Vector3.Lerp(table[at], table[at + 1], above),
            Vector3.Lerp(table[at + HeightEntries], table[at + HeightEntries + 1], above), view);
    }

    /// <summary>The same forward scattering as in Sky.hlsl.</summary>
    internal static float AerosolPhase(float cosine)
    {
        var wide = MathF.Max(1.64f - 1.6f * cosine, 0.04f);
        return 0.0286479f / (wide * MathF.Sqrt(wide));
    }

    // Light that the air between the ground and each height scatters toward space, along straight ways up. The sun stands as high
    // as on the ground below.
    private void FillScattering(in RenderSky sky)
    {
        Span<Vector3> sunlight = stackalloc Vector3[SunEntries];
        Span<Vector3> rayleigh = new Vector3[SunStride / HeightEntries * SunEntries], aerosol = new Vector3[rayleigh.Length];
        Span<Vector2> weights = stackalloc Vector2[ViewEntries], ways = stackalloc Vector2[ViewEntries];
        for (var layer = 1; layer < HeightEntries; layer++)
        {
            double from = LayerHeight(layer - 1), to = LayerHeight(layer);
            foreach (var (at, weight) in s_layer)
            {
                var height = from + (to - from) * at;
                var radius = _radius + height;
                for (var sun = 0; sun < SunEntries; sun++)
                {
                    var high = (double)_lowestSun + (1 - (double)_lowestSun) * sun / (SunEntries - 1);
                    sunlight[sun] = high < 0 && radius * Math.Sqrt(1 - high * high) < _radius ? Vector3.Zero : Passes(Depth(radius, high));
                }
                var low = Passes(Depth(radius, 0));
                var density = new Vector2((float)Math.Exp(-height / _rayleighHeight), (float)Math.Exp(-height / _aerosolHeight));
                for (var view = 0; view < ViewEntries; view++)
                {
                    var rise = Math.Pow((double)view / (ViewEntries - 1), 2);
                    var sine = _radius / radius * Math.Sqrt(1 - rise * rise);
                    var along = Math.Sqrt(1 - sine * sine);
                    var step = (float)(weight * (to - from) / along);
                    var passes = Passes(density * Column((float)along));
                    var brightness = (float)(Luma(low * passes) * step) * density;
                    weights[view] += brightness;
                    ways[view] += brightness * (float)(radius * along - _radius * rise);
                    for (var sun = 0; sun < SunEntries; sun++)
                    {
                        var light = sunlight[sun] * passes * step;
                        rayleigh[sun * ViewEntries + view] += light * sky.RayleighScattering * density.X;
                        aerosol[sun * ViewEntries + view] += light * sky.AerosolScattering * density.Y;
                    }
                }
            }
            for (var view = 0; view < ViewEntries; view++)
                _ways[view * HeightEntries + layer] = new(Part(ways[view].X, weights[view].X), Part(ways[view].Y, weights[view].Y));
            for (var entry = 0; entry < rayleigh.Length; entry++)
                (_rayleigh[entry * HeightEntries + layer], _aerosol[entry * HeightEntries + layer]) = (rayleigh[entry], aerosol[entry]);
        }
    }

    private static float Part(float part, float whole) => whole > 0 ? part / whole : 0;

    private static float Luma(Vector3 light) => (light.X + light.Y + light.Z) / 3;

    private double LayerHeight(int layer) => _airHeight * layer * layer / ((HeightEntries - 1) * (HeightEntries - 1));

    private Vector3 Passes(Vector2 depth)
    {
        var loss = Vector3.Min(_rayleighLoss * depth.X + _aerosolLoss * depth.Y, new(80));
        return new(MathF.Exp(-loss.X), MathF.Exp(-loss.Y), MathF.Exp(-loss.Z));
    }

    /// <summary>Metres of ground air of both kinds on the way from the ground out of the air.</summary>
    private Vector2 Column(float rise)
    {
        var place = MathF.Sqrt(Math.Clamp(rise, 0, 1)) * (DepthEntries - 1);
        var entry = Math.Min((int)place, DepthEntries - 2);
        return Vector2.Lerp(_depths[entry], _depths[entry + 1], place - entry);
    }

    /// <summary>Metres of ground air of both kinds on the way from a place out of the air, or through it.</summary>
    /// <param name="rise">Cosine between the way and up. A way down must miss the planet.</param>
    internal Vector2 Depth(double distance, double rise)
    {
        var along = distance * rise;
        var nearest = Math.Sqrt(Math.Max((distance - along) * (distance + along), 0));
        if (rise < 0)
            nearest = Math.Max(nearest, _radius);
        if (nearest >= _top || rise >= 0 && distance >= _top)
            return Vector2.Zero;
        var end = Math.Sqrt((_top - nearest) * (_top + nearest));
        return new((float)Side(_rayleighHeight), (float)Side(_aerosolHeight));

        double Side(double height) => rise >= 0 ? Half(along, height) : Half(0, height) + Half(0, height, Math.Min(-along, end));

        // From a distance behind the lowest point of the line to the end of the air, or to another distance.
        double Half(double from, double height, double to = double.PositiveInfinity)
        {
            to = Math.Min(to, end);
            // Leave out the part without air.
            var high = Math.Sqrt(nearest * nearest + from * from) + Heights * height;
            if (high < _top)
                to = Math.Min(to, Math.Sqrt(Math.Max((high - nearest) * (high + nearest), 0)));
            if (to <= from)
                return 0;
            var sum = 0d;
            foreach (var (at, weight) in s_path)
            {
                var place = from + (to - from) * at;
                sum += weight * Math.Exp(-(Math.Sqrt(nearest * nearest + place * place) - _radius) / height);
            }
            return sum * (to - from);
        }
    }

    // Exact for small angles, unlike the cosine.
    private static double Angle(Vector3 a, Vector3 b)
    {
        double x = (double)a.Y * b.Z - (double)a.Z * b.Y, y = (double)a.Z * b.X - (double)a.X * b.Z, z = (double)a.X * b.Y - (double)a.Y * b.X;
        return Math.Atan2(Math.Sqrt(x * x + y * y + z * z), (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z);
    }

    /// <summary>Points and weights of the Gauss rule for a range from 0 to 1.</summary>
    private static (double At, double Weight)[] Gauss(int count)
    {
        var points = new (double, double)[count];
        for (var point = 0; point < count; point++)
        {
            var x = Math.Cos(Math.PI * (point + 0.75) / (count + 0.5));
            var slope = 0d;
            for (var round = 0; round < 20; round++)
            {
                double value = 1, before = 0;
                for (var order = 1; order <= count; order++)
                    (value, before) = (((2 * order - 1) * x * value - (order - 1) * before) / order, value);
                slope = count * (x * value - before) / (x * x - 1);
                x -= value / slope;
            }
            points[point] = ((1 - x) / 2, 1 / ((1 - x * x) * slope * slope));
        }
        return points;
    }
}

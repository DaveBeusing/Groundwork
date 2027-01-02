using System.Numerics;
using System.Runtime.Intrinsics;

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
/// The air above it adds its own single scattering, lit at several heights on each ray. Hills, and clouds as bodies, do not stop any light here.
/// Everything that depends on the air alone is in small tables from the constructor. A call allocates nothing and keeps nothing,
/// so the same place and sun always give the same light. Calls from several threads are safe.
/// </remarks>
public sealed class PlanetLighting
{
    private const int DepthEntries = 128, SunEntries = 64, HeightEntries = 32;
    // Nothing is left of an exponential profile behind this many scale heights.
    private const double Heights = 20;
    private static readonly (double At, double Weight)[] s_path = Gauss(16), s_strips = Gauss(12),
        // More of them near the ground, where the air is dense.
        s_steps = [.. Gauss(6).Select(static step => (step.At * step.At, 2 * step.At * step.Weight))],
        // Closer together at the edge of the globe, where the bright air is thin.
        s_rings = [.. Gauss(8).Select(static ring => (ring.At * ring.At, 2 * ring.At * ring.Weight))];
    private const int Spokes = 12, PhaseParts = 4;
    private static readonly (float Sine, float Cosine)[] s_spokes =
        [.. Enumerable.Range(0, Spokes).Select(static spoke => MathF.SinCos((spoke + 0.5f) * MathF.Tau / Spokes))];
    private static readonly float[] s_phases =
        [.. Enumerable.Range(0, Spokes / 2 * PhaseParts).Select(static part => MathF.Cos((part + 0.5f) * MathF.Tau / (Spokes * PhaseParts)))];

    private readonly double _radius, _top, _rayleighHeight, _aerosolHeight, _sunAngle;
    private readonly Vector3 _rayleighLoss, _aerosolLoss, _rayleighLight, _aerosolLight;
    private readonly PlanetColors _colors;
    private readonly double _airHeight; // Above it is next to nothing.
    private readonly float _bounce; // Scattered share of the lost light, and half of it goes down.
    private readonly Vector2[] _depths = new Vector2[DepthEntries];
    // What is left of the sunlight at each height, from the horizon there to the zenith.
    private readonly Vector3[] _sunlight = new Vector3[HeightEntries * SunEntries];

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
        (_rayleighLight, _aerosolLight) = (sky.RayleighScattering, sky.AerosolScattering);
        var lost = _rayleighLoss * (float)_rayleighHeight + _aerosolLoss * (float)_aerosolHeight;
        var scattered = sky.RayleighScattering * (float)_rayleighHeight + sky.AerosolScattering * (float)_aerosolHeight;
        _bounce = lost == Vector3.Zero ? 0 : 0.5f * (scattered.X + scattered.Y + scattered.Z) / (lost.X + lost.Y + lost.Z);
        for (var entry = 0; entry < DepthEntries; entry++)
        {
            // The depth changes fastest near the horizon.
            var up = (double)entry / (DepthEntries - 1);
            _depths[entry] = Depth(_radius, up * up);
        }
        _airHeight = Math.Min(_top - _radius, Math.Max(_rayleighHeight, _aerosolHeight) * Heights);
        for (var layer = 0; layer < HeightEntries; layer++)
        {
            var radius = _radius + _airHeight * layer * layer / ((HeightEntries - 1) * (HeightEntries - 1));
            var horizon = Horizon(radius);
            for (var entry = 0; entry < SunEntries; entry++)
            {
                var part = (double)entry / (SunEntries - 1);
                _sunlight[layer * SunEntries + entry] = Passes(Depth(radius, horizon + (1 - horizon) * part * part));
            }
        }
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
        double rises = Vector3.Dot(up, sun);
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
        Vector3 sum = default, x = default, y = default, z = default, xy = default, yz = default, zx = default, xx = default, yy = default, zz = default;
        Span<Vector3> scattered = stackalloc Vector3[Spokes / 2];
        // Places in the air between the ground and the eye. Every ray passes all these heights.
        Span<Step> steps = stackalloc Step[s_steps.Length];
        var top = Math.Min(height, _airHeight);
        var scale = Math.Max(_rayleighHeight, _aerosolHeight);
        var thin = 1 - Math.Exp(-top / scale);
        for (var step = 0; step < steps.Length; step++)
        {
            var (at, weight) = s_steps[step];
            var rest = 1 - at * thin;
            var high = -scale * Math.Log(rest);
            var radius = _radius + high;
            var layer = (float)Math.Sqrt(high / _airHeight) * (HeightEntries - 1);
            var row = Math.Min((int)layer, HeightEntries - 2);
            steps[step] = new(radius, weight * thin * scale / rest,
                new((float)Math.Exp(-high / _rayleighHeight), (float)Math.Exp(-high / _aerosolHeight)),
                (float)Horizon(radius), row, layer - row);
        }
        Span<Scatter> scatters = stackalloc Scatter[s_steps.Length];
        foreach (var (at, weight) in s_rings)
        {
            var down = edge + width * at;
            var flat = Math.Sqrt(Math.Max((1 - down) * (1 + down), 0));
            var miss = distance * flat;
            var back = Math.Sqrt(Math.Max((_radius - miss) * (_radius + miss), 0));
            var way = Math.Max(distance * down - back, 0);
            // Both angles to the vertical, at the ground and at the eye.
            var rise = (float)(back / _radius);
            // The tables count the air up to space, and this is the part behind the eye.
            var behind = below * Column((float)down);
            var passes = Passes(Vector2.Max(Column(rise) - behind, Vector2.Zero));
            for (var step = 0; step < steps.Length; step++)
            {
                ref readonly var place = ref steps[step];
                var along = Math.Sqrt(Math.Max((place.Radius - miss) * (place.Radius + miss), 1e-12 * _radius * _radius));
                var left = Passes(Vector2.Max(place.Density * Column((float)(along / place.Radius)) - behind, Vector2.Zero)) *
                    (float)(place.Height * place.Radius / along);
                scatters[step] = new((float)(way - along + back), left * _rayleighLight * place.Density.X * (3 / 16f),
                    left * _aerosolLight * place.Density.Y * MathF.PI);
            }
            var solid = (float)(weight * width * (Math.Tau / Spokes));
            float sideways = (float)flat * Vector3.Dot(aside, sun), upward = -(float)(down * rises);
            for (var spoke = 0; spoke < Spokes; spoke++)
            {
                var (sine, cosine) = s_spokes[spoke];
                var toward = (aside * cosine + across * sine) * (float)flat - up * (float)down;
                var ground = Vector3.Normalize(up * (float)distance + toward * (float)way);
                var high = Vector3.Dot(ground, sun);
                // The air looks the same on both sides of the plane through the sun.
                if (spoke < Spokes / 2)
                {
                    // Haze around the sun is bright in a smaller angle than the one between two spokes.
                    var haze = 0f;
                    for (var part = spoke * PhaseParts; part < (spoke + 1) * PhaseParts; part++)
                        haze += AerosolPhase(upward + sideways * s_phases[part]);
                    haze /= PhaseParts;
                    var turn = Vector3.Dot(toward, sun);
                    var air = 1 + turn * turn;
                    Vector3 found = default;
                    for (var step = 0; step < steps.Length; step++)
                        found += Sunlit(steps[step], (float)((distance * rises + scatters[step].Way * turn) / steps[step].Radius)) *
                            (air * scatters[step].Rayleigh + haze * scatters[step].Aerosol);
                    scattered[spoke] = found;
                }
                var light = scattered[Math.Min(spoke, Spokes - 1 - spoke)];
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
        return new(sum, x, y, z, xy, yz, zx, xx, yy, zz, (float)edge);
    }

    /// <summary>Light on level ground.</summary>
    private Vector3 Daylight(float high)
    {
        // The lowest row of the table starts at the same horizon.
        var column = MathF.Sqrt(Math.Clamp(high, 0, 1)) * (SunEntries - 1);
        var entry = Math.Min((int)column, SunEntries - 2);
        var passes = Vector3.Lerp(_sunlight[entry], _sunlight[entry + 1], column - entry);
        return high * (passes + _bounce * (Vector3.One - passes));
    }

    /// <summary>Share of the sunlight at a place in the air.</summary>
    /// <param name="high">Cosine between the sun and the direction up over there.</param>
    private Vector3 Sunlit(in Step place, float high)
    {
        // The size of the sun makes the shadow of the planet soft.
        var over = high - place.Horizon;
        var seen = Math.Clamp(0.5f + over / (2 * (float)_sunAngle), 0, 1);
        if (seen == 0)
            return Vector3.Zero;
        var column = MathF.Sqrt(Math.Clamp(over / (1 - place.Horizon), 0, 1)) * (SunEntries - 1);
        var entry = Math.Min((int)column, SunEntries - 2);
        column -= entry;
        var first = place.Row * SunEntries + entry;
        return seen * Vector3.Lerp(Vector3.Lerp(_sunlight[first], _sunlight[first + 1], column),
            Vector3.Lerp(_sunlight[first + SunEntries], _sunlight[first + SunEntries + 1], column), place.Above);
    }

    // Cosine between the direction up and the edge of the planet.
    private double Horizon(double radius) => -Math.Sqrt(Math.Max((radius - _radius) * (radius + _radius), 0)) / radius;

    // Distance from the center, metres of height that it stands for, density of both kinds of air, and where it is in the table.
    private readonly record struct Step(double Radius, double Height, Vector2 Density, float Horizon, int Row, float Above);

    // Metres from the eye, and what reaches the eye from there for even light from all sides.
    private readonly record struct Scatter(float Way, Vector3 Rayleigh, Vector3 Aerosol);

    /// <summary>The same forward scattering as in Sky.hlsl.</summary>
    internal static float AerosolPhase(float cosine)
    {
        var wide = MathF.Max(1.64f - 1.6f * cosine, 0.04f);
        return 0.0286479f / (wide * MathF.Sqrt(wide));
    }

    private Vector3 Passes(Vector2 depth)
    {
        var loss = Vector3.Min(_rayleighLoss * depth.X + _aerosolLoss * depth.Y, new(80));
        return Vector128.Exp((-loss).AsVector128()).AsVector3();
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

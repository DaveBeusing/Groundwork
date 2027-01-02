using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Constant buffer of Water.hlsl. The waves follow it: wave vector and phase, then the slopes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal record struct WaterConstants
{
    // A pixel at (x, y) from -1 to 1 looks along Forward + x * Right + y * Top. That ray has a view depth of one.
    internal Vector3 Right;
    internal float Radius;
    internal Vector3 Top;
    internal float Altitude;
    internal Vector3 Forward;
    internal float PixelAngle;
    internal Vector3 Up;
    internal float DepthScale;
    internal Vector3 Sun;
    internal float DepthOffset;
    internal Vector3 SunLight;
    internal float SlopeVariance;
    internal Vector3 Extinction;
    internal float FogStart;
    internal Vector3 Deep;
    internal float FogScale;
    internal Vector3 Zenith;
    internal float FogOpacity;
    internal Vector3 Horizon;
    // Radians for each meter of the longest wave, and how much more each shorter one has.
    internal float LongNumber;
    internal Vector3 Fog;
    internal float NumberRatio;
    // From the camera to the middle of a lake, and how far its surface reaches. A reach of zero is the sea.
    internal Vector3 Middle;
    internal float Reach;
    internal WaterWaves Waves;
    internal WaterSlopes Slopes;
    // Pole of the ice and the range in which it closes. A cover of zero is open water, below zero the edges decide.
    internal Vector3 IceAxis;
    internal float IceWidth;
    internal Vector3 IceEast;
    internal float IceCover;
    // The camera in the lattices of the floes and of the wide fields: whole cell, scale, and place within the cell.
    internal WaterCell FloeCell;
    internal float FloeScale;
    internal Vector3 FloePlace;
    // How strongly the waves bend the light that draws the pattern.
    internal float LensStrength;
    internal WaterCell FieldCell;
    internal float FieldScale;
    internal Vector3 FieldPlace;
    internal float Padding4;
    internal Vector3 IceLight;
    // How far crests rise and troughs fall at most, and the spread of the height. Zero is a smooth sphere.
    internal float WaveReach;
    internal WaterIceEdges IceEdges;
    // Heights of the long half of the waves.
    internal WaterHeights Heights;
    // The camera in the lattice of the foam.
    internal WaterCell FoamCell;
    internal float FoamScale;
    internal Vector3 FoamPlace;
    internal float WaveSpread;
    // Part of the open sea under whitecaps, and the height in spreads from which a crest breaks.
    internal float FoamShare;
    internal float FoamEdge;
    // Spread of the slope of ripples that are shorter than all waves.
    internal float Ripples;
    // One for a smooth sphere without foam.
    internal float Simple;
    // The camera in the lattice of the wave groups.
    internal WaterCell GroupCell;
    internal float GroupScale;
    internal Vector3 GroupPlace;
    // Part of the light on the ground that comes straight from the sun and that waves gather. Zero shows no pattern.
    internal float SeabedLight;
    // How far each breaking wave turns in the 0.35 seconds between two looks back: cosine and sine, for two waves each.
    internal WaterTurns Turns;
    // The camera among the lamps. Everything else counts from the camera.
    internal Vector3 LampEye;
}

[InlineArray(WaterSurface.TallWaves / 4)]
internal struct WaterHeights
{
    private Vector4 _first;
}

[InlineArray((WaterSurface.TallWaves - WaterSurface.FirstBreaking + 1) / 2)]
internal struct WaterTurns
{
    private Vector4 _first;
}

internal record struct WaterCell(int X, int Y, int Z);

[InlineArray(RenderIce.Longitudes / 2)]
internal struct WaterIceEdges
{
    private Vector4 _first;
}

[InlineArray(WaterSurface.WaveCount)]
internal struct WaterWaves
{
    private Vector4 _first;
}

[InlineArray(WaterSurface.WaveCount / 4)]
internal struct WaterSlopes
{
    private Vector4 _first;
}

/// <summary>What the pass adds and which part of the image behind it stays: Color + Keep * scene.</summary>
internal readonly record struct WaterPixel(Vector3 Color, Vector3 Keep, float Depth);

/// <summary>
/// CPU reference for Water.hlsl. The waves are plane waves through the space of the planet, cut by its surface. They have
/// no seam and no chart, and neither camera nor render origin moves them. Large coordinates and times are reduced in
/// double precision before the shader sees them.
/// </summary>
internal static class WaterSurface
{
    internal const int WaveCount = 24;
    private const double Gravity = 9.81;
    private const double ShortestWave = 0.25, LongestWave = 31;
    // The long half of the waves has a height that a viewer can see. The others only change the slope.
    internal const int TallWaves = 8;
    private const int FirstTall = WaveCount - TallWaves;
    // Directions in space among which each wave finds one along the wind.
    internal const int Directions = 96;
    private const double FoamMeters = 6, GroupMeters = 70;
    // Crests are steeper than troughs.
    private const float Skew = 0.12f;
    // Mean square slope of a storm. Cox and Munk give about 0.06 for 11 m/s.
    private const float StormVariance = 0.055f;
    // Half the refractive index step of water, and the smallest spread of the glint.
    private const float Normal = 0.02f;
    internal const float SmoothVariance = 0.0006f;
    // Ripples shorter than all waves. Single ones would sparkle from frame to frame, so they only roughen the surface.
    private const float RippleVariance = 0.029f;
    // The simple sea has fewer waves, in the places of the longer ones.
    private const int SimpleFirstWave = 8;
    // Fewer waves show a lattice, unless they spread wider and push each other further.
    private const float SimplePush = .8f, SimpleAngle = 1.2f;
    // The push shortens waves here and there, so they fade before a pixel is as wide as one of them.
    private const float SimpleFade = .55f;
    // Longer shortest waves and no ripples keep the glitter of the sun as narrow as it was before waves had a height.
    private const double SimpleShortest = 0.45;
    // Suppress unstable half-vector orientations within 32 FP32 unit roundoffs (2^-19).
    private const float MinimumHalfVectorLengthSquared = 1f / (1L << 38);
    // Flatter waves are lost in the rounding of the search, which would leave holes in the water.
    private const float LeastGain = 0.01f;
    private const float Push = 0.6f;
    private const float WaterIndex = 1.33f;
    // Light of the sun on shallow ground. Waves from 0.4 to 1.3 m are its lenses.
    private const int FirstLens = 2, LastLens = 8;
    private const float SeabedDepth = 8, SeabedFocus = 3, LensPush = 1, LensBlur = 0.25f;
    internal const float LastDepth = 0.99999994f;

    // Mean size of a floe on the sea and on a lake, and of the fields in which they gather.
    private const double SeaFloeMeters = 16, LakeFloeMeters = 7, FieldMeters = 1000;

    // Short of the wind that a sea has, lakes stay calmer.
    private const float LakeWind = 0.4f;
    private const double LakeWaves = 0.3;

    /// <summary>The lake that the camera is in, below its surface, or -1.</summary>
    internal static int FindFlooded(in RenderWater water)
    {
        var length = Math.Sqrt(water.Eye.LengthSquared);
        for (var index = 0; index < (water.Lakes?.Count ?? 0); index++)
        {
            var lake = water.Lakes![index];
            if (length >= water.RadiusMeters + lake.LevelMeters)
                continue;
            double x = water.Eye.X / length - lake.Axis.X, y = water.Eye.Y / length - lake.Axis.Y, z = water.Eye.Z / length - lake.Axis.Z;
            if (Math.Sqrt(x * x + y * y + z * z) * water.RadiusMeters < lake.RadiusMeters)
                return index;
        }
        return -1;
    }

    /// <summary>The constants of one lake, from those inputs that it shares with the sea.</summary>
    internal static WaterConstants PrepareLake(in RenderWater water, int index, in Matrix4x4 view, float verticalFieldOfView, int width,
        int height, float near, float far, RenderSunlight? sunlight, RenderFog? fog)
    {
        var lake = water.Lakes![index];
        var radius = water.RadiusMeters + lake.LevelMeters;
        return Prepare(water with { RadiusMeters = radius, Wind = water.Wind * LakeWind }, view, verticalFieldOfView, width, height, near, far,
            sunlight, fog, LakeWaves) with
        {
            Middle = new((float)(lake.Axis.X * radius - water.Eye.X), (float)(lake.Axis.Y * radius - water.Eye.Y),
                (float)(lake.Axis.Z * radius - water.Eye.Z)),
            Reach = (float)(lake.RadiusMeters * (radius / water.RadiusMeters)),
            IceCover = lake.Ice,
            FloeCell = Split(water.Eye, LakeFloeMeters, out var place),
            FloePlace = place,
            FloeScale = (float)(1 / LakeFloeMeters),
        };
    }

    private static WaterCell Split(PropPoint eye, double size, out Vector3 place)
    {
        double x = Math.Floor(eye.X / size), y = Math.Floor(eye.Y / size), z = Math.Floor(eye.Z / size);
        place = new((float)(eye.X / size - x), (float)(eye.Y / size - y), (float)(eye.Z / size - z));
        return new((int)x, (int)y, (int)z);
    }

    /// <summary>Pixels that a surface can cover, or false if it lies outside of the image. The sea can cover all of them.</summary>
    internal static bool TryCover(in WaterConstants water, int width, int height, out (int Left, int Top, int Right, int Bottom) pixels)
    {
        pixels = (0, 0, width, height);
        if (water.Reach == 0)
            return true;
        // From below its level nobody sees the surface of a lake from outside.
        if (water.Altitude < 0)
            return false;
        // A flat box around the round surface, seen in perspective. Its corners hold all of it.
        var up = Vector3.Normalize(water.Up * (water.Radius + water.Altitude) + water.Middle);
        var east = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.X) < 0.6f ? Vector3.UnitX : Vector3.UnitY)) * water.Reach;
        var north = Vector3.Cross(up, east);
        var crest = up * water.WaveReach;
        var sag = up * (water.Reach * water.Reach / water.Radius) + crest;
        Vector2 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        var behind = 0;
        for (var corner = 0; corner < 8; corner++)
        {
            var place = water.Middle + ((corner & 1) == 0 ? east : -east) + ((corner & 2) == 0 ? north : -north) -
                ((corner & 4) == 0 ? -crest : sag);
            var depth = Vector3.Dot(place, water.Forward);
            if (depth < 0.01f)
            {
                behind++;
                continue;
            }
            var screen = new Vector2(Vector3.Dot(place, water.Right) / water.Right.LengthSquared(),
                Vector3.Dot(place, water.Top) / water.Top.LengthSquared()) / depth;
            (low, high) = (Vector2.Min(low, screen), Vector2.Max(high, screen));
        }
        if (behind != 0)
            return behind != 8;
        pixels = (Pixel(low.X, width) - 1, Pixel(-high.Y, height) - 1, Pixel(high.X, width) + 2, Pixel(-low.Y, height) + 2);
        pixels = (Math.Max(pixels.Left, 0), Math.Max(pixels.Top, 0), Math.Min(pixels.Right, width), Math.Min(pixels.Bottom, height));
        return pixels.Left < pixels.Right && pixels.Top < pixels.Bottom;

        static int Pixel(float screen, int size) => (int)MathF.Floor(Math.Clamp((screen + 1) * 0.5f, -1, 2) * size);
    }

    /// <param name="longest">Length of the longest wave against that of the sea. Small water has no long waves.</param>
    internal static WaterConstants Prepare(in RenderWater water, in Matrix4x4 view, float verticalFieldOfView, int width, int height,
        float near, float far, RenderSunlight? sunlight, RenderFog? fog, double longest = 1)
    {
        sunlight = water.Sunlight ?? sunlight;
        var length = Math.Sqrt(water.Eye.LengthSquared);
        var tangent = MathF.Tan(verticalFieldOfView / 2);
        var altitude = (float)(length - water.RadiusMeters);
        // Light fades on its way down to a camera under water.
        var fade = altitude < 0 ? Exp(water.Extinction * (0.5f * altitude)) : Vector3.One;
        var constants = new WaterConstants
        {
            Right = new Vector3(view.M11, view.M21, view.M31) * (tangent * width / height),
            Top = new Vector3(view.M12, view.M22, view.M32) * tangent,
            Forward = -new Vector3(view.M13, view.M23, view.M33),
            Up = new((float)(water.Eye.X / length), (float)(water.Eye.Y / length), (float)(water.Eye.Z / length)),
            Radius = (float)water.RadiusMeters,
            Altitude = altitude,
            PixelAngle = 2 * tangent / height,
            DepthScale = far / (far - near),
            DepthOffset = near * (far / (far - near)),
            Sun = sunlight?.Direction ?? Vector3.UnitY,
            SunLight = sunlight?.Direct ?? Vector3.Zero,
            SlopeVariance = StormVariance * water.Wind,
            Extinction = water.Extinction,
            Deep = water.Deep * fade,
            Zenith = water.Zenith,
            Horizon = water.Horizon,
            Fog = fog?.Color ?? Vector3.Zero,
            FogOpacity = fog?.MaxOpacity ?? 0,
            FogStart = fog?.StartDepthMeters ?? 0,
            FogScale = fog is { } value ? 1 / (value.EndDepthMeters - value.StartDepthMeters) : 0,
            LampEye = -Vector3.TransformNormal(view.Translation, Matrix4x4.Transpose(view)),
        };
        if (sunlight is { } light)
        {
            constants.IceLight = light.Ambient;
            if (water.SeabedLight && !water.Simple && water.Wind > 0)
            {
                var straight = Vector3.Dot(light.Direct, Vector3.One) * MathF.Max(Vector3.Dot(constants.Sun, constants.Up), 0);
                // Calmer water draws its pattern farther below.
                constants.LensStrength = 0.25f * Math.Clamp(MathF.Sqrt(0.6f / water.Wind), 1, 2);
                constants.SeabedLight = straight / MathF.Max(straight + Vector3.Dot(light.Ambient, Vector3.One), 1e-6f);
            }
        }
        constants.FloeCell = Split(water.Eye, SeaFloeMeters, out constants.FloePlace);
        constants.FloeScale = (float)(1 / SeaFloeMeters);
        if (water.Ice is { } ice)
        {
            constants.IceCover = -1;
            constants.IceAxis = new((float)ice.Axis.X, (float)ice.Axis.Y, (float)ice.Axis.Z);
            constants.IceEast = new((float)ice.East.X, (float)ice.East.Y, (float)ice.East.Z);
            constants.IceWidth = ice.Width;
            constants.FieldCell = Split(water.Eye, FieldMeters, out constants.FieldPlace);
            constants.FieldScale = (float)(1 / FieldMeters);
            for (var edge = 0; edge < 2 * RenderIce.Longitudes; edge++)
                constants.IceEdges[edge / 4][edge % 4] = ice.Edges[edge];
        }
        Span<Vector3> directions = stackalloc Vector3[WaveCount];
        Span<float> shares = stackalloc float[WaveCount];
        var first = water.Simple ? SimpleFirstWave : 0;
        ChooseDirections(constants.Up, water.WindDirection, directions, shares, first);
        float spread = 0;
        for (var wave = first; wave < WaveCount; wave++)
        {
            var (number, speed) = Wave(wave, longest, first);
            double x = directions[wave].X * number, y = directions[wave].Y * number, z = directions[wave].Z * number;
            // The phase at the camera. The shader adds the short way to the surface.
            var phase = Math.IEEERemainder(x * water.Eye.X + y * water.Eye.Y + z * water.Eye.Z - speed * water.Seconds, Math.Tau);
            constants.Waves[wave] = new((float)x, (float)y, (float)z, (float)phase);
            var slope = MathF.Sqrt(2 * constants.SlopeVariance * shares[wave]);
            constants.Slopes[wave / 4][wave % 4] = slope;
            if (wave < FirstTall || water.Simple)
                continue;
            var rise = slope / (float)number;
            constants.Heights[(wave - FirstTall) / 4][(wave - FirstTall) % 4] = rise;
            spread += 0.5f * rise * rise;
            if (wave < FirstTall + FirstBreaking)
                continue;
            var (sine, cosine) = Math.SinCos(0.35 * speed);
            var breaking = wave - FirstTall - FirstBreaking;
            constants.Turns[breaking / 2][breaking % 2 * 2] = (float)cosine;
            constants.Turns[breaking / 2][breaking % 2 * 2 + 1] = (float)sine;
        }
        // Nothing of a simple sea has a height.
        constants.WaveSpread = MathF.Sqrt(spread);
        constants.LongNumber = (float)Wave(WaveCount - 1, longest).Number;
        constants.NumberRatio = (float)(Wave(first, longest, first).Number / Wave(first + 1, longest, first).Number);
        constants.WaveReach = 3 * constants.WaveSpread;
        constants.Ripples = SmoothVariance + (water.Simple ? 0 : RippleVariance * water.Wind);
        constants.Simple = water.Simple ? 1 : 0;
        constants.FoamCell = Split(water.Eye, FoamMeters, out constants.FoamPlace);
        constants.FoamScale = (float)(1 / FoamMeters);
        constants.GroupCell = Split(water.Eye, GroupMeters * longest, out constants.GroupPlace);
        constants.GroupScale = (float)(1 / (GroupMeters * longest));
        // Whitecaps start at a light breeze. In a storm they cover a tenth of the sea.
        if (sunlight is not null && water.Wind > 0 && !water.Simple)
        {
            var breeze = Math.Max((water.Wind - 0.15f) / 0.85f, 0);
            constants.FoamShare = 0.1f * breeze * MathF.Sqrt(breeze);
            // The height that a normal distribution exceeds with this share.
            constants.FoamEdge = (MathF.Sqrt(0.514f - 1.664f * MathF.Log(2 * MathF.Max(constants.FoamShare, 1e-5f))) - 0.717f) / 0.832f;
        }
        return constants;
    }

    /// <summary>Unit direction of the wind along the surface.</summary>
    internal static Vector3 Wind(Vector3 up, Vector3 wind)
    {
        wind -= up * Vector3.Dot(wind, up);
        if (!(wind.LengthSquared() > 1e-6f))
        {
            // A steady wind around a tilted axis. It is calm at two places only.
            wind = Vector3.Cross(new(.36f, .48f, .8f), up);
            if (!(wind.LengthSquared() > 1e-6f))
                wind = Vector3.Cross(Vector3.UnitX, up);
        }
        return Vector3.Normalize(wind);
    }

    // Plane waves through the planet must keep their direction, or they would jump. Each wave therefore takes the closest to its
    // place beside the wind from a fixed set, and fades out where the next one takes over.
    internal static void ChooseDirections(Vector3 up, Vector3 wind, Span<Vector3> directions, Span<float> shares, int first = 0)
    {
        wind = Wind(up, wind);
        var side = Vector3.Cross(up, wind);
        float sum = 0;
        for (var wave = first; wave < WaveCount; wave++)
        {
            // Short waves spread wider than long ones.
            var angle = (wave * 7 % WaveCount * 2 + 1 - WaveCount) / (float)WaveCount * float.Lerp(1.5f, .55f, wave / (WaveCount - 1f));
            if (first != 0)
                angle *= SimpleAngle;
            var (sin, cos) = MathF.SinCos(angle);
            var wish = wind * cos + side * sin;
            float best = -2, next = -2;
            for (var index = 0; index < Directions; index++)
            {
                var direction = DirectionTable[(index + wave * 41) % Directions];
                // Every wave turns the set around another axis, so they do not change at the same place.
                direction = (wave % 3) switch { 0 => direction, 1 => new(direction.Y, direction.Z, direction.X), _ => new(direction.Z, direction.X, direction.Y) };
                if ((wave & 1) != 0) direction.X = -direction.X;
                if ((wave & 2) != 0) direction.Y = -direction.Y;
                var near = Vector3.Dot(direction, wish);
                if (near > best)
                    (best, next, directions[wave]) = (near, best, direction);
                else if (near > next)
                    next = near;
            }
            var share = Smooth(0, .02f, best - next);
            // A part of the slope is lost where the wave leaves the surface.
            var rise = Vector3.Dot(directions[wave], up);
            shares[wave] = share;
            sum += share * (1 - rise * rise);
        }
        foreach (ref var share in shares)
            share /= MathF.Max(sum, .5f);
    }

    private static readonly Vector3[] DirectionTable = [.. Enumerable.Range(0, Directions).Select(index =>
    {
        var z = 1 - (2 * index + 1.0) / Directions;
        var side = Math.Sqrt(1 - z * z);
        var (sin, cos) = Math.SinCos(index * 2.399963229728653 + 0.7);
        return new Vector3((float)(side * cos), (float)(side * sin), (float)z);
    })];

    /// <summary>Wave number and angular speed in deep water.</summary>
    internal static (double Number, double Speed) Wave(int index, double longest = 1, int first = 0)
    {
        var shortest = first == 0 ? ShortestWave : SimpleShortest;
        var number = Math.Tau / (shortest * Math.Pow(LongestWave * longest / shortest, (index - first) / (WaveCount - 1.0 - first)));
        return (number, Math.Sqrt(Gravity * number));
    }

    /// <summary>The surface seen from above. Null where the ray misses the water or something stands in front of it.</summary>
    /// <param name="sceneDepth">Depth of the scene behind it, one without a surface.</param>
    /// <param name="lamps">Lamps of the image. Their shadows are missing here.</param>
    /// <param name="mirror">The scene without water, for its reflection. Null leaves the computed sky alone.</param>
    internal static WaterPixel? Above(in WaterConstants water, float x, float y, float sceneDepth, RenderLampGrid? lamps = null,
        SceneReflectionImage? mirror = null)
    {
        if (!(water.Altitude >= 0))
            return null;
        var ray = water.Forward + x * water.Right + y * water.Top;
        var length = ray.Length();
        var direction = ray / length;
        var behind = sceneDepth < 1 ? water.DepthOffset / (water.DepthScale - sceneDepth) * length : float.PositiveInfinity;
        if (!TryWaves(water, direction, behind, out var distance, out var groups) || behind <= distance)
            return sceneDepth < 1 && water.Simple == 0 ? Wet(water, direction, behind, sceneDepth) : null;

        var viewDepth = distance / length;
        var normal = Vector3.Normalize(water.Up * (water.Radius + water.Altitude) + direction * distance);
        var facing = MathF.Max(-Vector3.Dot(direction, normal), 0.0001f);
        var way = behind - distance;
        // Vertical depth of the ground. The step of the stored depth hides the first centimetres far away.
        var bottom = way * facing;
        var shore = Smooth(0, 0.12f + distance * distance * (6e-8f / water.DepthOffset), bottom);
        var (slope, variance, height, before) = Slope(water, direction, distance, normal, facing, groups, 0.3f + 0.7f * Smooth(0, 3, bottom));
        var surface = Vector3.Normalize(normal - slope);
        var cosine = Math.Clamp(-Vector3.Dot(direction, surface), 0.0001f, 1);
        var fresnel = Fresnel(cosine, variance) * shore;

        var reflected = direction + 2 * cosine * surface;
        var sky = Vector3.Lerp(water.Horizon, water.Zenith, MathF.Sqrt(Math.Clamp(Vector3.Dot(reflected, normal), 0, 1)));
        // Down and back up through the water.
        var through = sceneDepth < 1 ? Exp(-water.Extinction * (way + bottom)) : Vector3.Zero;
        var keep = through * (1 - fresnel);
        if (sceneDepth < 1)
            keep *= GatherLight(water, direction, behind, normal, facing, bottom);
        // Crests are thin. Light passes them, most against the sun.
        var against = MathF.Max(Vector3.Dot(direction, water.Sun), 0);
        var deep = water.Deep * (1 + Math.Clamp(height, -0.6f, 2.5f) * (0.35f + 0.9f * against * against * against));
        var color = deep * (Vector3.One - through) * (1 - fresnel) + sky * fresnel +
            water.SunLight * Glint(water.Sun, direction, normal, surface, variance) * shore;
        var foam = Foam(water, direction, distance, facing, height, before, bottom) * shore;
        color = Vector3.Lerp(color, FoamAlbedo * Light(water, surface), foam);
        keep *= 1 - foam;
        var (cover, white, albedo) = Ice(water, direction, distance, normal, facing);
        cover *= shore;
        color = Vector3.Lerp(color, white, cover);
        keep *= 1 - cover;
        // The reflected scene takes the place of the sky.
        var seen = mirror is null ? Vector4.Zero : mirror.Read(water, x, y, direction, distance, viewDepth, normal, reflected, variance) *
            (fresnel * (1 - foam) * (1 - cover));
        color -= sky * seen.W;
        if (lamps is { Count: > 0 })
        {
            // Foam and ice scatter the light of the lamps, and the waves between them reflect it.
            var place = water.LampEye + direction * distance;
            Vector3 onIce = default, onFoam = default, glint = default;
            for (var number = 0; number < lamps.Count; number++)
            {
                var light = lamps.ColorOf(number, place, out var toLight);
                var above = Vector3.Dot(normal, toLight);
                if (!(above > -0.02f))
                    continue;
                onIce += light * Math.Clamp(above, 0, 1);
                onFoam += light * Math.Clamp(Vector3.Dot(surface, toLight), 0, 1);
                glint += light * Glint(toLight, direction, normal, surface, variance);
            }
            color += Vector3.Lerp(Vector3.Lerp(glint * shore, FoamAlbedo * onFoam, foam), albedo * onIce, cover);
            color = Vector3.Min(color, new(RenderLampGrid.BrightestLight));
        }

        // The scene behind already carries the fog of its own distance, which is close to this one where it shows. The reflected
        // scene carries the fog of its own distance too, which is about as long as the way over the water.
        var fog = water.FogOpacity * Math.Clamp((viewDepth - water.FogStart) * water.FogScale, 0, 1);
        color = color * (1 - fog) + water.Fog * fog * (Vector3.One - keep - new Vector3(seen.W)) + seen.AsVector3();
        return new(color, keep, Math.Clamp(water.DepthScale - water.DepthOffset / viewDepth, 0, LastDepth));
    }

    /// <summary>The water between the scene and a camera below the surface.</summary>
    internal static WaterPixel? Below(in WaterConstants water, float x, float y, float sceneDepth)
    {
        if (!(water.Altitude < 0))
            return null;
        var ray = water.Forward + x * water.Right + y * water.Top;
        var length = ray.Length();
        var direction = ray / length;
        var behind = sceneDepth < 1 ? water.DepthOffset / (water.DepthScale - sceneDepth) * length : float.PositiveInfinity;
        TryHit(water, direction, out var distance);
        var way = MathF.Min(behind, distance);
        var through = Exp(-water.Extinction * way);
        // More light comes from above than from the depth.
        var deep = water.Deep * (1 + 0.8f * Vector3.Dot(direction, water.Up));
        if (behind <= distance)
            return new(deep * (Vector3.One - through), through, sceneDepth);

        var normal = Vector3.Normalize(water.Up * (water.Radius + water.Altitude) + direction * distance);
        var facing = MathF.Max(Vector3.Dot(direction, normal), 0.0001f);
        var (slope, variance, _, _) = Slope(water, direction, distance, normal, facing,
            water.Simple != 0 ? Vector3.Zero : Groups(water, direction, distance), 1);
        var cosine = Math.Clamp(Vector3.Dot(direction, Vector3.Normalize(normal - slope)), 0.0001f, 1);
        // Outside of a cone of 49 degrees the surface is a mirror.
        var outside = 1 - WaterIndex * WaterIndex * (1 - cosine * cosine);
        var fresnel = outside > 0 ? Fresnel(MathF.Sqrt(outside), variance) : 1;
        // Ice lies on the water without air between, so it is no mirror. A little light comes through it, mostly blue.
        var (cover, white, _) = Ice(water, direction, distance, normal, facing);
        var keep = through * ((1 - fresnel) * (1 - cover));
        return new(deep * (Vector3.One - keep - through * cover) + through * cover * white * new Vector3(.06f, .14f, .18f), keep, sceneDepth);
    }

    // Nearest crossing in front of the camera. This form stays exact close to the surface of a large planet.
    private static bool TryHit(in WaterConstants water, Vector3 direction, out float distance)
    {
        var half = (water.Radius + water.Altitude) * Vector3.Dot(water.Up, direction);
        var rest = water.Altitude * (2 * water.Radius + water.Altitude);
        var root = half * half - rest;
        distance = 0;
        if (water.Altitude >= 0)
        {
            if (!(root >= 0) || !(half < 0))
                return false;
            distance = rest / (MathF.Sqrt(root) - half);
            return water.Reach == 0 || (direction * distance - water.Middle).LengthSquared() <= water.Reach * water.Reach;
        }
        distance = half > 0 ? -rest / (half + MathF.Sqrt(root)) : MathF.Sqrt(root) - half;
        return true;
    }

    /// <summary>The depth that the surface leaves for later passes, or null without water. It is the smooth sphere, and the
    /// shape of the waves only where crests rise above its horizon for a low camera.</summary>
    internal static float? SurfaceDepth(in WaterConstants water, float x, float y)
    {
        var ray = water.Forward + x * water.Right + y * water.Top;
        var length = ray.Length();
        if (!(water.Altitude >= 0) || !TryHit(water, ray / length, out var distance) && (water.Altitude >= water.WaveReach ||
            !TryWaves(water, ray / length, float.PositiveInfinity, out distance, out _)))
            return null;
        return Math.Clamp(water.DepthScale - water.DepthOffset / (distance / length), 0, LastDepth);
    }

    private const int WaveSteps = 10, CrestSteps = 20;
    // The shortest step in radians of the longest wave, 1.8 m on the sea.
    private const float StepRadians = 0.365f;
    // The shortest waves with a height lie within a few pixels of it.
    private const int FirstMarched = 2;
    // Foam follows the longer ones only.
    internal const int FirstBreaking = 3;
    private const float GroupPhase = 3.2f, GroupGain = 0.45f;

    // Three slow fields from -1 to 1. They bend the crests and gather high waves in groups, so that no pattern repeats.
    internal static Vector3 Groups(in WaterConstants water, Vector3 direction, float distance)
    {
        var place = water.GroupPlace + direction * (distance * water.GroupScale);
        var cell = Floor(place);
        var part = place - cell;
        part = part * part * (new Vector3(3) - 2 * part);
        var sum = Vector3.Zero;
        for (var corner = 0; corner < 8; corner++)
        {
            int x = corner & 1, y = corner >> 1 & 1, z = corner >> 2;
            sum += (x == 0 ? 1 - part.X : part.X) * (y == 0 ? 1 - part.Y : part.Y) * (z == 0 ? 1 - part.Z : part.Z) *
                Hash(water.GroupCell, (int)cell.X + x, (int)cell.Y + y, (int)cell.Z + z);
        }
        return 2 * sum - Vector3.One;
    }

    // Where a curve through three heights above the waves is zero. The first lies above them and the last below.
    internal static float FindCrossing(float a, float above, float b, float gap, float c, float below)
    {
        var (from, to, high, low) = gap > 0 ? (b, c, gap, below) : (a, b, above, gap);
        var straight = from + (to - from) * high / MathF.Max(high - low, 1e-6f);
        // Only a height that falls all the way has one place for each value.
        if (!(above > gap && gap > below))
            return straight;
        var curve = (a * gap * below * (gap - below) - b * above * below * (above - below) + c * above * gap * (above - gap)) /
            ((above - gap) * (above - below) * (gap - below));
        // A sharp bend can throw the curve out of the part that holds the crossing.
        return curve >= from && curve <= to ? curve : straight;
    }

    // First crossing of the ray with the waves. They flatten over shallow ground, and where they would rise above the camera.
    private static bool TryWaves(in WaterConstants water, Vector3 direction, float behind, out float distance, out Vector3 groups)
    {
        var flat = TryHit(water, direction, out distance);
        var half = (water.Radius + water.Altitude) * Vector3.Dot(water.Up, direction);
        // A view that misses the sphere comes closest to it at this distance.
        var place = flat ? distance : MathF.Max(-half, 0);
        // A calm sea has no waves to group.
        groups = water.SlopeVariance == 0 || water.Simple != 0 ? Vector3.Zero : Groups(water, direction, place);
        if (water.WaveReach == 0 || !flat && water.Altitude >= water.WaveReach)
            return flat;
        // Waves of less than two pixels lose their shape, and below half a pixel nothing is left to search. Seen at a low
        // angle, one pixel more or less would otherwise move the edge of distant water by many metres in every frame.
        var gain = Smooth(0.5f, 2, water.WaveSpread / (place * water.PixelAngle));
        if (gain < LeastGain)
            return flat;
        if (flat)
            gain *= 0.25f + 0.75f * Smooth(0, 6 * water.WaveSpread, (behind - distance) * (-half / (water.Radius + water.Altitude)));
        if (water.IceCover != 0)
        {
            // Ice calms the waves. Under closed ice the surface is smooth.
            var share = IceShare(water, Vector3.Normalize(water.Up * (water.Radius + water.Altitude) + direction * place));
            gain *= 1 - Smooth(0, 1 - FieldShare, share);
            if (gain < LeastGain)
                return flat;
        }

        // The ray can meet the surface between the highest crest and the deepest trough.
        var reach = water.WaveReach * gain;
        float above = water.Altitude - reach, below = water.Altitude + reach;
        var top = above * (2 * (water.Radius + reach) + above);
        var bottom = below * (2 * (water.Radius - reach) + below);
        var rootTop = half * half - top;
        if (rootTop < 0 || above > 0 && half >= 0)
            return false;
        var near = above > 0 ? top / (MathF.Sqrt(rootTop) - half) : 0;
        var rootBottom = half * half - bottom;
        var leaves = half < 0 && rootBottom >= 0;
        var far = leaves ? bottom / (MathF.Sqrt(rootBottom) - half) : MathF.Sqrt(rootTop) - half;
        // Close to the camera the waves stay below this line.
        var rise = half / (water.Radius + water.Altitude);
        if (rise >= 0.06f)
            return false;
        near = MathF.Max(MathF.Max(near, MathF.Min(0.25f, 0.5f * far)), 0.5f * water.Altitude / (0.06f - rise));
        if (near >= MathF.Min(far, behind))
            return false;
        // Equal ratios give short steps where waves look large.
        // Between the crests the view runs along many waves.
        var steps = Math.Clamp((far - near) * water.LongNumber / StepRadians, 2, above > 0 ? WaveSteps : CrestSteps);
        var ratio = MathF.Pow(far / near, 1f / steps);
        float last = near, lastGap = 0;
        // What lies behind the scene is not seen.
        for (var index = 0; index < steps && last < behind; index++)
        {
            var next = last * ratio;
            var gap = Gap(water, groups, next, next - last);
            if (gap <= 0)
            {
                // The crossing lies between both. A line finds a third point, and a curve through all three the crossing.
                var step = next - last;
                if (index == 0)
                    lastGap = Gap(water, groups, near, step);
                var between = last + step * lastGap / MathF.Max(lastGap - gap, 1e-6f);
                distance = FindCrossing(last, lastGap, between, Gap(water, groups, between, step), next, gap);
                return water.Reach == 0 || (direction * distance - water.Middle).LengthSquared() <= water.Reach * water.Reach;
            }
            (last, lastGap) = (next, gap);
        }
        return false;

        // Height of the ray over the waves. Waves shorter than some steps are left out, or they would flicker.
        float Gap(in WaterConstants water, Vector3 groups, float at, float step)
        {
            float height = 0, push = 0, kept = 0;
            for (var index = TallWaves - 1; index >= FirstMarched; index--)
            {
                var wave = water.Waves[FirstTall + index];
                var rate = Vector3.Dot(new(wave.X, wave.Y, wave.Z), direction);
                var group = groups[index % 3];
                var sine = MathF.Sin(wave.W + rate * at + push + GroupPhase * group);
                var weight = water.Heights[index / 4][index % 4] * (1 + GroupGain * group) * MathF.Exp(-0.12f * rate * rate * step * step);
                height += weight * sine;
                kept += 0.5f * weight * weight;
                push += Push * sine;
            }
            height += Skew / water.WaveSpread * (height * height - kept);
            var close = MathF.Min((water.Altitude + 0.12f * at) / (2 * water.WaveReach), 1);
            return (water.Altitude * (2 * water.Radius + water.Altitude) + at * (2 * half + at)) / (2 * water.Radius) -
                gain * close * Math.Clamp(height, -water.WaveReach, water.WaveReach);
        }
    }

    // Ground that the last waves have reached is darker.
    private static WaterPixel? Wet(in WaterConstants water, Vector3 direction, float behind, float sceneDepth)
    {
        var half = (water.Radius + water.Altitude) * Vector3.Dot(water.Up, direction);
        var height = (water.Altitude * (2 * water.Radius + water.Altitude) + behind * (2 * half + behind)) / (2 * water.Radius);
        var reach = 0.7f * water.WaveSpread;
        if (water.Reach != 0 || !(height < reach))
            return null;
        var wet = (1 - Smooth(0.3f * reach, reach, height)) * (1 - Smooth(60, 160, behind));
        return wet > 0 ? new(Vector3.Zero, new(1 - 0.45f * wet), sceneDepth) : null;
    }

    private static readonly Vector3 FoamAlbedo = new(.72f, .75f, .76f);

    private static Vector3 Light(in WaterConstants water, Vector3 normal) =>
        water.IceLight + water.SunLight * MathF.Max(Vector3.Dot(water.Sun, normal), 0);

    /// <summary>Part of the surface below foam: whitecaps that stay behind their crest, breaking waves and the edge of the water.</summary>
    /// <param name="height">Height of the waves in spreads, now and at three moments before.</param>
    private static float Foam(in WaterConstants water, Vector3 direction, float distance, float facing, float height, Vector3 before,
        float bottom)
    {
        if (water.FoamShare == 0)
            return 0;
        // Foam becomes its mean as the long waves that carry it fade along the view. Otherwise a dark band would lie before it.
        var mean = Smooth(0, 1, distance * water.PixelAngle * water.LongNumber / facing);
        if (mean == 1)
            return water.FoamShare;
        // Waves break where the ground rises, and have little left behind that on a wide shoal.
        var shallow = (1 - Smooth(0, 5 * water.WaveSpread, bottom)) * (.5f + .5f * Smooth(0, 1.5f * water.WaveSpread, bottom));
        var line = 1 - Smooth(0, .1f + .9f * water.WaveSpread, bottom);
        var edge = water.FoamEdge - .3f - shallow;
        // A wave breaks along a part of its crest only.
        var place = water.FoamPlace + direction * (distance * water.FoamScale);
        var size = distance * water.PixelAngle / MathF.Sqrt(facing) * water.FoamScale;
        var wide = 2.4f * Noise(water.FoamCell, place) - 1.2f;
        var amount = Smooth(edge, edge + 1.3f, height + wide);
        // Foam stays behind its crest and fades.
        for (var age = 0; age < 3; age++)
            amount = MathF.Max(amount, (.78f - .22f * age) * Smooth(edge, edge + 1.3f, before[age] + wide));
        // The edge of the water foams as a wave runs up.
        amount = MathF.Max(amount, line * (.7f + .2f * Smooth(-.5f, 1, height) + .15f * wide));
        if (amount <= 0)
            return mean * water.FoamShare;

        // Bubbles gather in bands. Bands of three sizes make the torn edge of a foam patch.
        var large = Band(Noise(Times(water.FoamCell, 5), 5 * place), 5 * size);
        var middle = Band(Noise(Times(water.FoamCell, 17), 17 * place), 17 * size);
        var fine = Band(Noise(Times(water.FoamCell, 53), 53 * place), 53 * size);
        var pattern = .35f * large + .4f * middle + .25f * fine;
        var foam = Smooth(.95f - .7f * amount, 1.25f - .55f * amount, pattern) * (.45f + .5f * amount);
        return float.Lerp(foam, water.FoamShare, mean);

        static float Band(float noise, float size) => float.Lerp(1 - MathF.Abs(2 * noise - 1), .62f, Smooth(.3f, 1, size));
    }

    // How much the waves above gather the light of the sun on the ground, one on average. Each wave is a lens, and the
    // determinant of all lenses together says how far the light between neighboring rays is drawn together.
    private static float GatherLight(in WaterConstants water, Vector3 direction, float behind, Vector3 normal, float facing, float bottom)
    {
        if (water.SeabedLight == 0 || bottom >= SeabedDepth)
            return 1;
        var pixel = behind * water.PixelAngle;
        var number = water.LongNumber * MathF.Pow(water.NumberRatio, WaveCount - 1 - LastLens);
        var clear = (1 - Smooth(0.5f * SeabedDepth, SeabedDepth, bottom)) * Smooth(0, 0.3f, bottom) *
            (1 - Smooth(0.25f, 1, pixel * number / facing));
        if (clear <= 0)
            return 1;
        // Back from the ground to the surface, along the light that the water has bent.
        var side = (water.Sun - normal * Vector3.Dot(water.Sun, normal)) / WaterIndex;
        var place = direction * behind + (normal + side / MathF.Sqrt(1 - side.LengthSquared())) * bottom;
        var wave = water.Waves[WaveCount - 1];
        var along = new Vector3(wave.X, wave.Y, wave.Z);
        along = Vector3.Normalize(along - normal * Vector3.Dot(along, normal));
        var aside = Vector3.Cross(normal, along);
        // Far below, the light of many lenses mixes and none of them stays sharp.
        var reach = SeabedFocus * (1 - MathF.Exp(-bottom));
        float push = 0, first = 1, second = 1, mixed = 0, spread = 0;
        for (var index = LastLens; index >= FirstLens; index--, number *= water.NumberRatio)
        {
            wave = water.Waves[index];
            var vector = new Vector3(wave.X, wave.Y, wave.Z);
            var sine = MathF.Sin(wave.W + Vector3.Dot(vector, place) + push);
            push += LensPush * sine;
            var width = number * pixel / facing;
            var bend = reach * water.LensStrength * water.Slopes[index / 4][index % 4] / number * MathF.Exp(-0.3f * width * width);
            spread += bend * number * number * (bend * number * number);
            bend *= sine;
            float x = Vector3.Dot(vector, along), y = Vector3.Dot(vector, aside);
            first -= bend * x * x;
            second -= bend * y * y;
            mixed -= bend * x * y;
        }
        // Measured over the spread of the lenses, so that the ground keeps its brightness on average. Without lenses it is one.
        var gathered = (1 + LensBlur) * MathF.Exp(-0.35f * spread) / (LensBlur + MathF.Abs(first * second - mixed * mixed));
        return 1 + water.SeabedLight * clear * (gathered - 1);
    }

    private static WaterCell Times(WaterCell cell, int factor) => unchecked(new(factor * cell.X, factor * cell.Y, factor * cell.Z));

    // Height of the longest waves some time ago, in spreads. Foam takes a shorter way in Slope, and spray needs exact places.
    internal static float Before(in WaterConstants water, Vector3 direction, float distance, float seconds, Vector3 groups)
    {
        float height = 0, push = 0;
        for (var index = TallWaves - 1; index >= FirstBreaking; index--)
        {
            var wave = water.Waves[FirstTall + index];
            var vector = new Vector3(wave.X, wave.Y, wave.Z);
            var speed = MathF.Sqrt((float)Gravity * vector.Length());
            var sine = MathF.Sin(wave.W + Vector3.Dot(vector, direction) * distance + speed * seconds + push + GroupPhase * groups[index % 3]);
            height += water.Heights[index / 4][index % 4] * (1 + GroupGain * groups[index % 3]) * sine;
            push += Push * sine;
        }
        return height / water.WaveSpread;
    }

    // Sum of the waves that a pixel resolves, the variance of all others, and the height in spreads.
    private static (Vector3 Slope, float Variance, float Height, Vector3 Before) Slope(in WaterConstants water, Vector3 direction, float distance, Vector3 normal,
        float facing, Vector3 groups, float strength)
    {
        var pixel = distance * water.PixelAngle;
        // A pixel covers more of the surface along the view than across it.
        var toward = Vector3.Dot(direction, normal);
        var stretch = 1 / (facing * facing);
        var slope = Vector3.Zero;
        var kept = 0f;
        // Long waves push the short ones along. Without that, sixteen waves show a lattice.
        var push = 0f;
        var further = water.Simple != 0 ? SimplePush : Push;
        // How the height and the push change along the view.
        float height = 0, heightRate = 0, pushRate = 0;
        var before = Vector3.Zero;
        float number = water.LongNumber, meters = 1 / water.LongNumber;
        for (var index = WaveCount - 1; index >= (water.Simple != 0 ? SimpleFirstWave : 0); index--, number *= water.NumberRatio, meters *= 1 / water.NumberRatio)
        {
            var wave = water.Waves[index];
            var vector = new Vector3(wave.X, wave.Y, wave.Z);
            // All further waves are shorter, and a pixel shows none of them.
            if (number * pixel > 5)
                break;
            // Along the view and across the surface. The square is that of the part that lies in the surface.
            float rate = Vector3.Dot(vector, direction), across = Vector3.Dot(vector, normal), view = rate - across * toward;
            var square = number * number - across * across;
            var footprint = pixel * pixel * (square + view * view * stretch);
            var fade = MathF.Exp(-(water.Simple != 0 ? SimpleFade : 0.35f) * footprint);
            var weight = fade * meters * water.Slopes[index / 4][index % 4];
            var group = index >= FirstTall ? groups[(index - FirstTall) % 3] : 0;
            weight *= 1 + GroupGain * group;
            fade *= 1 + GroupGain * group;
            var phase = wave.W + rate * distance + push + GroupPhase * group;
            var (sine, cosine) = MathF.SinCos(phase);
            slope += vector * (weight * cosine);
            push += further * sine;
            kept += weight * weight * square;
            if (index < FirstTall)
                continue;
            var tall = fade * water.Heights[(index - FirstTall) / 4][index % 4];
            height += tall * sine;
            // The same wave a moment ago, three times, as far as the pixel resolves it. Its place beside the longer ones stays.
            if (index >= FirstTall + FirstBreaking)
            {
                var breaking = index - FirstTall - FirstBreaking;
                var pair = water.Turns[breaking / 2];
                var turn = breaking % 2 == 0 ? new Vector2(pair.X, pair.Y) : new Vector2(pair.Z, pair.W);
                var twice = new Vector2(turn.X * turn.X - turn.Y * turn.Y, 2 * turn.X * turn.Y);
                var thrice = new Vector2(twice.X * turn.X - twice.Y * turn.Y, twice.X * turn.Y + twice.Y * turn.X);
                before += tall * (sine * new Vector3(turn.X, twice.X, thrice.X) + cosine * new Vector3(turn.Y, twice.Y, thrice.Y));
            }
            // Where a tall wave turns away from the view, a pixel covers more of its back.
            var change = rate + pushRate;
            heightRate += tall * cosine * change;
            pushRate += Push * cosine * change;
            var skewed = 1 + 2 * Skew * height / MathF.Max(water.WaveSpread, 1e-6f);
            var turned = MathF.Min(MathF.Max(MathF.Abs(toward - strength * skewed * heightRate), 0.01f), facing);
            stretch = 1 / (turned * turned);
        }
        // Half of a squared cosine remains on average.
        var variance = MathF.Max(water.SlopeVariance - kept / 2, 0);
        height = water.WaveSpread > 0 ? height / water.WaveSpread : 0;
        before = water.WaveSpread > 0 ? before / water.WaveSpread : Vector3.Zero;
        slope -= normal * Vector3.Dot(slope, normal);
        slope *= strength * Math.Clamp(1 + 2 * Skew * height, 0.4f, 1.8f);
        return (slope, water.Ripples + variance * strength * strength, height, before);
    }

    /// <summary>Part of the surface that ice covers, its radiance in the sun, and its own color.</summary>
    internal static (float Cover, Vector3 Color, Vector3 Albedo) Ice(in WaterConstants water, Vector3 direction, float distance, Vector3 normal, float facing)
    {
        if (water.IceCover == 0)
            return default;
        var share = water.IceCover;
        if (share < 0)
        {
            share = IceShare(water, normal);
            if (share <= -FieldShare)
                return default;
            share = Math.Clamp(share + FieldShare * Field(water, water.FieldPlace + direction * (distance * water.FieldScale)), 0, 1);
            if (share == 0)
                return default;
        }

        // A pixel that holds whole floes shows their mean.
        var footprint = distance * water.PixelAngle * water.FloeScale / MathF.Sqrt(facing);
        var mean = Smooth(.2f, .8f, footprint);
        var cover = MeanCover(share);
        var albedo = new Vector3(.70f, .76f, .81f);
        if (mean < 1)
        {
            var (floe, color) = Floe(water, water.FloePlace + direction * (distance * water.FloeScale), share, footprint);
            cover = float.Lerp(floe, cover, mean);
            albedo = Vector3.Lerp(color, albedo, mean);
        }
        // The swimmer keeps a hole open.
        cover *= Smooth(1, 3, distance);
        return (cover, albedo * (water.IceLight + water.SunLight * MathF.Max(Vector3.Dot(water.Sun, normal), 0)), albedo);
    }

    // Part of the surface that ice covers, before the fields open and close. Open water is below zero, closed ice above one.
    internal static float IceShare(in WaterConstants water, Vector3 normal)
    {
        if (water.IceCover > 0)
            return water.IceCover;
        var sine = Vector3.Dot(normal, water.IceAxis);
        var around = MathF.Atan2(Vector3.Dot(normal, Vector3.Cross(water.IceAxis, water.IceEast)), Vector3.Dot(normal, water.IceEast)) *
            (RenderIce.Longitudes / MathF.Tau) + RenderIce.Longitudes;
        var step = MathF.Floor(around);
        var pole = sine < 0 ? RenderIce.Longitudes : 0;
        var edge = float.Lerp(Edge(water, pole, (int)step), Edge(water, pole, (int)step + 1), Smooth(0, 1, around - step));
        return (MathF.Abs(sine) - edge) / water.IceWidth;
    }

    private const float FieldShare = .45f;
    private const float FloeEdge = .012f;

    // The cover and the color of one place, in units of the lattice of the floes.
    private static (float Cover, Vector3 Albedo) Floe(in WaterConstants water, Vector3 place, float share, float footprint)
    {
        // Waves with a whole number of periods in each cell bend the straight borders and fit across all cells.
        place += .045f * Sin(MathF.Tau * new Vector3(place.Y, place.Z, place.X)) +
            .02f * Sin(2 * MathF.Tau * new Vector3(place.Z, place.X, place.Y) + Vector3.One);
        var cell = Floor(place);
        var inside = place - cell;
        var near = new Vector4(9);
        Vector3 a = default, b = default, c = default, d = default;
        float rank = 0, tone = 0;
        for (var z = -1; z <= 1; z++)
        for (var y = -1; y <= 1; y++)
        for (var x = -1; x <= 1; x++)
        {
            var hash = Hash(water.FloeCell, (int)cell.X + x, (int)cell.Y + y, (int)cell.Z + z);
            var middle = new Vector3(x, y, z) + new Vector3(.1f) + .8f * hash - inside;
            var square = middle.LengthSquared();
            if (square < near.X)
            {
                (near, d, c, b, a) = (new(square, near.X, near.Y, near.Z), c, b, a, middle);
                // The digits below the place are free for other uses.
                (rank, tone) = (Fraction(hash.X * 61), Fraction(hash.Y * 53));
            }
            else if (square < near.Y)
                (near, d, c, b) = (new(near.X, square, near.Y, near.Z), c, b, middle);
            else if (square < near.Z)
                (near, d, c) = (new(near.X, near.Y, square, near.Z), c, middle);
            else if (square < near.W)
                (near.W, d) = (square, middle);
        }

        // Distance to the closest border with one of three neighbors. Late floes are small and vanish first.
        var border = MathF.Min(Border(near.Y, b), MathF.Min(Border(near.Z, c), Border(near.W, d)));
        var gap = .012f + .09f * (1 - share) + MathF.Max(rank + .25f - 1.25f * share, 0);
        var rim = 1 - Smooth(gap, gap + .16f, border);
        return (Smooth(gap - .5f * footprint, gap + FloeEdge + .5f * footprint, border),
            Vector3.Lerp(new Vector3(.74f, .80f, .85f) * (.9f + .1f * tone), new(.50f, .68f, .77f), .6f * rim));

        float Border(float square, Vector3 middle) => (square - near.X) / (2 * MathF.Max((middle - a).Length(), .001f));
    }

    private static Vector3 Floor(Vector3 value) => new(MathF.Floor(value.X), MathF.Floor(value.Y), MathF.Floor(value.Z));

    private static Vector3 Sin(Vector3 value) => new(MathF.Sin(value.X), MathF.Sin(value.Y), MathF.Sin(value.Z));

    /// <summary>Mean part of the surface below the floes for one share, measured over many of them.</summary>
    internal static float MeanCover(float share) => share * share * (1.6f - .7f * share);

    private static float Edge(in WaterConstants water, int pole, int longitude)
    {
        var index = pole + longitude % RenderIce.Longitudes;
        return water.IceEdges[index / 4][index % 4];
    }

    // Noise from -1 to 1 with cells of a kilometre and of a third of it.
    private static float Field(in WaterConstants water, Vector3 place)
    {
        var wide = Noise(water.FieldCell, place);
        var fine = Noise(new(3 * water.FieldCell.X, 3 * water.FieldCell.Y, 3 * water.FieldCell.Z), 3 * place);
        return Math.Clamp(1.3f * (wide + fine) - 1.3f, -1, 1);
    }

    private static float Noise(WaterCell origin, Vector3 place)
    {
        var cell = Floor(place);
        var part = place - cell;
        part = part * part * (new Vector3(3) - 2 * part);
        float sum = 0;
        for (var corner = 0; corner < 8; corner++)
        {
            int x = corner & 1, y = corner >> 1 & 1, z = corner >> 2;
            var weight = (x == 0 ? 1 - part.X : part.X) * (y == 0 ? 1 - part.Y : part.Y) * (z == 0 ? 1 - part.Z : part.Z);
            sum += weight * Hash(origin, (int)cell.X + x, (int)cell.Y + y, (int)cell.Z + z).X;
        }
        return sum;
    }

    private static float Fraction(float value) => value - MathF.Floor(value);

    // Three values from 0 to 1 for a cell, after Jarzynski and Olano 2020 (pcg3d).
    private static Vector3 Hash(WaterCell origin, int cellX, int cellY, int cellZ)
    {
        unchecked
        {
            uint x = (uint)(origin.X + cellX) * 1664525u + 1013904223u, y = (uint)(origin.Y + cellY) * 1664525u + 1013904223u,
                z = (uint)(origin.Z + cellZ) * 1664525u + 1013904223u;
            x += y * z;
            y += z * x;
            z += x * y;
            (x, y, z) = (x ^ x >> 16, y ^ y >> 16, z ^ z >> 16);
            x += y * z;
            y += z * x;
            z += x * y;
            return new Vector3(x >> 8, y >> 8, z >> 8) * (1f / (1 << 24));
        }
    }

    // Reflection of a rough surface, after Bruneton, Neyret and Holzschuch 2010.
    private static float Fresnel(float cosine, float variance)
    {
        var deviation = MathF.Sqrt(variance);
        return Normal + (1 - Normal) * MathF.Pow(1 - cosine, 5 * MathF.Exp(-2.69f * deviation)) /
            (1 + 22.7f * deviation * MathF.Sqrt(deviation));
    }

    // Share of a light that the waves reflect to the camera.
    private static float Glint(Vector3 light, Vector3 direction, Vector3 normal, Vector3 surface, float variance)
    {
        var height = Vector3.Dot(light, normal);
        if (!(height > -0.02f))
            return 0;
        var halfVector = light - direction;
        if (!(halfVector.LengthSquared() > MinimumHalfVectorLengthSquared))
            return 0;
        var middle = Vector3.Normalize(halfVector);
        var cosine = MathF.Max(Vector3.Dot(middle, surface), 0.0001f);
        var square = cosine * cosine;
        var density = MathF.Exp((1 - 1 / square) / variance) / (MathF.PI * variance * square * square);
        var view = MathF.Max(-Vector3.Dot(direction, surface), 0.05f);
        var fresnel = Normal + (1 - Normal) * MathF.Pow(1 - Math.Clamp(Vector3.Dot(middle, light), 0, 1), 5);
        return MathF.Min(fresnel * density / (4 * view), 64) * Smooth(-0.02f, 0.04f, height);
    }

    private static float Smooth(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static Vector3 Exp(Vector3 value) => new(MathF.Exp(value.X), MathF.Exp(value.Y), MathF.Exp(value.Z));
}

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
    internal float Padding;
    internal Vector3 Fog;
    internal float Padding2;
    // From the camera to the middle of a lake, and how far its surface reaches. A reach of zero is the sea.
    internal Vector3 Middle;
    internal float Reach;
    internal WaterWaves Waves;
    internal WaterSlopes Slopes;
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
    internal const int WaveCount = 16;
    private const double Gravity = 9.81;
    private const double ShortestWave = 0.45, LongestWave = 31;
    // Mean square slope of a storm. Cox and Munk give about 0.06 for 11 m/s.
    private const float StormVariance = 0.055f;
    // Half the refractive index step of water, and the smallest spread of the glint.
    private const float Normal = 0.02f, SmoothVariance = 0.0006f;
    private const float Push = 0.9f;
    private const float WaterIndex = 1.33f;
    internal const float LastDepth = 0.99999994f;

    // Short of the wind that a sea has, lakes stay calmer.
    private const float LakeWind = 0.4f;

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
            sunlight, fog) with
        {
            Middle = new((float)(lake.Axis.X * radius - water.Eye.X), (float)(lake.Axis.Y * radius - water.Eye.Y),
                (float)(lake.Axis.Z * radius - water.Eye.Z)),
            Reach = (float)(lake.RadiusMeters * (radius / water.RadiusMeters)),
        };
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
        var sag = up * (water.Reach * water.Reach / water.Radius);
        Vector2 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        var behind = 0;
        for (var corner = 0; corner < 8; corner++)
        {
            var place = water.Middle + ((corner & 1) == 0 ? east : -east) + ((corner & 2) == 0 ? north : -north) -
                ((corner & 4) == 0 ? Vector3.Zero : sag);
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

    internal static WaterConstants Prepare(in RenderWater water, in Matrix4x4 view, float verticalFieldOfView, int width, int height,
        float near, float far, RenderSunlight? sunlight, RenderFog? fog)
    {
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
        };
        for (var wave = 0; wave < WaveCount; wave++)
        {
            var (direction, number, speed) = Wave(wave);
            // The phase at the camera. The shader adds the short way to the surface.
            var phase = number * (direction.X * water.Eye.X + direction.Y * water.Eye.Y + direction.Z * water.Eye.Z) -
                speed * water.Seconds;
            phase = Math.IEEERemainder(phase, Math.Tau);
            constants.Waves[wave] = new((float)(direction.X * number), (float)(direction.Y * number), (float)(direction.Z * number), (float)phase);
            // Every wave has the same share. A third of a direction in space is lost on average across the surface.
            constants.Slopes[wave / 4][wave % 4] = MathF.Sqrt(2 * 1.5f * constants.SlopeVariance / WaveCount);
        }
        return constants;
    }

    /// <summary>Unit direction, wave number and angular speed in deep water.</summary>
    internal static ((double X, double Y, double Z) Direction, double Number, double Speed) Wave(int index)
    {
        // Even spread over the sphere, in an order that keeps similar lengths apart.
        var place = index * 7 % WaveCount;
        var z = 1 - (2 * place + 1.0) / WaveCount;
        var side = Math.Sqrt(1 - z * z);
        var (sin, cos) = Math.SinCos(place * 2.399963229728653 + 0.7);
        var number = Math.Tau / (ShortestWave * Math.Pow(LongestWave / ShortestWave, index / (WaveCount - 1.0)));
        return ((side * cos, side * sin, z), number, Math.Sqrt(Gravity * number));
    }

    /// <summary>The surface seen from above. Null where the ray misses the water or something stands in front of it.</summary>
    /// <param name="sceneDepth">Depth of the scene behind it, one without a surface.</param>
    internal static WaterPixel? Above(in WaterConstants water, float x, float y, float sceneDepth)
    {
        var ray = water.Forward + x * water.Right + y * water.Top;
        var length = ray.Length();
        var direction = ray / length;
        if (!(water.Altitude >= 0) || !TryHit(water, direction, out var distance))
            return null;
        var behind = sceneDepth < 1 ? water.DepthOffset / (water.DepthScale - sceneDepth) * length : float.PositiveInfinity;
        if (behind <= distance)
            return null;

        var viewDepth = distance / length;
        var normal = Vector3.Normalize(water.Up * (water.Radius + water.Altitude) + direction * distance);
        var facing = MathF.Max(-Vector3.Dot(direction, normal), 0.0001f);
        var way = behind - distance;
        // Vertical depth of the ground. The step of the stored depth hides the first centimetres far away.
        var bottom = way * facing;
        var shore = Smooth(0, 0.12f + distance * distance * (6e-8f / water.DepthOffset), bottom);
        var (slope, variance) = Slope(water, direction, distance, normal, facing, 0.3f + 0.7f * Smooth(0, 3, bottom));
        var surface = Vector3.Normalize(normal - slope);
        var cosine = Math.Clamp(-Vector3.Dot(direction, surface), 0.0001f, 1);
        var fresnel = Fresnel(cosine, variance) * shore;

        var reflected = direction + 2 * cosine * surface;
        var sky = Vector3.Lerp(water.Horizon, water.Zenith, MathF.Sqrt(Math.Clamp(Vector3.Dot(reflected, normal), 0, 1)));
        // Down and back up through the water.
        var through = sceneDepth < 1 ? Exp(-water.Extinction * (way + bottom)) : Vector3.Zero;
        var keep = through * (1 - fresnel);
        var color = water.Deep * (Vector3.One - through) * (1 - fresnel) + sky * fresnel +
            Glint(water, direction, normal, surface, variance) * shore;

        // The scene behind already carries the fog of its own distance, which is close to this one where it shows.
        var fog = water.FogOpacity * Math.Clamp((viewDepth - water.FogStart) * water.FogScale, 0, 1);
        color = color * (1 - fog) + water.Fog * fog * (Vector3.One - keep);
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
        var (slope, variance) = Slope(water, direction, distance, normal, facing, 1);
        var cosine = Math.Clamp(Vector3.Dot(direction, Vector3.Normalize(normal - slope)), 0.0001f, 1);
        // Outside of a cone of 49 degrees the surface is a mirror.
        var outside = 1 - WaterIndex * WaterIndex * (1 - cosine * cosine);
        var fresnel = outside > 0 ? Fresnel(MathF.Sqrt(outside), variance) : 1;
        return new(deep * (Vector3.One - through * (1 - fresnel)), through * (1 - fresnel), sceneDepth);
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

    // Sum of the waves that a pixel resolves, and the variance of all others.
    private static (Vector3 Slope, float Variance) Slope(in WaterConstants water, Vector3 direction, float distance, Vector3 normal,
        float facing, float strength)
    {
        var pixel = distance * water.PixelAngle;
        // A pixel covers more of the surface along the view than across it.
        var along = direction + normal * -Vector3.Dot(direction, normal);
        var stretch = 1 / (facing * facing);
        var slope = Vector3.Zero;
        var kept = 0f;
        // Long waves push the short ones along. Without that, sixteen waves show a lattice.
        var push = 0f;
        for (var index = WaveCount - 1; index >= 0; index--)
        {
            var wave = water.Waves[index];
            var vector = new Vector3(wave.X, wave.Y, wave.Z);
            var flat = vector - normal * Vector3.Dot(vector, normal);
            var view = Vector3.Dot(vector, along);
            var footprint = pixel * pixel * (Vector3.Dot(flat, flat) + view * view * stretch);
            var weight = MathF.Exp(-0.25f * footprint) * water.Slopes[index / 4][index % 4];
            var number = MathF.Sqrt(Vector3.Dot(vector, vector));
            var phase = wave.W + Vector3.Dot(vector, direction) * distance + push;
            slope += flat * (weight / number * MathF.Cos(phase));
            push += Push * MathF.Sin(phase);
            kept += weight * weight;
        }
        // Two thirds of a direction lie in the surface on average, and half of a squared cosine remains.
        var variance = MathF.Max(water.SlopeVariance - kept / 3, 0);
        return (slope * strength, SmoothVariance + variance * strength * strength);
    }

    // Reflection of a rough surface, after Bruneton, Neyret and Holzschuch 2010.
    private static float Fresnel(float cosine, float variance)
    {
        var deviation = MathF.Sqrt(variance);
        return Normal + (1 - Normal) * MathF.Pow(1 - cosine, 5 * MathF.Exp(-2.69f * deviation)) /
            (1 + 22.7f * deviation * MathF.Sqrt(deviation));
    }

    private static Vector3 Glint(in WaterConstants water, Vector3 direction, Vector3 normal, Vector3 surface, float variance)
    {
        var height = Vector3.Dot(water.Sun, normal);
        if (!(height > -0.02f))
            return Vector3.Zero;
        var middle = Vector3.Normalize(water.Sun - direction);
        var cosine = MathF.Max(Vector3.Dot(middle, surface), 0.0001f);
        var square = cosine * cosine;
        var density = MathF.Exp((1 - 1 / square) / variance) / (MathF.PI * variance * square * square);
        var view = MathF.Max(-Vector3.Dot(direction, surface), 0.05f);
        var fresnel = Normal + (1 - Normal) * MathF.Pow(1 - Math.Clamp(Vector3.Dot(middle, water.Sun), 0, 1), 5);
        return water.SunLight * MathF.Min(fresnel * density / (4 * view), 64) * Smooth(-0.02f, 0.04f, height);
    }

    private static float Smooth(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static Vector3 Exp(Vector3 value) => new(MathF.Exp(value.X), MathF.Exp(value.Y), MathF.Exp(value.Z));
}

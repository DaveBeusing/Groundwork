using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>
/// CPU reference for terrain that rain has made wet. See WetGround.hlsli.
/// Water fills the pores, so wet ground is darker and reflects like rough water: little from above and much at a flat angle.
/// Puddles are smooth and level. They stand in the hollows of the fine structure, where the ground is almost flat.
/// </summary>
/// <param name="Eye">Place of the eye in the scene, then how wet exposed ground is.</param>
/// <param name="Sky">Radiance of the sky in a reflection, then half of the curvature of the sea.</param>
/// <param name="Sea">Direction away from the planet at the eye, then the height of the eye above the sea.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WetGround(Vector4 Eye, Vector4 Sky, Vector4 Sea)
{
    // Reflection of water straight from above.
    private const float Mirror = 0.02f;
    internal const float SoilRoughness = 0.45f, PuddleRoughness = 0.08f;
    private const float FaintShare = 0.02f, ClearShare = 0.05f;

    // Higher than any eye, so nothing lies below a sea that the scene does not have.
    private const float NoSea = 1e9f;

    internal static WetGround Prepare(in RenderRain rain, in Matrix4x4 view, in RenderWater? water)
    {
        var eye = new Vector4(-Vector3.TransformNormal(view.Translation, Matrix4x4.Transpose(view)), rain.GroundWet);
        if (water is not { } sea)
            return new(eye, new(rain.Light, 0), new(0, 0, 0, NoSea));
        var distance = Math.Sqrt(sea.Eye.LengthSquared);
        return new(eye, new(rain.Light, (float)(0.5 / sea.RadiusMeters)), new((float)(sea.Eye.X / distance), (float)(sea.Eye.Y / distance),
            (float)(sea.Eye.Z / distance), (float)(distance - sea.RadiusMeters)));
    }

    /// <summary>Height above the sea. A parabola replaces the sphere, which is exact near the shore that one can see.</summary>
    internal float AboveSea(Vector3 local)
    {
        var away = local - Axis(Eye);
        var along = Vector3.Dot(away, Axis(Sea));
        return Sea.W + along + Sky.W * (away.LengthSquared() - along * along);
    }

    /// <summary>How wet a point is. The bed of the sea stays as it is, and waves have their own wet beach. Ground below a roof inside the map stays dry. Outside the map all ground counts as exposed.</summary>
    internal float Weight(in SnowGroundConstants frame, RenderRainGround ground, Vector3 local, Vector3 normal)
    {
        if (!(Eye.W > 0) || !float.IsFinite(local.X + local.Y + local.Z) || normal.LengthSquared() <= 0) return 0;
        var up = Axis(frame.UpMinimum);
        var slope = Vector3.Dot(Vector3.Normalize(normal), up);
        var wet = Eye.W * Smooth(-0.1f, 0.3f, slope) * Smooth(0, 0.5f, AboveSea(local));
        var position = new Vector3(Vector3.Dot(local, Axis(frame.EastStrength)), Vector3.Dot(local, Axis(frame.NorthMinimum)),
            Vector3.Dot(local, up)) + Axis(frame.Origin);
        var x = position.X - frame.NorthMinimum.W;
        var y = position.Y - frame.UpMinimum.W;
        if (!(x >= 0 && y >= 0 && x < RenderRainGround.Width && y < RenderRainGround.Width)) return wet;
        var top = ground.Tops[(int)y * RenderRainGround.Width + (int)x];
        var open = top == RenderRainGround.Covered ? 0f : 1;
        if (top is not (RenderRainGround.Open or RenderRainGround.Covered))
        {
            // One height stands for a square metre, so steep ground may lie far below it.
            var below = (top - 1) / RenderRainGround.StepsPerMeter - RenderRainGround.MaximumHeightMeters - position.Z;
            var tolerance = 0.5f + 1.5f * MathF.Min(MathF.Sqrt(Math.Clamp(1 - slope * slope, 0, 1)) / MathF.Max(slope, 0.1f), 1);
            open = 1 - Smooth(tolerance, tolerance + 0.5f, below);
        }
        var edge = MathF.Min(MathF.Min(x, y), MathF.Min(RenderRainGround.Width - x, RenderRainGround.Width - y));
        return wet * float.Lerp(1, open, Smooth(0, 2, edge));
    }

    /// <summary>Reflectance of the ground. Dark earth loses up to 45 % and white ground nothing.</summary>
    internal static Vector3 Color(Vector3 color, float wet) => color * float.Lerp(1,
        0.55f + 0.45f * Math.Clamp(Vector3.Dot(color, new(0.2126f, 0.7152f, 0.0722f)), 0, 1), wet);

    /// <summary>Share of a puddle from 0 to 1.</summary>
    /// <param name="height">Coarse layer of the fine structure, from about -1 to 1. Zero without fine structure.</param>
    internal static float Puddle(float height, float slope, float wet) =>
        Smooth(0.985f, 0.997f, slope) * Smooth(0.3f, 0.9f, wet) * Smooth(0.2f, 0.35f, -height);

    /// <summary>Puts the reflected scene in the place of the sky, as GroundReflection.hlsl does. Almost all light of ground with a
    /// small share is its own, so it follows no ray.</summary>
    /// <param name="share">Share of the sky in the light of the ground, from <see cref="Share"/>.</param>
    /// <param name="seen">The reflected scene, with its part of the reflection in w. The rest stays the sky.</param>
    internal Vector3 Reflect(Vector3 color, float share, Vector4 seen) => share <= FaintShare ? color :
        color + (Axis(seen) - seen.W * Axis(Sky)) * (share * Smooth(FaintShare, ClearShare, share));

    /// <summary>Share of the sky that the ground reflects.</summary>
    internal float Share(Vector3 local, Vector3 up, Vector3 normal, float puddle, float wet)
    {
        normal = Vector3.Normalize(Vector3.Lerp(normal, up, puddle));
        var view = Vector3.Normalize(Axis(Eye) - local);
        var rough = float.Lerp(SoilRoughness, PuddleRoughness, puddle);
        var mirror = float.Lerp(0.7f * wet, 1, puddle) * (Mirror + (1 - Mirror - rough) * MathF.Pow(1 - Math.Clamp(Vector3.Dot(normal, view), 0, 1), 5));
        // A direction that points into the ground sees the ground.
        return mirror * Math.Clamp(1 + 4 * Vector3.Dot(Vector3.Reflect(-view, normal), up), 0, 1);
    }

    /// <param name="color">Light that the ground scatters.</param>
    /// <param name="surface">Unit normal of the ground without the fine structure.</param>
    /// <param name="normal">Unit normal with the fine structure.</param>
    /// <param name="direct">Sunlight that reaches the point, without the angle of the surface.</param>
    internal Vector3 Light(Vector3 color, Vector3 local, Vector3 up, Vector3 surface, Vector3 normal, float puddle, float wet,
        Vector3 toLight, Vector3 direct)
    {
        // Like the light that the ground scatters, the glint ends where the ground turns away from the sun.
        direct *= Math.Clamp(8 * Vector3.Dot(surface, toLight), 0, 1);
        normal = Vector3.Normalize(Vector3.Lerp(normal, up, puddle));
        var rough = float.Lerp(SoilRoughness, PuddleRoughness, puddle);
        var cover = float.Lerp(0.7f * wet, 1, puddle);
        var view = Vector3.Normalize(Axis(Eye) - local);
        var facing = Math.Clamp(Vector3.Dot(normal, view), 0, 1);
        var mirror = cover * (Mirror + (1 - Mirror - rough) * MathF.Pow(1 - facing, 5));
        // A direction that points into the ground sees the ground.
        var sky = Math.Clamp(1 + 4 * Vector3.Dot(Vector3.Reflect(-view, normal), up), 0, 1);
        color = color * ((1 - 0.4f * puddle) * (1 - mirror)) + Axis(Sky) * (mirror * sky);
        var lit = Math.Clamp(Vector3.Dot(normal, toLight), 0, 1);
        if (!(lit > 0 && facing > 0)) return color;
        var middle = Vector3.Normalize(view + toLight);
        var aligned = Math.Clamp(Vector3.Dot(normal, middle), 0, 1);
        var along = Math.Clamp(Vector3.Dot(toLight, middle), 0, 1);
        var narrow = MathF.Pow(rough, 4);
        var spread = aligned * aligned * (narrow - 1) + 1;
        var fresnel = Mirror + (1 - Mirror) * MathF.Pow(1 - along, 5);
        var glint = narrow * fresnel / (4 * spread * spread * MathF.Max(along * along, 0.1f) * (rough * rough + 0.5f));
        return color + direct * (cover * lit * MathF.Min(glint, 16));
    }

    private static Vector3 Axis(Vector4 value) => new(value.X, value.Y, value.Z);

    private static float Smooth(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

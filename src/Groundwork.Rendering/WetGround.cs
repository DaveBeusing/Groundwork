using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>
/// CPU reference for terrain that rain has made wet. See WetGround.hlsli.
/// Water fills the pores, so wet ground is darker and reflects like rough water: little from above and much at a flat angle.
/// Puddles are smooth and level. They stand in the hollows of the fine structure, where the ground is almost flat.
/// </summary>
/// <param name="Eye">Place of the eye in the scene, then how wet exposed ground is.</param>
/// <param name="Sky">Radiance of the sky in a reflection.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WetGround(Vector4 Eye, Vector4 Sky)
{
    // Reflection of water straight from above.
    private const float Mirror = 0.02f;
    internal const float SoilRoughness = 0.45f, PuddleRoughness = 0.08f;

    internal static WetGround Prepare(in RenderRain rain, in Matrix4x4 view) =>
        new(new(-Vector3.TransformNormal(view.Translation, Matrix4x4.Transpose(view)), rain.GroundWet), new(rain.Light, 0));

    /// <summary>How wet a point is. Ground below a roof inside the map stays dry. Outside the map all ground counts as exposed.</summary>
    internal float Weight(in SnowGroundConstants frame, RenderRainGround ground, Vector3 local, Vector3 normal)
    {
        if (!(Eye.W > 0) || !float.IsFinite(local.X + local.Y + local.Z) || normal.LengthSquared() <= 0) return 0;
        var up = Axis(frame.UpMinimum);
        var slope = Vector3.Dot(Vector3.Normalize(normal), up);
        var wet = Eye.W * Smooth(-0.1f, 0.3f, slope);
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

    /// <param name="color">Light that the ground scatters.</param>
    /// <param name="normal">Unit normal with the fine structure.</param>
    /// <param name="direct">Sunlight that reaches the point, without the angle of the surface.</param>
    internal Vector3 Light(Vector3 color, Vector3 local, Vector3 up, Vector3 normal, float puddle, float wet, Vector3 toLight, Vector3 direct)
    {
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

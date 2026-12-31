using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>One of the two volumes around the camera. Its streaks wrap at the sides, where they are invisible.</summary>
internal readonly record struct RainVolume(float SizeMeters, float StreakMeters, float WidthMeters,
    float FadeInStart, float FadeInEnd, float FadeOutStart, float FadeOutEnd);

/// <summary>A visible streak relative to the camera in the upright frame of the rain.</summary>
internal readonly record struct RainStreak(Vector3 Bottom, float TopZ, float Opacity);

/// <summary>One of the two volumes of snow. A flake sways inside a circle, so it fades out before the side.</summary>
internal readonly record struct SnowVolume(float SizeMeters, float FlakeMeters, float SwayMeters,
    float FadeInStart, float FadeInEnd, float FadeOutStart, float FadeOutEnd);

/// <summary>A visible flake relative to the camera in the upright frame of the rain.</summary>
internal readonly record struct SnowFlake(Vector3 Center, float DiameterMeters, float Opacity);

/// <summary>Tail of the constant buffer in Rain.hlsl, behind the packed ground.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SnowConstants(Vector4 NearOffset, Vector4 FarOffset, Vector4 NearFall, Vector4 FarFall,
    Vector4 Sway);

/// <summary>Head of the constant buffer in Rain.hlsl. The packed ground follows it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct RainConstants(Matrix4x4 ToClip, Vector3 Light, float PixelTangent,
    Vector4 NearOffset, Vector4 FarOffset, Vector4 NearFall, Vector4 FarFall, Vector3 Eye, float Padding,
    int GroundX, int GroundY, int PaddingX, int PaddingY);

/// <summary>
/// CPU reference for the placement in Rain.hlsl. A streak follows from its number alone, without particles or a state
/// between frames. Large coordinates and times are reduced in double precision before the shader sees them.
/// </summary>
internal static class RainStreaks
{
    internal const int MaximumPerVolume = 16_384;
    internal const int Volumes = 2;
    internal const int GroundBytes = RenderRainGround.Columns * sizeof(ushort);
    internal const float Opacity = 0.3f;
    // Terminal speed of drops of about two to four millimetres.
    private static readonly double[] FallSpeeds = [7, 8, 9, 10];
    internal static readonly RainVolume Near = new(8, 0.4f, 0.004f, 0.3f, 0.8f, 3, 4);
    internal static readonly RainVolume Far = new(24, 0.9f, 0.012f, 3, 4, 9, 11);

    /// <summary>Streaks per volume. Fractions belong to a last streak that is still faint.</summary>
    internal static float Count(float strength) => MaximumPerVolume * strength * strength;

    internal static int VertexCount(float strength) => 6 * (int)MathF.Ceiling(Count(strength));

    /// <summary>Streaks per volume beside the frozen part.</summary>
    internal static float Count(in RenderRain rain) => Count(rain.Strength) * (1 - rain.Snow);

    /// <param name="view">Rotation of the camera. Its translation has no influence.</param>
    internal static RainConstants Prepare(in RenderRain rain, Matrix4x4 view, in Matrix4x4 projection,
        float verticalFieldOfView, int height)
    {
        view.Translation = Vector3.Zero;
        var north = Vector3.Cross(rain.Up, rain.East);
        var frame = new Matrix4x4(rain.East.X, rain.East.Y, rain.East.Z, 0, north.X, north.Y, north.Z, 0,
            rain.Up.X, rain.Up.Y, rain.Up.Z, 0, 0, 0, 0, 1);
        return new(frame * view * projection, rain.Light, 2 * MathF.Tan(verticalFieldOfView / 2) / height,
            Offset(rain, Near), Offset(rain, Far), Fall(rain, Near), Fall(rain, Far), rain.EyeMeters, 0,
            rain.Ground.MinimumX, rain.Ground.MinimumY, 0, 0);
    }

    internal static bool TryPlace(in RainConstants constants, RenderRainGround ground, int volume, int index, float count,
        out RainStreak streak)
    {
        streak = default;
        var shape = volume == 0 ? Near : Far;
        var offset = volume == 0 ? constants.NearOffset : constants.FarOffset;
        var fall = volume == 0 ? constants.NearFall : constants.FarFall;
        var (x, y, z) = Hash((uint)index, (uint)volume, 0x5261696e);
        var position = new Vector3(
            Wrap(Unit(x) - offset.X), Wrap(Unit(y) - offset.Y), Wrap(Unit(z) - fall[(int)(x & 3)])) * shape.SizeMeters -
            new Vector3(shape.SizeMeters / 2);
        var distance = position.Length();
        var opacity = Opacity * Smooth(shape.FadeInStart, shape.FadeInEnd, distance) *
            (1 - Smooth(shape.FadeOutStart, shape.FadeOutEnd, distance)) *
            Math.Clamp((count - index) / Math.Max(count / 16, 1), 0, 1);
        if (!(opacity > 0))
            return false;
        int column = (int)MathF.Floor(constants.Eye.X + position.X) - constants.GroundX,
            row = (int)MathF.Floor(constants.Eye.Y + position.Y) - constants.GroundY;
        if ((uint)column >= RenderRainGround.Width || (uint)row >= RenderRainGround.Width)
            return false;
        var top = ground.Tops[row * RenderRainGround.Width + column];
        if (top == RenderRainGround.Covered)
            return false;
        var bottom = position;
        if (top != RenderRainGround.Open)
            bottom.Z = MathF.Max(bottom.Z, (top - 1) / RenderRainGround.StepsPerMeter - RenderRainGround.MaximumHeightMeters - constants.Eye.Z);
        streak = new(bottom, position.Z + shape.StreakMeters, opacity);
        return streak.TopZ > bottom.Z;
    }

    private static Vector4 Offset(in RenderRain rain, in RainVolume shape) =>
        new(Reduce(rain.EyeMeters.X, shape.SizeMeters), Reduce(rain.EyeMeters.Y, shape.SizeMeters), 0, 0);

    // A streak sinks in the world, and the world sinks past a climbing camera.
    private static Vector4 Fall(in RenderRain rain, in RainVolume shape) => new(
        Reduce(rain.EyeMeters.Z + FallSpeeds[0] * rain.Seconds, shape.SizeMeters), Reduce(rain.EyeMeters.Z + FallSpeeds[1] * rain.Seconds, shape.SizeMeters),
        Reduce(rain.EyeMeters.Z + FallSpeeds[2] * rain.Seconds, shape.SizeMeters), Reduce(rain.EyeMeters.Z + FallSpeeds[3] * rain.Seconds, shape.SizeMeters));

    internal static float Reduce(double value, double period)
    {
        var turns = value / period;
        return (float)(turns - Math.Floor(turns));
    }

    internal static float Unit(uint value) => (value >> 8) * (1f / (1 << 24));
    internal static float Wrap(float value) => value - MathF.Floor(value);

    internal static float Smooth(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Jarzynski and Olano, Hash Functions for GPU Rendering, pcg3d.
    internal static (uint X, uint Y, uint Z) Hash(uint x, uint y, uint z)
    {
        unchecked
        {
            x = x * 1664525u + 1013904223u;
            y = y * 1664525u + 1013904223u;
            z = z * 1664525u + 1013904223u;
            x += y * z; y += z * x; z += x * y;
            x ^= x >> 16; y ^= y >> 16; z ^= z >> 16;
            x += y * z; y += z * x; z += x * y;
        }
        return (x, y, z);
    }
}

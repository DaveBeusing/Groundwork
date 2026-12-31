using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>
/// CPU reference for the flakes in Rain.hlsl. Like a streak, a flake follows from its number and the time alone. It falls
/// slowly and circles about its fall line.
/// </summary>
internal static class SnowFlakes
{
    internal const float Opacity = 0.85f;
    /// <summary>Slow flakes stand closer in the air than drops. As triangles, two cost the vertices of one streak.</summary>
    internal const int PerStreak = 2;
    internal const int VerticesPerFlake = 3;
    private const uint Seed = 0x536e6f77;
    private static readonly double[] FallSpeeds = [0.8, 1.05, 1.3, 1.6];
    // Seconds for one circle. The other half of the flakes circles backwards.
    private static readonly double[] SwayPeriods = [2.9, 3.7, 4.7, 6.1];
    internal static readonly SnowVolume Near = new(8, 0.013f, 0.10f, 0.5f, 1.2f, 2.8f, 3.8f);
    internal static readonly SnowVolume Far = new(24, 0.032f, 0.25f, 2.8f, 3.8f, 9, 11);

    /// <summary>Flakes per volume. Fractions belong to a last flake that is still faint.</summary>
    internal static float Count(in RenderRain rain) => PerStreak * RainStreaks.Count(rain.Strength) * rain.Snow;

    internal static SnowConstants Prepare(in RenderRain rain) => new(Offset(rain, Near), Offset(rain, Far),
        Fall(rain, Near), Fall(rain, Far),
        new(RainStreaks.Reduce(rain.Seconds, SwayPeriods[0]), RainStreaks.Reduce(rain.Seconds, SwayPeriods[1]),
            RainStreaks.Reduce(rain.Seconds, SwayPeriods[2]), RainStreaks.Reduce(rain.Seconds, SwayPeriods[3])));

    internal static bool TryPlace(in RainConstants constants, in SnowConstants snow, RenderRainGround ground, int volume,
        int index, float count, out SnowFlake flake)
    {
        flake = default;
        var shape = volume == 0 ? Near : Far;
        var offset = volume == 0 ? snow.NearOffset : snow.FarOffset;
        var fall = volume == 0 ? snow.NearFall : snow.FarFall;
        var (x, y, z) = RainStreaks.Hash((uint)index, (uint)volume, Seed);
        var center = new Vector3(RainStreaks.Wrap(RainStreaks.Unit(x) - offset.X), RainStreaks.Wrap(RainStreaks.Unit(y) - offset.Y),
            RainStreaks.Wrap(RainStreaks.Unit(z) - fall[(int)(x & 3)])) * shape.SizeMeters - new Vector3(shape.SizeMeters / 2);
        var turn = snow.Sway[(int)(y & 3)];
        var angle = 2 * MathF.PI * (((y & 4) != 0 ? -turn : turn) + (z & 255) * (1f / 256));
        center += new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0) * shape.SwayMeters;
        var distance = center.Length();
        var opacity = Opacity * RainStreaks.Smooth(shape.FadeInStart, shape.FadeInEnd, distance) *
            (1 - RainStreaks.Smooth(shape.FadeOutStart, shape.FadeOutEnd, distance)) *
            Math.Clamp((count - index) / Math.Max(count / 16, 1), 0, 1);
        if (!(opacity > 0))
            return false;
        int column = (int)MathF.Floor(constants.Eye.X + center.X) - constants.GroundX,
            row = (int)MathF.Floor(constants.Eye.Y + center.Y) - constants.GroundY;
        if ((uint)column >= RenderRainGround.Width || (uint)row >= RenderRainGround.Width)
            return false;
        var top = ground.Tops[row * RenderRainGround.Width + column];
        if (top == RenderRainGround.Covered || top != RenderRainGround.Open &&
            center.Z < (top - 1) / RenderRainGround.StepsPerMeter - RenderRainGround.MaximumHeightMeters - constants.Eye.Z)
            return false;
        flake = new(center, shape.FlakeMeters * (0.6f + 0.8f * ((x >> 2 & 63) / 63f)), opacity);
        return true;
    }

    private static Vector4 Offset(in RenderRain rain, in SnowVolume shape) =>
        new(RainStreaks.Reduce(rain.EyeMeters.X, shape.SizeMeters), RainStreaks.Reduce(rain.EyeMeters.Y, shape.SizeMeters), 0, 0);

    private static Vector4 Fall(in RenderRain rain, in SnowVolume shape)
    {
        var (height, seconds, size) = (rain.EyeMeters.Z, rain.Seconds, shape.SizeMeters);
        return new(RainStreaks.Reduce(height + FallSpeeds[0] * seconds, size), RainStreaks.Reduce(height + FallSpeeds[1] * seconds, size),
            RainStreaks.Reduce(height + FallSpeeds[2] * seconds, size), RainStreaks.Reduce(height + FallSpeeds[3] * seconds, size));
    }
}

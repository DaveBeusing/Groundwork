using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>A corner of a bolt in Lightning.hlsl. The last corner of a line has a negative light, so no ribbon leads on from there.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct LightningPoint(Vector3 Place, float Width, Vector3 Along, float Light);

/// <summary>The light of one flash on the ground.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct LightningGlow(Vector3 Middle, float SquaredReach, Vector3 Light, float Unused);

/// <summary>The light of one flash in cloud layers, as LayeredClouds.hlsli reads it. Lengths are planet radii.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CloudFlash(Vector4 Start, Vector4 Way, Vector4 Light);

/// <summary>Way, strokes and light of lightning. Lightning.hlsl repeats the light.</summary>
internal static class LightningBolt
{
    private const int MainSteps = 128, BranchSteps = 32, TwigSteps = 16, Branches = 6, Twigs = 4;
    /// <summary>Corners of one bolt at most.</summary>
    internal const int Points = MainSteps + 1 + Branches * (BranchSteps + 1) + Twigs * (TwigSteps + 1);
    /// <summary>A flash in the dark is many times brighter than the scene before it. This bounds the gain.</summary>
    internal const float MaximumGain = 1000;
    private const int MostStrokes = 3;

    /// <summary>Brightness from 0 to 1 at one moment. It depends on time alone, so it is the same at every frame rate.</summary>
    /// <returns>All strokes, and the first one alone. Branches only carry the first.</returns>
    internal static (float All, float First) Strokes(uint seed, float age)
    {
        if (!(age is >= 0 and < RenderFlash.DurationSeconds))
            return (0, 0);
        var strokes = 1 + (int)(Chance(seed, 0, 1).X * MostStrokes);
        var (all, first, start) = (0f, 0f, 0f);
        for (uint stroke = 0; stroke < strokes && start <= age; stroke++)
        {
            var chance = Chance(seed, stroke, 2);
            // It starts at once and fades within a few hundredths of a second. So an image in every 50 ms still shows each stroke.
            var light = (stroke == 0 ? 1 : 0.35f + 0.5f * chance.X) * MathF.Exp((start - age) / (0.035f + 0.025f * chance.Y));
            if (stroke == 0)
                first = light;
            all = MathF.Max(all, light);
            // The channel glows on after the last stroke.
            if (stroke == strokes - 1)
                all = MathF.Max(all, 0.25f * MathF.Exp((start - age) / 0.15f));
            start += 0.05f + 0.08f * chance.Z;
        }
        var end = Smooth((RenderFlash.DurationSeconds - age) / 0.2f);
        return (all * end, first * end);
    }

    /// <summary>One soft pulse with half the brightness and no fast change.</summary>
    internal static float Swell(float age) => !(age is >= 0 and < RenderFlash.DurationSeconds) ? 0 :
        0.5f * Smooth(age / 0.25f) * Smooth((RenderFlash.DurationSeconds - age) / 0.6f);

    /// <summary>Writes the lines of a bolt and returns the number of corners.</summary>
    internal static int Build(in RenderFlash flash, float level, float branchLevel, Span<LightningPoint> result)
    {
        Span<Vector3> main = stackalloc Vector3[MainSteps + 1];
        Span<Vector3> branch = stackalloc Vector3[BranchSteps + 1];
        Span<Vector3> twig = stackalloc Vector3[TwigSteps + 1];
        Bend(main, flash.Start, flash.End, flash.Seed, 3);
        var count = Write(main, flash, 1, 1, level, level, 0, 1, result);
        var length = (flash.End - flash.Start).Length();
        for (uint index = 0; index < Branches; index++)
        {
            var chance = Chance(flash.Seed, index, 4);
            // One after the other down the bolt, and shorter towards the ground.
            var from = (int)(MainSteps * (0.12f + 0.68f * (index + chance.X) / Branches));
            var begin = (float)from / MainSteps;
            var reach = length * (1 - begin) * (0.3f + 0.35f * chance.Y);
            var end = main[from] + Turn(Vector3.Normalize(main[from + 6] - main[from]), chance.Z, 0.55f + 0.35f * chance.X) * reach;
            Bend(branch, main[from], end, flash.Seed, 16 + index);
            var part = reach / length;
            count += Write(branch, flash, 0.45f, 0.15f, 0.35f * branchLevel, 0, begin, begin + part, result[count..]);
            if (index >= Twigs)
                continue;
            var side = 6 + (int)(12 * chance.Z);
            Bend(twig, branch[side], branch[side] + Turn(Vector3.Normalize(branch[side + 4] - branch[side]), chance.Y, 0.7f) * (0.35f * reach), flash.Seed, 32 + index);
            count += Write(twig, flash, 0.25f, 0.1f, 0.18f * branchLevel, 0, begin + part * side / BranchSteps, begin + part, result[count..]);
        }
        return count;
    }

    /// <summary>Splits a line at the middle, shifts the middle to the side, and does the same with both halves and half of the shift.</summary>
    private static void Bend(Span<Vector3> line, Vector3 start, Vector3 end, uint seed, uint salt)
    {
        (line[0], line[^1]) = (start, end);
        var shift = 0.13f * (end - start).Length();
        for (var step = (line.Length - 1) / 2; step > 0; step /= 2, shift /= 2)
            for (var index = step; index < line.Length; index += 2 * step)
            {
                var (before, after) = (line[index - step], line[index + step]);
                var chance = Chance(seed, (uint)index, salt);
                // Opposite shifts are as likely as each other, and a shift of nothing at all is rare.
                line[index] = (before + after) / 2 + Aside(Vector3.Normalize(after - before), chance.X) * (shift * (0.25f + 0.75f * chance.Y));
            }
    }

    private static int Write(ReadOnlySpan<Vector3> line, in RenderFlash flash, float wide, float narrow, float bright, float dim,
        float begin, float end, Span<LightningPoint> result)
    {
        var last = line.Length - 1;
        for (var index = 0; index <= last; index++)
        {
            var part = (float)index / last;
            var along = line[Math.Min(index + 1, last)] - line[Math.Max(index - 1, 0)];
            var seen = flash.HiddenPart == 0 ? 1 : Smooth((float.Lerp(begin, end, part) - flash.HiddenPart) / 0.08f + 1);
            var light = MathF.Max(float.Lerp(bright, dim, part) * seen, 1e-20f);
            result[index] = new(line[index], flash.WidthMeters * float.Lerp(wide, narrow, part), Vector3.Normalize(along), index == last ? -light : light);
        }
        return line.Length;
    }

    /// <summary>The flashes that light the ground, and their number.</summary>
    internal static int Glows(RenderLightning lightning, Span<LightningGlow> result)
    {
        var count = 0;
        foreach (ref readonly var flash in lightning.Flashes.AsSpan())
        {
            var light = flash.Light * lightning.Level(flash);
            if (light != Vector3.Zero)
                result[count++] = new((flash.Start + flash.End) / 2, (flash.End - flash.Start).LengthSquared(), light, 0);
        }
        return count;
    }

    /// <summary>The flashes that light cloud layers, and their number. The camera is the only place that the scene and the sky share.</summary>
    internal static int InClouds(RenderLightning lightning, in Matrix4x4 view, in RenderSky sky, Span<CloudFlash> result)
    {
        var forward = Vector3.Normalize(sky.Forward);
        var right = Vector3.Normalize(Vector3.Cross(forward, sky.Up));
        var up = Vector3.Cross(right, forward);
        var count = 0;
        foreach (ref readonly var flash in lightning.Flashes.AsSpan())
        {
            // The composite multiplies by the exposure. So a dense cloud beside the flash is as bright as a white wall there.
            var light = flash.Light * (lightning.Level(flash) / sky.Optical!.Value.Exposure);
            if (light == Vector3.Zero)
                continue;
            var start = Turned(flash.Start, view);
            var way = (Turned(flash.End, view) - start) / sky.PlanetRadiusMeters;
            result[count++] = new(new((sky.EyeMeters + start) / sky.PlanetRadiusMeters, 0), new(way, 1 / way.LengthSquared()), new(light, 0));
        }
        return count;

        // View space looks along negative z.
        Vector3 Turned(Vector3 place, in Matrix4x4 view)
        {
            var seen = Vector3.TransformNormal(place, view);
            return right * seen.X + up * seen.Y - forward * seen.Z;
        }
    }

    /// <summary>Light of a flash per unit of extinction in a cloud, at a position in planet radii.</summary>
    internal static Vector3 InCloud(in CloudFlash flash, Vector3 position)
    {
        var way = new Vector3(flash.Way.X, flash.Way.Y, flash.Way.Z);
        var away = position - new Vector3(flash.Start.X, flash.Start.Y, flash.Start.Z);
        away -= way * Math.Clamp(Vector3.Dot(away, way) * flash.Way.W, 0, 1);
        var share = 1 / (1 + 4 * flash.Way.W * away.LengthSquared());
        return new Vector3(flash.Light.X, flash.Light.Y, flash.Light.Z) * (share * share);
    }

    /// <summary>Light of a flash on a surface. Most comes straight from the bolt, and some from the clouds that it lights.</summary>
    internal static Vector3 Illuminate(in LightningGlow glow, Vector3 place, Vector3 normal, Vector3 up)
    {
        var toward = glow.Middle - place;
        var squared = toward.LengthSquared();
        var direct = MathF.Max(Vector3.Dot(normal, toward), 0) / MathF.Sqrt(MathF.Max(squared, 1e-6f));
        return glow.Light * (glow.SquaredReach / (glow.SquaredReach + squared) * (0.75f * direct + 0.25f * (0.5f + 0.5f * Vector3.Dot(normal, up))));
    }

    /// <summary>How many times brighter a surface becomes. Its color is not known any more, but the light that it had is.</summary>
    internal static Vector3 Gain(Vector3 flash, in RenderSunlight sun, Vector3 normal)
    {
        var before = sun.Direct * MathF.Max(Vector3.Dot(normal, sun.Direction), 0) + sun.Ambient;
        return Vector3.Min(flash / Vector3.Max(before, new(1e-4f)), new(MaximumGain));
    }

    /// <summary>Light that rain and snow around the camera send on.</summary>
    internal static Vector3 RainLight(RenderLightning? lightning)
    {
        if (lightning is not { Visible: true })
            return Vector3.Zero;
        Span<LightningGlow> glows = stackalloc LightningGlow[RenderLightning.Maximum];
        var sum = Vector3.Zero;
        foreach (ref readonly var glow in glows[..Glows(lightning, glows)])
            sum += glow.Light * (0.3f * glow.SquaredReach / (glow.SquaredReach + glow.Middle.LengthSquared()));
        return sum;
    }

    // A unit vector across a line, turned around it by a part of a whole turn.
    private static Vector3 Aside(Vector3 along, float turn)
    {
        var side = Vector3.Normalize(Vector3.Cross(along, MathF.Abs(along.Y) < 0.7f ? Vector3.UnitY : Vector3.UnitX));
        var (sine, cosine) = MathF.SinCos(MathF.Tau * turn);
        return side * cosine + Vector3.Cross(along, side) * sine;
    }

    private static Vector3 Turn(Vector3 along, float turn, float slope) => Vector3.Normalize(along + Aside(along, turn) * slope);

    private static float Smooth(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }

    // pcg3d by Jarzynski and Olano.
    private static Vector3 Chance(uint x, uint y, uint z)
    {
        (x, y, z) = (x * 1664525u + 1013904223u, y * 1664525u + 1013904223u, z * 1664525u + 1013904223u);
        x += y * z; y += z * x; z += x * y;
        x ^= x >> 16; y ^= y >> 16; z ^= z >> 16;
        x += y * z; y += z * x; z += x * y;
        return new Vector3(x >> 8, y >> 8, z >> 8) / 16777216f;
    }
}

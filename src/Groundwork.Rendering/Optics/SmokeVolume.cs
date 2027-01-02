using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

[InlineArray(SmokeVolume.Balls)]
internal struct SmokeBalls
{
    private Vector4 _first;
}

[InlineArray(SmokeVolume.Balls)]
internal struct SmokeStrengths
{
    private float _first;
}

/// <summary>One cloud in Smoke.hlsl. Places are in metres from the camera.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SmokeConstants
{
    /// <summary>A ball around everything.</summary>
    internal Vector3 Middle;
    internal float Radius;
    /// <summary>The box of the light grid.</summary>
    internal Vector3 BoxStart;
    internal float Extinction;
    internal Vector3 BoxSize;
    internal float Step;
    internal Vector3 Albedo;
    internal float Roughness;
    internal Vector3 NoiseOffset;
    internal float NoiseScale;
    internal Vector3 Up;
    internal float InverseSoftness;
    /// <summary>Middle and radius of the balls that make the shape.</summary>
    internal SmokeBalls Balls;
    internal SmokeStrengths Strengths;
    /// <summary>Cells of the light grid along each axis.</summary>
    internal float Cells;
    private Vector3 _unused;
}

/// <summary>Light around the smoke, as in Smoke.hlsl.</summary>
internal readonly record struct SmokeLight(Vector3 Direction, Vector3 Direct, Vector3 Ambient, float LampRange = 0, Vector3 Forward = default, RenderFog? Fog = null);

/// <summary>Optical depth to the sun and to the sky above, and the part of the sun that the ground lets through.</summary>
internal readonly record struct SmokeShade(float Sun, float Sky, float Open);

/// <summary>Shape and light of smoke. Smoke.hlsl repeats it.</summary>
/// <remarks>
/// A cloud is the smooth union of a few balls that move by a closed formula of age and seed. Billowy noise cuts its edge.
/// A coarse grid in the box of each cloud holds the optical depth to the sun and to the sky through all clouds.
/// A ray is split where it enters or leaves a cloud. Inside one part the same clouds overlap, so their extinction and light add up.
/// </remarks>
internal static class SmokeVolume
{
    internal const int Balls = 8;
    /// <summary>Cells of the light grid along each axis, and fewer for a cloud that is small in the image.</summary>
    internal const int LightCells = 24, MiddleCells = 16, FewestCells = 8;
    internal const int SunSteps = 10, SkySteps = 5;
    internal const int MostSteps = 96;
    internal const int NoiseTexels = 64;
    /// <summary>Less light than this through the smoke in front ends a ray.</summary>
    internal const float Opaque = 0.01f;
    private const int Orders = 4;
    /// <summary>Period of the noise in radii of the cloud. The largest billows are a quarter of it.</summary>
    private const float NoiseSize = 2;

    /// <summary>Writes the clouds that the image can show, always in the same order, and returns their number.</summary>
    /// <param name="corner">Tangent of the angle between <paramref name="forward"/> and a corner of the image.</param>
    internal static int Prepare(RenderSmokes smokes, Vector3 forward, float corner, Span<SmokeConstants> result)
    {
        Span<(float Size, int Index)> order = stackalloc (float, int)[RenderSmokes.Maximum];
        Span<SmokeConstants> kept = result[..RenderSmokes.Maximum];
        var (sine, cosine) = MathF.SinCos(MathF.Atan(corner));
        var count = 0;
        for (var index = 0; index < smokes.Smokes.Length; index++)
        {
            if (!smokes.Smokes[index].IsVisible)
                continue;
            var constants = Prepare(smokes.Smokes[index]);
            if (constants.Extinction <= 0)
                continue;
            var distance = constants.Middle.Length();
            var ahead = Vector3.Dot(constants.Middle, forward);
            // Distance to the cone around the image. Behind its tip the distance to the camera counts.
            var aside = MathF.Sqrt(MathF.Max(distance * distance - ahead * ahead, 0));
            if (distance > constants.Radius && aside * cosine - ahead * sine > constants.Radius)
                continue;
            var size = constants.Radius / MathF.Max(distance, constants.Radius);
            // A cloud of a tenth of its distance is about 200 pixels wide at 1080 lines.
            constants.Cells = size > 0.1f ? LightCells : size > 0.03f ? MiddleCells : FewestCells;
            var place = count;
            while (place > 0 && order[place - 1].Size < size)
                place--;
            if (place == RenderSmokes.Maximum)
                continue;
            count = Math.Min(count + 1, RenderSmokes.Maximum);
            for (var other = count - 1; other > place; other--)
                (order[other], kept[other]) = (order[other - 1], kept[other - 1]);
            (order[place], kept[place]) = ((size, index), constants);
        }
        // The sum of a few numbers depends on their order in the last bit. So the order comes from the clouds, not from the list.
        kept[..count].Sort(static (a, b) => Compare(a, b));
        return count;

        static int Compare(in SmokeConstants a, in SmokeConstants b)
        {
            return MemoryMarshal.Cast<SmokeConstants, float>(new ReadOnlySpan<SmokeConstants>(in a))
                .SequenceCompareTo(MemoryMarshal.Cast<SmokeConstants, float>(new ReadOnlySpan<SmokeConstants>(in b)));
        }
    }

    /// <summary>The part of the image that the clouds can cover, from -1 to 1 to the right and up.</summary>
    /// <param name="right">Axis of the image, as long as the tangent of half its width. The same holds for <paramref name="up"/>.</param>
    internal static (Vector2 Low, Vector2 High) Area(ReadOnlySpan<SmokeConstants> smokes, Vector3 forward, Vector3 right, Vector3 up)
    {
        var (low, high) = (new Vector2(1), new Vector2(-1));
        var (width, height) = (right.Length(), up.Length());
        foreach (ref readonly var smoke in smokes)
        {
            var ahead = Vector3.Dot(smoke.Middle, forward);
            var (left, across) = Span(Vector3.Dot(smoke.Middle, right) / width, ahead, smoke.Radius, width);
            var (down, rise) = Span(Vector3.Dot(smoke.Middle, up) / height, ahead, smoke.Radius, height);
            (low, high) = (Vector2.Min(low, new(left, down)), Vector2.Max(high, new(across, rise)));
        }
        return (Vector2.Max(low, new(-1)), Vector2.Min(high, new(1)));

        // The two lines from the camera that touch the ball, seen along the other axis.
        static (float, float) Span(float aside, float ahead, float radius, float tangent)
        {
            var distance = MathF.Sqrt(aside * aside + ahead * ahead);
            if (distance <= radius)
                return (-1, 1);
            var (angle, half) = (MathF.Atan2(aside, ahead), MathF.Asin(radius / distance));
            return (Edge(angle - half, tangent), Edge(angle + half, tangent));
        }

        static float Edge(float angle, float tangent) => angle <= -1.57f ? -1 : angle >= 1.57f ? 1 : MathF.Tan(angle) / tangent;
    }

    internal static SmokeConstants Prepare(in RenderSmoke smoke)
    {
        var result = new SmokeConstants
        {
            Cells = LightCells, Albedo = smoke.Albedo, Roughness = smoke.Roughness, Up = smoke.Up,
            // Smooth smoke keeps a soft edge. Billows are sharper.
            InverseSoftness = 1 / float.Lerp(0.5f, 0.12f, smoke.Roughness),
        };
        var side = Vector3.Normalize(Vector3.Cross(MathF.Abs(smoke.Up.Y) < 0.7f ? Vector3.UnitY : Vector3.UnitX, smoke.Up));
        var front = Vector3.Cross(smoke.Up, side);
        float size, fade;
        if (smoke.Shape == SmokeShape.Column)
        {
            (size, fade) = (smoke.RadiusMeters, 1);
            var turns = (double)smoke.AgeSeconds / smoke.LifeSeconds;
            for (var index = 0; index < Balls; index++)
            {
                var place = turns + (double)index / Balls;
                var turn = Math.Floor(place);
                var part = (float)(place - turn);
                var born = smoke.AgeSeconds - part * smoke.LifeSeconds;
                var chance = Chance(smoke.Seed, (uint)index, (uint)(long)turn);
                var radius = smoke.RadiusMeters * (0.16f + 0.84f * part);
                // Gas starts fast and narrow. Further up it is slower for its size.
                var rise = smoke.RiseMeters * MathF.Pow(part, 1.25f);
                result.Balls[index] = new(smoke.Position + smoke.Up * rise + smoke.Wind * (part * smoke.LifeSeconds) +
                    (side * (chance.X - 0.5f) + front * (chance.Z - 0.5f)) * (0.7f * radius * part), radius * (0.85f + 0.3f * chance.Y));
                result.Strengths[index] = born < 0 || born > smoke.EmitSeconds ? 0 : Smooth(part / 0.06f) * (1 - Smooth((part - 0.45f) / 0.55f));
            }
        }
        else
        {
            var part = smoke.AgeSeconds / smoke.LifeSeconds;
            // The burst takes a twentieth of the life, and the slow growth all of it.
            size = smoke.RadiusMeters * (0.55f * (1 - MathF.Exp(-20 * part)) + 0.1f + 0.35f * MathF.Sqrt(part));
            fade = 1 - Smooth((part - 0.25f) / 0.75f);
            var middle = smoke.Position + smoke.Wind * smoke.AgeSeconds + smoke.Up * (smoke.RiseMeters * (1 - (1 - part) * (1 - part)));
            for (var index = 0; index < Balls; index++)
            {
                var chance = Chance(smoke.Seed, (uint)index, 0);
                // One ball in the middle and the others around it, spread evenly by the golden angle.
                var height = index == 0 ? 0 : 1 - 2 * (index - 0.5f) / (Balls - 1);
                var (sine, cosine) = MathF.SinCos(2.3999632f * index + 0.5f * chance.Z + MathF.Tau * smoke.Seed / 4294967296f);
                var around = MathF.Sqrt(1 - height * height);
                var direction = index == 0 ? Vector3.Zero : side * (around * cosine) + front * (around * sine) + smoke.Up * height;
                result.Balls[index] = new(middle + direction * (size * (0.3f + 0.3f * chance.X)), size * (index == 0 ? 0.68f : 0.38f + 0.24f * chance.Y));
                result.Strengths[index] = 1;
            }
        }
        result.Extinction = fade * smoke.Thickness / (2 * size);
        result.NoiseScale = 1 / (NoiseSize * size);
        // The billows drift up through the cloud, so it seems to roll, and with the gas of a column. Whole periods of the noise drop out
        // on each axis.
        var (life, ahead) = ((double)smoke.AgeSeconds / smoke.LifeSeconds, smoke.Shape == SmokeShape.Column
            ? (smoke.Up * smoke.RiseMeters + smoke.Wind * smoke.LifeSeconds) * result.NoiseScale : smoke.Up * 0.5f);
        var drift = new Vector3(Part(life * ahead.X), Part(life * ahead.Y), Part(life * ahead.Z));
        var anchor = smoke.Shape == SmokeShape.Column ? smoke.Position : Xyz(result.Balls[0]);
        result.NoiseOffset = Chance(smoke.Seed, 77, 0) - drift - anchor * result.NoiseScale;
        Enclose(ref result);
        return result;
    }

    /// <summary>Sets the box, the ball around it and the length of a step.</summary>
    internal static void Enclose(ref SmokeConstants smoke)
    {
        var (low, high) = (new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));
        var smallest = float.PositiveInfinity;
        for (var index = 0; index < Balls; index++)
        {
            if (smoke.Strengths[index] <= 0)
                continue;
            var ball = smoke.Balls[index];
            (low, high) = (Vector3.Min(low, Xyz(ball) - new Vector3(ball.W)), Vector3.Max(high, Xyz(ball) + new Vector3(ball.W)));
            smallest = MathF.Min(smallest, ball.W);
        }
        if (!(high.X > low.X))
        {
            smoke.Extinction = 0;
            return;
        }
        (smoke.BoxStart, smoke.BoxSize, smoke.Middle) = (low, high - low, (low + high) / 2);
        smoke.Radius = 0;
        for (var index = 0; index < Balls; index++)
            if (smoke.Strengths[index] > 0)
                smoke.Radius = MathF.Max(smoke.Radius, (Xyz(smoke.Balls[index]) - smoke.Middle).Length() + smoke.Balls[index].W);
        // Fine enough for the billows, for the smallest ball and for the way that light takes into thick smoke, where a ray ends
        // after a few steps. The limit keeps the longest way through the cloud below the largest number of steps.
        smoke.Step = MathF.Max(MathF.Min(MathF.Min(0.12f / MathF.Max(smoke.NoiseScale, 1e-6f), 0.4f * smallest), 0.45f / MathF.Max(smoke.Extinction, 1e-9f)),
            smoke.Radius / 40);
    }

    /// <summary>Part of the full extinction at a place, from 0 to 1, and the noise there.</summary>
    internal static (float Density, float Noise) Sample(in SmokeConstants smoke, Vector3 place)
    {
        var free = 1f;
        for (var index = 0; index < Balls; index++)
        {
            var ball = smoke.Balls[index];
            var offset = place - Xyz(ball);
            free *= 1 - smoke.Strengths[index] * Math.Clamp(1 - Vector3.Dot(offset, offset) / (ball.W * ball.W), 0, 1);
        }
        if (free >= 1)
            return (0, 0);
        var noise = smoke.Roughness > 0 ? Noise(place * smoke.NoiseScale + smoke.NoiseOffset) : 1;
        return (Math.Clamp(((1 - free) * (1 - free) - smoke.Roughness * (1 - noise)) * smoke.InverseSoftness, 0, 1), noise);
    }

    /// <summary>The part of a ray between the first and the last ball, in metres, or an empty part.</summary>
    internal static (float From, float To) Cross(in SmokeConstants smoke, Vector3 start, Vector3 direction, float limit)
    {
        var (from, to) = (float.PositiveInfinity, float.NegativeInfinity);
        var middle = smoke.Middle - start;
        var along = Vector3.Dot(middle, direction);
        if ((middle - direction * along).LengthSquared() >= smoke.Radius * smoke.Radius)
            return (0, 0);
        for (var index = 0; index < Balls; index++)
        {
            var ball = smoke.Balls[index];
            var offset = Xyz(ball) - start;
            var near = Vector3.Dot(offset, direction);
            var half = ball.W * ball.W - (offset - direction * near).LengthSquared();
            if (half <= 0 || smoke.Strengths[index] <= 0)
                continue;
            half = MathF.Sqrt(half);
            (from, to) = (MathF.Min(from, near - half), MathF.Max(to, near + half));
        }
        (from, to) = (MathF.Max(from, 0), MathF.Min(to, limit));
        return from < to ? (from, to) : (0, 0);
    }

    /// <summary>Optical depth of all clouds from a place along a direction.</summary>
    internal static float Depth(ReadOnlySpan<SmokeConstants> smokes, Vector3 start, Vector3 direction, int steps)
    {
        var sum = 0f;
        foreach (ref readonly var smoke in smokes)
        {
            var (from, to) = Cross(smoke, start, direction, float.PositiveInfinity);
            var length = (to - from) / (steps * steps);
            if (length <= 0)
                continue;
            // Steps grow with the distance. What is close by decides how bright the lit side is.
            var density = 0f;
            for (var step = 0; step < steps; step++)
                density += (2 * step + 1) * Sample(smoke, start + direction * (from + (step * (step + 1) + 0.5f) * length)).Density;
            sum += density * length * smoke.Extinction;
        }
        return sum;
    }

    /// <summary>The light grid of one cloud. Nothing but smoke shades it here.</summary>
    /// <param name="size">Cells along each axis, or zero for those of the cloud. More of them and a larger <paramref name="fine"/> check the grid of the graphics card.</param>
    internal static SmokeShade[] Shade(ReadOnlySpan<SmokeConstants> smokes, int index, Vector3 sun, int size = 0, int fine = 1)
    {
        var smoke = smokes[index];
        if (size == 0) size = (int)smoke.Cells;
        var copy = smokes.ToArray();
        var cells = new SmokeShade[size * size * size];
        Parallel.For(0, size, z =>
        {
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var place = smoke.BoxStart + smoke.BoxSize * (new Vector3(x, y, z) + new Vector3(0.5f)) / size;
                cells[(z * size + y) * size + x] = new(Depth(copy, place, sun, SunSteps * fine), Depth(copy, place, smoke.Up, SkySteps * fine), 1);
            }
        });
        return cells;
    }

    internal static SmokeShade ReadShade(SmokeShade[] cells, in SmokeConstants smoke, Vector3 place)
    {
        var size = (int)MathF.Round(MathF.Cbrt(cells.Length));
        var at = Vector3.Clamp((place - smoke.BoxStart) / smoke.BoxSize * size - new Vector3(0.5f), Vector3.Zero, new(size - 1));
        int x = Math.Min((int)at.X, size - 2), y = Math.Min((int)at.Y, size - 2), z = Math.Min((int)at.Z, size - 2);
        var sum = Vector3.Zero;
        for (var corner = 0; corner < 8; corner++)
        {
            int i = corner & 1, j = corner >> 1 & 1, k = corner >> 2;
            var cell = cells[((z + k) * size + y + j) * size + x + i];
            sum += new Vector3(cell.Sun, cell.Sky, cell.Open) * (Weight(at.X - x, i) * Weight(at.Y - y, j) * Weight(at.Z - z, k));
        }
        return new(sum.X, sum.Y, sum.Z);

        static float Weight(float part, int side) => side == 0 ? 1 - part : part;
    }

    /// <summary>Brightness of the light that the gas turns into each direction, for one to four times scattered light.
    /// Each further time keeps less of the direction. Seven tenths go ahead and the rest to all sides and back.</summary>
    internal static Vector4 Phases(float cosine)
    {
        var result = Vector4.Zero;
        var keep = 1f;
        for (var order = 0; order < Orders; order++, keep *= 0.5f)
            result[order] = 0.7f * Turned(cosine, 0.65f * keep) + 0.3f * Turned(cosine, -0.25f * keep);
        return result;

        // One in the mean over all directions.
        static float Turned(float cosine, float g) => (1 - g * g) / MathF.Pow(1 + g * g - 2 * g * cosine, 1.5f);
    }

    /// <summary>Radiance that thick gas sends to the eye, for each part of the light that it takes away.</summary>
    internal static Vector3 Source(in SmokeConstants smoke, in SmokeShade shade, float noise, in SmokeLight light, in Vector4 phases, float through, float distance)
    {
        var direct = light.Direct * shade.Open;
        var depth = shade.Sun;
        if (light.LampRange > 0)
        {
            // The light of the lamp comes the same way as the view.
            direct = light.Direct * (light.LampRange * light.LampRange / (light.LampRange * light.LampRange + distance * distance));
            depth = -MathF.Log(MathF.Max(through, Opaque));
        }
        // The grid is too coarse for single billows. The noise says how deep a place lies between them.
        var crease = smoke.Roughness * (1 - noise);
        depth += 4 * crease;
        var sum = Vector3.Zero;
        var (albedo, reach) = (smoke.Albedo, 1f);
        for (var order = 0; order < Orders; order++, reach *= 0.4f)
        {
            sum += albedo * (phases[order] * MathF.Exp(-depth * reach));
            albedo *= 0.8f * smoke.Albedo;
        }
        var sky = 0.3f + 0.7f * MathF.Exp(-0.5f * shade.Sky);
        return direct * sum * 0.25f + light.Ambient * smoke.Albedo * (sky * (1 - 0.6f * crease));
    }

    /// <summary>Light that the smoke sends along a ray, and the part of the light behind it that passes.</summary>
    /// <param name="direction">Unit vector from the camera.</param>
    /// <param name="shift">Place of the samples in their steps, from 0 to 1.</param>
    /// <param name="fine">Divides the steps for a more exact result.</param>
    internal static (Vector3 Radiance, float Through) Integrate(ReadOnlySpan<SmokeConstants> smokes, SmokeShade[][] shades, in SmokeLight light,
        Vector3 direction, float limit, float shift = 0.5f, int fine = 1)
    {
        Span<(float From, float To)> parts = stackalloc (float, float)[smokes.Length];
        for (var index = 0; index < smokes.Length; index++)
            parts[index] = Cross(smokes[index], Vector3.Zero, direction, limit);
        var phases = Phases(Vector3.Dot(direction, light.LampRange > 0 ? -direction : light.Direction));
        var (radiance, through, place, left) = (Vector3.Zero, 1f, 0f, MostSteps * fine);
        while (left > 0 && through > Opaque)
        {
            // The part up to the next place where a cloud begins or ends.
            var (next, step, active) = (float.PositiveInfinity, float.PositiveInfinity, 0u);
            for (var index = 0; index < smokes.Length; index++)
            {
                var (from, to) = parts[index];
                if (to <= place)
                    continue;
                if (from > place)
                    next = MathF.Min(next, from);
                else
                {
                    next = MathF.Min(next, to);
                    step = MathF.Min(step, smokes[index].Step);
                    active |= 1u << index;
                }
            }
            if (next == float.PositiveInfinity)
                break;
            if (active != 0)
            {
                // One more, because a new step moves all others, and that shows most in a short part.
                var steps = Math.Clamp((int)MathF.Ceiling((next - place) / step * fine) + 1, 1, left);
                left -= steps;
                var length = (next - place) / steps;
                for (var at = 0; at < steps && through > Opaque; at++)
                {
                    var distance = place + (at + shift) * length;
                    var (extinction, source) = (0f, Vector3.Zero);
                    for (var index = 0; index < smokes.Length; index++)
                    {
                        if ((active >> index & 1) == 0)
                            continue;
                        ref readonly var smoke = ref smokes[index];
                        var (density, noise) = Sample(smoke, direction * distance);
                        if (density <= 0)
                            continue;
                        density *= smoke.Extinction;
                        extinction += density;
                        source += density * Source(smoke, ReadShade(shades[index], smoke, direction * distance), noise, light, phases, through, distance);
                    }
                    if (extinction <= 0)
                        continue;
                    if (light.Fog is { } fog)
                    {
                        var depth = distance * Vector3.Dot(direction, light.Forward);
                        var haze = fog.MaxOpacity * Math.Clamp((depth - fog.StartDepthMeters) / (fog.EndDepthMeters - fog.StartDepthMeters), 0, 1);
                        source = Vector3.Lerp(source, fog.Color * extinction, haze);
                    }
                    var passes = MathF.Exp(-extinction * length);
                    radiance += source * (through * (1 - passes) / extinction);
                    through *= passes;
                }
            }
            place = next;
        }
        // What little is left would show a bright scene behind thick smoke.
        return (radiance, MathF.Max(through - Opaque, 0) / (1 - Opaque));
    }

    /// <summary>Round billows in three sizes that repeat after one in each direction. Near 1 in the middle of a billow and 0 between them.</summary>
    internal static float NoiseField(Vector3 place) =>
        Math.Clamp((0.52f * Billows(place, 4, 0) + 0.29f * Billows(place, 8, 1) + 0.19f * Billows(place, 16, 2) - 0.3f) / 0.6f, 0, 1);

    private static float Billows(Vector3 place, int cells, uint seed)
    {
        place *= cells;
        int x = (int)MathF.Floor(place.X), y = (int)MathF.Floor(place.Y), z = (int)MathF.Floor(place.Z);
        var nearest = 4f;
        for (var index = 0; index < 27; index++)
        {
            int i = x + index % 3 - 1, j = y + index / 3 % 3 - 1, k = z + index / 9 - 1;
            var offset = new Vector3(i, j, k) + Chance((uint)((i + cells) % cells), (uint)((j + cells) % cells), (uint)((k + cells) % cells) | seed << 8) - place;
            nearest = MathF.Min(nearest, offset.LengthSquared());
        }
        return 1 - MathF.Min(nearest, 1);
    }

    private static readonly Lazy<byte[]> s_noise = new(() =>
    {
        var texels = new byte[NoiseTexels * NoiseTexels * NoiseTexels];
        Parallel.For(0, NoiseTexels, z =>
        {
            for (var y = 0; y < NoiseTexels; y++)
            for (var x = 0; x < NoiseTexels; x++)
                texels[(z * NoiseTexels + y) * NoiseTexels + x] = (byte)(255 * NoiseField((new Vector3(x, y, z) + new Vector3(0.5f)) / NoiseTexels) + 0.5f);
        });
        return texels;
    });

    /// <summary>The noise as the filter of the graphics card reads it. One is a whole period.</summary>
    internal static float Noise(Vector3 place)
    {
        var texels = s_noise.Value;
        place = place * NoiseTexels - new Vector3(0.5f);
        var floor = new Vector3(MathF.Floor(place.X), MathF.Floor(place.Y), MathF.Floor(place.Z));
        var part = place - floor;
        int x = (int)floor.X, y = (int)floor.Y, z = (int)floor.Z;
        return float.Lerp(Plane(z), Plane(z + 1), part.Z) / 255;

        float Plane(int k) => float.Lerp(Row(y, k), Row(y + 1, k), part.Y);
        float Row(int j, int k) => float.Lerp(Texel(x, j, k), Texel(x + 1, j, k), part.X);
        float Texel(int i, int j, int k) => texels[((k & NoiseTexels - 1) * NoiseTexels + (j & NoiseTexels - 1)) * NoiseTexels + (i & NoiseTexels - 1)];
    }

    /// <summary>Three even numbers from 0 to below 1.</summary>
    internal static Vector3 Chance(uint x, uint y, uint z)
    {
        // pcg3d by Jarzynski and Olano.
        (x, y, z) = (x * 1664525u + 1013904223u, y * 1664525u + 1013904223u, z * 1664525u + 1013904223u);
        x += y * z; y += z * x; z += x * y;
        x ^= x >> 16; y ^= y >> 16; z ^= z >> 16;
        x += y * z; y += z * x; z += x * y;
        return new Vector3(x >> 8, y >> 8, z >> 8) / 16777216f;
    }

    internal static Vector3 Xyz(Vector4 value) => new(value.X, value.Y, value.Z);

    private static float Part(double value) => (float)(value - Math.Floor(value));

    private static float Smooth(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }
}

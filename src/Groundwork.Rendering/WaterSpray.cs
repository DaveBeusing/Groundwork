using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>A cloud of drops that a breaking wave throws up. Spray.hlsl draws it as a disc towards the camera.</summary>
/// <param name="Position">Relative to the camera.</param>
/// <param name="Seed">From 0 to 1. Different clouds have different drops.</param>
/// <param name="Base">Height of the disc over the water below it. Drops end there.</param>
/// <param name="Age">From 0 to 1. Dense water tears into single drops.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SprayPuff(Vector3 Position, float Radius, float Opacity, float Age, float Seed, float Base);

/// <summary>
/// Spray of breaking waves, without any state. Places on the sea ask in turn whether a crest breaks at them. If so, drops fly
/// from there until the next turn. Everything follows from place and time, so a pause holds the drops in the air.
/// </summary>
internal static class WaterSpray
{
    internal const int Maximum = 512;
    private const double SiteMeters = 2.5;
    private const int Reach = 22;
    private const float PeriodSeconds = 5, LifeSeconds = 1.6f;
    // From the middle outwards. If there are more clouds than fit, the farthest are missing.
    private static readonly (sbyte X, sbyte Y)[] Sites = [.. Enumerable.Range(0, (2 * Reach + 1) * (2 * Reach + 1))
        .Select(index => (X: index % (2 * Reach + 1) - Reach, Y: index / (2 * Reach + 1) - Reach))
        .Where(site => site.X * site.X + site.Y * site.Y <= Reach * Reach)
        .OrderBy(site => site.X * site.X + site.Y * site.Y).Select(site => ((sbyte)site.X, (sbyte)site.Y))];
    // Camera heights from which no drop can be told apart.
    internal const float MaximumAltitude = 60;

    internal static bool CanSpray(in RenderWater water, float altitude) =>
        !water.Simple && water.Wind > 0.15f && altitude is >= 0 and < MaximumAltitude;

    /// <summary>Fills the clouds from the farthest to the nearest and returns their number.</summary>
    internal static int Fill(in RenderWater water, in WaterConstants sea, Span<SprayPuff> puffs)
    {
        if (!CanSpray(water, sea.Altitude) || sea.FoamShare == 0)
            return 0;
        var wind = WaterSurface.Wind(sea.Up, water.WindDirection);
        var width = sea.Right.Length();
        var count = 0;
        // A grid on the side of a cube around the planet. It stays in the world, and only a far journey changes the side.
        var side = Math.Abs(sea.Up.X) > Math.Abs(sea.Up.Y) ? Math.Abs(sea.Up.X) > Math.Abs(sea.Up.Z) ? 0 : 2 :
            Math.Abs(sea.Up.Y) > Math.Abs(sea.Up.Z) ? 1 : 2;
        var (a, b, c) = side switch { 0 => (water.Eye.Y, water.Eye.Z, water.Eye.X), 1 => (water.Eye.Z, water.Eye.X, water.Eye.Y),
            _ => (water.Eye.X, water.Eye.Y, water.Eye.Z) };
        var scale = water.RadiusMeters / Math.Abs(c);
        int middleX = (int)Math.Floor(a * scale / SiteMeters), middleY = (int)Math.Floor(b * scale / SiteMeters);
        foreach (var site in Sites)
        {
            int x = middleX + site.X, y = middleY + site.Y;
            var hash = Hash((uint)x, (uint)y, (uint)side + (c < 0 ? 3u : 0));
            var turn = water.Seconds / PeriodSeconds + Unit(hash.X);
            var index = Math.Floor(turn);
            var age = (float)((turn - index) * PeriodSeconds);
            if (age >= LifeSeconds)
                continue;
            hash = Hash(hash.X, hash.Y, (uint)(long)index);
            double u = (x + Unit(hash.X)) * SiteMeters, v = (y + Unit(hash.Y)) * SiteMeters, w = Math.Sign(c) * water.RadiusMeters;
            var length = water.RadiusMeters / Math.Sqrt(u * u + v * v + w * w);
            (u, v, w) = (u * length, v * length, w * length);
            var (px, py, pz) = side switch { 0 => (w, u, v), 1 => (v, w, u), _ => (u, v, w) };
            var place = new Vector3((float)(px - water.Eye.X), (float)(py - water.Eye.Y), (float)(pz - water.Eye.Z));
            var distance = place.Length();
            // Most places lie outside of the image. The clouds fly up to four metres away from them.
            var ahead = MathF.Max(Vector3.Dot(place, sea.Forward), 0);
            if (Vector3.Dot(place, sea.Forward) < -4 ||
                MathF.Abs(Vector3.Dot(place, sea.Right)) > (ahead * width + 5 * MathF.Sqrt(1 + width * width)) * width)
                continue;
            var near = Smooth(2.5f, 6, distance) * (1 - Smooth(38, 54, distance));
            if (!(near > 0) || InLake(water, px, py, pz))
                continue;

            var ground = water.Shore is { } shore ? shore.Height(new((float)(px - shore.Center.X), (float)(py - shore.Center.Y),
                (float)(pz - shore.Center.Z))) : null;
            if (ground > -0.05f)
                continue;
            var shallow = ground is { } height ? 1 - Smooth(0, 5 * sea.WaveSpread, -height) : 0;
            // The crest that broke when this turn began.
            var direction = place / distance;
            var crest = WaterSurface.Before(sea, direction, distance, age, WaterSurface.Groups(sea, direction, distance));
            var strength = Smooth(0, 1.2f, crest - (sea.FoamEdge + 0.1f - 2.2f * shallow));
            if (!(strength > 0) || Covered(sea, px, py, pz, water.RadiusMeters))
                continue;

            // Waves are as high as in the image: lower over shallow ground.
            var up = new Vector3((float)(px / water.RadiusMeters), (float)(py / water.RadiusMeters), (float)(pz / water.RadiusMeters));
            var deep = ground is { } bed ? Smooth(0, 6 * sea.WaveSpread, -bed) : 1;
            var start = crest * sea.WaveSpread * (0.25f + 0.75f * deep);
            var force = MathF.Sqrt(sea.WaveSpread / 0.3f) * (0.6f + 0.6f * strength);
            // The clouds stand side by side along the crest.
            var along = Vector3.Cross(up, wind);
            // Close clouds fill the image, and far ones are small. Both need fewer. The last one fades, so none jumps.
            var drops = 2.5f + 4.5f * Smooth(2, 10, distance) * (1 - 0.7f * Smooth(14, 45, distance));
            for (var drop = 0; drop < drops && count < puffs.Length; drop++)
            {
                hash = Hash(hash.Z, hash.X, (uint)drop);
                float rise = (1.2f + 2 * Unit(hash.X)) * force, blown = (1.2f + 3.5f * water.Wind) * (0.5f + Unit(hash.Y));
                var aside = (2 * Unit(hash.Z) - 1) * 0.9f;
                // Drops fall slower than stones, because the air holds them.
                var over = start + rise * age - 2.9f * age * age;
                var radius = (0.3f + 0.75f * age) * (0.6f + 0.7f * Unit(hash.Z * 31)) * force;
                if (over < -0.6f * radius)
                    continue;
                var faded = 1 - age / LifeSeconds;
                puffs[count++] = new(place + up * over + wind * (blown * age) + along * (aside * (2 + age)), radius,
                    0.8f * MathF.Min(drops - drop, 1) * strength * near * faded * Smooth(0, 0.12f, age), age / LifeSeconds, Unit(hash.Y * 17), over - 0.3f * start);
            }
        }
        puffs[..count].Sort(static (left, right) => right.Position.LengthSquared().CompareTo(left.Position.LengthSquared()));
        return count;
    }

    /// <summary>
    /// Radiance of the drops: the light of foam, and sunlight from all sides, because it passes through them. Clouds dim the
    /// second part alone.
    /// </summary>
    internal static (Vector3 Sky, Vector3 Sun) Light(in WaterConstants sea)
    {
        var height = Vector3.Dot(sea.Sun, sea.Up);
        var albedo = new Vector3(.86f, .89f, .90f);
        return (albedo * sea.IceLight, albedo * sea.SunLight * (Smooth(-0.02f, 0.1f, height) * (0.45f + 0.45f * MathF.Max(height, 0))));
    }

    // A lake has waves too small for spray, and no drop of the sea flies over it.
    private static bool InLake(in RenderWater water, double x, double y, double z)
    {
        for (var index = 0; index < (water.Lakes?.Count ?? 0); index++)
        {
            var lake = water.Lakes![index];
            if (new PropPoint(x / water.RadiusMeters - lake.Axis.X, y / water.RadiusMeters - lake.Axis.Y,
                z / water.RadiusMeters - lake.Axis.Z).LengthSquared * water.RadiusMeters * water.RadiusMeters < lake.RadiusMeters * lake.RadiusMeters)
                return true;
        }
        return false;
    }

    // Ice calms the sea. Its exact edge has noise, so spray ends where the first floes can drift.
    private static bool Covered(in WaterConstants sea, double x, double y, double z, double radius)
    {
        if (sea.IceCover == 0)
            return false;
        var normal = new Vector3((float)(x / radius), (float)(y / radius), (float)(z / radius));
        return WaterSurface.IceShare(sea, normal) > -0.45f;
    }

    private static (uint X, uint Y, uint Z) Hash(uint x, uint y, uint z)
    {
        unchecked
        {
            (x, y, z) = (x * 1664525u + 1013904223u, y * 1664525u + 1013904223u, z * 1664525u + 1013904223u);
            x += y * z;
            y += z * x;
            z += x * y;
            (x, y, z) = (x ^ x >> 16, y ^ y >> 16, z ^ z >> 16);
            x += y * z;
            y += z * x;
            z += x * y;
            return (x, y, z);
        }
    }

    private static float Unit(uint value) => (value >> 8) * (1f / (1 << 24));

    private static float Smooth(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

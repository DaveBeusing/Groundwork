using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Allocation-free CPU reference for layered clouds; Shaders/CloudLayers.hlsli is its twin and must keep
/// the same arithmetic. The shader reads the noise from two textures, this type calculates it. A column value on the layer base decides where a cloud stands and how tall it grows,
/// cellular noise then carves the volume. No terrain query, history or resource is involved.</summary>
public static class CloudLayerField
{
    /// <summary>Lattice corners per view sample inside a cloud, and per layer: up to 32 for the column, 24 for the carving.
    /// A sample outside every column stops after the column.</summary>
    public const int MaximumLatticeSamplesPerLayer = 56;

    /// <summary>Mean cosine of scattering by cloud droplets in sunlight. It decides how much light a deck lets through.</summary>
    public const float DropletAsymmetry = 0.85f;

    /// <summary>Share of the sunlight that reaches the eye after many scatterings. Authored by eye with the three
    /// lower orders, so that a sunlit cumulus stays just below a white surface and keeps its folds.</summary>
    public const float DiffuseShare = 0.3f;

    // Mean of the bulges, so that deeper folds keep the size of a cloud.
    private const float BulgeMean = 0.453f;

    /// <summary>Extinction per metre at a canonical planet position, summed over all layers.</summary>
    public static bool TryExtinction(in CloudLayers layers, float planetRadiusMeters, Vector3 position, out float extinction)
    {
        extinction = 0;
        if (!layers.IsValid(planetRadiusMeters) || !Finite(position)) return false;
        extinction = Extinction(layers, planetRadiusMeters, position / planetRadiusMeters, Carving.Full, 0) / planetRadiusMeters;
        return true;
    }

    /// <summary>Optical depth from a position towards the sun, with the bounded sample count of the illumination.
    /// Only the first light sample is carved; the others keep the mean of the carving, apart from the folds of the second with Detail, and soften the gaps of a deck.
    /// Unrepresentable ray geometry returns false with zero output.</summary>
    public static bool TryOpticalDepthToSun(in CloudLayers layers, float planetRadiusMeters, Vector3 position,
        in CloudIllumination illumination, out float opticalDepth)
    {
        opticalDepth = 0;
        if (!layers.IsValid(planetRadiusMeters) || !Finite(position) || !illumination.IsValid) return false;
        var origin = position / planetRadiusMeters;
        var radialSquared = Vector3.Dot(origin, origin);
        if (!float.IsFinite(radialSquared)) return false;
        var outer = 1 + layers.TopAltitudeMeters / planetRadiusMeters;
        var b = Vector3.Dot(origin, illumination.SunDirection);
        var root = b * b - radialSquared + outer * outer;
        if (!float.IsFinite(root)) return false;
        if (root <= 0) return true;
        var distance = Math.Clamp(-b + MathF.Sqrt(root), 0, illumination.LightDistanceMeters / planetRadiusMeters);
        // Short steps near the sample show the folds of its own cloud, long ones the shadow of the others.
        // Away from the sample the light crosses the columns only with the level part of its way.
        var level = radialSquared > 0 ? MathF.Sqrt(MathF.Max(0, 1 - b * b / radialSquared)) : 0;
        var near = 0f;
        for (var index = 1; index <= illumination.LightSampleCount; index++)
        {
            var share = (float)index / illumination.LightSampleCount;
            var far = distance * share * share;
            opticalDepth += Extinction(layers, planetRadiusMeters,
                origin + illumination.SunDirection * (0.5f * (near + far)), (Carving)Math.Min(index - 1, 2), level * (far - near)) * (far - near);
            near = far;
        }
        return true;
    }

    /// <summary>Lit cloud coefficients for the shared integration. Three orders of scattering reach
    /// ever deeper. The rest uses the two-stream transmission of a conservative cloud, 1 / (1 + 0.75 (1 - g) tau), so a
    /// thick deck turns grey and a storm base dark, but never black. The view direction points from the camera to the sample.</summary>
    public static bool TrySample(in CloudLayers layers, float planetRadiusMeters, Vector3 position, Vector3 viewDirection,
        in CloudIllumination illumination, out OpticalMedium medium)
    {
        medium = default;
        if (!CloudIllumination.Unit(viewDirection) || !illumination.IsValid ||
            !TryExtinction(layers, planetRadiusMeters, position, out var extinction)) return false;
        if (extinction == 0) return true;
        if (!TryOpticalDepthToSun(layers, planetRadiusMeters, position, illumination, out var depth)) return false;
        var light = Light(layers, planetRadiusMeters, position,
            Math.Clamp(Vector3.Dot(viewDirection, illumination.SunDirection), -1, 1), depth, illumination);
        medium = new(new(extinction), extinction * illumination.SingleScatteringAlbedo * light);
        return medium.IsValid;
    }

    /// <summary>Samples in each layer on the way of the light to the ground: enough for the height, and more for a low sun
    /// that crosses many cells.</summary>
    internal const int ShadowSamples = 12, MaximumShadowSamples = 40;
    internal const float ShadowSamplesPerCell = 16;

    // Less than one step of the map passes here.
    private const float DarkDepth = 24;

    /// <summary>Share of the direct sunlight that passes all layers on its way to a position in planet radii. Light that
    /// droplets turn by a small angle still counts as direct. The shade ignores the detail of the clouds.
    /// Shaders/CloudShadow.hlsl is the twin.</summary>
    internal static float SunlightThroughLayers(in CloudLayers layers, float planetRadiusMeters, Vector3 position, Vector3 sun,
        int referenceSamples = 0)
    {
        var b = Vector3.Dot(position, sun);
        var squared = Vector3.Dot(position, position);
        var level = MathF.Sqrt(MathF.Max(0, 1 - b * b / squared));
        var depth = 0f;
        // The lowest layer comes last, as in the shader.
        for (var turn = 1; turn <= CloudLayers.MaximumLayers; turn++)
        {
            var index = turn % CloudLayers.MaximumLayers;
            var layer = layers[index];
            if (!layer.IsPresent || layer.Coverage <= 0 || layer.OpticalDepth <= 0) continue;
            var thickness = layer.ThicknessMeters / planetRadiusMeters;
            var bottom = 1 + layer.BaseAltitudeMeters / planetRadiusMeters;
            var start = squared < bottom * bottom ? Exit(bottom) : 0;
            var way = Exit(bottom + thickness) - start;
            var step = referenceSamples > 0 ? way / referenceSamples : way / Math.Clamp(
                ShadowSamplesPerCell * level * way * (planetRadiusMeters / layer.CellSizeMeters), ShadowSamples, MaximumShadowSamples);
            // The last step ends at the top, so neighbours with one sample more differ by nothing.
            for (var from = 0f; way - from > 1e-3f * step && depth < DarkDepth; from += step)
            {
                var length = MathF.Min(step, way - from);
                depth += Density(layer, layers.WindAxis, 0, unchecked(layers.Seed + (uint)index * 0x9e3779b9u), planetRadiusMeters,
                    position + sun * (start + from + 0.5f * length), Carving.Mean, level * step) * (layer.OpticalDepth / thickness) * length;
            }
        }
        return MathF.Exp(-(1 - DropletAsymmetry * DropletAsymmetry) * depth);

        // Distance at which the light crosses a sphere, zero above it.
        float Exit(float radius) => MathF.Max(0, MathF.Sqrt(MathF.Max(0, b * b - squared + radius * radius)) - b);
    }

    // Each further scattering spreads the light more and lets it reach deeper: 60 percent of the light, 30 percent
    // of the depth, half the asymmetry. The last term is the two-stream transmission of a conservative cloud.
    private static Vector3 Light(in CloudLayers layers, float radius, Vector3 position, float cosine, float depth, in CloudIllumination illumination)
    {
        var sun = 0f;
        float share = 0.32f, reach = 1, g = CloudLighting.Anisotropy;
        for (var order = 0; order < 3; order++)
        {
            var denominator = 1 + g * g - 2 * g * cosine;
            sun += share * (1 - g * g) / (denominator * MathF.Sqrt(denominator)) * MathF.Exp(-reach * depth);
            share *= 0.6f; reach *= 0.3f; g *= 0.5f;
        }
        sun += DiffuseShare / (1 + 0.75f * (1 - DropletAsymmetry) * depth);
        var distance = position.Length();
        var height = Saturate((distance - radius - layers.BaseAltitudeMeters) / (layers.TopAltitudeMeters - layers.BaseAltitudeMeters));
        var sky = 0.4f + 0.6f * height;
        // The own cloud hides the sky as well. The way to the sun tells how much of it lies above, once the sun is up.
        var rise = Vector3.Dot(position, illumination.SunDirection) / distance;
        sky = Lerp(sky, 0.25f + 0.75f / (1 + 0.3f * depth * MathF.Max(rise, 0)), layers.Detail * Smooth(rise / 0.2f));
        return (illumination.SunRadiance * sun + illumination.SkyRadiance * sky) / (4 * MathF.PI);
    }

    /// <summary>How much of the carving a sample shows: all of it, the largest folds near the start of a way to the sun, or the mean.</summary>
    private enum Carving { Full, Folds, Mean }

    // Positions and results are in planet radii, as in the shader.
    private static float Extinction(in CloudLayers layers, float radius, Vector3 position, Carving carving, float level)
    {
        var sum = 0f;
        for (var index = 0; index < CloudLayers.MaximumLayers; index++)
        {
            var layer = layers[index];
            if (layer.IsPresent && layer.Coverage > 0 && layer.OpticalDepth > 0)
                sum += Density(layer, layers.WindAxis, layers.Detail, unchecked(layers.Seed + (uint)index * 0x9e3779b9u), radius, position, carving, level) *
                    (layer.OpticalDepth / (layer.ThicknessMeters / radius));
        }
        return sum;
    }

    private static float Density(in CloudLayer layer, Vector3 wind, float detail, uint seed, float radius, Vector3 position, Carving carving, float level)
    {
        var light = carving != Carving.Full;
        var length = position.Length();
        var shellBase = 1 + layer.BaseAltitudeMeters / radius;
        var height = (length - shellBase) / (layer.ThicknessMeters / radius);
        if (height is <= 0 or >= 1) return 0;
        // The column is read on the layer base, so a cloud stands upright instead of leaning with the 3D noise.
        detail *= 1 - layer.Streaks;
        var chart = Chart(layer, wind, position * (radius / layer.CellSizeMeters));
        var direction = position / length;
        // A lean that changes with the height turns upright walls into overhangs and notches. Whole numbers of waves keep the
        // period of the advection. Light samples stand for a long way and do without it.
        if (detail > 0 && !light)
            direction = Vector3.Normalize(direction + detail * layer.CellSizeMeters / (radius * length) *
                (0.07f * Wave(new Vector3(chart.Y, chart.Z, chart.X) * 2) + 0.035f * Wave(new Vector3(chart.Z, chart.X, chart.Y) * 5)));
        var ground = Chart(layer, wind, direction * shellBase * (radius / layer.CellSizeMeters));
        // Bending the cells keeps heaps from looking like discs.
        var bend = Values(ground * 2, seed ^ 0x510e527fu, 63) - new Vector3(0.5f);
        // Noise shows the axes of its grid as rows of heaps and as straight storm walls. Bent cells hide the rows, a turn
        // hides the walls. One period of the advection moves the turned chart by 32 cells, so its noise repeats after 32.
        var cells = Cells(Bend(ground) + 0.7f * bend, seed, 63);
        var broad = Values(Bend(Turn(ground) / 8) + 0.2f * bend, seed ^ 0x6a09e667u, 31).X;
        // Heaps follow the cells. Sheets follow the broad field and keep the cells as a weak relief.
        // Storms gather several cells into one cluster, so a layer keeps its cell size while a storm builds up.
        // A closed deck loses its cells: rain falls from an even grey sky.
        var closed = Smooth((layer.Coverage - 0.55f) / 0.45f);
        var share = Lerp(Lerp(0.38f, 0.65f, layer.Convection), 0.3f, layer.Anvil) * (1 - 0.7f * closed * (1 - layer.Convection));
        var column = Uniform(Lerp(broad, cells, share));
        // Heaps, fibres and closed decks have no small cells.
        var relief = (1 - closed) * (1 - layer.Streaks) * Saturate(2 * (1 - layer.Convection));
        // Carving takes more from heaps than from sheets, and small cells take from both. Exponent and bumps give that area back.
        var gaps = layer.Coverage * (1 - layer.Coverage);
        var area = MathF.Pow(layer.Coverage, Lerp(0.7f, 0.34f, layer.Convection)) + 1.8f * gaps * gaps + 0.16f * relief * Saturate(9 * layer.Coverage);
        var width = Lerp(0.5f, 0.6f, layer.Convection);
        // A sheet with gaps breaks up into small cells. Without them each piece is a smooth disc with an evenly lit base and a
        // hard rim. The cells start from the height where the cloud is full, so their seams also cross its middle.
        if (relief > 0)
            column = Math.Clamp(Lerp(column, MathF.Min(column, 1 - area + width), relief) -
                0.5f * relief * (0.7f - Cells(Bend(Turn(ground)) + 0.7f * bend, seed ^ 0x1f83d9abu, 63)), 0.0025f, 0.9975f);
        var excess = column - 1 + area;
        // A light sample stands for a long way. With sharp margins each sample would print the gaps of a deck once more on
        // the cloud beside them, as pale bands. A wider margin around the same middle blends the bands.
        if (light)
            excess = 0.525f * width + (excess - 0.525f * width) / (1 + 5 * Saturate(3 * closed) * level * (radius / layer.CellSizeMeters));
        if (excess <= 0) return 0;
        // The margin of a cloud is lower than its middle: domes for heaps, a short bevel for sheets.
        var body = Saturate(excess / width);
        var top = Lerp(0.6f + 0.4f * body, 0.15f + 0.85f * MathF.Sqrt(body), layer.Convection);
        // A shield spreads wider than its tower: the lower part needs a stronger column.
        var tower = layer.Anvil * (1 - Smooth((height - 0.6f) / 0.25f));
        body = Saturate(body - 0.3f * tower * Smooth(height / 0.35f));
        top = Lerp(top, 0.8f + 0.2f * body, layer.Anvil * Smooth(body / 0.25f));
        // Margins fill up as the gaps close. A full deck must not thin out where the column is weakest.
        // The last gaps keep rounded margins, so this comes late.
        var filled = closed * closed * closed;
        // Gaps taper off and widen upwards. The taper narrows with the gaps, so a full deck keeps its depth.
        body = Lerp(body, Saturate(excess / (1.001f - layer.Coverage) - height), filled);
        top = Lerp(top, 0.7f + 0.3f * top, filled);
        // The envelope rises slowly from the margin to the middle, so the carving moves the surface by metres.
        // Small cells need a wider margin for that.
        var envelope = Saturate((top - height) / Lerp(0.3f, 0.7f, layer.Convection * (1 - filled))) * Saturate(body / (0.7f + 0.3f * relief));
        if (envelope <= 0) return 0;
        // The same rise above the base lets the carving shape the underside too.
        // The low margins of a storm are too thin for all of it.
        envelope *= Lerp(1, Saturate(0.35f + height / 0.25f), detail * (1 - 0.5f * layer.Anvil));
        // Bulges of three sizes. The smallest soften the margin.
        var carve = 0.5f;
        // The largest bulges also shade each other.
        if (carving == Carving.Folds && detail > 0)
            carve += 0.9f * detail * (BulgeMean - Bulges(Bend(Turn(chart)), seed ^ 0xbb67ae85u));
        if (!light)
        {
            var fine = chart;
            // Whole-number turns keep the period of the advection. Three axes and bent cells hide the noise grid.
            var second = new Vector3(Vector3.Dot(fine, new(1, 4, 8)), Vector3.Dot(fine, new(4, 7, -4)), Vector3.Dot(fine, new(8, -4, 1)));
            fine = Turn(fine);
            var third = new Vector3(Vector3.Dot(fine, new(2, 3, 6)), Vector3.Dot(fine, new(3, -6, 2)), Vector3.Dot(fine, new(6, 2, -3)));
            // Detail has deeper folds instead of the smallest bulges. That saves a lookup and keeps the margins steady.
            carve = 1 - (0.5f * Bulges(Bend(fine), seed ^ 0xbb67ae85u) + 0.3f * Bulges(Bend(second), seed ^ 0x3c6ef372u) +
                Lerp(0.2f, 0, detail) * Bulges(Bend(third), seed ^ 0xa54ff53au));
            carve = Lerp(carve, 0.5f + 1.3f * (carve - 1 + 0.8f * BulgeMean), detail);
        }
        carve *= Lerp(Lerp(0.5f, 0.85f, layer.Convection), 1, layer.Streaks);
        // Droplets grow on the way up: a cloud is thin at its base and margin and dense in its upper middle.
        var inside = Saturate((envelope - carve) / Lerp(0.5f, 1, layer.Streaks));
        return inside * Saturate(height / 0.06f) * Lerp(0.5f + 0.9f * height, 1, layer.Streaks);
    }

    // Streaks draw the pattern out to eight times its length along the wind.
    private static Vector3 Chart(in CloudLayer layer, Vector3 wind, Vector3 cells) =>
        cells - wind * (Vector3.Dot(cells, wind) * 0.875f * layer.Streaks) - layer.AdvectionOffsetCells;

    // Three times as large and turned, in whole numbers.
    private static Vector3 Turn(Vector3 cells) =>
        new(Vector3.Dot(cells, new(1, 2, 2)), Vector3.Dot(cells, new(2, 1, -2)), Vector3.Dot(cells, new(2, -2, 1)));

    // Moves the cells off their grid without a lookup. Both waves repeat after eight cells.
    private static Vector3 Bend(Vector3 cells) =>
        cells + 0.3f * Wave(new Vector3(cells.Y, cells.Z, cells.X) * 0.375f) + 0.15f * Wave(new Vector3(cells.Z, cells.X, cells.Y) * 0.625f);

    // Smooth and between minus one and one, with a period of one.
    private static Vector3 Wave(Vector3 phase)
    {
        var t = Vector3.Abs(2 * (phase - new Vector3(MathF.Floor(phase.X), MathF.Floor(phase.Y), MathF.Floor(phase.Z))) - Vector3.One);
        return 2 * t * t * (new Vector3(3) - 2 * t) - Vector3.One;
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static float Saturate(float value) => Math.Clamp(value, 0, 1);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static float Smooth(float value) { var t = Saturate(value); return t * t * (3 - 2 * t); }

    // Spreads the mixed noise to an even distribution, so Coverage is the covered share of the area.
    private static float Uniform(float value) => 1 / (1 + MathF.Exp(-(value - 0.5f) * 12));

    private static uint Hash(int x, int y, int z, uint seed, int mask)
    {
        var hash = unchecked(seed ^ (uint)(x & mask) * 0x8da6b343u ^ (uint)(y & mask) * 0xd8163841u ^ (uint)(z & mask) * 0xcb1ab31fu);
        hash = unchecked((hash ^ (hash >> 16)) * 0x7feb352du);
        hash = unchecked((hash ^ (hash >> 15)) * 0x846ca68bu);
        return hash ^ (hash >> 16);
    }

    // Three independent values from one set of eight corners.
    private static Vector3 Values(Vector3 p, uint seed, int mask)
    {
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
        float fx = Smooth(p.X - x), fy = Smooth(p.Y - y), fz = Smooth(p.Z - z);
        var sum = Vector3.Zero;
        for (var i = 0; i < 8; i++)
            sum += Point(Hash(x + (i & 1), y + (i >> 1 & 1), z + (i >> 2), seed, mask)) *
                (((i & 1) == 0 ? 1 - fx : fx) * ((i >> 1 & 1) == 0 ? 1 - fy : fy) * (i >> 2 == 0 ? 1 - fz : fz));
        return sum;
    }

    private static Vector3 Point(uint hash) => new Vector3(hash & 1023, hash >> 10 & 1023, hash >> 20 & 1023) / 1023;

    // One pattern with a period of sixteen cells for all bulges, so the shader can read it from a texture. The seed moves it
    // by whole cells.
    private static float Bulges(Vector3 p, uint seed) =>
        Cells(p + new Vector3(seed & 15, seed >> 4 & 15, seed >> 8 & 15), 0x3c6ef372u, 15);

    // Inverted cellular noise: one at a cell centre, zero far from all of them. Points stay within the middle
    // half of their cell, so the eight nearest cells always hold the closest point.
    private static float Cells(Vector3 p, uint seed, int mask)
    {
        p -= new Vector3(0.5f);
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
        var f = p - new Vector3(x, y, z);
        var nearest = 4f;
        for (var i = 0; i < 8; i++)
        {
            var point = new Vector3(i & 1, i >> 1 & 1, i >> 2) - new Vector3(0.25f) +
                0.5f * Point(Hash(x + (i & 1), y + (i >> 1 & 1), z + (i >> 2), seed, mask));
            nearest = MathF.Min(nearest, Vector3.DistanceSquared(f, point));
        }
        return Saturate(1 - MathF.Sqrt(nearest) / 0.9f);
    }
}

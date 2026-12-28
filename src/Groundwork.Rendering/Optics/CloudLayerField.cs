using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Allocation-free CPU reference for layered clouds; Shaders/CloudLayers.hlsli is its twin and must keep
/// the same arithmetic. A column value on the layer base decides where a cloud stands and how tall it grows,
/// cellular noise then carves the volume. No terrain query, history or resource is involved.</summary>
public static class CloudLayerField
{
    /// <summary>Lattice corners per view sample inside a cloud, and per layer: 24 for the column, 24 for the carving.
    /// A sample outside every column stops after the first 24.</summary>
    public const int MaximumLatticeSamplesPerLayer = 48;

    /// <summary>Mean cosine of scattering by cloud droplets in sunlight. It decides how much light a deck lets through.</summary>
    public const float DropletAsymmetry = 0.85f;

    /// <summary>Share of the sunlight that reaches the eye after many scatterings. Authored against photographs
    /// of sunlit cumulus, which stay just below a white surface.</summary>
    public const float DiffuseShare = 0.6f;

    /// <summary>Extinction per metre at a canonical planet position, summed over all layers.</summary>
    public static bool TryExtinction(in CloudLayers layers, float planetRadiusMeters, Vector3 position, out float extinction)
    {
        extinction = 0;
        if (!layers.IsValid(planetRadiusMeters) || !Finite(position)) return false;
        extinction = Extinction(layers, planetRadiusMeters, position / planetRadiusMeters, false) / planetRadiusMeters;
        return true;
    }

    /// <summary>Optical depth from a position towards the sun, with the bounded sample count of the illumination.
    /// The light samples leave out the carving and keep its mean.</summary>
    public static bool TryOpticalDepthToSun(in CloudLayers layers, float planetRadiusMeters, Vector3 position,
        in CloudIllumination illumination, out float opticalDepth)
    {
        opticalDepth = 0;
        if (!layers.IsValid(planetRadiusMeters) || !Finite(position) || !illumination.IsValid) return false;
        var origin = position / planetRadiusMeters;
        var outer = 1 + layers.TopAltitudeMeters / planetRadiusMeters;
        var b = Vector3.Dot(origin, illumination.SunDirection);
        var root = b * b - Vector3.Dot(origin, origin) + outer * outer;
        if (root <= 0) return true;
        var distance = Math.Clamp(-b + MathF.Sqrt(root), 0, illumination.LightDistanceMeters / planetRadiusMeters);
        var step = distance / illumination.LightSampleCount;
        for (var index = 0; index < illumination.LightSampleCount; index++)
            opticalDepth += Extinction(layers, planetRadiusMeters,
                origin + illumination.SunDirection * ((index + 0.5f) * step), true) * step;
        return true;
    }

    /// <summary>Lit cloud coefficients for the shared integration. The direct part is scattered once. The diffuse
    /// part uses the two-stream transmission of a conservative cloud, 1 / (1 + 0.75 (1 - g) tau), so a thick deck
    /// turns grey and a storm base dark, but never black. The view direction points from the camera to the sample.</summary>
    public static bool TrySample(in CloudLayers layers, float planetRadiusMeters, Vector3 position, Vector3 viewDirection,
        in CloudIllumination illumination, out OpticalMedium medium)
    {
        medium = default;
        if (!CloudIllumination.Unit(viewDirection) || !illumination.IsValid ||
            !TryExtinction(layers, planetRadiusMeters, position, out var extinction)) return false;
        if (extinction == 0) return true;
        if (!TryOpticalDepthToSun(layers, planetRadiusMeters, position, illumination, out var depth)) return false;
        const float g = CloudLighting.Anisotropy;
        var cosine = Math.Clamp(Vector3.Dot(viewDirection, illumination.SunDirection), -1, 1);
        var denominator = 1 + g * g - 2 * g * cosine;
        var direct = (1 - g * g) / (denominator * MathF.Sqrt(denominator)) * MathF.Exp(-depth);
        var diffuse = DiffuseShare / (1 + 0.75f * (1 - DropletAsymmetry) * depth);
        // Deep inside the layers less of the sky is open.
        var height = Saturate((position.Length() - planetRadiusMeters - layers.BaseAltitudeMeters) /
            (layers.TopAltitudeMeters - layers.BaseAltitudeMeters));
        var light = (illumination.SunRadiance * (direct + diffuse) + illumination.SkyRadiance * (0.4f + 0.6f * height)) / (4 * MathF.PI);
        medium = new(new(extinction), extinction * illumination.SingleScatteringAlbedo * light);
        return medium.IsValid;
    }

    // Positions and results are in planet radii, as in the shader.
    private static float Extinction(in CloudLayers layers, float radius, Vector3 position, bool light)
    {
        var sum = 0f;
        for (var index = 0; index < CloudLayers.MaximumLayers; index++)
        {
            var layer = layers[index];
            if (layer.IsPresent && layer.Coverage > 0 && layer.OpticalDepth > 0)
                sum += Density(layer, layers.WindAxis, unchecked(layers.Seed + (uint)index * 0x9e3779b9u), radius, position, light) *
                    (layer.OpticalDepth / (layer.ThicknessMeters / radius));
        }
        return sum;
    }

    private static float Density(in CloudLayer layer, Vector3 wind, uint seed, float radius, Vector3 position, bool light)
    {
        var length = position.Length();
        var shellBase = 1 + layer.BaseAltitudeMeters / radius;
        var height = (length - shellBase) / (layer.ThicknessMeters / radius);
        if (height is <= 0 or >= 1) return 0;
        // The column is read on the layer base, so a cloud stands upright instead of leaning with the 3D noise.
        var ground = Chart(layer, wind, position * (shellBase / length) * (radius / layer.CellSizeMeters));
        // Bending the cells keeps heaps from looking like discs.
        var bend = Values(ground * 2, seed ^ 0x510e527fu) - new Vector3(0.5f);
        var cells = Cells(ground + 0.7f * bend, seed);
        var broad = Values(ground * 0.25f, seed ^ 0x6a09e667u).X;
        // Heaps follow the cells. Sheets follow the broad field and keep the cells as a weak relief.
        // Storms gather several cells into one cluster, so a layer keeps its cell size while a storm builds up.
        var share = Lerp(Lerp(0.38f, 0.65f, layer.Convection), 0.3f, layer.Anvil);
        var column = Uniform(Lerp(broad, cells, share));
        // Carving takes more from heaps than from sheets. The exponent gives that area back.
        var excess = column - 1 + MathF.Pow(layer.Coverage, Lerp(0.7f, 0.38f, layer.Convection));
        if (excess <= 0) return 0;
        // The margin of a cloud is lower than its middle: domes for heaps, a short bevel for sheets.
        var body = Saturate(excess / Lerp(0.25f, 0.5f, layer.Convection));
        var top = Lerp(0.6f + 0.4f * body, 0.25f + 0.75f * MathF.Sqrt(body), layer.Convection);
        // A shield spreads wider than its tower: the lower part needs a stronger column.
        var tower = layer.Anvil * (1 - Smooth((height - 0.6f) / 0.25f));
        body = Saturate(body - 0.3f * tower * Smooth(height / 0.35f));
        top = Lerp(top, 0.8f + 0.2f * body, layer.Anvil * Smooth(body / 0.25f));
        // Margins fill up as the gaps close. A full deck must not thin out where the column is weakest.
        var closed = Smooth((layer.Coverage - 0.55f) / 0.45f);
        body = Lerp(body, 1, closed);
        top = MathF.Max(top, 0.6f * closed);
        var profile = Saturate(height / 0.08f) * Saturate((top - height) / Lerp(0.3f, 0.5f, layer.Convection)) * Saturate(body / Lerp(0.5f, 0.8f, layer.Convection));
        if (profile <= 0) return 0;
        // Heaps bulge outwards above the base and fray into wisps below it.
        var carve = 0.5f;
        if (!light)
        {
            var fine = Chart(layer, wind, position * (radius / layer.CellSizeMeters));
            var billow = 0.55f * Cells(fine * 3, seed ^ 0xbb67ae85u) + 0.3f * Cells(fine * 7, seed ^ 0x3c6ef372u) +
                0.15f * Cells(fine * 17, seed ^ 0xa54ff53au);
            carve = Lerp(billow, 1 - billow, Smooth(height / 0.2f));
        }
        var strength = Lerp(Lerp(0.5f, 0.85f, layer.Convection), 1, layer.Streaks);
        carve = Saturate(strength * carve);
        return Saturate((profile - carve) / Lerp(0.25f, 1, layer.Streaks));
    }

    // Streaks draw the pattern out to eight times its length along the wind.
    private static Vector3 Chart(in CloudLayer layer, Vector3 wind, Vector3 cells) =>
        cells - wind * (Vector3.Dot(cells, wind) * 0.875f * layer.Streaks) - layer.AdvectionOffsetCells;

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static float Saturate(float value) => Math.Clamp(value, 0, 1);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    private static float Smooth(float value) { var t = Saturate(value); return t * t * (3 - 2 * t); }

    // Spreads the mixed noise to an even distribution, so Coverage is the covered share of the area.
    private static float Uniform(float value) => 1 / (1 + MathF.Exp(-(value - 0.5f) * 12));

    private static uint Hash(int x, int y, int z, uint seed)
    {
        var hash = unchecked(seed ^ (uint)(x & 63) * 0x8da6b343u ^ (uint)(y & 63) * 0xd8163841u ^ (uint)(z & 63) * 0xcb1ab31fu);
        hash = unchecked((hash ^ (hash >> 16)) * 0x7feb352du);
        hash = unchecked((hash ^ (hash >> 15)) * 0x846ca68bu);
        return hash ^ (hash >> 16);
    }

    // Three independent values from one set of eight corners.
    private static Vector3 Values(Vector3 p, uint seed)
    {
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
        float fx = Smooth(p.X - x), fy = Smooth(p.Y - y), fz = Smooth(p.Z - z);
        var sum = Vector3.Zero;
        for (var i = 0; i < 8; i++)
            sum += Point(Hash(x + (i & 1), y + (i >> 1 & 1), z + (i >> 2), seed)) *
                (((i & 1) == 0 ? 1 - fx : fx) * ((i >> 1 & 1) == 0 ? 1 - fy : fy) * (i >> 2 == 0 ? 1 - fz : fz));
        return sum;
    }

    private static Vector3 Point(uint hash) => new Vector3(hash & 1023, hash >> 10 & 1023, hash >> 20 & 1023) / 1023;

    // Inverted cellular noise: one at a cell centre, zero far from all of them. Points stay within the middle
    // half of their cell, so the eight nearest cells always hold the closest point.
    private static float Cells(Vector3 p, uint seed)
    {
        p -= new Vector3(0.5f);
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
        var f = p - new Vector3(x, y, z);
        var nearest = 4f;
        for (var i = 0; i < 8; i++)
        {
            var point = new Vector3(i & 1, i >> 1 & 1, i >> 2) - new Vector3(0.25f) +
                0.5f * Point(Hash(x + (i & 1), y + (i >> 1 & 1), z + (i >> 2), seed));
            nearest = MathF.Min(nearest, Vector3.DistanceSquared(f, point));
        }
        return Saturate(1 - MathF.Sqrt(nearest) / 0.9f);
    }
}

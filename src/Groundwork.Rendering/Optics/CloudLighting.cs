using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Density quality for cloud light rays only; ShapeOnly substitutes mean detail without a visibility proof.</summary>
public enum CloudLightDensityQuality
{
    Full = 0,
    ShapeOnly = 1
}

/// <summary>Local linear sun/sky lighting. The direction points from a sample towards the sun.
/// Distance and samples bound only cloud light marching; opaque occlusion remains caller-owned.</summary>
public readonly record struct CloudIllumination(Vector3 SunDirection, Vector3 SunRadiance, Vector3 SkyRadiance,
    float SingleScatteringAlbedo, float LightDistanceMeters, int LightSampleCount)
{
    /// <summary>Full density by default. ShapeOnly uses eight rather than sixteen lattice corners per light-density sample.</summary>
    public CloudLightDensityQuality LightDensityQuality { get; init; }

    public bool IsValid => Unit(SunDirection) && Radiance(SunRadiance) && Radiance(SkyRadiance) &&
        SingleScatteringAlbedo is >= 0 and <= 1 && LightDistanceMeters is >= 0 and <= 1e9f &&
        LightSampleCount is >= 1 and <= CloudLighting.MaximumLightSamples &&
        LightDensityQuality is CloudLightDensityQuality.Full or CloudLightDensityQuality.ShapeOnly;

    internal static bool Unit(Vector3 value) => value.LengthSquared() is >= 0.9999f and <= 1.0001f;
    private static bool Radiance(Vector3 value) => value.X is >= 0 and <= 1024 &&
        value.Y is >= 0 and <= 1024 && value.Z is >= 0 and <= 1024;
}

/// <summary>Allocation-free single-scattering cloud reference using the existing seeded density provider.
/// No atmosphere, opaque-depth authority, exposure, temporal history or renderer resources are introduced.</summary>
public static class CloudLighting
{
    public const int MaximumLightSamples = 8;
    public const float Anisotropy = 0.65f;

    /// <summary>Fixed midpoint quadrature of cloud optical depth towards the sun. This approximates
    /// transmission over the declared distance; it is not an empty-space or remaining-source proof.</summary>
    public static bool TryTransmission(in CloudProfile profile, float planetRadiusMeters,
        Vector3 planetPositionMeters, in CloudIllumination illumination, out Vector3 transmission)
    {
        transmission = default;
        if (!illumination.IsValid || !CloudField.TryLightDensity(profile, planetRadiusMeters, planetPositionMeters, illumination.LightDensityQuality, out _))
            return false;
        double integratedDensity = 0;
        var step = (double)illumination.LightDistanceMeters / illumination.LightSampleCount;
        for (var index = 0; index < illumination.LightSampleCount; index++)
        {
            var distance = (index + 0.5) * step;
            var point = new Vector3(
                (float)(planetPositionMeters.X + illumination.SunDirection.X * distance),
                (float)(planetPositionMeters.Y + illumination.SunDirection.Y * distance),
                (float)(planetPositionMeters.Z + illumination.SunDirection.Z * distance));
            if (!CloudField.TryLightDensity(profile, planetRadiusMeters, point, illumination.LightDensityQuality, out var density))
                return false;
            integratedDensity += density * step;
        }
        transmission = new((float)Math.Exp(-profile.ExtinctionPerMeter.X * integratedDensity),
            (float)Math.Exp(-profile.ExtinctionPerMeter.Y * integratedDensity),
            (float)Math.Exp(-profile.ExtinctionPerMeter.Z * integratedDensity));
        return true;
    }

    /// <summary>Evaluate already lit cloud coefficients for local addition to coextensive media.
    /// View direction points from the camera into the sample. Existing authored emission is retained.</summary>
    public static bool TrySample(in CloudProfile profile, float planetRadiusMeters, Vector3 planetPositionMeters,
        Vector3 viewDirection, in CloudIllumination illumination, out OpticalMedium medium)
    {
        medium = default;
        if (!CloudIllumination.Unit(viewDirection) || !illumination.IsValid ||
            !CloudField.TryDensity(profile, planetRadiusMeters, planetPositionMeters, out var density))
            return false;
        if (density == 0)
            return true;
        if (!TryTransmission(profile, planetRadiusMeters, planetPositionMeters, illumination, out var transmission))
            return false;
        var cosine = Math.Clamp(Vector3.Dot(viewDirection, illumination.SunDirection), -1, 1);
        var denominator = 1 + Anisotropy * Anisotropy - 2 * Anisotropy * cosine;
        var phase = (1 - Anisotropy * Anisotropy) / (4 * MathF.PI * denominator * MathF.Sqrt(denominator));
        var irradiance = illumination.SunRadiance * transmission * phase + illumination.SkyRadiance / (4 * MathF.PI);
        var extinction = profile.ExtinctionPerMeter * density;
        medium = new(extinction, profile.SourceRadiancePerMeter * density +
            extinction * illumination.SingleScatteringAlbedo * irradiance);
        return medium.IsValid;
    }
}

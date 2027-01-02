using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering;

/// <summary>Planet-centred perspective sky in metres, with coefficients in inverse metres.</summary>
public readonly record struct RenderSky(Vector3 EyeMeters, Vector3 Forward, Vector3 Up, float VerticalFieldOfView,
    float PlanetRadiusMeters, float AtmosphereRadiusMeters, float RayleighHeightMeters, float AerosolHeightMeters,
    Vector3 RayleighScattering, Vector3 AerosolScattering, Vector3 RayleighExtinction, Vector3 AerosolExtinction,
    Vector3 SunDirection, float SunRadiance, float SunAngularRadius, uint StarSeed)
{
    /// <summary>Optional built-in J2000 catalogue preview. Null retains the legacy seeded sky.</summary>
    public RenderCelestialSky? Celestial { get; init; }

    /// <summary>Optional finite procedural aurora. Native optical composition must clip to canonical opaque depth.</summary>
    public RenderAurora? Aurora { get; init; }

    /// <summary>Optional bounded cloud coefficients in the reference or authenticated below-layer Volume sky profile.
    /// Supplied source is local scene-linear lighting; this does not add a weather or lighting simulation.</summary>
    public CloudProfile? Clouds { get; init; }

    /// <summary>Optional cloud layers in the Volume sky profile, instead of <see cref="Clouds"/>. They need
    /// <see cref="CloudLighting"/> and a renderer with linear scene color output. Other renderers keep the plain sky.</summary>
    public CloudLayers? CloudLayers { get; init; }

    internal bool HasClouds => Clouds.HasValue || CloudLayers.HasValue;

    /// <summary>Lowest base and highest top of the requested clouds, in metres from the planet centre.</summary>
    internal (double Base, double Top) CloudRadiiMeters => Clouds is { } single
        ? ((double)PlanetRadiusMeters + single.BaseAltitudeMeters,
            (double)PlanetRadiusMeters + single.BaseAltitudeMeters + single.ThicknessMeters)
        : CloudLayers is { } layers
            ? ((double)PlanetRadiusMeters + layers.BaseAltitudeMeters, (double)PlanetRadiusMeters + layers.TopAltitudeMeters)
            : (double.PositiveInfinity, 0);

    /// <summary>Optional terrain-relative fog. Only explicit current-world foreground
    /// optical composition may consume it; the coefficients grant no coverage.</summary>
    public GroundFogProfile? GroundFog { get; init; }

    /// <summary>Optional local cloud sun/sky illumination. The sun direction must match the canonical sky.
    /// Null preserves authored cloud source without extra lighting work. No opaque light coverage is implied.</summary>
    public CloudIllumination? CloudLighting { get; init; }

    /// <summary>Optional air in front of opaque surfaces. Null draws the air only where the sky is visible.</summary>
    public RenderSkyHaze? Haze { get; init; }

    /// <summary>Optional shared finite optical composition; null preserves the existing sky-only output path.</summary>
    public RenderOpticalProfile? Optical { get; init; }

    internal bool IsValid
    {
        get
        {
            if (Haze is { IsValid: false }) return false;
            if (GroundFog is { } fog && (!fog.IsValid(PlanetRadiusMeters) ||
                Optical is not { VolumeForeground: true, VolumeSky: true, ReferenceBody: false })) return false;
            if (CloudLighting is { } lighting && (!lighting.IsValid || !HasClouds ||
                Vector3.DistanceSquared(lighting.SunDirection, SunDirection) > 0.000001f) || Clouds is { } clouds && (!clouds.IsValid(PlanetRadiusMeters) ||
                (Optical is not { ReferenceBody: true, VolumeSky: false } &&
                 Optical is not { ReferenceBody: false, VolumeSky: true })) || Optical is { IsValid: false } || Aurora.HasValue && !Optical.HasValue || Celestial is { IsValid: false } || Aurora is { } aurora && !aurora.IsValid(PlanetRadiusMeters) || PlanetRadiusMeters is not (>= 1 and <= 1e9f))
                return false;
            if (CloudLayers is { } layers && (Clouds.HasValue || CloudLighting is null || !layers.IsValid(PlanetRadiusMeters) ||
                Optical is not { ReferenceBody: false, VolumeSky: true }))
                return false;
            var radius = PlanetRadiusMeters;
            var eye = EyeMeters / radius;
            return eye.LengthSquared() is >= 0.81f and <= 4096f &&
                ((double)AtmosphereRadiusMeters - radius) / radius is >= 0.0001 and <= 1 &&
                RayleighHeightMeters / radius is >= 0.0001f and <= 1 &&
                AerosolHeightMeters / radius is >= 0.0001f and <= 1 &&
                VerticalFieldOfView is >= 0.01f and <= 3.13f &&
                Unit(Forward) && Unit(Up) && MathF.Abs(Vector3.Dot(Forward, Up)) <= 0.0001f &&
                Unit(SunDirection) && SunRadiance is >= 0 and <= 64 &&
                SunAngularRadius is >= 0.001f and <= 0.25f &&
                Coefficients(RayleighScattering, RayleighExtinction, radius) &&
                Coefficients(AerosolScattering, AerosolExtinction, radius);
        }
    }

    private static bool Unit(Vector3 value) => MathF.Abs(value.LengthSquared() - 1) <= 0.0001f;

    private static bool Coefficients(Vector3 scattering, Vector3 extinction, float radius) =>
        Channel(scattering.X, extinction.X, radius) && Channel(scattering.Y, extinction.Y, radius) &&
        Channel(scattering.Z, extinction.Z, radius);

    private static bool Channel(float scattering, float extinction, float radius) =>
        scattering >= 0 && extinction >= scattering && (double)extinction * radius <= 128;
}

using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Terrain-relative regional formations. Regional selection remains caller-owned.</summary>
public enum GroundFogShape
{
    ValleyMist,
    MountainHaze
}

/// <summary>Immutable unit-density fog coefficients and finite radial/terrain-relative support, in metres.
/// Source is caller-evaluated local lighting, without integrated atmosphere, exposure or tone mapping.</summary>
public readonly record struct GroundFogProfile(GroundFogShape Shape, float MinimumRadialAltitudeMeters,
    float MaximumRadialAltitudeMeters, float MaximumHeightAboveTerrainMeters, float Density,
    Vector3 ExtinctionPerMeter, Vector3 SourceRadiancePerMeter)
{
    public const float MaximumCoefficient = 1024;

    public bool IsValid(float planetRadiusMeters) =>
        planetRadiusMeters is >= 1 and <= 1e9f &&
        Shape is GroundFogShape.ValleyMist or GroundFogShape.MountainHaze &&
        MinimumRadialAltitudeMeters >= -0.5f * planetRadiusMeters &&
        MaximumRadialAltitudeMeters <= planetRadiusMeters &&
        MaximumRadialAltitudeMeters > MinimumRadialAltitudeMeters &&
        MaximumHeightAboveTerrainMeters is >= 0.0001f &&
        MaximumHeightAboveTerrainMeters <= planetRadiusMeters &&
        Density is >= 0 and <= 1 &&
        ValidCoefficient(ExtinctionPerMeter) && ValidCoefficient(SourceRadiancePerMeter);

    private static bool ValidCoefficient(Vector3 value) =>
        value.X is >= 0 and <= MaximumCoefficient && value.Y is >= 0 and <= MaximumCoefficient &&
        value.Z is >= 0 and <= MaximumCoefficient;
}

/// <summary>Caller-supplied terrain altitude above the reference radius for the exact sample footprint.
/// IsCovered represents already admitted terrain coverage; this value creates no coverage authority.</summary>
public readonly record struct GroundFogTerrainSample(bool IsCovered, ulong Revision, double TerrainAltitudeMeters);

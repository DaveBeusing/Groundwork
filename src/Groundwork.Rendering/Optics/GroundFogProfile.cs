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

    /// <summary>Optional complete-density blend: zero is valley mist, one is mountain haze.
    /// Null preserves the selected legacy shape; regional weighting remains caller-owned.
    /// The CPU provider accepts every finite value in [0,1]. Native encoding additionally
    /// requires zero or normal FP32 values and rejects subnormals rather than changing them through FTZ.</summary>
    public float? MountainHazeBlend { get; init; }

    /// <summary>Resolved provider blend, without changing support or coverage authority.</summary>
    public float EffectiveMountainHazeBlend => MountainHazeBlend ?? (float)Shape;

    public bool IsValid(float planetRadiusMeters) =>
        planetRadiusMeters is >= 1 and <= 1e9f &&
        Shape is GroundFogShape.ValleyMist or GroundFogShape.MountainHaze &&
        (MountainHazeBlend is null || MountainHazeBlend is >= 0 and <= 1) &&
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

using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Radial cloud shape profiles. Recipes and weather scheduling remain caller-owned.</summary>
public enum CloudShape
{
    Cumulus,
    Stratus,
    Cirrus,
    Cumulonimbus
}

/// <summary>Immutable local density inputs in canonical planet metres. Wind translates the periodic 3D field;
/// it is not a weather simulation. Unit-density coefficients contain only cloud extinction and already
/// evaluated local lighting/source, never integrated atmosphere or exposure. Zero is a valid coefficient.</summary>
public readonly record struct CloudProfile(CloudShape Shape, uint Seed, double SimulationTimeSeconds,
    float BaseAltitudeMeters, float ThicknessMeters, float FeatureSizeMeters, Vector3 WindMetersPerSecond,
    float Coverage, Vector3 ExtinctionPerMeter, Vector3 SourceRadiancePerMeter)
{
    /// <summary>Optional Cumulus/Stratus/Cirrus/Cumulonimbus weights on one shared noise chart.
    /// Finite components in [0,1] must sum to one within 0.0001; evaluation normalizes them.</summary>
    public Vector4? FormationWeights { get; init; }
    /// <summary>Optional bounded chart-cell displacement for blended formations only. Overrides wind/time
    /// displacement, allowing a caller-owned continuous phase without large-clock morphology jumps.</summary>
    public Vector3? AdvectionOffsetCells { get; init; }

    /// <summary>Finite authoring caps, not approved renderer sample, timing or residency budgets.</summary>
    public const float MaximumCoefficient = 1024;
    public const float MaximumWindMetersPerSecond = 1024;

    public bool IsValid(float planetRadiusMeters) => planetRadiusMeters is >= 1 and <= 1e9f &&
        Shape is CloudShape.Cumulus or CloudShape.Stratus or CloudShape.Cirrus or CloudShape.Cumulonimbus &&
        double.IsFinite(SimulationTimeSeconds) && SimulationTimeSeconds >= 0 &&
        BaseAltitudeMeters is >= 0 && BaseAltitudeMeters <= planetRadiusMeters &&
        ThicknessMeters / planetRadiusMeters is >= 0.0001f and <= 1 &&
        (double)BaseAltitudeMeters + ThicknessMeters <= planetRadiusMeters &&
        FeatureSizeMeters is >= 0.01f and <= 1e9f && Coverage is >= 0 and <= 1 &&
        (!FormationWeights.HasValue || ValidWeights(FormationWeights.Value)) &&
        (!AdvectionOffsetCells.HasValue || FormationWeights.HasValue && ValidOffset(AdvectionOffsetCells.Value)) &&
        ValidWind(WindMetersPerSecond) && ValidCoefficient(ExtinctionPerMeter) && ValidCoefficient(SourceRadiancePerMeter);

    private static bool ValidOffset(Vector3 value) => value.X is >= 0 and <= 64 &&
        value.Y is >= 0 and <= 64 && value.Z is >= 0 and <= 64;

    private static bool ValidWeights(Vector4 value) =>
        value.X is >= 0 and <= 1 && value.Y is >= 0 and <= 1 &&
        value.Z is >= 0 and <= 1 && value.W is >= 0 and <= 1 &&
        MathF.Abs(value.X + value.Y + value.Z + value.W - 1) <= 0.0001f;

    private static bool ValidWind(Vector3 value) =>
        MathF.Abs(value.X) <= MaximumWindMetersPerSecond && MathF.Abs(value.Y) <= MaximumWindMetersPerSecond &&
        MathF.Abs(value.Z) <= MaximumWindMetersPerSecond;

    private static bool ValidCoefficient(Vector3 value) =>
        value.X is >= 0 and <= MaximumCoefficient && value.Y is >= 0 and <= MaximumCoefficient &&
        value.Z is >= 0 and <= MaximumCoefficient;
}

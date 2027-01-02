using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>One cloud layer in canonical planet metres. The three shape values are continuous, so a caller can
/// morph from one cloud genus to another without a switch. A default layer is absent.</summary>
/// <param name="BaseAltitudeMeters">Flat condensation level above the planet radius.</param>
/// <param name="ThicknessMeters">Distance from the base to the highest possible top.</param>
/// <param name="Coverage">Share of the area below clouds, 0 to 1. One is a closed deck without a gap.</param>
/// <param name="OpticalDepth">Vertical optical depth of a column that fills the layer, the quantity satellites
/// report. Carved and lower columns reach about 40 to 95 percent of it.</param>
/// <param name="CellSizeMeters">Horizontal distance between neighbouring cells or heaps. Keep it fixed while the
/// weather changes: it scales the pattern about the planet centre, so clouds would race sideways.</param>
/// <param name="Convection">0 is a sheet of even height, 1 is separate heaps with domed tops.</param>
/// <param name="Streaks">0 is round, 1 is drawn out along the wind axis into thin fibres.</param>
/// <param name="Anvil">0 is none, 1 gathers several cells into a tower with a wider shield above.</param>
public readonly record struct CloudLayer(float BaseAltitudeMeters, float ThicknessMeters, float Coverage,
    float OpticalDepth, float CellSizeMeters, float Convection, float Streaks, float Anvil)
{
    /// <summary>Displacement in cells on the periodic noise chart. Zero and 256 are equivalent.</summary>
    public Vector3 AdvectionOffsetCells { get; init; }

    public bool IsPresent => ThicknessMeters > 0;

    internal bool IsValid(float planetRadiusMeters) => this == default ||
        BaseAltitudeMeters >= 0 && ThicknessMeters / planetRadiusMeters >= 0.0001f &&
        (double)BaseAltitudeMeters + ThicknessMeters <= planetRadiusMeters &&
        Unit(Coverage) && Unit(Convection) && Unit(Streaks) && Unit(Anvil) &&
        OpticalDepth is >= 0 and <= CloudLayers.MaximumOpticalDepth &&
        (double)CellSizeMeters / planetRadiusMeters is >= 0.0005 and <= 1 &&
        Chart(AdvectionOffsetCells.X) && Chart(AdvectionOffsetCells.Y) && Chart(AdvectionOffsetCells.Z);

    private static bool Unit(float value) => value is >= 0 and <= 1;
    private static bool Chart(float value) => value is >= 0 and <= CloudLayers.PeriodCells;
}

/// <summary>Up to three simultaneous cloud layers, for example cumulus below altostratus below cirrus.
/// Layers may overlap; their densities then add. The wind axis is a fixed planet direction for streaks.</summary>
public readonly record struct CloudLayers(uint Seed, Vector3 WindAxis, CloudLayer Low, CloudLayer Middle, CloudLayer High)
{
    public const int MaximumLayers = 3;
    public const int PeriodCells = 256;
    /// <summary>Finite authoring cap. A severe thunderstorm reaches a few hundred.</summary>
    public const float MaximumOpticalDepth = 512;

    /// <summary>0 keeps smooth shapes. Up to 1, folds grow deeper and reach the base, walls lean, and a cloud hides the sky from
    /// its own base. Fibres keep their shape.</summary>
    public float Detail { get; init; }

    public CloudLayer this[int index] => index switch
    {
        0 => Low,
        1 => Middle,
        2 => High,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    /// <summary>Lowest base of all present layers.</summary>
    public float BaseAltitudeMeters => MathF.Min(Base(Low), MathF.Min(Base(Middle), Base(High)));
    /// <summary>Highest possible top of all present layers.</summary>
    public float TopAltitudeMeters => MathF.Max(Top(Low), MathF.Max(Top(Middle), Top(High)));

    private static float Base(in CloudLayer layer) => layer.IsPresent ? layer.BaseAltitudeMeters : float.PositiveInfinity;
    private static float Top(in CloudLayer layer) => layer.IsPresent ? layer.BaseAltitudeMeters + layer.ThicknessMeters : 0;

    public bool IsValid(float planetRadiusMeters) => planetRadiusMeters is >= 1 and <= 1e9f &&
        CloudIllumination.Unit(WindAxis) && Detail is >= 0 and <= 1 && (Low.IsPresent || Middle.IsPresent || High.IsPresent) &&
        Low.IsValid(planetRadiusMeters) && Middle.IsValid(planetRadiusMeters) && High.IsValid(planetRadiusMeters);
}

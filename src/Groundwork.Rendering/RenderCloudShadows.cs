using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Shade of <see cref="RenderSky.CloudLayers"/> on terrain and props. Only the Volume sky profile with scene color
/// output draws it. It takes direct sunlight alone, so the caller decides how ambient light follows the weather.</summary>
/// <param name="Strength">1 removes the full share that the clouds hold back, 0 none.</param>
public readonly record struct RenderCloudShadows(float Strength)
{
    /// <summary>Share of direct sunlight in each channel of a color that holds its light already, for terrain without
    /// <see cref="RenderScene.Sunlight"/>. Zero leaves such a color unchanged.</summary>
    public Vector3 SunlightInColor { get; init; }

    internal bool IsValid => Unit(Strength) && Unit(SunlightInColor.X) && Unit(SunlightInColor.Y) && Unit(SunlightInColor.Z);

    private static bool Unit(float value) => value is >= 0 and <= 1;
}

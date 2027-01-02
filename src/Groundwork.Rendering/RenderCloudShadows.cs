using System.Numerics;
using Groundwork.Rendering.Optics;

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

    /// <summary>Share of the direct sunlight on all ground around the camera, for light that no single place decides.</summary>
    internal float MeanSunlight(in CloudLayers layers)
    {
        const float turned = 1 - CloudLayerField.DropletAsymmetry * CloudLayerField.DropletAsymmetry;
        var share = 1f;
        for (var index = 0; index < CloudLayers.MaximumLayers; index++)
            if (layers[index] is { IsPresent: true } layer)
                share *= 1 - layer.Coverage * (1 - MathF.Exp(-turned * layer.OpticalDepth));
        return 1 - Strength * (1 - share);
    }

    private static bool Unit(float value) => value is >= 0 and <= 1;
}

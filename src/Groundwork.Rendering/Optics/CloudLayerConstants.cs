using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering.Optics;

/// <summary>Native input of Shaders/CloudLayers.hlsli in planet radii. The wind axis rides in the fourth offset
/// components. An absent or empty layer has zero extinction and costs one branch.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CloudLayerConstants(
    Vector4 LowShell, Vector4 MiddleShell, Vector4 HighShell,
    Vector4 LowShape, Vector4 MiddleShape, Vector4 HighShape,
    Vector4 LowOffset, Vector4 MiddleOffset, Vector4 HighOffset,
    uint Seed, float BaseRadius, float TopRadius, float Detail)
{
    internal const int Bytes = 160;

    /// <summary>The caller validates the layers for this radius first.</summary>
    internal static CloudLayerConstants Create(in CloudLayers layers, float planetRadiusMeters)
    {
        return new(Shell(layers.Low, planetRadiusMeters), Shell(layers.Middle, planetRadiusMeters), Shell(layers.High, planetRadiusMeters),
            Shape(layers.Low), Shape(layers.Middle), Shape(layers.High),
            new(layers.Low.AdvectionOffsetCells, layers.WindAxis.X), new(layers.Middle.AdvectionOffsetCells, layers.WindAxis.Y),
            new(layers.High.AdvectionOffsetCells, layers.WindAxis.Z), layers.Seed,
            1 + layers.BaseAltitudeMeters / planetRadiusMeters, 1 + layers.TopAltitudeMeters / planetRadiusMeters, layers.Detail);

        static Vector4 Shell(in CloudLayer layer, float radius) => layer.IsPresent && layer.Coverage > 0 && layer.OpticalDepth > 0
            ? new(1 + layer.BaseAltitudeMeters / radius, layer.ThicknessMeters / radius,
                layer.OpticalDepth / (layer.ThicknessMeters / radius), radius / layer.CellSizeMeters)
            : new(1, 1, 0, 1);
        static Vector4 Shape(in CloudLayer layer) => new(layer.Coverage, layer.Convection, layer.Streaks, layer.Anvil);
    }
}

using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // Initial normalized-FP32 reference profile; not a sample/timing/residency budget.
    internal static bool CloudNativeProfileIsSupported(in CloudProfile cloud, float radius) =>
        cloud.IsValid(radius) &&
        // DXIL may flush subnormal divisors. Do not admit a coverage that can become 0/0.
        (cloud.Coverage == 0 || cloud.Coverage >= 1.17549435e-38f) && (double)cloud.FeatureSizeMeters / radius >= 0.0001;

    private static CloudConstants PrepareCloudConstants(in RenderSky sky)
    {
        if (sky.Clouds is not { } cloud || cloud.Coverage == 0 ||
            cloud.ExtinctionPerMeter == Vector3.Zero && cloud.SourceRadiancePerMeter == Vector3.Zero)
            return default;
        var radius = sky.PlanetRadiusMeters;
        return new(new(cloud.BaseAltitudeMeters / radius, cloud.ThicknessMeters / radius,
                radius / cloud.FeatureSizeMeters, cloud.Coverage),
            new(CloudWindOffset(cloud, cloud.WindMetersPerSecond.X),
                CloudWindOffset(cloud, cloud.WindMetersPerSecond.Y), CloudWindOffset(cloud, cloud.WindMetersPerSecond.Z), 0),
            new(cloud.ExtinctionPerMeter * radius, 0), new(cloud.SourceRadiancePerMeter * radius, 0),
            cloud.Seed, (uint)cloud.Shape, 1, sky.CloudLighting is { } light ? (uint)light.LightSampleCount |
                (light.LightDensityQuality == CloudLightDensityQuality.ShapeOnly ? 256u : 0u) : 0,
            sky.CloudLighting is { } sun ? new(sun.SunRadiance, sun.SingleScatteringAlbedo) : default,
            sky.CloudLighting is { } ambient ? new(ambient.SkyRadiance, ambient.LightDistanceMeters / radius) : default);
    }

    private static float CloudWindOffset(in CloudProfile cloud, float velocity)
    {
        if (velocity == 0) return 0;
        var periodMeters = (double)cloud.FeatureSizeMeters * CloudField.PeriodCells;
        var displacement = (cloud.SimulationTimeSeconds % (periodMeters / Math.Abs((double)velocity))) * velocity;
        var cells = displacement / cloud.FeatureSizeMeters;
        return (float)((cells % CloudField.PeriodCells + CloudField.PeriodCells) % CloudField.PeriodCells);
    }

    private readonly record struct CloudConstants(Vector4 Shell, Vector4 Offset, Vector4 Extinction, Vector4 Source,
        uint Seed, uint Shape, uint Enabled, uint LightSamples, Vector4 Sun, Vector4 Sky);
}

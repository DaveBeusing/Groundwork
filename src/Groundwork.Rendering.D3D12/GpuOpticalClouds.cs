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
        // Layers bring their own density input. They share the lighting values. The place of their column map takes the first two.
        if (sky.CloudLayers is { } layers && sky.CloudLighting is { } layered)
        {
            var columns = CloudColumnView.Create(layers, sky.PlanetRadiusMeters, sky.EyeMeters, layered.LightDistanceMeters);
            return new(columns.CentreFinest, columns.AcrossScale, default, default, 0, 0, 1, (uint)layered.LightSampleCount,
                new(layered.SunRadiance, layered.SingleScatteringAlbedo),
                new(layered.SkyRadiance, layered.LightDistanceMeters / sky.PlanetRadiusMeters), default);
        }
        if (sky.Clouds is not { } cloud) return default;
        // A requested world-cloud shell retains its boundaries and sample apportionment even
        // at zero coverage/source. Weather must not switch the atmosphere quadrature at zero.
        if (sky.Optical is not { VolumeSky: true } && (cloud.Coverage == 0 ||
            cloud.ExtinctionPerMeter == Vector3.Zero && cloud.SourceRadiancePerMeter == Vector3.Zero))
            return default;
        var radius = sky.PlanetRadiusMeters;
        var weights = cloud.FormationWeights is { } raw
            ? raw / (raw.X + raw.Y + raw.Z + raw.W) : Vector4.Zero;
        var chartScale = cloud.FormationWeights.HasValue
            ? new Vector3(1, 1 + weights.Z, 1 + 2 * weights.Z) : Vector3.One;
        var offset = cloud.AdvectionOffsetCells ?? new Vector3(
            CloudWindOffset(cloud, cloud.WindMetersPerSecond.X, chartScale.X),
            CloudWindOffset(cloud, cloud.WindMetersPerSecond.Y, chartScale.Y),
            CloudWindOffset(cloud, cloud.WindMetersPerSecond.Z, chartScale.Z));
        return new(new(cloud.BaseAltitudeMeters / radius, cloud.ThicknessMeters / radius,
                radius / cloud.FeatureSizeMeters, cloud.Coverage),
            new(offset, 0),
            new(cloud.ExtinctionPerMeter * radius, 0), new(cloud.SourceRadiancePerMeter * radius, 0),
            cloud.Seed, cloud.FormationWeights.HasValue ? 4u : (uint)cloud.Shape, 1, sky.CloudLighting is { } light ? (uint)light.LightSampleCount |
                (light.LightDensityQuality == CloudLightDensityQuality.ShapeOnly ? 256u : 0u) : 0,
            sky.CloudLighting is { } sun ? new(sun.SunRadiance, sun.SingleScatteringAlbedo) : default,
            sky.CloudLighting is { } ambient ? new(ambient.SkyRadiance, ambient.LightDistanceMeters / radius) : default, weights);
    }

    private static float CloudWindOffset(in CloudProfile cloud, float velocity, float chartScale = 1)
    {
        if (velocity == 0) return 0;
        var effectiveFeature = (double)cloud.FeatureSizeMeters / chartScale;
        var periodMeters = effectiveFeature * CloudField.PeriodCells;
        var displacement = (cloud.SimulationTimeSeconds % (periodMeters / Math.Abs((double)velocity))) * velocity;
        var cells = displacement / effectiveFeature;
        return (float)((cells % CloudField.PeriodCells + CloudField.PeriodCells) % CloudField.PeriodCells);
    }

    private readonly record struct CloudConstants(Vector4 Shell, Vector4 Offset, Vector4 Extinction, Vector4 Source,
        uint Seed, uint Shape, uint Enabled, uint LightSamples, Vector4 Sun, Vector4 Sky, Vector4 BlendWeights);
}

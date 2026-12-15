using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpCloudOpticalLightDensityQualityRetainsViewAndBounds() => VerifyCloudLightDensity(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaCloudOpticalLightDensityQualityRetainsViewAndBounds() => VerifyCloudLightDensity(false);

    private static void VerifyCloudLightDensity(bool warp)
    {
        const int width = 256, height = 144, pairs = 4;
        var pole = Vector3.Normalize(new Vector3(.613f, .79f, 0));
        var north = Vector3.Normalize(Vector3.UnitY - pole * pole.Y);
        var forward = Vector3.Normalize(north + pole * .5f);
        var up = Vector3.Normalize(pole - forward * Vector3.Dot(pole, forward));
        var sun = Vector3.Normalize(forward + pole);
        var basis = AuroraOpticalSky() with { EyeMeters = pole * 4104, Forward = forward, Up = up,
            SunDirection = sun, SunRadiance = 8, Aurora = null };
        var illumination = new CloudIllumination(sun, new(8), new(.6f, .8f, 1), .9f, 400, 4);
        var times = new Dictionary<ulong, double>();
        var samples = new List<(ulong Sequence, CloudShape Shape, CloudLightDensityQuality Quality, int Pair)>();
        var errors = new List<object>();
        var ledger = new ResourceDiagnostics();
        var hooks = new GpuRetirementTestHooks(AfterSkyTimingRetired: (sequence, fence, frameUs, passUs, present) =>
        { if (present) times[sequence] = passUs; });
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, opticalPreview: true, skySolarTable: false, fuseTerrainSky: false,
            resourceDiagnostics: ledger, retirementHooks: hooks);
        AssertPlanetAdapter(gpu.Adapter, warp);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        Assert.IsTrue(gpu.DredEnabled);
        gpu.EnableSkyTimingForTests();
        ulong sequence = 0;
        var directory = Environment.GetEnvironmentVariable("GROUNDWORK_CLOUD_LIGHT_QUALITY_DIRECTORY");
        if (directory is not null) Directory.CreateDirectory(directory);
        foreach (var shape in Enum.GetValues<CloudShape>())
        {
            var cloud = OpticalCloud() with { Shape = shape, BaseAltitudeMeters = 20, ThicknessMeters = 60,
                FeatureSizeMeters = 48, Coverage = shape == CloudShape.Stratus ? .85f : .55f,
                ExtinctionPerMeter = new(.04f), SourceRadiancePerMeter = Vector3.Zero };
            var full = basis with { Clouds = cloud, CloudLighting = illumination };
            var coarse = full with { CloudLighting = illumination with { LightDensityQuality = CloudLightDensityQuality.ShapeOnly } };
            var reference = Read(full);
            AssertPixelsEqual(reference, Read(full with { CloudLighting = illumination with { LightDensityQuality = CloudLightDensityQuality.Full } }));
            var reduced = Read(coarse);
            AssertPixelsEqual(reduced, Read(coarse));
            // No direct sunlight means the light-noise approximation cannot change view extinction or sky source.
            var noSun = full with { CloudLighting = illumination with { SunRadiance = Vector3.Zero } };
            AssertPixelsEqual(Read(noSun), Read(noSun with { CloudLighting = noSun.CloudLighting!.Value with
                { LightDensityQuality = CloudLightDensityQuality.ShapeOnly } }));
            double sum = 0;
            var maximum = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            for (var channel = 0; channel < 3; channel++)
            {
                var difference = Math.Abs(reference.ColorAt(x, y)[channel] - reduced.ColorAt(x, y)[channel]);
                maximum = Math.Max(maximum, difference);
                sum += difference;
            }
            var mean = sum / (width * height * 3);
            // Declared bounded-fixture screening criteria, not global/production error guarantees.
            Assert.IsLessThanOrEqualTo(2.0, mean, $"{shape} mean display-byte error exceeds the declared screen.");
            Assert.IsLessThanOrEqualTo(16, maximum, $"{shape} maximum display-byte error exceeds the declared screen.");
            errors.Add(new { Shape = shape, MeanDisplayByteError = mean, MaximumDisplayByteError = maximum });
            if (directory is not null)
            {
                WriteSkyDepthBitmap(Path.Combine(directory, $"{(warp ? "warp" : "hardware")}-{shape}-full.bmp"), width, height, reference);
                WriteSkyDepthBitmap(Path.Combine(directory, $"{(warp ? "warp" : "hardware")}-{shape}-shape.bmp"), width, height, reduced);
            }
            for (var pair = 0; pair < pairs; pair++)
            {
                // Alternate order; each frame waits only through this existing correctness readback fixture.
                if ((pair & 1) == 0) { Sample(full, pair); Sample(coarse, pair); }
                else { Sample(coarse, pair); Sample(full, pair); }
            }
        }
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        Assert.IsTrue(ledger.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);
        var observations = samples.Select(sample => new { sample.Sequence, sample.Shape, sample.Quality, sample.Pair,
            OpticalMicroseconds = times[sample.Sequence] }).ToArray();
        if (directory is not null)
            File.WriteAllText(Path.Combine(directory, warp ? "warp.json" : "hardware.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Width = width, Height = height, Adapter = gpu.Adapter,
                    Errors = errors, Observations = observations }, CloudCaptureJson));

        OffscreenFrame Read(RenderSky sky) => GpuDevice.RenderOffscreen(gpu, width, height,
            new RenderFrame(++sequence, Vector4.UnitW) { Sky = sky });
        void Sample(RenderSky sky, int pair)
        {
            Read(sky);
            samples.Add((sequence, sky.Clouds!.Value.Shape, sky.CloudLighting!.Value.LightDensityQuality, pair));
        }
        static void AssertPixelsEqual(OffscreenFrame a, OffscreenFrame b)
        {
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) Assert.IsTrue(a.ColorAt(x, y).SequenceEqual(b.ColorAt(x, y)));
        }
    }
}

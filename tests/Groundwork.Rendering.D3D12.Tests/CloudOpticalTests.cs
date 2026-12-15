using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly System.Text.Json.JsonSerializerOptions CloudCaptureJson = new() { IncludeFields = true };

    [TestMethod]
    public void CloudOpticalLayoutPreservesVolumePrefixAndAlignedReferenceRing()
    {
        var flags = BindingFlags.NonPublic;
        Assert.AreEqual(256, Marshal.SizeOf(typeof(GpuDevice).GetNestedType("OpticalConstants", flags)!));
        var referenceSize = Marshal.SizeOf(typeof(GpuDevice).GetNestedType("ReferenceOpticalConstants", flags)!);
        Assert.AreEqual(384, referenceSize);
        var stride = (int)typeof(GpuDevice).GetField("OpticalConstantStride", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        Assert.AreEqual((referenceSize + 255) & ~255, stride);
        var sky = AuroraOpticalSky() with { Clouds = OpticalCloud() };
        var illumination = new CloudIllumination(sky.SunDirection, new(8), new(.2f), .9f, 600, 4);
        Assert.IsTrue(new RenderFrame(1, Vector4.Zero) { Sky = sky with { CloudLighting = illumination } }.IsValid);
        Assert.IsFalse(new RenderFrame(1, Vector4.Zero) { Sky = sky with { Clouds = null, CloudLighting = illumination } }.IsValid);
        Assert.IsFalse(new RenderFrame(1, Vector4.Zero) { Sky = sky with { CloudLighting = illumination with { LightSampleCount = 9 } } }.IsValid);
        Assert.IsFalse(new RenderFrame(1, Vector4.Zero) { Sky = sky with { CloudLighting = illumination with { SunDirection = -sky.SunDirection } } }.IsValid);
        Assert.IsTrue(new RenderFrame(1, Vector4.Zero) { Sky = sky }.IsValid);
        Assert.IsFalse(new RenderFrame(1, Vector4.Zero) { Sky = sky with { Optical = null } }.IsValid);
        Assert.IsTrue(new RenderFrame(1, Vector4.Zero) { Sky = sky with { Optical = new(1) { VolumeSky = true } } }.IsValid,
            "Authoring validity grants no current-world coverage; native source admission remains required.");
        Assert.IsFalse(new RenderFrame(1, Vector4.Zero) { Sky = sky with { Clouds = OpticalCloud() with { SimulationTimeSeconds = double.NaN } } }.IsValid);
        Assert.IsTrue(GpuDevice.CloudNativeProfileIsSupported(OpticalCloud(), sky.PlanetRadiusMeters));
        Assert.IsFalse(GpuDevice.CloudNativeProfileIsSupported(OpticalCloud() with
            { Shape = CloudShape.Cumulonimbus, Coverage = float.Epsilon }, sky.PlanetRadiusMeters));
        Assert.IsFalse(GpuDevice.CloudNativeProfileIsSupported(OpticalCloud() with { FeatureSizeMeters = 0.01f }, sky.PlanetRadiusMeters));
    }

    [TestMethod]
    public void CloudOpticalConstantPreparationBoundsWindAndPreservesSeed()
    {
        var method = typeof(GpuDevice).GetMethod("PrepareCloudConstants", BindingFlags.NonPublic | BindingFlags.Static)!;
        var cloud = OpticalCloud() with { Seed = uint.MaxValue, SimulationTimeSeconds = double.MaxValue,
            WindMetersPerSecond = new(1024, -1024, float.Epsilon) };
        var sky = AuroraOpticalSky() with { Clouds = cloud };
        var constants = method.Invoke(null, [sky])!;
        var type = constants.GetType();
        Assert.AreEqual(128, Marshal.SizeOf(type));
        Assert.AreEqual(uint.MaxValue, (uint)type.GetProperty("Seed")!.GetValue(constants)!);
        var offset = (Vector4)type.GetProperty("Offset")!.GetValue(constants)!;
        Assert.IsTrue(offset.X is >= 0 and <= 64 && offset.Y is >= 0 and <= 64 && offset.Z is >= 0 and <= 64);
        var empty = method.Invoke(null, [sky with { Clouds = cloud with { Coverage = 0 } }])!;
        Assert.AreEqual(0u, (uint)type.GetProperty("Enabled")!.GetValue(empty)!);
        var shapeConstants = method.Invoke(null, [sky with { CloudLighting = new CloudIllumination(
            sky.SunDirection, Vector3.One, Vector3.Zero, .9f, 100, 8)
            { LightDensityQuality = CloudLightDensityQuality.ShapeOnly } }])!;
        Assert.AreEqual(264u, (uint)type.GetProperty("LightSamples")!.GetValue(shapeConstants)!);
        var paused = method.Invoke(null, [sky])!;
        Assert.AreEqual(constants, paused);
    }

    [TestMethod]
    public void WarpCloudOpticalSharesDepthCompositionPauseAndRingReuse() => VerifyCloudOptical(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaCloudOpticalSharesDepthCompositionPauseAndRingReuse() => VerifyCloudOptical(false);

    private static void VerifyCloudOptical(bool warp)
    {
        const int width = 161, height = 91;
        var sky = AuroraOpticalSky();
        var forward = sky.Forward;
        var up = sky.Up;
        var ledger = new ResourceDiagnostics();
        var timings = new List<object>();
        var settingsByFrame = new List<object>();
        var hooks = new GpuRetirementTestHooks(AfterSkyTimingRetired: (sequence, fence, frameUs, passUs, present) =>
            timings.Add(new { Sequence = sequence, Fence = fence, FrameMicroseconds = frameUs,
                OpticalMicroseconds = passUs, HasPass = present }));
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, opticalPreview: true, skySolarTable: false, fuseTerrainSky: false,
            resourceDiagnostics: ledger, retirementHooks: hooks, region: AuroraOpaquePlane(forward, up));
        AssertPlanetAdapter(gpu.Adapter, warp);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        Assert.IsTrue(gpu.DredEnabled);
        gpu.EnableSkyTimingForTests();
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(Vector3.Zero, forward, up), sky.VerticalFieldOfView, .1f, 20000)
        {
            PropOrigin = new(sky.EyeMeters.X, sky.EyeMeters.Y, sky.EyeMeters.Z),
            PropEye = new(sky.EyeMeters.X, sky.EyeMeters.Y, sky.EyeMeters.Z),
        };
        ulong sequence = 0;
        var emptySky = sky with { Aurora = sky.Aurora!.Value with { Activity = 0 } };
        var empty = Read(emptySky, scene);
        var zero = Read(emptySky with { Clouds = OpticalCloud() with { Coverage = 0 } }, scene);
        Assert.AreEqual(0, Changed(empty, zero));
        var cloudySky = emptySky with { Clouds = OpticalCloud() };
        var cloudy = Read(cloudySky, scene);
        Assert.IsGreaterThan(100, Changed(empty, cloudy));
        Assert.AreEqual(D3D12OpticalStatus.Ready, gpu.OpticalStatusForTests);
        Assert.AreEqual(0, Changed(cloudy, Read(cloudySky, scene)));
        Assert.AreEqual(0, Changed(cloudy, Read(cloudySky, scene))); // Wrap the existing three-slice ring.
        var moving = Read(cloudySky with { Clouds = OpticalCloud() with { SimulationTimeSeconds = 3 } }, scene);
        Assert.IsGreaterThan(100, Changed(cloudy, moving));
        var litCloud = OpticalCloud() with { SourceRadiancePerMeter = Vector3.Zero };
        var illumination = new CloudIllumination(sky.SunDirection, new(16), new(.15f, .2f, .3f), .9f, 600, 4);
        var litSky = cloudySky with { Clouds = litCloud, CloudLighting = illumination };
        var lit = Read(litSky, scene);
        Assert.IsGreaterThan(100, Changed(Read(litSky with { CloudLighting = null }, scene), lit));
        Assert.AreEqual(0, Changed(lit, Read(litSky, scene)), "Paused lighting is deterministic.");
        var unshadowed = Read(litSky with { CloudLighting = illumination with { LightDistanceMeters = 0 } }, scene);
        Assert.IsGreaterThan(100, Changed(lit, unshadowed), "Finite self-shadowing changes the rendered cloud interior.");
        foreach (var shape in new[] { CloudShape.Stratus, CloudShape.Cirrus, CloudShape.Cumulonimbus })
        {
            var profile = litSky with { Clouds = litCloud with { Shape = shape } };
            var formed = Read(profile, scene);
            Assert.IsGreaterThan(100, Changed(lit, formed), $"{shape} changes the rendered formation.");
            Assert.AreEqual(0, Changed(formed, Read(profile, scene)));
        }
        Read(litSky with { Clouds = litCloud with { Shape = CloudShape.Cumulonimbus, Coverage = float.Epsilon } }, scene);
        Assert.AreEqual(D3D12OpticalStatus.InvalidView, gpu.OpticalStatusForTests);
        Assert.AreEqual(0, Changed(lit, Read(litSky, scene)), "Unsupported subnormal coverage cannot poison later frames.");
        var night = Read(litSky with { CloudLighting = illumination with { SunRadiance = Vector3.Zero } }, scene);
        Assert.IsGreaterThan(100, Changed(lit, night));
        var nearScene = scene with { World = Matrix4x4.CreateTranslation(forward * -292) };
        var nearEmpty = Read(emptySky, nearScene);
        var nearCloud = Read(cloudySky, nearScene);
        Assert.IsLessThan(1f, nearCloud.DepthAt(width / 2, height / 2));
        Assert.AreEqual(0, Changed(nearEmpty, nearCloud), "Opaque geometry before the cloud shell blocks its complete contribution.");
        var overlap = Read(sky with { Clouds = OpticalCloud() }, scene);
        Assert.IsGreaterThan(100, Changed(cloudy, overlap));
        Read(cloudySky with { Clouds = OpticalCloud() with { FeatureSizeMeters = 0.01f } }, scene);
        Assert.AreEqual(D3D12OpticalStatus.InvalidView, gpu.OpticalStatusForTests,
            "An unsupported normalized cloud scale must select the existing fallback, never partial optical clouds.");
        Assert.AreEqual(0, Changed(cloudy, Read(cloudySky, scene)));
        GpuDevice.RenderOffscreen(gpu, 81, 47, new RenderFrame(++sequence, Vector4.UnitW, scene) { Sky = cloudySky });
        Assert.AreEqual(0, Changed(cloudy, Read(cloudySky, scene)));
        var rebase = new Vector3(1200, -40, 70);
        var rebased = Read(cloudySky, scene with { World = Matrix4x4.CreateTranslation(rebase),
            View = Matrix4x4.CreateLookAt(rebase, rebase + forward, up),
            PropOrigin = new(sky.EyeMeters.X - rebase.X, sky.EyeMeters.Y - rebase.Y, sky.EyeMeters.Z - rebase.Z) });
        Assert.IsLessThanOrEqualTo(2, Changed(cloudy, rebased));
        // A below-layer view gives visual reviewers an actual sky formation, rather than only a dark depth fixture.
        var pole = Vector3.Normalize(sky.EyeMeters);
        var north = Vector3.Normalize(Vector3.UnitY - pole * pole.Y);
        var scenicForward = Vector3.Normalize(north + pole * .5f);
        var scenicUp = Vector3.Normalize(pole - scenicForward * Vector3.Dot(pole, scenicForward));
        var scenicSun = Vector3.Normalize(scenicForward + pole);
        foreach (var shape in Enum.GetValues<CloudShape>())
        {
            var cloud = litCloud with { Shape = shape, BaseAltitudeMeters = 20, ThicknessMeters = 60,
                FeatureSizeMeters = 48, Coverage = shape == CloudShape.Stratus ? .85f : .55f, ExtinctionPerMeter = new(.04f) };
            var scenic = litSky with { EyeMeters = pole * (sky.PlanetRadiusMeters + 8), Forward = scenicForward,
                Up = scenicUp, Clouds = cloud, SunDirection = scenicSun, SunRadiance = 8,
                CloudLighting = illumination with { SunDirection = scenicSun, SunRadiance = new(8),
                    SkyRadiance = new(.6f, .8f, 1), LightDistanceMeters = 400 } };
            var formation = Read(scenic, null);
            Assert.AreEqual(0, Changed(formation, Read(scenic, null)));
        }
        Read(litSky with { CloudLighting = illumination with { LightSampleCount = 1 } }, scene);
        Read(litSky with { CloudLighting = illumination with { LightSampleCount = 8 } }, scene);
        Read(litSky with { CloudLighting = illumination with { LightSampleCount = 1 },
            Optical = litSky.Optical!.Value with { Quality = RenderOpticalQuality.FullResolution64 } }, scene);
        Assert.IsTrue(ledger.TryRead(out var live));
        Assert.IsLessThanOrEqualTo(36UL * 1024 * 1024 + 65536, live.GetBalance(D3D12ResourceOwner.Optical).LiveBytes);
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        Assert.IsTrue(ledger.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);
        if (Environment.GetEnvironmentVariable("GROUNDWORK_CLOUD_LIGHT_CAPTURE_DIRECTORY") is { Length: > 0 } evidence)
            File.WriteAllText(Path.Combine(evidence, warp ? "warp-timings.json" : "hardware-timings.json"),
                System.Text.Json.JsonSerializer.Serialize(new { Width = width, Height = height, Adapter = gpu.Adapter,
                    Frames = settingsByFrame, Timings = timings }, CloudCaptureJson));

        OffscreenFrame Read(RenderSky settings, RenderScene? content)
        {
            var image = GpuDevice.RenderOffscreen(gpu, width, height,
                new RenderFrame(++sequence, Vector4.UnitW, content) { Sky = settings });
            settingsByFrame.Add(new { Sequence = sequence, settings.Clouds, settings.CloudLighting, settings.SunDirection, settings.Optical });
            if (Environment.GetEnvironmentVariable("GROUNDWORK_CLOUD_LIGHT_CAPTURE_DIRECTORY") is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
                WriteSkyDepthBitmap(Path.Combine(directory, $"{(warp ? "warp" : "hardware")}-{sequence:D2}-{settings.Clouds?.Shape}.bmp"), width, height, image);
            }
            return image;
        }
        static int Changed(OffscreenFrame a, OffscreenFrame b)
        {
            var count = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (!a.ColorAt(x, y).SequenceEqual(b.ColorAt(x, y))) count++;
            return count;
        }
    }

    private static CloudProfile OpticalCloud() => new(CloudShape.Cumulus, 42, 0, 80, 120, 100,
        new(40, 0, 0), 1, new(.01f, .012f, .015f), new(.02f, .025f, .035f));
}

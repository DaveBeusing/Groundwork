using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly JsonSerializerOptions AirOnlyChartJsonOptions = new() { IncludeFields = true };

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(4097f, -.02f)]
    [DataRow(4135f, .05f)]
    [DataRow(4137f, .05f)]
    [DataRow(4149f, .05f)]
    [DataRow(4198f, -.35f)]
    [DataRow(4210f, .05f)]
    public void NvidiaAirOnlyChartPreserves1080pImages(float eyeRadius, float sunHeight) =>
        VerifyAirOnlyChart(eyeRadius, sunHeight);

    private static void VerifyAirOnlyChart(float eyeRadius, float sunHeight)
    {
        const int width = 1920, height = 1080;
        // Keep terrain and an occluder on the left. The remaining horizon is
        // visible, so both terrain and chart/physical background are compared.
        var region = new RenderMeshRegion([
            new(ExpandOrbitFusionMesh(MappedQuad(-8, -3, 3, -24, Int01Textures.Rock)), Vector3.Zero),
            new(ExpandOrbitFusionMesh(MappedQuad(-6, -4, 1, -21.5f, Int01Textures.OrbitProxy)), Vector3.Zero),
        ]);
        var identity = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, eyeRadius, 0), AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40, AerosolHeightMeters = 14,
            SunDirection = Vector3.Normalize(new(0, sunHeight, -1)),
        };
        var withinSurfaceLayer = eyeRadius <= sky.PlanetRadiusMeters + sky.RayleighHeightMeters;
        using var session = new D3D12DeviceSession(useWarp: false);
        var baselineOnly = Environment.GetEnvironmentVariable("GROUNDWORK_AIR_ONLY_CHART_BASELINE_ONLY") == "1";

        var reference = Capture(fallback: false, lastOwner: baselineOnly);
        if (baselineOnly)
        {
            Export(reference, airOnlyChartRequested: false);
            return;
        }
        var cached = Capture(fallback: true, lastOwner: true);
        if (!baselineOnly)
        {
            Export(reference, airOnlyChartRequested: false);
            Export(cached, airOnlyChartRequested: true);
        }
        for (var mode = 0; mode < reference.Length; mode++)
        {
            var terrainPixels = 0;
            var skyPixels = 0;
            var terrainMismatches = 0;
            var depthMismatches = 0;
            var alphaMismatches = 0;
            var maximumSkyDifference = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var depth = reference[mode].DepthAt(x, y);
                var terrain = depth < MathF.BitDecrement(1);
                var expected = reference[mode].ColorAt(x, y);
                var actual = cached[mode].ColorAt(x, y);
                if (depth != cached[mode].DepthAt(x, y)) depthMismatches++;
                if (expected[3] != actual[3] || actual[3] != 255) alphaMismatches++;
                if (terrain)
                {
                    terrainPixels++;
                    if (!expected.SequenceEqual(actual)) terrainMismatches++;
                }
                else
                {
                    skyPixels++;
                    for (var channel = 0; channel < 3; channel++)
                        maximumSkyDifference = Math.Max(maximumSkyDifference, Math.Abs(expected[channel] - actual[channel]));
                }

            }
            Console.WriteLine($"Air-only chart shadow={mode != 0}, eye={eyeRadius}, sun={sunHeight}: " +
                $"terrain={terrainPixels}, sky={skyPixels}, maximum RGB byte difference={maximumSkyDifference}.");
            Assert.IsGreaterThan(0, terrainPixels);
            Assert.IsGreaterThan(0, skyPixels);
            Assert.AreEqual(0, terrainMismatches);
            Assert.AreEqual(0, depthMismatches);
            Assert.AreEqual(0, alphaMismatches, "The normal opt-in must retain its opaque alpha.");
            Assert.IsLessThanOrEqualTo(withinSurfaceLayer ? 1 : 0, maximumSkyDifference);

        }

        void Export(OffscreenFrame[] frames, bool airOnlyChartRequested)
        {
            if (Environment.GetEnvironmentVariable("GROUNDWORK_AIR_ONLY_CHART_IMAGE_OUTPUT") is not { Length: > 0 } output)
                return;
            var pose = FormattableString.Invariant($"eye-{eyeRadius:R}-sun-{sunHeight:R}");
            var directory = Path.Combine(Path.GetFullPath(output), pose);
            Directory.CreateDirectory(directory);
            var assembly = typeof(D3D12DeviceSession).Assembly.Location;
            var rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly)));
            for (var mode = 0; mode < frames.Length; mode++)
            {
                var name = (airOnlyChartRequested ? "air-only-on" : "air-only-off") + (mode == 0 ? "-color" : "-shadow");
                var prefix = Path.Combine(directory, name);
                if (File.Exists(prefix + ".rgba") || File.Exists(prefix + ".depth-f32") || File.Exists(prefix + ".json"))
                    throw new InvalidOperationException("Use a fresh raw-chart image evidence directory.");
                var colors = GC.AllocateUninitializedArray<byte>(width * height * 4);
                var depths = GC.AllocateUninitializedArray<float>(width * height);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var index = y * width + x;
                    frames[mode].ColorAt(x, y).CopyTo(colors.AsSpan(index * 4, 4));
                    depths[index] = frames[mode].DepthAt(x, y);
                }
                File.WriteAllBytes(prefix + ".rgba", colors);
                File.WriteAllBytes(prefix + ".depth-f32", MemoryMarshal.AsBytes(depths.AsSpan()));
                File.WriteAllText(prefix + ".json", JsonSerializer.Serialize(new
                {
                    schema = "air-only-chart-rgba-depth-v1", width, height, eyeRadius, sunHeight, sky,
                    airOnlyChartRequested, airOnlyEffective = airOnlyChartRequested && withinSurfaceLayer,
                    surfaceLayerHeightMeters = sky.RayleighHeightMeters, shadows = mode != 0, rendererSha256, depthLittleEndian = BitConverter.IsLittleEndian,
                }, AirOnlyChartJsonOptions));
            }
        }

        OffscreenFrame[] Capture(bool fallback, bool lastOwner)
        {
            var previous = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART");
            Environment.SetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART", fallback ? "1" : null);
            var draws = 0;
            var hooks = new GpuRetirementTestHooks(SkyDrawRecorded: () => draws++);

            GpuDevice gpu;
            try
            {
                gpu = new GpuDevice(false, enableDebugLayer: true, enableDred: true, region: region,
                session: session, retirementHooks: hooks, twilightPreview: true, skyLookupPrototype: false,
                skySolarTable: true, skyAtlasPrefilter: true, fuseTerrainSky: true, flatFusedSky: false,
                skyFallbackAtlas: false);
            }
            finally { Environment.SetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART", previous); }
            using var gpuOwner = gpu;
            AssertPlanetAdapter(gpu.Adapter, false);
            if (!SupportsOrbitFusionVrs(gpu))
                Assert.Inconclusive("The adapter lacks the required adaptive Atlas shader or VRS features.");
            ulong sequence = 0;
            GpuDevice.RenderOffscreen(gpu, 160, 96, Frame(false));
            for (var pending = 0; gpu.AtlasStagingForTests != 0 && pending < gpu.AtlasResourcesForTests.Length; pending++)
                GpuDevice.RenderOffscreen(gpu, 160, 96, Frame(false));
            Assert.AreEqual((nint)0, gpu.AtlasStagingForTests);
            var frames = new[] { Read(false), Read(true) };
            if (fallback)
            {
                var dispatches = typeof(GpuDevice).GetProperty("SkyAirOnlyChartDispatchesForTests",
                    BindingFlags.Instance | BindingFlags.NonPublic) ??
                    throw new InvalidOperationException("The candidate has no air-only chart dispatch witness.");
                var count = (ulong)dispatches.GetValue(gpu)!;
                if (!withinSurfaceLayer) Assert.AreEqual(0UL, count, "Views above one Rayleigh scale height must retain their original compute shader.");
                else Assert.IsGreaterThan(0UL, count);
            }
            Assert.IsNull(gpu.CaptureDred());
            if (lastOwner) session.Dispose();
            gpu.Dispose();
            if (lastOwner)
                AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
            return frames;

            RenderFrame Frame(bool shadows)
            {
                var camera = new VolumeCamera(identity, default, -Vector3.UnitZ, Vector3.UnitY, .65f, .1f, 100,
                    Vector4.One, Vector4.Zero)
                {
                    Sunlight = new(sky.SunDirection, new(.85f), new(.12f)), TerrainShadows = shadows,
                };
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, ++sequence, out var frame));
                return frame with { Sky = sky };
            }

            OffscreenFrame Read(bool shadows)
            {
                var standalone = draws;
                var fused = gpu.SkyFusedTerrainDrawsForTests;
                var shadowPasses = gpu.RecordedShadowPasses;
                var frame = GpuDevice.RenderOffscreen(gpu, width, height, Frame(shadows));
                Assert.AreEqual(0, draws - standalone);
                Assert.AreEqual(1UL, gpu.SkyFusedTerrainDrawsForTests - fused);
                if (shadows) Assert.IsGreaterThan(shadowPasses, gpu.RecordedShadowPasses);
                return frame;
            }
        }
    }
}

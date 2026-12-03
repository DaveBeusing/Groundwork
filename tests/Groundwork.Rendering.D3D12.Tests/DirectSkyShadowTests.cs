using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly JsonSerializerOptions DirectShadowEvidenceOptions = new() { IncludeFields = true, WriteIndented = true };
    [TestMethod]
    public void WarpDirectSkyShadowPreservesStarsAndLitBoundaries() => VerifyDirectSkyShadow(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaDirectSkyShadowPreservesStarsAndLitBoundaries() => VerifyDirectSkyShadow(false);

    private static RenderSky[] DirectSkyShadowPoses()
    {
        var sky = SkyFixture() with { EyeMeters = new(0, 4097, 0), SunDirection = -Vector3.UnitY };
        return
        [
            sky,
            sky with { SunDirection = Vector3.Normalize(new(0, -.04f, -1)) },
            sky with { SunDirection = Vector3.UnitY },
            sky with { SunDirection = -Vector3.UnitZ },
            sky with { EyeMeters = new(0, 4351.99f, 0) },
            sky with { EyeMeters = new(0, 4095, 0) },
            sky with { EyeMeters = new(0, 0, 8192), SunDirection = Vector3.UnitX },
            sky with { AtmosphereRadiusMeters = 5120 },
            sky with { SunDirection = Vector3.Normalize(new(0, -.14f, -1)) },
            sky with { SunDirection = Vector3.Normalize(new(0, -.20f, -1)) },
            sky with { SunAngularRadius = .25f },
            sky with { Forward = Vector3.Normalize(new(1, 0, 1)) },
            sky with { Forward = Vector3.Normalize(new(-1, 0, -1)) },
            sky with { Forward = Vector3.UnitY, Up = Vector3.UnitZ },
            sky with { StarSeed = 0 },
            sky with { StarSeed = uint.MaxValue },
            sky with { SunDirection = -Vector3.UnitZ, SunAngularRadius = .001f },
            sky with { SunDirection = -Vector3.UnitZ, SunAngularRadius = .25f },
            sky with { SunDirection = Vector3.Normalize(new(.97f, 0, -1)) },
            sky with { SunDirection = -Vector3.UnitZ, VerticalFieldOfView = .01f },
            sky with { SunDirection = -Vector3.UnitZ, VerticalFieldOfView = 3.13f },
            sky with { EyeMeters = new(0, 4149, 0), Forward = Vector3.Normalize(new(0, -.35f, -1)),
                Up = Vector3.Normalize(new(0, 1, -.35f)), SunDirection = Vector3.UnitY },
            sky with { EyeMeters = new(0, 4149, 0), Forward = -Vector3.UnitY, Up = Vector3.UnitZ, SunDirection = Vector3.UnitY },
            sky with { EyeMeters = new(0, 4096.0005f, 0), SunDirection = Vector3.UnitY },
            sky with { EyeMeters = new(0, 0, -8192), SunDirection = -Vector3.UnitZ },
            sky with { EyeMeters = new(0, 0, 262144), Forward = Vector3.Normalize(new(.015625f, 0, -1)),
                VerticalFieldOfView = .01f, SunDirection = Vector3.UnitX },
            sky with { EyeMeters = new(0, 0, 4352.25f), Forward = Vector3.Normalize(new(.94f, 0, -.34f)),
                VerticalFieldOfView = .15f, SunDirection = Vector3.UnitX },
            sky with { SunDirection = Vector3.Normalize(new(0, .51f, .86f)), SunAngularRadius = .25f,
                Forward = Vector3.Normalize(new(0, -.015f, -1)), Up = Vector3.Normalize(new(0, 1, -.015f)),
                VerticalFieldOfView = 1.2f },
        ];
    }

    private static void VerifyDirectSkyShadow(bool warp)
    {
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false);
        AssertPlanetAdapter(gpu.Adapter, warp);
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REQUIRE_DEBUG") == "1")
            Assert.IsTrue(gpu.DebugLayerEnabled);
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SHADOW_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null : Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null) Directory.CreateDirectory(directory);
        var poses = DirectSkyShadowPoses();
        OffscreenFrame? night = null;
        for (var index = 0; index < poses.Length; index++)
        {
            const int width = 320, height = 180;
            var frame = GpuDevice.RenderOffscreen(gpu, width, height,
                new RenderFrame((ulong)index + 1, Vector4.Zero) { Sky = poses[index] });
            if (index == 0) night = frame;
            var visible = 0;
            using var capture = new MemoryStream();
            using var writer = new BinaryWriter(capture);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var color = frame.ColorAt(x, y);
                Assert.AreEqual((byte)255, color[3]);
                Assert.AreEqual(1f, frame.DepthAt(x, y));
                if (color[0] > 8 || color[1] > 8 || color[2] > 8) visible++;
                writer.Write(color);
                writer.Write(frame.DepthAt(x, y));
            }
            Assert.IsGreaterThan(0, visible, "Stars, scattering or the solar disk must remain visible.");
            if (directory is not null)
                File.WriteAllBytes(Path.Combine(directory, index.ToString(CultureInfo.InvariantCulture) + ".rgba-depth"), capture.ToArray());
        }
        Assert.IsNotNull(night);
        var thin = GpuDevice.RenderOffscreen(gpu, 320, 180,
            new RenderFrame((ulong)poses.Length + 1, Vector4.Zero) { Sky = poses[0] with
            {
                RayleighScattering = Vector3.Zero, AerosolScattering = Vector3.Zero,
                RayleighExtinction = new(.000001f), AerosolExtinction = new(.000001f),
            } });
        var attenuatedStars = 0;
        for (var y = 0; y < 180; y++)
        for (var x = 0; x < 320; x++)
            if (thin.ColorAt(x, y)[0] > night.ColorAt(x, y)[0] + 2) attenuatedStars++;
        Assert.IsGreaterThan(0, attenuatedStars, "Night stars must retain nonzero atmospheric attenuation.");
        Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaDirectSkyShadowCollectsMoving1080pTimings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SHADOW_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated Direct shadow diagnostic explicitly.");
        const int count = 400, warmup = 40;
        using var gpu = new GpuDevice(false, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
            retirementHooks: new(AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { }));
        AssertPlanetAdapter(gpu.Adapter, false);
        gpu.EnableSkyTimingForTests();
        using var target = gpu.CreateSkyTimingTargetForTests(1920, 1080);
        var samples = new List<object>();
        ulong sequence = 0;
        var poses = DirectSkyShadowPoses();
        // Keep this fixture executable with the frozen pre-variant renderer.
        var sunlitSelection = typeof(GpuDevice).GetField("_skySunlitSelected", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (var phase in new[] { (Name: "night", Sky: poses[0]), (Name: "twilight", Sky: poses[1]),
            (Name: "day", Sky: poses[2]), (Name: "solar-disk", Sky: poses[3]), (Name: "ground", Sky: poses[21]),
            (Name: "high-sun-limb", Sky: poses[27]) })
        for (var index = -warmup; index < count; index++)
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, index * .0005f);
            var sky = phase.Sky with
            {
                EyeMeters = phase.Sky.EyeMeters + new Vector3(index * .005f, 0, 0),
                Forward = Vector3.Transform(phase.Sky.Forward, rotation),
                Up = Vector3.Transform(phase.Sky.Up, rotation),
                SunDirection = Vector3.Transform(phase.Sky.SunDirection, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, index * .00005f)),
            };
            Assert.IsLessThanOrEqualTo(.0001f, MathF.Abs(Vector3.Dot(sky.Forward, sky.Up)), "Timing cameras must stay orthogonal.");
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                gpu.TryRenderSkyTimingForTests(target, new RenderFrame(++sequence, Vector4.Zero) { Sky = sky }));
            var wait = Stopwatch.GetTimestamp();
            while (!gpu.IsIdle)
            {
                Assert.IsFalse(gpu.IsRemoved);
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(wait));
                Thread.Sleep(1);
            }
            var timing = gpu.ReadSkyTimingForTests(sequence);
            Assert.IsTrue(timing.HasSky);
            Assert.IsGreaterThan(timing.PassEdges.DrawStart, timing.PassEdges.DrawEnd);
            if (index >= 0) samples.Add(new { phase = phase.Name, index, sky, timing,
                sunlitVariantSelected = sunlitSelection?.GetValue(gpu) as bool? });
        }
        Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
        Assert.AreEqual(0UL, gpu.SkyPrefilterDispatchesForTests);
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SHADOW_OUTPUT") ??
            Path.Combine("artifacts", "direct-sky-shadow"));
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "timings.json"), JsonSerializer.Serialize(new
        {
            gpu.Adapter, width = 1920, height = 1080, count, warmup,
            rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
            limitation = "Offscreen Direct-only diagnostic with moving eye, camera and sun; no installed-game or Atlas qualification.",
            samples,
        }, DirectShadowEvidenceOptions));
        target.Dispose();
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }
}

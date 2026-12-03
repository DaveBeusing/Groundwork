using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpZeroRadianceSkyPreservesExtinctionAndPlanetOcclusion() => VerifyZeroRadianceSky(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaZeroRadianceSkyPreservesExtinctionAndPlanetOcclusion() => VerifyZeroRadianceSky(false);

    private static void VerifyZeroRadianceSky(bool warp)
    {
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false);
        AssertPlanetAdapter(gpu.Adapter, warp);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        const int width = 320, height = 180;
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_ZERO_SOLAR_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null :
            Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null) Directory.CreateDirectory(directory);
        var poses = DirectSkyShadowPoses();
        var captures = new List<byte[]>();
        OffscreenFrame? night = null;
        ulong sequence = 0;
        for (var index = 0; index < poses.Length; index++)
        {
            var sky = poses[index] with { SunRadiance = 0 };
            var frame = GpuDevice.RenderOffscreen(gpu, width, height,
                new RenderFrame(++sequence, Vector4.Zero) { Sky = sky });
            if (index == 0) night = frame;
            captures.Add(Capture(frame, index.ToString(CultureInfo.InvariantCulture)));
        }
        CollectionAssert.AreEqual(captures[0], captures[2], "Zero radiance must remove high-sun illumination.");
        CollectionAssert.AreEqual(captures[0], captures[3], "Zero radiance must remove the visible solar disk.");
        Assert.IsNotNull(night);
        var thin = GpuDevice.RenderOffscreen(gpu, width, height,
            new RenderFrame(++sequence, Vector4.Zero) { Sky = poses[0] with
            {
                SunRadiance = 0, RayleighScattering = Vector3.Zero, AerosolScattering = Vector3.Zero,
                RayleighExtinction = new(.000001f), AerosolExtinction = new(.000001f),
            } });
        Capture(thin, "thin");
        var attenuated = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (thin.ColorAt(x, y)[0] > night.ColorAt(x, y)[0] + 2) attenuated++;
        Assert.IsGreaterThan(0, attenuated, "Zero solar radiance must retain atmospheric star extinction.");
        var downward = GpuDevice.RenderOffscreen(gpu, width, height,
            new RenderFrame(++sequence, Vector4.Zero) { Sky = poses[0] with
            { SunRadiance = 0, Forward = -Vector3.UnitY, Up = Vector3.UnitZ } });
        Capture(downward, "downward");
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var color = downward.ColorAt(x, y);
            Assert.IsTrue(color[0] == 0 && color[1] == 0 && color[2] == 0,
                "Planet-intersecting rays must not reveal background stars.");
        }
        Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
        Assert.AreEqual(0UL, gpu.SkyPrefilterDispatchesForTests);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        byte[] Capture(OffscreenFrame frame, string name)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var color = frame.ColorAt(x, y);
                Assert.AreEqual((byte)255, color[3]);
                Assert.AreEqual(1f, frame.DepthAt(x, y));
                writer.Write(color);
                writer.Write(frame.DepthAt(x, y));
            }
            var bytes = stream.ToArray();
            if (directory is not null) File.WriteAllBytes(Path.Combine(directory, name + ".rgba-depth"), bytes);
            return bytes;
        }
    }

    [TestMethod]
    public void WarpZeroRadianceSkyDefersSunlitPipelineUntilLightContributes()
    {
        var attempts = 0;
        using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
            retirementHooks: new() { SkySunlitPipelineCreationFailure = () => { attempts++; return null; } });
        var sky = SkyFixture() with { EyeMeters = new(0, 4097, 0), SunDirection = Vector3.UnitY };
        GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(1, Vector4.Zero) { Sky = sky with { SunRadiance = 0 } });
        Assert.AreEqual(0, attempts, "A zero-radiance frame must not create the optional sunlit pipeline.");
        Assert.IsFalse(gpu.SkySunlitSelectedForTests);
        GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(2, Vector4.Zero) { Sky = sky });
        Assert.AreEqual(1, attempts);
        Assert.IsTrue(gpu.SkySunlitSelectedForTests);
        GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(3, Vector4.Zero) { Sky = sky with { SunRadiance = 0 } });
        Assert.AreEqual(1, attempts);
        Assert.IsFalse(gpu.SkySunlitSelectedForTests);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaZeroRadianceSkyCollectsFixed1080pTimings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_ZERO_SOLAR_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated zero-solar diagnostic explicitly.");
        const int count = 256, warmup = 64;
        using var gpu = new GpuDevice(false, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
            retirementHooks: new(AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { }));
        AssertPlanetAdapter(gpu.Adapter, false);
        Assert.IsTrue(gpu.DebugLayerEnabled);
        gpu.EnableSkyTimingForTests();
        using var target = gpu.CreateSkyTimingTargetForTests(1920, 1080);
        var samples = new List<object>();
        ulong sequence = 0;
        var poses = DirectSkyShadowPoses();
        foreach (var phase in new[] { (Name: "zero-night", Sky: poses[0] with { SunRadiance = 0 }),
            (Name: "zero-day", Sky: poses[2] with { SunRadiance = 0 }),
            (Name: "lit-night", Sky: poses[0]), (Name: "lit-day", Sky: poses[2]) })
        for (var index = -warmup; index < count; index++)
        {
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                gpu.TryRenderSkyTimingForTests(target, new RenderFrame(++sequence, Vector4.Zero) { Sky = phase.Sky }));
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
            if (index >= 0) samples.Add(new { phase = phase.Name, index, sky = phase.Sky, timing,
                sunlitVariantSelected = gpu.SkySunlitSelectedForTests });
        }
        Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
        Assert.AreEqual(0UL, gpu.SkyPrefilterDispatchesForTests);
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GROUNDWORK_ZERO_SOLAR_OUTPUT") ??
            Path.Combine(Path.GetTempPath(), "groundwork-zero-solar"));
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "timings.json"), JsonSerializer.Serialize(new
        {
            gpu.Adapter, width = 1920, height = 1080, count, warmup,
            rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
            limitation = "Fixed-camera offscreen Direct diagnostic; no installed-game, Lookup or Atlas qualification.",
            samples,
        }, DirectShadowEvidenceOptions));
        target.Dispose();
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }
}

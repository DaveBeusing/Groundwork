using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpLookupNeighborGeometryPreservesBoundaryImages() => VerifyLookupNeighborGeometry(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaLookupNeighborGeometryPreservesBoundaryImages() => VerifyLookupNeighborGeometry(false);

    private static RenderSky[] LookupNeighborGeometryPoses()
    {
        var sky = SkyFixture() with { EyeMeters = new(0, 4097, 0) };
        return
        [
            .. DirectSkyShadowPoses(),
            sky with { EyeMeters = new(0, 4096, 0) },
            sky with { EyeMeters = new(0, 4096.0005f, 0) },
            sky with { EyeMeters = new(0, MathF.BitDecrement(4352), 0) },
            sky with { EyeMeters = new(0, 4352, 0) },
            sky with { EyeMeters = new(0, MathF.BitIncrement(4352), 0) },
            sky with { EyeMeters = new(0, 0, 4351.75f),
                Forward = Vector3.Normalize(new(.94f, 0, -.34f)), VerticalFieldOfView = .15f,
                SunDirection = Vector3.UnitX },
        ];
    }

    private static void VerifyLookupNeighborGeometry(bool warp)
    {
        const int width = 320, height = 180;
        using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: true, skySolarTable: false);
        AssertPlanetAdapter(gpu.Adapter, warp);
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REQUIRE_DEBUG") == "1")
            Assert.IsTrue(gpu.DebugLayerEnabled);
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_LOOKUP_NEIGHBOR_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null : Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null) Directory.CreateDirectory(directory);
        var poses = LookupNeighborGeometryPoses();
        ulong sequence = 0;
        var receipts = new List<object>();
        for (var index = 0; index < poses.Length; index++)
        {
            var sky = poses[index];
            Assert.IsTrue(sky.IsValid, "Boundary fixture must stay within the public sky contract.");
            var ordinary = Read(maskEnabled: false);
            gpu.SetSkyLookupFallbackMaskForTests(true);
            var mask = Read(maskEnabled: true);
            gpu.SetSkyLookupFallbackMaskForTests(false);
            var restored = Read(maskEnabled: false);
            CollectionAssert.AreEqual(ordinary, restored, "A mask toggle must not leave stale lookup fields.");
            foreach (var item in new[] { (Name: "ordinary", Pixels: ordinary), (Name: "mask", Pixels: mask),
                (Name: "restored", Pixels: restored) })
            {
                var name = index.ToString("D2", CultureInfo.InvariantCulture) + "-" + item.Name;
                if (directory is not null)
                    File.WriteAllBytes(Path.Combine(directory, name + ".rgba-depth"), item.Pixels);
                receipts.Add(new { index, item.Name, sky,
                    sha256 = Convert.ToHexString(SHA256.HashData(item.Pixels)) });
            }

            byte[] Read(bool maskEnabled)
            {
                var frame = GpuDevice.RenderOffscreen(gpu, width, height,
                    new RenderFrame(++sequence, Vector4.Zero) { Sky = sky });
                using var capture = new MemoryStream(width * height * 8);
                using var writer = new BinaryWriter(capture);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var color = frame.ColorAt(x, y);
                    if (maskEnabled)
                        Assert.IsTrue(color[3] is 0 or 255, "Diagnostic mask must remain binary.");
                    else
                        Assert.AreEqual((byte)255, color[3]);
                    Assert.AreEqual(1f, frame.DepthAt(x, y));
                    writer.Write(color);
                    writer.Write(frame.DepthAt(x, y));
                }
                return capture.ToArray();
            }
        }
        Assert.AreEqual(sequence, gpu.SkyLookupDispatchesForTests);
        Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
        if (directory is not null)
            File.WriteAllText(Path.Combine(directory, "images.json"), JsonSerializer.Serialize(new
            {
                width, height, gpu.Adapter,
                rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
                receipts,
            }, SkyLookupEvidenceOptions));
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaLookupNeighborGeometryCollectsMoving1080pTimings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_LOOKUP_NEIGHBOR_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated lookup-neighbor diagnostic explicitly.");
        const int count = 400, warmup = 40;
        using var gpu = new GpuDevice(false, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: true, skySolarTable: false,
            retirementHooks: new(AfterSkyLookupGpuTimingRetired: (_, _, _, _) => { },
                AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { }));
        AssertPlanetAdapter(gpu.Adapter, false);
        gpu.EnableSkyTimingForTests();
        using var target = gpu.CreateSkyTimingTargetForTests(1920, 1080);
        var sky = SkyFixture() with { EyeMeters = new(0, 4097, 0) };
        var phases = new[]
        {
            (Name: "surface", Sky: sky with { SunDirection = Vector3.UnitY }),
            (Name: "twilight", Sky: sky with { SunDirection = Vector3.Normalize(new(0, -.04f, -1)) }),
            (Name: "ascent", Sky: sky with { EyeMeters = new(0, 4320, 0), SunDirection = -Vector3.UnitZ }),
            (Name: "exterior-control", Sky: sky with { EyeMeters = new(0, 0, 8192), SunDirection = Vector3.UnitX }),
        };
        ulong sequence = 0;
        var samples = new List<object>(count * phases.Length);
        foreach (var phase in phases)
        for (var index = -warmup; index < count; index++)
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, index * .0005f);
            var pose = phase.Sky with
            {
                EyeMeters = phase.Sky.EyeMeters + new Vector3(index * .005f, 0, 0),
                Forward = Vector3.Transform(phase.Sky.Forward, rotation),
                Up = Vector3.Transform(phase.Sky.Up, rotation),
            };
            Assert.IsTrue(pose.IsValid);
            Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                gpu.TryRenderSkyTimingForTests(target, new RenderFrame(++sequence, Vector4.Zero) { Sky = pose }));
            var wait = Stopwatch.GetTimestamp();
            while (!gpu.IsIdle)
            {
                Assert.IsFalse(gpu.IsRemoved);
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(wait));
                Thread.Sleep(1);
            }
            var timing = gpu.ReadSkyTimingForTests(sequence);
            Assert.IsTrue(timing.HasSky && timing.HasLookupSplit);
            Assert.IsGreaterThan(0d, timing.LookupComputeMicroseconds);
            Assert.IsTrue(double.IsFinite(timing.FrameMicroseconds));
            if (index >= 0) samples.Add(new { phase = phase.Name, index, sky = pose, timing });
        }
        Assert.AreEqual(sequence, gpu.SkyLookupDispatchesForTests);
        Assert.AreEqual(0UL, gpu.SkySolarTableDrawsForTests);
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GROUNDWORK_LOOKUP_NEIGHBOR_OUTPUT") ??
            Path.Combine("artifacts", "lookup-neighbor-geometry"));
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "timings.json"), JsonSerializer.Serialize(new
        {
            gpu.Adapter, width = 1920, height = 1080, count, warmup,
            rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
            limitation = "Offscreen lookup-only diagnostic, not Direct, Atlas or installed-game qualification.",
            samples,
        }, SkyLookupEvidenceOptions));
        target.Dispose();
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }
}

using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly JsonSerializerOptions PbrShadowEvidenceOptions = new() { IncludeFields = true, WriteIndented = true };

    [TestMethod]
    public void WarpPreviewPbrShadowContributionPreservesFullAndPartialShadows() => VerifyPbrShadowContribution(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPreviewPbrShadowContributionPreservesFullAndPartialShadows() => VerifyPbrShadowContribution(false);

    private static void VerifyPbrShadowContribution(bool warp)
    {
        const int width = 320, height = 180;
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_PBR_SHADOW_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null : Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null)
            Directory.CreateDirectory(directory);

        foreach (var phase in new[] { "full", "lit", "mixed" })
        {
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
                region: PbrShadowRegion(phase), twilightPreview: true);
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            var scene = PbrShadowScene();
            var shaded = Read(1, "shadow", scene);
            var lit = Read(2, "unshadowed", scene with { ShadowOrigin = null });
            var ambient = Read(3, "ambient", scene with { ShadowOrigin = null,
                Sunlight = scene.Sunlight.GetValueOrDefault() with { Direct = Vector3.Zero } });
            Assert.AreEqual(2UL, gpu.RecordedShadowPasses);
            var dark = 0;
            var bright = 0;
            var partial = 0;
            for (var y = 16; y < height - 16; y++)
            for (var x = 16; x < width - 16; x++)
            {
                var depth = shaded.DepthAt(x, y);
                Assert.IsLessThan(1f, depth);
                Assert.AreEqual(depth, lit.DepthAt(x, y));
                Assert.AreEqual(depth, ambient.DepthAt(x, y));
                var shadowCode = shaded.ColorAt(x, y)[0];
                var litCode = lit.ColorAt(x, y)[0];
                var ambientCode = ambient.ColorAt(x, y)[0];
                Assert.IsGreaterThan(ambientCode + 12, litCode, "The receiver must face nonzero direct light.");
                if (shadowCode == ambientCode) dark++;
                else if (shadowCode == litCode) bright++;
                else if (shadowCode > ambientCode + 1 && shadowCode < litCode - 1) partial++;
            }
            Console.WriteLine($"PBR preview {phase}: {dark} fully shaded, {bright} lit and {partial} PCF transition pixels.");
            var pixels = (width - 32) * (height - 32);
            if (phase == "full") Assert.AreEqual(pixels, dark);
            if (phase == "lit") Assert.AreEqual(pixels, bright);
            if (phase == "mixed")
            {
                Assert.IsGreaterThan(pixels / 4, dark);
                Assert.IsGreaterThan(pixels / 4, bright);
                Assert.IsGreaterThan(0, partial, "Fractional PCF must retain a nonzero direct term.");
            }
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

            OffscreenFrame Read(ulong sequence, string label, RenderScene input)
            {
                var image = GpuDevice.RenderOffscreen(gpu, width, height, new RenderFrame(sequence, Vector4.Zero, input));
                if (directory is not null)
                {
                    using var writer = new BinaryWriter(File.Create(Path.Combine(directory, $"pbr-{phase}-{label}.rgba-depth")));
                    for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        writer.Write(image.ColorAt(x, y));
                        writer.Write(image.DepthAt(x, y));
                    }
                }
                return image;
            }
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPreviewPbrShadowContributionCollects1080pTimings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_PBR_SHADOW_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated PBR shadow timing diagnostic explicitly.");
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_PBR_SHADOW_OUTPUT");
        Assert.IsFalse(string.IsNullOrEmpty(output), "Use a separate output directory per version and run.");
        var directory = Path.GetFullPath(output!);
        const int width = 1920, height = 1080, warmup = 40, count = 400;
        var samples = new List<object>(count * 3);
        object? adapter = null;
        foreach (var phase in new[] { "full", "lit", "mixed" })
        {
            using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true,
                region: PbrShadowRegion(phase), twilightPreview: true,
                retirementHooks: new(AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { }));
            AssertPlanetAdapter(gpu.Adapter, false);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            adapter ??= gpu.Adapter;
            gpu.EnableSkyTimingForTests();
            using var target = gpu.CreateSkyTimingTargetForTests(width, height);
            var scene = PbrShadowScene();
            for (var index = -warmup; index < count; index++)
            {
                ulong sequence = (ulong)(index + warmup + 1);
                var frame = new RenderFrame(sequence, Vector4.Zero, scene);
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, gpu.TryRenderSkyTimingForTests(target, frame));
                var start = Stopwatch.GetTimestamp();
                while (!gpu.IsIdle)
                {
                    Assert.IsFalse(gpu.IsRemoved);
                    Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(start));
                    Thread.Sleep(1);
                }
                var timing = gpu.ReadSkyTimingForTests(sequence);
                Assert.IsFalse(timing.HasSky);
                Assert.IsGreaterThan(timing.PassEdges.TerrainStart, timing.PassEdges.TerrainEnd);
                if (index >= 0)
                    samples.Add(new { phase, index, sequence, timing });
            }
            Assert.AreEqual(2UL, gpu.RecordedShadowPasses, "All measured frames must render against stable shadow maps.");
            target.Dispose();
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }

        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "timings.json"), JsonSerializer.Serialize(new
        {
            adapter, width, height, warmup, count,
            rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
            scope = "Offscreen Preview numeric PBR, one receiver and one offscreen caster, stable cached shadow maps.",
            samples,
        }, PbrShadowEvidenceOptions));
    }

    private static RenderScene PbrShadowScene() => new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, .65f, .1f, 100)
    {
        Sunlight = new(new(.8f, 0, .6f), new(1.4f), new(.12f)),
        ShadowOrigin = new(0, 0, 0),
        TerrainMaterial = new PbrMaterialDescriptor(new(.58f, .31f, .12f), 0, .65f, .8f, new(.01f), 1),
    };

    private static RenderMeshRegion PbrShadowRegion(string phase)
    {
        // The angled light moves the caster's shadow into the camera frustum.
        // The caster remains entirely to the right of that frustum itself.
        const float casterShift = 14 * .8f / .6f;
        var casterLeft = phase switch { "full" => casterShift - 13, "lit" => casterShift + 16, _ => casterShift };
        var casterTilt = phase == "mixed" ? .2f : 0;
        return new([
            new(Quad(-16, 16, 10, -18), Vector3.Zero),
            new(Quad(casterLeft, casterLeft + 26, 10, -4, casterTilt), Vector3.Zero),
        ]);

        static RenderMesh Quad(float left, float right, float height, float z, float tilt = 0)
        {
            var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
            return RenderMesh.CreateWithTerrainNormals(
                [new(left - tilt, -height, z), new(right, -height, z), new(right, height, z), new(left + tilt, height, z)],
                [0, 1, 2, 0, 2, 3], [], [normal, normal, normal, normal]);
        }
    }
}

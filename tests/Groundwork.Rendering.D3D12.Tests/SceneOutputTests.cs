using System.Numerics;
using Groundwork.Rendering.Passes;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void SceneOutputIsDefaultOffAndRejectsInvalidExposure()
    {
        Assert.IsNull(new D3D12DiagnosticsOptions().SceneColorOutput);
        Assert.IsTrue(new D3D12SceneColorOutput().IsValid);
        foreach (var exposure in new[] { 0, -1, float.NaN, float.PositiveInfinity, D3D12SceneColorOutput.MaximumExposure * 2 })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                new GpuDevice(warp: true, sceneColorOutput: new(exposure)).Dispose());
    }

    [TestMethod]
    public void SceneOutputCurveEncodesReferenceValuesAndStaysMonotonic()
    {
        // Linear 0.2158605 is sRGB 128. Below the shoulder the curve is the plain sRGB encode.
        Assert.AreEqual(128f, 255 * GpuDevice.EncodeSceneColor(new(0.2158605f), 1).X, 0.01f);
        Assert.AreEqual(GpuDevice.EncodeSceneColor(new(0.4f), 1), GpuDevice.EncodeSceneColor(new(0.2f), 2));
        Assert.AreEqual(Vector3.Zero, GpuDevice.EncodeSceneColor(new(-1), 1));
        var previous = -1f;
        for (var step = 0; step <= 4096; step++)
        {
            var value = GpuDevice.EncodeSceneColor(new(step / 256f), 1).X;
            Assert.IsGreaterThanOrEqualTo(previous, value);
            Assert.IsLessThanOrEqualTo(1f, value);
            Assert.IsLessThan(0.05f, value - Math.Max(previous, 0), "The shoulder must join without a step.");
            previous = value;
        }
        var bright = GpuDevice.EncodeSceneColor(new(8, 2, 0), 1);
        Assert.IsGreaterThan(bright.Y, bright.X);
        Assert.IsGreaterThan(0f, bright.Z, "Bright saturated light must approach white.");
        foreach (var display in new[] { 0f, 0.18f, 0.42f, 0.8f })
        {
            var linear = GpuDevice.SceneLinear(new(display)).X;
            Assert.AreEqual(display, linear / (1 + linear), 1e-6f);
        }
        Assert.AreEqual(4f, GpuDevice.SceneLinear(Vector3.One).X, 1e-4f);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanWritesLinearColorAndEncodesOnce(bool preview)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true,
            TransparentPropsAfterSky: preview, SkyAfterOpaque: preview, SceneColor: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        var linear = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba16Float);
        var display = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba8Unorm);
        var writers = plan.Passes.Where(pass => pass.Outputs.Any(output => output.Resource == display.Id)).ToArray();
        Assert.AreEqual(GpuPassPlan.SceneOutput, writers.Single().Id);
        var output = writers[0].Outputs.Single();
        Assert.AreEqual(RenderLoadAction.Discard, output.Load);
        Assert.AreEqual(RenderWriteCoverage.Complete, output.Coverage);
        Assert.AreEqual(new RenderPassInput(linear.Id, new(0, 1), RenderResourceState.ShaderRead), writers[0].Inputs.Single());
        foreach (var id in new[] { GpuPassPlan.Clear, GpuPassPlan.Sky, GpuPassPlan.Terrain, GpuPassPlan.Props })
            Assert.IsTrue(plan.Passes.Single(pass => pass.Id == id).Outputs.Any(write => write.Resource == linear.Id));
        Assert.AreEqual(GpuPassPlan.Copy, plan.Passes[plan.Passes.IndexOf(writers[0]) + 1].Id);

        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Optical = true, SkyAfterOpaque = true, TransparentPropsAfterSky = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { SkyReplacesColorClear = true, SkyAfterOpaque = true }, out _));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { SceneColor = false }, out var ordinary));
        Assert.IsFalse(ordinary!.Resources.Any(resource => resource.Format == RenderResourceFormat.Rgba16Float));
    }

    [TestMethod]
    [DataRow(1f)]
    [DataRow(2f)]
    public void WarpSceneOutputEncodesLitTerrainAndKeepsDepthAcrossResize(float exposure)
    {
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Fog = null };
        (int Width, int Height)[] sizes = [(160, 96), (96, 64), (160, 96)];
        var references = new OffscreenFrame[sizes.Length];
        // A D3D12 device is a singleton per adapter. Close the reference renderer before the second one opens.
        using (var legacyGpu = SceneOutputDevice(null))
        {
            for (var index = 0; index < sizes.Length; index++)
                references[index] = GpuDevice.RenderOffscreen(legacyGpu, sizes[index].Width, sizes[index].Height, Frame(index));
            CloseFilteringDevice(legacyGpu);
        }
        using var gpu = SceneOutputDevice(new(exposure, SmoothEdges: false), diagnostics);
        for (var index = 0; index < sizes.Length; index++)
        {
            var (width, height) = sizes[index];
            var frame = Frame(index);
            var legacy = references[index];
            var actual = GpuDevice.RenderOffscreen(gpu, width, height, frame);
            AssertEncoded(frame.ClearColor, 2, 2);
            // Vertex color one, sunlight 0.6 + 0.2 on the facing half and 0.2 on the other.
            AssertEncoded(new(0.8f), width * 3 / 10, height / 2);
            AssertEncoded(new(0.2f), width * 7 / 10, height / 2);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.AreEqual(legacy.DepthAt(x, y), actual.DepthAt(x, y));
                Assert.AreEqual(legacy.ColorAt(x, y)[3], actual.ColorAt(x, y)[3]);
            }

            void AssertEncoded(Vector4 linear, int x, int y)
            {
                var expected = 255 * GpuDevice.EncodeSceneColor(new(linear.X, linear.Y, linear.Z), exposure);
                for (var channel = 0; channel < 3; channel++)
                    Assert.AreEqual(expected[channel], actual.ColorAt(x, y)[channel], 1.01f, $"{x},{y} channel {channel}");
            }
        }
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.IsTrue(submitted.TryGetPass(GpuPassPlan.SceneOutput, out var pass));
        Assert.AreEqual(3, pass.Barriers);
        Assert.AreEqual(1, submitted.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Retained);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings, "Frames without a sky must not fill the debug queue.");

        RenderFrame Frame(int index) => new((ulong)index + 1, new(0.2158605f, 0.1f, 0, 1), scene);
    }

    [TestMethod]
    [DataRow(false, 1f)]
    [DataRow(true, 1f)]
    [DataRow(true, -0.04f)]
    public void WarpSceneOutputSkyMatchesTheLegacySkyBeforeItsToneMapping(bool twilight, float elevation)
    {
        const int width = 160, height = 96;
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0),
            SunDirection = Vector3.Normalize(new(elevation == 1 ? 0 : 1, elevation, 0)),
        };
        // The visible clear color proves that the sky covers the whole frame.
        var frame = new RenderFrame(1, new(1, 0, 1, 1)) { Sky = sky };
        OffscreenFrame legacy;
        bool sunlit;
        using (var legacyGpu = SceneOutputDevice(null, twilight: twilight))
        {
            legacy = GpuDevice.RenderOffscreen(legacyGpu, width, height, frame);
            sunlit = legacyGpu.SkySunlitSelectedForTests;
            CloseFilteringDevice(legacyGpu);
        }
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), twilight: twilight);
        var actual = GpuDevice.RenderOffscreen(gpu, width, height, frame);
        Assert.AreEqual(sunlit, gpu.SkySunlitSelectedForTests);
        var compared = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var source = legacy.ColorAt(x, y);
            // Below 0.8 linear every channel is independent of the shoulder.
            if (Math.Max(source[0], Math.Max(source[1], source[2])) > 110)
                continue;
            compared++;
            for (var channel = 0; channel < 3; channel++)
            {
                var low = 255 * GpuDevice.EncodeSceneColor(GpuDevice.SceneLinear(new((source[channel] - 0.6f) / 255)), 1).X;
                var high = 255 * GpuDevice.EncodeSceneColor(GpuDevice.SceneLinear(new((source[channel] + 0.6f) / 255)), 1).X;
                Assert.IsGreaterThanOrEqualTo(low - 1, actual.ColorAt(x, y)[channel], $"{x},{y} channel {channel}");
                Assert.IsLessThanOrEqualTo(high + 1, actual.ColorAt(x, y)[channel], $"{x},{y} channel {channel}");
            }
        }
        Assert.IsGreaterThan(width * height / 4, compared);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings, "The sky route must use the optimized clear value.");
    }

    [TestMethod]
    public void WarpSceneOutputSmoothsOnlyContrastEdges()
    {
        const int width = 160, height = 96;
        var scene = SceneOutputScene(tilted: true) with { Fog = null };
        var images = new OffscreenFrame[2];
        foreach (var smooth in new[] { false, true })
        {
            using var gpu = SceneOutputDevice(new(1, smooth), tilted: true);
            images[smooth ? 1 : 0] = GpuDevice.RenderOffscreen(gpu, width, height, new(1, Vector4.UnitW, scene));
            CloseFilteringDevice(gpu);
        }
        int changed = 0, intermediate = 0;
        for (var y = 1; y < height - 1; y++)
        for (var x = 1; x < width - 1; x++)
        {
            var sharp = images[0].ColorAt(x, y);
            var smooth = images[1].ColorAt(x, y);
            var flat = true;
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
                flat &= sharp.SequenceEqual(images[0].ColorAt(x + dx, y + dy));
            if (flat)
                Assert.IsTrue(sharp.SequenceEqual(smooth), $"Flat pixel {x},{y} changed.");
            if (sharp.SequenceEqual(smooth))
                continue;
            changed++;
            if (smooth[0] is > 40 and < 200)
                intermediate++;
        }
        Assert.IsGreaterThan(40, changed);
        Assert.IsGreaterThan(20, intermediate);
    }

    [TestMethod]
    public void WarpSceneOutputKeepsTheDefaultRouteAndItsSessionPipelines()
    {
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        var frame = new RenderFrame(1, Vector4.Zero) { Sky = SkyFixture() with { EyeMeters = new(0, 4097, 0) } };
        var before = Render(null);
        var linear = Render(new(1, SmoothEdges: false));
        var after = Render(null);
        CollectionAssert.AreEqual(before, after);
        CollectionAssert.AreNotEqual(before, linear);

        byte[] Render(D3D12SceneColorOutput? output)
        {
            // Request the fast sky routes. The scene output must decline them.
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, session: session,
                twilightPreview: true, skyLookupPrototype: false, skySolarTable: output is not null, skyAtlasPrefilter: output is not null,
                fuseTerrainSky: output is not null, sceneColorOutput: output);
            Assert.IsFalse(gpu.SkySolarTableEnabledForTests);
            var pixels = SkyLookupPixels(GpuDevice.RenderOffscreen(gpu, 96, 64, frame), 96, 64);
            Assert.IsNull(gpu.CaptureDred());
            return pixels;
        }
    }

    [TestMethod]
    public void WarpSceneOutputLandscapeEvidence()
    {
        const int width = 640, height = 360;
        var images = new OffscreenFrame[2];
        var (region, scene, sky) = SceneOutputLandscape();
        foreach (var enabled in new[] { false, true })
        {
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: region,
                twilightPreview: true, sceneColorOutput: enabled ? new() : null);
            images[enabled ? 1 : 0] = GpuDevice.RenderOffscreen(gpu, width, height, new(1, Vector4.UnitW, scene) { Sky = sky });
            CloseFilteringDevice(gpu);
        }
        SaveVolumeSeamEvidence(images[0], images[1], "scene-output-landscape");
        long before = 0, after = 0;
        var terrain = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(images[0].DepthAt(x, y), images[1].DepthAt(x, y));
            if (images[0].DepthAt(x, y) == 1)
                continue;
            terrain++;
            before += images[0].ColorAt(x, y)[1];
            after += images[1].ColorAt(x, y)[1];
        }
        Assert.IsGreaterThan(width * height / 4, terrain);
        Assert.IsLessThan(width * height, terrain);
        Assert.IsGreaterThan(before, after);
    }

    private static GpuDevice SceneOutputDevice(D3D12SceneColorOutput? output, ResourceDiagnostics? diagnostics = null,
        bool twilight = false, bool tilted = false, D3D12DeviceSession? session = null, GpuRetirementTestHooks? hooks = null)
    {
        var facing = PackedTerrainNormal.Encode(Vector3.UnitZ);
        var averted = PackedTerrainNormal.Encode(-Vector3.UnitZ);
        var slope = tilted ? 0.7f : 0;
        Vector3[] positions = [new(-1.6f, -1, -4), new(-slope, -1, -4), new(-1.6f, 1, -4), new(slope, 1, -4),
            new(-slope, -1, -4), new(1.6f, -1, -4), new(slope, 1, -4), new(1.6f, 1, -4)];
        var mesh = RenderMesh.CreateWithTerrainNormals(positions, [0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7],
            Enumerable.Repeat(uint.MaxValue, 8).ToArray(),
            [facing, facing, facing, facing, averted, averted, averted, averted]);
        var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(mesh, Vector3.Zero)]), session: session, resourceDiagnostics: diagnostics, twilightPreview: twilight,
            skyLookupPrototype: false, skySolarTable: false, sceneColorOutput: output, retirementHooks: hooks);
        AssertPlanetAdapter(gpu.Adapter, true);
        return gpu;
    }

    private static RenderScene SceneOutputScene(bool tilted = false) =>
        new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, 0.1f, 100)
        { Sunlight = new(Vector3.UnitZ, new(tilted ? 0.7f : 0.6f), new(tilted ? 0.02f : 0.2f)) };

    private static (RenderMeshRegion Region, RenderScene Scene, RenderSky Sky) SceneOutputLandscape()
    {
        const int edge = 96;
        var positions = new Vector3[(edge + 1) * (edge + 1)];
        var normals = new uint[positions.Length];
        var colors = new uint[positions.Length];
        for (var z = 0; z <= edge; z++)
        for (var x = 0; x <= edge; x++)
        {
            var index = z * (edge + 1) + x;
            var point = new Vector2((x - edge / 2) * 1.5f, -2 - z * 1.5f);
            var height = Height(point);
            positions[index] = new(point.X, height, point.Y);
            var normal = Vector3.Normalize(new(Height(point - Vector2.UnitX) - Height(point + Vector2.UnitX), 2,
                Height(point - Vector2.UnitY) - Height(point + Vector2.UnitY)));
            normals[index] = PackedTerrainNormal.Encode(normal);
            // Linear albedo of grass, with bare rock on steep ground.
            var color = Vector3.Lerp(new(0.22f, 0.19f, 0.16f), new(0.10f, 0.19f, 0.05f), Math.Clamp((normal.Y - 0.8f) * 8, 0, 1));
            colors[index] = 0xff000000u | (uint)(color.Z * 255) << 16 | (uint)(color.Y * 255) << 8 | (uint)(color.X * 255);
        }
        var indices = new List<uint>(edge * edge * 6);
        for (var z = 0; z < edge; z++)
        for (var x = 0; x < edge; x++)
        {
            var corner = (uint)(z * (edge + 1) + x);
            indices.AddRange([corner, corner + 1, corner + edge + 1, corner + edge + 1, corner + 1, corner + edge + 2]);
        }
        var mesh = RenderMesh.CreateWithTerrainNormals(positions, indices.ToArray(), colors, normals);
        var sun = Vector3.Normalize(new(0.55f, 0.6f, 0.35f));
        var sky = SkyFixture() with { EyeMeters = new(0, 4100, 0), SunDirection = sun };
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, sky.VerticalFieldOfView, 0.1f, 400)
        {
            Sunlight = new(sun, new(1), new(0.25f, 0.28f, 0.34f)),
            Fog = new(new(0.18f, 0.28f, 0.42f), 40, 170, 0.75f),
        };
        return (new([new(mesh, Vector3.Zero)]), scene, sky);

        static float Height(Vector2 point) => -4 + 2.5f * MathF.Sin(point.X * 0.09f) * MathF.Cos(point.Y * 0.07f) +
            5 * MathF.Exp(-Vector2.DistanceSquared(point, new(22, -85)) / 500) + 0.35f * MathF.Sin(point.X * 0.6f + point.Y * 0.4f);
    }
}

using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static RenderRain SceneRain(float strength, Func<int, int, float> top) =>
        new(strength, Vector3.UnitX, Vector3.UnitY, new(.5f, .5f, 1.6f), 12, new(.4f), RainGround(top));

    private static RenderRainGround RainGround(Func<int, int, float> top) => new(-12, -12,
        [.. Enumerable.Range(0, RenderRainGround.Columns)
            .Select(index => top(index % RenderRainGround.Width - 12, index / RenderRainGround.Width - 12))]);

    private static float OpenColumn(int x, int y) => float.NegativeInfinity;

    [TestMethod]
    public void SceneOutputPlanAddsOneRainPassOnlyOnRequest()
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var dry));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Rain = true }, out var wet));
        Assert.IsFalse(dry!.Passes.Any(pass => pass.Id == GpuPassPlan.Rain));
        Assert.HasCount(dry.Passes.Length + 1, wet!.Passes);
        var output = wet.Passes.Single(pass => pass.Id == GpuPassPlan.SceneOutput);
        var rain = wet.Passes[wet.Passes.IndexOf(output) - 1];
        Assert.AreEqual(GpuPassPlan.Rain, rain.Id);
        Assert.AreEqual(RenderResourceState.DepthRead, rain.Inputs.Single().State);
        Assert.AreEqual(output.Inputs.Single().Resource, rain.Outputs.Single().Resource);
        Assert.AreEqual(RenderLoadAction.Load, rain.Outputs.Single().Load);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Rain = true, SceneColor = false }, out _));
    }

    [TestMethod]
    public void WarpSceneOutputRainMatchesTheReferenceAndStaysBehindTerrain()
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Fog = null };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var plain = Render(null);
        AssertRainPass(false);
        AssertSameImage(plain, Render(SceneRain(0, OpenColumn)));
        AssertRainPass(false);
        AssertSameImage(plain, Render(SceneRain(1, (_, _) => float.NaN)));
        AssertRainPass(true);

        var rain = SceneRain(1, OpenColumn);
        var wet = Render(rain);
        AssertSameImage(wet, Render(rain));
        var constants = RainStreaks.Prepare(rain, scene.View, Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)width / height, scene.NearPlane, scene.FarPlane), scene.VerticalFieldOfView, height);
        int expected = 0, found = 0;
        for (var volume = 0; volume < RainStreaks.Volumes; volume++)
        for (var index = 0; index < RainStreaks.MaximumPerVolume; index++)
        {
            if (!RainStreaks.TryPlace(constants, rain.Ground, volume, index, RainStreaks.Count(1), out var streak) || streak.Opacity < .15f)
                continue;
            var middle = streak.Bottom with { Z = (streak.Bottom.Z + streak.TopZ) / 2 };
            var clip = Vector4.Transform(new Vector4(middle, 1), constants.ToClip);
            int x = (int)((clip.X / clip.W * .5f + .5f) * width), y = (int)((.5f - clip.Y / clip.W * .5f) * height);
            if (clip.W < 1 || x is < 1 or >= width - 1 || y is < 1 or >= height - 1 || plain.DepthAt(x, y) < 1)
                continue;
            expected++;
            if (Changed(plain, wet, x, y) || Changed(plain, wet, x - 1, y) || Changed(plain, wet, x + 1, y)) found++;
        }
        Assert.IsGreaterThan(200, expected);
        Assert.IsGreaterThanOrEqualTo(expected * .99, found, $"{found} of {expected} reference streaks are visible.");

        // The wall stands four metres to the north. It rains only behind it.
        var behind = Render(SceneRain(1, (_, y) => y >= 5 ? float.NegativeInfinity : float.NaN));
        var changed = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), wet.DepthAt(x, y));
            Assert.AreEqual(plain.ColorAt(x, y)[3], wet.ColorAt(x, y)[3]);
            if (!Changed(plain, behind, x, y)) continue;
            changed++;
            Assert.AreEqual(1f, plain.DepthAt(x, y), $"Rain behind the wall covers it at {x},{y}.");
        }
        Assert.IsGreaterThan(200, changed);
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(2, submitted.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderRain? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Rain = value }));

        void AssertRainPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.Rain, out var pass));
            Assert.AreEqual(0, pass.Barriers);
        }
    }

    [TestMethod]
    public void WarpSceneOutputSnowMatchesTheReferenceAndStaysBehindTerrain()
    {
        const int width = 320, height = 192;
        var scene = SceneOutputScene() with { Fog = null };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false));
        ulong sequence = 0;
        var plain = Render(null);
        var rain = SceneRain(1, OpenColumn);
        var wet = Render(rain);
        AssertSameImage(plain, Render(SceneRain(1, (_, _) => float.NaN) with { Snow = 1 }));

        var snow = rain with { Snow = 1, Light = new(2) };
        var white = Render(snow);
        AssertSameImage(white, Render(snow));
        // Snow leaves nothing behind that changes rain.
        AssertSameImage(wet, Render(rain));
        var constants = RainStreaks.Prepare(snow, scene.View, Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)width / height, scene.NearPlane, scene.FarPlane), scene.VerticalFieldOfView, height);
        var flakes = SnowFlakes.Prepare(snow);
        int expected = 0, found = 0;
        for (var volume = 0; volume < RainStreaks.Volumes; volume++)
        for (var index = 0; index < SnowFlakes.Count(snow); index++)
        {
            if (!SnowFlakes.TryPlace(constants, flakes, snow.Ground, volume, index, SnowFlakes.Count(snow), out var flake))
                continue;
            var clip = Vector4.Transform(new Vector4(flake.Center, 1), constants.ToClip);
            int x = (int)((clip.X / clip.W * .5f + .5f) * width), y = (int)((.5f - clip.Y / clip.W * .5f) * height);
            var share = MathF.Min(1, flake.DiameterMeters / (1.5f * constants.PixelTangent * clip.W));
            if (clip.W < 1 || flake.Opacity * share * share < .06f || x is < 1 or >= width - 1 || y is < 1 or >= height - 1 ||
                plain.DepthAt(x, y) < 1)
                continue;
            expected++;
            if (Changed(plain, white, x, y)) found++;
        }
        Assert.IsGreaterThan(100, expected);
        Assert.IsGreaterThanOrEqualTo(expected * .99, found, $"{found} of {expected} reference flakes are visible.");

        // The wall stands four metres to the north. It snows only behind it.
        var behind = Render(SceneRain(1, (_, y) => y >= 5 ? float.NegativeInfinity : float.NaN) with { Snow = 1, Light = new(2) });
        var changed = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), white.DepthAt(x, y));
            Assert.AreEqual(plain.ColorAt(x, y)[3], white.ColorAt(x, y)[3]);
            if (!Changed(plain, behind, x, y)) continue;
            changed++;
            Assert.AreEqual(1f, plain.DepthAt(x, y), $"Snow behind the wall covers it at {x},{y}.");
        }
        Assert.IsGreaterThan(200, changed);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderRain? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Rain = value }));
    }

    [TestMethod]
    public void WarpSceneOutputWithoutLinearColorIgnoresRain()
    {
        var scene = SceneOutputScene();
        using var gpu = SceneOutputDevice(null);
        var plain = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene));
        var rain = GpuDevice.RenderOffscreen(gpu, 96, 64, new(2, Vector4.UnitW, scene with { Rain = SceneRain(1, OpenColumn) }));
        AssertSameImage(plain, rain);
        CloseFilteringDevice(gpu);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputRainFallsBelowTheClouds()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: .1f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: .1f)) };
        var dry = await run.Draw(camera);
        foreach (var (strength, snow, name) in new[] { (.5f, 0f, "rain-ordinary"), (1f, 0f, "rain-heavy"), (1f, .5f, "sleet-heavy"), (1f, 1f, "snow-heavy") })
        {
            var wet = await run.Draw(camera with { Rain = NaturalRain(camera, strength) with { Snow = snow } });
            SaveVolumeSeamEvidence(dry.Pixels, wet.Pixels, name);
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, dry.Snapshot.OpticalStatus);
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, wet.Snapshot.OpticalStatus);
            var changed = 0;
            for (var y = 0; y < dry.Pixels.Height; y++)
            for (var x = 0; x < dry.Pixels.Width; x++)
            {
                Assert.AreEqual(dry.Pixels.DepthAt(x, y), wet.Pixels.DepthAt(x, y));
                if (Changed(dry.Pixels, wet.Pixels, x, y)) changed++;
            }
            Assert.IsGreaterThan(dry.Pixels.Width * dry.Pixels.Height / 100, changed);
        }
    }

    /// <summary>Rain over open ground, in an upright frame below the camera.</summary>
    private static RenderRain NaturalRain(in VolumeCamera camera, float strength)
    {
        var up = Vector3.Normalize(new((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z));
        var east = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, up));
        return new(strength, east, up, new(.5f, .5f, 1.6f), 12, new(.25f, .3f, .35f), RainGround(OpenColumn));
    }

    private static bool Changed(OffscreenFrame before, OffscreenFrame after, int x, int y) =>
        !before.ColorAt(x, y).SequenceEqual(after.ColorAt(x, y));

    private static void AssertSameImage(OffscreenFrame expected, OffscreenFrame actual)
    {
        Assert.AreEqual((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (var y = 0; y < expected.Height; y++)
        for (var x = 0; x < expected.Width; x++)
            Assert.IsFalse(Changed(expected, actual, x, y), $"Pixel {x},{y} changed.");
    }
}

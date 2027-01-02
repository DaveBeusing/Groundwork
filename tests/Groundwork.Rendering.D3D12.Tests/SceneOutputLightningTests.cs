using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering.Optics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputLightningTests
{
    private static readonly RenderFlash s_flash = new(new(40, 300, 600), new(-20, 320, -10), 0, 640);

    [TestMethod]
    public void SceneOutputLightningStrokesDependOnTimeAlone()
    {
        var counts = new int[4];
        for (uint seed = 0; seed < 200; seed++)
        {
            var (strokes, previous) = (0, 0f);
            for (var step = 0; step <= 1000; step++)
            {
                var (all, first) = LightningBolt.Strokes(seed, step / 1000f);
                Assert.IsTrue(first >= 0 && all >= first && all <= 1);
                // Only the start of a stroke is sudden.
                if (all > previous + 0.05f) strokes++;
                else if (step > 0) Assert.IsLessThan(0.05f, previous - all, "It fades without a step.");
                previous = all;
            }
            counts[strokes]++;
            Assert.AreEqual((0f, 0f), LightningBolt.Strokes(seed, RenderFlash.DurationSeconds));
            Assert.AreEqual(LightningBolt.Strokes(seed, 0.123f), LightningBolt.Strokes(seed, 0.123f));
            // An image in every 50 ms, whenever it starts, never misses a flash.
            for (var start = 0f; start < 0.05f; start += 0.01f)
                Assert.IsGreaterThan(0.2f, LightningBolt.Strokes(seed, start).All);
        }
        Console.WriteLine($"LIGHTNING strokes: {string.Join(", ", counts)}");
        Assert.AreEqual(0, counts[0]);
        Assert.IsTrue(counts[1..].All(count => count > 30));
    }

    [TestMethod]
    public void SceneOutputLightningCanBeLoweredForSensitivePlayers()
    {
        var natural = new RenderLightning([s_flash]);
        Assert.AreEqual(1, natural.Level(s_flash));
        Assert.AreEqual(0.25f, new RenderLightning([s_flash], 0.25f).Level(s_flash));
        Assert.IsFalse(new RenderLightning([s_flash], 0).Visible);
        var calm = new RenderLightning([s_flash with { AgeSeconds = 0.3f }], 1, calm: true);
        Assert.IsTrue(calm.Visible);
        var (rises, previous, highest, fastest) = (0, 0f, 0f, 0f);
        var rising = false;
        for (var step = 0; step <= 1000; step++)
        {
            var level = calm.Level(s_flash with { AgeSeconds = step / 1000f });
            fastest = MathF.Max(fastest, MathF.Abs(level - previous));
            if (level > previous && !rising) rises++;
            if (level != previous) rising = level > previous;
            (previous, highest) = (level, MathF.Max(highest, level));
        }
        Assert.AreEqual(1, rises, "One swell instead of several strokes.");
        Assert.AreEqual(0.5f, highest, 0.02f);
        Assert.IsLessThan(0.004f, fastest);
    }

    [TestMethod]
    public void SceneOutputLightningBoltIsTheSameForTheSameSeed()
    {
        Assert.AreEqual(32, Unsafe.SizeOf<LightningPoint>());
        Assert.AreEqual(32, Unsafe.SizeOf<LightningGlow>());
        var points = new LightningPoint[LightningBolt.Points];
        var other = new LightningPoint[LightningBolt.Points];
        for (uint seed = 0; seed < 100; seed++)
        {
            var flash = s_flash with { Seed = seed };
            Assert.AreEqual(LightningBolt.Points, LightningBolt.Build(flash, 1, 1, points));
            LightningBolt.Build(flash, 1, 1, other);
            Assert.IsTrue(points.SequenceEqual(other));
            Assert.AreEqual((flash.Start, flash.End), (points[0].Place, points[128].Place));
            var length = (flash.End - flash.Start).Length();
            var (lines, way) = (0, 0f);
            for (var index = 0; index < points.Length; index++)
            {
                var point = points[index];
                Assert.AreEqual(1, point.Along.Length(), 1e-3f);
                Assert.IsTrue(point.Width > 0 && point.Light != 0 && MathF.Abs(point.Light) <= 1);
                Assert.IsLessThan(length, (point.Place - (flash.Start + flash.End) / 2).Length());
                if (point.Light < 0) lines++;
                else
                {
                    var step = (points[index + 1].Place - point.Place).Length();
                    Assert.IsTrue(step > 0 && step < length / 20, "No gap inside a line.");
                    if (lines == 0) way += step;
                }
            }
            Assert.AreEqual(1 + 6 + 4, lines);
            Assert.IsTrue(way > 1.02f * length && way < 2 * length, $"A way of {way / length:F2} lengths.");
            LightningBolt.Build(flash with { Seed = seed + 1 }, 1, 1, other);
            Assert.AreNotEqual(points[64], other[64]);
        }

        // The cloud hides the first half, and a later stroke leaves the branches dark.
        LightningBolt.Build(s_flash with { HiddenPart = 0.5f }, 1, 0, points);
        Assert.IsLessThan(1e-6f, points[40].Light);
        Assert.AreEqual(1, points[80].Light);
        Assert.IsTrue(points[129..].All(point => MathF.Abs(point.Light) < 1e-6f));
    }

    [TestMethod]
    public void SceneOutputLightningLightsSurfacesThatFaceIt()
    {
        Span<LightningGlow> glows = stackalloc LightningGlow[RenderLightning.Maximum];
        Assert.AreEqual(1, LightningBolt.Glows(new([s_flash, s_flash with { AgeSeconds = 2 }, s_flash with { Light = Vector3.Zero }]), glows));
        var glow = glows[0];
        var toward = Vector3.Normalize(glow.Middle);
        var near = LightningBolt.Illuminate(glow, Vector3.Zero, toward, Vector3.UnitZ);
        Assert.IsGreaterThan(2 * LightningBolt.Illuminate(glow, Vector3.Zero, -toward, Vector3.UnitZ).X, near.X);
        var far = LightningBolt.Illuminate(glow, glow.Middle - 10 * toward * glow.Middle.Length(), toward, Vector3.UnitZ);
        Assert.IsGreaterThan(10 * far.X, near.X);
        var day = new RenderSunlight(Vector3.UnitZ, new(1), new(0.3f));
        var night = new RenderSunlight(Vector3.UnitZ, Vector3.Zero, new(0.01f));
        Assert.IsGreaterThan(20 * LightningBolt.Gain(near, day, Vector3.UnitZ).X, LightningBolt.Gain(near, night, Vector3.UnitZ).X);
        Assert.AreEqual(new Vector3(LightningBolt.MaximumGain), LightningBolt.Gain(near, night with { Ambient = Vector3.Zero }, Vector3.UnitZ));
        Assert.AreEqual(Vector3.Zero, LightningBolt.RainLight(null));
        Assert.AreEqual(Vector3.Zero, LightningBolt.RainLight(new([s_flash with { AgeSeconds = 1 }])));
        Assert.IsGreaterThan(0.1f, LightningBolt.RainLight(new([s_flash])).X);
    }

    [TestMethod]
    public void SceneOutputLightningLightsTheCloudsAroundIt()
    {
        Assert.AreEqual(48, Unsafe.SizeOf<CloudFlash>());
        const float radius = 4096;
        // The scene and the sky have axes of their own. Both look at the flash, a little above the middle of the image.
        var sky = new RenderSky(new(0, 0, radius + 10), Vector3.UnitX, Vector3.UnitZ, 1, radius, radius + 100, 40, 14, new(.001f), new(.001f),
            new(.001f), new(.001f), -Vector3.UnitZ, 1, .009f, 1) { Optical = new(0.5f) { VolumeSky = true } };
        var view = Matrix4x4.CreateLookTo(new(7, 8, 9), -Vector3.UnitZ, Vector3.UnitY);
        var flash = new RenderFlash(new(-50, 40, -300), new(50, 40, -300), 0, 1);
        var flashes = new CloudFlash[RenderLightning.Maximum];
        Assert.AreEqual(1, LightningBolt.InClouds(new([flash, flash with { AgeSeconds = 2 }, flash with { Light = Vector3.Zero }], 0.25f), view, sky, flashes));

        // Right of the camera lies at negative y here.
        AssertLight(1, new(300, 50, 50));
        AssertLight(1, new(300, -50, 50));
        AssertLight(1, new(300, 20, 50));
        AssertLight(0.25f, new(300, 0, 100));
        AssertLight(0.25f, new(300, 100, 50));
        AssertLight(0.04f, new(400, 0, 50));
        Assert.AreEqual(0, LightningBolt.InClouds(new([flash], 0), view, sky, flashes));

        void AssertLight(float share, Vector3 fromEye)
        {
            var light = LightningBolt.InCloud(flashes[0], new Vector3(fromEye.X, fromEye.Y, fromEye.Z + radius) / radius);
            // A quarter of the natural brightness, and the image takes half of the radiance.
            Assert.IsLessThan(0.01f, (light - flash.Light * (share * 0.25f / 0.5f)).Length(), $"{fromEye}: {light}");
        }
    }

    [TestMethod]
    public void SceneOutputLightningIsCheckedAndAddsPassesOnlyOnRequest()
    {
        foreach (var wrong in new[]
        {
            s_flash with { Start = new(float.NaN) }, s_flash with { End = s_flash.Start }, s_flash with { AgeSeconds = -1 }, s_flash with { HiddenPart = 2 },
            s_flash with { Light = new(-1) }, s_flash with { Radiance = new(float.PositiveInfinity) }, s_flash with { WidthMeters = 0 }, default,
        })
            Assert.ThrowsExactly<ArgumentException>(() => new RenderLightning([wrong]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderLightning([s_flash], float.NaN));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderLightning([s_flash]) { Up = new(0, 2, 0) });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderLightning(new RenderFlash[RenderLightning.Maximum + 1]));
        Assert.IsFalse(new RenderLightning([s_flash with { AgeSeconds = 1 }, s_flash with { Light = Vector3.Zero, Bolt = false }]).Visible);

        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true, Rain: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var without));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Lightning = true }, out var with));
        Assert.HasCount(without!.Passes.Length + 2, with!.Passes);
        var rain = with.Passes.Single(pass => pass.Id == GpuPassPlan.Rain);
        var lightning = with.Passes[with.Passes.IndexOf(rain) - 1];
        Assert.AreEqual(GpuPassPlan.Lightning, lightning.Id);
        Assert.AreEqual(RenderResourceState.ShaderRead, lightning.Inputs.Single().State);
        Assert.AreEqual(RenderLoadAction.Load, lightning.Outputs.Single().Load);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Lightning = true, Rain = false, SceneColor = false }, out _));

        // Clouds and fog come after the light on the ground and before the bolt. The kept image of the world needs the light too.
        var clouds = shape with { Lightning = true, Water = true, Optical = true, ForegroundReplay = true, ForegroundWorld = true };
        Assert.IsTrue(GpuPassPlan.TryCreate(clouds, out var plan));
        RenderPassId[] order = [GpuPassPlan.ForegroundLegacyWaterDepth, GpuPassPlan.ForegroundLegacySky,
            GpuPassPlan.WaterDepth, GpuPassPlan.LightningGround, GpuPassPlan.OpticalComposite, GpuPassPlan.Lightning, GpuPassPlan.Rain];
        Assert.IsTrue(order.SequenceEqual(plan!.Passes.Select(pass => pass.Id).Where(order.Contains)));
        Assert.IsTrue(GpuPassPlan.TryCreate(clouds with { CompositeOwnsOpaque = true }, out var owned));
        // One pass lights both images of the world, or the only one.
        Assert.HasCount(2, plan.Passes.Single(pass => pass.Id == GpuPassPlan.LightningGround).Outputs);
        Assert.HasCount(1, owned!.Passes.Single(pass => pass.Id == GpuPassPlan.LightningGround).Outputs);
        // The composite of cloud layers lights its own ground. Only the kept image is left, if there is one.
        Assert.IsTrue(GpuPassPlan.TryCreate(clouds with { CompositeLightsGround = true }, out var layered));
        Assert.AreEqual(plan.Passes.Single(pass => pass.Id == GpuPassPlan.LightningGround).Outputs[1],
            layered!.Passes.Single(pass => pass.Id == GpuPassPlan.LightningGround).Outputs.Single());
        Assert.IsTrue(GpuPassPlan.TryCreate(clouds with { CompositeLightsGround = true, CompositeOwnsOpaque = true }, out var alone));
        Assert.IsFalse(alone!.Passes.Any(pass => pass.Id == GpuPassPlan.LightningGround));
    }

    [TestMethod]
    public void SceneOutputPassesAreObservedOneByOneUpToTheLastId()
    {
        Assert.IsLessThanOrEqualTo(64, GpuPassPlan.LastPassId, "One bit for each pass.");
        foreach (var drawn in new[] { 1, GpuPassPlan.LastPassId })
        {
            var diagnostics = new ResourceDiagnostics();
            diagnostics.BeginDraw(1, 1);
            diagnostics.BeginPass(new((uint)drawn));
            diagnostics.Signal(1, draw: true);
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            for (var id = 1; id <= GpuPassPlan.LastPassId; id++)
                Assert.AreEqual(id == drawn, snapshot.TryGetPass(new((uint)id), out _), $"Pass {id}");
        }
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpSceneOutputLightningMatchesTheReference()
    {
        const int width = 192, height = 128;
        var diagnostics = new ResourceDiagnostics();
        // Dark enough that the lit wall stays below the curve of the output.
        var scene = SceneOutputScene() with { Sunlight = new(Vector3.UnitZ, new(0.06f), new(0.04f)) };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var plain = Render(null);
        AssertPass(false);
        // Behind the camera, so it lights the wall ahead and its bolt is out of sight.
        RenderFlash flash = new(new(3, 8, 4), new(1, -3, 5), 0, 7) { Light = new(0.3f, 0.35f, 0.4f) };
        AssertSameImage(plain, Render(new([flash with { AgeSeconds = 1 }])));
        AssertSameImage(plain, Render(new([flash], brightness: 0)));
        AssertPass(false);

        var lit = Render(new([flash]));
        AssertPass(true);
        AssertSameImage(lit, Render(new([flash])));
        Span<LightningGlow> glows = stackalloc LightningGlow[RenderLightning.Maximum];
        Assert.AreEqual(1, LightningBolt.Glows(new([flash]), glows));
        var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
        var (wall, worst) = (0, 0f);
        for (var y = 2; y < height - 2; y++)
        for (var x = 2; x < width - 2; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), lit.DepthAt(x, y));
            Assert.AreEqual(plain.ColorAt(x, y)[3], lit.ColorAt(x, y)[3]);
            if (plain.DepthAt(x, y) == 1)
            {
                Assert.IsFalse(Changed(plain, lit, x, y), "The sky has no surface.");
                continue;
            }
            // An edge has no clear slope.
            if (plain.DepthAt(x - 1, y) == 1 || plain.DepthAt(x + 1, y) == 1 || plain.DepthAt(x, y - 1) == 1 || plain.DepthAt(x, y + 1) == 1)
                continue;
            Vector3 place = Place(x, y), normal = Vector3.Normalize(Vector3.Cross(Place(x, y + 1) - place, Place(x + 1, y) - place));
            if (Vector3.Dot(normal, place) > 0) normal = -normal;
            var gain = LightningBolt.Gain(LightningBolt.Illuminate(glows[0], place, normal, Vector3.UnitY), scene.Sunlight!.Value, normal);
            var before = plain.ColorAt(x, y);
            var expected = 255 * GpuDevice.EncodeSceneColor(new Vector3(Linear(before[0]), Linear(before[1]), Linear(before[2])) * (Vector3.One + gain), 1);
            var actual = lit.ColorAt(x, y);
            wall++;
            worst = MathF.Max(worst, MathF.Max(MathF.Abs(expected.X - actual[0]), MathF.Max(MathF.Abs(expected.Y - actual[1]), MathF.Abs(expected.Z - actual[2]))));
            Assert.IsGreaterThan(before[1] + 10, actual[1]);
        }
        Console.WriteLine($"LIGHTNING wall: {wall} pixels, worst {worst:F1} of 255");
        Assert.IsGreaterThan(1000, wall);
        Assert.IsLessThan(4f, worst);

        // A bolt in front of the wall is where its lines are, never thinner than a pixel, and nowhere else.
        var bolt = new RenderFlash(new(-0.8f, 1, -2.5f), new(0.6f, -0.9f, -2.5f), 0, 3) { Light = Vector3.Zero, WidthMeters = 0.001f, Radiance = new(400) };
        var drawn = Render(new([bolt]));
        var points = new LightningPoint[LightningBolt.Points];
        LightningBolt.Build(bolt, 1, 1, points);
        var (reached, missed) = (new bool[width, height], 0);
        for (var index = 0; index < points.Length; index++)
        {
            if (points[index].Light < 0) continue;
            for (var step = 0; step <= 16; step++)
            {
                var place = Vector3.Lerp(points[index].Place, points[index + 1].Place, step / 16f);
                var (x, y) = ((int)((place.X / -place.Z / tangent * height / width + 1) / 2 * width), (int)((1 - place.Y / -place.Z / tangent) / 2 * height));
                for (var j = Math.Max(y - 6, 0); j <= Math.Min(y + 6, height - 1); j++)
                for (var i = Math.Max(x - 6, 0); i <= Math.Min(x + 6, width - 1); i++)
                    reached[i, j] = true;
                // The next line starts where this one ends. The last end has no next line, and the middle of its pixel may lie beyond it.
                if (index < 128 && step < 16 && step % 4 == 0 && x is > 0 and < width - 1 && y is > 0 and < height - 1)
                    missed += Changed(plain, drawn, x, y) ? 0 : 1;
            }
        }
        Assert.AreEqual(0, missed, "The channel has no gap.");
        var covered = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (Changed(plain, drawn, x, y))
            {
                covered++;
                Assert.IsTrue(reached[x, y], $"{x},{y} lies beside the bolt.");
            }
        Console.WriteLine($"LIGHTNING bolt: {covered} pixels");
        Assert.IsGreaterThan(100, covered);
        // The wall hides one behind it.
        var hidden = Render(new([bolt with { Start = new(-0.8f, 1, -50), End = new(0.6f, -0.9f, -50) }]));
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (plain.DepthAt(x, y) < 1) Assert.IsFalse(Changed(plain, hidden, x, y));

        AssertSameImage(plain, Render(null));
        AssertPass(false);
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(2, submitted.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderLightning? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Lightning = value }));

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.Lightning, out _));
        }

        Vector3 Place(int x, int y) => new Vector3(((x + 0.5f) / width * 2 - 1) * tangent * width / height, (1 - (y + 0.5f) / height * 2) * tangent, -1) *
            (scene.NearPlane * scene.FarPlane / (scene.FarPlane - plain.DepthAt(x, y) * (scene.FarPlane - scene.NearPlane)));

        static float Linear(byte value) => value / 255f is var encoded && encoded <= 0.04045f ? encoded / 12.92f : MathF.Pow((encoded + 0.055f) / 1.055f, 2.4f);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputLightningLightsGroundAndRain()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        // The flash follows the clouds, and none of it may stay behind in the next image.
        var camera = run.NaturalCamera(rise: -.2f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: -.2f)) };
        var before = await run.Draw(camera);
        var flash = new RenderFlash(200 * camera.Forward + 300 * camera.Up, 200 * camera.Forward - 10 * camera.Up, 0, 5);
        var during = await run.Draw(camera with { Lightning = new([flash]) { Up = camera.Up } });
        var after = await run.Draw(camera);
        SaveVolumeSeamEvidence(before.Pixels, during.Pixels, "lightning");
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, during.Snapshot.OpticalStatus);
        AssertSameImage(before.Pixels, after.Pixels);
        var (ground, brighter) = (0, 0);
        for (var y = 0; y < before.Pixels.Height; y++)
        for (var x = 0; x < before.Pixels.Width; x++)
        {
            Assert.AreEqual(before.Pixels.DepthAt(x, y), during.Pixels.DepthAt(x, y));
            if (before.Pixels.DepthAt(x, y) == 1) continue;
            ground++;
            if (Changed(before.Pixels, during.Pixels, x, y)) brighter++;
        }
        Console.WriteLine($"LIGHTNING ground: {brighter} of {ground} pixels change");
        Assert.IsGreaterThan(1000, ground);
        Assert.IsGreaterThan(ground * 9 / 10, brighter);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputLightningLightsADeckLikeTheReference()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        var natural = run.NaturalSky();
        var sky = LayeredForegroundSky(natural) with { GroundFog = null, Aurora = null, CloudLayers = ClosedDeck };
        var camera = run.NaturalCamera() with { Sky = sky };
        var dark = await run.Draw(camera);
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, dark.Snapshot.OpticalStatus, $"Refused: {dark.Snapshot.VolumeOpticalReason}.");
        // So long that the whole deck in the image is beside it. Then every pixel takes the same light, less the air in front.
        var aside = 9_500 * Vector3.Normalize(Vector3.Cross(camera.Forward, camera.Up));
        var flash = new RenderFlash(-aside, aside, 0, 3) { Bolt = false, Light = new(0.3f) };
        var lit = await run.Draw(camera with { Lightning = new([flash]) });
        AssertVolumeAuroraSame(dark.Pixels, (await run.Draw(camera with { Lightning = new([flash], brightness: 0) })).Pixels);
        SaveVolumeSeamEvidence(dark.Pixels, lit.Pixels, "lightning-deck");
        var (clear, reached, sum) = (0, 0, 0f);
        for (var y = 0; y < lit.Pixels.Height; y++)
        for (var x = 0; x < lit.Pixels.Width; x++)
        {
            Assert.AreEqual(dark.Pixels.DepthAt(x, y), lit.Pixels.DepthAt(x, y));
            if (lit.Pixels.DepthAt(x, y) < 1) continue;
            clear++;
            var share = (Linear(lit.Pixels.ColorAt(x, y)[0]) - Linear(dark.Pixels.ColorAt(x, y)[0])) / 0.3f;
            Assert.IsTrue(share is > -0.01f and < 1.02f, $"{x},{y} takes {share:F3} of the light.");
            sum += share;
            if (share > 0.5f) reached++;
        }
        Console.WriteLine($"LIGHTNING deck: {reached} of {clear} pixels, mean share {sum / clear:F3}");
        Assert.IsGreaterThan(1000, clear);
        Assert.IsGreaterThan(clear / 2, reached);

        static float Linear(byte value) => value / 255f is var encoded && encoded <= 0.04045f ? encoded / 12.92f : MathF.Pow((encoded + 0.055f) / 1.055f, 2.4f);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputLightningLightsCloudsBeforeGroundOnce()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        var natural = run.NaturalSky(rise: -.3f);
        var altitude = natural.EyeMeters.Length() - natural.PlanetRadiusMeters;
        var deck = new CloudLayers(42, Vector3.UnitX, new(MathF.Max(0, altitude - 25), 57, 1, 8, 55, 0, 0, 0), default, default);
        var sky = LayeredForegroundSky(natural) with { GroundFog = null, Aurora = null, CloudLayers = deck };
        // Ground in the dark takes a large gain. Clouds in front of it must not.
        var camera = run.NaturalCamera(rise: -.3f) with { Sky = sky, Sunlight = new(sky.SunDirection, Vector3.Zero, new(.02f)) };
        var aside = 9_500 * Vector3.Normalize(Vector3.Cross(camera.Forward, camera.Up));
        var flash = new RenderLightning([new RenderFlash(-aside, aside, 0, 3) { Bolt = false, Light = new(0.3f) }]) { Up = camera.Up };
        foreach (var temporal in new[] { false, true })
        {
            var view = temporal ? camera with { Sky = WithTemporalClouds(sky) } : camera;
            // The sky route takes no deck that reaches the ground, so other clouds compile the passes. Their light has to go first.
            if (temporal) await CompileTemporalCloudPasses(run, run.NaturalCamera(rise: .1f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: .1f)) });
            var dark = await run.Draw(view);
            for (var frame = 0; temporal && frame < 4; frame++) dark = await run.Draw(view);
            var lit = await run.Draw(view with { Lightning = flash });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, lit.Snapshot.OpticalStatus, $"Refused: {lit.Snapshot.VolumeOpticalReason}.");
            SaveVolumeSeamEvidence(dark.Pixels, lit.Pixels, temporal ? "lightning-cloud-ground-temporal" : "lightning-cloud-ground");
            var (ground, sum, highest) = (0, 0f, 0f);
            for (var y = 0; y < lit.Pixels.Height; y++)
            for (var x = 0; x < lit.Pixels.Width; x++)
            {
                if (lit.Pixels.DepthAt(x, y) == 1) continue;
                ground++;
                var share = (Linear(lit.Pixels.ColorAt(x, y)[1]) - Linear(dark.Pixels.ColorAt(x, y)[1])) / 0.3f;
                sum += share;
                highest = MathF.Max(highest, share);
            }
            Console.WriteLine($"LIGHTNING clouds before ground: {ground} pixels, mean share {sum / ground:F3}, highest {highest:F3}");
            Assert.IsGreaterThan(1000, ground);
            Assert.IsGreaterThan(0.05f, sum / ground);
            Assert.IsLessThan(1.02f, highest, "Neither cloud nor ground sends on more light than it takes.");
        }

        static float Linear(byte value) => value / 255f is var encoded && encoded <= 0.04045f ? encoded / 12.92f : MathF.Pow((encoded + 0.055f) / 1.055f, 2.4f);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputLightningLeavesNoTrailInTemporalClouds()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        var sky = LayeredForegroundSky(run.NaturalSky(rise: .1f));
        var camera = run.NaturalCamera(rise: .1f) with { Sky = sky };
        var aside = 60 * Vector3.Normalize(Vector3.Cross(camera.Forward, camera.Up));
        var middle = 250 * camera.Forward + 45 * camera.Up;
        var flash = new RenderLightning([new RenderFlash(middle - aside, middle + aside, 0, 3) { Bolt = false }]);
        var dark = await run.Draw(camera);
        var bright = await run.Draw(camera with { Lightning = flash });
        await CompileTemporalCloudPasses(run, camera);
        var temporal = camera with { Sky = WithTemporalClouds(sky) };
        var settled = await run.Draw(temporal);
        for (var frame = 0; frame < 4; frame++) settled = await run.Draw(temporal);
        var during = await run.Draw(temporal with { Lightning = flash });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, during.Snapshot.OpticalStatus);
        Assert.IsTrue(run.Gpu.TemporalCloudHistoryUsedForTests, "The detail of the last frame stays in use.");
        SaveVolumeSeamEvidence(settled.Pixels, during.Pixels, "lightning-temporal-clouds");
        CompareTemporalClouds("flash", bright.Pixels, during.Pixels);
        Assert.AreEqual(1, Share(during.Pixels), .05, "The flash is there at once.");
        for (var frame = 0; frame < 4; frame++)
        {
            var after = await run.Draw(temporal);
            Assert.IsTrue(run.Gpu.TemporalCloudHistoryUsedForTests);
            CompareTemporalClouds($"after the flash {frame}", dark.Pixels, after.Pixels);
            Assert.AreEqual(0, Share(after.Pixels), .02, $"Trail in frame {frame}.");
        }

        // Share of the light of the flash in the whole sky, against a march of every pixel. Neighbours give the light between the
        // marched pixels, so a thin gap takes what a bright edge beside it loses. Counting lit pixels alone would miss the gap.
        double Share(OffscreenFrame image)
        {
            double light = 0, expected = 0, bounded = 0, most = 0;
            var pixels = 0;
            for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
            {
                if (image.DepthAt(x, y) < 1) continue;
                var change = bright.Pixels.ColorAt(x, y)[1] - dark.Pixels.ColorAt(x, y)[1];
                var shown = image.ColorAt(x, y)[1] - settled.Pixels.ColorAt(x, y)[1];
                expected += change;
                light += shown;
                if (change <= 8) continue;
                pixels++;
                most += change;
                bounded += shown;
            }
            Console.WriteLine($"LIGHTNING clouds: {pixels} pixels, {light / expected:F4} of the flash in the sky, {bounded / most:F4} in lit pixels");
            Assert.IsGreaterThan(500, pixels);
            return light / expected;
        }
    }
}

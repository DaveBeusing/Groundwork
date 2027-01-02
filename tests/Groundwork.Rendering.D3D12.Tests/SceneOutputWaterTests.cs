using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    // Radiance stays below the shoulder of the tone curve, so the display value can be turned back into it.
    private static RenderWater SceneWater(double altitude, double radius = 4096) => new(radius, new(0, radius + altitude, 0), 12, .4f,
        new(.35f, .09f, .06f), new(.02f, .08f, .11f), new(.1f, .2f, .45f), new(.4f, .5f, .6f));

    // One lake whose surface lies below the camera by the altitude, and a sea farther down. The camera looks to -Z.
    private static RenderWater SceneLake(double altitude, double level)
    {
        const double radius = 4096, ahead = 1;
        var length = Math.Sqrt(radius * radius + ahead * ahead);
        return SceneWater(altitude + level) with
        {
            Lakes = new([new(new(0, radius / length, -ahead / length), level, 1.3)]),
        };
    }

    // The pole lies ahead below the horizon. Around the camera, floes and open water take turns.
    private static RenderIce SceneIce()
    {
        var edges = Enumerable.Range(0, RenderIce.Longitudes).Select(longitude => .5f + .02f * (longitude % 3)).ToArray();
        return new(new(0, .8, -.6), edges, edges, .4f);
    }

    [TestMethod]
    [DataRow(0f)]
    [DataRow(1f)]
    public void WarpSceneOutputTwilightWaterMatchesFiniteReference(float wind)
    {
        const int width = 161, height = 97, x = width / 2, y = height / 2;
        const float tilt = -.01f;
        var view = Matrix4x4.CreateLookTo(Vector3.Zero, new(0, MathF.Sin(tilt), -MathF.Cos(tilt)), Vector3.UnitY);
        var forward = -new Vector3(view.M13, view.M23, view.M33);
        var scene = SceneOutputScene() with
        {
            View = view, Tint = new(.1f, .1f, .1f, 1), Fog = null,
            Sunlight = new(forward / forward.Length(), new(.3f), new(.1f)),
        };
        var water = SceneWater(.005) with { Wind = wind };
        var diagnostics = new ResourceDiagnostics();
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        var plain = GpuDevice.RenderOffscreen(gpu, width, height, new(1, Vector4.UnitW, scene));
        var wet = GpuDevice.RenderOffscreen(gpu, width, height, new(2, Vector4.UnitW, scene with { Water = water }));
        var withoutGlint = GpuDevice.RenderOffscreen(gpu, width, height, new(3, Vector4.UnitW, scene with
        {
            Water = water with { Sunlight = scene.Sunlight!.Value with { Direct = Vector3.Zero } },
        }));
        var constants = WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, width, height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog);
        var expected = WaterSurface.Above(constants, 0, 0, plain.DepthAt(x, y));
        Assert.IsNotNull(expected);
        var behind = plain.ColorAt(x, y);
        var linear = new Vector3(Linear(behind[0]), Linear(behind[1]), Linear(behind[2]));
        var color = GpuDevice.EncodeSceneColor(expected.Value.Color + expected.Value.Keep * linear, 1);
        var drawn = wet.ColorAt(x, y);
        for (var channel = 0; channel < 3; channel++)
        {
            Assert.IsTrue(float.IsFinite(color[channel]));
            Assert.AreEqual(withoutGlint.ColorAt(x, y)[channel], drawn[channel], 4,
                $"Twilight glint control, channel {channel}.");
            Assert.AreEqual(255 * color[channel], drawn[channel], 4, $"Twilight channel {channel}.");
        }
        Assert.IsTrue(Changed(plain, wet, x, y));
        Assert.AreEqual(WaterSurface.SurfaceDepth(constants, 0, 0)!.Value, wet.DepthAt(x, y), .00001f);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanPutsWaterBehindSkyAndCloudsAndTheMediumInFront(bool foreground)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            Optical: foreground, ForegroundReplay: foreground, ForegroundWorld: foreground, Rain: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var dry));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Water = true }, out var sea));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Underwater = true }, out var below));
        Assert.HasCount(dry!.Passes.Length + (foreground ? 3 : 2), sea!.Passes);
        Assert.HasCount(dry.Passes.Length + 1, below!.Passes);

        var order = sea.Passes.Select(pass => pass.Id).ToArray();
        AssertOrder(order, GpuPassPlan.Props, GpuPassPlan.Water, GpuPassPlan.WaterDepth,
            foreground ? GpuPassPlan.OpticalComposite : GpuPassPlan.Sky, GpuPassPlan.Rain, GpuPassPlan.SceneOutput);
        if (foreground)
            AssertOrder(order, GpuPassPlan.ForegroundLegacySky, GpuPassPlan.Clear, GpuPassPlan.Water, GpuPassPlan.WaterDepth,
                GpuPassPlan.ForegroundWaterCopy, GpuPassPlan.OpticalComposite);
        AssertOrder(below.Passes.Select(pass => pass.Id).ToArray(),
            foreground ? GpuPassPlan.OpticalComposite : GpuPassPlan.Sky, GpuPassPlan.Underwater, GpuPassPlan.Rain);
        Assert.AreEqual(RenderResourceState.ShaderRead, sea.Passes.Single(pass => pass.Id == GpuPassPlan.Water).Inputs.Single().State);
        // Water reads the shadows of the lamps, like the terrain before it.
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Water = true, LampShadows = ShadowPassKind.Cached }, out var lamps));
        Assert.HasCount(2, lamps!.Passes.Single(pass => pass.Id == GpuPassPlan.Water).Inputs);

        // Where the composite covers every opaque pixel, only the optical world needs the water.
        Assert.AreEqual(foreground, GpuPassPlan.TryCreate(shape with { Water = true, CompositeOwnsOpaque = true }, out var owned));
        if (foreground)
            AssertOrder(owned!.Passes.Select(pass => pass.Id).ToArray(), GpuPassPlan.Props, GpuPassPlan.Water, GpuPassPlan.WaterDepth,
                GpuPassPlan.ForegroundLegacySky, GpuPassPlan.OpticalComposite);

        // Spray lies over sky and clouds, and rain falls in front of it.
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Water = true, Spray = true }, out var breaking));
        Assert.HasCount(sea.Passes.Length + 1, breaking!.Passes);
        AssertOrder(breaking.Passes.Select(pass => pass.Id).ToArray(), GpuPassPlan.WaterDepth,
            foreground ? GpuPassPlan.OpticalComposite : GpuPassPlan.Sky, GpuPassPlan.Spray, GpuPassPlan.Rain);
        var spray = breaking.Passes.Single(pass => pass.Id == GpuPassPlan.Spray);
        Assert.AreEqual(RenderResourceState.DepthRead, spray.Inputs.Single().State);
        Assert.AreEqual(RenderLoadAction.Load, spray.Outputs.Single().Load);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Spray = true }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Underwater = true, Spray = true }, out _));

        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Water = true, Underwater = true }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Water = true, SceneColor = false, Rain = false }, out _));

        static void AssertOrder(RenderPassId[] order, params RenderPassId[] expected)
        {
            for (var index = 1; index < expected.Length; index++)
                Assert.IsLessThan(Array.IndexOf(order, expected[index]), Array.IndexOf(order, expected[index - 1]));
            Assert.IsGreaterThanOrEqualTo(0, Array.IndexOf(order, expected[0]));
        }
    }

    [TestMethod]
    [DataRow(.4, false, false, false)]
    [DataRow(-.4, false, false, false)]
    [DataRow(.4, true, false, false)]
    [DataRow(-.4, true, false, false)]
    [DataRow(.4, false, true, false)]
    [DataRow(-.4, false, true, false)]
    [DataRow(.4, true, true, false)]
    [DataRow(-.4, true, true, false)]
    [DataRow(.4, false, false, true)]
    [DataRow(-.4, false, false, true)]
    [DataRow(.4, true, true, true)]
    public void WarpSceneOutputWaterMatchesTheReference(double altitude, bool lake, bool ice, bool simple)
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        // The wall stands four metres away and reaches one metre below the camera.
        var scene = SceneOutputScene() with { Sunlight = new(Vector3.UnitZ, new(.3f), new(.2f)), Fog = null };
        // The sea with ice brings the light that this scene lacks, as over a globe without normals. The tint keeps the wall
        // below the shoulder of the display curve, so its linear color can be read back.
        var light = scene.Sunlight;
        if (ice && !lake)
            scene = scene with { Sunlight = null, Tint = new(.5f, .5f, .5f, 1) };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var plain = Render(null);
        AssertPass(GpuPassPlan.Water, false);
        AssertPass(GpuPassPlan.Underwater, false);
        // The lake reaches from behind the camera to 2.3 metres in front of it, high above the sea.
        var water = (lake ? SceneLake(altitude, 30) : SceneWater(altitude)) with { Simple = simple, SeabedLight = !ice };
        if (ice)
            water = water with { Ice = SceneIce(), Lakes = lake ? new([water.Lakes![0] with { Ice = .9f }]) : null, Sunlight = scene.Sunlight is null ? light : null };
        var wet = Render(water);
        var above = altitude > 0;
        AssertPass(GpuPassPlan.Water, above);
        AssertPass(GpuPassPlan.WaterDepth, above);
        AssertPass(GpuPassPlan.Underwater, !above);
        // No wave breaks at this time, so the reference of the surface holds for every pixel.
        AssertPass(GpuPassPlan.Spray, false);
        AssertSameImage(wet, Render(water));
        AssertSameImage(plain, Render(null));

        var sea = WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, width, height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog);
        // The lake lies over the sea. A camera in the lake sees no sea.
        var surfaces = !lake ? [sea] : above ? new[] { sea, Lake() } : [Lake()];
        int covered = 0, shallow = 0, dry = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var depth = plain.DepthAt(x, y);
            float screenX = 2 * (x + .5f) / width - 1, screenY = 1 - 2 * (y + .5f) / height;
            WaterPixel? expected = null;
            var left = depth;
            foreach (var surface in surfaces)
            {
                var hit = above ? WaterSurface.Above(surface, screenX, screenY, depth) : WaterSurface.Below(surface, screenX, screenY, depth);
                if (above && WaterSurface.SurfaceDepth(surface, screenX, screenY) is { } sphere)
                    left = MathF.Min(left, sphere);
                if (hit is { } next)
                    expected = expected is { } under
                        ? new(next.Color + next.Keep * under.Color, next.Keep * under.Keep, MathF.Min(next.Depth, under.Depth)) : next;
            }
            Assert.AreEqual(plain.ColorAt(x, y)[3], wet.ColorAt(x, y)[3]);
            Assert.AreEqual(ViewDepth(left), ViewDepth(wet.DepthAt(x, y)), .002 * ViewDepth(left), $"Depth at {x},{y}.");
            if (expected is not { } pixel)
            {
                dry++;
                Assert.IsFalse(Changed(plain, wet, x, y), $"Pixel {x},{y} lies in front of the water.");
                continue;
            }
            covered++;
            if (depth < 1) shallow++;
            var behind = plain.ColorAt(x, y);
            var color = GpuDevice.EncodeSceneColor(pixel.Color + pixel.Keep * new Vector3(Linear(behind[0]), Linear(behind[1]), Linear(behind[2])), 1);
            var drawn = wet.ColorAt(x, y);
            // One step of the display value behind the water, and float precision of steep waves.
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(255 * color[channel], drawn[channel], 4, $"Color at {x},{y}: {color * 255}.");
        }
        Assert.IsGreaterThan(5000, covered);
        if (!lake) Assert.IsGreaterThan(500, shallow);
        if (above && !lake) Assert.IsGreaterThan(10_000, dry);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        WaterConstants Lake() => WaterSurface.PrepareLake(water, 0, scene.View, scene.VerticalFieldOfView, width, height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog);

        double ViewDepth(float depth) => (double)scene.NearPlane * scene.FarPlane / (scene.FarPlane - depth * ((double)scene.FarPlane - scene.NearPlane));

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }

        OffscreenFrame Render(RenderWater? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Water = value }));

        void AssertPass(RenderPassId id, bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(id, out _));
        }
    }

    [TestMethod]
    public void WarpSceneOutputSprayFillsItsCloudsAndStaysBehindTerrain()
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Sunlight = new(Vector3.UnitZ, new(.3f), new(.2f)), Fog = null };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        // At this time no crest breaks on the open sea. The map of shallow ground changes nothing but the spray.
        var water = SceneWater(1.5) with { Wind = .9f, Seconds = 35 };
        var coast = water with { Shore = new(new(0, 4096, 0), Vector3.UnitX, 64, 2, Enumerable.Repeat(-.4f, 64 * 64).ToArray()) };
        ulong sequence = 0;
        var calm = Render(water, spray: false);
        var wet = Render(coast, spray: true);
        AssertSameImage(wet, Render(coast, spray: true));
        AssertSameImage(calm, Render(water, spray: false));

        var sea = WaterSurface.Prepare(coast, scene.View, scene.VerticalFieldOfView, width, height, scene.NearPlane, scene.FarPlane,
            scene.Sunlight, scene.Fog);
        var puffs = new SprayPuff[WaterSpray.Maximum];
        var count = WaterSpray.Fill(coast, sea, puffs);
        Assert.IsGreaterThan(50, count);
        int covered = 0, changed = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(calm.DepthAt(x, y), wet.DepthAt(x, y));
            Assert.AreEqual(calm.ColorAt(x, y)[3], wet.ColorAt(x, y)[3]);
            float screenX = 2 * (x + .5f) / width - 1, screenY = 1 - 2 * (y + .5f) / height;
            var behind = scene.NearPlane * scene.FarPlane / (scene.FarPlane - wet.DepthAt(x, y) * (scene.FarPlane - scene.NearPlane));
            var inside = false;
            for (var index = 0; index < count && !inside; index++)
            {
                // The camera looks to -Z without any turn.
                var (place, radius) = (puffs[index].Position, puffs[index].Radius * 1.001f);
                var depth = -place.Z;
                if (depth < scene.NearPlane || depth > behind * 1.001f)
                    continue;
                float aside = screenX * sea.Right.X * depth - place.X, above = screenY * sea.Top.Y * depth - place.Y;
                inside = aside * aside + above * above <= radius * radius;
            }
            if (inside) covered++;
            if (!Changed(calm, wet, x, y))
                continue;
            changed++;
            Assert.IsTrue(inside, $"Pixel {x},{y} lies outside of all clouds.");
        }
        Console.WriteLine($"{count} clouds over {covered} pixels changed {changed}");
        Assert.IsGreaterThan(covered / 4, changed);
        Assert.IsGreaterThan(1000, changed);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderWater value, bool spray)
        {
            var frame = GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Water = value }));
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(spray, snapshot.TryGetPass(GpuPassPlan.Spray, out _));
            return frame;
        }
    }

    [TestMethod]
    public void WarpSceneOutputWithoutLinearColorIgnoresWater()
    {
        var scene = SceneOutputScene();
        using var gpu = SceneOutputDevice(null);
        var plain = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene));
        AssertSameImage(plain, GpuDevice.RenderOffscreen(gpu, 96, 64, new(2, Vector4.UnitW, scene with { Water = SceneWater(.4) })));
        CloseFilteringDevice(gpu);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputWaterLiesBelowCloudsAndFog()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: -.15f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: -.15f)) };
        var dry = await run.Draw(camera);
        foreach (var (altitude, name) in new[] { (.5, "water-above"), (-1.0, "water-below") })
        {
            var wet = await run.Draw(camera with { Water = NaturalWater(camera, altitude) });
            SaveVolumeSeamEvidence(dry.Pixels, wet.Pixels, name);
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, dry.Snapshot.OpticalStatus);
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, wet.Snapshot.OpticalStatus);
            int changed = 0, nearer = 0;
            for (var y = 0; y < dry.Pixels.Height; y++)
            for (var x = 0; x < dry.Pixels.Width; x++)
            {
                Assert.IsLessThanOrEqualTo(dry.Pixels.DepthAt(x, y), wet.Pixels.DepthAt(x, y));
                if (wet.Pixels.DepthAt(x, y) < dry.Pixels.DepthAt(x, y)) nearer++;
                if (Changed(dry.Pixels, wet.Pixels, x, y)) changed++;
            }
            Assert.IsGreaterThan(dry.Pixels.Width * dry.Pixels.Height / 20, changed);
            Assert.AreEqual(altitude > 0, nearer > dry.Pixels.Width * dry.Pixels.Height / 20, $"{nearer} pixels are nearer.");
        }
    }

    /// <summary>Beyond the terrain that the composite can prove, the sea looks as without clouds and aurora. All ground of this
    /// world has a proof, so wet ground without one is not in view.</summary>
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputFarWaterKeepsItsColor()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var bare = run.NaturalCamera(rise: -.15f);
        var clouds = LayeredForegroundSky(run.NaturalSky(rise: -.15f)) with { GroundFog = null };
        // Ground below shallow water has the fog of the surface here, and its own on the plain route. The steps are out of 255.
        // Reflected ground has the fog of its whole way on both.
        foreach (var (altitude, fog, reflections, limit) in new (double, RenderFog?, bool, int)[]
            { (.5, null, false, 2), (3, null, false, 2), (.5, new(new(.5f, .3f, .2f), 20, 120, .6f), false, 8), (.5, null, true, 2), (.5, new(new(.5f, .3f, .2f), 20, 120, .6f), true, 8) })
        {
            var dry = await run.Draw(bare with { Fog = fog });
            var camera = bare with { Water = NaturalWater(bare, altitude) with { Reflections = reflections }, Fog = fog };
            var plain = await run.Draw(camera);
            var composed = await run.Draw(camera with { Sky = clouds });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, composed.Snapshot.OpticalStatus);
            Assert.IsFalse(plain.Snapshot.TryGetPass(GpuPassPlan.ForegroundWaterCopy, out _));
            Assert.AreEqual(reflections, plain.Snapshot.TryGetPass(GpuPassPlan.Mirror, out _));
            Assert.AreEqual(reflections, composed.Snapshot.TryGetPass(GpuPassPlan.Mirror, out _));
            Assert.IsTrue(composed.Snapshot.TryGetPass(GpuPassPlan.ForegroundWaterCopy, out _));
            int far = 0, worst = 0;
            for (var y = 0; y < plain.Pixels.Height; y++)
            for (var x = 0; x < plain.Pixels.Width; x++)
            {
                var depth = plain.Pixels.DepthAt(x, y);
                Assert.AreEqual(depth, composed.Pixels.DepthAt(x, y));
                if (depth >= dry.Pixels.DepthAt(x, y) || run.HeightAboveLandformOutsideWindow(camera, plain.Pixels, x, y, depth) is null) continue;
                far++;
                for (var channel = 0; channel < 3; channel++)
                    worst = Math.Max(worst, Math.Abs(plain.Pixels.ColorAt(x, y)[channel] - composed.Pixels.ColorAt(x, y)[channel]));
            }
            Console.WriteLine($"FAR WATER altitude={altitude}; fog={fog is not null}; reflections={reflections}; sea={far}; worst difference={worst}");
            Assert.IsGreaterThan(50, far);
            Assert.IsLessThanOrEqualTo(limit, worst);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraSceneOutputWaterCoversTheSessionGlobeBelowTheClouds()
    {
        using var gpu = SessionGlobeDevice();
        var request = SessionGlobeFrame(300, -.7f);
        var sky = request.Sky!.Value;
        var bare = RenderSessionGlobe(gpu, request, GlobeLayers, D3D12OpticalStatus.ReadyRasterForeground);
        var water = SceneWater(1) with
        {
            RadiusMeters = sky.PlanetRadiusMeters + 10, Eye = new(sky.EyeMeters.X, sky.EyeMeters.Y, sky.EyeMeters.Z),
        };
        var sea = RenderSessionGlobe(gpu, request with { Scene = request.Scene!.Value with { Water = water } }, GlobeLayers,
            D3D12OpticalStatus.ReadyRasterForeground);
        var nearer = 0;
        for (var y = 0; y < bare.Height; y++)
        for (var x = 0; x < bare.Width; x++)
        {
            Assert.IsLessThanOrEqualTo(bare.DepthAt(x, y), sea.DepthAt(x, y));
            if (sea.DepthAt(x, y) < bare.DepthAt(x, y) && Changed(bare, sea, x, y)) nearer++;
        }
        Assert.IsGreaterThan(bare.Width * bare.Height / 10, nearer);
        CloseFilteringDevice(gpu);
    }

    /// <summary>A sea whose surface lies below the camera by this height.</summary>
    private static RenderWater NaturalWater(in VolumeCamera camera, double altitude)
    {
        var eye = new PropPoint(camera.Position.X, camera.Position.Y, camera.Position.Z);
        return SceneWater(altitude) with { RadiusMeters = Math.Sqrt(eye.LengthSquared) - altitude, Eye = eye };
    }
}

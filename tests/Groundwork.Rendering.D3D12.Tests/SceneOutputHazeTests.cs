using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private enum HazeAir { Game, Small, Earth }

    private static RenderSky HazeSky(HazeAir air, double altitude, double sunDegrees)
    {
        var sun = new Vector3((float)Math.Cos(sunDegrees * Math.PI / 180), (float)Math.Sin(sunDegrees * Math.PI / 180), 0);
        var (radius, top, rayleigh, aerosol) = air switch
        {
            HazeAir.Game => (4096f, 4208f, 40f, 14f), HazeAir.Small => (4096f, 4416f, 40f, 12f), _ => (6.36e6f, 6.46e6f, 8000f, 1200f),
        };
        var earth = air == HazeAir.Earth;
        return new(new(0, (float)(radius + altitude), 0), -Vector3.UnitZ, Vector3.UnitY, 1, radius, top, rayleigh, aerosol,
            earth ? new(5.8e-6f, 13.5e-6f, 33.1e-6f) : new(.0012f, .0026f, .005f), new(earth ? 4e-6f : .002f),
            earth ? new(6.5e-6f, 15.4e-6f, 33.2e-6f) : new(.0014f, .003f, .006f), new(earth ? 4.4e-6f : .0024f),
            sun, 16, earth ? .0047f : .009f, 7) { Haze = new(0) };
    }

    // Short air for the wall four metres ahead: the camera stands five centimetres above a planet with a radius of 20 metres.
    private static RenderSky WallHazeSky(float top, float clear = 0) => new(new(0, 20.05f, 0), -Vector3.UnitZ, Vector3.UnitY, 1,
        20, top, .4f, .14f, new(.03f, .06f, .12f), new(.05f), new(.035f, .07f, .14f), new(.06f),
        Vector3.Normalize(new(.5f, .6f, .4f)), 4, .009f, 7) { Haze = new(clear), Celestial = new(Quaternion.Identity, 0, 0) };

    [TestMethod]
    [DataRow(0, .03, .04)]
    [DataRow(1, .03, .04)]
    [DataRow(2, .08, .08)]
    public void SceneOutputSkyHazeStaysCloseToTheFineIntegral(int kind, double high, double low)
    {
        var air = (HazeAir)kind;
        var worst = new double[2];
        var where = new string[2];
        var scale = air == HazeAir.Earth ? 85 : 1;
        foreach (var altitude in new[] { 2.0, 30, 90, 400, 9000 })
        foreach (var sun in new[] { 75.0, 20, 3, 0, -2 })
        {
            var sky = HazeSky(air, altitude * scale, sun);
            // By day each value counts by itself. At dusk, the four sun samples of the sky miss dim air in the edge of the planet
            // shadow by a larger share of itself, so there the brightest sky in view is the measure.
            var full = 0f;
            for (var slope = -30; slope <= 10; slope += 4)
                full = Math.Max(full, Peak(SkyHazeReference.Exact(sky, Ray(slope, 0), 1e9).Light));
            foreach (var azimuth in new[] { 0.0, 90, 180 })
            foreach (var slope in new[] { -60.0, -20, -6, -2, -.5, .5, 5, 25 })
            {
                var ray = Ray(slope, azimuth);
                foreach (var distance in Surfaces(sky, ray, scale))
                {
                    var drawn = SkyHazeReference.Drawn(sky, ray, distance);
                    var exact = SkyHazeReference.Exact(sky, ray, distance);
                    var error = Math.Max(Peak(Vector3.Abs(drawn.Light - exact.Light)) / Math.Max(Peak(exact.Light), (sun < 3 ? 1 : .02) * full + 1e-9),
                        Peak(Vector3.Abs(drawn.Keep - exact.Keep)));
                    var dusk = sun < 20 ? 1 : 0;
                    if (error > worst[dusk])
                        (worst[dusk], where[dusk]) = (error, $"{air}, altitude {altitude}, sun {sun}, slope {slope}, azimuth {azimuth}, {distance:F0} m");
                }
            }
        }
        Console.WriteLine($"HAZE high sun {worst[0]:P2} {where[0]}; low sun {worst[1]:P2} {where[1]}");
        Assert.IsLessThan(high, worst[0], where[0]);
        Assert.IsLessThan(low, worst[1], where[1]);

        static float Peak(Vector3 value) => MathF.Max(value.X, MathF.Max(value.Y, value.Z));

        static Vector3 Ray(double slope, double azimuth)
        {
            var (sin, cos) = Math.SinCos(slope * Math.PI / 180);
            var (side, ahead) = Math.SinCos(azimuth * Math.PI / 180);
            return new((float)(cos * ahead), (float)sin, (float)(-cos * side));
        }

        // Terrain between the camera and the ground of the planet, or a mountain on rays that miss it. No mountain is higher
        // than 100 metres, or 8.5 kilometres on the large planet.
        static IEnumerable<double> Surfaces(RenderSky sky, Vector3 ray, double scale)
        {
            double eye = sky.EyeMeters.Y, along = eye * ray.Y, planet = sky.PlanetRadiusMeters;
            var hit = along * along - eye * eye + planet * planet;
            var end = ray.Y < 0 && hit > 0 ? -along - Math.Sqrt(hit) : double.PositiveInfinity;
            foreach (var distance in new double[] { 3, 10, 25, 60, 150, 400, 1000 })
            {
                var surface = distance * scale;
                if (surface < end && (surface < 100 * scale || Math.Sqrt(eye * eye + surface * surface + 2 * along * surface) < planet + 100 * scale))
                    yield return surface;
            }
            if (double.IsFinite(end)) yield return end;
        }
    }

    [TestMethod]
    public void SceneOutputSkyHazeHasNoStepFromTheGroundToSpace()
    {
        // The camera rises to space. It looks at one mountain top of 30 metres, 250 metres away.
        SkyHazeReference.Air? last = null;
        var worst = 0f;
        for (var altitude = 2.0; altitude < 3000; altitude *= 1.001)
        {
            var sky = HazeSky(HazeAir.Game, altitude, 25);
            var toTop = new Vector3(0, (float)(30 - altitude), -250);
            var air = SkyHazeReference.Drawn(sky, Vector3.Normalize(toTop), toTop.Length());
            if (last is { } before)
                worst = MathF.Max(worst, (Vector3.Abs(air.Light - before.Light) / before.Light).Length() + Vector3.Distance(air.Keep, before.Keep));
            last = air;
        }
        // The surface moves away through the limits of the sample counts and of the clear range.
        var clear = HazeSky(HazeAir.Game, 2, 25) with { Haze = new(100) };
        var step = 0f;
        for (var distance = 1.0; distance < 2000; distance *= 1.001)
        {
            var near = SkyHazeReference.Drawn(clear, new(0, .01f, -1), distance);
            var next = SkyHazeReference.Drawn(clear, new(0, .01f, -1), distance * 1.001);
            step = MathF.Max(step, Vector3.Distance(near.Light, next.Light));
            Assert.IsLessThanOrEqualTo(near.Keep.X + .0002f, next.Keep.X);
        }
        var full = SkyHazeReference.Drawn(clear, new(0, .01f, -1), 1e6).Light.Length();
        Console.WriteLine($"HAZE rise {worst:P3}, distance {step / full:P3}");
        Assert.IsLessThan(.01f, worst);
        Assert.IsLessThan(.005f, step / full);
        Assert.AreEqual(SkyHazeReference.Drawn(clear with { Haze = new(0) }, new(0, .01f, -1), 100),
            SkyHazeReference.Drawn(clear, new(0, .01f, -1), 100));
    }

    [TestMethod]
    public void SceneOutputSkyHazeRejectsRangesOutsideOfTheLimit()
    {
        var sky = HazeSky(HazeAir.Game, 2, 25);
        Assert.IsTrue(sky.IsValid);
        Assert.IsTrue((sky with { Haze = new(RenderSkyHaze.MaximumClearMeters) }).IsValid);
        foreach (var clear in new[] { -1, float.NaN, float.PositiveInfinity, RenderSkyHaze.MaximumClearMeters * 2 })
            Assert.IsFalse((sky with { Haze = new(clear) }).IsValid);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanPutsHazeBetweenOpaqueSurfacesAndEverythingInFront(bool foreground)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            TransparentPropsAfterSky: !foreground, Optical: foreground, ForegroundReplay: foreground, ForegroundWorld: foreground,
            Rain: true, Water: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var clear));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Haze = true }, out var hazy));
        var order = hazy!.Passes.Select(pass => pass.Id).ToList();
        Assert.IsTrue(clear!.Passes.Select(pass => pass.Id).SequenceEqual(order.Where(pass => pass != GpuPassPlan.SkyHaze)));
        var haze = order.IndexOf(GpuPassPlan.SkyHaze);
        Assert.AreEqual(haze, order.LastIndexOf(GpuPassPlan.SkyHaze));
        Assert.AreEqual(foreground ? GpuPassPlan.ForegroundLegacyWaterDepth : GpuPassPlan.WaterDepth, order[haze - 1]);
        Assert.AreEqual(foreground ? GpuPassPlan.ForegroundLegacySky : GpuPassPlan.Sky, order[haze + 1]);
        Assert.AreEqual(RenderResourceState.ShaderRead, hazy.Passes[haze].Inputs.Single().State);

        // Where the composite covers every opaque pixel, the haze below it would stay hidden.
        if (foreground)
        {
            Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Haze = true, CompositeOwnsOpaque = true }, out var owned));
            Assert.IsFalse(owned!.Passes.Any(pass => pass.Id == GpuPassPlan.SkyHaze));
        }
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Haze = true, SceneColor = false, Rain = false, Water = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Haze = true, Sky = false, TransparentPropsAfterSky = false }, out _));
    }

    [TestMethod]
    [DataRow(false, 0f)]
    [DataRow(true, 0f)]
    [DataRow(true, 6f)]
    public void WarpSceneOutputSkyHazeMatchesTheReference(bool twilight, float clear)
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Sunlight = new(Vector3.UnitZ, new(.3f), new(.1f)), Fog = null };
        var sky = WallHazeSky(20.6f, clear);
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics, twilight);
        ulong sequence = 0;
        var plain = Render(sky with { Haze = null });
        AssertPass(false);
        var hazy = Render(sky);
        AssertPass(true);
        AssertSameImage(hazy, Render(sky));
        // Turning it off brings back the same pixels.
        AssertSameImage(plain, Render(sky with { Haze = null }));
        AssertPass(false);

        int surface = 0, changed = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var depth = plain.DepthAt(x, y);
            Assert.AreEqual(depth, hazy.DepthAt(x, y));
            if (depth >= 1)
            {
                Assert.IsFalse(Changed(plain, hazy, x, y), $"Sky at {x},{y}.");
                continue;
            }
            surface++;
            if (Changed(plain, hazy, x, y)) changed++;
            var tangent = MathF.Tan(.5f);
            var direction = new Vector3((2 * (x + .5f) / width - 1) * tangent * width / height, (1 - 2 * (y + .5f) / height) * tangent, -1);
            var ahead = (double)scene.NearPlane * scene.FarPlane / (scene.FarPlane - depth * ((double)scene.FarPlane - scene.NearPlane));
            var air = SkyHazeReference.Drawn(sky, direction, ahead * direction.Length(), twilight);
            var behind = plain.ColorAt(x, y);
            var color = GpuDevice.EncodeSceneColor(air.Light + air.Keep * new Vector3(HazeLinear(behind[0]), HazeLinear(behind[1]), HazeLinear(behind[2])), 1);
            var drawn = hazy.ColorAt(x, y);
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(255 * color[channel], drawn[channel], 2, $"Color at {x},{y}: {color * 255}.");
        }
        Assert.IsGreaterThan(5000, surface);
        Assert.IsGreaterThan(surface * 9 / 10, changed);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderSky value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene) { Sky = value });

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.SkyHaze, out _));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSceneOutputSkyHazeEqualsTheSkyAtTheEndOfTheAir(bool twilight)
    {
        const int width = 320, height = 192;
        // The air ends before the black wall, so the wall has to look like the sky that it hides.
        var sky = WallHazeSky(20.3f);
        var scene = SceneOutputScene() with { Tint = Vector4.UnitW, Fog = null };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), twilight: twilight);
        ulong sequence = 0;
        foreach (var sun in new[] { new Vector3(.3f, .9f, .2f), new(.9f, .05f, .3f), new(.3f, -.9f, .2f) })
        {
            var lit = sky with { SunDirection = Vector3.Normalize(sun) };
            var open = GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW) { Sky = lit });
            var wall = GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene) { Sky = lit });
            var compared = 0;
            // Below the horizon the sky ends at the planet and the wall behind it.
            for (var y = 0; y < height / 2; y++)
            for (var x = 0; x < width; x++)
            {
                if (wall.DepthAt(x, y) >= 1) continue;
                compared++;
                for (var channel = 0; channel < 3; channel++)
                    Assert.AreEqual(open.ColorAt(x, y)[channel], wall.ColorAt(x, y)[channel], 1, $"Sun {sun}, pixel {x},{y}.");
            }
            Assert.IsGreaterThan(2000, compared);
            if (sun.Y > 0) Assert.IsGreaterThan(20, open.ColorAt(width / 2, height / 2 - 4)[2]);
        }
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
    }

    [TestMethod]
    public void WarpSceneOutputSkyHazeLeavesThePixelsWhereItCannotRun()
    {
        var scene = SceneOutputScene();
        var sky = WallHazeSky(20.6f);
        var attempts = 0;
        // First without linear scene color, then with a pipeline that fails.
        foreach (var output in new D3D12SceneColorOutput?[] { null, new(1, SmoothEdges: false) })
        {
            using var gpu = SceneOutputDevice(output, hooks: new() { HazePipelineCreationFailure = () => { attempts++; return unchecked((int)0x8007000E); } });
            var plain = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene) { Sky = sky with { Haze = null } });
            for (ulong sequence = 2; sequence < 4; sequence++)
                AssertSameImage(plain, GpuDevice.RenderOffscreen(gpu, 96, 64, new(sequence, Vector4.UnitW, scene) { Sky = sky }));
            CloseFilteringDevice(gpu);
        }
        Assert.AreEqual(1, attempts, "A failed pipeline is not tried again.");
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputSkyHazeCoversTerrainOnlyOnce()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: -.15f);
        var layered = LayeredForegroundSky(run.NaturalSky(rise: -.15f));
        var plain = await Terrain(layered with { Optical = null, Aurora = null, GroundFog = null, CloudLayers = null, CloudLighting = null, Clouds = null },
            null, "haze-sky");
        // The composite brings the air in front of the terrain that it draws. Only the rest needs the pass.
        var clouds = await Terrain(layered, D3D12OpticalStatus.ReadyRasterForeground, "haze-clouds");
        Assert.IsGreaterThan(plain.Terrain * 9 / 10, plain.Changed);
        Assert.IsLessThan(plain.Changed, clouds.Changed);

        async Task<(int Terrain, int Changed)> Terrain(RenderSky sky, D3D12OpticalStatus? status, string name)
        {
            var clear = await run.Draw(camera with { Sky = sky });
            var hazy = await run.Draw(camera with { Sky = sky with { Haze = new(0) } });
            SaveVolumeSeamEvidence(clear.Pixels, hazy.Pixels, name);
            if (status is { } expected)
            {
                Assert.AreEqual(expected, clear.Snapshot.OpticalStatus);
                Assert.AreEqual(expected, hazy.Snapshot.OpticalStatus);
            }
            int terrain = 0, changed = 0;
            for (var y = 0; y < clear.Pixels.Height; y++)
            for (var x = 0; x < clear.Pixels.Width; x++)
            {
                Assert.AreEqual(clear.Pixels.DepthAt(x, y), hazy.Pixels.DepthAt(x, y));
                if (clear.Pixels.DepthAt(x, y) >= 1)
                {
                    Assert.IsFalse(Changed(clear.Pixels, hazy.Pixels, x, y), $"{name}: sky at {x},{y}.");
                    continue;
                }
                terrain++;
                if (Changed(clear.Pixels, hazy.Pixels, x, y)) changed++;
            }
            Assert.IsGreaterThan(1000, terrain);
            return (terrain, changed);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraSceneOutputSkyHazeCoversTheGlobeFromOrbitUnlessTheCompositeDoes()
    {
        using var gpu = SessionGlobeDevice();
        var request = SessionGlobeFrame(300, -.7f);
        var clouds = RenderSessionGlobe(gpu, request, GlobeLayers, D3D12OpticalStatus.ReadyRasterForeground);
        var hazyClouds = RenderSessionGlobe(gpu, Hazy(request), GlobeLayers, D3D12OpticalStatus.ReadyRasterForeground);
        AssertSameImage(clouds, hazyClouds);
        Assert.AreEqual(0, gpu.HazeDrawsForTests);

        var plain = request with { Sky = request.Sky!.Value with { Optical = null, CloudLighting = null } };
        var clear = GpuDevice.RenderOffscreen(gpu, 192, 108, plain);
        var hazy = GpuDevice.RenderOffscreen(gpu, 192, 108, Hazy(plain));
        Assert.AreEqual(1, gpu.HazeDrawsForTests);
        int ground = 0, changed = 0;
        for (var y = 0; y < clear.Height; y++)
        for (var x = 0; x < clear.Width; x++)
        {
            if (clear.DepthAt(x, y) < 1) ground++;
            if (!Changed(clear, hazy, x, y)) continue;
            changed++;
            Assert.IsLessThan(1f, clear.DepthAt(x, y));
        }
        Assert.IsGreaterThan(clear.Width * clear.Height / 10, ground);
        Assert.IsGreaterThan(ground * 9 / 10, changed);
        CloseFilteringDevice(gpu);

        static RenderFrame Hazy(RenderFrame frame) => frame with { Sky = frame.Sky!.Value with { Haze = new(0) } };
    }

    private static float HazeLinear(byte value)
    {
        var display = value / 255f;
        return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
    }
}

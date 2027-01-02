using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanPreparesTheSceneBeforeItsWaterReflectsIt(bool foreground)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            Optical: foreground, ForegroundReplay: foreground, ForegroundWorld: foreground, Water: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plain));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Mirror = true }, out var mirrored));
        Assert.HasCount(plain!.Resources.Length + 2, mirrored!.Resources);
        var order = mirrored.Passes.Select(pass => pass.Id).ToArray();
        CollectionAssert.AreEqual(plain.Passes.Select(pass => pass.Id).ToArray(), order.Where(id => id != GpuPassPlan.Mirror).ToArray());
        var index = Array.IndexOf(order, GpuPassPlan.Mirror);
        Assert.AreEqual(GpuPassPlan.Water, order[index + 1]);
        var (mirror, water) = (mirrored.Passes[index], mirrored.Passes[index + 1]);
        // It reads the target that the water blends into, and the water reads every level that it wrote.
        Assert.AreEqual(water.Outputs.Single().Resource, mirror.Inputs[0].Resource);
        foreach (var output in mirror.Outputs)
        {
            Assert.AreEqual(RenderResourceState.UnorderedAccess, output.State);
            Assert.AreEqual(output.Range, water.Inputs.Single(input => input.Resource == output.Resource).Range);
        }
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Water = false, Mirror = true }, out _));
    }

    [TestMethod]
    [DataRow(0f, 320, 192, false)]
    [DataRow(.4f, 320, 192, false)]
    [DataRow(.4f, 323, 189, false)]
    [DataRow(.4f, 320, 192, true)]
    public void WarpSceneOutputWaterReflectsTheSceneLikeTheReference(float wind, int width, int height, bool lamps)
    {
        var diagnostics = new ResourceDiagnostics();
        // The tint keeps the wall below the shoulder of the display curve, so its linear color can be read back.
        var scene = SceneOutputScene() with { Sunlight = null, Tint = new(.5f, .3f, .2f, 1), Fog = null,
            // They end before the wall, so it keeps its color.
            Lamps = lamps ? [new(new(-.8f, .2f, -2), new(.1f, .1f, .3f), 1.5f), new(new(.7f, 0, -1.6f), new(.05f, .15f, .1f), 1.5f)] : [] };
        var water = SceneWater(.4) with { Wind = wind };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var bare = Render(null);
        var sky = Render(water);
        AssertPass(false);
        var mirrored = Render(water with { Reflections = true });
        AssertPass(true);
        AssertSameImage(mirrored, Render(water with { Reflections = true }));
        AssertSameImage(sky, Render(water));
        AssertPass(false);
        var unlit = lamps ? GpuDevice.RenderOffscreen(gpu, width, height,
            new(++sequence, Vector4.UnitW, scene with { Water = water with { Reflections = true }, Lamps = [] })) : null;
        // A simple sea pays for no reflection.
        var simple = Render(water with { Simple = true });
        AssertSameImage(simple, Render(water with { Simple = true, Reflections = true }));
        AssertPass(false);

        var depth = new float[width * height];
        var color = new Vector3[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            depth[y * width + x] = bare.DepthAt(x, y);
            var behind = bare.ColorAt(x, y);
            color[y * width + x] = new(Linear(behind[0]), Linear(behind[1]), Linear(behind[2]));
        }
        var image = new SceneReflectionImage(SceneReflection.Prepare(scene.VerticalFieldOfView, width, height, scene.NearPlane, scene.FarPlane), depth, color);
        var sea = WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, width, height, scene.NearPlane, scene.FarPlane, null, null);
        RenderLampGrid? grid = null;
        if (lamps)
        {
            grid = new();
            grid.Build(scene.Lamps.AsSpan(), LampProjection(scene, bare), Vector3.Zero, width, height);
            Assert.AreEqual(2, grid.Count);
        }
        int covered = 0, reflecting = 0, apart = 0, brighter = 0;
        var worst = 0f;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(sky.DepthAt(x, y), mirrored.DepthAt(x, y));
            if (WaterSurface.Above(sea, 2 * (x + .5f) / width - 1, 1 - 2 * (y + .5f) / height, depth[y * width + x], grid, image) is not { } pixel)
            {
                Assert.IsFalse(Changed(bare, mirrored, x, y));
                continue;
            }
            covered++;
            var expected = 255 * GpuDevice.EncodeSceneColor(pixel.Color + pixel.Keep * color[y * width + x], 1);
            var drawn = mirrored.ColorAt(x, y);
            var error = 0f;
            for (var channel = 0; channel < 3; channel++) error = MathF.Max(error, MathF.Abs(expected[channel] - drawn[channel]));
            worst = MathF.Max(worst, error);
            if (error > 4) apart++;
            if (Math.Abs(drawn[2] - sky.ColorAt(x, y)[2]) > 10) reflecting++;
            if (unlit is not null && drawn[2] > unlit.ColorAt(x, y)[2] + 5) brighter++;
        }
        Console.WriteLine($"MIRROR wind={wind} {width}x{height} lamps={lamps}: covered={covered}; reflecting={reflecting}; brighter={brighter}; apart={apart}; worst={worst:0.0}");
        Assert.IsGreaterThan(5000, covered);
        Assert.IsGreaterThan(1000, reflecting);
        if (lamps) Assert.IsGreaterThan(200, brighter);
        // Rounding may take a ray past the edge of a thing that the reference meets.
        Assert.IsLessThanOrEqualTo(covered / 1000, apart);

        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }

        OffscreenFrame Render(RenderWater? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Water = value }));

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.Mirror, out _));
        }
    }

    [TestMethod]
    public void WarpSceneOutputWaterKeepsTheComputedSkyAfterAFailedReflection()
    {
        const int failed = unchecked((int)0x8007000E);
        var scene = SceneOutputScene();
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false));
        var plain = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene with { Water = SceneWater(.4) }));
        var attempts = 0;
        gpu.MirrorFailureForTests = () =>
        {
            attempts++;
            return failed;
        };
        for (ulong frame = 2; frame < 4; frame++)
            AssertSameImage(plain, GpuDevice.RenderOffscreen(gpu, 96, 64, new(frame, Vector4.UnitW, scene with { Water = SceneWater(.4) with { Reflections = true } })));
        Assert.AreEqual(1, attempts);
        CloseFilteringDevice(gpu);
    }

    [TestMethod]
    public void WarpSceneOutputSessionReflectionsTakeThePipelinesOfTheLastRenderer()
    {
        var frame = WithGlobeWater(WithGlobeClouds(SessionGlobeFrame(125, -.3f)), .3);
        frame = frame with { Scene = frame.Scene!.Value with { Water = frame.Scene.Value.Water!.Value with { Reflections = true } } };
        VerifySessionPipelines((session, trace, last) =>
        {
            using var gpu = SessionGlobeDevice(deviceSession: session, trace: trace);
            var pixels = RenderSessionGlobe(gpu, frame, D3D12OpticalStatus.ReadyRasterForeground);
            if (last)
            {
                session.Dispose();
                CloseFilteringDevice(gpu);
            }
            return pixels;
        }, ("WaterMirror.ps.dxil", 2), ("MirrorDepth.cs.dxil", 1), ("MirrorColor.cs.dxil", 1));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanPutsTheReflectionOnWetGroundBeforeTheWater(bool water)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true, Water: water);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plain));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { GroundMirror = true }, out var wet));
        Assert.HasCount(plain!.Resources.Length + 3, wet!.Resources);
        var order = wet.Passes.Select(pass => pass.Id).ToArray();
        CollectionAssert.AreEqual(plain.Passes.Select(pass => pass.Id).ToArray(),
            order.Where(id => id != GpuPassPlan.Mirror && id != GpuPassPlan.GroundMirror).ToArray());
        var index = Array.IndexOf(order, GpuPassPlan.Mirror);
        Assert.AreEqual(GpuPassPlan.GroundMirror, order[index + 1]);
        if (water) Assert.AreEqual(GpuPassPlan.Water, order[index + 2]);
        CollectionAssert.IsSubsetOf(wet.Passes[index].Outputs.Select(output => output.Resource).ToArray(),
            wet.Passes[index + 1].Inputs.Select(input => input.Resource).ToArray());
        // Where the composite keeps the replayed world, that world gets the reflection too.
        foreach (var owns in new[] { false, true })
        {
            Assert.IsTrue(GpuPassPlan.TryCreate(shape with { GroundMirror = true, Optical = true, ForegroundReplay = true, ForegroundWorld = true,
                CompositeOwnsOpaque = owns }, out var foreground));
            Assert.HasCount(owns ? 1 : 2, foreground!.Passes.Single(pass => pass.Id == GpuPassPlan.GroundMirror).Outputs);
        }
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { GroundMirror = true, FollowOn = true }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { GroundMirror = true, SceneColor = false, Water = false }, out _));
    }

    [TestMethod]
    [DataRow(320, 192, false)]
    [DataRow(323, 189, false)]
    [DataRow(320, 192, true)]
    public void WarpSceneOutputWetGroundReflectsTheSceneLikeTheReference(int width, int height, bool foggy)
    {
        const float eye = 1.6f;
        // A wet floor leads to a wall with three colors.
        List<Vector3> positions = [new(-20, -eye, -1), new(20, -eye, -1), new(-20, -eye, -10), new(20, -eye, -10)];
        List<uint> indices = [0, 1, 2, 2, 1, 3], colors = [.. Enumerable.Repeat(0xff406080, 4)];
        List<uint> normals = [.. Enumerable.Repeat(PackedTerrainNormal.Encode(Vector3.UnitY), 4)];
        var bands = new[] { 0xff2040c0u, 0xff30a030u, 0xffa05020u };
        for (var band = 0; band < bands.Length; band++)
        {
            var first = (uint)positions.Count;
            var left = new[] { -20f, -2, 1.5f, 20 }[band..];
            positions.AddRange([new(left[0], -eye, -10), new(left[1], -eye, -10), new(left[0], .8f, -10), new(left[1], .8f, -10)]);
            indices.AddRange([first, first + 1, first + 2, first + 2, first + 1, first + 3]);
            colors.AddRange(Enumerable.Repeat(bands[band], 4));
            normals.AddRange(Enumerable.Repeat(PackedTerrainNormal.Encode(Vector3.UnitZ), 4));
        }
        var diagnostics = new ResourceDiagnostics();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.CreateWithTerrainNormals([.. positions], [.. indices], [.. colors], [.. normals]), Vector3.Zero)]),
            resourceDiagnostics: diagnostics, sceneColorOutput: new(1, SmoothEdges: false));
        var rain = new RenderRain(0, Vector3.UnitX, Vector3.UnitY, new(0, 0, eye), 0, new(.5f, .6f, .7f), RainGround((_, _) => float.NegativeInfinity)) { GroundWet = 1 };
        RenderFog? fog = foggy ? new(new(.3f, .35f, .4f), 2, 20, .8f) : null;
        var scene = SceneOutputScene() with { Sunlight = new(Vector3.UnitY, Vector3.Zero, new(.5f)), Fog = fog, Rain = rain };
        ulong sequence = 0;
        var plain = Render(rain);
        AssertPass(false);
        var mirrored = Render(rain with { GroundReflections = true });
        AssertPass(true);
        AssertSameImage(mirrored, Render(rain with { GroundReflections = true }));
        AssertSameImage(plain, Render(rain));
        // Dry ground follows no ray.
        AssertSameImage(Render(rain with { GroundWet = 0 }), Render(rain with { GroundWet = 0, GroundReflections = true }));
        AssertPass(false);

        var wet = WetGround.Prepare(rain, scene.View, null);
        var snow = SnowGroundConstants.Prepare(rain, scene.View);
        var constants = SceneReflection.Prepare(scene.VerticalFieldOfView, width, height, scene.NearPlane, scene.FarPlane);
        var depth = new float[width * height];
        var color = new Vector3[width * height];
        var bare = new Vector3[width * height];
        var share = new float[width * height];
        var skies = new WetGround[width * height];
        for (var index = 0; index < depth.Length; index++)
        {
            var (x, y) = (index % width, index / width);
            depth[index] = plain.DepthAt(x, y);
            var drawn = plain.ColorAt(x, y);
            color[index] = new(Linear(drawn[0]), Linear(drawn[1]), Linear(drawn[2]));
            if (depth[index] >= 1) continue;
            var viewDepth = constants.DepthOffset / (constants.DepthScale - depth[index]);
            var local = new Vector3((2 * (x + .5f) / width - 1) * constants.RayX, (1 - 2 * (y + .5f) / height) * constants.RayY, -1) * viewDepth;
            var normal = local.Z > -9.99f ? Vector3.UnitY : Vector3.UnitZ;
            share[index] = wet.Share(local, Vector3.UnitY, normal, 0, wet.Weight(snow, rain.Ground, local, normal));
            var near = fog is { } value ? value.MaxOpacity * Math.Clamp((viewDepth - value.StartDepthMeters) / (value.EndDepthMeters - value.StartDepthMeters), 0, 1) : 0;
            skies[index] = wet with { Sky = new(Vector3.Lerp(rain.Light, fog?.Color ?? default, near), 0) };
            bare[index] = Vector3.Max(color[index] - share[index] * (1 - near) * rain.Light, Vector3.Zero);
        }
        var image = new SceneReflectionImage(constants, depth, bare);
        int floor = 0, reflecting = 0, apart = 0;
        var worst = 0f;
        for (var index = 0; index < depth.Length; index++)
        {
            var (x, y) = (index % width, index / width);
            Assert.AreEqual(plain.DepthAt(x, y), mirrored.DepthAt(x, y));
            var before = plain.ColorAt(x, y);
            var drawn = mirrored.ColorAt(x, y);
            // The mark of wet ground leaves no trace.
            Assert.AreEqual(before[3], drawn[3]);
            if (depth[index] >= 1)
            {
                Assert.IsFalse(Changed(plain, mirrored, x, y));
                continue;
            }
            if (share[index] > .05f) floor++;
            var expected = 255 * GpuDevice.EncodeSceneColor(skies[index].Reflect(color[index], share[index], image.ReadGround(x, y, Vector3.UnitY, 0)), 1);
            var error = 0f;
            for (var channel = 0; channel < 3; channel++) error = MathF.Max(error, MathF.Abs(expected[channel] - drawn[channel]));
            worst = MathF.Max(worst, error);
            if (error > 4) apart++;
            if (Math.Abs(drawn[0] - before[0]) > 5) reflecting++;
        }
        Console.WriteLine($"GROUND MIRROR {width}x{height} fog={foggy}: floor={floor}; reflecting={reflecting}; apart={apart}; worst={worst:0.0}");
        Assert.IsGreaterThan(5000, floor);
        Assert.IsGreaterThan(1000, reflecting);
        // Rounding may take a ray past the edge of a thing that the reference meets.
        Assert.IsLessThanOrEqualTo(floor / 200, apart);

        // Shade in corners darkens the light of the ground itself. The reflection comes on top of it.
        scene = scene with { AmbientOcclusion = new(1.5f, 1) };
        var shaded = Render(rain with { Light = Vector3.Zero });
        var lit = Render(rain with { GroundReflections = true });
        var darkened = 0;
        for (var index = 0; index < depth.Length; index++)
        {
            if (share[index] <= .05f) continue;
            var (x, y) = (index % width, index / width);
            var own = shaded.ColorAt(x, y);
            var all = lit.ColorAt(x, y);
            if (mirrored.ColorAt(x, y)[0] - all[0] > 3) darkened++;
            for (var channel = 0; channel < 3; channel++) Assert.IsGreaterThanOrEqualTo(own[channel] - 1, all[channel]);
        }
        Assert.IsGreaterThan(100, darkened);

        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }

        OffscreenFrame Render(RenderRain value) => GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Rain = value }));

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.GroundMirror, out _));
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeWetGroundReflectsBelowTheClouds()
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, attachProps: true, naturalProfile: true, foregroundPreview: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16), preparedGroundFog: GroundFogFootprint,
            sceneColor: new(1), distantRange: 400, groundToHorizon: true);
        var sky = LayeredForegroundSky(run.NaturalSky(rise: .1f));
        var camera = run.NaturalCamera(rise: .1f) with { Sky = sky, TerrainGrain = true, Sunlight = new(sky.SunDirection, new(.8f), new(.2f)) };
        var rain = NaturalRain(camera, 0) with { GroundWet = 1 };
        var plain = await Draw(rain, hidden: false);
        var mirrored = await Draw(rain with { GroundReflections = true }, hidden: false);
        // The same image, whether the composite owns the opaque world or keeps a replayed one.
        var replayed = await Draw(rain with { GroundReflections = true }, hidden: true);
        int changed = 0, different = 0;
        for (var y = 0; y < plain.Height; y++)
        for (var x = 0; x < plain.Width; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), mirrored.DepthAt(x, y));
            Assert.AreEqual(plain.ColorAt(x, y)[3], mirrored.ColorAt(x, y)[3]);
            if (Changed(plain, mirrored, x, y)) changed++;
            if (Changed(mirrored, replayed, x, y)) different++;
        }
        Console.WriteLine($"GROUND MIRROR below clouds: changed={changed}; different with a kept world={different}");
        Assert.IsGreaterThan(plain.Width * plain.Height / 200, changed);
        Assert.AreEqual(0, different);

        async Task<OffscreenFrame> Draw(RenderRain value, bool hidden)
        {
            run.Gpu.DrawsHiddenWorldForTests = hidden;
            var frame = await run.Draw(camera with { Rain = value });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus);
            return frame.Pixels;
        }
    }
}

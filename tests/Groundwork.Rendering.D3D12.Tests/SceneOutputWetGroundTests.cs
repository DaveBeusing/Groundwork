using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Core;
using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputWetGroundTests
{
    private static RenderRain Rain(float top) => new(0, Vector3.UnitX, Vector3.UnitY, new(0, 0, 2), 0,
        new(.5f), new(-12, -12, Enumerable.Repeat(top, RenderRainGround.Columns).ToArray())) { GroundWet = 1 };
    private static Matrix4x4 View(Vector3 eye) => Matrix4x4.CreateLookTo(eye, -Vector3.UnitZ, Vector3.UnitY);

    private static float Weight(in RenderRain rain, Vector3 local, Vector3 normal, Vector3 eye) =>
        WetGround.Prepare(rain, View(eye)).Weight(SnowGroundConstants.Prepare(rain, View(eye)), rain.Ground, local, normal);

    [TestMethod]
    public void WetGroundRequiresExplicitFiniteOptIn()
    {
        var rain = Rain(0);
        foreach (var invalid in new[] { -.01f, 1.01f, float.NaN, float.PositiveInfinity })
            Assert.IsFalse((rain with { GroundWet = invalid }).IsValid);
        foreach (var value in new[] { 0f, .5f, 1f })
            Assert.IsTrue((rain with { GroundWet = value }).IsValid);
        Assert.AreEqual(0, new RenderRain().GroundWet);
        // The shader reads both after the snow constants and the map, within one block of 1,280 bytes.
        Assert.AreEqual(32, Unsafe.SizeOf<WetGround>());
        Assert.AreEqual(1216, Unsafe.SizeOf<SnowGroundConstants>() + RenderRainGround.Columns * sizeof(ushort));
    }

    [TestMethod]
    public void OnlyExposedGroundGetsWet()
    {
        var eye = new Vector3(0, 2, 0);
        Assert.AreEqual(1, Weight(Rain(0), default, Vector3.UnitY, eye), 1e-5f);
        Assert.AreEqual(1, Weight(Rain(float.NegativeInfinity), default, Vector3.UnitY, eye), 1e-5f);
        Assert.AreEqual(1, Weight(Rain(0), new(0, 1, 0), Vector3.UnitY, eye), 1e-5f, "Ground above the measured top is exposed.");
        Assert.AreEqual(0, Weight(Rain(0), new(0, -3, 0), Vector3.UnitY, eye), "A roof keeps the ground dry.");
        Assert.AreEqual(0, Weight(Rain(float.NaN), default, Vector3.UnitY, eye), "An unknown column stays dry.");
        Assert.AreEqual(0, Weight(Rain(0), default, -Vector3.UnitY, eye));
        Assert.AreEqual(0, Weight(Rain(0), default, Vector3.Zero, eye));
        Assert.AreEqual(0, Weight(Rain(0) with { GroundWet = 0 }, default, Vector3.UnitY, eye));
        // The top of a column on a slope of 45 degrees lies up to 1.4 m above its lowest corner.
        Assert.AreEqual(1, Weight(Rain(0), new(0, -1.4f, 0), Vector3.Normalize(new(1, 1, 0)), eye), 1e-5f);
        // The edge of the map blends into ground that the map does not know.
        Assert.AreEqual(.5f, Weight(Rain(float.NaN), new(-11, 0, 0), Vector3.UnitY, eye), 1e-5f);
        Assert.AreEqual(1, Weight(Rain(float.NaN), new(-12, 0, 0), Vector3.UnitY, eye), 1e-5f);
        Assert.AreEqual(1, Weight(Rain(float.NaN), new(-40, 0, 0), Vector3.UnitY, eye), 1e-5f);
    }

    [TestMethod]
    public void TheSamePointStaysAsWetWhenTheRenderOriginMoves()
    {
        var rain = Rain(0);
        var eye = new Vector3(3, 5, -2);
        var point = new Vector3(3, 2.3f, -2);
        var shift = new Vector3(1024, -512, 2048);
        var wet = Weight(rain, point, Vector3.UnitY, eye);
        Assert.IsTrue(wet is > .1f and < .9f);
        Assert.AreEqual(wet, Weight(rain, point - shift, Vector3.UnitY, eye - shift), 2e-3f);
    }

    [TestMethod]
    public void WetGroundIsDarkFromAboveAndReflectsAtAFlatAngle()
    {
        Assert.AreEqual(new Vector3(.3f), WetGround.Color(new(.3f), 0));
        Assert.IsLessThan(.7f * .1f, WetGround.Color(new(.1f), 1).X);
        Assert.AreEqual(1, WetGround.Color(Vector3.One, 1).X, 1e-5f);

        var wet = new WetGround(new(0, 2, 0, 1), new(.5f, .5f, .5f, 0));
        foreach (var puddle in new[] { 0f, 1f })
        {
            var above = Lit(default, puddle, Vector3.Zero);
            var flat = Lit(new(40, 0, 0), puddle, Vector3.Zero);
            Assert.IsLessThan(.1f, above, "From above the ground stays dark.");
            Assert.IsGreaterThan(3 * .05f, flat, "At a flat angle the sky outshines the ground.");
        }
        Assert.IsGreaterThan(1.2f * Lit(new(40, 0, 0), 0, Vector3.Zero), Lit(new(40, 0, 0), 1, Vector3.Zero), "A puddle mirrors more than earth.");
        // The sun appears where the eye sees it in a mirror, and nowhere else in a puddle.
        Assert.IsGreaterThan(.5f, Lit(new(2, 0, 0), 1, Vector3.One) - Lit(new(2, 0, 0), 1, Vector3.Zero));
        Assert.IsLessThan(.01f, Lit(new(-2, 0, 0), 1, Vector3.One) - Lit(new(-2, 0, 0), 1, Vector3.Zero));

        float Lit(Vector3 local, float puddle, Vector3 direct) => wet.Light(new(.05f), local, Vector3.UnitY, Vector3.UnitY, puddle, 1,
            Vector3.Normalize(new(1, 1, 0)), direct).X;
    }

    [TestMethod]
    public void PuddlesStandOnlyInHollowsOfFlatWetGround()
    {
        Assert.AreEqual(1, WetGround.Puddle(-.4f, 1, 1), 1e-5f);
        Assert.AreEqual(0, WetGround.Puddle(0, 1, 1));
        Assert.AreEqual(0, WetGround.Puddle(.4f, 1, 1));
        Assert.AreEqual(0, WetGround.Puddle(-.4f, .98f, 1), "Water runs off a slope of 11 degrees.");
        Assert.AreEqual(0, WetGround.Puddle(-.4f, 1, .3f), "Damp ground has no puddles.");
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSceneOutputWetGroundChangesOnlyExposedTerrain(bool pbr)
    {
        const int width = 128, height = 80;
        using var gpu = SnowGroundDevice(0xff303030, sceneColor: true, warp: true);
        // The sun stands aside, so its glint stays out of the picture.
        var scene = SceneOutputScene() with { Fog = null, Sunlight = new(Vector3.Normalize(new(0, 1.7f, 1)), new(.8f), new(.2f)),
            TerrainMaterial = pbr ? new PbrMaterialDescriptor(new(.15f), 0, .8f, 1, Vector3.Zero, 1) : null };
        ulong sequence = 0;
        // Strength zero: the rain is over and the ground still dries.
        var wet = SnowGroundRain(-4) with { Strength = 0, Snow = 0, GroundSnow = 0, GroundWet = 1 };
        var dry = Render(wet with { GroundWet = 0 });
        AssertSameImage(Render(null), dry);
        var image = Render(wet);
        if (pbr)
            AssertSameImage(dry, image);
        else
        {
            var changed = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.AreEqual(dry.DepthAt(x, y), image.DepthAt(x, y));
                if (!Changed(dry, image, x, y)) continue;
                changed++;
                Assert.IsLessThan(width / 2, x, "Downward terrain changed.");
                Assert.IsLessThan(dry.ColorAt(x, y)[0], image.ColorAt(x, y)[0], "From above wet ground is darker.");
            }
            Assert.IsGreaterThan(300, changed);
            AssertSameImage(image, Render(SnowGroundRain(float.NegativeInfinity) with { Strength = 0, Snow = 0, GroundSnow = 0, GroundWet = 1 }));
        }
        foreach (var top in new[] { float.NaN, 0f })
            AssertSameImage(dry, Render(SnowGroundRain(top) with { Strength = 0, Snow = 0, GroundSnow = 0, GroundWet = 1 }));
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderRain? rain) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Rain = rain }));
    }

    [TestMethod]
    public void WarpSceneOutputWetGroundMatchesTheReference()
    {
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: FlatWall(origin, uint.MaxValue),
            sceneColorOutput: new(1, SmoothEdges: false));
        ulong sequence = 0;
        var toLight = Vector3.Normalize(new(0, 1, .25f));
        foreach (var direct in new[] { 0f, .4f })
        foreach (var height in new[] { .5f, 2f, 6f })
        foreach (var amount in new[] { .4f, 1f })
        {
            // The middle of the image looks at the ground 6 m ahead, inside the map.
            var eye = new Vector3(.3f, 0, height);
            var target = new Vector3(.3f, 6, 0);
            var sun = new RenderSunlight(toLight, new(direct), new(.3f));
            var camera = new VolumeCamera(new(1, 1, origin), new(eye.X, eye.Y, eye.Z), Vector3.Normalize(target - eye), Vector3.UnitZ,
                .65f, .1f, 1000, new(.2f, .3f, .4f, 1), Vector4.Zero) { Sunlight = sun };
            var rain = new RenderRain(0, Vector3.UnitX, Vector3.UnitZ, new(0, 0, height), 0, new(.25f, .3f, .35f), RainGround((_, _) => 0))
                { GroundWet = amount };
            var wet = WetGround.Prepare(rain, Matrix4x4.CreateLookTo(eye, camera.Forward, camera.Up));
            var tint = new Vector3(.2f, .3f, .4f);
            var ground = WetGround.Color(tint, amount) * (sun.Ambient + sun.Direct * toLight.Z);
            var expected = wet.Light(ground, target, Vector3.UnitZ, Vector3.UnitZ, 0, amount, toLight, sun.Direct);
            // Dry ground with the expected light goes through the same output as the wet ground.
            // A tint ends at one and the glint of a low sun does not, so the ambient light takes the rest.
            var scale = MathF.Max(1, MathF.Max(expected.X, MathF.Max(expected.Y, expected.Z)));
            var reference = Read(camera with { Tint = new(expected / scale, 1), Sunlight = new(Vector3.UnitZ, Vector3.Zero, new(scale)) });
            var image = Read(camera with { Rain = rain });
            var dry = Read(camera);
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(reference.ColorAt(80, 48)[channel], (double)image.ColorAt(80, 48)[channel], 2,
                    $"Channel {channel} at {height} m, wet {amount}, sun {direct}.");
            Assert.IsTrue(Changed(dry, image, 80, 48));
        }
        Assert.IsNull(gpu.CaptureDred());
        CloseFilteringDevice(gpu);

        OffscreenFrame Read(VolumeCamera camera)
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, ++sequence, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }
    }

    [TestMethod]
    public void WarpSceneOutputWetGroundPuddlesFollowTheFineStructure()
    {
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: FlatWall(origin, 0xff404040),
            sceneColorOutput: new(1, SmoothEdges: false));
        ulong sequence = 0;
        // Puddles reflect a bright sky at a flat angle, so they stand out against the ground.
        var damp = Read(origin, .3f);
        var soaked = Read(origin, 1);
        int puddles = 0, ground = 0;
        for (var y = 0; y < 96; y++)
        for (var x = 0; x < 160; x++)
        {
            if (soaked.DepthAt(x, y) >= 1) continue;
            ground++;
            if (soaked.ColorAt(x, y)[1] > damp.ColorAt(x, y)[1] + 40) puddles++;
        }
        Console.WriteLine($"Puddles cover {puddles} of {ground} pixels.");
        Assert.IsGreaterThan(160 * 96 * 9 / 10, ground);
        Assert.IsTrue(puddles > ground / 50 && puddles < ground / 2, $"Puddles cover {puddles} of {ground} pixels.");

        Assert.IsTrue(origin.TryRebase(new PlanetVector(-300, 500, 40), out var shifted));
        var old = gpu.ActiveMeshGeometry;
        gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(FlatWall(shifted, 0xff404040));
        old?.Dispose();
        var moved = Read(shifted, 1);
        double difference = 0;
        for (var y = 0; y < 96; y++)
        for (var x = 0; x < 160; x++)
            difference += Math.Abs(soaked.ColorAt(x, y)[1] - moved.ColorAt(x, y)[1]);
        Assert.IsLessThan(1.0, difference / (96 * 160), "Puddles moved with the origin.");
        Assert.IsNull(gpu.CaptureDred());
        CloseFilteringDevice(gpu);

        OffscreenFrame Read(PlanetLocalFrame local, float wet)
        {
            var camera = new VolumeCamera(new(1, 1, local), new(.3, 0, 3), Vector3.Normalize(new(0, 1, -.45f)), Vector3.UnitZ,
                .65f, .1f, 1000, Vector4.One, Vector4.Zero)
            {
                Sunlight = new(Vector3.Normalize(new(1, 0, 1)), new(.2f), new(.2f)), TerrainGrain = true,
                Rain = new(0, Vector3.UnitX, Vector3.UnitZ, new(0, 0, 3), 0, new(4), RainGround((_, _) => 0)) { GroundWet = wet },
            };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, ++sequence, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }
    }
}

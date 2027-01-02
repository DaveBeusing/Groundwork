using System.Collections.Immutable;
using System.Numerics;
using Groundwork.Core;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    /// <summary>The picture must show the sum over all lamps, computed on the CPU for each pixel, on every route of terrain
    /// without a material.</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void WarpLampsOnTerrainFollowTheSumOverAllLamps(bool shadows, bool grain)
    {
        const int width = 160, height = 96;
        var origin = PlanetLocalFrame.Create(default);
        var diagnostics = new ResourceDiagnostics();
        // Without opacity the grain keeps its route and leaves the wall flat.
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: FlatWall(origin, grain ? 0x00ffffffu : uint.MaxValue), resourceDiagnostics: diagnostics);
        ulong sequence = 0;
        var camera = GrainCamera(origin, 2.5, grain) with { TerrainShadows = shadows };
        camera = camera with { Sunlight = camera.Sunlight!.Value with { Direct = default, Ambient = new(0.05f) } };

        var dark = Read(camera);
        Assert.AreEqual(0, Snapshot().GetBalance(D3D12ResourceOwner.SceneColor).Live, "A picture without lamps allocated their buffer.");
        AssertPropUvSamePixels(dark, Read(camera with { Lamps = [] }));

        var random = new Random(624);
        foreach (var count in new[] { 60, 400 })
        {
            ImmutableArray<RenderLamp> lamps = [.. Enumerable.Range(0, count).Select(index => Lamp(random, index, count))];
            var picture = Read(camera with { Lamps = lamps });
            var eye = new Vector3(0.3f, 0.2f, 4);
            var grid = new RenderLampGrid();
            grid.Build(lamps.AsSpan(), Matrix4x4.CreateLookTo(eye, -Vector3.UnitZ, Vector3.UnitY) *
                Matrix4x4.CreatePerspectiveFieldOfView(0.65f, (float)width / height, 0.1f, 1000), eye, width, height);
            Assert.AreEqual(Math.Max(0, count - RenderScene.MaximumVisibleLamps) > 0, grid.Dropped > 0);
            Assert.AreEqual((grid.Count, grid.Dropped), (Snapshot().Lamps, Snapshot().DroppedLamps));
            var half = MathF.Tan(0.325f) * eye.Z;
            int lit = 0, white = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var place = new Vector3(eye.X + ((x + 0.5f) * 2 / width - 1) * half * width / height,
                    eye.Y + (1 - (y + 0.5f) * 2 / height) * half, 0);
                var light = grid.LightOfAll(place, Vector3.UnitZ);
                for (var channel = 0; channel < 3; channel++)
                {
                    var expected = Math.Min(255, 255 * 0.5 * (0.05 + light[channel]));
                    Assert.AreEqual(expected, picture.ColorAt(x, y)[channel], 1.5, $"{count} lamps, pixel {x}, {y}, channel {channel}");
                    lit += expected > 12 ? 1 : 0;
                    white += expected == 255 ? 1 : 0;
                }
            }
            Console.WriteLine($"LAMPS {count}: kept={grid.Count}; dropped={grid.Dropped}; lit={lit}; white={white}");
            Assert.IsGreaterThan(width * height, lit, "Most of the wall must be lit.");
            Assert.IsLessThan(width * height, white, "Most of the light must stay measurable.");
        }

        // A lamp that the image cannot show, and the end of all lamps, give back the first picture.
        AssertPropUvSamePixels(dark, Read(camera with { Lamps = [new(new(0, 0, 50), new(100), 20)] }));
        Assert.AreEqual(0, Snapshot().Lamps);
        AssertPropUvSamePixels(dark, Read(camera));
        CloseFilteringDevice(gpu);

        static RenderLamp Lamp(Random random, int index, int count)
        {
            var place = new Vector3(Between(random, -1.8f, 2.4f), Between(random, -1, 1.4f), Between(random, 0.1f, 1.2f));
            var color = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * (12f / count);
            var lamp = new RenderLamp(place, color, Between(random, 0.5f, 3));
            var direction = Vector3.Normalize(new(Between(random, -0.5f, 0.5f), Between(random, -0.5f, 0.5f), -1));
            return index % 2 == 0 ? lamp : lamp with { Direction = direction, ConeDegrees = 120, InnerConeDegrees = Between(random, 0, 110) };
        }

        static float Between(Random random, float from, float to) => from + (to - from) * random.NextSingle();

        D3D12ResourceSnapshot Snapshot()
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            return snapshot;
        }

        OffscreenFrame Read(VolumeCamera sample)
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(sample, ++sequence, out var frame));
            return GpuDevice.RenderOffscreen(gpu, width, height, frame);
        }
    }

    /// <summary>Props without a material have no normals, so the drawn triangle turns to the eye.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpLampsOnPropsWithoutAMaterialLightTheSideOfTheEye(bool sunlight)
    {
        using var fixture = new PropUvFixture(warp: true);
        // The prop is a square of 2 m, 5 m before the eye, in half gray.
        var lamp = new RenderLamp(new(0.4f, 0.3f, -4), new(0.9f, 0.6f, 0.3f), 4);
        var dark = Read([]);
        var picture = Read([lamp]);
        var grid = new RenderLampGrid();
        grid.Build([lamp], Matrix4x4.CreatePerspectiveFieldOfView(0.8f, 1, 0.1f, 100), default, 64, 64);
        for (var y = 22; y < 42; y++)
        for (var x = 22; x < 42; x++)
        {
            var half = MathF.Tan(0.4f) * 5;
            var light = grid.LightOfAll(new(((x + 0.5f) / 32 - 1) * half, (1 - (y + 0.5f) / 32) * half, -5), Vector3.UnitZ);
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(128 * 0.5 * ((sunlight ? 0.15 : 1) + light[channel]), picture.ColorAt(x, y)[channel], 1.5, $"Pixel {x}, {y}");
        }
        AssertPropUvSamePixels(dark, Read([lamp with { Position = new(0.4f, 0.3f, -6) }]));

        OffscreenFrame Read(ImmutableArray<RenderLamp> lamps) => fixture.DrawLit(null, camera => camera with
        {
            Tint = new(0.5f, 0.5f, 0.5f, 1), TerrainShadows = false, Lamps = lamps, PropSunlight = sunlight,
            Sunlight = sunlight ? new(-Vector3.UnitZ, new(0.8f), new(0.15f)) : null,
        });
    }

    /// <summary>Props that receive the shadow of the sun have pipelines of their own. A lamp lights them the same, in the shadow
    /// and beside it.</summary>
    [TestMethod]
    public void WarpLampsLightPropsThatReceiveShadows()
    {
        using var fixture = ShadowReceiver(default);
        var lamp = new RenderLamp(new(-0.4f, 0.3f, -4), new(0.1f, 0.06f, 0.03f), 4);
        var grid = new RenderLampGrid();
        grid.Build([lamp], Matrix4x4.CreatePerspectiveFieldOfView(0.8f, 1, 0.1f, 100), default, 64, 64);
        var picture = fixture.DrawLit(null, camera => View(camera, far: false) with { PropReceiveShadows = true, Lamps = [lamp] });
        foreach (var (left, right, sun) in new[] { (19, 24, .8 * .8944), (28, 36, 0) })
        for (var y = 30; y < 35; y++)
        for (var x = left; x < right; x++)
        {
            var half = MathF.Tan(0.4f) * 5;
            var light = grid.LightOfAll(new(((x + 0.5f) / 32 - 1) * half, (1 - (y + 0.5f) / 32) * half, -5), Vector3.UnitZ);
            Assert.IsGreaterThan(0.01f, light.X);
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(Math.Min(255, 255 * (.15 + sun + light[channel])), picture.ColorAt(x, y)[channel], 2.0, $"Pixel {x}, {y}");
        }
    }

    /// <summary>A material must answer a lamp as it answers the sun from the same side with the same strength.</summary>
    [TestMethod]
    [DataRow("prop")]
    [DataRow("terrain")]
    [DataRow("terrain preview")]
    [DataRow("mapped terrain")]
    [DataRow("mapped terrain preview")]
    [DataRow("filtered terrain")]
    public void WarpLampsOnMaterialsFollowTheSun(string ground)
    {
        var preview = ground.EndsWith("preview", StringComparison.Ordinal) || ground == "filtered terrain";
        var material = new PbrMaterialDescriptor(new(0.7f, 0.45f, 0.3f), 0.4f, 0.5f, 1, Vector3.Zero, 1);
        // The sun stands between the eye and the mirror direction, so the glint takes part.
        var sun = new RenderSunlight(Vector3.Normalize(new(0.25f, 0.15f, 1)), new(1.2f, 1, 0.8f), new(0.1f));
        if (ground == "prop")
        {
            using var fixture = new PropUvFixture(warp: true);
            fixture.Publish(material);
            Compare(new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 0.8f, 0.1f, 100), sun, (light, lamps) =>
                fixture.DrawLit(fixture.Capture(), camera => camera with { TerrainShadows = false, Sunlight = light, Lamps = lamps }));
            return;
        }

        var mapped = !ground.StartsWith("terrain", StringComparison.Ordinal);
        var origin = PlanetLocalFrame.Create(default);
        var (region, scene) = mapped ? AxisSamplingInput(Vector3.UnitZ) : (FlatWall(origin, uint.MaxValue), default);
        if (mapped)
            sun = sun with { Direction = scene.Sunlight!.Value.Direction };
        else
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(GrainCamera(origin, 2, false) with { TerrainMaterial = material }, 1, out var frame));
            scene = frame.Scene!.Value;
        }
        var filtered = ground == "filtered terrain";
        using var gpu = FilteringDevice(region, filtered, preview);
        if (mapped)
            BindFilteringMaps(gpu, CookFilterMap(TextureColorSpace.Srgb, TextureSemantic.Color, static (_, _) => Pixel(190, 150, 120)), null, filtered);
        ulong sequence = 0;
        Compare(scene, sun, (light, lamps) => GpuDevice.RenderOffscreen(gpu, 64, 64,
            new(++sequence, Vector4.Zero, scene with { ShadowOrigin = null, Fog = null, Sunlight = light, Lamps = lamps })));
        CloseFilteringDevice(gpu);

        static void Compare(RenderScene scene, RenderSunlight sun, Func<RenderSunlight, ImmutableArray<RenderLamp>, OffscreenFrame> draw)
        {
            const float away = 20;
            var expected = draw(sun, []);
            Assert.IsTrue(Matrix4x4.Invert(scene.View * Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, 1,
                scene.NearPlane, scene.FarPlane), out var inverse));
            Assert.IsLessThan(1f, expected.DepthAt(32, 32));
            var clip = Vector4.Transform(new Vector4(1f / 64, -1f / 64, expected.DepthAt(32, 32), 1), inverse);
            var place = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
            var night = sun with { Direct = default };
            var dark = draw(night, []);
            var actual = draw(night, [new(place + sun.Direction * away, sun.Direct * (away * away), RenderLamp.MaximumRangeMeters)]);
            Console.WriteLine($"SUN {string.Join(',', expected.ColorAt(32, 32).ToArray())}; LAMP {string.Join(',', actual.ColorAt(32, 32).ToArray())}; " +
                $"DARK {string.Join(',', dark.ColorAt(32, 32).ToArray())}");
            for (var channel = 0; channel < 3; channel++)
            {
                Assert.AreEqual((double)expected.ColorAt(32, 32)[channel], actual.ColorAt(32, 32)[channel], 1.5);
                Assert.IsGreaterThan(dark.ColorAt(32, 32)[channel] + 10, (int)actual.ColorAt(32, 32)[channel]);
            }
        }
    }
}

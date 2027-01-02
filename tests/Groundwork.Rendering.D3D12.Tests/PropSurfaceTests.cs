using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const int SurfaceForTests = GroundTextureSet.Count, LeavesForTests = GroundTextureSet.Count + 1;

    [TestMethod]
    [DataRow(1f, false, false)]
    [DataRow(-1f, false, false)]
    [DataRow(1f, true, false)]
    [DataRow(1f, true, true)]
    [DataRow(1f, false, true)]
    public void WarpPropSurfacesShowColorAndSlopeOfTheirTexture(float handedness, bool shadows, bool sky)
    {
        Vector3 reflectance = new(.2f, .18f, .12f);
        using var f = SurfaceProp(0xff808080, handedness, default, SurfaceForTests);
        var plain = Draw(false);
        var textured = Draw(true);
        Assert.AreEqual(1, f.Props.ReadStatistics().Draws);
        // The normals lean by a tenth, which only the texture route reads.
        var surface = Vector3.Normalize(new(.1f, 0, 1));
        var tangent = Vector3.Normalize(Vector3.UnitX - surface * surface.X);
        var second = Vector3.Cross(surface, tangent) * handedness;
        var sun = new RenderSunlight(Vector3.Normalize(new(.5f, 0, 1)), new(.8f), new(.15f));
        foreach (var (x, y) in new[] { (24, 24), (40, 24), (24, 40), (40, 40) })
        {
            Assert.AreEqual(plain.DepthAt(x, y), textured.DepthAt(x, y), $"Depth at {x},{y}.");
            // The first half of each direction rises, the second falls. The rising half of the first is light.
            float left = x < 32 ? 100 / 127f : -100 / 127f, lower = y > 32 ? 100 / 127f : -100 / 127f;
            var normal = Vector3.Normalize(surface - .5f * (left * tangent + lower * second));
            var light = sky
                ? PropSkyLight.Evaluate(normal, 0, Vector3.UnitZ, PropSkyLight.GroundLight(Vector3.UnitZ, reflectance, sun), sun)
                : sun.Ambient + sun.Direct * Math.Max(0, Vector3.Dot(normal, sun.Direction));
            var color = 128 * light * (Vector3.One + left * new Vector3(.4f, .2f, .1f));
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(color[channel], textured.ColorAt(x, y)[channel], 2, $"Pixel {x},{y} channel {channel}.");
            Assert.AreEqual(255, (int)textured.ColorAt(x, y)[3]);
        }
        AssertPropUvSamePixels(plain, Draw(false));

        OffscreenFrame Draw(bool show) => f.DrawLit(null, camera => camera with
        {
            Position = new(0, 0, .5), PropSunlight = true, PropSurfaces = show, PropReceiveShadows = shadows,
            PropGroundReflectance = sky ? reflectance : null,
        });
    }

    [TestMethod]
    public void WarpPropSurfacesLeaveLeavesAndUnknownTexturesAlone()
    {
        // The set has one texture after the kinds of ground. The last number names none. An opacity of one half rounds to 128.
        // The normals of the corners lean far off the plane, so a picture that used them would differ.
        foreach (var (color, surface) in new[] { (0x00808080u, SurfaceForTests), (0x80808080u, SurfaceForTests), (0xff808080u, GroundTextureSet.MaximumTextures - 1) })
        {
            using var f = SurfaceProp(color, 1, default, surface, Vector3.Normalize(new(0, 1, 1)));
            AssertPropUvSamePixels(Draw(f, false), Draw(f, true));
        }

        static OffscreenFrame Draw(PropUvFixture f, bool show) =>
            f.DrawLit(null, camera => camera with { PropSunlight = true, PropSurfaces = show });
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void WarpPropSurfacesCutLeavesAndKeepTheNormalsOfTheCrown(bool shadows, bool sky)
    {
        Vector3 reflectance = new(.2f, .18f, .12f);
        using var f = SurfaceProp(0x00808080, 1, default, SurfaceForTests, leaves: LeavesForTests);
        var plain = Draw(false);
        var cut = Draw(true);
        var surface = Vector3.Normalize(new(.1f, 0, 1));
        var tangent = Vector3.Normalize(Vector3.UnitX - surface * surface.X);
        var second = Vector3.Cross(surface, tangent);
        var sun = new RenderSunlight(Vector3.Normalize(new(.5f, 0, 1)), new(.8f), new(.15f));
        foreach (var y in new[] { 24, 40 })
        {
            // The first quarter of the outline is empty, so the wall behind shows.
            Assert.AreNotEqual(plain.DepthAt(21, y), cut.DepthAt(21, y), $"Row {y} is not cut.");
            Assert.AreEqual(plain.DepthAt(21, 4), cut.DepthAt(21, y), 1e-3f, $"Row {y} does not show the wall.");
            foreach (var x in new[] { 28, 40 })
            {
                Assert.AreEqual(plain.DepthAt(x, y), cut.DepthAt(x, y), $"Depth at {x},{y}.");
                float left = x < 32 ? 100 / 127f : -100 / 127f, lower = y > 32 ? 100 / 127f : -100 / 127f;
                var normal = Vector3.Normalize(surface - .5f * (left * tangent + lower * second));
                var light = sky
                    ? PropSkyLight.Evaluate(normal, 1, Vector3.UnitZ, PropSkyLight.GroundLight(Vector3.UnitZ, reflectance, sun), sun)
                    : sun.Ambient + sun.Direct * Math.Max(0, Vector3.Dot(normal, sun.Direction));
                var color = 128 * light * (Vector3.One + left * new Vector3(.4f, .2f, .1f));
                for (var channel = 0; channel < 3; channel++)
                    Assert.AreEqual(color[channel], cut.ColorAt(x, y)[channel], 2, $"Pixel {x},{y} channel {channel}.");
            }
        }
        AssertPropUvSamePixels(plain, Draw(false));

        OffscreenFrame Draw(bool show) => f.DrawLit(null, camera => camera with
        {
            Position = new(0, 0, .5), PropSunlight = true, PropSurfaces = show, PropReceiveShadows = shadows,
            PropGroundReflectance = sky ? reflectance : null,
        });
    }

    [TestMethod]
    public void WarpPropSurfacesCutTheShadowOfLeaves()
    {
        using var f = SurfaceProp(0x00808080, 1, default, SurfaceForTests, leaves: LeavesForTests);
        Draw(false); // The first frame uploads the meshes, so the prop casts its shadow from the second one on.
        var whole = Draw(false);
        var cut = Draw(true);
        // The sun moves the shadow on the wall two metres to the left. Its first half metre is the empty quarter of the outline.
        Assert.IsLessThan(Wall(whole, 3) - 20, Wall(whole, 8), "The whole leaf casts no shadow.");
        Assert.AreEqual(Wall(whole, 3), Wall(cut, 8), 1, "The empty part of the outline casts a shadow.");
        Assert.AreEqual(Wall(whole, 14), Wall(cut, 14), 1, "The leaf casts no shadow.");
        // The map is reused between frames. The option must still reach it both ways.
        AssertPropUvSamePixels(whole, Draw(false));
        AssertPropUvSamePixels(cut, Draw(true));

        static int Wall(OffscreenFrame frame, int x) => frame.ColorAt(x, 32)[0];
        OffscreenFrame Draw(bool show) => f.DrawLit(null, camera => camera with { PropSunlight = true, PropSurfaces = show, PropShadows = true });
    }

    [TestMethod]
    public void WarpPropSurfacesCutTheLampShadowOfLeaves()
    {
        using var f = SurfaceProp(0x00808080, 1, default, SurfaceForTests, leaves: LeavesForTests);
        Draw(false); // The first frame uploads the meshes.
        var whole = Draw(false);
        var cut = Draw(true);
        // The lamp throws the square of 2 m on the wall from -4.2 to -0.2 m. The empty quarter of the outline ends at -3.2 m.
        // The pixels show the wall at -3.5 and -2.3 m, left of the leaf itself.
        Assert.IsLessThan(20, Wall(whole, 2), "The whole leaf casts no shadow.");
        Assert.IsGreaterThan(Wall(whole, 2) + 20, Wall(cut, 2), "The empty part of the outline casts a shadow.");
        Assert.AreEqual(Wall(whole, 12), Wall(cut, 12), 1, "The leaf casts no shadow.");
        Assert.IsLessThan(20, Wall(cut, 12));

        static int Wall(OffscreenFrame frame, int x) => frame.ColorAt(x, 32)[0];
        OffscreenFrame Draw(bool show) => f.DrawLit(null, camera => camera with
        {
            PropSunlight = true, PropSurfaces = show, Sunlight = LampNight,
            Lamps = [new(new(2.2f, 0, -1), new(60), 20) { CastsShadow = true }],
        });
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void WarpPropSurfacesStayWhileTheyFade(bool shadows, bool leaves)
    {
        using var f = SurfaceProp(leaves ? 0x00808080u : 0xff808080, 1, TimeFade, SurfaceForTests, leaves: leaves ? LeavesForTests : null);
        f.Gpu.PropFadeClockForTests = () => 0;
        Draw();
        f.Gpu.PropFadeClockForTests = () => Stopwatch.Frequency / 2;
        var half = Draw();
        f.Gpu.PropFadeClockForTests = () => 2 * Stopwatch.Frequency;
        var full = Draw();
        int shown = 0, hidden = 0;
        for (var y = 20; y < 44; y++)
        for (var x = 20; x < 44; x++)
        {
            if (half.DepthAt(x, y) != full.DepthAt(x, y)) { hidden++; continue; }
            shown++;
            Assert.AreEqual(full.ColorAt(x, y)[0], half.ColorAt(x, y)[0], 1, $"Pixel {x},{y}.");
        }
        Assert.IsGreaterThan(100, shown);
        Assert.IsGreaterThan(100, hidden);

        OffscreenFrame Draw() => f.DrawLit(null, camera => camera with { PropSunlight = true, PropSurfaces = true, PropReceiveShadows = shadows });
    }

    [TestMethod]
    public void PropSurfacesNeedAttributesAndATextureOfTheSet()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
        var attributes = PropUvAttributes(.25f, 1);
        var good = new D3D12PropAsset(new(1, 1, 2, 40, 20, 24), mesh, mesh) { NearAttributes = attributes, FarAttributes = attributes, Surface = 0 };
        var cells = Cells(good);
        Assert.IsTrue(cells.HasSurfaceAssets);
        Assert.IsFalse(cells.HasMaterialAssets, "A texture of the ground set needs no material.");
        // Leaves alone are enough.
        Assert.IsTrue(Cells(good with { Surface = null, LeafSurface = 7 }) is { HasLeafAssets: true, HasSurfaceAssets: true, HasMaterialAssets: false });
        foreach (var bad in new[] { good with { NearAttributes = null, FarAttributes = null }, good with { Surface = -1 },
            good with { LeafSurface = -1 }, good with { Surface = null, LeafSurface = GroundTextureSet.MaximumTextures },
            good with { Surface = GroundTextureSet.MaximumTextures }, good with { AlphaMaskRequired = true }, good with { Transparent = true } })
            Assert.ThrowsExactly<ArgumentException>(() => Cells(bad));

        Span<byte> packed = stackalloc byte[4 * GpuDevice.PropAttributeVertexStride];
        GpuDevice.WritePropVertexAttributes(PropUvAttributes(.25f, -1), packed, GpuDevice.PropTextureNumber(6, null));
        Assert.AreEqual(-7f, BinaryPrimitives.ReadSingleLittleEndian(packed[32..]));
        // Wood and leaves have their own numbers, and a texture that the set lacks counts as zero.
        Assert.AreEqual(7 + 16 * 8f, GpuDevice.PropTextureNumber(6, 7));
        Assert.AreEqual(16 * 8f, GpuDevice.PropTextureNumber(null, 7));

        static D3D12PropCells Cells(D3D12PropAsset asset) => new(new(1, 1, 1, 1, 2), 1, 42, 1, [asset]);
    }

    /// <summary>Opt-in GPU comparison of props without textures, with bark or stone, and with outlined leaves. See docs/architecture/prop-sunlight.md.</summary>
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void OptInPropSurfaceGpuScreenEmitsPairedSamples()
    {
        var adapter = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_SURFACE_SCREEN");
        if (string.IsNullOrEmpty(adapter)) Assert.Inconclusive("An explicit GPU measurement window and opt-in are required.");
        Assert.IsTrue(adapter is "Hardware" or "Warp", "The opt-in must be exactly Hardware or Warp.");
        var warp = adapter == "Warp";
        var frames = warp ? 8 : 1000;
        var (width, height) = warp ? (320, 180) : (1920, 1080);
        var textures = SurfaceTextures(true, warp ? 32 : 512);
        var rock = SurfaceScreenRock();
        // The same model in each row of a scene, so only the textures differ. Rock fills the image, which is the most that stone can cost.
        (string Name, bool Plants, bool Shown, bool Leaves, bool Windy)[] rows =
        [
            ("rock-plain", false, false, false, false), ("rock-stone", false, true, false, false),
            ("plants-plain", true, false, false, false), ("plants-bark", true, true, false, false), ("plants-leaves", true, true, true, false),
            ("plants-plain-wind", true, false, false, true), ("plants-bark-wind", true, true, false, true), ("plants-leaves-wind", true, true, true, true),
        ];
        for (var pair = 0; pair < (warp ? 1 : 5); pair++)
            foreach (var row in pair % 2 == 0 ? rows : rows.Reverse().ToArray())
            {
                var tree = row.Plants ? WindTexturedPlant : rock;
                var attributes = tree.Attributes();
                var props = new D3D12PropCells(new(64, 64, 512, 512, 2), 8, 42, 1,
                    [new(new(1, 1, 30, 400, 80, 90), tree.Mesh, tree.Mesh)
                    {
                        CastsShadow = true, NearWind = row.Plants ? tree.Weights : null, NearAttributes = attributes, FarAttributes = attributes,
                        Surface = SurfaceForTests, LeafSurface = row.Leaves ? LeavesForTests : null,
                    }]);
                // 64 cells with eight plants each, from 5 to 60 m, or one wall of rock.
                var keys = Enumerable.Range(0, row.Plants ? 64 : 1).Select(static i => new PropCellKey(i % 8, i / 8, 0)).ToArray();
                props.Publish(new(Guid.Parse("11111111-3333-5555-7777-999999999999"), 1, 1, 1), keys);
                foreach (var key in keys)
                {
                    Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
                    PropPlacement[] placements = row.Plants
                        ? [.. Enumerable.Range(0, 8).Select(i => new PropPlacement((uint)i, 0,
                            new((key.X - 3.5f + (i - 3.5f) / 8) * (1.4f + key.Y * 1.2f), -1.7f, i * -.8f),
                            Quaternion.CreateFromAxisAngle(Vector3.UnitY, i + key.X), 1, uint.MaxValue))]
                        : [new(0, 0, new(0, -8, -5), Quaternion.Identity, 1, uint.MaxValue)];
                    Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5 - key.Y * 7), placements));
                }
                var normal = PackedTerrainNormal.Encode(Vector3.UnitY);
                var ground = row.Plants ? -1.7f : -9;
                using var gpu = new GpuDevice(warp, region: new([new(RenderMesh.CreateWithTerrainNormals(
                    [new(-80, ground, 10), new(80, ground, 10), new(80, ground, -90), new(-80, ground, -90)], [0, 1, 2, 0, 2, 3], [],
                    [normal, normal, normal, normal]), Vector3.Zero)]), groundTextures: textures);
                gpu.PropStream = props;
                if (!warp) HoldStableClock(gpu);
                gpu.EnablePropMeasurements(1);
                List<double> propGpu = [], frameGpu = [];
                for (var i = 0; i < frames + 64; i++)
                {
                    var sequence = (ulong)i + 1;
                    var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(default));
                    gpu.PropTerrain = new(1, 1, view, default, 1, "props");
                    var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY, 1.2f, .1f, 500, Vector4.One, Vector4.Zero)
                    {
                        // The sun moves a little in every row, so that the shadow maps are drawn in every frame.
                        Sunlight = new(Vector3.Normalize(new(.6f, .5f + (i & 1) * .001f, .5f)), new(.8f), new(.2f)),
                        PropSunlight = true, TerrainShadows = true, PropShadows = true, PropSurfaces = row.Shown,
                        PropWind = row.Windy ? PropWindPlant.Storm with { Seconds = i / 60.0 } : null,
                    };
                    Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
                    var drawn = GpuDevice.RenderOffscreen(gpu, width, height, frame);
                    if (i == 64 && !row.Plants) Assert.IsLessThan(.9999f, drawn.DepthAt(width / 2, height / 8), "The rock must fill the image.");
                    while (gpu.TryCollectPropMeasurement(out var sample))
                    {
                        if (sample.Sequence <= 64 || sample.PropGpuMicroseconds is not { } prop || sample.FrameGpuMicroseconds is not { } whole) continue;
                        propGpu.Add(prop);
                        frameGpu.Add(whole);
                    }
                }
                Assert.IsGreaterThan(frames / 2, propGpu.Count);
                var statistics = props.ReadStatistics();
                Console.WriteLine("PROP SURFACE SCREEN " + JsonSerializer.Serialize(new
                {
                    pair, row = row.Name, adapter = gpu.Adapter.Description, width, height, samples = propGpu.Count, statistics.Draws,
                    statistics.Instances, statistics.ShadowDraws, statistics.ShadowInstances, propGpuUs = SurfacePercentiles(propGpu),
                    frameGpuUs = SurfacePercentiles(frameGpu),
                }));
            }

        static double[] SurfacePercentiles(List<double> values)
        {
            values.Sort();
            return [At(.5), At(.95), At(.99)];
            double At(double quantile) => values[(int)Math.Ceiling(quantile * values.Count) - 1];
        }
    }

    // A wall of 32 x 16 m. Each square of one metre shows the whole texture.
    private static PropWindPlant.Plant SurfaceScreenRock()
    {
        List<Vector3> positions = [];
        for (var x = -16; x < 16; x++)
            for (var y = 0; y < 16; y++)
                positions.AddRange([new(x, y, 0), new(x + 1, y, 0), new(x, y + 1, 0), new(x + 1, y + 1, 0), new(x, y + 1, 0), new(x + 1, y, 0)]);
        return new(RenderMesh.Create([.. positions], [.. Enumerable.Range(0, positions.Count).Select(i => (uint)i)],
            [.. positions.Select(_ => 0xff808080)]), new PropWindVertex[positions.Count]);
    }

    // A square of 2 m stands 5 m in front of the origin, and a wall behind it.
    private static PropUvFixture SurfaceProp(uint color, float handedness, D3D12PropFade fade, int surface, Vector3? normal = null, int? leaves = null,
        D3D12DeviceSession? session = null, D3D12PipelineTrace? trace = null, GroundTextureSet? textures = null) => new(true, debug: session is not null,
        sceneColorOutput: session is null ? null : new(), session: session, trace: trace, volumeForeground: session is not null,
        terrain: new([new(PropShadowQuad(new(0, 0, -9), new(20, 0, 0), new(0, 20, 0)), Vector3.Zero)]),
        groundTextures: textures ?? SurfaceTextures(leaves is not null),
        cells: world =>
        {
            var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3], [color, color, color, color]);
            var attributes = PropUvAttributes([new(0, 0), new(1, 0), new(1, 1), new(0, 1)], handedness, normal ?? Vector3.Normalize(new(.1f, 0, 1)));
            var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
                [new(new(1, 1, 2, 40, 20, 24), mesh, mesh) { NearAttributes = attributes, FarAttributes = attributes, Surface = surface, LeafSurface = leaves, CastsShadow = true }], fade);
            props.Publish(new(world, 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
                [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
            return props;
        });

    // Six even kinds, then one texture whose first half rises and is light, in each direction.
    // The set for leaves ends with the same texture, whose first quarter is empty.
    private static GroundTextureSet SurfaceTextures(bool leaves, int size = 32)
    {
        var mips = BitOperations.Log2((uint)size) + 1;
        var even = new GroundTexture(Cook(0), Vector3.Zero, 0, 0, 128);
        var surface = new GroundTexture(Cook(100), new(.4f, .2f, .1f), .5f, 0, 128);
        GroundTexture[] textures = [even, even, even, even, even, even, surface];
        return new(leaves ? [.. textures, surface with { Texture = Cook(100, 0), Cutout = true }] : textures);

        CookedTexture Cook(int strength, byte empty = 128)
        {
            var source = new byte[18 + size * size * 4];
            (source[2], source[16], source[17]) = (2, 32, 0x28);
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(12), (ushort)size);
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(14), (ushort)size);
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var first = (byte)(x < size / 2 ? 128 + strength : 128 - strength);
                var second = (byte)(y < size / 2 ? 128 + strength : 128 - strength);
                // Blue, green, red, alpha.
                new[] { first, second, first, x < size / 4 ? empty : empty == 128 ? (byte)128 : (byte)255 }.CopyTo(source, 18 + (y * size + x) * 4);
            }
            Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source, new(TextureColorSpace.Linear, TextureSemantic.Data, mips),
                new(source.Length, 2 * source.Length, 2 * source.Length, size, mips), out var texture));
            return texture!;
        }
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using Groundwork.Rendering.Textures;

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
    [DataRow(false)]
    [DataRow(true)]
    public void WarpPropSurfacesTakePlanetLightOnTheSlopeOfTheirTexture(bool sky)
    {
        using var f = SurfaceProp(0xff808080, 1, default, SurfaceForTests);
        var planet = LightFromBehindTheEye();
        var sun = new RenderSunlight(Vector3.Normalize(new(.5f, 0, 1)), new(.1f), new(.05f));
        var dark = Draw(null);
        var lit = Draw(planet);
        var surface = Vector3.Normalize(new(.1f, 0, 1));
        var tangent = Vector3.Normalize(Vector3.UnitX - surface * surface.X);
        var second = Vector3.Cross(surface, tangent);
        foreach (var (x, y) in new[] { (24, 24), (40, 24), (24, 40), (40, 40) })
        {
            float left = x < 32 ? 100 / 127f : -100 / 127f, lower = y > 32 ? 100 / 127f : -100 / 127f;
            var normal = Vector3.Normalize(surface - .5f * (left * tangent + lower * second));
            var added = 128 * planet.On(normal) * (Vector3.One + left * new Vector3(.4f, .2f, .1f));
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(Math.Min(255, dark.ColorAt(x, y)[channel] + added[channel]), lit.ColorAt(x, y)[channel], 2, $"Pixel {x},{y} channel {channel}.");
        }

        OffscreenFrame Draw(RenderPlanetLight? light) => f.DrawLit(null, camera => camera with
        {
            Position = new(0, 0, .5), Sunlight = sun, PropSunlight = true, PropSurfaces = true, PlanetLight = light,
            PropGroundReflectance = sky ? new Vector3(.2f) : null,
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
    private static GroundTextureSet SurfaceTextures(bool leaves)
    {
        const int size = 32;
        var even = new GroundTexture(Cook(0), Vector3.Zero, 0, 0, 128);
        var surface = new GroundTexture(Cook(100), new(.4f, .2f, .1f), .5f, 0, 128);
        GroundTexture[] textures = [even, even, even, even, even, even, surface];
        return new(leaves ? [.. textures, surface with { Texture = Cook(100, 0), Cutout = true }] : textures);

        static CookedTexture Cook(int strength, byte empty = 128)
        {
            var source = new byte[18 + size * size * 4];
            (source[2], source[16], source[17]) = (2, 32, 0x28);
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(12), size);
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(14), size);
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var first = (byte)(x < size / 2 ? 128 + strength : 128 - strength);
                var second = (byte)(y < size / 2 ? 128 + strength : 128 - strength);
                // Blue, green, red, alpha.
                new[] { first, second, first, x < size / 4 ? empty : empty == 128 ? (byte)128 : (byte)255 }.CopyTo(source, 18 + (y * size + x) * 4);
            }
            Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source, new(TextureColorSpace.Linear, TextureSemantic.Data, 6),
                new(source.Length, 2 * source.Length, 2 * source.Length, size, 6), out var texture));
            return texture!;
        }
    }
}

using System.Buffers.Binary;
using System.Numerics;
using Groundwork.Core;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpGroundTexturesFollowTheirKindsAndStayInPlace(bool shadows)
    {
        var origin = PlanetLocalFrame.Create(default);
        // Kind 0 has light and dark squares, kind 3 is half as strong, the others are even.
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: GroundWall(origin, GroundTextureSet.Plain), groundTextures: GroundSquares());
        var plain = Read(origin, 0);
        var (plainMean, plainSpread) = GroundStatistics(plain);
        Assert.IsLessThan(1, plainSpread, "Ground without a kind must stay plain.");

        var strong = Show(origin, GroundTextureSet.Blend(0, 1, 0));
        var (strongMean, strongSpread) = GroundStatistics(strong);
        Assert.IsGreaterThan(0.25 * plainMean, strongSpread, "The squares must be visible.");
        Assert.AreEqual(plainMean, strongMean, 0.1 * plainMean, "A texture must keep the brightness of the terrain.");
        Assert.AreEqual(255, (int)strong.ColorAt(80, 48)[3], "The kind reached the opacity of the scene.");
        Assert.AreEqual(0.5, GroundStatistics(Show(origin, GroundTextureSet.Blend(3, 4, 0))).Spread / strongSpread, 0.1,
            "Kind 3 must show its own texture.");
        Assert.IsLessThan(1, GroundStatistics(Show(origin, GroundTextureSet.Blend(0, 1, 1))).Spread, "Kind 1 is even.");
        var half = GroundStatistics(Show(origin, GroundTextureSet.Blend(0, 1, .5f))).Spread / strongSpread;
        Assert.IsTrue(half is > 0.2 and < 0.8, $"A half share gave {half} of the structure.");

        // The textures belong to the planet, not to the local origin or the period.
        foreach (var target in new[] { new PlanetVector(32, -16, 8), new PlanetVector(-300, 500, 40) })
        {
            Assert.IsTrue(origin.TryRebase(target, out var shifted));
            var moved = Show(shifted, GroundTextureSet.Blend(0, 1, 0));
            double difference = 0;
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 160; x++)
                    difference += Math.Abs(strong.ColorAt(x, y)[0] - moved.ColorAt(x, y)[0]);
            Assert.IsLessThan(1.5, difference / (96 * 160), $"The ground moved with the origin {target}.");
        }

        // From 900 m a pixel covers a whole texture.
        Show(origin, GroundTextureSet.Blend(0, 1, 0));
        var far = GroundStatistics(Read(origin, 900));
        Assert.IsLessThan(1.5, far.Spread, "Distant ground must not flicker.");
        Assert.AreEqual(plainMean, far.Mean, 0.04 * plainMean, "Distant ground must keep its color.");
        // Kind 2 has the same squares and a copy that is 16 times larger for such distances.
        Show(origin, GroundTextureSet.Blend(0, 1, 0));
        var single = GroundStatistics(Read(origin, 60)).Spread;
        Show(origin, GroundTextureSet.Blend(2, 1, 0));
        var larger = GroundStatistics(Read(origin, 60));
        Assert.IsGreaterThan(single + 0.15 * plainMean, larger.Spread, "The larger copy must stay visible.");
        Assert.AreEqual(plainMean, larger.Mean, 0.1 * plainMean, "The larger copy must keep the brightness of the terrain.");
        Assert.IsNull(gpu.CaptureDred());

        OffscreenFrame Show(PlanetLocalFrame local, byte kinds)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(GroundWall(local, kinds));
            old?.Dispose();
            return Read(local, 0);
        }

        OffscreenFrame Read(PlanetLocalFrame local, double distance) => ReadGround(gpu, local, distance, shadows);
    }

    [TestMethod]
    public void WarpGroundTexturesKeepTheBedsAndVeinsOfRock()
    {
        // ABGR. Orange stands for ore.
        const uint gray = 0x808080, orange = 0x205090;
        const int rock = 2, soil = 1;
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: GroundWall(origin, GroundTextureSet.Plain), groundTextures: GroundSquares());
        var (plain, changed) = Compare(rock, gray);
        Assert.IsGreaterThan(4, changed, "Beds and cracks must show on textured rock.");
        Assert.IsLessThan(0.02, Warmth(plain), "A texture alone keeps the color of this set.");
        Assert.AreEqual(0, Compare(soil, orange).Changed, "Only rock has beds and veins.");
        (plain, changed) = Compare(rock, orange);
        Assert.IsGreaterThan(4, changed, "Veins must show on textured rock.");
        Assert.IsGreaterThan(Warmth(plain) + 0.1, Warmth(Read(true)), "Strong colors must break up into veins.");
        Assert.IsNull(gpu.CaptureDred());

        // Mean difference that the structure of rock makes on one kind of ground.
        (OffscreenFrame Plain, double Changed) Compare(int kind, uint color)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(GroundWall(origin, GroundTextureSet.Blend(kind, 0, 0), color));
            old?.Dispose();
            var (without, with) = (Read(false), Read(true));
            double difference = 0;
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 160; x++)
                    difference += Math.Abs(without.ColorAt(x, y)[1] - with.ColorAt(x, y)[1]);
            return (without, difference / (96 * 160));
        }

        OffscreenFrame Read(bool beds)
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(GrainCamera(origin, 3, true) with
                { GroundTextures = true, TerrainRock = beds, Tint = Vector4.One }, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }

        // Spread of red against blue.
        static double Warmth(OffscreenFrame frame)
        {
            var values = new List<double>();
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 160; x++)
                {
                    var color = frame.ColorAt(x, y);
                    values.Add((color[0] - color[2]) / Math.Max(1.0, color[0] + color[2]));
                }
            var mean = values.Average();
            return Math.Sqrt(values.Average(value => (value - mean) * (value - mean)));
        }
    }

    [TestMethod]
    public void WarpGroundTexturesShowCliffsOnDistantRock()
    {
        const int rock = 2, soil = 1;
        PlanetVector wall = new(CliffRadius + 200, 0, 0);
        var origin = At(wall);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: Plane(origin, rock), groundTextures: GroundSquares());
        var (plain, cliffs) = (Read(origin, false), Read(origin, true));
        Assert.IsGreaterThan(3, Difference(plain, cliffs), "Textured rock at 300 m must show its ribs and ledges.");
        var mean = GroundStatistics(plain).Mean;
        Assert.AreEqual(mean, GroundStatistics(cliffs).Mean, 0.15 * mean, "Cliffs must keep the brightness of the terrain.");
        Assert.AreEqual(255, (int)cliffs.ColorAt(80, 48)[3], "The radius reached the opacity of the scene.");

        // Textures and cliffs both belong to the planet, not to the local origin.
        var moved = At(new(wall.X - 180, 300, 70));
        Assert.AreNotEqual(origin.Origin, moved.Origin);
        Replace(Plane(moved, rock));
        Assert.IsLessThan(1.5, Difference(cliffs, Read(moved, true)), "The ground moved with the origin.");

        Replace(Plane(origin, soil));
        Assert.IsLessThan(0.1, Difference(Read(origin, false), Read(origin, true)), "Only rock has cliffs.");
        Assert.IsNull(gpu.CaptureDred());

        void Replace(RenderMeshRegion region)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(region);
            old?.Dispose();
        }

        OffscreenFrame Read(PlanetLocalFrame local, bool enabled)
        {
            var camera = CliffCamera(local, new(wall.X, wall.Y, wall.Z + 300), enabled) with { GroundTextures = true };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }

        RenderMeshRegion Plane(PlanetLocalFrame local, int kind) =>
            new([new(GroundWall(local, GroundTextureSet.Blend(kind, 0, 0), 0xffffff).Instances[0].Mesh, local.ToLocal(wall))]);

        static PlanetLocalFrame At(PlanetVector place)
        {
            Assert.IsTrue(PlanetLocalFrame.Create(default).TryRebase(place, out var frame));
            return frame;
        }

        static double Difference(OffscreenFrame first, OffscreenFrame second)
        {
            double sum = 0;
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 160; x++)
                    sum += Math.Abs(first.ColorAt(x, y)[0] - second.ColorAt(x, y)[0]);
            return sum / (96 * 160);
        }
    }

    [TestMethod]
    public void WarpGroundTexturesStayWithTheSessionAndNeedADeviceWithThem()
    {
        var origin = PlanetLocalFrame.Create(default);
        var kinds = GroundTextureSet.Blend(0, 1, 0);
        var set = GroundSquares();
        using var session = new D3D12DeviceSession(useWarp: true);
        OffscreenFrame first;
        nint layers;
        unsafe
        {
            using (var gpu = Open())
            {
                first = ReadGround(gpu, origin, 0, false);
                layers = gpu.GroundLayersForTests;
            }
            using var next = Open();
            Assert.AreEqual(layers, next.GroundLayersForTests, "The next renderer uploaded the textures again.");
            var second = ReadGround(next, origin, 0, false);
            for (var y = 0; y < 96; y += 5)
                for (var x = 0; x < 160; x += 5)
                    Assert.IsTrue(first.ColorAt(x, y).SequenceEqual(second.ColorAt(x, y)), "The shared textures look different.");
        }

        Assert.ThrowsExactly<InvalidOperationException>(() => new GpuDevice(warp: true, region: GroundWall(origin, kinds), session: session,
            groundTextures: GroundSquares()).Dispose(), "The session would show the textures of another set.");

        // The slope of this set has a mean of two steps, at its full strength. Ground far away must still have its plain color.
        using (var tilted = new GpuDevice(warp: true, region: GroundWall(origin, GroundTextureSet.Plain), groundTextures: GroundSquares(mean: 130)))
        {
            var plain = GroundStatistics(ReadGround(tilted, origin, 900, false)).Mean;
            var old = tilted.ActiveMeshGeometry;
            tilted.ActiveMeshGeometry = tilted.PrepareMeshGeometry(GroundWall(origin, GroundTextureSet.Blend(4, 5, 0)));
            old?.Dispose();
            Assert.AreEqual(plain, GroundStatistics(ReadGround(tilted, origin, 900, false)).Mean, 1.01, "A mean slope tilted the distant ground.");
        }

        // A device without textures reads the byte as the strength of the grain, here none.
        using var bare = new GpuDevice(warp: true, region: GroundWall(origin, 0));
        Assert.IsLessThan(1, GroundStatistics(ReadGround(bare, origin, 0, false)).Spread);

        GpuDevice Open() => new(warp: true, region: GroundWall(origin, kinds), session: session, groundTextures: set);
    }

    private static OffscreenFrame ReadGround(GpuDevice gpu, PlanetLocalFrame local, double distance, bool shadows)
    {
        Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(GrainCamera(local, distance, true) with
            { TerrainShadows = shadows, GroundTextures = true }, 1, out var frame));
        return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
    }

    private static RenderMeshRegion GroundWall(PlanetLocalFrame local, byte kinds, uint tint = 0x808080)
    {
        var color = (uint)kinds << 24 | tint;
        var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
        var mesh = RenderMesh.CreateWithTerrainNormals(
            [new(-900, -900, 0), new(900, -900, 0), new(900, 900, 0), new(-900, 900, 0)],
            [0, 1, 2, 0, 2, 3], [color, color, color, color], [normal, normal, normal, normal]);
        return new([new(mesh, local.ToLocal(default))]);
    }

    private static GroundTextureSet GroundSquares(int size = 32, byte mean = 128)
    {
        var source = new byte[18 + size * size * 4];
        (source[2], source[16], source[17]) = (2, 32, 0x28);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(12), (ushort)size);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(14), (ushort)size);
        var even = Cook(source, 0);
        var squares = Cook(source, 120);
        GroundTexture flat = new(even, Vector3.Zero, 0, 0, 512);
        GroundTexture strong = flat with { Texture = squares, Tone = new(.6f) };
        return new([strong, flat, strong with { Larger = 16 }, strong with { Tone = new(.3f) }, flat with { Slope = 4 }, strong with { Slope = 1, Structure = 1 }]);

        CookedTexture Cook(byte[] source, int contrast)
        {
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var texel = source.AsSpan(18 + (y * size + x) * 4, 4);
                    // Blue, green, red, alpha.
                    texel[0] = (byte)(128 + (((x ^ y) & size / 4) != 0 ? contrast : -contrast));
                    texel[1] = texel[2] = mean;
                    texel[3] = 128;
                }
            Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source, new(TextureColorSpace.Linear, TextureSemantic.Data,
                BitOperations.Log2((uint)size) + 1), new(1 << 21, 1 << 21, 1 << 21, size, 10), out var texture));
            return texture!;
        }
    }

    private static (double Mean, double Spread) GroundStatistics(OffscreenFrame frame)
    {
        double sum = 0, squares = 0;
        for (var y = 8; y < 88; y++)
            for (var x = 8; x < 152; x++)
            {
                double value = frame.ColorAt(x, y)[0];
                sum += value;
                squares += value * value;
            }
        var mean = sum / (80 * 144);
        return (mean, Math.Sqrt(Math.Max(0, squares / (80 * 144) - mean * mean)));
    }
}

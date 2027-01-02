using System.Buffers.Binary;
using System.Numerics;
using Groundwork.Core;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(0f)]
    [DataRow(.9f)]
    public void GroundTexturesScatteredShowNoRepeatAndKeepMeanAndContrast(float lightHeights)
    {
        // A patch of 64 metres with a texture of four metres, 12.5 cm between two samples.
        const int side = 512, repeats = 64, lag = 32;
        var texture = GroundStones(128, lightHeights);
        var plain = new float[side * side];
        var scattered = new float[side * side];
        for (var y = 0; y < side; y++)
        for (var x = 0; x < side; x++)
        {
            double u = (x + .5) / lag, v = (y + .5) / lag;
            plain[y * side + x] = 1 + .5f * ScatteredGroundReference.Plain(texture, u, v).Z;
            scattered[y * side + x] = 1 + .5f * ScatteredGroundReference.Scattered(texture, 2, 1, u, v, repeats).Z;
        }
        var (plainMean, plainSpread) = Statistics(plain);
        var (mean, spread) = Statistics(scattered);
        double before = 0, after = 0;
        for (var down = 0; down <= 4; down++)
        for (var across = -4; across <= 4; across++)
            if (down > 0 || across > 0)
            {
                before = Math.Max(before, Likeness(plain, across * lag, down * lag));
                after = Math.Max(after, Likeness(scattered, across * lag, down * lag));
            }
        Console.WriteLine($"GROUND mean {mean / plainMean - 1:P2}, contrast {spread / plainSpread - 1:P2}, repeat {before:F3} to {after:F3}");
        Assert.AreEqual(plainMean, mean, .02 * plainMean);
        Assert.AreEqual(plainSpread, spread, .02 * plainSpread);
        Assert.IsGreaterThan(.99, before, "The test needs a texture that repeats.");
        Assert.IsLessThan(.2 * before, after);

        static (double Mean, double Spread) Statistics(float[] values)
        {
            double sum = 0, squares = 0;
            foreach (var value in values) (sum, squares) = (sum + value, squares + value * value);
            var mean = sum / values.Length;
            return (mean, Math.Sqrt(squares / values.Length - mean * mean));
        }

        // Autocorrelation at one distance.
        static double Likeness(float[] values, int across, int down)
        {
            var (mean, spread) = Statistics(values);
            double sum = 0;
            var count = 0;
            for (var y = 0; y < side - down; y++)
            for (var x = Math.Max(0, -across); x < side - Math.Max(0, across); x++, count++)
                sum += (values[y * side + x] - mean) * (values[(y + down) * side + x + across] - mean);
            return sum / count / (spread * spread);
        }
    }

    [TestMethod]
    public void GroundTexturesScatteredRepeatWithThePeriodAndHaveNoHardEdges()
    {
        const int repeats = 32;
        var texture = GroundStones(64, .5f);
        var random = new Random(7);
        for (var index = 0; index < 4000; index++)
        {
            double u = random.NextDouble() * repeats, v = random.NextDouble() * repeats;
            var value = ScatteredGroundReference.Scattered(texture, 1, 0, u, v, repeats);
            foreach (var (across, down) in new[] { (1, 0), (0, 1), (-1, -1), (3, -2) })
                Assert.IsLessThan(.0001f, Vector4.Distance(value,
                    ScatteredGroundReference.Scattered(texture, 1, 0, u + across * repeats, v + down * repeats, repeats)), $"At {u}, {v}.");
        }
        // A tenth of a texel apart. Only the middle of a triangle, where three pieces meet, may change faster.
        var jumps = 0;
        for (var index = 0; index < 20_000; index++)
        {
            var u = index * .1 / 64;
            if (Vector4.Distance(ScatteredGroundReference.Scattered(texture, 1, 0, u, .37 * u, repeats),
                    ScatteredGroundReference.Scattered(texture, 1, 0, u + .1 / 64, .37 * (u + .1 / 64), repeats)) > .35f)
                jumps++;
        }
        Assert.IsLessThan(20, jumps);
    }

    [TestMethod]
    public void WarpGroundTexturesScatteredMatchTheReferenceAndStayInPlace()
    {
        // Kind 2 has pieces of two metres. Kind 3 is the same texture without them.
        const int repeats = 64, width = 160, height = 96;
        const float tone = .5f, rise = .3f;
        var stones = GroundStones(32, .5f);
        GroundTexture ground = new(stones, new(tone), rise, 0, repeats);
        var set = new GroundTextureSet([ground, ground, ground with { Scattered = true }, ground, ground, ground]);
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: GroundWall(origin, GroundTextureSet.Blend(2, 3, 0)), groundTextures: set);
        foreach (var target in new[] { default, new PlanetVector(32, -16, 8), new PlanetVector(-300, 500, 40) })
        {
            var local = origin;
            if (target != default) Assert.IsTrue(origin.TryRebase(target, out local));
            var scattered = Show(local, 2, 3);
            Compare(scattered, local, true);
            Compare(Show(local, 3, 2), local, false);
        }
        // Turning the pieces off gives back the plain texture.
        var plain = Show(origin, 3, 2);
        gpu.ScatterGroundForTests(false);
        AssertSameImage(plain, Show(origin, 2, 3));
        gpu.ScatterGroundForTests(true);
        Assert.IsGreaterThan(width * height / 2, Different(plain, Show(origin, 3, 2)));
        // Small pieces give way to the plain texture: from 900 m one repeat covers less than eight pixels.
        var far = ReadGround(gpu, origin, 900, false);
        gpu.ScatterGroundForTests(false);
        AssertSameImage(far, ReadGround(gpu, origin, 900, false));
        Assert.IsNull(gpu.CaptureDred());

        OffscreenFrame Show(PlanetLocalFrame local, int kind, int other)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(GroundWall(local, GroundTextureSet.Blend(kind, other, 0)));
            old?.Dispose();
            return ReadGround(gpu, local, 4, false);
        }

        void Compare(OffscreenFrame drawn, PlanetLocalFrame local, bool pieces)
        {
            var camera = GrainCamera(local, 4, true);
            var light = camera.Sunlight!.Value;
            var wrong = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var reach = camera.Position.Z * Math.Tan(camera.FieldOfView / 2);
                var u = (camera.Position.X + (2 * (x + .5) / width - 1) * reach * width / height) * repeats / GroundTextureSet.PeriodMeters;
                var v = (camera.Position.Y + (1 - 2 * (y + .5) / height) * reach) * repeats / GroundTextureSet.PeriodMeters;
                var value = pieces ? ScatteredGroundReference.Scattered(stones, 2, 2, u, v, repeats) : ScatteredGroundReference.Plain(stones, u, v);
                var normal = Vector3.Normalize(new(-rise * value.X, -rise * value.Y, 1));
                var expected = 255 * camera.Tint.X * 128 / 255 * MathF.Max(.1f, 1 + tone * value.Z) *
                    (light.Ambient.X + light.Direct.X * Math.Clamp(Vector3.Dot(normal, light.Direction), 0, 1));
                if (Math.Abs(expected - drawn.ColorAt(x, y)[0]) > 2) wrong++;
            }
            // The texture unit rounds the place between two texels, which shows only at the middle of a triangle.
            Assert.IsLessThan(width * height / 100, wrong, $"{wrong} pixels differ from the reference, origin {local.Origin}, pieces {pieces}.");
        }

        static int Different(OffscreenFrame one, OffscreenFrame other)
        {
            var count = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (Changed(one, other, x, y)) count++;
            return count;
        }
    }

    // Round stones on a texture that repeats. Higher ground is lighter by the given share.
    private static CookedTexture GroundStones(int size, float lightHeights)
    {
        var random = new Random(11);
        var heights = Waves();
        var lights = Waves();
        var source = new byte[18 + size * size * 4];
        (source[2], source[16], source[17]) = (2, 32, 0x28);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(12), (ushort)size);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(14), (ushort)size);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var texel = source.AsSpan(18 + (y * size + x) * 4, 4);
            var height = heights[y * size + x];
            // Blue, green, red, alpha.
            texel[0] = Byte(128 + 40 * (lightHeights * height + MathF.Sqrt(1 - lightHeights * lightHeights) * lights[y * size + x]));
            texel[1] = Byte(128 + 60 * (heights[(y + 1) % size * size + x] - heights[(y + size - 1) % size * size + x]));
            texel[2] = Byte(128 + 60 * (heights[y * size + (x + 1) % size] - heights[y * size + (x + size - 1) % size]));
            texel[3] = Byte(128 + 45 * height);
        }
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source, new(TextureColorSpace.Linear, TextureSemantic.Data,
            BitOperations.Log2((uint)size) + 1), new(1 << 21, 1 << 21, 1 << 21, size, 10), out var texture));
        return texture!;

        static byte Byte(float value) => (byte)Math.Clamp(value + .5f, 0, 255);

        // Many waves of about a tenth of the texture with a mean of zero and a spread of one.
        float[] Waves()
        {
            const int waves = 40;
            var values = new float[size * size];
            for (var wave = 0; wave < waves; wave++)
            {
                var (sin, cos) = Math.SinCos(random.NextDouble() * Math.PI);
                var length = (size < 64 ? 2 : 6) + random.NextDouble() * 3;
                int across = (int)Math.Round(cos * length), down = (int)Math.Round(sin * length);
                var phase = random.NextDouble() * Math.Tau;
                for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                    values[y * size + x] += (float)(Math.Sqrt(2.0 / waves) * Math.Cos(Math.Tau * (across * x + down * y) / size + phase));
            }
            return values;
        }
    }
}

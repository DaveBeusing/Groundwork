using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.Tests.Textures;

[TestClass]
public sealed class WidenedRoughnessTests
{
    private const int Size = 128;
    private static readonly TextureLimits Limits = new(1 << 20, 1 << 20, 1 << 20, 1024, 11);

    /// <summary>Compares mips with 256 samples of the full size for each pixel. One lobe cannot repeat the exact shape of a
    /// highlight, so its light is summed over all directions, and its middle is checked on its own.</summary>
    [TestMethod]
    [DataRow(0.30f, 0.8f, 0.25, 0.15, DisplayName = "Wet rock")]
    [DataRow(0.15f, 0.4f, 0.12, 0.03, DisplayName = "Ice")]
    public void DistantHighlightsKeepTheirLightAndStayCalm(float bumps, float strength, double roughness, double limit)
    {
        const int Places = 32, Rings = 12, Turns = 8;
        var normal = Bumps(bumps);
        var plain = Flat(roughness);
        var wide = Widen(normal, plain, strength);
        double lightOff = 0, middleOff = 0, middleOffBefore = 0, change = 0, changeBefore = 0;
        foreach (var tilt in new[] { 0.2f, 0.8f })
        {
            var view = new Vector3(MathF.Sin(tilt), 0, MathF.Cos(tilt));
            for (var level = 1; level < normal.Mips.Length - 1; level++)
            {
                var pixel = 1 << level;
                double exactLight = 0, light = 0, exactMiddle = 0, middle = 0, middleBefore = 0;
                for (var number = 0; number < Places; number++)
                {
                    // Two frames in which the surface moves by a third of a pixel.
                    var place = new Vector2(number * 37 % Size + 0.31f, number * 59 % Size + 0.17f);
                    var next = place + new Vector2(pixel / 3f, pixel / 5f);
                    var (now, later) = (Exact(place), Exact(next));
                    Surface[] before = [Read(level, place, plain)], beforeLater = [Read(level, next, plain)];
                    Surface[] after = [Read(level, place, wide)], afterLater = [Read(level, next, wide)];
                    for (var ring = 0; ring < Rings; ring++)
                        for (var turn = 0; turn < Turns; turn++)
                        {
                            // Directions halfway between eye and light, by their slope. The rings get wider away from the middle.
                            var slope = 0.9f * (ring + 0.5f) * (ring + 0.5f) / (Rings * Rings);
                            var (sine, cosine) = MathF.SinCos(MathF.Tau * (turn + 0.5f) / Turns);
                            var half = Vector3.Normalize(new(slope * cosine, slope * sine, 1));
                            var toLight = 2 * Vector3.Dot(view, half) * half - view;
                            var area = slope * (ring + 0.5f) * half.Z * half.Z * half.Z * Vector3.Dot(view, half);
                            exactLight += area * Shade(now, view, toLight);
                            light += area * Shade(after, view, toLight);
                        }
                    var mirrored = new Vector3(-view.X, 0, view.Z);
                    var (exact, moved) = (Shade(now, view, mirrored), Shade(later, view, mirrored));
                    var (old, calm) = (Shade(before, view, mirrored), Shade(after, view, mirrored));
                    (exactMiddle, middle, middleBefore) = (exactMiddle + exact, middle + calm, middleBefore + old);
                    changeBefore += Math.Abs(Shade(beforeLater, view, mirrored) - old - (moved - exact));
                    change += Math.Abs(Shade(afterLater, view, mirrored) - calm - (moved - exact));
                }
                lightOff = Math.Max(lightOff, Math.Abs(light / exactLight - 1));
                middleOff = Math.Max(middleOff, Math.Abs(middle / exactMiddle - 1));
                middleOffBefore = Math.Max(middleOffBefore, Math.Abs(middleBefore / exactMiddle - 1));
                Console.WriteLine(FormattableString.Invariant(
                    $"tilt {tilt} level {level}: light {light / exactLight:F3}, middle {middle / exactMiddle:F3}, before {middleBefore / exactMiddle:F2}"));

                Surface[] Exact(Vector2 center) => [.. Enumerable.Range(0, 256).Select(index =>
                    Read(0, center + new Vector2((index % 16 + 0.5f) / 16 - 0.5f, (index / 16 + 0.5f) / 16 - 0.5f) * pixel, plain))];
            }
        }
        Console.WriteLine(FormattableString.Invariant($"false change {100 * change / changeBefore:F0} % of before"));
        Assert.IsLessThan(limit, lightOff);
        Assert.IsLessThan(0.10, middleOff);
        Assert.IsGreaterThan(5, middleOffBefore);
        Assert.IsLessThan(0.5 * changeBefore, change);

        Surface Read(int level, Vector2 place, CookedTexture rough)
        {
            var value = Sample(normal, level, place) * 2 - Vector3.One;
            return new(Vector3.Normalize(new(value.X * strength, value.Y * strength, value.Z)), Sample(rough, level, place).X);
        }

        static double Shade(Surface[] samples, Vector3 view, Vector3 light)
        {
            double sum = 0;
            foreach (var sample in samples)
                sum += Light(sample.Normal, view, light, sample.Roughness);
            return sum / samples.Length;
        }
    }

    /// <summary>With bump light the mean over places and lights keeps 3 % up to a slant of 69 degrees. Only lights above the ground
    /// count, because the shader lets no others through.</summary>
    [TestMethod]
    [DataRow(0.30f, 0.8f, 0.25, DisplayName = "Wet rock")]
    [DataRow(0.20f, 1f, 0.45, DisplayName = "Dull rock")]
    [DataRow(0.15f, 0.4f, 0.12, DisplayName = "Ice")]
    public void DistantBumpsKeepTheirLightAtAFlatView(float bumps, float strength, double roughness)
    {
        const int Places = 120, Rings = 20, Turns = 16;
        var normal = Bumps(bumps);
        var plain = Flat(roughness);
        var wide = Widen(normal, plain, strength);
        double off = 0, offBefore = 0, middleOff = 0;
        foreach (var tilt in new[] { 0.2f, 0.8f, 1.2f })
        {
            var view = new Vector3(MathF.Sin(tilt), 0, MathF.Cos(tilt));
            for (var level = 2; level < normal.Mips.Length - 1; level += 2)
            {
                var sums = new (double Exact, double Before, double After, double Middle, double ExactMiddle)[Places];
                Parallel.For(0, Places, number => sums[number] = Sum(level, new(number * 37 % Size + 0.31f, number * 59 % Size + 0.17f)));
                var exact = sums.Sum(static sum => sum.Exact);
                double before = sums.Sum(static sum => sum.Before) / exact, after = sums.Sum(static sum => sum.After) / exact;
                var middle = sums.Sum(static sum => sum.Middle) / sums.Sum(static sum => sum.ExactMiddle);
                Console.WriteLine(FormattableString.Invariant($"tilt {tilt} level {level}: before {before:F3}, after {after:F3}, middle {middle:F3}"));
                middleOff = Math.Max(middleOff, Math.Abs(middle - 1));
                off = Math.Max(off, Math.Abs(after - 1));
                offBefore = Math.Max(offBefore, Math.Abs(before - 1));
            }

            (double, double, double, double, double) Sum(int level, Vector2 place)
            {
                var fine = Enumerable.Range(0, 256).Select(index =>
                    Bump(0, place + new Vector2((index % 16 + 0.5f) / 16 - 0.5f, (index / 16 + 0.5f) / 16 - 0.5f) * (1 << level))).ToArray();
                var mean = Bump(level, place);
                var sample = Sample(wide, level, place);
                double exact = 0, before = 0, after = 0;
                for (var ring = 0; ring < Rings; ring++)
                for (var turn = 0; turn < Turns; turn++)
                {
                    // Halfway vectors over the whole sky, closer to each other in the middle, where the highlight is.
                    var step = (ring + 0.5f) / Rings;
                    var slope = 4 * step * step * step;
                    var (sine, cosine) = MathF.SinCos(MathF.Tau * (turn + 0.5f) / Turns);
                    var half = Vector3.Normalize(new(slope * cosine, slope * sine, 1));
                    var light = 2 * Vector3.Dot(view, half) * half - view;
                    if (light.Z <= 0 || Vector3.Dot(view, half) <= 0)
                        continue;
                    var area = slope * step * step * half.Z * half.Z * half.Z * Vector3.Dot(view, half);
                    foreach (var bump in fine)
                        exact += area * Light(bump, view, light, roughness) / fine.Length;
                    before += area * Light(mean, view, light, sample.X);
                    after += area * BumpLight.Evaluate(mean, view, light, new(0.05f), 0, sample.X, sample.Y).X;
                }
                var mirrored = new Vector3(-view.X, 0, view.Z);
                return (exact, before, after, BumpLight.Evaluate(mean, view, mirrored, new(0.05f), 0, sample.X, sample.Y).X,
                    fine.Average(bump => Light(bump, view, mirrored, roughness)));
            }
        }
        Assert.IsLessThan(0.03, off);
        Assert.IsGreaterThan(0.05, offBefore);
        Assert.IsLessThan(0.10, middleOff);

        Vector3 Bump(int level, Vector2 place)
        {
            var value = Sample(normal, level, place) * 2 - Vector3.One;
            return Vector3.Normalize(new(value.X * strength, value.Y * strength, value.Z));
        }
    }

    /// <summary>A surface without lost bumps keeps its old light, and no values break the formula.</summary>
    [TestMethod]
    public void BumpLightJoinsThePlainLight()
    {
        var random = new Random(628);
        for (var round = 0; round < 2000; round++)
        {
            Vector3 normal = Any(), view = Any(), light = Any();
            if (Vector3.Dot(normal, view) < 0.05f || Vector3.Dot(normal, light) < 0.05f)
                continue;
            var roughness = 0.1 + 0.9 * random.NextDouble();
            var plain = Light(normal, view, light, roughness);
            Assert.AreEqual(plain, BumpLight.Evaluate(normal, view, light, new(0.05f), 0, roughness, roughness).X, 1e-4 * plain + 1e-6);
            foreach (var fine in new[] { 0, 0.1, 0.5 })
                Assert.IsTrue(BumpLight.Evaluate(normal, view, light, new(0.05f), 0.5f, roughness, fine) is { X: >= 0 and < 1000 });
        }

        Vector3 Any() => Vector3.Normalize(new(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1));
    }

    [TestMethod]
    public void OnlyGreenAndRedOfSmallerMipsChange()
    {
        // 77 in alpha and the odd size show that nothing else is touched and that uneven mips work.
        var normal = Cook(TextureSemantic.Normal, static (x, y) => new((x * 37 + y * 11) % 200 / 255f, (x * 13 + y * 29) % 200 / 255f, 0.9f), 13, 7);
        var roughness = Cook(TextureSemantic.Data, static (x, y) => new((x * 5 + y * 9) / 255f, x / 255f, y / 255f), 13, 7);
        var wide = Widen(normal, roughness, 0.8f);
        Assert.AreEqual(TextureSourceFormat.WidenedRoughness, wide.SourceFormat);
        Assert.AreEqual(TextureSemantic.Data, wide.Semantic);
        Assert.IsTrue(roughness.Mips.SequenceEqual(wide.Mips));
        for (var index = 0; index < wide.Payload.Length; index++)
            if (index % 4 == 1)
            {
                // Green holds the roughness without the lost slopes.
                if (index < wide.Mips[1].Offset)
                    Assert.AreEqual(roughness.Payload[index - 1], wide.Payload[index]);
                else
                    Assert.IsLessThan(wide.Payload[index - 1], wide.Payload[index]);
            }
            else if (index < wide.Mips[1].Offset || index % 4 != 0)
                Assert.AreEqual(roughness.Payload[index], wide.Payload[index]);
            else
                Assert.IsGreaterThan(roughness.Payload[index], wide.Payload[index]);
        // The same bytes on every processor.
        Assert.AreEqual("sha256:b399e2af478060dec421e8b94c4ada2c56a8ab12f160877104bb10450c8ca5e6", wide.AssetId);
        Assert.AreEqual(TextureCookError.None, TextureCooker.ReadCooked(wide.CanonicalBytes, wide.AssetId, Limits, out var read));
        Assert.IsTrue(wide.CanonicalBytes.SequenceEqual(read!.CanonicalBytes));
        Assert.AreNotEqual(wide.AssetId, Widen(normal, roughness, 0.7f).AssetId);
        Assert.AreEqual(Widen(normal, roughness, 0).AssetId, Widen(normal, roughness, -0f).AssetId);
        Assert.AreEqual(TextureCookError.None, TextureCooker.PackNormalRoughness(normal, wide, Limits, out var packed));
        Assert.AreEqual(wide.Payload[^4], packed!.Payload[^1]);
    }

    [TestMethod]
    public void SurfacesWithoutBumpsKeepTheirRoughness()
    {
        var roughness = Flat(0.3);
        var tilted = Cook(TextureSemantic.Normal, static (_, _) => new(0.8f, 0.5f, 0.9f));
        foreach (var same in new[] { Widen(tilted, roughness, 1), Widen(Bumps(0.3f), roughness, 0) })
            for (var index = 0; index < same.Payload.Length; index++)
                Assert.AreEqual(roughness.Payload[index % 4 == 1 ? index - 1 : index], same.Payload[index]);
        // Normals in all directions stay within the range.
        var wild = Cook(TextureSemantic.Normal, static (x, y) => new(x % 2, y % 2, 0));
        var wide = Widen(wild, roughness, 1e30f);
        for (var index = wide.Mips[1].Offset; index < wide.Payload.Length; index += 4)
            Assert.AreEqual(255, wide.Payload[index]);
    }

    /// <summary>Props multiply the map with the roughness of their material. The product has to be the same as for one map.</summary>
    [TestMethod]
    public void AFactorInTheMaterialKeepsTheResult()
    {
        var normal = Bumps(0.15f);
        var one = Widen(normal, Flat(0.2), 0.4f);
        var half = Widen(normal, Flat(0.4), 0.4f, 0.5f);
        Assert.AreNotEqual(Widen(normal, Flat(0.4), 0.4f).AssetId, half.AssetId);
        for (var index = 0; index < one.Payload.Length; index += 4)
        {
            Assert.AreEqual(one.Payload[index], half.Payload[index] / 2d, 1);
            Assert.AreEqual(one.Payload[index + 1], half.Payload[index + 1] / 2d, 1);
        }
    }

    [TestMethod]
    public void UnfitInputsAndLimitsAreRejected()
    {
        var normal = Cook(TextureSemantic.Normal, static (_, _) => new(0.5f, 0.5f, 1), 4, 4);
        var roughness = Cook(TextureSemantic.Data, static (_, _) => new(0.5f), 4, 4);
        var bytes = normal.CanonicalBytes.Length + roughness.CanonicalBytes.Length;
        Assert.AreEqual(TextureCookError.None, Try(normal, roughness, new(bytes, normal.Payload.Length, normal.CanonicalBytes.Length, 4, 3)));
        Assert.AreEqual(TextureCookError.SourceLimit, Try(normal, roughness, new(bytes - 1, 1024, 1024, 4, 3)));
        Assert.AreEqual(TextureCookError.DecodedLimit, Try(normal, roughness, new(bytes, normal.Payload.Length - 1, 1024, 4, 3)));
        Assert.AreEqual(TextureCookError.CookedLimit, Try(normal, roughness, new(bytes, 1024, normal.CanonicalBytes.Length - 1, 4, 3)));
        Assert.AreEqual(TextureCookError.InvalidMetadata, Try(roughness, normal, Limits));
        Assert.AreEqual(TextureCookError.InvalidMetadata, Try(normal, Widen(normal, roughness, 1), Limits));
        Assert.AreEqual(TextureCookError.InvalidLayout, Try(normal, Cook(TextureSemantic.Data, static (_, _) => default, 4, 2), Limits));
        Assert.AreEqual(TextureCookError.InvalidLayout, Try(normal, Cook(TextureSemantic.Data, static (_, _) => default, 4, 4, 1), Limits));
        foreach (var strength in new[] { -1, float.NaN, float.PositiveInfinity })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TextureCooker.WidenRoughness(normal, roughness, strength, 1, Limits, out _));
        foreach (var factor in new[] { 0, -1, 1.01f, float.NaN })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TextureCooker.WidenRoughness(normal, roughness, 1, factor, Limits, out _));
        // The envelope is valid only as linear data.
        foreach (var (offset, value) in new[] { (88, (int)TextureColorSpace.Srgb), (92, (int)TextureSemantic.Normal), (92, (int)TextureSemantic.Color) })
        {
            var wrong = Widen(normal, roughness, 1).CanonicalBytes.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(wrong.AsSpan(offset), value);
            Assert.AreEqual(TextureCookError.InvalidMetadata, TextureCooker.ReadCooked(wrong, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(wrong)), Limits, out _));
        }

        static TextureCookError Try(CookedTexture normal, CookedTexture roughness, TextureLimits limits)
        {
            var error = TextureCooker.WidenRoughness(normal, roughness, 1, 1, limits, out var texture);
            Assert.AreEqual(error == TextureCookError.None, texture is not null);
            return error;
        }
    }

    private readonly record struct Surface(Vector3 Normal, double Roughness);

    // Dark ground under a thin film, lit like EvaluateDirectBrdf in DirectBrdf.hlsli.
    private static double Light(Vector3 normal, Vector3 view, Vector3 light, double roughness)
    {
        double nl = Vector3.Dot(normal, light), nv = Vector3.Dot(normal, view);
        if (nl <= 0 || nv <= 0)
            return 0;
        var half = Vector3.Normalize(view + light);
        double nh = Vector3.Dot(normal, half);
        var alpha = Math.Pow(Math.Max(roughness, 0.08), 4);
        var bottom = 1 - nh * nh + alpha * nh * nh;
        var fresnel = 0.04 + 0.96 * Math.Pow(1 - Vector3.Dot(view, half), 5);
        var visibility = 1 / ((nv + Math.Sqrt(alpha + (1 - alpha) * nv * nv)) * (nl + Math.Sqrt(alpha + (1 - alpha) * nl * nl)));
        return ((1 - fresnel) * 0.05 / Math.PI + alpha / (Math.PI * bottom * bottom) * visibility * fresnel) * nl;
    }

    private static Vector3 Sample(CookedTexture texture, int level, Vector2 place)
    {
        var mip = texture.Mips[level];
        var (x, y) = (place.X * mip.Width / Size - 0.5f, place.Y * mip.Height / Size - 0.5f);
        var (left, top) = ((int)MathF.Floor(x), (int)MathF.Floor(y));
        return Vector3.Lerp(Vector3.Lerp(Read(left, top), Read(left + 1, top), x - left),
            Vector3.Lerp(Read(left, top + 1), Read(left + 1, top + 1), x - left), y - top);

        Vector3 Read(int column, int row)
        {
            var index = mip.Offset + (row & mip.Height - 1) * mip.RowBytes + (column & mip.Width - 1) * 4;
            return new Vector3(texture.Payload[index], texture.Payload[index + 1], texture.Payload[index + 2]) / 255;
        }
    }

    // Waves of many directions and lengths that repeat with the texture. All of them are longer than eight texels.
    private static CookedTexture Bumps(float slope)
    {
        var random = new Random(628);
        var waves = Enumerable.Range(0, 48).Select(_ => (X: random.Next(-15, 16), Y: random.Next(-15, 16), Phase: random.NextDouble() * Math.Tau))
            .Where(static wave => wave.X != 0 || wave.Y != 0).ToArray();
        var scale = slope * Math.Sqrt(2d / waves.Length);
        return Cook(TextureSemantic.Normal, (x, y) =>
        {
            double east = 0, north = 0;
            foreach (var wave in waves)
            {
                var value = scale * Math.Cos(Math.Tau * (wave.X * x + wave.Y * y) / Size + wave.Phase) / Math.Sqrt(wave.X * wave.X + wave.Y * wave.Y);
                (east, north) = (east + wave.X * value, north + wave.Y * value);
            }
            return Vector3.Normalize(new(-(float)east, -(float)north, 1)) * 0.5f + new Vector3(0.5f);
        });
    }

    private static CookedTexture Flat(double roughness) => Cook(TextureSemantic.Data, (_, _) => new((float)roughness));

    private static CookedTexture Widen(CookedTexture normal, CookedTexture roughness, float strength, float factor = 1)
    {
        Assert.AreEqual(TextureCookError.None, TextureCooker.WidenRoughness(normal, roughness, strength, factor, Limits, out var texture));
        return texture!;
    }

    private static CookedTexture Cook(TextureSemantic semantic, Func<int, int, Vector3> color, int width = Size, int height = Size, int? mips = null)
    {
        var tga = new byte[18 + 4 * width * height];
        (tga[2], tga[16], tga[17]) = (2, 32, 0x28);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), (ushort)height);
        for (var index = 0; index < width * height; index++)
        {
            var value = color(index % width, index / width) * 255 + new Vector3(0.5f);
            (tga[18 + 4 * index], tga[19 + 4 * index], tga[20 + 4 * index], tga[21 + 4 * index]) = ((byte)value.Z, (byte)value.Y, (byte)value.X, 77);
        }
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(tga,
            new(TextureColorSpace.Linear, semantic, mips ?? BitOperations.Log2((uint)Math.Max(width, height)) + 1), Limits, out var texture));
        return texture!;
    }
}

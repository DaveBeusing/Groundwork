using System.Numerics;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.Tests.Textures;

[TestClass]
public sealed class GroundTextureSetTests
{
    [TestMethod]
    public void EveryBlendNamesItsTwoKindsAndItsShare()
    {
        var seen = new HashSet<byte>();
        Span<float> expected = stackalloc float[GroundTextureSet.Count], actual = stackalloc float[GroundTextureSet.Count];
        for (var first = 0; first < GroundTextureSet.Count; first++)
        for (var second = 0; second < GroundTextureSet.Count; second++)
        for (var step = 0; step <= GroundTextureSet.Steps; step++)
        {
            var share = step / (float)GroundTextureSet.Steps;
            var blend = GroundTextureSet.Blend(first, second, share);
            Assert.AreNotEqual(GroundTextureSet.Plain, blend);
            seen.Add(blend);
            var read = GroundTextureSet.Read(blend)!.Value;
            expected.Clear();
            actual.Clear();
            expected[first] += 1 - share;
            expected[second] += share;
            actual[read.First] += 1 - read.Share;
            actual[read.Second] += read.Share;
            Assert.IsTrue(expected.SequenceEqual(actual), $"{first} and {second} at {share} became {read}.");
        }
        Assert.HasCount(255, seen, "Every byte but the plain one has a meaning.");
        Assert.IsNull(GroundTextureSet.Read(GroundTextureSet.Plain));
        Assert.AreEqual(GroundTextureSet.Blend(2, 4, 0), GroundTextureSet.Blend(2, 4, float.NaN));
        Assert.AreEqual(GroundTextureSet.Blend(2, 4, 1), GroundTextureSet.Blend(2, 4, 7));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => GroundTextureSet.Blend(0, GroundTextureSet.Count, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => GroundTextureSet.Blend(-1, 0, 0));
    }

    [TestMethod]
    public void TheSetRefusesTexturesThatTheShaderCannotShow()
    {
        var good = Ground(Cook(8, 128));
        Assert.HasCount(GroundTextureSet.Count, Create(good, good).Textures.ToArray());
        Refuses(good, Ground(Cook(16, 128)), "another size");
        Refuses(good, Ground(Cook(8, 140)), "a mean that would change the color of distant ground");
        Refuses(good, Ground(Cook(8, 128, mips: 3)), "missing mips");
        Refuses(good, Ground(Cook(8, 128, semantic: TextureSemantic.Color)), "colors");
        Refuses(Ground(Cook(6, 128, mips: 3)), Ground(Cook(6, 128, mips: 3)), "a size that is no power of two");
        Refuses(good, good with { Repeats = 0 }, "no repeats");
        Refuses(good, good with { Larger = 3 }, "a larger copy that does not fit into the period");
        Refuses(good, good with { Larger = 0 }, "a copy without a size");
        Refuses(good, good with { Slope = float.NaN }, "no slope");
        Refuses(good, good with { Tone = new(0, 2, 0) }, "a tone that turns negative");
        Refuses(good, good with { ReliefMeters = .016f }, "a relief above which feet would float");
        Refuses(good, good with { ReliefMeters = -.001f }, "a relief below zero");
        Assert.ThrowsExactly<ArgumentException>(() => new GroundTextureSet([good]));
        // Textures for props follow the kinds.
        var all = Enumerable.Repeat(good, GroundTextureSet.MaximumTextures + 1).ToArray();
        Assert.HasCount(GroundTextureSet.MaximumTextures, new GroundTextureSet(all.AsSpan(1)).Textures.ToArray());
        Assert.ThrowsExactly<ArgumentException>(() => new GroundTextureSet(all));
        // An outline for leaves follows the kinds of ground. Below the mean it would lose distant leaves.
        Assert.IsTrue(new GroundTextureSet([.. all[..6], good with { Cutout = true }]).Textures[6].Cutout);
        Refuses(good, good with { Cutout = true }, "an outline on the ground");
        Assert.ThrowsExactly<ArgumentException>(() => new GroundTextureSet([.. all[..6], Ground(Cook(8, 127)) with { Cutout = true }]));

        static void Refuses(GroundTexture first, GroundTexture last, string reason) =>
            Assert.ThrowsExactly<ArgumentException>(() => Create(first, last), $"The set took {reason}.");
        static GroundTextureSet Create(GroundTexture first, GroundTexture last) => new([first, first, first, first, first, last]);
        static GroundTexture Ground(CookedTexture texture) => new(texture, new(.2f), 1, 1, 128);
    }

    [TestMethod]
    public void HeightsAreReadBackAndEndAtTwiceTheSpread()
    {
        Assert.AreEqual(0, GroundTexture.ReadHeight(128));
        var last = float.NegativeInfinity;
        for (var alpha = 0; alpha <= 255; alpha++)
        {
            var height = GroundTexture.ReadHeight(alpha);
            Assert.IsGreaterThanOrEqualTo(last, height);
            Assert.IsLessThanOrEqualTo(2.0001f, MathF.Abs(height));
            last = height;
            // The way back, as a cooker writes it.
            if (MathF.Abs(height) < 1.99f) Assert.AreEqual(alpha, 128 + 127 * height / MathF.Sqrt(1 + height * height), .01f);
        }
        Assert.AreEqual(1, GroundTexture.ReadHeight(128 + 127 * MathF.Sqrt(.5f)), .0001f);
    }

    private static CookedTexture Cook(int size, byte value, int? mips = null, TextureSemantic semantic = TextureSemantic.Data)
    {
        var source = new byte[18 + size * size * 4];
        source.AsSpan(18).Fill(value);
        (source[2], source[12], source[14], source[16], source[17]) = (2, (byte)size, (byte)size, 32, 0x28);
        var error = TextureCooker.CookTga32(source, new(TextureColorSpace.Linear, semantic, mips ?? BitOperations.Log2((uint)size) + 1),
            new(1 << 16, 1 << 16, 1 << 16, 64, 7), out var texture);
        Assert.AreEqual(TextureCookError.None, error);
        return texture!;
    }
}

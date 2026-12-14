using System.Buffers.Binary;
using System.Security.Cryptography;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.Tests.Textures;

[TestClass]
public sealed class TextureAlphaCoverageTests
{
    private static readonly TextureLimits Limits = new(4096, 4096, 4096, 32, 6);
    private static readonly TextureCookRecipe Recipe = new(TextureColorSpace.Srgb, TextureSemantic.Color, 4);

    [TestMethod]
    [DataRow(TextureColorSpace.Srgb)]
    [DataRow(TextureColorSpace.Linear)]
    public void AlphaCoverageReducesTheActualCutoffErrorWithoutChangingRgbOrTopMip(TextureColorSpace space)
    {
        var source = Pattern();
        var recipe = Recipe with { ColorSpace = space };
        var baseline = Cook(source, recipe);
        var preserved = Cook(source, recipe with { AlphaMaskCutoff = .5f });
        Assert.IsTrue(baseline.Payload[..256].SequenceEqual(preserved.Payload[..256]));
        for (int index = 0; index < baseline.Payload.Length; index++)
            if ((index & 3) != 3) Assert.AreEqual(baseline.Payload[index], preserved.Payload[index]);
        Assert.AreEqual(36d / 64, Coverage(preserved, 0, .5f));
        Assert.AreEqual(11d / 16, Coverage(baseline, 1, .5f));
        Assert.AreEqual(9d / 16, Coverage(preserved, 1, .5f));
        Assert.IsLessThan(Math.Abs(Coverage(baseline, 1, .5f) - Coverage(baseline, 0, .5f)),
            Math.Abs(Coverage(preserved, 1, .5f) - Coverage(preserved, 0, .5f)));
    }

    [TestMethod]
    public void OptionalRecipeHasDeterministicVersionedProvenanceAndRoundtrips()
    {
        var source = Pattern();
        var recipe = Recipe with { AlphaMaskCutoff = .5f };
        var first = Cook(source, recipe);
        var again = Cook(source, recipe);
        var baseline = Cook(source, Recipe);
        var different = Cook(source, recipe with { AlphaMaskCutoff = .6f });
        Assert.AreEqual(first.AssetId, again.AssetId);
        Assert.IsTrue(first.CanonicalBytes.SequenceEqual(again.CanonicalBytes));
        Assert.AreEqual(baseline.SourceDigest, first.SourceDigest);
        Assert.AreNotEqual(first.AssetId, baseline.AssetId);
        Assert.AreNotEqual(first.AssetId, different.AssetId);
        Assert.AreEqual(baseline.CanonicalBytes.Length + 4, first.CanonicalBytes.Length);
        Assert.AreEqual(TextureCooker.RecipeVersion, BinaryPrimitives.ReadInt32LittleEndian(baseline.CanonicalBytes[80..]));
        Assert.AreEqual(TextureCooker.AlphaCoverageRecipeVersion, BinaryPrimitives.ReadInt32LittleEndian(first.CanonicalBytes[80..]));
        Assert.AreEqual(TextureCookError.None, TextureCooker.ReadCooked(first.CanonicalBytes, first.AssetId, Limits, out var read));
        Assert.IsNotNull(read);
        Assert.AreEqual(.5f, read.AlphaMaskCutoff);
        Assert.IsTrue(first.Payload.SequenceEqual(read.Payload));
        Assert.AreEqual(first.AssetId, Hash(read.CanonicalBytes));
        Assert.IsNull(baseline.AlphaMaskCutoff);
    }

    [TestMethod]
    public void SignedZeroRecipeBitsRetainDistinctCanonicalIdentityThroughReadback()
    {
        var positive = Cook(Pattern(), Recipe with { AlphaMaskCutoff = 0f });
        var negative = Cook(Pattern(), Recipe with { AlphaMaskCutoff = BitConverter.Int32BitsToSingle(int.MinValue) });
        Assert.IsTrue(positive.Payload.SequenceEqual(negative.Payload));
        Assert.AreNotEqual(positive.AssetId, negative.AssetId);
        Assert.AreEqual(0, BinaryPrimitives.ReadInt32LittleEndian(positive.CanonicalBytes[116..]));
        Assert.AreEqual(int.MinValue, BinaryPrimitives.ReadInt32LittleEndian(negative.CanonicalBytes[116..]));
        Assert.AreEqual(TextureCookError.None, TextureCooker.ReadCooked(negative.CanonicalBytes, negative.AssetId, Limits, out var read));
        Assert.IsNotNull(read);
        Assert.AreEqual(int.MinValue, BitConverter.SingleToInt32Bits(read.AlphaMaskCutoff.GetValueOrDefault()));
    }

    [TestMethod]
    public void OpaqueEmptyAndZeroCutoffPayloadsPreserveExistingFiltering()
    {
        foreach (var alpha in new byte[] { 0, 255 })
        foreach (var cutoff in new[] { 0f, .5f, 128 / 255f, 1f })
        {
            var source = Pattern();
            for (int index = 21; index < source.Length; index += 4) source[index] = alpha;
            var baseline = Cook(source, Recipe);
            var optional = Cook(source, Recipe with { AlphaMaskCutoff = cutoff });
            Assert.IsTrue(baseline.Payload.SequenceEqual(optional.Payload));
        }
        var zero = Cook(Pattern(), Recipe with { AlphaMaskCutoff = 0 });
        Assert.IsTrue(Cook(Pattern(), Recipe).Payload.SequenceEqual(zero.Payload));
    }

    [TestMethod]
    public void EqualAlphaTiesStayUniformAndOddDimensionsStayWithinTheirMipLayout()
    {
        var source = Tga(2, 2, [0, 0, 255, 255]);
        var recipe = Recipe with { MipCount = 2, AlphaMaskCutoff = .5f };
        var tie = Cook(source, recipe);
        Assert.AreEqual(1d, Coverage(tie, 1, .5f)); // Both 0 and 1 are equally close to the source's 1/2.
        var odd = Cook(Tga(5, 3, [0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 0]),
            recipe with { MipCount = 3 });
        Assert.IsTrue(odd.Mips.SequenceEqual([new(5, 3, 0, 20, 60), new(2, 1, 60, 8, 8), new(1, 1, 68, 4, 4)]));
        Assert.AreEqual(TextureCookError.None, TextureCooker.ReadCooked(odd.CanonicalBytes, odd.AssetId, Limits, out _));
    }

    [TestMethod]
    public void InvalidCutoffsUnsupportedSemanticsAndBc1FailBeforeCooking()
    {
        foreach (var cutoff in new[] { -.01f, 1.01f, float.NaN, float.NegativeInfinity, float.PositiveInfinity })
        {
            Assert.AreEqual(TextureCookError.InvalidMetadata,
                TextureCooker.CookTga32(Pattern(), Recipe with { AlphaMaskCutoff = cutoff }, Limits, out var result));
            Assert.IsNull(result);
        }
        foreach (var semantic in new[] { TextureSemantic.Data, TextureSemantic.Normal })
            Assert.AreEqual(TextureCookError.InvalidMetadata, TextureCooker.CookTga32(Pattern(),
                Recipe with { ColorSpace = TextureColorSpace.Linear, Semantic = semantic, AlphaMaskCutoff = .5f }, Limits, out _));
        Assert.AreEqual(TextureCookError.InvalidMetadata,
            TextureCooker.CookBc1(new byte[8], 4, 4, Recipe with { MipCount = 1, AlphaMaskCutoff = .5f }, Limits, out _));
    }

    [TestMethod]
    public void SubnormalCutoffsAreRejectedWhileZeroAndMinimumNormalRoundtrip()
    {
        var valid = Cook(Pattern(), Recipe with { AlphaMaskCutoff = .5f });
        foreach (var cutoff in new[] { float.Epsilon, MathF.BitDecrement(TextureCooker.MinimumPositiveAlphaMaskCutoff) })
        {
            Assert.AreEqual(TextureCookError.InvalidMetadata,
                TextureCooker.CookTga32(Pattern(), Recipe with { AlphaMaskCutoff = cutoff }, Limits, out _));
            var bytes = valid.CanonicalBytes.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(116), BitConverter.SingleToInt32Bits(cutoff));
            Assert.AreEqual(TextureCookError.InvalidMetadata, TextureCooker.ReadCooked(bytes, Hash(bytes), Limits, out _));
        }
        foreach (var cutoff in new[] { 0f, BitConverter.Int32BitsToSingle(int.MinValue), TextureCooker.MinimumPositiveAlphaMaskCutoff })
        {
            var texture = Cook(Pattern(), Recipe with { AlphaMaskCutoff = cutoff });
            Assert.AreEqual(TextureCookError.None, TextureCooker.ReadCooked(texture.CanonicalBytes, texture.AssetId, Limits, out var read));
            Assert.IsNotNull(read);
            Assert.AreEqual(BitConverter.SingleToInt32Bits(cutoff), BitConverter.SingleToInt32Bits(read.AlphaMaskCutoff.GetValueOrDefault()));
        }
    }

    [TestMethod]
    public void RecipeExtensionIsAccountedInCookedLimitsAndRejectsTamperedMetadata()
    {
        var original = Cook(Pattern(), Recipe with { AlphaMaskCutoff = .5f });
        var exact = new TextureLimits(4096, 4096, original.CanonicalBytes.Length, 32, 6);
        Assert.AreEqual(TextureCookError.None,
            TextureCooker.CookTga32(Pattern(), Recipe with { AlphaMaskCutoff = .5f }, exact, out _));
        var shortLimit = new TextureLimits(4096, 4096, original.CanonicalBytes.Length - 1, 32, 6);
        Assert.AreEqual(TextureCookError.CookedLimit,
            TextureCooker.CookTga32(Pattern(), Recipe with { AlphaMaskCutoff = .5f }, shortLimit, out _));
        foreach (var cutoff in new[] { float.NaN, float.PositiveInfinity, -1, 2 })
        {
            var bytes = original.CanonicalBytes.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(116), BitConverter.SingleToInt32Bits(cutoff));
            Assert.AreEqual(TextureCookError.InvalidMetadata, TextureCooker.ReadCooked(bytes, Hash(bytes), Limits, out _));
        }
        for (int length = 0; length < original.CanonicalBytes.Length; length++)
            Assert.AreEqual(TextureCookError.InvalidLayout,
                TextureCooker.ReadCooked(original.CanonicalBytes[..length], original.AssetId, Limits, out _));
        var changed = original.CanonicalBytes.ToArray(); changed[^1] ^= 1;
        Assert.AreEqual(TextureCookError.DigestMismatch, TextureCooker.ReadCooked(changed, original.AssetId, Limits, out _));
    }

    private static CookedTexture Cook(byte[] source, TextureCookRecipe recipe)
    {
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source, recipe, Limits, out var texture));
        Assert.IsNotNull(texture);
        return texture;
    }

    private static double Coverage(CookedTexture texture, int level, float cutoff)
    {
        var mip = texture.Mips[level]; var pixels = texture.Payload.Slice(mip.Offset, mip.ByteLength);
        int passing = 0;
        for (int index = 3; index < pixels.Length; index += 4)
            if (pixels[index] / 255f >= cutoff) passing++;
        return (double)passing / (mip.ByteLength / 4);
    }

    private static byte[] Pattern()
    {
        var alphas = new byte[64];
        for (int block = 0; block < 16; block++)
        {
            int count = block < 5 ? 1 : block < 7 ? 2 : 3;
            for (int pixel = 0; pixel < count; pixel++)
                alphas[(block / 4 * 2 + pixel / 2) * 8 + block % 4 * 2 + pixel % 2] = 255;
        }
        return Tga(8, 8, alphas);
    }

    private static byte[] Tga(ushort width, ushort height, ReadOnlySpan<byte> alpha)
    {
        var tga = new byte[18 + alpha.Length * 4]; tga[2] = 2; tga[16] = 32; tga[17] = 0x28;
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), width);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), height);
        for (int pixel = 0; pixel < alpha.Length; pixel++)
        {
            tga[18 + pixel * 4] = (byte)(pixel * 3); tga[19 + pixel * 4] = 111;
            tga[20 + pixel * 4] = 77; tga[21 + pixel * 4] = alpha[pixel];
        }
        return tga;
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
}

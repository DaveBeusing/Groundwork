using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Groundwork.Rendering.Textures;

/// <summary>Cooks and validates the portable texture envelope using caller-owned spans and explicit limits.</summary>
public static class TextureCooker
{
    public const int ManifestVersion = 1;
    public const int ImporterVersion = 1;
    public const int RecipeVersion = 1;
    public const int AlphaCoverageRecipeVersion = 2;
    /// <summary>Smallest positive normal F32 cutoff, avoiding shader-dependent denormal flushing.</summary>
    public const float MinimumPositiveAlphaMaskCutoff = 1.17549435e-38f;
    public const string ImporterName = "Groundwork.TextureCooker";

    private const int TgaHeaderLength = 18;
    private const int MaximumMipCount = 31; // A positive Int32 dimension can halve at most 30 times.
    private const int MipRecordLength = 5 * sizeof(int);
    private const string DigestPrefix = "sha256:";
    private static ReadOnlySpan<byte> Magic => "GWTX"u8;
    private static ReadOnlySpan<byte> ImporterNameBytes => "Groundwork.TextureCooker"u8;
    private static int FixedLength => Magic.Length + 15 * sizeof(int) + ImporterNameBytes.Length + SHA256.HashSizeInBytes;

    /// <summary>Cooks a top-left 32-bit uncompressed true-color TGA. Keep the input stable for the call.</summary>
    public static TextureCookError CookTga32(ReadOnlySpan<byte> source, TextureCookRecipe recipe, TextureLimits limits,
        out CookedTexture? texture)
    {
        ArgumentNullException.ThrowIfNull(limits);
        texture = null;
        if (source.Length > limits.MaxSourceBytes)
            return TextureCookError.SourceLimit;
        if (source.Length < TgaHeaderLength)
            return TextureCookError.InvalidSource;
        if (source[0] != 0 || source[1] != 0 || source[2] != 2 ||
            source[3..12].ContainsAnyExcept((byte)0) || source[16] != 32 || source[17] != 0x28)
            return TextureCookError.UnsupportedSource;

        const TextureFormat format = TextureFormat.Rgba8;
        const TextureSourceFormat sourceFormat = TextureSourceFormat.Tga32;
        int width = BinaryPrimitives.ReadUInt16LittleEndian(source[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(source[14..]);
        Span<TextureMip> layout = stackalloc TextureMip[MaximumMipCount];
        var error = ValidateRecipe(recipe);
        if (error != TextureCookError.None)
            return error;
        error = CalculateLayout(format, width, height, recipe.MipCount, limits, layout, out int payloadLength,
            recipe.AlphaMaskCutoff.HasValue ? sizeof(int) : 0);
        if (error != TextureCookError.None)
            return error;
        if (source.Length - TgaHeaderLength != layout[0].ByteLength)
            return TextureCookError.InvalidSource;
        if (payloadLength > limits.MaxDecodedBytes)
            return TextureCookError.DecodedLimit;

        layout = layout[..recipe.MipCount];
        byte[] encoded = WriteManifest(source, sourceFormat, format, recipe, layout, payloadLength, out int payloadOffset);
        var payload = encoded.AsSpan(payloadOffset);
        CopyBgraToRgba(source[TgaHeaderLength..], payload[..layout[0].ByteLength]);
        for (int level = 1; level < layout.Length; level++)
        {
            TextureMipFilter.Generate(payload, layout[level - 1], layout[level], recipe);
            if (recipe.AlphaMaskCutoff is { } cutoff)
                TextureAlphaCoverage.Preserve(payload, layout[0], layout[level], cutoff);
        }

        texture = MakeTexture(encoded, payloadOffset, layout, sourceFormat, format, recipe, ComputeAssetId(encoded));
        return TextureCookError.None;
    }

    /// <summary>Cooks a complete supplied BC1 mip prefix in level order. Keep the input stable for the call.</summary>
    public static TextureCookError CookBc1(ReadOnlySpan<byte> source, int width, int height, TextureCookRecipe recipe,
        TextureLimits limits, out CookedTexture? texture)
    {
        ArgumentNullException.ThrowIfNull(limits);
        texture = null;
        if (source.Length > limits.MaxSourceBytes)
            return TextureCookError.SourceLimit;

        if (recipe.AlphaMaskCutoff.HasValue) return TextureCookError.InvalidMetadata;

        const TextureFormat format = TextureFormat.Bc1;
        const TextureSourceFormat sourceFormat = TextureSourceFormat.Bc1Blocks;
        Span<TextureMip> layout = stackalloc TextureMip[MaximumMipCount];
        var error = ValidateRecipe(recipe);
        if (error != TextureCookError.None)
            return error;
        error = CalculateLayout(format, width, height, recipe.MipCount, limits, layout, out int payloadLength);
        if (error != TextureCookError.None)
            return error;
        if (source.Length != payloadLength)
            return TextureCookError.InvalidSource;

        layout = layout[..recipe.MipCount];
        byte[] encoded = WriteManifest(source, sourceFormat, format, recipe, layout, payloadLength, out int payloadOffset);
        source.CopyTo(encoded.AsSpan(payloadOffset));
        texture = MakeTexture(encoded, payloadOffset, layout, sourceFormat, format, recipe, ComputeAssetId(encoded));
        return TextureCookError.None;
    }

    /// <summary>Copies normal RGB and scalar roughness red into one linear RGBA8 texture without filtering.</summary>
    /// <remarks>The inputs must have matching mip layouts. The source budget covers both input envelopes and
    /// the source digest identifies their ordered cook asset IDs.</remarks>
    public static TextureCookError PackNormalRoughness(CookedTexture normal, CookedTexture roughness,
        TextureLimits limits, out CookedTexture? texture)
    {
        ArgumentNullException.ThrowIfNull(normal);
        ArgumentNullException.ThrowIfNull(roughness);
        ArgumentNullException.ThrowIfNull(limits);
        texture = null;
        if ((long)normal.CanonicalBytes.Length + roughness.CanonicalBytes.Length > limits.MaxSourceBytes)
            return TextureCookError.SourceLimit;
        if (normal.Format != TextureFormat.Rgba8 || roughness.Format != TextureFormat.Rgba8 ||
            normal.ColorSpace != TextureColorSpace.Linear || roughness.ColorSpace != TextureColorSpace.Linear ||
            normal.Semantic != TextureSemantic.Normal || roughness.Semantic != TextureSemantic.Data)
            return TextureCookError.InvalidMetadata;

        const TextureFormat format = TextureFormat.Rgba8;
        const TextureSourceFormat sourceFormat = TextureSourceFormat.PackedNormalRoughness;
        var recipe = new TextureCookRecipe(TextureColorSpace.Linear, TextureSemantic.Normal, normal.Mips.Length);
        Span<TextureMip> layout = stackalloc TextureMip[MaximumMipCount];
        var error = CalculateLayout(format, normal.Width, normal.Height, recipe.MipCount, limits, layout,
            out int payloadLength);
        if (error != TextureCookError.None)
            return error;
        layout = layout[..recipe.MipCount];
        if (!normal.Mips.SequenceEqual(layout) || !roughness.Mips.SequenceEqual(layout))
            return TextureCookError.InvalidLayout;
        if (payloadLength > limits.MaxDecodedBytes)
            return TextureCookError.DecodedLimit;

        ReadOnlySpan<byte> sourceTag = "Groundwork.PackedNormalRoughness.v1"u8;
        Span<byte> sources = stackalloc byte[sourceTag.Length + normal.AssetId.Length + roughness.AssetId.Length];
        sourceTag.CopyTo(sources);
        int written = Encoding.ASCII.GetBytes(normal.AssetId, sources[sourceTag.Length..]);
        Encoding.ASCII.GetBytes(roughness.AssetId, sources[(sourceTag.Length + written)..]);
        byte[] encoded = WriteManifest(sources, sourceFormat, format, recipe, layout, payloadLength,
            out int payloadOffset);
        var packed = encoded.AsSpan(payloadOffset);
        normal.Payload.CopyTo(packed);
        var scalar = roughness.Payload;
        for (int i = 0; i < payloadLength; i += 4)
            packed[i + 3] = scalar[i];

        texture = MakeTexture(encoded, payloadOffset, layout, sourceFormat, format, recipe, ComputeAssetId(encoded));
        return TextureCookError.None;
    }

    /// <summary>Copies a roughness texture and widens its smaller mips by the slopes that the normal texture loses there. So
    /// distant bumpy surfaces keep the width of their highlight instead of turning smooth and glittering.</summary>
    /// <param name="normalStrength">Strength of the normal map in the material that uses both textures.</param>
    /// <param name="roughnessFactor">What the shader multiplies the map with, above 0 and at most 1. Props multiply it with the
    /// roughness of their material. Terrain replaces that one, so its factor is 1. The widened roughness cannot exceed the factor.</param>
    /// <remarks>The inputs must have matching mip layouts. Red changes only in the smaller mips. Green of
    /// all mips gets the roughness without the lost slopes, for <see cref="Materials.PbrMaterialDescriptor.KeepsBumpLight"/>. The source budget covers both
    /// input envelopes, and the source digest identifies their ordered cook asset IDs and both numbers. Use it before
    /// <see cref="PackNormalRoughness"/>, and only for materials that sample mips.</remarks>
    public static TextureCookError WidenRoughness(CookedTexture normal, CookedTexture roughness, float normalStrength,
        float roughnessFactor, TextureLimits limits, out CookedTexture? texture)
    {
        ArgumentNullException.ThrowIfNull(normal);
        ArgumentNullException.ThrowIfNull(roughness);
        ArgumentNullException.ThrowIfNull(limits);
        if (!float.IsFinite(normalStrength) || normalStrength < 0)
            throw new ArgumentOutOfRangeException(nameof(normalStrength), "Normal strength must be finite and nonnegative.");
        if (roughnessFactor is not (> 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(roughnessFactor), "Roughness factor must be above 0 and at most 1.");
        texture = null;
        if ((long)normal.CanonicalBytes.Length + roughness.CanonicalBytes.Length > limits.MaxSourceBytes)
            return TextureCookError.SourceLimit;
        // Widened roughness already holds the slopes of a normal map.
        if (normal.Format != TextureFormat.Rgba8 || roughness.Format != TextureFormat.Rgba8 ||
            normal.ColorSpace != TextureColorSpace.Linear || roughness.ColorSpace != TextureColorSpace.Linear ||
            normal.Semantic != TextureSemantic.Normal || roughness.Semantic != TextureSemantic.Data ||
            roughness.SourceFormat == TextureSourceFormat.WidenedRoughness)
            return TextureCookError.InvalidMetadata;

        const TextureFormat format = TextureFormat.Rgba8;
        const TextureSourceFormat sourceFormat = TextureSourceFormat.WidenedRoughness;
        var recipe = new TextureCookRecipe(TextureColorSpace.Linear, TextureSemantic.Data, normal.Mips.Length);
        Span<TextureMip> layout = stackalloc TextureMip[MaximumMipCount];
        var error = CalculateLayout(format, normal.Width, normal.Height, recipe.MipCount, limits, layout,
            out int payloadLength);
        if (error != TextureCookError.None)
            return error;
        layout = layout[..recipe.MipCount];
        if (!normal.Mips.SequenceEqual(layout) || !roughness.Mips.SequenceEqual(layout))
            return TextureCookError.InvalidLayout;
        if (payloadLength > limits.MaxDecodedBytes)
            return TextureCookError.DecodedLimit;

        ReadOnlySpan<byte> sourceTag = "Groundwork.WidenedRoughness.v2"u8;
        Span<byte> sources = stackalloc byte[sourceTag.Length + normal.AssetId.Length + roughness.AssetId.Length + 2 * sizeof(int)];
        sourceTag.CopyTo(sources);
        int written = sourceTag.Length;
        written += Encoding.ASCII.GetBytes(normal.AssetId, sources[written..]);
        written += Encoding.ASCII.GetBytes(roughness.AssetId, sources[written..]);
        // Adding zero turns a negative zero into the positive one.
        WriteInt(sources, ref written, BitConverter.SingleToInt32Bits(normalStrength + 0f));
        WriteInt(sources, ref written, BitConverter.SingleToInt32Bits(roughnessFactor));
        byte[] encoded = WriteManifest(sources, sourceFormat, format, recipe, layout, payloadLength,
            out int payloadOffset);
        var widened = encoded.AsSpan(payloadOffset);
        roughness.Payload.CopyTo(widened);
        // Green of the full size, which has lost nothing.
        for (var index = 0; index < layout[0].ByteLength; index += 4)
            widened[index + 1] = widened[index];
        foreach (var mip in layout[1..])
            TextureLostSlopes.Widen(normal.Payload, roughness.Payload, layout[0], mip, normalStrength, roughnessFactor, widened);

        texture = MakeTexture(encoded, payloadOffset, layout, sourceFormat, format, recipe, ComputeAssetId(encoded));
        return TextureCookError.None;
    }

    /// <summary>Validates a cooked envelope and its expected asset ID before taking an immutable copy.</summary>
    /// <remarks>Keep the supplied bytes and ID stable for the call. This operation performs no source decoding.</remarks>
    public static TextureCookError ReadCooked(ReadOnlySpan<byte> encoded, ReadOnlySpan<char> expectedAssetId,
        TextureLimits limits, out CookedTexture? texture)
    {
        ArgumentNullException.ThrowIfNull(limits);
        texture = null;
        if (encoded.Length > limits.MaxCookedBytes)
            return TextureCookError.CookedLimit;
        if (encoded.Length < FixedLength || !encoded[..Magic.Length].SequenceEqual(Magic))
            return TextureCookError.InvalidLayout;

        int offset = Magic.Length;
        if (ReadInt(encoded, ref offset) != ManifestVersion ||
            ReadInt(encoded, ref offset) != ImporterNameBytes.Length ||
            !encoded.Slice(offset, ImporterNameBytes.Length).SequenceEqual(ImporterNameBytes))
            return TextureCookError.UnsupportedCookedVersion;
        offset += ImporterNameBytes.Length;
        if (ReadInt(encoded, ref offset) != ImporterVersion)
            return TextureCookError.UnsupportedCookedVersion;
        var sourceFormat = (TextureSourceFormat)ReadInt(encoded, ref offset);
        if (ReadInt(encoded, ref offset) != SHA256.HashSizeInBytes)
            return TextureCookError.InvalidLayout;
        offset += SHA256.HashSizeInBytes;
        int recipeVersion = ReadInt(encoded, ref offset);
        if (recipeVersion is not (RecipeVersion or AlphaCoverageRecipeVersion))
            return TextureCookError.UnsupportedCookedVersion;
        int recipeBytes = recipeVersion == AlphaCoverageRecipeVersion ? sizeof(int) : 0;
        if (encoded.Length < FixedLength + recipeBytes) return TextureCookError.InvalidLayout;

        var format = (TextureFormat)ReadInt(encoded, ref offset);
        var colorSpace = (TextureColorSpace)ReadInt(encoded, ref offset);
        var semantic = (TextureSemantic)ReadInt(encoded, ref offset);
        int width = ReadInt(encoded, ref offset);
        int height = ReadInt(encoded, ref offset);
        int layers = ReadInt(encoded, ref offset);
        int mipCount = ReadInt(encoded, ref offset);
        int layoutLength = ReadInt(encoded, ref offset);
        if (layers != 1 || (sourceFormat, format, colorSpace, semantic) is not
            ((TextureSourceFormat.Tga32, TextureFormat.Rgba8, _, _) or
             (TextureSourceFormat.Bc1Blocks, TextureFormat.Bc1, _, _) or
             (TextureSourceFormat.PackedNormalRoughness, TextureFormat.Rgba8, TextureColorSpace.Linear, TextureSemantic.Normal) or
             (TextureSourceFormat.WidenedRoughness, TextureFormat.Rgba8, TextureColorSpace.Linear, TextureSemantic.Data)))
            return TextureCookError.InvalidMetadata;

        float? cutoff = recipeVersion == AlphaCoverageRecipeVersion
            ? BitConverter.Int32BitsToSingle(ReadInt(encoded, ref offset)) : null;
        if (cutoff.HasValue && (sourceFormat != TextureSourceFormat.Tga32 || format != TextureFormat.Rgba8))
            return TextureCookError.InvalidMetadata;
        var recipe = new TextureCookRecipe(colorSpace, semantic, mipCount) { AlphaMaskCutoff = cutoff };
        var error = ValidateRecipe(recipe);
        if (error != TextureCookError.None)
            return error;
        Span<TextureMip> layout = stackalloc TextureMip[MaximumMipCount];
        error = CalculateLayout(format, width, height, mipCount, limits, layout, out int payloadLength, recipeBytes);
        if (error != TextureCookError.None)
            return error;
        if (layoutLength != mipCount * MipRecordLength ||
            encoded.Length != FixedLength + recipeBytes + layoutLength + payloadLength)
            return TextureCookError.InvalidLayout;

        layout = layout[..mipCount];
        foreach (var mip in layout)
        {
            var declared = new TextureMip(ReadInt(encoded, ref offset), ReadInt(encoded, ref offset),
                ReadInt(encoded, ref offset), ReadInt(encoded, ref offset), ReadInt(encoded, ref offset));
            if (declared != mip)
                return TextureCookError.InvalidLayout;
        }
        if (ReadInt(encoded, ref offset) != payloadLength)
            return TextureCookError.InvalidLayout;

        if (!expectedAssetId.StartsWith(DigestPrefix, StringComparison.Ordinal) ||
            expectedAssetId.Length != DigestPrefix.Length + SHA256.HashSizeInBytes * 2)
            return TextureCookError.DigestMismatch;
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(encoded, digest);
        Span<char> hex = stackalloc char[SHA256.HashSizeInBytes * 2];
        Convert.TryToHexStringLower(digest, hex, out _);
        if (!expectedAssetId[DigestPrefix.Length..].SequenceEqual(hex))
            return TextureCookError.DigestMismatch;

        texture = MakeTexture(encoded.ToArray(), offset, layout, sourceFormat, format, recipe, new string(expectedAssetId));
        return TextureCookError.None;
    }

    private static TextureCookError ValidateRecipe(TextureCookRecipe recipe)
    {
        if (recipe.ColorSpace is not (TextureColorSpace.Linear or TextureColorSpace.Srgb) ||
            recipe.Semantic is not (TextureSemantic.Color or TextureSemantic.Data or TextureSemantic.Normal) ||
            (recipe.ColorSpace == TextureColorSpace.Srgb && recipe.Semantic != TextureSemantic.Color) ||
            recipe.AlphaMaskCutoff is { } cutoff &&
                (cutoff is not (>= 0 and <= 1) || recipe.Semantic != TextureSemantic.Color ||
                 cutoff > 0 && cutoff < MinimumPositiveAlphaMaskCutoff))
            return TextureCookError.InvalidMetadata;

        return TextureCookError.None;
    }

    private static TextureCookError CalculateLayout(TextureFormat format, int width, int height, int mipCount,
        TextureLimits limits, Span<TextureMip> layout, out int payloadLength, int recipeBytes = 0)
    {
        payloadLength = 0;
        int maxDimension = format == TextureFormat.Rgba8 ? Math.Min(ushort.MaxValue, limits.MaxDimension) : limits.MaxDimension;
        if (width <= 0 || height <= 0 || width > maxDimension || height > maxDimension)
            return TextureCookError.DimensionLimit;
        int fullMipCount = 32 - int.LeadingZeroCount(Math.Max(width, height));
        if (mipCount <= 0 || mipCount > limits.MaxMipCount || mipCount > fullMipCount)
            return TextureCookError.MipLimit;

        int payloadOffset = FixedLength + recipeBytes + mipCount * MipRecordLength;
        int budget = Math.Min(limits.MaxCookedBytes, Array.MaxLength) - payloadOffset;
        for (int level = 0; level < mipCount; level++)
        {
            long rowBytes = format == TextureFormat.Bc1 ? ((width + 3L) / 4) * 8 : width * 4L;
            long rowCount = format == TextureFormat.Bc1 ? (height + 3L) / 4 : height;
            // Bound the row before multiplying, so even the largest declared dimensions cannot overflow.
            if (rowBytes > budget)
                return TextureCookError.CookedLimit;
            long levelLength = rowBytes * rowCount;
            if (levelLength > budget)
                return TextureCookError.CookedLimit;

            int length = (int)levelLength;
            layout[level] = new TextureMip(width, height, payloadLength, (int)rowBytes, length);
            payloadLength += length;
            budget -= length;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }

        return TextureCookError.None;
    }

    private static void CopyBgraToRgba(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        for (int index = 0; index < source.Length; index += 4)
        {
            destination[index] = source[index + 2];
            destination[index + 1] = source[index + 1];
            destination[index + 2] = source[index];
            destination[index + 3] = source[index + 3];
        }
    }

    private static byte[] WriteManifest(ReadOnlySpan<byte> source, TextureSourceFormat sourceFormat, TextureFormat format,
        TextureCookRecipe recipe, ReadOnlySpan<TextureMip> layout, int payloadLength, out int payloadOffset)
    {
        int layoutLength = layout.Length * MipRecordLength;
        byte[] encoded = new byte[FixedLength + (recipe.AlphaMaskCutoff.HasValue ? sizeof(int) : 0) + layoutLength + payloadLength];
        Magic.CopyTo(encoded);
        int offset = Magic.Length;
        WriteInt(encoded, ref offset, ManifestVersion);
        WriteInt(encoded, ref offset, ImporterNameBytes.Length);
        ImporterNameBytes.CopyTo(encoded.AsSpan(offset));
        offset += ImporterNameBytes.Length;
        WriteInt(encoded, ref offset, ImporterVersion);
        WriteInt(encoded, ref offset, (int)sourceFormat);
        WriteInt(encoded, ref offset, SHA256.HashSizeInBytes);
        SHA256.HashData(source, encoded.AsSpan(offset, SHA256.HashSizeInBytes));
        offset += SHA256.HashSizeInBytes;
        WriteInt(encoded, ref offset, recipe.AlphaMaskCutoff.HasValue ? AlphaCoverageRecipeVersion : RecipeVersion);
        WriteInt(encoded, ref offset, (int)format);
        WriteInt(encoded, ref offset, (int)recipe.ColorSpace);
        WriteInt(encoded, ref offset, (int)recipe.Semantic);
        WriteInt(encoded, ref offset, layout[0].Width);
        WriteInt(encoded, ref offset, layout[0].Height);
        WriteInt(encoded, ref offset, 1);
        WriteInt(encoded, ref offset, layout.Length);
        WriteInt(encoded, ref offset, layoutLength);
        if (recipe.AlphaMaskCutoff is { } cutoff)
            WriteInt(encoded, ref offset, BitConverter.SingleToInt32Bits(cutoff));
        foreach (var mip in layout)
        {
            WriteInt(encoded, ref offset, mip.Width);
            WriteInt(encoded, ref offset, mip.Height);
            WriteInt(encoded, ref offset, mip.Offset);
            WriteInt(encoded, ref offset, mip.RowBytes);
            WriteInt(encoded, ref offset, mip.ByteLength);
        }
        WriteInt(encoded, ref offset, payloadLength);
        payloadOffset = offset;
        return encoded;
    }

    private static CookedTexture MakeTexture(byte[] encoded, int payloadOffset, ReadOnlySpan<TextureMip> layout,
        TextureSourceFormat sourceFormat, TextureFormat format, TextureCookRecipe recipe, string assetId)
    {
        int digestOffset = Magic.Length + 5 * sizeof(int) + ImporterNameBytes.Length;
        string sourceDigest = DigestPrefix + Convert.ToHexStringLower(encoded.AsSpan(digestOffset, SHA256.HashSizeInBytes));
        return new CookedTexture(encoded, payloadOffset, layout.ToArray(), sourceFormat, format, recipe.ColorSpace,
            recipe.Semantic, sourceDigest, assetId, recipe.AlphaMaskCutoff);
    }

    private static string ComputeAssetId(ReadOnlySpan<byte> encoded)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(encoded, digest);
        return DigestPrefix + Convert.ToHexStringLower(digest);
    }

    private static int ReadInt(ReadOnlySpan<byte> encoded, ref int offset)
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(encoded[offset..]);
        offset += sizeof(int);
        return value;
    }

    private static void WriteInt(Span<byte> encoded, ref int offset, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(encoded[offset..], value);
        offset += sizeof(int);
    }
}

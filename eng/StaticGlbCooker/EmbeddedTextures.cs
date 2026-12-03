using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundwork.Rendering.Textures;

internal enum EmbeddedMap
{
    BaseColor, Emissive, Roughness, Metallic, Occlusion, Normal,
}

internal sealed class EmbeddedTextures(GlbDocument document, AssetBundle bundle, PreviousTextures? previous = null)
{
    private const int MaximumDimension = 1024;
    private const int MaximumMipCount = 11;
    private const int MaximumTextureBytes = 6 * 1024 * 1024;
    private static readonly TextureLimits Limits = new(MaximumTextureBytes, MaximumTextureBytes, MaximumTextureBytes,
        MaximumDimension, MaximumMipCount);
    private readonly Dictionary<(int Image, EmbeddedMap Map), CookedMap> _cooked = [];

    internal CookedMap? Cook(JsonElement input, string name, EmbeddedMap map)
    {
        if (input.ValueKind == JsonValueKind.Undefined || !input.TryGetProperty(name, out _))
            return null;
        var info = GlbDocument.Required(input, name, JsonValueKind.Object);
        GlbDocument.RejectNonempty(info, "extensions");
        _ = GlbDocument.Integer(info, "texCoord", 0, 0, 0);
        var textures = GlbDocument.Array(document.Root, "textures", 64);
        var texture = textures[GlbDocument.Integer(info, "index", 0, textures.Length - 1)];
        GlbDocument.RejectNonempty(texture, "extensions");
        if (texture.TryGetProperty("sampler", out _))
        {
            var samplers = GlbDocument.Array(document.Root, "samplers", 64);
            var sampler = samplers[GlbDocument.Integer(texture, "sampler", 0, samplers.Length - 1)];
            GlbDocument.RejectNonempty(sampler, "extensions");
            _ = GlbDocument.Integer(sampler, "wrapS", 10497, 10497, 10497);
            _ = GlbDocument.Integer(sampler, "wrapT", 10497, 10497, 10497);
            _ = GlbDocument.Integer(sampler, "magFilter", 9729, 9729, 9729);
            _ = GlbDocument.Integer(sampler, "minFilter", 9987, 9987, 9987);
        }
        int image = GlbDocument.Integer(texture, "source", 0, 63);
        if (_cooked.TryGetValue((image, map), out var result))
            return result;

        var embedded = document.ReadImage(image);
        byte[] tga = DecodeToTga(embedded.Span, map, out int width, out int height);
        bool color = map is EmbeddedMap.BaseColor or EmbeddedMap.Emissive;
        var semantic = color ? TextureSemantic.Color : map == EmbeddedMap.Normal ? TextureSemantic.Normal : TextureSemantic.Data;
        var recipe = new TextureCookRecipe(color ? TextureColorSpace.Srgb : TextureColorSpace.Linear,
            semantic, 32 - int.LeadingZeroCount(Math.Max(width, height)));
        string sourceDigest = AssetBundle.Hash(embedded.Span);
        var cooked = previous?.Reuse(sourceDigest, map, tga, width, height, recipe, Limits);
        if (cooked is null)
        {
            var error = TextureCooker.CookTga32(tga, recipe, Limits, out cooked);
            if (error != TextureCookError.None || cooked is null)
                throw GlbDocument.Invalid($"Texture cook failed: {error}.");
        }
        var file = bundle.Add(".gwtx", cooked.CanonicalBytes.ToArray());
        result = new CookedMap(cooked.AssetId, file, sourceDigest);
        _cooked.Add((image, map), result);
        return result;
    }

    private static byte[] DecodeToTga(ReadOnlySpan<byte> png, EmbeddedMap map, out int width, out int height)
    {
        using var input = FilterPng(png, out width, out height);
        var frame = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnLoad).Frames[0];
        if (frame.PixelWidth != width || frame.PixelHeight != height)
            throw GlbDocument.Invalid("Decoded dimensions do not match the PNG header.");
        var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var tga = new byte[18 + 4 * width * height];
        tga[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), (ushort)height);
        tga[16] = 32;
        tga[17] = 0x28;
        pixels.CopyPixels(tga, width * 4, 18);

        int channel = map switch
        {
            EmbeddedMap.Roughness => 1, // Green.
            EmbeddedMap.Metallic => 0, // Blue.
            EmbeddedMap.Occlusion => 2, // Red.
            _ => -1,
        };
        for (int pixel = 18; pixel < tga.Length; pixel += 4)
        {
            if (channel >= 0)
                tga[pixel] = tga[pixel + 1] = tga[pixel + 2] = tga[pixel + channel];
            tga[pixel + 3] = 255;
        }
        return tga;
    }

    private static MemoryStream FilterPng(ReadOnlySpan<byte> png, out int width, out int height)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (png.Length < 57 || !png[..8].SequenceEqual(signature) ||
            BinaryPrimitives.ReadUInt32BigEndian(png[8..]) != 13 || !png.Slice(12, 4).SequenceEqual("IHDR"u8))
            throw GlbDocument.Invalid("Invalid PNG header.");
        uint w = BinaryPrimitives.ReadUInt32BigEndian(png[16..]);
        uint h = BinaryPrimitives.ReadUInt32BigEndian(png[20..]);
        if (w is < 1 or > MaximumDimension || h is < 1 or > MaximumDimension ||
            png[24] != 8 || png[25] is not (2 or 6) || png.Slice(26, 3).ContainsAnyExcept((byte)0))
            throw GlbDocument.Invalid("Use a bounded noninterlaced 8-bit RGB or RGBA PNG.");
        width = (int)w;
        height = (int)h;

        // Pass only image-critical chunks to the inbox decoder. Embedded metadata never reaches it.
        var input = new MemoryStream(png.Length);
        using var compressedPixels = new MemoryStream();
        try
        {
            input.Write(png[..33]);
            bool seenData = false;
            bool dataEnded = false;
            for (int position = 33; position < png.Length;)
            {
                if (png.Length - position < 12)
                    throw GlbDocument.Invalid("Truncated PNG chunk.");
                uint length = BinaryPrimitives.ReadUInt32BigEndian(png[position..]);
                if (length > png.Length - position - 12)
                    throw GlbDocument.Invalid("PNG chunk exceeds its embedded buffer.");
                var type = png.Slice(position + 4, 4);
                var chunk = png.Slice(position, (int)length + 12);
                position += chunk.Length;
                if (type.SequenceEqual("IEND"u8))
                {
                    if (!seenData || length != 0 || position != png.Length)
                        throw GlbDocument.Invalid("Invalid PNG end chunk.");
                    VerifyInflateBound(compressedPixels, 1 + width * (png[25] == 2 ? 3 : 4), height);
                    input.Write(chunk);
                    input.Position = 0;
                    return input;
                }
                if (type.SequenceEqual("IDAT"u8))
                {
                    if (dataEnded)
                        throw GlbDocument.Invalid("PNG image data must be consecutive.");
                    seenData = true;
                    input.Write(chunk);
                    compressedPixels.Write(chunk.Slice(8, (int)length));
                    continue;
                }
                if ((type[0] & 32) == 0 && !type.SequenceEqual("PLTE"u8) || type.SequenceEqual("acTL"u8))
                    throw GlbDocument.Invalid("Unsupported critical or animated PNG chunk.");
                dataEnded = seenData;
            }
            throw GlbDocument.Invalid("Missing PNG end chunk.");
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    private static void VerifyInflateBound(MemoryStream compressed, int rowBytes, int height)
    {
        compressed.Position = 0;
        using var rows = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true);
        Span<byte> row = stackalloc byte[rowBytes];
        for (int y = 0; y < height; y++)
        {
            rows.ReadExactly(row);
            if (row[0] > 4)
                throw GlbDocument.Invalid("Unsupported PNG scanline filter.");
        }
        if (rows.ReadByte() != -1)
            throw GlbDocument.Invalid("PNG decoding exceeds its declared dimensions.");
    }
}

internal sealed record CookedMap(string AssetId, AssetFile Asset, string EmbeddedSourceSha256);

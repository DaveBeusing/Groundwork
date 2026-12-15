using System.IO;
using System.Text.Json;
using Groundwork.Rendering.Textures;

// Optional previous bundles are trusted local build caches. Payload hashes and current-source
// verification detect corruption; a malicious producer can forge an entire cache and its hashes.
// Verify received bundles by cooking cleanly, without the previous-bundle argument.
internal sealed class PreviousTextures(string directory)
{
    private const int ManifestLimit = 1024 * 1024;
    private const int MaterialLimit = 64 * 1024;
    private const int TextureLimit = 6 * 1024 * 1024;
    private readonly Dictionary<(string Source, EmbeddedMap Map), string> _entries = [];

    internal int ReusedTextures { get; private set; }

    internal static PreviousTextures Load(string source)
    {
        string root = Path.GetFullPath(source);
        var cache = new PreviousTextures(root);
        try
        {
            if ((File.GetAttributes(root) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return cache;
            byte[]? contents = ReadBounded(Path.Combine(root, "manifest.json"), ManifestLimit);
            if (contents is null)
                return cache;
            using var manifest = JsonDocument.Parse(contents, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            var document = manifest.RootElement;
            if (document.GetProperty("importer").GetString() != "Groundwork.StaticGlbCooker" ||
                document.GetProperty("version").GetInt32() != 1 ||
                document.GetProperty("textureRecipeVersion").GetInt32() != 1)
                return cache;
            var materials = document.GetProperty("materials");
            if (materials.GetArrayLength() > 64)
                return cache;
            foreach (var descriptor in materials.EnumerateArray())
            {
                string? digest = Hash(descriptor.GetProperty("sha256"));
                byte[]? bytes = cache.ReadAsset(digest, ".gwmat", MaterialLimit);
                if (bytes is null)
                    continue;
                using var material = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
                var maps = material.RootElement.GetProperty("textures");
                foreach (var (name, map) in MapNames)
                {
                    if (!maps.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null)
                        continue;
                    string? sourceDigest = Hash(item.GetProperty("embeddedSourceSha256"));
                    string? assetDigest = Hash(item.GetProperty("asset").GetProperty("sha256"));
                    if (sourceDigest is not null && assetDigest is not null &&
                        item.GetProperty("assetId").GetString() == "sha256:" + assetDigest)
                        cache._entries.TryAdd((sourceDigest, map), assetDigest);
                }
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            cache._entries.Clear();
        }
        return cache;
    }

    internal CookedTexture? Reuse(string sourceDigest, EmbeddedMap map, ReadOnlySpan<byte> decodedSource,
        int width, int height, TextureCookRecipe recipe, TextureLimits limits)
    {
        if (_entries.TryGetValue((sourceDigest, map), out string? digest))
        {
            byte[]? bytes = ReadAsset(digest, ".gwtx", TextureLimit);
            if (bytes is not null && TextureCooker.ReadCooked(bytes, "sha256:" + digest, limits, out var candidate) == TextureCookError.None &&
                candidate is not null && candidate.SourceFormat == TextureSourceFormat.Tga32 &&
                candidate.Format == TextureFormat.Rgba8 && candidate.Width == width && candidate.Height == height &&
                candidate.ColorSpace == recipe.ColorSpace && candidate.Semantic == recipe.Semantic &&
                candidate.AlphaMaskCutoff.HasValue == recipe.AlphaMaskCutoff.HasValue &&
                BitConverter.SingleToInt32Bits(candidate.AlphaMaskCutoff.GetValueOrDefault()) ==
                    BitConverter.SingleToInt32Bits(recipe.AlphaMaskCutoff.GetValueOrDefault()) &&
                candidate.Mips.Length == recipe.MipCount && candidate.SourceDigest == "sha256:" + AssetBundle.Hash(decodedSource))
            {
                ReusedTextures++;
                return candidate;
            }
        }
        return null;
    }

    private byte[]? ReadAsset(string? digest, string extension, int maximumLength)
    {
        if (digest is null)
            return null;
        try
        {
            // Ignore every path supplied by a manifest, including material and texture paths.
            byte[]? bytes = ReadBounded(Path.Combine(directory, digest + extension), maximumLength);
            return bytes is not null && AssetBundle.Hash(bytes) == digest ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static byte[]? ReadBounded(string path, int maximumLength)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            return null;
        using var file = File.OpenRead(path);
        if (file.Length < 1 || file.Length > maximumLength)
            return null;
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return file.ReadByte() == -1 ? bytes : null;
    }

    private static string? Hash(JsonElement property)
    {
        string? value = property.ValueKind == JsonValueKind.String ? property.GetString() : null;
        return value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? value : null;
    }

    private static readonly (string Name, EmbeddedMap Map)[] MapNames =
    [
        ("baseColor", EmbeddedMap.BaseColor), ("emissive", EmbeddedMap.Emissive),
        ("roughness", EmbeddedMap.Roughness), ("metallic", EmbeddedMap.Metallic),
        ("ambientOcclusion", EmbeddedMap.Occlusion), ("normal", EmbeddedMap.Normal),
    ];
}

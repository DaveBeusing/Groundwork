using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length is not (4 or 5))
        {
            Console.Error.WriteLine("Usage: StaticGlbCooker <source.glb> <new-output-directory> <source-identity> <license-expression> [previous-bundle-directory]");
            return 2;
        }

        try
        {
            string output = Path.GetFullPath(args[1]);
            if (Path.Exists(output))
                throw new IOException("Choose an output directory that does not already exist.");
            string identity = ValidateProvenance(args[2], 512);
            string license = ValidateProvenance(args[3], 128);
            using var input = File.OpenRead(args[0]);
            if (input.Length is < 28 or > GlbDocument.MaximumSourceBytes)
                throw GlbDocument.Invalid("GLB source length exceeds the import range.");
            byte[] source = new byte[(int)input.Length];
            input.ReadExactly(source);
            if (input.ReadByte() != -1)
                throw GlbDocument.Invalid("Source length changed during the import.");

            using var document = GlbDocument.Parse(source);
            var bundle = new AssetBundle();
            var previous = args.Length == 5 ? PreviousGeometry.Load(args[4]) : null;
            var previousTextures = args.Length == 5 ? PreviousTextures.Load(args[4]) : null;
            CookResult result = StaticAssetCooker.Cook(document, bundle, previous, previousTextures);
            var manifest = new
            {
                version = 1,
                importer = "Groundwork.StaticGlbCooker",
                importerVersion = 1,
                parser = new { name = "SharpGLTF.Core", version = "1.0.7" },
                dependencyGraphVersion = 1,
                textureRecipeVersion = 1,
                dependencies = bundle.Dependencies(),
                source = new { identity, licenseExpression = license, sha256 = AssetBundle.Hash(source) },
                settings = new { coordinateSystem = "glTF2-Y-up", geometry = "WORB-1", vertexAttributes = "GWVA-1", pngLimit = 1024 },
                result.Primitives,
                result.Materials,
                assets = bundle.Describe(),
            };
            byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestOptions);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            bundle.Publish(output, manifestBytes);
            if (previous is not null)
                Console.Error.WriteLine($"Previous bundle reuse: {previous.ReusedMeshes} geometry, {previous.ReusedAttributes} vertex attributes.");
            if (previousTextures is not null)
                Console.Error.WriteLine($"Previous bundle reuse: {previousTextures.ReusedTextures} textures.");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
            InvalidOperationException or JsonException or NotSupportedException or UnauthorizedAccessException or FormatException)
        {
            Console.Error.WriteLine($"Static GLB cook rejected: {error.Message}");
            return 1;
        }
    }

    private static string ValidateProvenance(string value, int limit)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || value.Any(char.IsControl))
            throw GlbDocument.Invalid("A bounded source identity and license expression are required.");
        return value;
    }
}

internal sealed class AssetBundle
{
    private const int MaximumOutputBytes = 64 * 1024 * 1024;
    private readonly SortedDictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private int _total;

    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal AssetFile Add(string suffix, byte[] bytes)
    {
        string hash = Hash(bytes);
        string filename = hash + suffix;
        var asset = new AssetFile(filename, hash, bytes.Length);
        if (_files.ContainsKey(filename))
            return asset;
        if (bytes.Length > MaximumOutputBytes - _total)
            throw GlbDocument.Invalid("Cooked output exceeds the bundle byte limit.");
        _files.Add(filename, bytes);
        _total += bytes.Length;
        return asset;
    }

    internal AssetFile[] Describe() =>
        _files.Select(pair => new AssetFile(pair.Key, Path.GetFileNameWithoutExtension(pair.Key), pair.Value.Length)).ToArray();

    // Geometry never depends on materials or textures. Material edges are derived from
    // the serialized descriptor actually published, not from caller-provided paths.
    internal object[] Dependencies() => _files.Select(pair =>
    {
        string[] dependencies = [];
        if (pair.Key.EndsWith(".gwmat", StringComparison.Ordinal))
        {
            using var material = JsonDocument.Parse(pair.Value);
            dependencies = material.RootElement.GetProperty("textures").EnumerateObject()
                .Where(map => map.Value.ValueKind == JsonValueKind.Object)
                .Select(map => map.Value.GetProperty("asset").GetProperty("file").GetString()!)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        }
        return (object)new { file = pair.Key, dependsOn = dependencies };
    }).ToArray();

    internal void Publish(string output, byte[] manifest)
    {
        if (manifest.Length > MaximumOutputBytes - _total)
            throw GlbDocument.Invalid("Manifest exceeds the bundle byte limit.");
        string parent = Path.GetDirectoryName(output) ?? throw new IOException("The destination needs a parent directory.");
        string staging = Path.Combine(parent, $".groundwork-glb-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var written = new List<string>();
        try
        {
            foreach (var file in _files)
                Write(file.Key, file.Value);
            Write("manifest.json", manifest);
            Directory.Move(staging, output);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                foreach (string path in written)
                    File.Delete(path);
                Directory.Delete(staging);
            }
        }

        void Write(string name, byte[] bytes)
        {
            string path = Path.Combine(staging, name);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            written.Add(path);
            file.Write(bytes);
        }
    }
}

internal sealed record AssetFile(string File, string Sha256, int Bytes);

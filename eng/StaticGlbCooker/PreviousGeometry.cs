using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

// A previous manifest only proposes content. No cached bytes are returned until both
// their identity and their equivalence to the current source have been checked.
internal sealed class PreviousGeometry(string directory)
{
    private const int ManifestLimit = 1024 * 1024;
    private readonly Dictionary<(int Mesh, int Primitive), (string? Geometry, string? Attributes)> _entries = [];

    internal int ReusedMeshes { get; private set; }
    internal int ReusedAttributes { get; private set; }

    internal static PreviousGeometry Load(string source)
    {
        string root = Path.GetFullPath(source);
        var cache = new PreviousGeometry(root);
        try
        {
            if ((File.GetAttributes(root) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return cache;
            byte[]? contents = ReadBounded(Path.Combine(root, "manifest.json"), ManifestLimit);
            if (contents is null)
                return cache;
            using var manifest = JsonDocument.Parse(contents, new JsonDocumentOptions { MaxDepth = 16 });
            var document = manifest.RootElement;
            if (document.GetProperty("importer").GetString() != "Groundwork.StaticGlbCooker" ||
                document.GetProperty("version").GetInt32() != 1 ||
                document.GetProperty("importerVersion").GetInt32() != 1)
                return cache;
            var primitives = document.GetProperty("primitives");
            if (primitives.GetArrayLength() > 64)
                return cache;
            foreach (var entry in primitives.EnumerateArray())
            {
                int mesh = entry.GetProperty("mesh").GetInt32();
                int primitive = entry.GetProperty("primitive").GetInt32();
                var digests = (Digest(entry, "geometry"), Digest(entry, "vertexAttributes"));
                if (mesh is < 0 or >= 32 || primitive is < 0 or >= 64 ||
                    !cache._entries.TryAdd((mesh, primitive), digests))
                    throw new InvalidDataException("Invalid cached primitive index.");
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            cache._entries.Clear();
        }
        return cache;
    }

    internal byte[]? ReuseMesh(int mesh, int primitive, GlbDocument.Accessor positions, GlbDocument.Accessor indices)
    {
        if (!_entries.TryGetValue((mesh, primitive), out var entry))
            return null;
        byte[]? bytes = ReadAsset(entry.Geometry, ".worb", 16 + 12 * positions.Count + 4 * indices.Count);
        if (bytes is null || !HeaderMatches(bytes, "WORB"u8, positions.Count, indices.Count))
            return null;
        int offset = 16;
        if (!MatchesAttribute(bytes, ref offset, positions, 3))
            return null;
        for (int index = 0; index < indices.Count; index++)
        {
            uint source = indices.ReadIndex(index);
            if (source >= positions.Count || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4)) != source)
                return null;
            offset += 4;
        }
        ReusedMeshes++;
        return bytes;
    }

    internal byte[]? ReuseAttributes(int mesh, int primitive, int vertexCount, GlbDocument.Accessor? normals,
        GlbDocument.Accessor? uv, GlbDocument.Accessor? tangents)
    {
        if (!_entries.TryGetValue((mesh, primitive), out var entry))
            return null;
        int flags = (normals.HasValue ? 1 : 0) | (uv.HasValue ? 2 : 0) | (tangents.HasValue ? 4 : 0);
        int floatsPerVertex = (normals.HasValue ? 3 : 0) + (uv.HasValue ? 2 : 0) + (tangents.HasValue ? 4 : 0);
        byte[]? bytes = ReadAsset(entry.Attributes, ".gwva", 16 + 4 * vertexCount * floatsPerVertex);
        if (bytes is null || !HeaderMatches(bytes, "GWVA"u8, vertexCount, flags))
            return null;
        int offset = 16;
        if (!MatchesAttribute(bytes, ref offset, normals, 3) ||
            !MatchesAttribute(bytes, ref offset, uv, 2) ||
            !MatchesAttribute(bytes, ref offset, tangents, 4))
            return null;
        ReusedAttributes++;
        return bytes;
    }

    private byte[]? ReadAsset(string? digest, string extension, int expectedLength)
    {
        if (digest is null)
            return null;
        // Build the path from a strict hexadecimal digest, ignoring all manifest paths.
        try
        {
            byte[]? bytes = ReadBounded(Path.Combine(directory, digest + extension), expectedLength);
            return bytes is not null && bytes.Length == expectedLength && AssetBundle.Hash(bytes) == digest
                ? bytes : null;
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

    private static string? Digest(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var descriptor) || descriptor.ValueKind != JsonValueKind.Object ||
            !descriptor.TryGetProperty("sha256", out var property) || property.ValueKind != JsonValueKind.String)
            return null;
        string? value = property.GetString();
        return value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? value : null;
    }

    private static bool HeaderMatches(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> magic, int first, int second) =>
        bytes[..4].SequenceEqual(magic) &&
        BinaryPrimitives.ReadInt32LittleEndian(bytes[4..8]) == 1 &&
        BinaryPrimitives.ReadInt32LittleEndian(bytes[8..12]) == first &&
        BinaryPrimitives.ReadInt32LittleEndian(bytes[12..16]) == second;

    private static bool MatchesAttribute(ReadOnlySpan<byte> bytes, ref int offset, GlbDocument.Accessor? attribute,
        int components)
    {
        if (attribute is not GlbDocument.Accessor source)
            return true;
        for (int index = 0; index < source.Count; index++)
        {
            for (int component = 0; component < components; component++)
            {
                int expected = BitConverter.SingleToInt32Bits(source.ReadFloat(index, component));
                if (BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offset, 4)) != expected)
                    return false;
                offset += 4;
            }
        }
        return true;
    }
}

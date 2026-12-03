using System.IO;
using System.Buffers.Binary;
using System.Text.Json;
using Groundwork.Rendering;
using SharpGLTF.Schema2;
using SharpGLTF.Validation;

internal sealed class GlbDocument : IDisposable
{
    internal const int MaximumSourceBytes = 64 * 1024 * 1024;
    private const int MaximumJsonBytes = 2 * 1024 * 1024;
    private readonly JsonDocument _json;
    private readonly ReadOnlyMemory<byte> _binary;
    private readonly BufferView[] _views;
    private readonly JsonElement[] _accessors;

    private GlbDocument(JsonDocument json, ReadOnlyMemory<byte> binary)
    {
        _json = json;
        var root = json.RootElement;
        var asset = Required(root, "asset", JsonValueKind.Object);
        if (Required(asset, "version", JsonValueKind.String).GetString() != "2.0")
            throw Invalid("Only glTF 2.0 is supported.");
        if (asset.TryGetProperty("minVersion", out var minimumVersion) &&
            (minimumVersion.ValueKind != JsonValueKind.String || minimumVersion.GetString() != "2.0"))
            throw Invalid("The asset minimum version is unsupported.");
        RejectNonempty(root, "extensions", "extensionsUsed", "extensionsRequired", "animations", "skins", "cameras");

        var buffers = Array(root, "buffers", 1);
        if (buffers.Length != 1 || buffers[0].TryGetProperty("uri", out _))
            throw Invalid("Exactly one embedded buffer is required.");
        int dataLength = Integer(buffers[0], "byteLength", 1, binary.Length);
        if (binary.Length - dataLength > 3 || binary.Span[dataLength..].ContainsAnyExcept((byte)0))
            throw Invalid("Invalid BIN padding.");
        _binary = binary[..dataLength];
        _views = Array(root, "bufferViews", 512).Select(ParseView).ToArray();
        _accessors = Array(root, "accessors", 512);

        // Images may never resolve a URI, even when the offending image is unused.
        foreach (var image in Array(root, "images", 64, optional: true))
        {
            if (image.TryGetProperty("uri", out _))
                throw Invalid("External and data-URI images are unsupported.");
        }
    }

    internal JsonElement Root => _json.RootElement;

    public void Dispose() => _json.Dispose();

    internal static GlbDocument Parse(byte[] source)
    {
        if (source.Length < 28 || source.Length > MaximumSourceBytes ||
            ReadUInt32(source, 0) != 0x46546c67 || ReadUInt32(source, 4) != 2 ||
            ReadUInt32(source, 8) != source.Length)
            throw Invalid("Invalid GLB 2.0 header or source length.");

        int position = 12;
        var json = ReadChunk(source, ref position, 0x4e4f534a, MaximumJsonBytes);
        var bin = ReadChunk(source, ref position, 0x004e4942, MaximumSourceBytes);
        if (position != source.Length)
            throw Invalid("Expected exactly one JSON and one BIN chunk.");

        var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        try
        {
            VerifyUniqueProperties(document.RootElement);
            var bounded = new GlbDocument(document, bin);
            bounded.VerifyParserInputs();
            // ReadGLB has a throwing satellite resolver; it cannot open files or URLs.
            // Keep the canonical byte extractor separate from the parser's object model.
            try
            {
                using var stream = new MemoryStream(source, writable: false);
                _ = ModelRoot.ReadGLB(stream, new ReadSettings { Validation = ValidationMode.Strict });
            }
            catch (Exception error) when (error is ModelException or ArgumentException or InvalidOperationException)
            {
                // Parser diagnostics may contain attacker-controlled names/newlines.
                throw Invalid("SharpGLTF rejected the static GLB schema or content.");
            }
            return bounded;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private void VerifyParserInputs()
    {
        // Bound every schema collection before the third-party parser, including unused data.
        _ = Array(Root, "meshes", 32);
        _ = Array(Root, "nodes", 32, optional: true);
        _ = Array(Root, "scenes", 1, optional: true);
        _ = Array(Root, "materials", 64, optional: true);
        _ = Array(Root, "textures", 64, optional: true);
        _ = Array(Root, "samplers", 64, optional: true);
        long records = 0;
        for (int index = 0; index < _accessors.Length; index++)
        {
            var entry = _accessors[index];
            string type = Required(entry, "type", JsonValueKind.String).GetString()!;
            records += ReadAccessor(index, type, type == "SCALAR").Count;
            if (records > 2_000_000)
                throw Invalid("Aggregate accessor record limit exceeded.");
        }
        int primitives = 0;
        foreach (var mesh in Array(Root, "meshes", 32))
        {
            foreach (var primitive in Array(mesh, "primitives", 64 - primitives))
            {
                primitives++;
                var attributes = Required(primitive, "attributes", JsonValueKind.Object);
                if (attributes.EnumerateObject().Count() > 4)
                    throw Invalid("Too many vertex attributes.");
            }
        }
        for (int image = 0; image < Array(Root, "images", 64, optional: true).Length; image++)
            _ = ReadImage(image);
    }

    internal ReadOnlyMemory<byte> ReadImage(int index)
    {
        var image = At(Array(Root, "images", 64), index, "image");
        if (Required(image, "mimeType", JsonValueKind.String).GetString() is not "image/png")
            throw Invalid("Only embedded PNG images are supported.");
        var view = At(_views, Integer(image, "bufferView", 0, _views.Length - 1), "image buffer view");
        if (view.Stride != 0 || view.Length > 8 * 1024 * 1024)
            throw Invalid("Invalid embedded image view.");
        return _binary.Slice(view.Offset, view.Length);
    }

    internal Accessor ReadAccessor(int index, string type, bool indices)
    {
        var entry = At(_accessors, index, "accessor");
        if (entry.TryGetProperty("sparse", out _) || Boolean(entry, "normalized", false))
            throw Invalid("Sparse or normalized accessors are unsupported.");
        if (Required(entry, "type", JsonValueKind.String).GetString() != type)
            throw Invalid($"Expected accessor type {type}.");
        int component = Integer(entry, "componentType", 5121, 5126);
        int componentSize = component switch
        {
            5121 when indices => 1,
            5123 when indices => 2,
            5125 when indices => 4,
            5126 when !indices => 4,
            _ => throw Invalid("Unsupported accessor component type."),
        };
        int elementSize = (type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => throw Invalid("Unknown accessor type.") }) * componentSize;
        var view = At(_views, Integer(entry, "bufferView", 0, _views.Length - 1), "accessor buffer view");
        int count = Integer(entry, "count", 1, indices ? RenderMesh.MaximumIndexCount : RenderMesh.MaximumVertexCount);
        int offset = Integer(entry, "byteOffset", 0, view.Length, 0);
        int stride = view.Stride == 0 ? elementSize : view.Stride;
        if ((indices && view.Stride != 0) || stride < elementSize ||
            offset % componentSize != 0 || (view.Offset + offset) % componentSize != 0 ||
            offset + (long)(count - 1) * stride + elementSize > view.Length)
            throw Invalid("Accessor is misaligned or exceeds its buffer view.");

        return new Accessor(_binary[(view.Offset + offset)..], count, stride, componentSize);
    }

    private BufferView ParseView(JsonElement data)
    {
        _ = Integer(data, "buffer", 0, 0);
        int offset = Integer(data, "byteOffset", 0, _binary.Length, 0);
        int length = Integer(data, "byteLength", 1, _binary.Length - offset);
        int stride = Integer(data, "byteStride", 4, 252, 0);
        if (stride % 4 != 0)
            throw Invalid("An interleaved vertex stride must be a multiple of four.");
        return new BufferView(offset, length, stride);
    }

    private static ReadOnlyMemory<byte> ReadChunk(byte[] source, ref int offset, uint type, int maximum)
    {
        if (source.Length - offset < 8)
            throw Invalid("Truncated GLB chunk.");
        uint length = ReadUInt32(source, offset);
        if (length == 0 || length > maximum || length % 4 != 0 || length > source.Length - offset - 8 ||
            ReadUInt32(source, offset + 4) != type)
            throw Invalid("Invalid GLB chunk type, size, or alignment.");
        offset += 8;
        var chunk = source.AsMemory(offset, (int)length);
        offset += chunk.Length;
        return chunk;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    private static void VerifyUniqueProperties(JsonElement value, bool isExtras = false)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                VerifyUniqueProperties(item, isExtras);
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw Invalid("Duplicate JSON property.");
                if (!isExtras && property.NameEquals("extensions") &&
                    (property.Value.ValueKind != JsonValueKind.Object || property.Value.EnumerateObject().Any()))
                    throw Invalid("glTF extensions are unsupported.");
                VerifyUniqueProperties(property.Value, isExtras || property.NameEquals("extras"));
            }
        }
    }

    internal static JsonElement Required(JsonElement element, string name, JsonValueKind kind)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value) || value.ValueKind != kind)
            throw Invalid($"Expected {kind} property '{name}'.");
        return value;
    }

    internal static JsonElement OptionalObject(JsonElement element, string name) =>
        element.TryGetProperty(name, out _) ? Required(element, name, JsonValueKind.Object) : default;

    internal static JsonElement[] Array(JsonElement element, string name, int max, bool optional = false)
    {
        if (optional && !element.TryGetProperty(name, out _))
            return [];
        var array = Required(element, name, JsonValueKind.Array);
        if (array.GetArrayLength() > max)
            throw Invalid($"'{name}' exceeds the element limit.");
        return array.EnumerateArray().ToArray();
    }

    internal static T At<T>(T[] array, int index, string name) =>
        (uint)index < (uint)array.Length ? array[index] : throw Invalid($"Invalid {name} index.");

    internal static int Integer(JsonElement value, string name, int min, int max, int? fallback = null)
    {
        if (!value.TryGetProperty(name, out var element) && fallback is int defaultValue)
            return defaultValue;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int result) || result < min || result > max)
            throw Invalid($"'{name}' is not a bounded integer.");
        return result;
    }

    internal static float Float(JsonElement value, string name, float fallback, float maximum = 1)
    {
        if (value.ValueKind == JsonValueKind.Undefined || !value.TryGetProperty(name, out var element))
            return fallback;
        return Finite(element, 0, maximum, name);
    }

    internal static float Finite(JsonElement element, float minimum, float maximum, string name)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetSingle(out float result) ||
            !float.IsFinite(result) || result < minimum || result > maximum)
            throw Invalid($"'{name}' is not a bounded finite number.");
        return result == 0 ? 0 : result;
    }

    internal static bool Boolean(JsonElement element, string name, bool fallback)
    {
        if (!element.TryGetProperty(name, out var value))
            return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid($"'{name}' is not a boolean."),
        };
    }

    internal static void RejectNonempty(JsonElement value, params string[] names)
    {
        foreach (string name in names)
        {
            if (!value.TryGetProperty(name, out var element))
                continue;
            if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() == 0 ||
                element.ValueKind == JsonValueKind.Object && !element.EnumerateObject().Any())
                continue;
            throw Invalid($"'{name}' is unsupported.");
        }
    }

    internal static InvalidDataException Invalid(string message) => new(message);

    private readonly record struct BufferView(int Offset, int Length, int Stride);

    internal readonly record struct Accessor(ReadOnlyMemory<byte> Data, int Count, int Stride, int ComponentSize)
    {
        internal float ReadFloat(int index, int component)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(Data.Span[(index * Stride + component * sizeof(float))..]);
            if (!float.IsFinite(value) || MathF.Abs(value) > 1_000_000)
                throw Invalid("Nonfinite or out-of-range vertex attribute.");
            return value == 0 ? 0 : value;
        }

        internal uint ReadIndex(int index)
        {
            var bytes = Data.Span[(index * Stride)..];
            return ComponentSize switch
            {
                1 => bytes[0],
                2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
            };
        }
    }
}

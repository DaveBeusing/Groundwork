using System.Numerics;
using System.Text.Json;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.Assets;

/// <summary>Reads the strict version-one StaticGlbCooker material schema without IO or native allocation.</summary>
public static class CookedMaterialReader
{
    private static readonly string[] RootFields = ["version", "baseColor", "metallic", "roughness",
        "ambientOcclusion", "occlusionTextureStrength", "emissive", "normalStrength", "textures"];
    private static readonly string[] MapFields = ["baseColor", "emissive", "roughness", "metallic", "ambientOcclusion", "normal"];
    private static readonly string[] ReferenceFields = ["assetId", "asset", "embeddedSourceSha256"];
    private static readonly string[] AssetFields = ["file", "sha256", "bytes"];

    public static CookedAssetReadError Read(ReadOnlySpan<byte> source, string expectedSha256,
        CookedMaterialLimits limits, out CookedMaterial? result)
    {
        result = null;
        if (limits.MaxSourceBytes is <= 0 or > CookedMaterialLimits.MaximumSourceBytes ||
            limits.MaxTextureBytes <= 0 || source.Length > limits.MaxSourceBytes)
            return CookedAssetReadError.SourceLimit;
        var hashError = CookedAssetHash.Verify(source, expectedSha256);
        if (hashError != CookedAssetReadError.None)
            return hashError;

        try
        {
            using var document = JsonDocument.Parse(source.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (!HasExactFields(root, RootFields) || !root.GetProperty("version").TryGetInt32(out int version))
                return CookedAssetReadError.InvalidData;
            if (version != 1)
                return CookedAssetReadError.UnsupportedVersion;
            var maps = root.GetProperty("textures");
            if (!HasExactFields(maps, MapFields))
                return CookedAssetReadError.InvalidData;
            var references = new MaterialTextureReference?[6];
            var textures = new CookedMaterialTexture[6];
            int count = 0;
            for (int index = 0; index < MapFields.Length; index++)
            {
                var map = maps.GetProperty(MapFields[index]);
                if (map.ValueKind == JsonValueKind.Null)
                    continue;
                if (!TryReadTexture(map, (MaterialTextureSemantic)(index + 1), limits.MaxTextureBytes, out var texture))
                    return CookedAssetReadError.InvalidData;
                textures[count++] = texture!;
                references[index] = texture!.Reference;
            }
            var set = new MaterialTextureSet(references[0], references[1], references[2], references[3], references[4], references[5]);
            var descriptor = new PbrMaterialDescriptor(Vector(root.GetProperty("baseColor")),
                Number(root.GetProperty("metallic")), Number(root.GetProperty("roughness")),
                Number(root.GetProperty("ambientOcclusion")), Vector(root.GetProperty("emissive")),
                Number(root.GetProperty("normalStrength")), set, Number(root.GetProperty("occlusionTextureStrength")));
            result = new CookedMaterial(descriptor, expectedSha256, textures.AsSpan(0, count));
            return CookedAssetReadError.None;
        }
        catch (JsonException) { return CookedAssetReadError.InvalidData; }
        catch (InvalidOperationException) { return CookedAssetReadError.InvalidData; }
        catch (FormatException) { return CookedAssetReadError.InvalidData; }
        catch (ArgumentException) { return CookedAssetReadError.InvalidData; }
    }

    private static bool TryReadTexture(JsonElement map, MaterialTextureSemantic semantic, int maxBytes,
        out CookedMaterialTexture? texture)
    {
        texture = null;
        if (!HasExactFields(map, ReferenceFields))
            return false;
        var asset = map.GetProperty("asset");
        if (!HasExactFields(asset, AssetFields))
            return false;
        string? digest = asset.GetProperty("sha256").GetString();
        string? sourceDigest = map.GetProperty("embeddedSourceSha256").GetString();
        string? id = map.GetProperty("assetId").GetString();
        if (!CookedAssetHash.IsCanonical(digest) || !CookedAssetHash.IsCanonical(sourceDigest) ||
            asset.GetProperty("file").GetString() != digest + ".gwtx" ||
            !asset.GetProperty("bytes").TryGetInt32(out int bytes) || bytes <= 0 || bytes > maxBytes ||
            id is null)
            return false;
        texture = new(new MaterialTextureReference(semantic, id), digest!, bytes, sourceDigest!);
        return true;
    }

    // Fixed schemas use bounded bit masks, rejecting duplicate, unknown and absent properties at every level.
    private static bool HasExactFields(JsonElement element, string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        int seen = 0;
        foreach (var property in element.EnumerateObject())
        {
            int index = 0;
            while (index < fields.Length && !property.NameEquals(fields[index]))
                index++;
            if (index == fields.Length || (seen & (1 << index)) != 0)
                return false;
            seen |= 1 << index;
        }
        return seen == (1 << fields.Length) - 1;
    }

    private static float Number(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetSingle(out float value) || !float.IsFinite(value))
            throw new FormatException("Expected a finite material number.");
        return value;
    }

    private static Vector3 Vector(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 3)
            throw new FormatException("Expected three material channels.");
        return new(Number(element[0]), Number(element[1]), Number(element[2]));
    }
}

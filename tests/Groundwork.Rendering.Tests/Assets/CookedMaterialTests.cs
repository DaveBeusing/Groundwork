using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CookedMaterialTests
{
    private static readonly string Digest = new('a', 64);
    private static readonly string EmbeddedDigest = new('b', 64);
    private static readonly CookedMaterialLimits Limits = new(65536, 1024);
    private static readonly string[] Maps = ["baseColor", "emissive", "roughness", "metallic", "ambientOcclusion", "normal"];

    [TestMethod]
    public void ReadsAllSixSemanticsWithDistinctFileAndEmbeddedProvenance()
    {
        var source = Bytes(Fixture(allMaps: true));
        Assert.AreEqual(CookedAssetReadError.None, CookedMaterialReader.Read(source, Hash(source), Limits, out var material));
        Assert.IsNotNull(material);
        Assert.AreEqual(Hash(source), material.SourceSha256);
        Assert.AreEqual(new Vector3(0.1f, 0.2f, 0.3f), material.Descriptor.BaseColor);
        Assert.AreEqual(0.25f, material.Descriptor.Metallic);
        Assert.AreEqual(0.75f, material.Descriptor.Roughness);
        Assert.AreEqual(0.8f, material.Descriptor.AmbientOcclusion);
        Assert.AreEqual(0.35f, material.Descriptor.OcclusionTextureStrength);
        Assert.AreEqual(new Vector3(2, 0, 1), material.Descriptor.Emissive);
        Assert.AreEqual(0.5f, material.Descriptor.NormalStrength);
        Assert.HasCount(6, material.Textures.ToArray());
        MaterialTextureReference?[] slots = [material.Descriptor.Textures.BaseColor, material.Descriptor.Textures.Emissive,
            material.Descriptor.Textures.Roughness, material.Descriptor.Textures.Metallic,
            material.Descriptor.Textures.AmbientOcclusion, material.Descriptor.Textures.Normal];
        for (int i = 0; i < slots.Length; i++)
        {
            var texture = material.Textures[i];
            Assert.AreSame(slots[i], texture.Reference);
            Assert.AreEqual((MaterialTextureSemantic)(i + 1), texture.Reference.Semantic);
            Assert.AreEqual("sha256:" + EmbeddedDigest, texture.Reference.AssetId);
            Assert.AreEqual(Digest, texture.FileSha256);
            Assert.AreEqual(EmbeddedDigest, texture.EmbeddedSourceSha256);
            Assert.AreEqual(1024, texture.FileBytes);
        }
        Array.Fill(source, (byte)0);
        Assert.AreEqual(Digest, material.Textures[0].FileSha256);
        Assert.AreEqual(0.35f, material.Descriptor.OcclusionTextureStrength);
    }

    [TestMethod]
    public void AcceptsNullMapsAndEachSingleSemanticWithoutInventingOtherBindings()
    {
        var empty = Read(Fixture());
        Assert.IsTrue(empty.Textures.IsEmpty);
        Assert.AreEqual(MaterialTextureSet.Empty, empty.Descriptor.Textures);
        foreach (var name in Maps)
        {
            var fixture = Fixture();
            fixture["textures"]![name] = Map();
            var material = Read(fixture);
            Assert.AreEqual(1, material.Textures.Length);
            Assert.AreEqual((MaterialTextureSemantic)(Array.IndexOf(Maps, name) + 1), material.Textures[0].Reference.Semantic);
        }
    }

    [TestMethod]
    public void EnforcesSourceAndDigestBeforeJsonParsing()
    {
        var invalidJson = "{"u8.ToArray();
        Assert.AreEqual(CookedAssetReadError.SourceLimit, CookedMaterialReader.Read(invalidJson, "bad", default, out _));
        Assert.AreEqual(CookedAssetReadError.SourceLimit, CookedMaterialReader.Read(new byte[65537], "bad", Limits, out _));
        Assert.AreEqual(CookedAssetReadError.InvalidDigest, CookedMaterialReader.Read(invalidJson, "bad", Limits, out _));
        Assert.AreEqual(CookedAssetReadError.InvalidDigest, CookedMaterialReader.Read(invalidJson, Digest.ToUpperInvariant(), Limits, out _));
        Assert.AreEqual(CookedAssetReadError.DigestMismatch, CookedMaterialReader.Read(invalidJson, Digest, Limits, out _));
        Assert.AreEqual(CookedAssetReadError.InvalidData, CookedMaterialReader.Read(invalidJson, Hash(invalidJson), Limits, out _));
        var bytes = Bytes(Fixture());
        Assert.AreEqual(CookedAssetReadError.None, CookedMaterialReader.Read(bytes, Hash(bytes), new(bytes.Length, 1024), out _));
        Assert.AreEqual(CookedAssetReadError.SourceLimit, CookedMaterialReader.Read(bytes, Hash(bytes), new(bytes.Length - 1, 1024), out _));
    }

    [TestMethod]
    public void LimitsRequirePositiveBoundsAndEnforceSourceSafetyCeiling()
    {
        foreach (int value in new[] { -1, 0, 65537, int.MaxValue })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CookedMaterialLimits(value, 1));
        foreach (int value in new[] { -1, 0 })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CookedMaterialLimits(1, value));
    }

    [TestMethod]
    public void RejectsWrongVersionsTypesRangesMissingAndUnknownFields()
    {
        var version = Fixture(); version["version"] = 2;
        Reject(version, CookedAssetReadError.UnsupportedVersion);
        foreach (var name in new[] { "version", "baseColor", "metallic", "roughness", "ambientOcclusion",
            "occlusionTextureStrength", "emissive", "normalStrength", "textures" })
        {
            var missing = Fixture(); missing.Remove(name); Reject(missing);
            var wrong = Fixture(); wrong[name] = "wrong"; Reject(wrong);
            var nil = Fixture(); nil[name] = null; Reject(nil);
        }
        var unknown = Fixture(); unknown["extension"] = 1; Reject(unknown);
        foreach (var name in Maps)
        {
            var missing = Fixture(); missing["textures"]!.AsObject().Remove(name); Reject(missing);
            var wrong = Fixture(); wrong["textures"]![name] = false; Reject(wrong);
        }
        foreach (var name in new[] { "metallic", "roughness", "ambientOcclusion", "occlusionTextureStrength" })
        foreach (float bad in new[] { -0.01f, 1.01f })
        { var fixture = Fixture(); fixture[name] = bad; Reject(fixture); }
        foreach (var name in new[] { "baseColor", "emissive" })
        {
            var negative = Fixture(); negative[name] = new JsonArray(-1, 0, 0); Reject(negative);
            var shortArray = Fixture(); shortArray[name] = new JsonArray(0, 0); Reject(shortArray);
            var longArray = Fixture(); longArray[name] = new JsonArray(0, 0, 0, 0); Reject(longArray);
        }
        var highColor = Fixture(); highColor["baseColor"] = new JsonArray(2, 0, 0); Reject(highColor);
        var negativeNormal = Fixture(); negativeNormal["normalStrength"] = -1; Reject(negativeNormal);
        foreach (var name in new[] { "baseColor", "emissive", "metallic", "normalStrength" })
        {
            var text = Fixture().ToJsonString();
            string previous = Fixture()[name]!.ToJsonString();
            RejectText(text.Replace("\"" + name + "\":" + previous, "\"" + name + "\":" + (name is "baseColor" or "emissive" ? "[1e999,0,0]" : "1e999"), StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void RejectsMalformedDuplicateAndExcessivelyDeepJson()
    {
        foreach (var text in new[] { "{}", "[]", "null", "{", "/*comment*/{}", "{\"version\":1,}",
            new string('[', 12) + "0" + new string(']', 12), Fixture().ToJsonString() + "{}" })
            RejectText(text);
        foreach (var name in new[] { "version", "textures", "baseColor" })
        {
            string text = Fixture().ToJsonString();
            int location = text.IndexOf("\"" + name + "\":", StringComparison.Ordinal);
            RejectText(text.Insert(location, "\"" + name + "\":" + Fixture()[name]!.ToJsonString() + ","));
        }
        var full = Fixture(allMaps: true).ToJsonString();
        foreach (var field in new[] { "assetId", "asset", "embeddedSourceSha256", "file", "sha256", "bytes" })
        {
            string marker = "\"" + field + "\":";
            int index = full.IndexOf(marker, StringComparison.Ordinal);
            RejectText(full.Insert(index, marker + "null,"));
        }
        var duplicateMap = Fixture(allMaps: true).ToJsonString();
        // Insert an additional property in the textures object, independently of top-level baseColor.
        int mapsStart = duplicateMap.IndexOf('{', duplicateMap.IndexOf("\"textures\"", StringComparison.Ordinal)) + 1;
        RejectText(duplicateMap.Insert(mapsStart, "\"baseColor\":null,"));
    }

    [TestMethod]
    public void RejectsTextureMetadataThatCannotBeResolvedAsCanonicalSidecars()
    {
        foreach (var field in new[] { "assetId", "asset", "embeddedSourceSha256" })
        {
            var fixture = Fixture(allMaps: true); fixture["textures"]!["baseColor"]!.AsObject().Remove(field); Reject(fixture);
            fixture = Fixture(allMaps: true); fixture["textures"]!["baseColor"]![field] = 4; Reject(fixture);
        }
        foreach (var field in new[] { "file", "sha256", "bytes" })
        {
            var fixture = Fixture(allMaps: true); fixture["textures"]!["baseColor"]!["asset"]!.AsObject().Remove(field); Reject(fixture);
        }
        foreach (var file in new[] { "../" + Digest + ".gwtx", "C:/" + Digest + ".gwtx", Digest + ".GWTX", EmbeddedDigest + ".gwtx" })
        { var fixture = Fixture(allMaps: true); fixture["textures"]!["baseColor"]!["asset"]!["file"] = file; Reject(fixture); }
        foreach (var bytes in new[] { -1, 0, 1025 })
        { var fixture = Fixture(allMaps: true); fixture["textures"]!["baseColor"]!["asset"]!["bytes"] = bytes; Reject(fixture); }
        foreach (var digest in new[] { "bad", Digest.ToUpperInvariant(), Digest + "0", Digest[..^1] + "g" })
        foreach (var field in new[] { "sha256", "embeddedSourceSha256", "assetId" })
        {
            var fixture = Fixture(allMaps: true); var map = fixture["textures"]!["baseColor"]!;
            if (field == "sha256") map["asset"]![field] = digest;
            else map[field] = field == "assetId" ? "sha256:" + digest : digest;
            Reject(fixture);
        }
        foreach (var level in new[] { "map", "asset", "maps" })
        {
            var fixture = Fixture(allMaps: true);
            JsonNode target = level == "maps" ? fixture["textures"]! : level == "map" ? fixture["textures"]!["normal"]! : fixture["textures"]!["normal"]!["asset"]!;
            target["extra"] = 1; Reject(fixture);
        }
        var fractional = Fixture(allMaps: true); fractional["textures"]!["normal"]!["asset"]!["bytes"] = 1.5; Reject(fractional);
    }

    private static CookedMaterial Read(JsonObject fixture)
    {
        byte[] source = Bytes(fixture);
        Assert.AreEqual(CookedAssetReadError.None, CookedMaterialReader.Read(source, Hash(source), Limits, out var material));
        Assert.IsNotNull(material);
        return material;
    }

    private static void Reject(JsonObject fixture, CookedAssetReadError expected = CookedAssetReadError.InvalidData) =>
        RejectText(fixture.ToJsonString(), expected);

    private static void RejectText(string text, CookedAssetReadError expected = CookedAssetReadError.InvalidData)
    {
        byte[] source = Encoding.UTF8.GetBytes(text);
        Assert.AreEqual(expected, CookedMaterialReader.Read(source, Hash(source), Limits, out var material), text);
        Assert.IsNull(material);
    }

    private static byte[] Bytes(JsonObject fixture) => Encoding.UTF8.GetBytes(fixture.ToJsonString());
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static JsonObject Fixture(bool allMaps = false)
    {
        var maps = new JsonObject();
        foreach (string name in Maps) maps[name] = allMaps ? Map() : null;
        return new JsonObject { ["version"] = 1, ["baseColor"] = new JsonArray(0.1, 0.2, 0.3),
            ["metallic"] = 0.25, ["roughness"] = 0.75, ["ambientOcclusion"] = 0.8,
            ["occlusionTextureStrength"] = 0.35, ["emissive"] = new JsonArray(2, 0, 1),
            ["normalStrength"] = 0.5, ["textures"] = maps };
    }

    private static JsonObject Map() => new() { ["assetId"] = "sha256:" + EmbeddedDigest,
        ["asset"] = new JsonObject { ["file"] = Digest + ".gwtx", ["sha256"] = Digest, ["bytes"] = 1024 },
        ["embeddedSourceSha256"] = EmbeddedDigest };
}

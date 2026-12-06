using System.IO;
using System.Numerics;
using System.Text.Json;
using Groundwork.Rendering;
using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Materials;

internal static class StaticAssetCooker
{
    private const int MaximumPrimitives = 64;
    private const int MaximumVertices = 500_000;
    private const int MaximumIndices = 1_000_000;
    private static readonly CookedVertexAttributeLimits AttributeLimits = new(16 + RenderMesh.MaximumVertexCount * 36,
        RenderMesh.MaximumVertexCount * 36, RenderMesh.MaximumVertexCount);
    private static readonly CookedMaterialLimits MaterialLimits = new(16 * 1024, 6 * 1024 * 1024);
    private static readonly JsonSerializerOptions MaterialOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static CookResult Cook(GlbDocument document, AssetBundle bundle, PreviousGeometry? previous, PreviousTextures? previousTextures = null)
    {
        var root = document.Root;
        var meshes = GlbDocument.Array(root, "meshes", 32);
        if (meshes.Length == 0)
            throw GlbDocument.Invalid("A static asset requires at least one mesh.");
        VerifyScene(root, meshes.Length);
        var materialInputs = GlbDocument.Array(root, "materials", 64, optional: true);
        var textures = new EmbeddedTextures(document, bundle, previousTextures);
        var materials = new SortedDictionary<int, AssetFile>();
        var primitives = new List<CookedPrimitive>();
        int totalVertices = 0;
        int totalIndices = 0;
        for (int meshIndex = 0; meshIndex < meshes.Length; meshIndex++)
        {
            var mesh = meshes[meshIndex];
            GlbDocument.RejectNonempty(mesh, "extensions", "weights");
            var entries = GlbDocument.Array(mesh, "primitives", MaximumPrimitives - primitives.Count);
            if (entries.Length == 0)
                throw GlbDocument.Invalid("Empty meshes are unsupported.");
            for (int primitiveIndex = 0; primitiveIndex < entries.Length; primitiveIndex++)
            {
                var entry = entries[primitiveIndex];
                GlbDocument.RejectNonempty(entry, "extensions", "targets");
                _ = GlbDocument.Integer(entry, "mode", 4, 4, 4);
                var attributes = GlbDocument.Required(entry, "attributes", JsonValueKind.Object);
                foreach (var property in attributes.EnumerateObject())
                {
                    if (property.Name is not ("POSITION" or "NORMAL" or "TEXCOORD_0" or "TANGENT"))
                        throw GlbDocument.Invalid("Unsupported vertex attribute.");
                }

                var positions = document.ReadAccessor(GlbDocument.Integer(attributes, "POSITION", 0, 511), "VEC3", false);
                var indices = document.ReadAccessor(GlbDocument.Integer(entry, "indices", 0, 511), "SCALAR", true);
                totalVertices += positions.Count;
                totalIndices += indices.Count;
                if (totalVertices > MaximumVertices || totalIndices > MaximumIndices || indices.Count % 3 != 0)
                    throw GlbDocument.Invalid("Triangle topology or aggregate geometry limits exceeded.");
                var normal = ReadAttribute(document, attributes, "NORMAL", "VEC3", positions.Count);
                var uv = ReadAttribute(document, attributes, "TEXCOORD_0", "VEC2", positions.Count);
                var tangent = ReadAttribute(document, attributes, "TANGENT", "VEC4", positions.Count);
                if (tangent.HasValue && !normal.HasValue)
                    throw GlbDocument.Invalid("Tangents require vertex normals.");

                int materialIndex = GlbDocument.Integer(entry, "material", 0, materialInputs.Length - 1, -1);
                var material = materialIndex < 0 ? default : materialInputs[materialIndex];
                if (!uv.HasValue && MaterialUsesTextures(material))
                    throw GlbDocument.Invalid("A textured primitive requires TEXCOORD_0.");
                if (!materials.TryGetValue(materialIndex, out var cookedMaterial))
                {
                    cookedMaterial = CookMaterial(bundle, textures, material);
                    materials.Add(materialIndex, cookedMaterial);
                }

                var geometry = bundle.Add(".worb",
                    previous?.ReuseMesh(meshIndex, primitiveIndex, positions, indices) ?? EncodeMesh(positions, indices));
                AssetFile? vertexAttributes = null;
                if (normal.HasValue || uv.HasValue || tangent.HasValue)
                {
                    var attributeBytes = previous?.ReuseAttributes(meshIndex, primitiveIndex, positions.Count, normal, uv, tangent)
                        ?? EncodeAttributes(positions.Count, normal, uv, tangent);
                    if (CookedVertexAttributesReader.Read(attributeBytes, AssetBundle.Hash(attributeBytes), positions.Count,
                        AttributeLimits, out _) != CookedAssetReadError.None)
                        throw GlbDocument.Invalid("Vertex attributes do not satisfy the cooked consumer contract.");
                    vertexAttributes = bundle.Add(".gwva", attributeBytes);
                }
                primitives.Add(new CookedPrimitive(meshIndex, primitiveIndex, positions.Count, indices.Count / 3,
                    geometry, vertexAttributes, cookedMaterial));
            }
        }
        return new CookResult(primitives.ToArray(), materials.Values.ToArray());
    }

    private static void VerifyScene(JsonElement root, int meshCount)
    {
        var nodes = GlbDocument.Array(root, "nodes", 32, optional: true);
        var scenes = GlbDocument.Array(root, "scenes", 1, optional: true);
        if (nodes.Length == 0 && scenes.Length == 0 && !root.TryGetProperty("scene", out _))
            return;
        if (nodes.Length != meshCount || scenes.Length != 1)
            throw GlbDocument.Invalid("Use one scene with one static root node per mesh.");
        _ = GlbDocument.Integer(root, "scene", 0, 0, 0);
        var sceneNodes = GlbDocument.Array(scenes[0], "nodes", nodes.Length);
        if (sceneNodes.Length != nodes.Length)
            throw GlbDocument.Invalid("The scene must reference every static mesh node.");
        var visitedNodes = new HashSet<int>();
        var visitedMeshes = new HashSet<int>();
        foreach (var sceneNode in sceneNodes)
        {
            if (sceneNode.ValueKind != JsonValueKind.Number || !sceneNode.TryGetInt32(out int nodeIndex) || !visitedNodes.Add(nodeIndex))
                throw GlbDocument.Invalid("Invalid or duplicate root node.");
            var node = GlbDocument.At(nodes, nodeIndex, "node");
            GlbDocument.RejectNonempty(node, "extensions", "children", "weights", "skin", "camera");
            VerifyDefault(node, "matrix", [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
            VerifyDefault(node, "translation", [0, 0, 0]);
            VerifyDefault(node, "rotation", [0, 0, 0, 1]);
            VerifyDefault(node, "scale", [1, 1, 1]);
            if (!visitedMeshes.Add(GlbDocument.Integer(node, "mesh", 0, meshCount - 1)))
                throw GlbDocument.Invalid("Use exactly one node per mesh.");
        }
    }

    private static void VerifyDefault(JsonElement node, string name, ReadOnlySpan<float> expected)
    {
        if (!node.TryGetProperty(name, out _))
            return;
        var values = GlbDocument.Array(node, name, expected.Length);
        if (values.Length != expected.Length)
            throw GlbDocument.Invalid($"Invalid '{name}' transform.");
        for (int i = 0; i < values.Length; i++)
        {
            _ = GlbDocument.Finite(values[i], expected[i], expected[i], $"identity '{name}' transform");
        }
    }

    private static GlbDocument.Accessor? ReadAttribute(GlbDocument doc, JsonElement attributes, string name,
        string type, int expectedCount)
    {
        if (!attributes.TryGetProperty(name, out _))
            return null;
        var value = doc.ReadAccessor(GlbDocument.Integer(attributes, name, 0, 511), type, false);
        if (value.Count != expectedCount)
            throw GlbDocument.Invalid($"'{name}' must supply one record per vertex.");
        return value;
    }

    private static byte[] EncodeMesh(GlbDocument.Accessor positions, GlbDocument.Accessor indices)
    {
        var vertices = new Vector3[positions.Count];
        var triangles = new uint[indices.Count];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = new Vector3(positions.ReadFloat(i, 0), positions.ReadFloat(i, 1), positions.ReadFloat(i, 2));
        for (int i = 0; i < triangles.Length; i++)
            triangles[i] = indices.ReadIndex(i);
        var mesh = RenderMesh.Create(vertices, triangles);
        using var stream = new MemoryStream(16 + vertices.Length * 12 + triangles.Length * 4);
        using var output = new BinaryWriter(stream);
        output.Write("WORB"u8);
        output.Write(1);
        output.Write(mesh.Positions.Length);
        output.Write(mesh.Indices.Length);
        foreach (var position in mesh.Positions)
        {
            output.Write(position.X);
            output.Write(position.Y);
            output.Write(position.Z);
        }
        foreach (uint index in mesh.Indices)
            output.Write(index);
        return stream.ToArray();
    }

    private static byte[] EncodeAttributes(int vertexCount, GlbDocument.Accessor? normals,
        GlbDocument.Accessor? uv, GlbDocument.Accessor? tangents)
    {
        using var stream = new MemoryStream();
        using var output = new BinaryWriter(stream);
        output.Write("GWVA"u8);
        output.Write(1);
        output.Write(vertexCount);
        output.Write((normals.HasValue ? 1 : 0) | (uv.HasValue ? 2 : 0) | (tangents.HasValue ? 4 : 0));
        WriteAttribute(normals, 3);
        WriteAttribute(uv, 2);
        WriteAttribute(tangents, 4);
        return stream.ToArray();

        void WriteAttribute(GlbDocument.Accessor? attribute, int components)
        {
            if (attribute is not GlbDocument.Accessor source)
                return;
            for (int vertex = 0; vertex < vertexCount; vertex++)
            {
                for (int component = 0; component < components; component++)
                    output.Write(source.ReadFloat(vertex, component));
            }
        }
    }

    private static bool MaterialUsesTextures(JsonElement material)
    {
        if (material.ValueKind == JsonValueKind.Undefined)
            return false;
        var pbr = GlbDocument.OptionalObject(material, "pbrMetallicRoughness");
        return material.TryGetProperty("normalTexture", out _) || material.TryGetProperty("occlusionTexture", out _) ||
            material.TryGetProperty("emissiveTexture", out _) || pbr.ValueKind != JsonValueKind.Undefined &&
            (pbr.TryGetProperty("baseColorTexture", out _) || pbr.TryGetProperty("metallicRoughnessTexture", out _));
    }

    private static AssetFile CookMaterial(AssetBundle bundle, EmbeddedTextures textures, JsonElement source)
    {
        JsonElement pbr = default;
        if (source.ValueKind != JsonValueKind.Undefined)
        {
            GlbDocument.RejectNonempty(source, "extensions");
            if (source.TryGetProperty("alphaMode", out _) &&
                GlbDocument.Required(source, "alphaMode", JsonValueKind.String).GetString() != "OPAQUE")
                throw GlbDocument.Invalid("Only opaque materials are supported.");
            if (GlbDocument.Boolean(source, "doubleSided", false))
                throw GlbDocument.Invalid("Double-sided materials are unsupported.");
            pbr = GlbDocument.OptionalObject(source, "pbrMetallicRoughness");
        }

        var baseColor = ReadColor(pbr, "baseColorFactor", Vector3.One, alpha: true);
        var emissive = ReadColor(source, "emissiveFactor", Vector3.Zero, alpha: false);
        var normal = source.ValueKind == JsonValueKind.Undefined ? default : GlbDocument.OptionalObject(source, "normalTexture");
        var occlusion = source.ValueKind == JsonValueKind.Undefined ? default : GlbDocument.OptionalObject(source, "occlusionTexture");
        var maps = new
        {
            baseColor = textures.Cook(pbr, "baseColorTexture", EmbeddedMap.BaseColor),
            emissive = textures.Cook(source, "emissiveTexture", EmbeddedMap.Emissive),
            roughness = textures.Cook(pbr, "metallicRoughnessTexture", EmbeddedMap.Roughness),
            metallic = textures.Cook(pbr, "metallicRoughnessTexture", EmbeddedMap.Metallic),
            ambientOcclusion = textures.Cook(source, "occlusionTexture", EmbeddedMap.Occlusion),
            normal = textures.Cook(source, "normalTexture", EmbeddedMap.Normal),
        };
        var material = new PbrMaterialDescriptor(baseColor, GlbDocument.Float(pbr, "metallicFactor", 1),
            GlbDocument.Float(pbr, "roughnessFactor", 1), 1, emissive, GlbDocument.Float(normal, "scale", 1, 16),
            occlusionTextureStrength: GlbDocument.Float(occlusion, "strength", 1));
        var materialBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            baseColor = new[] { material.BaseColor.X, material.BaseColor.Y, material.BaseColor.Z },
            metallic = material.Metallic,
            roughness = material.Roughness,
            ambientOcclusion = material.AmbientOcclusion,
            occlusionTextureStrength = material.OcclusionTextureStrength,
            emissive = new[] { material.Emissive.X, material.Emissive.Y, material.Emissive.Z },
            normalStrength = material.NormalStrength,
            textures = maps,
        }, MaterialOptions);
        if (CookedMaterialReader.Read(materialBytes, AssetBundle.Hash(materialBytes), MaterialLimits, out _) != CookedAssetReadError.None)
            throw GlbDocument.Invalid("Material does not satisfy the cooked consumer contract.");
        return bundle.Add(".gwmat", materialBytes);
    }

    private static Vector3 ReadColor(JsonElement item, string name, Vector3 fallback, bool alpha)
    {
        if (item.ValueKind == JsonValueKind.Undefined || !item.TryGetProperty(name, out _))
            return fallback;
        int count = alpha ? 4 : 3;
        var channels = GlbDocument.Array(item, name, count);
        if (channels.Length != count)
            throw GlbDocument.Invalid($"Invalid '{name}' length.");
        if (alpha)
            _ = GlbDocument.Finite(channels[3], 0, 1, name);
        return new Vector3(GlbDocument.Finite(channels[0], 0, 1, name), GlbDocument.Finite(channels[1], 0, 1, name),
            GlbDocument.Finite(channels[2], 0, 1, name));
    }
}

internal sealed record CookedPrimitive(int Mesh, int Primitive, int Vertices, int Triangles, AssetFile Geometry,
    AssetFile? VertexAttributes, AssetFile Material);

internal sealed record CookResult(CookedPrimitive[] Primitives, AssetFile[] Materials);

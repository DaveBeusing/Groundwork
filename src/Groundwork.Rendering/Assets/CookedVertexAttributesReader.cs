using System.Buffers.Binary;
using System.Numerics;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.Assets;

/// <summary>Caller-selected bounds for an offline cooked vertex-attribute sidecar.</summary>
public sealed class CookedVertexAttributeLimits
{
    public CookedVertexAttributeLimits(int maxSourceBytes, int maxDecodedBytes, int maxVertexCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSourceBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDecodedBytes);
        if (maxVertexCount is <= 0 or > RenderMesh.MaximumVertexCount)
            throw new ArgumentOutOfRangeException(nameof(maxVertexCount));
        MaxSourceBytes = maxSourceBytes;
        MaxDecodedBytes = maxDecodedBytes;
        MaxVertexCount = maxVertexCount;
    }

    public int MaxSourceBytes { get; }
    public int MaxDecodedBytes { get; }
    public int MaxVertexCount { get; }
}

/// <summary>An owned immutable GWVA version-1 attribute snapshot, preserving authored values.</summary>
public sealed class CookedVertexAttributes
{
    private readonly Vector3[] _normals;
    private readonly Vector2[] _texCoord0;
    private readonly Vector4[] _tangents;

    internal CookedVertexAttributes(int vertexCount, string sourceSha256, Vector3[] normals,
        Vector2[] texCoord0, Vector4[] tangents)
    {
        VertexCount = vertexCount;
        SourceSha256 = sourceSha256;
        _normals = normals;
        _texCoord0 = texCoord0;
        _tangents = tangents;
    }

    public int VertexCount { get; }
    public string SourceSha256 { get; }
    public ReadOnlySpan<Vector3> Normals => _normals;
    public ReadOnlySpan<Vector2> TexCoord0 => _texCoord0;
    public ReadOnlySpan<Vector4> Tangents => _tangents;
}

/// <summary>Reads existing StaticGlbCooker GWVA files without file access or native allocation.</summary>
public static class CookedVertexAttributesReader
{
    /// <summary>Validates the entire bounded sidecar before allocating owned attribute arrays.</summary>
    /// <remarks>The caller keeps source stable until this method returns. SHA-256 verifies content identity, not provenance.</remarks>
    public static CookedAssetReadError Read(ReadOnlySpan<byte> source, string expectedSha256,
        int expectedVertexCount, CookedVertexAttributeLimits limits, out CookedVertexAttributes? result)
    {
        ArgumentNullException.ThrowIfNull(limits);
        result = null;
        if (source.Length > limits.MaxSourceBytes)
            return CookedAssetReadError.SourceLimit;
        if (!CookedAssetHash.IsCanonical(expectedSha256))
            return CookedAssetReadError.InvalidDigest;
        if (source.Length < 16 || !source[..4].SequenceEqual("GWVA"u8))
            return CookedAssetReadError.InvalidHeader;
        if (BinaryPrimitives.ReadUInt32LittleEndian(source[4..]) != 1)
            return CookedAssetReadError.UnsupportedVersion;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source[8..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(source[12..]);
        if (count == 0 || count > limits.MaxVertexCount || expectedVertexCount <= 0 || expectedVertexCount > limits.MaxVertexCount)
            return CookedAssetReadError.VertexLimit;
        if (count != expectedVertexCount || flags == 0 || (flags & ~7u) != 0 || (flags & 4) != 0 && (flags & 1) == 0)
            return CookedAssetReadError.InvalidLayout;
        int vertexCount = (int)count;
        int normalBytes = (flags & 1) != 0 ? checked(vertexCount * 12) : 0;
        int uvBytes = (flags & 2) != 0 ? checked(vertexCount * 8) : 0;
        int tangentBytes = (flags & 4) != 0 ? checked(vertexCount * 16) : 0;
        int decodedBytes = checked(normalBytes + uvBytes + tangentBytes);
        if (decodedBytes > limits.MaxDecodedBytes)
            return CookedAssetReadError.DecodedLimit;
        if (source.Length != checked(16 + decodedBytes))
            return CookedAssetReadError.InvalidLayout;
        var digestError = CookedAssetHash.Verify(source, expectedSha256);
        if (digestError != CookedAssetReadError.None)
            return digestError;

        int uvStart = 16 + normalBytes;
        int tangentStart = uvStart + uvBytes;
        for (int vertex = 0; vertex < vertexCount; vertex++)
        {
            Vector3 normal = default;
            if (normalBytes != 0)
            {
                normal = ReadVector3(source, 16 + vertex * 12);
                if (!RenderMesh.IsFinite(normal) || normal == Vector3.Zero)
                    return CookedAssetReadError.InvalidData;
            }
            if (uvBytes != 0)
            {
                var uv = ReadVector2(source, uvStart + vertex * 8);
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
                    return CookedAssetReadError.InvalidData;
            }
            if (tangentBytes != 0)
            {
                var tangent = ReadVector4(source, tangentStart + vertex * 16);
                if (!MaterialTangentBasis.TryCreate(normal, new(tangent.X, tangent.Y, tangent.Z), tangent.W, out _))
                    return CookedAssetReadError.InvalidData;
            }
        }

        var normals = normalBytes == 0 ? [] : new Vector3[vertexCount];
        var uv0 = uvBytes == 0 ? [] : new Vector2[vertexCount];
        var tangents = tangentBytes == 0 ? [] : new Vector4[vertexCount];
        for (int vertex = 0; vertex < vertexCount; vertex++)
        {
            if (normalBytes != 0) normals[vertex] = ReadVector3(source, 16 + vertex * 12);
            if (uvBytes != 0) uv0[vertex] = ReadVector2(source, uvStart + vertex * 8);
            if (tangentBytes != 0) tangents[vertex] = ReadVector4(source, tangentStart + vertex * 16);
        }
        result = new(vertexCount, expectedSha256, normals, uv0, tangents);
        return CookedAssetReadError.None;
    }

    private static float ReadFloat(ReadOnlySpan<byte> source, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(source[offset..]);
    private static Vector2 ReadVector2(ReadOnlySpan<byte> source, int offset) =>
        new(ReadFloat(source, offset), ReadFloat(source, offset + 4));
    private static Vector3 ReadVector3(ReadOnlySpan<byte> source, int offset) =>
        new(ReadFloat(source, offset), ReadFloat(source, offset + 4), ReadFloat(source, offset + 8));
    private static Vector4 ReadVector4(ReadOnlySpan<byte> source, int offset) =>
        new(ReadFloat(source, offset), ReadFloat(source, offset + 4), ReadFloat(source, offset + 8), ReadFloat(source, offset + 12));
}

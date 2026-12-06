using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CookedVertexAttributesTests
{
    private static readonly CookedVertexAttributeLimits Limits = new(4_000_000, 4_000_000, RenderMesh.MaximumVertexCount);

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(5)]
    [DataRow(7)]
    public void ReadsOptionalArraysInCookerOrderAndOwnsValues(int flags)
    {
        var bytes = Encode(flags);
        var digest = Hash(bytes);
        Assert.AreEqual(CookedAssetReadError.None, CookedVertexAttributesReader.Read(bytes, digest, 2, Limits, out var result));
        Assert.IsNotNull(result);
        Array.Fill(bytes, (byte)0);
        Assert.AreEqual(2, result.VertexCount);
        Assert.AreEqual(digest, result.SourceSha256);
        Assert.IsTrue(result.Normals.SequenceEqual((flags & 1) != 0 ? new Vector3[] { new(0, 0, 2), new(0, 0, 3) } : []));
        Assert.IsTrue(result.TexCoord0.SequenceEqual((flags & 2) != 0 ? new Vector2[] { new(-2, 4), new(8, -9) } : []));
        Assert.IsTrue(result.Tangents.SequenceEqual((flags & 4) != 0 ? new Vector4[] { new(2, 0, 1, 1), new(3, 0, 1, -1) } : []));
        if ((flags & 4) != 0)
        {
            var tangent = result.Tangents[1];
            Assert.IsTrue(MaterialTangentBasis.TryCreate(result.Normals[1], new(tangent.X, tangent.Y, tangent.Z), tangent.W, out var basis));
            Assert.AreEqual(-Vector3.UnitY, basis.Bitangent);
        }
    }

    [TestMethod]
    public void RequiresExactLengthCountHeaderVersionAndKnownNonemptyFlags()
    {
        var bytes = Encode(7);
        Reject(bytes[..15], CookedAssetReadError.InvalidHeader);
        Reject(bytes[..^1], CookedAssetReadError.InvalidLayout);
        Reject([.. bytes, 0], CookedAssetReadError.InvalidLayout);
        Reject(bytes, CookedAssetReadError.InvalidLayout, expectedCount: 1);
        foreach (var flags in new uint[] { 0, 4, 6, 8, uint.MaxValue })
        {
            var changed = (byte[])bytes.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(12), flags);
            Reject(changed, CookedAssetReadError.InvalidLayout);
        }
        var wrongMagic = (byte[])bytes.Clone();
        wrongMagic[0] = 0;
        Reject(wrongMagic, CookedAssetReadError.InvalidHeader);
        var wrongVersion = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongVersion.AsSpan(4), 2);
        Reject(wrongVersion, CookedAssetReadError.UnsupportedVersion);
    }

    [TestMethod]
    public void RejectsDigestSyntaxAndMismatchWithoutPublishingResult()
    {
        var bytes = Encode(1);
        foreach (var digest in new[] { null, "", new string('A', 64), "sha256:" + Hash(bytes), new string('g', 64) })
        {
            Assert.AreEqual(CookedAssetReadError.InvalidDigest, CookedVertexAttributesReader.Read(bytes, digest!, 2, Limits, out var result));
            Assert.IsNull(result);
        }
        Assert.AreEqual(CookedAssetReadError.DigestMismatch,
            CookedVertexAttributesReader.Read(bytes, new string('0', 64), 2, Limits, out var mismatch));
        Assert.IsNull(mismatch);
    }

    [TestMethod]
    public void EnforcesSourceDecodedAndVertexBoundsIncludingExactLimits()
    {
        var bytes = Encode(7);
        Assert.AreEqual(CookedAssetReadError.None,
            CookedVertexAttributesReader.Read(bytes, Hash(bytes), 2, new(bytes.Length, bytes.Length - 16, 2), out _));
        Reject(bytes, CookedAssetReadError.SourceLimit, new(bytes.Length - 1, 1024, 2));
        Reject(bytes, CookedAssetReadError.DecodedLimit, new(bytes.Length, bytes.Length - 17, 2));
        Reject(bytes, CookedAssetReadError.VertexLimit, new(bytes.Length, 1024, 1));
        Reject(bytes, CookedAssetReadError.VertexLimit, expectedCount: 0);
        Reject(bytes, CookedAssetReadError.VertexLimit, expectedCount: RenderMesh.MaximumVertexCount + 1);
        foreach (uint count in new uint[] { 0, RenderMesh.MaximumVertexCount + 1, uint.MaxValue })
        {
            var changed = (byte[])bytes.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(8), count);
            Reject(changed, CookedAssetReadError.VertexLimit);
        }
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CookedVertexAttributeLimits(0, 1, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CookedVertexAttributeLimits(1, 0, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CookedVertexAttributeLimits(1, 1, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CookedVertexAttributeLimits(1, 1, RenderMesh.MaximumVertexCount + 1));
    }

    [TestMethod]
    public void RejectsNonfiniteComponentsZeroNormalsAndInvalidTangentBasis()
    {
        // Every float in every stored array is preflighted, including the final vertex.
        for (int offset = 16; offset < Encode(7).Length; offset += 4)
        {
            foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                var bytes = Encode(7);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), invalid);
                Reject(bytes, CookedAssetReadError.InvalidData);
            }
        }
        var zeroNormal = Encode(1);
        zeroNormal.AsSpan(16, 12).Clear();
        Reject(zeroNormal, CookedAssetReadError.InvalidData);
        foreach (Vector4 tangent in new Vector4[] { Vector4.Zero, new(0, 0, 1, 1), new(1, 0, 0, 0), new(1, 0, 0, 0.999f) })
        {
            var bytes = Encode(5);
            WriteVector4(bytes, 40, tangent);
            Reject(bytes, CookedAssetReadError.InvalidData);
        }
    }

    [TestMethod]
    public void AcceptsExtremeFiniteNormalsTangentsAndRepeatingUvsWithoutNormalizingStoredValues()
    {
        var bytes = Encode(7);
        WriteVector3(bytes, 16, new(0, 0, float.Epsilon));
        WriteVector3(bytes, 28, new(0, 0, float.MaxValue));
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(40), float.MaxValue);
        WriteVector4(bytes, 56, new(float.Epsilon, 0, 0, 1));
        WriteVector4(bytes, 72, new(float.MaxValue, 0, 0, -1));
        Assert.AreEqual(CookedAssetReadError.None,
            CookedVertexAttributesReader.Read(bytes, Hash(bytes), 2, Limits, out var result));
        Assert.IsNotNull(result);
        Assert.AreEqual(float.Epsilon, result.Normals[0].Z);
        Assert.AreEqual(float.MaxValue, result.Normals[1].Z);
        Assert.AreEqual(float.MaxValue, result.TexCoord0[0].X);
        Assert.AreEqual(float.MaxValue, result.Tangents[1].X);
    }

    [TestMethod]
    public void AcceptsMaximumMeshCountWithinExactDecodedBudget()
    {
        int count = RenderMesh.MaximumVertexCount;
        var bytes = new byte[16 + count * 8];
        "GWVA"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 2);
        Assert.AreEqual(CookedAssetReadError.None,
            CookedVertexAttributesReader.Read(bytes, Hash(bytes), count, new(bytes.Length, count * 8, count), out var result));
        Assert.IsNotNull(result);
        Assert.AreEqual(count, result.TexCoord0.Length);
    }

    private static void Reject(byte[] bytes, CookedAssetReadError expected, CookedVertexAttributeLimits? limits = null, int expectedCount = 2)
    {
        Assert.AreEqual(expected, CookedVertexAttributesReader.Read(bytes, Hash(bytes), expectedCount, limits ?? Limits, out var result));
        Assert.IsNull(result);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Encode(int flags)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("GWVA"u8);
        writer.Write(1);
        writer.Write(2);
        writer.Write(flags);
        if ((flags & 1) != 0)
            foreach (float value in new float[] { 0, 0, 2, 0, 0, 3 }) writer.Write(value);
        if ((flags & 2) != 0)
            foreach (float value in new float[] { -2, 4, 8, -9 }) writer.Write(value);
        if ((flags & 4) != 0)
            foreach (float value in new float[] { 2, 0, 1, 1, 3, 0, 1, -1 }) writer.Write(value);
        return stream.ToArray();
    }

    private static void WriteVector3(byte[] bytes, int offset, Vector3 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 4), value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 8), value.Z);
    }

    private static void WriteVector4(byte[] bytes, int offset, Vector4 value)
    {
        WriteVector3(bytes, offset, new(value.X, value.Y, value.Z));
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 12), value.W);
    }
}

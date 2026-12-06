#pragma warning disable MSTEST0032 // Intentional fixed ABI constant assertions guard changes to the shader/vertex contract.
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Groundwork.Rendering.Assets;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropVertexAttributeTests
{
    private static readonly PropCellLimits Limits = new(1, 1, 1, 1, 2);

    [TestMethod]
    public void DefaultAssetsKeepLegacyGeometryChargeAndAttributedLodsAreChargedSeparately()
    {
        var near = Mesh(3);
        var far = Mesh(4);
        var asset = new D3D12PropAsset(new(1, 1, 2, 40, 20, 24), near, far);
        var legacy = Cells(asset);
        Assert.IsFalse(legacy.HasMaterialAssets);
        Assert.AreEqual(7 * 16 + 24, legacy.GeometryBytes);
        var attributed = Cells(asset with { NearAttributes = Attributes(3), FarAttributes = Attributes(4) });
        Assert.IsTrue(attributed.HasMaterialAssets);
        Assert.AreEqual(legacy.GeometryBytes + 7 * 36, attributed.GeometryBytes);
    }

    [TestMethod]
    public void RequiresBothCompleteMatchingOpaqueLods()
    {
        var asset = new D3D12PropAsset(new(1, 1, 2, 40, 20, 24), Mesh(3), Mesh(4));
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { NearAttributes = Attributes(3) }));
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { FarAttributes = Attributes(4) }));
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { NearAttributes = Attributes(4), FarAttributes = Attributes(4) }));
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { NearAttributes = Attributes(3, 3), FarAttributes = Attributes(4) }));
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { NearAttributes = Attributes(3), FarAttributes = Attributes(4), Transparent = true }));
    }

    [TestMethod]
    public void AttributeBytesCannotBypassWholeMeshUploadOrAggregateBudgets()
    {
        var count = (D3D12PropCells.MaximumUploadBytes - 16 - 12) / 52;
        var mesh = Mesh(count);
        var attributes = Attributes(count);
        _ = Cells(new(new(1, 1, 2, 40, 20, 24), mesh, mesh) { NearAttributes = attributes, FarAttributes = attributes });
        mesh = Mesh(count + 1);
        attributes = Attributes(count + 1);
        Assert.ThrowsExactly<ArgumentException>(() => Cells(new(new(1, 1, 2, 40, 20, 24), mesh, mesh)
            { NearAttributes = attributes, FarAttributes = attributes }));
        mesh = Mesh(20_000);
        attributes = Attributes(20_000);
        var assets = Enumerable.Range(1, 40).Select(i => new D3D12PropAsset(new((uint)i, 1, 2, 40, 20, 24), mesh, mesh)).ToArray();
        _ = new D3D12PropCells(new(1, 1, 1, 1, 80), 1, 42, 1, assets);
        for (var i = 0; i < assets.Length; i++) assets[i] = assets[i] with { NearAttributes = attributes, FarAttributes = attributes };
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12PropCells(new(1, 1, 1, 1, 80), 1, 42, 1, assets));
    }

    [TestMethod]
    public void SharedSnapshotsAreCountedOnceInCpuSourceMemory()
    {
        var mesh = Mesh(3);
        var near = Attributes(3);
        var far = Attributes(3);
        var asset = new D3D12PropAsset(new(1, 1, 2, 40, 20, 24), mesh, mesh)
            { NearAttributes = near, FarAttributes = near };
        GpuDevice.MeasurePropAttributeCpuMemory([asset, asset], out var sharedSource, out var sharedHeaders);
        Assert.AreEqual(3L * 36, sharedSource);
        Assert.IsGreaterThan(0L, sharedHeaders);
        GpuDevice.MeasurePropAttributeCpuMemory([asset with { FarAttributes = far }], out var distinctSource, out var distinctHeaders);
        Assert.AreEqual(2 * sharedSource, distinctSource);
        Assert.AreEqual(2 * sharedHeaders, distinctHeaders);
    }

    [TestMethod]
    public void PackingPreservesUvsAndHandednessAndRobustlyNormalizesExtremeAuthoredBasis()
    {
        var attributes = Attributes(3);
        var bytes = new byte[3 * GpuDevice.PropAttributeVertexStride];
        GpuDevice.WritePropVertexAttributes(attributes, bytes);
        Assert.AreEqual(36, GpuDevice.PropAttributeVertexStride);
        for (var i = 0; i < 3; i++)
        {
            var vertex = bytes.AsSpan(i * 36, 36);
            Assert.AreEqual(Vector3.UnitZ, MemoryMarshal.Read<Vector3>(vertex));
            Assert.AreEqual(new Vector2(-2, 7), MemoryMarshal.Read<Vector2>(vertex[12..]));
            Assert.AreEqual(new Vector4(1, 0, 0, i == 1 ? -1 : 1), MemoryMarshal.Read<Vector4>(vertex[20..]));
        }
        Assert.ThrowsExactly<ArgumentException>(() => GpuDevice.WritePropVertexAttributes(attributes, new byte[bytes.Length - 1]));
    }

    private static D3D12PropCells Cells(D3D12PropAsset asset) => new(Limits, 1, 42, 1, [asset]);
    private static RenderMesh Mesh(int count) => RenderMesh.Create(new Vector3[count], [0, 1, 2]);

    private static CookedVertexAttributes Attributes(int count, uint flags = 7)
    {
        var normalBytes = (flags & 1) != 0 ? count * 12 : 0;
        var uvBytes = (flags & 2) != 0 ? count * 8 : 0;
        var tangentBytes = (flags & 4) != 0 ? count * 16 : 0;
        var bytes = new byte[16 + normalBytes + uvBytes + tangentBytes];
        "GWVA"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), flags);
        for (var i = 0; i < count; i++)
        {
            if (normalBytes != 0) MemoryMarshal.Write(bytes.AsSpan(16 + i * 12), new Vector3(0, 0, float.MaxValue));
            if (uvBytes != 0) MemoryMarshal.Write(bytes.AsSpan(16 + normalBytes + i * 8), new Vector2(-2, 7));
            if (tangentBytes != 0) MemoryMarshal.Write(bytes.AsSpan(16 + normalBytes + uvBytes + i * 16), new Vector4(float.MaxValue, 0, float.MaxValue, i == 1 ? -1 : 1));
        }
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.AreEqual(CookedAssetReadError.None, CookedVertexAttributesReader.Read(bytes, digest, count,
            new(bytes.Length, bytes.Length, count), out var result));
        return result!;
    }
}

#pragma warning restore MSTEST0032

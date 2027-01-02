using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Materials;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    internal const int PropAttributeVertexStride = 36;
    private D3D12_VERTEX_BUFFER_VIEW[]? _propAttributeViews;

    private PackedMesh PackPropMesh(RenderMesh mesh, CookedVertexAttributes? attributes,
        in MeshUploadLayout layout, int slot, in D3D12PropAsset asset)
    {
        var address = _propGeometry->GetGPUVirtualAddress();
        var packed = PackMesh(new(mesh, Vector3.Zero), _propGeometryMapped, address,
            ref _propGeometryOffset, layout, trackDamage: false);
        if (attributes is null) return packed;
        var bytes = checked(attributes.VertexCount * PropAttributeVertexStride);
        WritePropVertexAttributes(attributes, new Span<byte>(_propGeometryMapped + _propGeometryOffset, bytes), TextureNumber(asset));
        _propAttributeViews![slot] = new D3D12_VERTEX_BUFFER_VIEW
        {
            BufferLocation = checked(address + (ulong)_propGeometryOffset),
            SizeInBytes = (uint)bytes,
            StrideInBytes = PropAttributeVertexStride,
        };
        _propGeometryOffset = checked(_propGeometryOffset + bytes);
        return packed;
    }

    // The sign of a tangent is one. A textured prop multiplies it by the number of its texture plus one, plus 16 times the same
    // number for its leaves. Zero stands for a texture that the set does not have. See PSPropsSurface.
    private float TextureNumber(in D3D12PropAsset asset) => asset.NamesTexture
        ? PropTextureNumber(asset.Surface < _groundTextureCount ? asset.Surface : null, HasLeafTexture(asset) ? asset.LeafSurface : null) : 1;

    internal static float PropTextureNumber(int? surface, int? leaves) => (surface + 1 ?? 0) + 16 * (leaves + 1 ?? 0);

    // Separate from native packing so layout and robust normalization are verifiable without a device.
    internal static void WritePropVertexAttributes(CookedVertexAttributes attributes, Span<byte> destination, float textureNumber = 1)
    {
        if (destination.Length != checked(attributes.VertexCount * PropAttributeVertexStride))
            throw new ArgumentException("Incorrect attribute destination size.", nameof(destination));
        for (var i = 0; i < attributes.VertexCount; i++)
        {
            var tangent = attributes.Tangents[i];
            if (!MaterialTangentBasis.TryCreate(attributes.Normals[i], new(tangent.X, tangent.Y, tangent.Z), tangent.W, out var basis))
                throw new ArgumentException("Invalid prop tangent basis.", nameof(attributes));
            var vertex = destination.Slice(i * PropAttributeVertexStride, PropAttributeVertexStride);
            MemoryMarshal.Write(vertex, basis.Normal);
            MemoryMarshal.Write(vertex[12..], attributes.TexCoord0[i]);
            MemoryMarshal.Write(vertex[20..], new Vector4(basis.Tangent, tangent.W * textureNumber));
        }
    }

    internal static void MeasurePropAttributeCpuMemory(ReadOnlySpan<D3D12PropAsset> assets, out long source, out long headers)
    {
        source = headers = 0;
        for (var i = 0; i < assets.Length * 2; i++)
        {
            var attributes = AttributesAt(assets, i);
            if (attributes is null) continue;
            var duplicate = false;
            for (var j = 0; j < i; j++)
                if (ReferenceEquals(attributes, AttributesAt(assets, j))) { duplicate = true; break; }
            if (duplicate) continue;
            source += attributes.Normals.Length * 12L + attributes.TexCoord0.Length * 8L + attributes.Tangents.Length * 16L;
            // Snapshot, three array headers, digest string and conservative object alignment.
            headers += 256L + attributes.SourceSha256.Length * 2L;
        }
    }

    private static CookedVertexAttributes? AttributesAt(ReadOnlySpan<D3D12PropAsset> assets, int index) =>
        (index & 1) == 0 ? assets[index / 2].NearAttributes : assets[index / 2].FarAttributes;
}

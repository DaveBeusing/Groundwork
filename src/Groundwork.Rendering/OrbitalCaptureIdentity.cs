using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Groundwork.Rendering;

/// <summary>Exact ordered source-geometry identity for diagnostic capture; not an opacity certificate.</summary>
public static class OrbitalCaptureIdentity
{
    public const int MaximumGroups = 128;
    private const long MaximumSourceBytes = 128L * 1024 * 1024;

    /// <summary>Hashes immutable source positions, indices, colors, normals, appearance and translations.
    /// Group boundaries, array lengths, signed zero and order are significant. This little-endian v1
    /// identity describes uploaded source data, not cross-partition canonical or visual equivalence.</summary>
    public static string ComputeGeometrySha256(ReadOnlySpan<RenderMeshInstance> instances) => Compute(instances, positionsOnly: false);

    /// <summary>Domain-separated exact positions/indices/translations identity, excluding appearance enrichment.</summary>
    public static string ComputePositionIndexSha256(ReadOnlySpan<RenderMeshInstance> instances) => Compute(instances, positionsOnly: true);

    private static string Compute(ReadOnlySpan<RenderMeshInstance> instances, bool positionsOnly)
    {
        if (!BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("The v1 source identity requires little-endian data.");
        if (instances.Length is < 1 or > MaximumGroups)
            throw new ArgumentOutOfRangeException(nameof(instances));
        long bytes = 0;
        foreach (ref readonly var instance in instances)
        {
            ArgumentNullException.ThrowIfNull(instance.Mesh);
            var mesh = instance.Mesh;
            bytes = checked(bytes + (long)mesh.Positions.Length * 12 + (long)mesh.Indices.Length * 4 +
                (long)mesh.Colors.Length * 4 + (long)mesh.PackedNormals.Length * 4 +
                (long)mesh.TerrainAppearance.Length * 16);
            if (bytes > MaximumSourceBytes)
                throw new ArgumentOutOfRangeException(nameof(instances), "Source geometry exceeds the bounded capture inventory.");
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(positionsOnly ? "groundwork.orbital-positions.v1"u8 : "groundwork.orbital-source.v1"u8);
        Span<byte> header = stackalloc byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(header, instances.Length);
        hash.AppendData(header[..4]);
        foreach (ref readonly var instance in instances)
        {
            var mesh = instance.Mesh;
            BinaryPrimitives.WriteSingleLittleEndian(header, instance.Translation.X);
            BinaryPrimitives.WriteSingleLittleEndian(header[4..], instance.Translation.Y);
            BinaryPrimitives.WriteSingleLittleEndian(header[8..], instance.Translation.Z);
            BinaryPrimitives.WriteInt32LittleEndian(header[12..], mesh.Positions.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header[16..], mesh.Indices.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header[20..], positionsOnly ? 0 : mesh.Colors.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header[24..], positionsOnly ? 0 : mesh.PackedNormals.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header[28..], positionsOnly ? 0 : mesh.TerrainAppearance.Length);
            hash.AppendData(header);
            hash.AppendData(MemoryMarshal.AsBytes(mesh.Positions));
            hash.AppendData(MemoryMarshal.AsBytes(mesh.Indices));
            if (!positionsOnly)
            {
                hash.AppendData(MemoryMarshal.AsBytes(mesh.Colors));
                hash.AppendData(MemoryMarshal.AsBytes(mesh.PackedNormals));
                hash.AppendData(MemoryMarshal.AsBytes(mesh.TerrainAppearance));
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

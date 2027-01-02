using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.D3D12;

/// <summary>Immutable full-width prop material keys and exact sampled texture identities.</summary>
internal sealed class GpuPropMaterialSet
{
    internal const int Capacity = 32;
    internal const int RowBytes = 80;
    internal const int PayloadBytes = 16 + (Capacity + 1) * RowBytes;
    internal const int ConstantStride = (PayloadBytes + 255) & ~255;
    private readonly byte[] _payload = new byte[PayloadBytes];
    private readonly GpuTerrainMap[] _maps;
    internal GpuPropMaterialSet(PropMaterialPalette palette, ReadOnlySpan<GpuTerrainMap> maps)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(palette.Entries.Length, Capacity);
        Palette = palette;
        _maps = maps.ToArray().Where(static map => map.Target.Slot.IsProp).ToArray();
        var count = (uint)palette.Entries.Length;
        MemoryMarshal.Write(_payload, in count);
        var rows = MemoryMarshal.Cast<byte, MaterialRow>(_payload.AsSpan(16));
        for (var i = 0; i < palette.Entries.Length; i++)
        {
            HasAlphaMasks |= palette.Entries[i].AlphaMaskCutoff.HasValue;
            rows[i + 1] = CreateRow(palette.Entries[i].MaterialId, palette.Entries[i].Descriptor, alphaMaskCutoff: palette.Entries[i].AlphaMaskCutoff);
        }
        // Rows that keep the light of lost bumps, one bit each.
        uint bumps = 0;
        for (var i = 0; i < palette.Entries.Length; i++)
            if (palette.Entries[i].Descriptor.KeepsBumpLight) bumps |= 1u << i;
        MemoryMarshal.Write(_payload.AsSpan(4), in bumps);
        rows[0] = CreateRow(0, MaterialPalette.MissingMaterial, sampleMaps: false);
    }
    internal PropMaterialPalette Palette { get; }
    internal bool HasAlphaMasks { get; }
    internal ReadOnlySpan<byte> Payload => _payload;
    internal ReadOnlySpan<GpuTerrainMap> Maps => _maps;
    internal int FindRow(uint material)
    {
        for (var i = 0; i < Palette.Entries.Length; i++)
            if (Palette.Entries[i].MaterialId == material) return i;
        return Capacity;
    }
    internal bool HasAlphaMask(uint material)
    {
        var row = FindRow(material);
        return row < Palette.Entries.Length && Palette.Entries[row].AlphaMaskCutoff.HasValue;
    }
    internal bool TryGetAlphaMaskMap(uint material, out GpuTerrainMap result)
    {
        var row = FindRow(material);
        if (row < Palette.Entries.Length && Palette.Entries[row] is { AlphaMaskCutoff: not null } entry &&
            entry.Descriptor.Textures.BaseColor is { } reference)
            foreach (var map in _maps)
                if (map.Target.Slot == D3D12TextureSlot.ForProp(material, MaterialTextureSemantic.BaseColor) &&
                    map.Target.Reference == reference)
                {
                    result = map;
                    return true;
                }
        result = default;
        return false;
    }
    private MaterialRow CreateRow(uint id, PbrMaterialDescriptor descriptor, bool sampleMaps = true, float? alphaMaskCutoff = null)
    {
        uint Index(MaterialTextureSemantic semantic)
        {
            if (!sampleMaps) return uint.MaxValue;
            foreach (var map in _maps)
                if (map.Target.Slot.PropMaterial == id && map.Target.Slot.Semantic == semantic)
                    return (uint)map.Identity.Slot;
            return uint.MaxValue;
        }
        return new(new(descriptor.BaseColor, descriptor.Metallic), new(descriptor.Emissive, descriptor.AmbientOcclusion),
            descriptor.Roughness, descriptor.NormalStrength, id, descriptor.Textures.RoughnessInNormalAlpha ? 1u : 0u,
            Index(MaterialTextureSemantic.BaseColor), Index(MaterialTextureSemantic.Normal),
            Index(MaterialTextureSemantic.Roughness), Index(MaterialTextureSemantic.Metallic),
            Index(MaterialTextureSemantic.Emissive), Index(MaterialTextureSemantic.AmbientOcclusion), descriptor.OcclusionTextureStrength, alphaMaskCutoff is { } cutoff ? 0x80000000u | (BitConverter.SingleToUInt32Bits(cutoff) & 0x7fffffffu) : 0);
    }
    [StructLayout(LayoutKind.Sequential, Size = RowBytes)]
    private readonly record struct MaterialRow(Vector4 BaseColorAndMetallic, Vector4 EmissiveAndOcclusion,
        float Roughness, float NormalStrength, uint Id, uint RoughnessInNormalAlpha,
        uint BaseColor, uint Normal, uint RoughnessMap, uint Metallic, uint Emissive, uint AmbientOcclusion,
        float OcclusionStrength, uint AlphaMaskBits);
}

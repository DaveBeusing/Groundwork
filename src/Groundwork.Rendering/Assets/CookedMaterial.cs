using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.Assets;

/// <summary>Verified immutable material sidecar and its declared texture provenance. No file is loaded here.</summary>
public sealed class CookedMaterial
{
    private readonly CookedMaterialTexture[] _textures;

    internal CookedMaterial(PbrMaterialDescriptor descriptor, string sourceSha256, ReadOnlySpan<CookedMaterialTexture> textures)
    {
        Descriptor = descriptor;
        SourceSha256 = sourceSha256;
        _textures = textures.ToArray();
    }

    public PbrMaterialDescriptor Descriptor { get; }
    public string SourceSha256 { get; }
    public ReadOnlySpan<CookedMaterialTexture> Textures => _textures;
}

/// <summary>Declared GWTX file identity and original embedded image digest, not a residency or binding receipt.</summary>
public sealed record CookedMaterialTexture(MaterialTextureReference Reference, string FileSha256,
    int FileBytes, string EmbeddedSourceSha256);

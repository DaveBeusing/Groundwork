using System.Numerics;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.Materials;

/// <summary>Linear-light parameters and optional texture references for an opaque metallic-roughness material.</summary>
public sealed record PbrMaterialDescriptor
{
    public PbrMaterialDescriptor(Vector3 baseColor, float metallic, float roughness,
        float ambientOcclusion, Vector3 emissive, float normalStrength, MaterialTextureSet? textures = null,
        float occlusionTextureStrength = 1)
    {
        if (!InUnitRange(baseColor.X) || !InUnitRange(baseColor.Y) || !InUnitRange(baseColor.Z))
            throw new ArgumentOutOfRangeException(nameof(baseColor), "Each linear base color channel must be finite and in [0, 1].");
        if (!InUnitRange(metallic))
            throw new ArgumentOutOfRangeException(nameof(metallic), "Metallic must be finite and in [0, 1].");
        if (!InUnitRange(roughness))
            throw new ArgumentOutOfRangeException(nameof(roughness), "Roughness must be finite and in [0, 1].");
        if (!InUnitRange(ambientOcclusion))
            throw new ArgumentOutOfRangeException(nameof(ambientOcclusion), "Ambient occlusion must be finite and in [0, 1].");
        if (!RenderMesh.IsFinite(emissive) || emissive.X < 0 || emissive.Y < 0 || emissive.Z < 0)
            throw new ArgumentOutOfRangeException(nameof(emissive), "Each linear HDR emissive channel must be finite and nonnegative.");
        if (!float.IsFinite(normalStrength) || normalStrength < 0)
            throw new ArgumentOutOfRangeException(nameof(normalStrength), "Normal strength must be finite and nonnegative.");

        if (!InUnitRange(occlusionTextureStrength))
            throw new ArgumentOutOfRangeException(nameof(occlusionTextureStrength), "Occlusion texture strength must be finite and in [0, 1].");

        BaseColor = baseColor;
        Metallic = metallic;
        Roughness = roughness;
        AmbientOcclusion = ambientOcclusion;
        Emissive = emissive;
        NormalStrength = normalStrength;
        OcclusionTextureStrength = occlusionTextureStrength;
        Textures = textures ?? MaterialTextureSet.Empty;
    }

    public Vector3 BaseColor { get; }
    public float Metallic { get; }
    public float Roughness { get; }
    public float AmbientOcclusion { get; }
    public Vector3 Emissive { get; }
    public float NormalStrength { get; }
    /// <summary>Texture AO interpolation strength, independent of scalar ambient occlusion.</summary>
    public float OcclusionTextureStrength { get; }
    public MaterialTextureSet Textures { get; }

    /// <summary>Opt-in for props: the bumps that distant normals no longer show keep their light also at a flat view.</summary>
    /// <remarks>Needs a roughness map of <see cref="TextureCooker.WidenRoughness"/>, which is not packed, and a renderer that
    /// samples mips of props. The renderer refuses every other roughness map, and without mips nothing changes.</remarks>
    public bool KeepsBumpLight
    {
        get;
        init => field = !value || Textures is { Roughness: not null, RoughnessInNormalAlpha: false } ? value
            : throw new ArgumentException("Bump light needs a roughness map of its own.", nameof(value));
    }

    private static bool InUnitRange(float value) => value is >= 0 and <= 1;
}

using Groundwork.Core;

namespace Groundwork.Voxels;

/// <summary>Engine-issued proof of an entirely solid planet-centred ball in one immutable committed density snapshot.</summary>
/// <remarks>This is not a proof of material opacity, drawn coverage or current publication authority. A renderer
/// must establish those independently, use no larger radius, and compare the bound publication at admission.
/// Construction scans at most the configured sparse edit limit and belongs outside protected work.</remarks>
public sealed class PlanetSolidCoreCertificate
{
    private PlanetSolidCoreCertificate(PlanetDescriptor descriptor, VolumePublicationInfo terrain,
        string? overlaySha256, double radiusMeters)
    {
        Descriptor = descriptor;
        Terrain = terrain;
        OverlaySha256 = overlaySha256;
        RadiusMeters = radiusMeters;
    }

    public PlanetDescriptor Descriptor { get; }
    public VolumePublicationInfo Terrain { get; }
    /// <summary>Digest of the exact canonical edit overlay, or null when the publication has no overlay.</summary>
    public string? OverlaySha256 { get; }
    public double RadiusMeters { get; }

    /// <summary>Checks complete descriptor and publication identity, including revision, view and renderer epoch.</summary>
    public bool Matches(PlanetDescriptor descriptor, VolumePublicationInfo terrain) =>
        Descriptor == descriptor && Terrain == terrain;

    // Called only with the existing charged reader lease locked throughout construction.
    internal static bool TryCreate(VolumeGeneration generation, out PlanetSolidCoreCertificate? certificate)
    {
        certificate = null;
        if (generation.Permit?.Status != RootChangeStatus.Committed || generation.Released ||
            generation.Info.Generation == 0 || generation.Info.TerrainRevision != generation.TargetRevision ||
            generation.Info.View.RendererEpoch == 0)
            return false;
        var source = generation.Source;
        var edits = generation.Overlay;
        var terrain = generation.Info;
        var radius = source switch
        {
            PlanetDensityField field => field.SolidCoreRadiusCells,
            PlanetGeologyField field => field.SolidCoreRadiusCells,
            _ => double.NaN,
        };
        // The entire ball and every incident interpolation vertex must stay in the
        // canonical sampler domain, independently of any descriptor/recipe bound.
        radius = Math.Min(radius, PlanetDensityField.MaximumCoordinate - Math.Sqrt(3));
        if (edits is { } overlay)
        {
            if (overlay.Descriptor != source.Descriptor ||
                !ReferenceEquals((IPlanetBrickSource?)overlay.DensityBaseline ?? overlay.GeologyBaseline, source))
                return false;
            radius = overlay.ConstrainSolidCoreRadiusCells(radius);
        }
        var meters = radius * source.Descriptor.CellSizeMeters;
        // Round away from solidity, including conversion and arithmetic at large lattice radii.
        meters -= Math.Abs(meters) * 1e-12;
        if (!double.IsFinite(meters) || meters <= 0) return false;
        certificate = new(source.Descriptor, terrain,
            edits is not null ? Convert.ToHexStringLower(edits.Digest) : null, meters);
        return true;
    }
}

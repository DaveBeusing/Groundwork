namespace Groundwork.Rendering.D3D12;

/// <summary>Read-only reason for the last submitted Volume optical branch. Never grants coverage or readiness.</summary>
public enum D3D12VolumeOpticalAdmissionReason
{
    Unspecified,
    DormantEmission,
    UnsupportedProfile,
    CurrentSourceUnavailable,
    RasterDomainUnsupported,
    ActorCoverageUnavailable,
    SourceOverlapsAurora,
    NearClipCoverageUnavailable,
    NoCertifiedRasterTiles,
    OptionalResourcesUnavailable,
    OpaqueBindingsUnavailable,
    AdmittedRasterSamples,
}

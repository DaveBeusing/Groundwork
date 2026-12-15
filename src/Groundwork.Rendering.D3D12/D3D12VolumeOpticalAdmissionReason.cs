namespace Groundwork.Rendering.D3D12;

/// <summary>Read-only reason for the last submitted Volume optical branch. Never grants coverage or readiness.</summary>
// CameraBoundsOverlap denotes the conservative actor bound, not an actual geometry collision.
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
    // Additive diagnostic detail; the original aggregate value remains the unknown fallback.
    ActorInitialPublicationMismatch,
    ActorInitialStateUnavailable,
    ActorInitialPendingWork,
    ActorInitialIncompleteCoveredCell,
    ActorInitialMissingDisposition,
    ActorInitialIncompleteResidentCell,
    ActorInitialUnclassifiedModel,
    ActorInitialInvalidGeometry,
    ActorInitialCameraBoundsOverlap,
    ActorNearPublicationMismatch,
    ActorNearStateUnavailable,
    ActorNearPendingWork,
    ActorNearIncompleteCoveredCell,
    ActorNearMissingDisposition,
    ActorNearIncompleteResidentCell,
    ActorNearUnclassifiedModel,
    ActorNearInvalidGeometry,
    ActorNearCameraBoundsOverlap,
    ActorPublicationChanged,
    CloudSourceOverlapsGeometry,
}

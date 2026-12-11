namespace Groundwork.Rendering;

// First refusal in the existing all-resident scan. Diagnostic only; no admission receipt.
internal enum PropOpticalRefusalReason
{
    None,
    InvalidState,
    PendingWork,
    IncompleteCoveredCell,
    MissingCoveredDisposition,
    IncompleteResidentCell,
    UnclassifiedModel,
    InvalidGeometry,
    CameraBoundsOverlap,
    PublicationMismatch
}

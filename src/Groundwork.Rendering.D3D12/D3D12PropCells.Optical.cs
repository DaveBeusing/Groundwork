using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12PropCells
{
    internal readonly record struct OpticalOpaqueSnapshot(D3D12PropCells Stream, PropPublication Publication,
        ulong Version, double OuterRadiusMeters, PropPoint Camera, double ClearanceRadiusMeters, double VertexExtentMeters = 0);

    // Snapshot production is bounded initial admission. Keep Gate held through recording and
    // revalidate this version immediately before Execute; ordinary ViewVersion is insufficient.
    internal bool TryGetOpticalOpaqueBounds(Guid world, in VolumePublicationInfo installedTerrain,
        PropPoint camera, double clearanceRadius, out OpticalOpaqueSnapshot snapshot)
        => TryGetOpticalOpaqueBoundsDiagnostic(world, installedTerrain, camera, clearanceRadius, out snapshot, out _);

    internal bool TryGetOpticalOpaqueBoundsDiagnostic(Guid world, in VolumePublicationInfo installedTerrain,
        PropPoint camera, double clearanceRadius, out OpticalOpaqueSnapshot snapshot, out PropOpticalRefusalReason refusal)
        => TryGetOpticalOpaqueBoundsDiagnostic(world, installedTerrain, camera, clearanceRadius, out snapshot, out refusal, out _);

    internal bool TryGetOpticalOpaqueBoundsDiagnostic(Guid world, in VolumePublicationInfo installedTerrain,
        PropPoint camera, double clearanceRadius, out OpticalOpaqueSnapshot snapshot, out PropOpticalRefusalReason refusal,
        out uint overlapModel)
        => TryGetOpticalOpaqueBoundsDiagnostic(world, installedTerrain, camera, clearanceRadius, out snapshot, out refusal, out overlapModel, out _);

    internal bool TryGetOpticalOpaqueBoundsDiagnostic(Guid world, in VolumePublicationInfo installedTerrain,
        PropPoint camera, double clearanceRadius, out OpticalOpaqueSnapshot snapshot, out PropOpticalRefusalReason refusal,
        out uint overlapModel, out PropOpticalOverlapObservation overlapObservation)
        => TryGetPreciseOpticalOpaqueBoundsDiagnostic(world, installedTerrain, camera, clearanceRadius, null, out snapshot, out refusal, out overlapModel, out overlapObservation);

    internal bool TryGetPreciseOpticalOpaqueBoundsDiagnostic(Guid world, in VolumePublicationInfo installedTerrain,
        PropPoint camera, double clearanceRadius, PropPrecisePositionContext? precise,
        out OpticalOpaqueSnapshot snapshot, out PropOpticalRefusalReason refusal)
        => TryGetPreciseOpticalOpaqueBoundsDiagnostic(world, installedTerrain, camera, clearanceRadius, precise, out snapshot, out refusal, out _);

    internal bool TryGetPreciseOpticalOpaqueBoundsDiagnostic(Guid world, in VolumePublicationInfo installedTerrain,
        PropPoint camera, double clearanceRadius, PropPrecisePositionContext? precise,
        out OpticalOpaqueSnapshot snapshot, out PropOpticalRefusalReason refusal, out uint overlapModel)
        => TryGetPreciseOpticalOpaqueBoundsDiagnostic(world, installedTerrain, camera, clearanceRadius, precise, out snapshot, out refusal, out overlapModel, out _);

    internal bool TryGetPreciseOpticalOpaqueBoundsDiagnostic(Guid world, in VolumePublicationInfo installedTerrain,
        PropPoint camera, double clearanceRadius, PropPrecisePositionContext? precise,
        out OpticalOpaqueSnapshot snapshot, out PropOpticalRefusalReason refusal, out uint overlapModel,
        out PropOpticalOverlapObservation overlapObservation)
    {
        lock (Gate)
        {
            snapshot = default;
            overlapModel = 0;
            overlapObservation = default;
            if (!MatchesOpticalPublication(world, installedTerrain))
            {
                refusal = PropOpticalRefusalReason.PublicationMismatch;
                return false;
            }
            if (!Admission.TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, clearanceRadius, precise,
                    out var outerRadius, out var vertexExtent, out refusal, out overlapModel, out overlapObservation))
                return false;
            snapshot = new(this, Publication, Admission.OpticalVersion, outerRadius, camera, clearanceRadius, vertexExtent);
            return true;
        }
    }

    // For the foreground composite, which reads the depth of each pixel. See PropCellAdmission.TryGetDrawnOpaqueBounds.
    internal bool TryGetDrawnOpaqueBounds(Guid world, in VolumePublicationInfo installedTerrain, PropPoint camera,
        PropPrecisePositionContext? precise, out OpticalOpaqueSnapshot snapshot, out PropOpticalRefusalReason refusal)
    {
        lock (Gate)
        {
            snapshot = default;
            refusal = PropOpticalRefusalReason.PublicationMismatch;
            if (!MatchesOpticalPublication(world, installedTerrain) ||
                !Admission.TryGetDrawnOpaqueBounds(camera, precise, out var outerRadius, out var vertexExtent, out refusal))
                return false;
            snapshot = new(this, Publication, Admission.OpticalVersion, outerRadius, camera, 0, vertexExtent);
            return true;
        }
    }

    // Called while the existing Gate is held. No rescan, allocation or independent authority.
    internal bool MatchesOpticalSnapshot(in OpticalOpaqueSnapshot snapshot, Guid world,
        in VolumePublicationInfo installedTerrain)
    {
        lock (Gate)
            return ReferenceEquals(snapshot.Stream, this) && Admission.MatchesOpticalVersion(snapshot.Version) &&
                snapshot.Publication == Publication && MatchesOpticalPublication(world, installedTerrain);
    }

    private bool MatchesOpticalPublication(Guid world, in VolumePublicationInfo terrain) =>
        !Closed && world != Guid.Empty && Publication.World == world && Publication.RendererEpoch != 0 &&
        Publication.RendererEpoch == terrain.View.RendererEpoch && Publication.TerrainRevision != 0 &&
        Publication.TerrainRevision == terrain.TerrainRevision && Publication.CoverageGeneration != 0 &&
        Publication.CoverageGeneration == terrain.Generation;
}

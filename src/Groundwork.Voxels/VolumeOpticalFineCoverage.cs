namespace Groundwork.Voxels;

/// <summary>
/// Conservative canonical lattice bounds inside the final stride-one rectangle of one plan.
/// No new read lease, publication authority, empty-space proof or renderer readiness is implied.
/// Consumers must retain existing plan custody and separately prove the actual published meshes.
/// </summary>
internal readonly struct VolumeOpticalFineCoverage
{
    private readonly WeakReference<VolumeMeshPlan>? _plan;

    internal VolumeOpticalFineCoverage(VolumeMeshPlan plan, LatticeCoordinate minimum, LatticeCoordinate maximum)
    {
        _plan = new(plan);
        Descriptor = plan.Descriptor;
        PlanIdentity = plan.Identity;
        TerrainRevision = plan.TerrainRevision;
        Minimum = minimum;
        Maximum = maximum;
    }

    internal PlanetDescriptor? Descriptor { get; }
    internal string? PlanIdentity { get; }
    internal ulong TerrainRevision { get; }
    internal LatticeCoordinate Minimum { get; }
    internal LatticeCoordinate Maximum { get; }

    // Equality of content hashes cannot substitute for the retained exact plan instance.
    internal bool Matches(VolumeMeshPlan plan) =>
        _plan is not null && _plan.TryGetTarget(out var bound) && ReferenceEquals(bound, plan) &&
        plan.TryGetOpticalFineCoverage(out var current) &&
        Descriptor == current.Descriptor && PlanIdentity == current.PlanIdentity &&
        TerrainRevision == current.TerrainRevision && Minimum == current.Minimum && Maximum == current.Maximum;
}

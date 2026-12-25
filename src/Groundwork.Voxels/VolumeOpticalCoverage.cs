using Groundwork.Core;

namespace Groundwork.Voxels;

/// <summary>Engine-issued immutable source and fine-mesh domain metadata for one retained publication.</summary>
/// <remarks>Prepare explicitly outside protected work. This does not prove current-frame authority,
/// material opacity, prop coverage or visible depth. At admission the renderer must independently call
/// the existing owner's IsCurrentFrame and match the actual registered meshes and latched view.</remarks>
public sealed class VolumeOpticalCoverage
{
    // Identity bindings must not retain released generation/mesh/overlay payloads.
    private readonly WeakReference<VolumeGeneration> _generation;
    private readonly WeakReference<VolumeMeshPlan> _plan;
    private readonly WeakReference<IPlanetBrickSource> _source;

    private VolumeOpticalCoverage(VolumeGeneration generation, VolumeMeshPlan plan, IPlanetBrickSource source,
        PlanetOpticalEnvelope envelope, VolumeOpticalFineCoverage fine, double meshOuterRadiusMeters)
    {
        _generation = new(generation);
        _plan = new(plan);
        _source = new(source);
        Descriptor = source.Descriptor;
        Terrain = generation.Info;
        OverlaySha256 = envelope.OverlaySha256;
        FineMinimum = fine.Minimum;
        FineMaximum = fine.Maximum;
        NegativeVertexRadiusMeters = envelope.NegativeVertexRadiusMeters;
        MeshOuterRadiusMeters = meshOuterRadiusMeters;
    }

    public PlanetDescriptor Descriptor { get; }
    public VolumePublicationInfo Terrain { get; }
    public string? OverlaySha256 { get; }
    public LatticeCoordinate FineMinimum { get; }
    public LatticeCoordinate FineMaximum { get; }
    public double NegativeVertexRadiusMeters { get; }
    public double MeshOuterRadiusMeters { get; }

    internal bool Matches(VolumeGeneration generation) =>
        _generation.TryGetTarget(out var boundGeneration) && ReferenceEquals(boundGeneration, generation) &&
        !generation.Released && Terrain == generation.Info &&
        _plan.TryGetTarget(out var plan) && ReferenceEquals(plan, generation.Artifacts?.Plan) &&
        plan.Identity == Terrain.PlanIdentity && _source.TryGetTarget(out var source) &&
        ReferenceEquals(source, (IPlanetBrickSource?)generation.Overlay ?? generation.Source);

    internal static bool TryCreate(VolumeGeneration generation, out VolumeOpticalCoverage? coverage)
    {
        coverage = null;
        return generation.Permit?.Status == RootChangeStatus.Committed &&
            TryCreateGeometryMetadata(generation, out coverage);
    }

    // Private-candidate data only. Callers must never substitute these retained
    // geometry bounds for committed publication/current-frame authority.
    internal static bool TryCreateGeometryMetadata(VolumeGeneration generation, out VolumeOpticalCoverage? coverage)
    {
        coverage = null;
        if (generation.Released ||
            generation.Info.Generation != generation.Id || generation.Info.TerrainRevision != generation.TargetRevision ||
            generation.Info.View != generation.View || generation.View.RendererEpoch == 0 ||
            generation.Artifacts is not { } artifacts || generation.Source is not PlanetDensityField)
            return false;
        var source = (IPlanetBrickSource?)generation.Overlay ?? generation.Source;
        if (generation.Overlay is { } overlay && (overlay.Descriptor != generation.Source.Descriptor ||
            !ReferenceEquals(overlay.DensityBaseline, generation.Source)))
            return false;
        var plan = artifacts.Plan;
        if (plan.Descriptor != source.Descriptor || plan.TerrainRevision != generation.Info.TerrainRevision ||
            plan.Identity != generation.Info.PlanIdentity || plan.Minimum != generation.Info.Minimum ||
            plan.Width != generation.Info.Width || plan.Width < 2 || plan.Width != plan.Height || plan.Width != plan.Depth ||
            !plan.TryGetOpticalFineCoverage(out var fine) ||
            !PlanetOpticalEnvelope.TryCreate(source, out var envelope) || envelope is null)
            return false;

        // All actual region meshes must belong to this exact plan and cover its complete region grid.
        var meshRadiusCells = 0d;
        var edge = plan.Width / 2;
        if (artifacts.Meshes.Length != edge * edge * edge)
            return false;
        try
        {
            for (var index = 0; index < artifacts.Meshes.Length; index++)
            {
                var mesh = artifacts.Meshes[index];
                var origin = new LatticeCoordinate(
                    checked(plan.Minimum.X * 32 + index % edge * 64),
                    checked(plan.Minimum.Y * 32 + index / edge % edge * 64),
                    checked(plan.Minimum.Z * 32 + index / (edge * edge) * 64));
                if (mesh.Descriptor != plan.Descriptor || mesh.TerrainRevision != plan.TerrainRevision ||
                    mesh.PlanIdentity != plan.Identity || mesh.Origin != origin || !double.IsFinite(mesh.OuterRadiusCells))
                    return false;
                meshRadiusCells = Math.Max(meshRadiusCells, mesh.OuterRadiusCells);
            }
        }
        catch (OverflowException)
        {
            return false;
        }

        // Mesher v2: regular stride is at most 2, so any emitted cell vertex is within
        // 2*sqrt(3) cells of a negative code vertex. FinePosition moves each coordinate
        // by at most 1/2 cell. Transition stencils span 2x2 cells with the same displacement.
        // Emit interpolates convexly (clamped 16-bit weight), without positional normal offset.
        // Thus 2*sqrt(3)+sqrt(3)/2 < 5 cells bounds all vertices; 8 also covers floating
        // coordinate conversion/quantization conservatively within the supported lattice domain.
        // Normals/material halo reads never move geometry. Future mesher versions need new proof.
        if (!SupportsMesher(PlanetVolumeMesh.MesherVersion))
            return false;
        var outerCells = Math.BitIncrement(envelope.NegativeVertexRadiusCells + 8d);
        // The renderer draws exactly these authenticated meshes, so their own vertices are the
        // sharper bound: the source envelope also counts mountains the plan does not contain, which
        // can lie above the fine box and deny every sky tile. Four cells exceed the at least
        // 8-(2*sqrt(3)+sqrt(3)/2) cells the source bound keeps for conversion and quantization.
        // Without triangles the source bound stays.
        if (meshRadiusCells > 0)
            outerCells = Math.Min(outerCells, Math.BitIncrement(meshRadiusCells + 4d));
        var outerMeters = Math.BitIncrement(outerCells * source.Descriptor.CellSizeMeters);
        if (!double.IsFinite(outerCells) || !double.IsFinite(outerMeters) || outerMeters <= 0)
            return false;
        coverage = new(generation, plan, source, envelope, fine, outerMeters);
        return true;
    }

    internal bool TryProveNearClearance(VolumeGeneration generation, PlanetVector camera, double radiusMeters)
    {
        if (!Matches(generation) || !double.IsFinite(radiusMeters) || radiusMeters < 0 ||
            !double.IsFinite(camera.X) || !double.IsFinite(camera.Y) || !double.IsFinite(camera.Z))
            return false;
        var scale = Descriptor.CellSizeMeters;
        var radius = Math.BitIncrement(radiusMeters / scale);
        if (!double.IsFinite(radius))
            return false;
        if (!TryAxis(camera.X / scale, radius, FineMinimum.X, FineMaximum.X, out var minX, out var maxX) ||
            !TryAxis(camera.Y / scale, radius, FineMinimum.Y, FineMaximum.Y, out var minY, out var maxY) ||
            !TryAxis(camera.Z / scale, radius, FineMinimum.Z, FineMaximum.Z, out var minZ, out var maxZ) ||
            (maxX - minX + 1) * (maxY - minY + 1) * (maxZ - minZ + 1) > 125)
            return false;
        var source = (IPlanetBrickSource?)generation.Overlay ?? generation.Source;
        for (var z = minZ; z <= maxZ; z++)
        for (var y = minY; y <= maxY; y++)
        for (var x = minX; x <= maxX; x++)
            if (source.SampleDensity(new(x, y, z)) <= 0)
                return false;
        return true;
    }

    private static bool SupportsMesher(uint version) => version == 2;

    private static bool TryAxis(double center, double radius, long fineMin, long fineMax, out long minimum, out long maximum)
    {
        minimum = maximum = 0;
        // Bound conversion precision as well as canonical sampler validity. At this magnitude
        // adjacent-double expansion encloses division before selecting incident cells.
        if (!double.IsFinite(center) || Math.Abs(center) > (1L << 50))
            return false;
        // Enumerate the vertices of every closed unit cell incident to the
        // outward near-ball AABB. At an integer upper face its successor vertex
        // is still required; an additional whole-cell halo is not required.
        var low = Math.Floor(Math.BitDecrement(Math.BitDecrement(center) - radius));
        var upperFloor = Math.Floor(Math.BitIncrement(Math.BitIncrement(center) + radius));
        if (!double.IsFinite(low) || !double.IsFinite(upperFloor) ||
            low < -PlanetDensityField.MaximumCoordinate || low > PlanetDensityField.MaximumCoordinate ||
            upperFloor < -PlanetDensityField.MaximumCoordinate || upperFloor > PlanetDensityField.MaximumCoordinate)
            return false;
        var first = checked((long)low);
        var last = checked((long)upperFloor + 1);
        if (last > PlanetDensityField.MaximumCoordinate || first < fineMin || last > fineMax ||
            first > last || last - first > 4)
            return false;
        minimum = first;
        maximum = last;
        return true;
    }
}

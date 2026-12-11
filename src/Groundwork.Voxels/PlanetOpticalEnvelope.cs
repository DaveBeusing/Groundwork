namespace Groundwork.Voxels;

/// <summary>
/// An immutable outer bound on negative canonical density lattice vertices of one exact source.
/// This is not a triangle, opaque-depth, publication, or optical no-hit coverage certificate.
/// Meshing stride, stencils, current publication coverage and view admission require separate proofs.
/// </summary>
public sealed class PlanetOpticalEnvelope
{
    private readonly WeakReference<IPlanetBrickSource> _source;

    private PlanetOpticalEnvelope(IPlanetBrickSource source, string? overlaySha256,
        double radiusCells, double radiusMeters)
    {
        _source = new(source);
        Descriptor = source.Descriptor;
        OverlaySha256 = overlaySha256;
        NegativeVertexRadiusCells = radiusCells;
        NegativeVertexRadiusMeters = radiusMeters;
    }

    /// <summary>The immutable descriptor; its canonical planet center is lattice origin.</summary>
    public PlanetDescriptor Descriptor { get; }
    /// <summary>Digest of all final overlay writes, or null for the unedited canonical source.</summary>
    public string? OverlaySha256 { get; }
    /// <summary>Outward-rounded radius in canonical lattice cells, enclosing negative vertices only.</summary>
    public double NegativeVertexRadiusCells { get; }
    /// <summary>The same negative-vertex bound in descriptor meters, outward rounded.</summary>
    public double NegativeVertexRadiusMeters { get; }

    internal bool MatchesSource(IPlanetBrickSource source) =>
        _source.TryGetTarget(out var bound) && ReferenceEquals(bound, source);

    // Preparation only: no reader ownership, cached admission, publication or runtime authority.
    internal static bool TryCreate(IPlanetBrickSource source, out PlanetOpticalEnvelope? envelope)
    {
        envelope = null;
        var overlay = source as VolumeEditOverlay;
        var baseline = source as PlanetDensityField ?? overlay?.DensityBaseline;
        if (baseline is null || overlay is not null && overlay.Count > VolumeStreamingCoordinator.MaximumOverlaySamples)
            return false;
        try
        {
            // V1's origin interval minimum is exactly -(quantized radius + HighElevation +
            // Mountains.Amplitude + Detail.Amplitude). Negative samples have rounded radial
            // norm strictly below this sum. The extra density unit exceeds nearest-norm error.
            var maximumUnits = checked(-baseline.GetDensityInterval(default, default).Minimum);
            var cells = maximumUnits <= 0 ? 0 : OutwardUnits(maximumUnits);
            if (overlay is not null)
                cells = overlay.ExpandNegativeVertexRadiusCells(cells);
            var meters = cells == 0 ? 0 : Math.BitIncrement(cells * baseline.Descriptor.CellSizeMeters);
            if (!double.IsFinite(cells) || !double.IsFinite(meters))
                return false;
            envelope = new(source, overlay is null ? null : Convert.ToHexStringLower(overlay.Digest), cells, meters);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    internal static double OutwardVertexRadiusCells(LatticeCoordinate vertex)
    {
        PlanetDensityField.ValidateCoordinate(vertex);
        var squared = Square(vertex.X) + Square(vertex.Y) + Square(vertex.Z);
        return OutwardUnits(PlanetDensityField.NearestSquareRoot(squared << 16));
    }

    private static double OutwardUnits(long units) =>
        Math.BitIncrement(Math.ScaleB((double)checked(units + 1), -8));

    private static UInt128 Square(long value) => (UInt128)((Int128)value * value);
}

namespace Groundwork.Voxels;

// Only known immutable generator implementations may supply analytic proofs.
// IPlanetBrickSource intentionally makes no interval promise for custom fields.
internal static class PlanetDensityIntervals
{
    internal static bool TryGet(IPlanetBrickSource source, LatticeCoordinate minimum,
        LatticeCoordinate maximum, out PlanetDensityInterval interval)
    {
        switch (source)
        {
            case PlanetDensityField field:
                // The local corner bound is contained in the recipe envelope and needs no samples.
                interval = field.GetLocalDensityInterval(minimum, maximum);
                return true;
            case PlanetGeologyField geology:
                // V2/V3 widen the uncarved bound with relief extrema and cave reach.
                interval = geology.GetLocalDensityInterval(minimum, maximum);
                return true;
            case VolumeEditOverlay overlay:
                return overlay.TryGetDensityInterval(minimum, maximum, out interval);
            default:
                // Custom fields make no interval promise.
                interval = default;
                return false;
        }
    }
}

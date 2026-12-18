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
            case VolumeEditOverlay overlay:
                return overlay.TryGetDensityInterval(minimum, maximum, out interval);
            default:
                // In particular, V2/V3 cavities and connected relief require their
                // own bound. Never apply the uncarved V1 envelope to those fields.
                interval = default;
                return false;
        }
    }
}

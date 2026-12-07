namespace Groundwork.Rendering.Celestial;

/// <summary>Bounded copied catalogue. Source IDs must be unique; a rejected catalogue allocates no storage.</summary>
public sealed class CelestialCatalogue
{
    public const int MaximumStars = 1024;
    private readonly CelestialStar[] _stars;

    private CelestialCatalogue(CelestialStar[] stars) => _stars = stars;

    public ReadOnlySpan<CelestialStar> Stars => _stars;

    public static bool TryCreate(ReadOnlySpan<CelestialStar> stars, out CelestialCatalogue? catalogue)
    {
        catalogue = null;
        if (stars.IsEmpty || stars.Length > MaximumStars)
            return false;
        // A bounded scan avoids allocating a hash set before all source data is accepted.
        for (var i = 0; i < stars.Length; ++i)
        {
            if (!stars[i].IsValid)
                return false;
            for (var j = 0; j < i; ++j)
                if (stars[i].SourceId == stars[j].SourceId)
                    return false;
        }
        catalogue = new(stars.ToArray());
        return true;
    }
}

namespace Groundwork.Voxels;

/// <summary>Inclusive conservative bounds in canonical, quantized density units.</summary>
public readonly record struct PlanetDensityInterval
{
    public PlanetDensityInterval(long minimum, long maximum)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimum, maximum);
        Minimum = minimum;
        Maximum = maximum;
    }

    public long Minimum { get; }
    public long Maximum { get; }

    /// <summary>True when no negative/nonnegative sample pair can exist. Zero is outside.</summary>
    public bool IsSurfaceFree => Maximum < 0 || Minimum >= 0;
}

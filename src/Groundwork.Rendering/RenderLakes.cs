namespace Groundwork.Rendering;

/// <summary>A water surface of its own above the sea.</summary>
/// <param name="Axis">Direction from the planet center through the middle of the lake, with a length of one.</param>
/// <param name="LevelMeters">Height of the surface above the sea.</param>
/// <param name="RadiusMeters">Distance from the axis, measured at the sea level, where the surface ends. The ground there must
/// be higher than the water, or the edge shows.</param>
public readonly record struct RenderLake(PropPoint Axis, double LevelMeters, double RadiusMeters)
{
    /// <summary>How far the lake is frozen: 0 is open water, 1 a closed cover with fine cracks.</summary>
    public float Ice { get; init; }

    internal bool IsValid => Ice is >= 0 and <= 1 && Axis.IsValid && Math.Abs(Axis.LengthSquared - 1) < 1e-6 && LevelMeters is > 0 and <= 1e6 &&
        RadiusMeters is > 0 and <= 1e6;
}

/// <summary>The lakes of a frame. The renderer keeps no copy, so later frames can use the same value again.</summary>
public sealed class RenderLakes
{
    public const int Maximum = 16;
    private readonly RenderLake[] _lakes;

    public RenderLakes(ReadOnlySpan<RenderLake> lakes)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lakes.Length, Maximum, nameof(lakes));
        foreach (var lake in lakes)
            if (!lake.IsValid)
                throw new ArgumentOutOfRangeException(nameof(lakes), lake, "A lake needs an axis of length one, a level above the sea and a radius.");
        _lakes = lakes.ToArray();
    }

    public int Count => _lakes.Length;
    internal ReadOnlySpan<RenderLake> All => _lakes;
    public RenderLake this[int index] => _lakes[index];
}

namespace Groundwork.Rendering;

/// <summary>Draws the air of a <see cref="RenderSky"/> also in front of terrain, props and water, so distant ground takes
/// the colors of the sky. It needs linear scene color output. Other renderers keep their pixels.</summary>
/// <param name="ClearMeters">Surfaces nearer than this stay clearer than in real air, without an edge at that distance.
/// Zero keeps real air. Useful where a small planet has dense air.</param>
public readonly record struct RenderSkyHaze(float ClearMeters)
{
    public const float MaximumClearMeters = 1_000_000;

    internal bool IsValid => ClearMeters is >= 0 and <= MaximumClearMeters;
}

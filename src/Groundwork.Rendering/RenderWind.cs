using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Wind over the ground in one frame. It moves the near meshes of the props that have <see cref="PropWindWeights"/>.</summary>
/// <remarks>Everything depends on these values and on the canonical place of a plant. The renderer keeps no state, so plants
/// stand still while the values do, and a new local origin does not move them.</remarks>
/// <param name="Direction">Unit vector in canonical axes that points where the wind blows to. Plants use the part along their ground.</param>
/// <param name="Strength">0 is calm and draws the same pixels as no wind. 1 bends a plant as far as its weights allow.</param>
/// <param name="Seconds">Time of the weather. Plants swing with it.</param>
/// <param name="TravelMeters">How far the air has moved since the start of that time. Gusts cross the ground with it. Add up
/// the velocity of the wind, so that gusts do not jump when it turns.</param>
public readonly record struct RenderWind(Vector3 Direction, float Strength, double Seconds, PropPoint TravelMeters)
{
    public const double MaximumSeconds = 1e9;

    /// <summary>The gust at a canonical place, from 0 between gusts to 1 in the middle of one. It does not contain the strength: plants
    /// there bend with <see cref="Strength"/> * (0.25 + 0.75 * gust). Sound and particles can follow the same gusts.</summary>
    public float Gust(PropPoint place) => PropWind.Gust(TravelMeters, place);

    internal bool IsValid => MathF.Abs(Direction.LengthSquared() - 1) <= 0.0001f && Strength is >= 0 and <= 1 &&
        Seconds is >= 0 and <= MaximumSeconds && TravelMeters.IsValid;
}

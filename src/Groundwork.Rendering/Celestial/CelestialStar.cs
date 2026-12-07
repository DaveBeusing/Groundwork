using System.Numerics;

namespace Groundwork.Rendering.Celestial;

/// <summary>Immutable distant source. RelativeFlux is 10^(-0.4 V magnitude), not exposure.
/// LinearColour has unit Rec.709 luminance; the renderer supplies angular filtering and visibility.</summary>
public readonly record struct CelestialStar(uint SourceId, Vector3 Direction, float RelativeFlux, Vector3 LinearColour)
{
    public static bool TryCreate(uint sourceId, double rightAscensionHours, double declinationDegrees,
        double visualMagnitude, double colourIndex, out CelestialStar star)
    {
        star = default;
        if (sourceId == 0 || !CelestialCoordinates.TryDirection(rightAscensionHours, declinationDegrees, out var direction) ||
            !double.IsFinite(visualMagnitude) || visualMagnitude is < -10 or > 20 ||
            !double.IsFinite(colourIndex) || colourIndex is < -0.5 or > 4)
            return false;
        var colour = ApproximateColour((float)colourIndex);
        star = new(sourceId, direction, (float)Math.Pow(10, -0.4 * visualMagnitude), colour);
        return true;
    }

    internal bool IsValid => SourceId != 0 && CelestialCoordinates.IsUnit(Direction) &&
        RelativeFlux is > 0 and <= 10000 &&
        LinearColour.X is >= 0 and <= 16 && LinearColour.Y is >= 0 and <= 16 && LinearColour.Z is >= 0 and <= 16 &&
        MathF.Abs(Vector3.Dot(LinearColour, new(0.2126f, 0.7152f, 0.0722f)) - 1) <= 0.0001f;

    // Authored presentation approximation, not calibrated stellar spectrophotometry.
    // Interpolate linear RGB anchors then preserve catalogue magnitude through unit luminance.
    private static Vector3 ApproximateColour(float bv)
    {
        ReadOnlySpan<float> indices = [-0.4f, 0, 0.65f, 1.4f, 2];
        ReadOnlySpan<Vector3> colours = [new(0.55f, 0.65f, 1), new(0.8f, 0.85f, 1),
            new(1, 0.95f, 0.8f), new(1, 0.55f, 0.3f), new(1, 0.35f, 0.15f)];
        var colour = colours[^1];
        if (bv <= indices[0])
            colour = colours[0];
        else
            for (var i = 1; i < indices.Length; ++i)
                if (bv <= indices[i])
                {
                    colour = Vector3.Lerp(colours[i - 1], colours[i], (bv - indices[i - 1]) / (indices[i] - indices[i - 1]));
                    break;
                }
        return colour / Vector3.Dot(colour, new(0.2126f, 0.7152f, 0.0722f));
    }
}

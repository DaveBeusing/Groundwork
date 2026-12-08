using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Allocation-free local-coefficient reference for the bounded procedural aurora v1 field.
/// It emits into the shared optical source; atmospheric/cloud/fog extinction is supplied and summed separately.
/// This is not a ray integrator, planet-occlusion test, exposure transform or world-event scheduler.</summary>
public static class AuroraField
{
    /// <summary>Full animation repeat period in simulation seconds. Integer temporal harmonics preserve the wrap.</summary>
    public const double AnimationPeriodSeconds = 4096;

    /// <summary>Bounded native phase. Invalid time returns NaN; ordinary frame admission must reject it.</summary>
    public static float AnimationPhase(double simulationTimeSeconds) =>
        double.IsFinite(simulationTimeSeconds) && simulationTimeSeconds >= 0
            ? (float)((simulationTimeSeconds % AnimationPeriodSeconds) * (Math.Tau / AnimationPeriodSeconds))
            : float.NaN;

    /// <summary>Stable bounded native seed phase, using all seed bits before reducing to 24 bits.</summary>
    public static float SeedPhase(uint seed) => (unchecked(seed * 747796405u + 2891336453u) >> 8) * (MathF.Tau / 16777216);

    /// <summary>Evaluate at an absolute planet-centred position in metres, never a camera-relative/rebased position.
    /// Outside the finite shell the valid result is zero. Invalid inputs fail with a zero result.
    /// The zero-extinction RGB source has units of scene-linear radiance per metre.</summary>
    public static bool TrySample(in RenderAurora aurora, float planetRadiusMeters, Vector3 planetPositionMeters,
        out OpticalMedium medium)
    {
        medium = default;
        if (!aurora.IsValid(planetRadiusMeters) ||
            !float.IsFinite(planetPositionMeters.X) || !float.IsFinite(planetPositionMeters.Y) ||
            !float.IsFinite(planetPositionMeters.Z))
            return false;
        if (aurora.Activity == 0 || aurora.EmissionRadiance == 0)
            return true;

        var x = (double)planetPositionMeters.X;
        var y = (double)planetPositionMeters.Y;
        var z = (double)planetPositionMeters.Z;
        var radius = Math.Sqrt(x * x + y * y + z * z);
        var height = (radius - planetRadiusMeters - aurora.BaseAltitudeMeters) / aurora.ThicknessMeters;
        if (height <= 0 || height >= 1)
            return true;

        var direction = new Vector3((float)(x / radius), (float)(y / radius), (float)(z / radius));
        var magnetic = Vector3.Transform(direction, Quaternion.Conjugate(Quaternion.Normalize(aurora.MagneticToPlanet)));
        var longitude = Math.Atan2(magnetic.Z, magnetic.X);
        var phase = (double)AnimationPhase(aurora.SimulationTimeSeconds);
        var seed = (double)SeedPhase(aurora.Seed);
        var foldActivity = 0.15 + 0.85 * aurora.Activity;
        var foldedLongitude = longitude + foldActivity * (0.12 * Math.Sin(5 * longitude + 127 * phase + seed) +
            0.04 * Math.Sin(11 * longitude - 61 * phase + 2 * seed));
        var ovalCentre = 0.72 + 0.07 * aurora.Activity +
            0.025 * Math.Sin(3 * longitude + 127 * phase + seed) +
            0.02 * Math.Sin(7 * longitude - 61 * phase + 2 * seed);
        var width = 0.0015 + 0.0035 * aurora.Activity;
        var across = (Math.Abs(magnetic.Y) - ovalCentre) / width;
        var curtain = Math.Exp(-across * across);
        var rayPhase = 313 * foldedLongitude + 257 * phase + seed + 4 * height +
            1.6 * Math.Sin(67 * foldedLongitude - 61 * phase + seed) +
            0.65 * Math.Sin(173 * foldedLongitude + 127 * phase + 2 * seed);
        var ray = 0.5 + 0.5 * Math.Sin(rayPhase);
        var raySquared = ray * ray;
        var rayFourth = raySquared * raySquared;
        var rays = 0.03 + 0.97 * rayFourth * rayFourth;
        var envelope = SmoothStep(0, 0.15, height) * (1 - SmoothStep(0.65, 1, height));
        var density = curtain * rays * envelope;
        var colour = Vector3.Lerp(new(0.18f, 1, 0.42f), new(1, 0.12f, 0.32f), (float)SmoothStep(0.5, 0.95, height));
        var scale = (float)(density * aurora.Activity * aurora.EmissionRadiance / aurora.ThicknessMeters);
        medium = new(Vector3.Zero, colour * scale);
        return true;
    }

    private static double SmoothStep(double lower, double upper, double value)
    {
        var t = Math.Clamp((value - lower) / (upper - lower), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

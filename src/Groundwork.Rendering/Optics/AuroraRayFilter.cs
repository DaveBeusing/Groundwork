using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Portable footprint reference for the aurora v1 ray modulation.
/// This averages unresolved phase detail, not the curtain envelope or an optical interval.
/// It has no visibility, exposure, timing or world-state authority.</summary>
public static class AuroraRayFilter
{
    /// <summary>Exact phase average of ((1 + sin(phase)) / 2)^8.</summary>
    public const float MeanPower = 12870f / 65536f;
    private const float ResolvedPhaseSpan = 0.5f;

    /// <summary>Retain resolved ray power and smoothly average unresolved detail over one phase cycle.
    /// At a fixed footprint this convex blend preserves the field's phase-average source energy.</summary>
    public static float FilterPower(float power, float phaseSpan)
    {
        if (power is not (>= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(power));
        if (!float.IsFinite(phaseSpan) || phaseSpan < 0)
            throw new ArgumentOutOfRangeException(nameof(phaseSpan));
        if (phaseSpan <= ResolvedPhaseSpan) return power;
        if (phaseSpan >= MathF.Tau) return MeanPower;
        var weight = (phaseSpan - ResolvedPhaseSpan) / (MathF.Tau - ResolvedPhaseSpan);
        weight *= weight * (3 - 2 * weight);
        return power + (MeanPower - power) * weight;
    }

    /// <summary>Bound the authored phase variation over a magnetic-frame march segment and a local pixel ball.
    /// All lengths must use the same units; the ray is unit length. The result saturates at one phase cycle,
    /// because larger footprints choose the same mean. Pixel diameter is supplied by the caller's local view
    /// differential estimate, not inferred from world or terrain coverage.</summary>
    public static float PhaseSpanBound(Vector3 magneticPosition, Vector3 magneticRay, float segmentLength,
        float pixelDiameter, float thickness, float activity)
    {
        if (!Finite(magneticPosition) || magneticPosition == Vector3.Zero)
            throw new ArgumentOutOfRangeException(nameof(magneticPosition));
        if (!Finite(magneticRay) || Math.Abs((double)magneticRay.X * magneticRay.X +
            (double)magneticRay.Y * magneticRay.Y + (double)magneticRay.Z * magneticRay.Z - 1) > 0.0001)
            throw new ArgumentOutOfRangeException(nameof(magneticRay));
        if (!float.IsFinite(segmentLength) || segmentLength < 0)
            throw new ArgumentOutOfRangeException(nameof(segmentLength));
        if (!float.IsFinite(pixelDiameter) || pixelDiameter < 0)
            throw new ArgumentOutOfRangeException(nameof(pixelDiameter));
        if (!float.IsFinite(thickness) || thickness <= 0)
            throw new ArgumentOutOfRangeException(nameof(thickness));
        if (activity is not (>= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(activity));
        if (segmentLength == 0 && pixelDiameter == 0) return 0;

        double x = magneticPosition.X, z = magneticPosition.Z;
        double dx = magneticRay.X, dz = magneticRay.Z;
        var projectedSpeedSquared = dx * dx + dz * dz;
        var half = segmentLength * 0.5;
        var closestOffset = projectedSpeedSquared > 0
            ? Math.Clamp(-(x * dx + z * dz) / projectedSpeedSquared, -half, half) : 0;
        var closestX = x + closestOffset * dx;
        var closestZ = z + closestOffset * dz;
        var minimumRadiusSquared = closestX * closestX + closestZ * closestZ;
        var radius = Math.Sqrt(x * x + (double)magneticPosition.Y * magneticPosition.Y + z * z);
        var radiusFloor = radius * 0.000001;
        if (minimumRadiusSquared <= radiusFloor * radiusFloor) return MathF.Tau;
        // d(atan2(z,x))/ds = (x*dz-z*dx)/(x*x+z*z); its numerator is constant on a line.
        var segmentLongitude = Math.Min(Math.Tau,
            Math.Abs(x * dz - z * dx) * segmentLength / minimumRadiusSquared);
        var minimumRadius = Math.Sqrt(minimumRadiusSquared);
        var pixelLongitude = minimumRadius <= pixelDiameter * 0.5 ? Math.Tau :
            Math.Min(Math.Tau, pixelDiameter / Math.Max(minimumRadius - pixelDiameter * 0.5, radiusFloor));
        // Small upward margins cover represented coefficients; no sampled derivative cancellation is used.
        var longitudeSlope = 532.6501 * (1 + 1.040001 * (0.15 + 0.85 * activity));
        var phaseSpan = longitudeSlope * Math.Min(Math.Tau, segmentLongitude + pixelLongitude) +
            4 * ((double)segmentLength + pixelDiameter) / thickness;
        return (float)Math.Min(Math.Tau, phaseSpan);
    }

    private static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

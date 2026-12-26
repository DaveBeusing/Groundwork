using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Bounded CPU reference for finite auroral-shell ray integration. It does not import device depth,
/// own scene visibility or evaluate spatially varying cloud/fog lighting. Canonical opaque ray distance is caller-owned.</summary>
public static class AuroraRayIntegration
{
    /// <summary>Maximum total aurora field evaluations, shared by both visible shell intervals.</summary>
    public const int MaximumSteps = 128;

    /// <summary>Maximum admitted finite integration distance in planet radii.</summary>
    public const double MaximumDistanceInPlanetRadii = 128;

    /// <summary>Integrate a planet-centred ray in metres up to the nearest supplied opaque distance or spherical planet.
    /// The eye must be on/outside the spherical planet; the direction must be unit length. The finite no-hit bound
    /// is supplied through the same distance argument. Additional constant-medium coefficients apply over the whole
    /// clipped ray and are summed with local aurora emission before integration, including prefix attenuation.
    /// Midpoint quadrature spends at most <paramref name="maxSteps"/> field evaluations across at most two intervals.
    /// This reference supplies no adaptive skipping, temporal history, exposure or final background-visibility decision.</summary>
    public static bool TryIntegrate(in RenderAurora aurora, float planetRadiusMeters, Vector3 planetEyeMeters,
        Vector3 unitRay, double opaqueDistanceMeters, int maxSteps, in OpticalMedium additionalConstantMedium,
        out OpticalSegment segment, out AuroraRayStatistics statistics)
    {
        segment = OpticalSegment.Identity;
        statistics = default;
        if (!aurora.IsValid(planetRadiusMeters) || !additionalConstantMedium.IsValid ||
            !Finite(planetEyeMeters) || !Finite(unitRay) ||
            !double.IsFinite(opaqueDistanceMeters) || opaqueDistanceMeters < 0 ||
            opaqueDistanceMeters > MaximumDistanceInPlanetRadii * planetRadiusMeters ||
            maxSteps is < 2 or > MaximumSteps)
            return false;

        var eye = new RayVector(planetEyeMeters.X, planetEyeMeters.Y, planetEyeMeters.Z);
        var direction = new RayVector(unitRay.X, unitRay.Y, unitRay.Z);
        var directionSquared = direction.LengthSquared;
        if (Math.Abs(directionSquared - 1) > 0.0001 ||
            eye.LengthSquared < (double)planetRadiusMeters * planetRadiusMeters)
            return false;
        direction *= 1 / Math.Sqrt(directionSquared);

        var far = opaqueDistanceMeters;
        if (IntersectSphere(eye, direction, planetRadiusMeters, out var planetNear, out var planetFar) &&
            planetNear >= 0 && planetFar > planetNear)
            far = Math.Min(far, planetNear);
        var planetClipped = far < opaqueDistanceMeters;
        Span<RayInterval> intervals = stackalloc RayInterval[2];
        var count = ShellIntervals(eye, direction, planetRadiusMeters + (double)aurora.BaseAltitudeMeters,
            planetRadiusMeters + (double)aurora.BaseAltitudeMeters + aurora.ThicknessMeters, far, intervals);
        if (aurora.Activity == 0 || aurora.EmissionRadiance == 0)
            count = 0;

        var accumulator = OpticalSegment.Identity;
        var cursor = 0d;
        var samples = 0;
        var firstSteps = count == 2
            ? Math.Clamp((int)Math.Round(maxSteps * intervals[0].Length / (intervals[0].Length + intervals[1].Length)), 1, maxSteps - 1)
            : maxSteps;
        Span<OpticalMedium> media = stackalloc OpticalMedium[2];
        media[0] = additionalConstantMedium;
        for (var index = 0; index < count; index++)
        {
            var interval = intervals[index];
            if (!IntegrateConstant(additionalConstantMedium, interval.Start - cursor, ref accumulator))
                return false;
            var steps = index == 0 ? firstSteps : maxSteps - firstSteps;
            var length = interval.Length / steps;
            for (var step = 0; step < steps; step++)
            {
                var distance = interval.Start + (step + 0.5) * length;
                var point = eye + direction * distance;
                if (!AuroraField.TrySampleSegment(aurora, planetRadiusMeters, new((float)point.X, (float)point.Y, (float)point.Z),
                        new((float)direction.X, (float)direction.Y, (float)direction.Z), length, 0, out media[1]) ||
                    !OpticalComposition.TryIntegrateHomogeneous(media, length, out var local) ||
                    !Accumulate(local, ref accumulator))
                    return false;
                samples++;
            }
            cursor = interval.End;
        }
        if (!IntegrateConstant(additionalConstantMedium, far - cursor, ref accumulator))
            return false;
        segment = accumulator;
        statistics = new(count, samples, far, planetClipped);
        return true;
    }

    private static bool IntegrateConstant(in OpticalMedium medium, double distance, ref OpticalSegment accumulated)
    {
        Span<OpticalMedium> media = stackalloc OpticalMedium[1];
        media[0] = medium;
        return OpticalComposition.TryIntegrateHomogeneous(media, distance, out var local) &&
            Accumulate(local, ref accumulated);
    }

    private static bool Accumulate(in OpticalSegment local, ref OpticalSegment accumulated)
    {
        if (!OpticalComposition.TryComposeFrontToBack(accumulated, local, out var composed))
            return false;
        accumulated = composed;
        return true;
    }

    private static int ShellIntervals(in RayVector eye, in RayVector direction, double inner, double outer,
        double far, Span<RayInterval> intervals)
    {
        if (!IntersectSphere(eye, direction, outer, out var outerNear, out var outerFar))
            return 0;
        var start = Math.Max(0, outerNear);
        var end = Math.Min(far, outerFar);
        if (end <= start)
            return 0;
        if (!IntersectSphere(eye, direction, inner, out var innerNear, out var innerFar))
        {
            intervals[0] = new(start, end);
            return 1;
        }
        var count = 0;
        var firstEnd = Math.Min(end, innerNear);
        if (firstEnd > start)
            intervals[count++] = new(start, firstEnd);
        var secondStart = Math.Max(start, innerFar);
        if (secondStart < end)
            intervals[count++] = new(secondStart, end);
        return count;
    }

    private static bool IntersectSphere(in RayVector eye, in RayVector direction, double radius,
        out double near, out double far)
    {
        near = far = 0;
        var b = eye.X * direction.X + eye.Y * direction.Y + eye.Z * direction.Z;
        var c = eye.LengthSquared - radius * radius;
        var discriminant = b * b - c;
        if (discriminant < 0)
            return false;
        // Product-of-roots form avoids cancellation for the root close to a distant eye.
        var q = -b - Math.CopySign(Math.Sqrt(discriminant), b);
        var other = q == 0 ? 0 : c / q;
        near = Math.Min(q, other);
        far = Math.Max(q, other);
        return true;
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private readonly record struct RayInterval(double Start, double End)
    {
        internal double Length => End - Start;
    }

    private readonly record struct RayVector(double X, double Y, double Z)
    {
        internal double LengthSquared => X * X + Y * Y + Z * Z;
        public static RayVector operator +(RayVector a, RayVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static RayVector operator *(RayVector value, double scale) => new(value.X * scale, value.Y * scale, value.Z * scale);
    }
}

/// <summary>Actual bounded work and geometric clipping, not a proof of device-depth or presentation validity.</summary>
public readonly record struct AuroraRayStatistics(int IntervalCount, int SampleCount, double ClippedDistanceMeters,
    bool PlanetClipped);

using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Portable optical reference arithmetic, independent of renderer execution and resource ownership.</summary>
public static class OpticalComposition
{
    /// <summary>Sum coextensive homogeneous medium coefficients before integrating one bounded ray interval.
    /// The caller clips the interval to current opaque depth and medium boundaries. This does not evaluate
    /// lighting, spatial density or multiple scattering. Invalid inputs and unrepresentable HDR results fail.</summary>
    public static bool TryIntegrateHomogeneous(ReadOnlySpan<OpticalMedium> media, double distanceMeters,
        out OpticalSegment segment)
    {
        segment = OpticalSegment.Identity;
        if (!double.IsFinite(distanceMeters) || distanceMeters < 0)
            return false;

        double ex = 0, ey = 0, ez = 0, sx = 0, sy = 0, sz = 0;
        foreach (var medium in media)
        {
            if (!medium.IsValid)
                return false;
            ex += medium.ExtinctionPerMeter.X;
            ey += medium.ExtinctionPerMeter.Y;
            ez += medium.ExtinctionPerMeter.Z;
            sx += medium.SourceRadiancePerMeter.X;
            sy += medium.SourceRadiancePerMeter.Y;
            sz += medium.SourceRadiancePerMeter.Z;
        }

        var x = IntegrateChannel(ex, sx, distanceMeters);
        var y = IntegrateChannel(ey, sy, distanceMeters);
        var z = IntegrateChannel(ez, sz, distanceMeters);
        if (!FitsFloat(x.Radiance) || !FitsFloat(y.Radiance) || !FitsFloat(z.Radiance))
            return false;
        segment = new(new((float)x.Radiance, (float)y.Radiance, (float)z.Radiance),
            new((float)x.Transmittance, (float)y.Transmittance, (float)z.Transmittance));
        return true;
    }

    /// <summary>Compose disjoint intervals ordered from the eye toward the background.
    /// Overlapping media must first have their coefficients integrated together for each shared interval.</summary>
    public static bool TryComposeFrontToBack(in OpticalSegment near, in OpticalSegment far,
        out OpticalSegment segment)
    {
        segment = OpticalSegment.Identity;
        if (!near.IsValid || !far.IsValid ||
            !TryAddAttenuated(near.Radiance, near.Transmittance, far.Radiance, out var radiance))
            return false;
        segment = new(radiance, near.Transmittance * far.Transmittance);
        return true;
    }

    /// <summary>Add opaque-scene or space-source linear HDR radiance behind the integrated interval.
    /// Apply exposure and a display transfer only after optical composition.</summary>
    public static bool TryApplyBackground(in OpticalSegment foreground, Vector3 backgroundRadiance,
        out Vector3 radiance)
    {
        radiance = Vector3.Zero;
        return foreground.IsValid && IsNonnegativeFinite(backgroundRadiance) &&
            TryAddAttenuated(foreground.Radiance, foreground.Transmittance, backgroundRadiance, out radiance);
    }

    internal static bool IsNonnegativeFinite(Vector3 value) =>
        float.IsFinite(value.X) && value.X >= 0 && float.IsFinite(value.Y) && value.Y >= 0 &&
        float.IsFinite(value.Z) && value.Z >= 0;

    private static (double Radiance, double Transmittance) IntegrateChannel(double extinction, double source, double distance)
    {
        if (distance == 0)
            return (0, 1);
        if (extinction == 0)
            return (source * distance, 1);

        var opticalDepth = extinction * distance;
        var transmittance = Math.Exp(-opticalDepth);
        // Avoid cancellation in 1-exp(-tau) for thin/emissive segments. Through fourth order,
        // relative truncation error at tau=1e-4 is smaller than double rounding in the final float.
        var absorbed = opticalDepth < 1e-4
            ? opticalDepth * (1 - opticalDepth * (0.5 - opticalDepth * (1.0 / 6 - opticalDepth / 24)))
            : 1 - transmittance;
        return (source / extinction * absorbed, transmittance);
    }

    private static bool TryAddAttenuated(Vector3 foreground, Vector3 transmittance, Vector3 background, out Vector3 radiance)
    {
        radiance = Vector3.Zero;
        var x = (double)foreground.X + (double)transmittance.X * background.X;
        var y = (double)foreground.Y + (double)transmittance.Y * background.Y;
        var z = (double)foreground.Z + (double)transmittance.Z * background.Z;
        if (!FitsFloat(x) || !FitsFloat(y) || !FitsFloat(z))
            return false;
        radiance = new((float)x, (float)y, (float)z);
        return true;
    }

    private static bool FitsFloat(double value) => double.IsFinite(value) && value is >= 0 and <= float.MaxValue;
}

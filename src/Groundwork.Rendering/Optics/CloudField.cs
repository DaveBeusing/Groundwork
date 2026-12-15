using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Allocation-free bounded cloud density provider for the shared optical coefficient contract.
/// No terrain queries, lighting rays, integration, resources, camera state or temporal history are retained.</summary>
public static class CloudField
{
    /// <summary>Both fixed octaves repeat after this many feature cells on each canonical axis.</summary>
    public const int PeriodCells = 64;
    /// <summary>Two trilinear value-noise octaves, eight lattice corners each, independent of input values.</summary>
    public const int LatticeSamplesPerDensity = 16;

    /// <summary>Evaluate canonical absolute planet position, never a camera-relative or rebased point.
    /// Radial altitude is not terrain-relative height. Valid points outside the finite shell return zero.
    /// The caller must bound ray traversal; this function certifies no empty-space interval or opaque depth.</summary>
    public static bool TryDensity(in CloudProfile profile, float planetRadiusMeters, Vector3 planetPositionMeters,
        out float density) => TryDensityCore(profile, planetRadiusMeters, planetPositionMeters, false, out density);

    // Light-only approximation: retain the seeded shape/envelope, replace detail by its mean.
    // This grants no empty-space or remaining-source bound and never changes view density.
    internal static bool TryLightDensity(in CloudProfile profile, float planetRadiusMeters,
        Vector3 planetPositionMeters, CloudLightDensityQuality quality, out float density) =>
        TryDensityCore(profile, planetRadiusMeters, planetPositionMeters,
            quality == CloudLightDensityQuality.ShapeOnly, out density);

    private static bool TryDensityCore(in CloudProfile profile, float planetRadiusMeters,
        Vector3 planetPositionMeters, bool shapeOnly, out float density)
    {
        density = 0;
        if (!profile.IsValid(planetRadiusMeters) || !Finite(planetPositionMeters))
            return false;
        if (profile.Coverage == 0)
            return true;
        var x = (double)planetPositionMeters.X;
        var y = (double)planetPositionMeters.Y;
        var z = (double)planetPositionMeters.Z;
        var height = (Math.Sqrt(x * x + y * y + z * z) - planetRadiusMeters - profile.BaseAltitudeMeters) /
            profile.ThicknessMeters;
        if (height <= 0 || height >= 1)
            return true;

        x = AdvectedCell(x, profile.WindMetersPerSecond.X, profile);
        y = AdvectedCell(y, profile.WindMetersPerSecond.Y, profile);
        z = AdvectedCell(z, profile.WindMetersPerSecond.Z, profile);
        // The cirrus chart stretches the existing bounded field into thin wind-advected wisps.
        // Both octaves share this chart, so no extra noise evaluations or temporal state are needed.
        if (profile.Shape == CloudShape.Cirrus)
        {
            y *= 2;
            z *= 3;
        }
        var shape = Noise(x, y, z, profile.Seed);
        var detail = shapeOnly ? 0.5 : Noise(4 * x, 4 * y, 4 * z, profile.Seed ^ 0x9e3779b9u);
        var envelope = SmoothStep(height / 0.15) * SmoothStep((1 - height) / 0.25);
        // Stratus retains a broad connected layer; cumulus uses stronger shape contrast and eroded detail.
        var field = profile.Shape == CloudShape.Stratus
            ? 0.65 + 0.25 * shape + 0.10 * detail
            : 0.80 * shape + 0.20 * detail;
        if (profile.Shape == CloudShape.Cirrus)
        {
            field = 0.70 * shape + 0.30 * detail;
            var thin = Math.Sin(Math.PI * height);
            envelope = SmoothStep(height / 0.08) * SmoothStep((1 - height) / 0.12) * thin * thin;
        }
        else if (profile.Shape == CloudShape.Cumulonimbus)
        {
            // A broad upper anvil and narrower lower body, within the caller's radial shell.
            field = Math.Clamp(field + 0.18 * SmoothStep((height - 0.45) / 0.35), 0, 1);
            envelope = SmoothStep(height / 0.08) * SmoothStep((1 - height) / 0.15) *
                (0.65 + 0.35 * SmoothStep(height / 0.6));
        }
        var coverage = Math.Clamp((field - (1 - profile.Coverage)) / profile.Coverage, 0, 1);
        density = (float)(coverage * envelope);
        return true;
    }

    /// <summary>Scale unit-density cloud coefficients. Add other media locally before shared integration.
    /// This does not evaluate sun/sky lighting, self-shadowing, multiple scattering or tone mapping.</summary>
    public static bool TrySample(in CloudProfile profile, float planetRadiusMeters, Vector3 planetPositionMeters,
        out OpticalMedium medium)
    {
        medium = default;
        if (!TryDensity(profile, planetRadiusMeters, planetPositionMeters, out var density))
            return false;
        medium = new(profile.ExtinctionPerMeter * density, profile.SourceRadiancePerMeter * density);
        return true;
    }

    private static double AdvectedCell(double position, float velocity, in CloudProfile profile)
    {
        var periodMeters = (double)profile.FeatureSizeMeters * PeriodCells;
        // Reduce time before multiplication; even double.MaxValue time cannot overflow or erase the spatial term.
        var displacement = velocity == 0 ? 0 :
            (profile.SimulationTimeSeconds % (periodMeters / Math.Abs((double)velocity))) * velocity;
        var cell = (position % periodMeters - displacement) / profile.FeatureSizeMeters;
        return (cell % PeriodCells + PeriodCells) % PeriodCells;
    }

    private static double Noise(double x, double y, double z, uint seed)
    {
        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var iz = (int)Math.Floor(z);
        var fx = SmoothStep(x - ix);
        var fy = SmoothStep(y - iy);
        var fz = SmoothStep(z - iz);
        var low = Lerp(Lerp(Value(ix, iy, iz, seed), Value(ix + 1, iy, iz, seed), fx),
            Lerp(Value(ix, iy + 1, iz, seed), Value(ix + 1, iy + 1, iz, seed), fx), fy);
        var high = Lerp(Lerp(Value(ix, iy, iz + 1, seed), Value(ix + 1, iy, iz + 1, seed), fx),
            Lerp(Value(ix, iy + 1, iz + 1, seed), Value(ix + 1, iy + 1, iz + 1, seed), fx), fy);
        return Lerp(low, high, fz);
    }

    private static double Value(int x, int y, int z, uint seed)
    {
        var hash = unchecked(seed ^ (uint)(x & (PeriodCells - 1)) * 0x8da6b343u ^
            (uint)(y & (PeriodCells - 1)) * 0xd8163841u ^ (uint)(z & (PeriodCells - 1)) * 0xcb1ab31fu);
        hash = unchecked((hash ^ (hash >> 16)) * 0x7feb352du);
        hash = unchecked((hash ^ (hash >> 15)) * 0x846ca68bu);
        return ((hash ^ (hash >> 16)) >> 8) / 16777215d;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double SmoothStep(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
    private static bool Finite(Vector3 point) => float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
}

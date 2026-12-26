using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Allocation-free local-coefficient reference for the bounded procedural aurora field.
/// Three thin folded sheets carry rays from four seeded octaves along the magnetic longitude.
/// It emits into the shared optical source; atmospheric/cloud/fog extinction is supplied and summed separately.
/// This is not a ray integrator, planet-occlusion test, exposure transform or world-event scheduler.</summary>
public static class AuroraField
{
    /// <summary>Full animation repeat period in simulation seconds. Integer temporal harmonics preserve the wrap.</summary>
    public const double AnimationPeriodSeconds = 4096;

    /// <summary>Number of folded sheets. The first one follows <see cref="OvalCentreSine"/>.</summary>
    private const int SheetCount = 3;
    /// <summary>Sheet half widths where emission falls to 1/e, in sine of magnetic latitude.</summary>
    private const double SheetWidth = 0.0009;
    private const double Shear = 2.2;
    private const double FirstFold = 0.0045;
    private const double SecondFold = 0.0016;
    // Along-view distance in planet radii over which the pattern is still read at the sheet crossing.
    private const double CrossingReach = 0.01;
    private const double Gain = 1.8;
    private const double Glow = 0.05;
    private const double GlowWidth = 0.006;

    /// <summary>Bounded native phase. Invalid time returns NaN; ordinary frame admission must reject it.</summary>
    public static float AnimationPhase(double simulationTimeSeconds) =>
        double.IsFinite(simulationTimeSeconds) && simulationTimeSeconds >= 0
            ? (float)((simulationTimeSeconds % AnimationPeriodSeconds) * (Math.Tau / AnimationPeriodSeconds))
            : float.NaN;

    /// <summary>Stable bounded native seed phase, using all seed bits before reducing to 24 bits.</summary>
    public static float SeedPhase(uint seed) => (unchecked(seed * 747796405u + 2891336453u) >> 8) * (MathF.Tau / 16777216);

    /// <summary>Sine of the magnetic latitude of the main sheet at a magnetic longitude in radians.
    /// The southern sheet mirrors it.</summary>
    public static double OvalCentreSine(in RenderAurora aurora, double longitude)
    {
        var phase = (double)AnimationPhase(aurora.SimulationTimeSeconds);
        var seed = (double)SeedPhase(aurora.Seed);
        var mean = 0.72 + 0.07 * aurora.Activity;
        var centre = mean;
        // The sheared fold is a contraction with a factor below 0.53.
        for (var iteration = 0; iteration < 48; iteration++)
            centre = mean + Oval(longitude, phase, seed).Offset +
                Fold(longitude + Shear * (centre - mean), phase, seed, aurora.Activity).Offset;
        return centre;
    }

    /// <summary>Evaluate at an absolute planet-centred position in metres, never a camera-relative/rebased position.
    /// Outside the finite shell the valid result is zero. Invalid inputs fail with a zero result.
    /// The zero-extinction RGB source has units of scene-linear radiance per metre.</summary>
    public static bool TrySample(in RenderAurora aurora, float planetRadiusMeters, Vector3 planetPositionMeters,
        out OpticalMedium medium) =>
        TrySampleSegment(aurora, planetRadiusMeters, planetPositionMeters, Vector3.Zero, 0, 0, out medium);

    /// <summary>Evaluate the average source of a short march segment centred at an absolute position.
    /// A sheet thinner than the segment or the pixel widens without changing its integrated emission, and its rays are
    /// read where the view ray meets it. The result therefore neither skips a sheet nor smears its rays.
    /// Direction is a unit vector, or zero for the point field. Lengths are metres.</summary>
    public static bool TrySampleSegment(in RenderAurora aurora, float planetRadiusMeters, Vector3 planetPositionMeters,
        Vector3 unitRay, double segmentLengthMeters, double pixelDiameterMeters, out OpticalMedium medium)
    {
        medium = default;
        if (!aurora.IsValid(planetRadiusMeters) || !Finite(planetPositionMeters) || !Finite(unitRay) ||
            unitRay != Vector3.Zero && Math.Abs(unitRay.LengthSquared() - 1) > 0.0001f ||
            !double.IsFinite(segmentLengthMeters) || segmentLengthMeters < 0 ||
            !double.IsFinite(pixelDiameterMeters) || pixelDiameterMeters < 0)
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

        // Lengths below are in planet radii.
        var toMagnetic = Quaternion.Conjugate(Quaternion.Normalize(aurora.MagneticToPlanet));
        var magnetic = Vector3.Transform(new Vector3((float)(x / radius), (float)(y / radius), (float)(z / radius)), toMagnetic);
        var ray = Vector3.Transform(unitRay, toMagnetic);
        radius /= planetRadiusMeters;
        var segment = segmentLengthMeters / planetRadiusMeters;
        var pixel = pixelDiameterMeters / planetRadiusMeters / radius;
        var phase = (double)AnimationPhase(aurora.SimulationTimeSeconds);
        var seedPhase = SeedPhase(aurora.Seed);
        var side = magnetic.Y < 0 ? -1d : 1d;
        var mean = 0.72 + 0.07 * aurora.Activity;
        var offset = magnetic.Y * side - mean;
        var longitude = Math.Atan2(magnetic.Z, magnetic.X);
        var horizontal = Math.Max(magnetic.X * (double)magnetic.X + magnetic.Z * (double)magnetic.Z, 0.000001);
        var rise = (double)Vector3.Dot(magnetic, ray);
        var longitudeRate = (magnetic.X * (double)ray.Z - magnetic.Z * (double)ray.X) / (horizontal * radius);
        var latitudeRate = side * (ray.Y - magnetic.Y * rise) / radius;
        var heightRate = rise * planetRadiusMeters / aurora.ThicknessMeters;

        var oval = Oval(longitude, phase, seedPhase);
        var fold = Fold(longitude + Shear * offset, phase, seedPhase, aurora.Activity);
        // The shear keeps this slope above 0.47. Dividing by it turns the implicit fold into a distance.
        var slope = 1 - Shear * fold.Slope;
        var distance = (offset - oval.Offset - fold.Offset) / slope;
        var rate = latitudeRate - (oval.Slope + fold.Slope) * longitudeRate / slope;
        var footprint = Math.Max(Math.Abs(rate) * segment, pixel);
        var drift = phase / Math.Tau;
        var patternSeed = BitConverter.SingleToUInt32Bits(seedPhase);
        double red = 0, green = 0, blue = 0;
        for (var sheet = 0; sheet < SheetCount; sheet++)
        {
            var (shift, width, gain) = sheet switch
            {
                0 => (0d, SheetWidth, 1d),
                1 => (0.012, SheetWidth * 1.6, 0.5),
                _ => (-0.018, SheetWidth * 2.4, 0.3),
            };
            var filtered = Math.Max(width, footprint);
            var across = distance - shift * (1 + 0.35 * Math.Sin(5 * longitude + 2 * sheet + seedPhase));
            var relative = across / filtered;
            if (Math.Abs(relative) >= 3) continue;
            // Subtracting exp(-9) ends the profile continuously at three widths.
            var curtain = Math.Max(0, Math.Exp(-relative * relative) - 0.00012340980408668) * width / filtered;
            // Move the pattern lookup to the sheet. A grazing ray keeps its own position and filters instead.
            var limit = width * width / (CrossingReach * CrossingReach);
            var grazing = limit / (rate * rate + limit);
            var toSheet = -across * rate / (rate * rate + limit);
            var turns = (longitude + longitudeRate * toSheet) / Math.Tau + 0.5;
            var level = height + heightRate * toSheet;
            // The crossing is linearized. A quarter of its distance filters the remaining curvature.
            var span = (Math.Abs(longitudeRate) * (segment * grazing + 0.25 * Math.Abs(toSheet)) + pixel / Math.Sqrt(horizontal)) / Math.Tau;
            var sheetSeed = unchecked(patternSeed + (uint)sheet * 0x9e3779b9u);
            var patch = Octave(turns + drift, 64, sheetSeed, span, 0.85);
            var bundle = Octave(turns - drift, 512, sheetSeed ^ 0x51ed27u, span, 0.45);
            var broad = Octave(turns + drift, 2048, sheetSeed ^ 0x2c1b3cu, span, 0.55);
            var fine = Octave(turns - drift, 8192, sheetSeed ^ 0x297a2du, span, 0.45);
            // Bright rays start lower and reach higher.
            var tall = Math.Clamp(0.1 + 0.25 * patch + 0.15 * bundle + 0.15 * broad, 0, 1);
            var border = 0.10 - 0.05 * Math.Clamp(0.5 * patch, 0, 1);
            var envelope = SmoothStep(border - 0.05, border + 0.06, level) *
                Math.Exp(-Math.Max(level - border, 0) * (8 - 5.4 * tall)) * (1 - SmoothStep(0.5, 1, level));
            var emission = Gain * gain * curtain * patch * bundle * broad * fine * envelope;
            var upper = SmoothStep(0.2, 0.85, level);
            red += emission * (0.12 + 0.68 * upper);
            green += emission * (1 - 0.87 * upper);
            blue += emission * (0.40 - 0.02 * upper);
        }
        var glowDistance = distance / GlowWidth;
        var glow = Math.Abs(glowDistance) < 3 ? Glow * Math.Exp(-glowDistance * glowDistance - 3 * height) *
            SmoothStep(0, 0.2, height) * (1 - SmoothStep(0.5, 1, height)) : 0;
        red += 0.12 * glow;
        green += glow;
        blue += 0.40 * glow;
        // One common divisor bounds the source without shifting its hue.
        var scale = (double)aurora.Activity * aurora.EmissionRadiance / aurora.ThicknessMeters /
            Math.Max(1, Math.Max(red, Math.Max(green, blue)));
        medium = new(Vector3.Zero, new((float)(red * scale), (float)(green * scale), (float)(blue * scale)));
        return true;
    }

    /// <summary>Seeded value noise along a closed circle of a power-of-two cell count. Its mean over all cells is one in
    /// expectation, so fading an unresolved octave to one keeps the average emission.</summary>
    public static double Octave(double turns, uint cells, uint seed, double spanTurns, double strength)
    {
        var weight = strength * (1 - SmoothStep(0.5, 1.5, spanTurns * cells));
        if (weight <= 0) return 1;
        var position = (turns - Math.Floor(turns)) * cells;
        var cell = Math.Floor(position);
        var fraction = position - cell;
        fraction *= fraction * (3 - 2 * fraction);
        var low = CellValue((uint)cell & (cells - 1), seed);
        var high = CellValue(((uint)cell + 1) & (cells - 1), seed);
        return 1 + (low + (high - low) * fraction - 1) * weight;
    }

    private static double CellValue(uint cell, uint seed)
    {
        var hash = unchecked(seed ^ cell * 0x8da6b343u);
        hash = unchecked((hash ^ (hash >> 16)) * 0x7feb352du);
        hash = unchecked((hash ^ (hash >> 15)) * 0x846ca68bu);
        var value = ((hash ^ (hash >> 16)) >> 8) / 16777215d;
        return 3 * value * value;
    }

    private static (double Offset, double Slope) Oval(double longitude, double phase, double seed)
    {
        var first = 3 * longitude + 127 * phase + seed;
        var second = 7 * longitude - 61 * phase + 2 * seed;
        return (0.025 * Math.Sin(first) + 0.02 * Math.Sin(second), 0.075 * Math.Cos(first) + 0.14 * Math.Cos(second));
    }

    private static (double Offset, double Slope) Fold(double longitude, double phase, double seed, double activity)
    {
        var first = 29 * longitude + 181 * phase + 3 * seed;
        var second = 67 * longitude - 233 * phase + 5 * seed;
        var strength = 0.15 + 0.85 * activity;
        return (strength * (FirstFold * Math.Sin(first) + SecondFold * Math.Sin(second)),
            strength * (29 * FirstFold * Math.Cos(first) + 67 * SecondFold * Math.Cos(second)));
    }

    private static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static double SmoothStep(double lower, double upper, double value)
    {
        var t = Math.Clamp((value - lower) / (upper - lower), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

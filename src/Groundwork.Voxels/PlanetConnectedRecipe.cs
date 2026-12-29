using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Groundwork.Voxels;

/// <summary>Immutable V3 geology and connected relief settings. Amplitudes are in 1/256 cell units.</summary>
public sealed class PlanetConnectedRecipe
{
    public PlanetConnectedRecipe(PlanetGeologyRecipe geology, int scaleCells,
        int ridgeAmplitude, int mainValleyAmplitude, int tributaryAmplitude, int cutAmplitude)
    {
        ArgumentNullException.ThrowIfNull(geology);
        ArgumentOutOfRangeException.ThrowIfLessThan(scaleCells, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scaleCells, 4096);
        ValidateAmplitude(ridgeAmplitude);
        ValidateAmplitude(mainValleyAmplitude);
        ValidateAmplitude(tributaryAmplitude);
        ValidateAmplitude(cutAmplitude);

        Geology = geology;
        ScaleCells = scaleCells;
        RidgeAmplitude = ridgeAmplitude;
        MainValleyAmplitude = mainValleyAmplitude;
        TributaryAmplitude = tributaryAmplitude;
        CutAmplitude = cutAmplitude;
        Span<byte> canonical = stackalloc byte[56];
        "PLF3"u8.CopyTo(canonical);
        Convert.FromHexString(geology.ParameterSha256).CopyTo(canonical[4..36]);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[36..], scaleCells);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[40..], ridgeAmplitude);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[44..], mainValleyAmplitude);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[48..], tributaryAmplitude);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[52..], cutAmplitude);
        ParameterSha256 = Convert.ToHexStringLower(SHA256.HashData(canonical));
    }

    public PlanetGeologyRecipe Geology { get; }
    public int ScaleCells { get; }
    public int RidgeAmplitude { get; }
    public int MainValleyAmplitude { get; }
    public int TributaryAmplitude { get; }
    public int CutAmplitude { get; }
    public string ParameterSha256 { get; }

    // Portal support is within 12 lattice steps in Manhattan distance.
    internal long MaximumReliefVariation =>
        Change(RidgeAmplitude, 26, 12) +
        Math.Max(Change(MainValleyAmplitude, 19, 12),
            Math.Min(TributaryAmplitude, Change(TributaryAmplitude, 12, 12) + Change(TributaryAmplitude, 32, 12))) +
        Change(CutAmplitude, 12, 18);

    private long Change(int amplitude, int width, int steps)
    {
        if (amplitude == 0)
            return 0;
        // Allow two quantized profile units for endpoint and centre rounding.
        var denominator = width * 256L * ScaleCells;
        var numerator = amplitude * (steps * 256L + 2L * ScaleCells);
        return Math.Min(amplitude, (numerator + denominator - 1) / denominator + 2);
    }

    private static void ValidateAmplitude(int amplitude)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amplitude);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(amplitude, 256 * PlanetDensityField.UnitsPerCell);
    }
}

/// <summary>Nonnegative profile contributions in density units. Overlapping valleys use the deeper floor.</summary>
public readonly record struct PlanetConnectedSample(long Ridge, long MainValley, long Tributary, long Cut)
{
    public long Valley => -Math.Max(MainValley, Tributary);
    public long Elevation => Ridge + Valley - Cut;
}

internal sealed class PlanetConnectedRelief(ulong seed, PlanetConnectedRecipe recipe)
{
    private const ulong PhaseStream = 0x4c414e44464d0003UL;
    private const int Q = 256;
    private const int Period = 256 * Q;
    private const int RidgeWidth = 26 * Q;
    private const int MainWidth = 19 * Q;
    private const int TributaryWidth = 12 * Q;
    private const int CutWidth = 12 * Q;
    private const int CutOffset = 9 * Q;
    private const int FullWeight = 32 * Q;
    private readonly ulong _phase = PlanetDensityField.Mix(seed ^ PhaseStream);

    // Everything that depends on Z alone, in 1/256 profile units: band centres, the cut's distance along Z and
    // the branch weight.
    private readonly record struct Lines(long Ridge, long Main, long Tributary, long CutAlongZ, long Weight, long Z);

    internal PlanetConnectedSample Sample(LatticeCoordinate vertex) =>
        Sample(LinesAt(vertex.Z), ProfileCoordinate(vertex.X, _phase & 255));

    /// <summary>Writes the elevation of consecutive X samples.</summary>
    internal void SampleRow(LatticeCoordinate origin, Span<long> elevation)
    {
        var lines = LinesAt(origin.Z);
        for (var x = 0; x < elevation.Length; x++)
            elevation[x] = Sample(lines, ProfileCoordinate(origin.X + x, _phase & 255)).Elevation;
    }

    private PlanetConnectedSample Sample(in Lines lines, long x) => new(
        Band(WrappedDistance(x, lines.Ridge), RidgeWidth, recipe.RidgeAmplitude),
        Band(WrappedDistance(x, lines.Main), MainWidth, recipe.MainValleyAmplitude),
        Band(WrappedDistance(x, lines.Tributary), TributaryWidth, recipe.TributaryAmplitude) * lines.Weight / FullWeight,
        Band(WrappedDistance(x, lines.Ridge - CutOffset) + lines.CutAlongZ, CutWidth, recipe.CutAmplitude));

    /// <summary>
    /// Conservatively bounds the elevation of every sample whose X and Z lie in the inclusive range.
    /// Every distance changes by at most a fixed rate times the step from the centre of the range, and
    /// each contribution falls monotonically with its distance, so the ends of the distance range give
    /// the ends of the contribution, including rounding.
    /// </summary>
    internal (long Low, long High) Bound(LatticeCoordinate minimum, LatticeCoordinate maximum)
    {
        var centre = minimum with
        {
            X = minimum.X + (maximum.X - minimum.X) / 2,
            Z = minimum.Z + (maximum.Z - minimum.Z) / 2,
        };
        // Quantizing the coordinate adds at most one unit to a step.
        var stepX = (Int128)(maximum.X - centre.X) * Q / recipe.ScaleCells + 1;
        var stepZ = (Int128)(maximum.Z - centre.Z) * Q / recipe.ScaleCells + 1;
        // Beyond this step a range could pass a whole band, or reach the cut across the end of the period.
        if (stepX > 64 * Q || stepZ > 64 * Q)
            return (-(long)Math.Max(recipe.MainValleyAmplitude, recipe.TributaryAmplitude) - recipe.CutAmplitude,
                recipe.RidgeAmplitude);

        long dx = (long)stepX, dz = (long)stepZ;
        var lines = LinesAt(centre.Z);
        var x = ProfileCoordinate(centre.X, _phase & 255);
        // The centre lines move by at most 1/2 (ridge), 3/8 (main valley) and 17/24 (tributary) per unit
        // of z. Three units cover the rounding of their terms.
        var ridgeStep = dx + dz / 2 + 3;
        var mainStep = dx + dz * 3 / 8 + 3;
        var tributaryStep = dx + dz * 3 / 4 + 3;
        var (ridgeLow, ridgeHigh) = Range(WrappedDistance(x, lines.Ridge), ridgeStep, RidgeWidth, recipe.RidgeAmplitude);
        var (mainLow, mainHigh) = Range(WrappedDistance(x, lines.Main), mainStep, MainWidth, recipe.MainValleyAmplitude);
        var (cutLow, cutHigh) = Range(WrappedDistance(x, lines.Ridge - CutOffset) + lines.CutAlongZ,
            ridgeStep + dz, CutWidth, recipe.CutAmplitude);
        // The tributary's centre line jumps at the end of the z period, where its weight is zero.
        var (tributaryLow, tributaryHigh) = lines.Z < dz || lines.Z >= Period - dz
            ? (0, recipe.TributaryAmplitude)
            : Range(WrappedDistance(x, lines.Tributary), tributaryStep, TributaryWidth, recipe.TributaryAmplitude);
        tributaryLow = tributaryLow * Math.Max(0, lines.Weight - dz) / FullWeight;
        tributaryHigh = tributaryHigh * Math.Min(FullWeight, lines.Weight + dz) / FullWeight;
        return (ridgeLow - Math.Max(mainHigh, tributaryHigh) - cutHigh,
            ridgeHigh - Math.Max(mainLow, tributaryLow) - cutLow);

        static (long Low, long High) Range(long distance, long step, int width, int amplitude) =>
            (Band(distance + step, width, amplitude), Band(Math.Max(0, distance - step), width, amplitude));
    }

    private Lines LinesAt(long latticeZ)
    {
        var z = ProfileCoordinate(latticeZ, (_phase >> 8) & 255);
        var main = Wave(z, 128 * Q, 12 * Q);
        var ridge = main - 58 * Q + Wave(z, 256 * Q, 8 * Q);
        var tributaryOffset = Math.Max(0, 128 * Q - z);
        return new(ridge, main, main + tributaryOffset / 3, Math.Abs(z - 168 * Q),
            Math.Clamp(Math.Min(z, tributaryOffset), 0, FullWeight), z);
    }

    // Periodic bands use world-space X/Z, without face selection or a patch-edge jump.
    // The bounded remainders are quantized to 1/256 profile units before band evaluation.
    private long ProfileCoordinate(long lattice, ulong phase) =>
        Wrap(lattice + (long)phase * recipe.ScaleCells, 256L * recipe.ScaleCells) * Q / recipe.ScaleCells;

    private static long Band(long distance, int width, int amplitude) =>
        distance >= width ? 0 : PlanetDensityField.RoundDivide((width - distance) * amplitude, width);

    private static long Wave(long value, int wavelength, int amplitude)
    {
        var part = value % wavelength;
        return (wavelength / 2 - Math.Abs(part - wavelength / 2)) * (4L * amplitude) / wavelength - amplitude;
    }

    private static long WrappedDistance(long value, long centre)
    {
        const int width = Period;
        var distance = Math.Abs(value - Wrap(centre, width));
        return Math.Min(distance, width - distance);
    }

    private static long Wrap(long value, long width)
    {
        var part = value % width;
        return part < 0 ? part + width : part;
    }
}

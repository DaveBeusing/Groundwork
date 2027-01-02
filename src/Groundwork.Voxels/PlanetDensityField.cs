using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;

namespace Groundwork.Voxels;

/// <summary>
/// Seeded elevation components in 1/256 lattice-cell units, with a continent mask in [0, 65535].
/// </summary>
public readonly record struct PlanetLandform(int ContinentMask, long BaseElevation, long Mountain,
    long Valley, long Detail)
{
    public long Elevation => checked(BaseElevation + Mountain + Valley + Detail);
}

/// <summary>
/// Planet terrain of version 1, and of versions 5 to 8 with continents, sea basins and mountain ranges. Density is sampled at
/// 3D lattice vertices. Materials are sampled independently at owned cell keys and never determine solidity.
/// </summary>
public sealed class PlanetDensityField : IPlanetBrickSource, IPlanetDepositSource
{
    public const uint GeneratorVersion = 1;
    /// <summary>Version of fields with a <see cref="PlanetLandscapeRecipe"/>.</summary>
    public const uint LandscapeGeneratorVersion = 5;
    /// <summary>Version of fields with a <see cref="PlanetDepositRecipe"/>. Their density is identical to version 5.</summary>
    public const uint DepositGeneratorVersion = 6;
    /// <summary>Version of fields with a <see cref="PlanetShapeRecipe"/> and no deposits.</summary>
    public const uint ShapeGeneratorVersion = 7;
    /// <summary>Version of fields with a <see cref="PlanetShapeRecipe"/> whose landscape has deposits.</summary>
    public const uint ShapeDepositGeneratorVersion = 8;
    public const uint TerrainSchemaVersion = 1;
    public const int UnitsPerCell = 256;

    // Guarantees x² + y² + z², scaled by UnitsPerCell², fits in UInt128.
    public const long MaximumCoordinate = 1L << 54;

    private const int NoiseFractionBits = 15;
    private const int NoiseHalfRange = 1 << NoiseFractionBits;
    private const ulong ContinentStream = 0x434F4E54494E454EUL;
    private const ulong MountainStream = 0x4D4F554E5441494EUL;
    private const ulong ValleyStream = 0x56414C4C45590000UL;
    private const ulong DetailStream = 0x44455441494C0000UL;
    private const ulong MaterialStream = 0x4D4154455249414CUL;
    private readonly PlanetLandformRecipe _recipe;
    private readonly long _radius;
    private readonly PlanetLandscape? _landscape;
    private readonly PlanetDeposits? _deposits;
    private readonly PlanetSolidShapes? _solids;
    // Extremes of the elevation in density units, with everything that the host placed.
    private readonly long _lowest, _highest;

    public PlanetDensityField(PlanetDescriptor descriptor, PlanetLandformRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(recipe);
        Validate(descriptor, GeneratorVersion, recipe.ParameterSha256);
        Descriptor = descriptor;
        _recipe = recipe;
        _radius = QuantizeRadius(descriptor);
        // Each rounded noise interpolation remains in its corner range. Base
        // elevation stays between recipe endpoints, ridges in [0, amplitude],
        // and signed detail in [-amplitude, amplitude], including quantization.
        _lowest = (long)recipe.LowElevation - recipe.Valleys.Amplitude - recipe.Detail.Amplitude;
        _highest = (long)recipe.HighElevation + recipe.Mountains.Amplitude + recipe.Detail.Amplitude;
    }

    public PlanetDensityField(PlanetDescriptor descriptor, PlanetLandscapeRecipe recipe)
        : this(descriptor, recipe, null, null) { }

    public PlanetDensityField(PlanetDescriptor descriptor, PlanetDepositRecipe recipe)
        : this(descriptor, recipe?.Landscape!, recipe, null) { }

    public PlanetDensityField(PlanetDescriptor descriptor, PlanetShapeRecipe recipe)
        : this(descriptor, recipe?.Landscape!, recipe?.Deposits, recipe) { }

    private PlanetDensityField(PlanetDescriptor descriptor, PlanetLandscapeRecipe recipe, PlanetDepositRecipe? deposits, PlanetShapeRecipe? shapes)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(recipe);
        Validate(descriptor, shapes?.GeneratorVersion ?? (deposits is null ? LandscapeGeneratorVersion : DepositGeneratorVersion),
            shapes?.ParameterSha256 ?? deposits?.ParameterSha256 ?? recipe.ParameterSha256);
        Descriptor = descriptor;
        Landscape = recipe;
        _recipe = recipe.Envelope;
        _radius = QuantizeRadius(descriptor);
        var radius = descriptor.RadiusMeters / descriptor.CellSizeMeters;
        Shapes = shapes;
        double lowest = _recipe.LowElevation, highest = _recipe.HighElevation;
        var ground = shapes is null ? null : PlanetGroundShapes.Create(shapes.Shapes, radius);
        if (ground is not null)
        {
            // Two units cover the rounding of a changed control point.
            lowest = Math.Min(lowest, ground.Lowest * UnitsPerCell) - ground.Depth * UnitsPerCell - 2;
            highest = Math.Max(highest, ground.Highest * UnitsPerCell) + ground.Rise * UnitsPerCell + 2;
        }
        _landscape = new(descriptor.Seed, radius, recipe.Shape, ground);
        Deposits = deposits;
        _deposits = deposits is null ? null : new(descriptor.Seed, radius, _landscape, deposits, highest / UnitsPerCell);
        _solids = shapes is null ? null : PlanetSolidShapes.Create(shapes.Shapes, radius);
        if (_solids is not null)
        {
            lowest = Math.Min(lowest, _solids.Lowest * UnitsPerCell) - _solids.RemovedJoin * UnitsPerCell;
            highest = Math.Max(highest, _solids.Highest * UnitsPerCell) + _solids.AddedJoin * UnitsPerCell;
        }
        (_lowest, _highest) = ((long)Math.Floor(lowest), (long)Math.Ceiling(highest));
    }

    private static void Validate(PlanetDescriptor descriptor, uint version, string parameterSha256)
    {
        if (descriptor.GeneratorVersion != version || descriptor.TerrainSchemaVersion != TerrainSchemaVersion)
            throw new ArgumentException("Unsupported generator or density schema version.", nameof(descriptor));
        if (descriptor.ParameterSha256 != parameterSha256)
            throw new ArgumentException("Descriptor parameter digest does not match the recipe.", nameof(parameterSha256));
    }

    // Convert the radius once using binary64 division, exact power-of-two scaling and ties to even.
    // Sample rounding is integer-exact, including correction of the small square-root estimate.
    private static long QuantizeRadius(PlanetDescriptor descriptor) =>
        checked((long)Math.Round(descriptor.RadiusMeters / descriptor.CellSizeMeters * UnitsPerCell, MidpointRounding.ToEven));

    public PlanetDescriptor Descriptor { get; }

    /// <summary>The landscape of a version 5 to 8 field, otherwise null.</summary>
    public PlanetLandscapeRecipe? Landscape { get; }

    /// <summary>The deposits of a version 6 or 8 field, otherwise null.</summary>
    public PlanetDepositRecipe? Deposits { get; }

    /// <summary>The recipe of a version 7 or 8 field, otherwise null.</summary>
    public PlanetShapeRecipe? Shapes { get; }

    ushort IPlanetDepositSource.OreMaterial => Deposits?.Ore.Material ?? 0;
    ushort IPlanetDepositSource.SeamMaterial => Deposits?.Seam.Material ?? 0;
    ushort IPlanetDepositSource.OreHostMaterial => _recipe.BaseMaterial;
    bool IPlanetDepositSource.IsDeposit(ushort material) =>
        Deposits is not null && (material == Deposits.Ore.Material || material == Deposits.Seam.Material);

    /// <summary>
    /// Signed density in 1/256 lattice-cell units. Negative is solid, positive is empty,
    /// and zero is the surface. For sign classification, zero is on the non-solid side.
    /// </summary>
    public long SampleDensity(PlanetLatticeSample sample)
    {
        if (sample.WorldId != Descriptor.WorldId || sample.PlanetId != Descriptor.PlanetId)
            throw new ArgumentException("Sample belongs to a different world or planet.", nameof(sample));

        return SampleDensity(sample.Vertex);
    }

    /// <summary>Samples a vertex in this field's planet lattice.</summary>
    public long SampleDensity(LatticeCoordinate vertex) => SampleDensity(vertex, 0);

    /// <summary>
    /// Conservatively bounds every canonical density sample in an inclusive lattice box.
    /// This proof does not replace requested density values or account for external edits.
    /// </summary>
    public PlanetDensityInterval GetDensityInterval(LatticeCoordinate minimum, LatticeCoordinate maximum)
    {
        ValidateCoordinate(minimum);
        ValidateCoordinate(maximum);
        if (minimum.X > maximum.X || minimum.Y > maximum.Y || minimum.Z > maximum.Z)
            throw new ArgumentException("The inclusive sampling box must be ordered.", nameof(maximum));

        var nearX = Near(minimum.X, maximum.X);
        var nearY = Near(minimum.Y, maximum.Y);
        var nearZ = Near(minimum.Z, maximum.Z);
        var farX = Far(minimum.X, maximum.X);
        var farY = Far(minimum.Y, maximum.Y);
        var farZ = Far(minimum.Z, maximum.Z);
        // The scalar sampler rounds this same integer norm. Nearest rounding is
        // monotone, so exact radial extrema need no floating-point error margin.
        var nearest = NearestSquareRoot((Square(nearX) + Square(nearY) + Square(nearZ)) << 16);
        var farthest = NearestSquareRoot((Square(farX) + Square(farY) + Square(farZ)) << 16);

        return new(checked(nearest - _radius - _highest), checked(farthest - _radius - _lowest));

        static long Near(long low, long high) => low <= 0 && high >= 0 ? 0 :
            Math.Min(Math.Abs(low), Math.Abs(high));
        static long Far(long low, long high) => Math.Max(Math.Abs(low), Math.Abs(high));
    }

    /// <summary>
    /// Conservatively bounds every canonical density sample in an inclusive lattice box from the
    /// value-noise lattice corners that can influence it. Version 1 value noise interpolates and
    /// rounds X, then Y, then Z; each rounded convex combination of integer corners stays inside
    /// their range, in the scalar, row and SIMD brick paths alike. Each elevation component is
    /// monotone in its noise value (ridges in its magnitude), so mapping the corner range through
    /// the same rounding yields exact component extrema for that range. Boxes that touch more than
    /// <see cref="MaximumLocalCornersPerLayer"/> corners in a layer use the full noise range, which
    /// equals the recipe envelope of <see cref="GetDensityInterval"/>.
    /// </summary>
    internal PlanetDensityInterval GetLocalDensityInterval(LatticeCoordinate minimum, LatticeCoordinate maximum)
    {
        var global = GetDensityInterval(minimum, maximum);
        var nearX = Near(minimum.X, maximum.X);
        var nearY = Near(minimum.Y, maximum.Y);
        var nearZ = Near(minimum.Z, maximum.Z);
        var farX = Far(minimum.X, maximum.X);
        var farY = Far(minimum.Y, maximum.Y);
        var farZ = Far(minimum.Z, maximum.Z);
        var nearest = NearestSquareRoot((Square(nearX) + Square(nearY) + Square(nearZ)) << 16);
        var farthest = NearestSquareRoot((Square(farX) + Square(farY) + Square(farZ)) << 16);

        if (_landscape is not null)
        {
            if (!_landscape.TryBound(minimum, maximum, out var lowest, out var highest))
                return global;
            var (low, high) = (checked(nearest - _radius - highest), checked(farthest - _radius - lowest));
            _solids?.Bound(minimum, maximum, ref low, ref high);
            return new(Math.Max(low, global.Minimum), Math.Min(high, global.Maximum));
        }

        const int continentDenominator = 2 * NoiseHalfRange - 1;
        var (continentLow, continentHigh) = NoiseRange(minimum, maximum, _recipe.ContinentScaleCells, ContinentStream);
        var lowElevation = Interpolate(_recipe.LowElevation, _recipe.HighElevation, continentLow + NoiseHalfRange,
            continentDenominator);
        var highElevation = Interpolate(_recipe.LowElevation, _recipe.HighElevation, continentHigh + NoiseHalfRange,
            continentDenominator);

        var (mountainLow, mountainHigh) = RidgeRange(minimum, maximum, _recipe.Mountains, MountainStream);
        var (valleyLow, valleyHigh) = RidgeRange(minimum, maximum, _recipe.Valleys, ValleyStream);
        lowElevation = checked(lowElevation + mountainLow - valleyHigh);
        highElevation = checked(highElevation + mountainHigh - valleyLow);
        if (_recipe.Detail.Amplitude != 0)
        {
            var (detailLow, detailHigh) = NoiseRange(minimum, maximum, _recipe.Detail.ScaleCells, DetailStream);
            lowElevation = checked(lowElevation + RoundDivide((long)_recipe.Detail.Amplitude * detailLow, NoiseHalfRange));
            highElevation = checked(highElevation + RoundDivide((long)_recipe.Detail.Amplitude * detailHigh, NoiseHalfRange));
        }

        var local = new PlanetDensityInterval(checked(nearest - _radius - highElevation),
            checked(farthest - _radius - lowElevation));
        // Defensive: never report a wider interval than the recipe envelope.
        return new(Math.Max(local.Minimum, global.Minimum), Math.Min(local.Maximum, global.Maximum));

        static long Near(long low, long high) => low <= 0 && high >= 0 ? 0 :
            Math.Min(Math.Abs(low), Math.Abs(high));
        static long Far(long low, long high) => Math.Max(Math.Abs(low), Math.Abs(high));
    }

    /// <summary>Corner budget per noise layer for <see cref="GetLocalDensityInterval"/>.</summary>
    internal const int MaximumLocalCornersPerLayer = 512;

    private (long Low, long High) RidgeRange(LatticeCoordinate minimum, LatticeCoordinate maximum,
        TerrainReliefLayer layer, ulong stream)
    {
        if (layer.Amplitude == 0)
            return (0, 0);
        var (low, high) = NoiseRange(minimum, maximum, layer.ScaleCells, stream);
        // The ridge decreases with |noise|. Its smallest magnitude is zero when the range straddles it.
        long smallest = low <= 0 && high >= 0 ? 0 : Math.Min(Math.Abs(low), Math.Abs(high));
        long largest = Math.Max(Math.Abs(low), Math.Abs(high));
        return (RoundDivide((long)layer.Amplitude * (NoiseHalfRange - largest), NoiseHalfRange),
            RoundDivide((long)layer.Amplitude * (NoiseHalfRange - smallest), NoiseHalfRange));
    }

    // The inclusive range of every version 1 corner whose interpolation cell meets the box.
    // A sample on a grid plane (zero weight) also reads the next corner; including it is conservative.
    private (int Low, int High) NoiseRange(LatticeCoordinate minimum, LatticeCoordinate maximum, int scale, ulong stream)
    {
        var (x0, _) = Grid(minimum.X, scale);
        var (y0, _) = Grid(minimum.Y, scale);
        var (z0, _) = Grid(minimum.Z, scale);
        var x1 = Grid(maximum.X, scale).Index + 1;
        var y1 = Grid(maximum.Y, scale).Index + 1;
        var z1 = Grid(maximum.Z, scale).Index + 1;
        var corners = (Int128)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
        if (corners > MaximumLocalCornersPerLayer)
            return (-NoiseHalfRange, NoiseHalfRange - 1);

        var seed = Mix(Descriptor.Seed ^ stream);
        int low = int.MaxValue, high = int.MinValue;
        for (var x = x0; x <= x1; x++)
        {
            var prefixX = Mix(seed ^ unchecked((ulong)x));
            for (var y = y0; y <= y1; y++)
            {
                var prefixY = Mix(prefixX ^ unchecked((ulong)y));
                for (var z = z0; z <= z1; z++)
                {
                    var corner = (int)(Mix(prefixY ^ unchecked((ulong)z)) >> 48) - NoiseHalfRange;
                    low = Math.Min(low, corner);
                    high = Math.Max(high, corner);
                }
            }
        }
        return (low, high);
    }

    // Every vertex of an interpolation cell touching the certified ball must be solid.
    // One density unit covers radial rounding and strict negative sign; a full cell
    // diagonal covers all incident lattice vertices (including quantized queries).
    internal double SolidCoreRadiusCells =>
        checked(_radius + _lowest - 1) / (double)UnitsPerCell - Math.Sqrt(3);

    internal long SampleDensity(LatticeCoordinate vertex, long relief)
    {
        ValidateCoordinate(vertex);
        var density = SampleGround(vertex, relief);
        return _solids?.Apply(vertex, density) ?? density;
    }

    // The density without the solids of the host.
    private long SampleGround(LatticeCoordinate vertex, long relief)
    {
        var squared = Square(vertex.X) + Square(vertex.Y) + Square(vertex.Z);
        var distance = NearestSquareRoot(squared << 16);
        return checked(distance - _radius - (_landscape?.Elevation(vertex) ?? Landform(vertex).Elevation) - relief);
    }

    /// <summary>The ground above or below a vertex. Solids count with the outermost surface, so a tunnel does not show and an arch
    /// has no opening.</summary>
    public PlanetLandform SampleLandform(LatticeCoordinate vertex)
    {
        ValidateCoordinate(vertex);
        if (_landscape is null)
            return Landform(vertex);
        var elevation = _landscape.Elevation(vertex);
        if (_solids is not null)
            elevation = (long)Math.Round(_solids.Top(vertex, elevation / (double)UnitsPerCell) * UnitsPerCell, MidpointRounding.ToEven);
        var sample = _landscape.Sample(vertex);
        var mountain = (long)MathF.Round(sample.Mountain * UnitsPerCell, MidpointRounding.ToEven);
        return new((int)(sample.Inland * ushort.MaxValue), elevation - mountain, mountain, 0, 0);
    }

    /// <summary>Continental and mountain forms of a landscape in the direction of a vertex, with craters and level ground but
    /// without solids. For climate, plants and maps.</summary>
    public PlanetLandscapeSample SampleLandscape(LatticeCoordinate vertex)
    {
        ValidateCoordinate(vertex);
        return (_landscape ?? throw new InvalidOperationException("Only fields with a landscape recipe have these forms.")).Sample(vertex);
    }

    /// <summary>Finds the lakes above the sea level near the direction of a vertex, the nearest first. If there are more than fit,
    /// or more than 64, the farthest are left out. Fields without lakes have none.</summary>
    /// <param name="reachCells">Distance at the sea level from the vertex to the water, up to 65,536 cells.</param>
    public int FindLakes(LatticeCoordinate vertex, double reachCells, Span<PlanetLake> lakes)
    {
        ValidateCoordinate(vertex);
        if (reachCells is not (>= 0 and <= 65_536))
            throw new ArgumentOutOfRangeException(nameof(reachCells));
        return _landscape?.FindLakes(vertex, reachCells, lakes) ?? 0;
    }

    /// <summary>Elevation in cells for drawing from a distance. Equal to <see cref="SampleLandform"/> for version 1. For
    /// version 5 it skips the smoothing of the ground, which costs a fraction and differs by less than a few cells.</summary>
    public double SampleDistantElevation(LatticeCoordinate vertex)
    {
        ValidateCoordinate(vertex);
        if (_landscape is null)
            return Landform(vertex).Elevation / (double)UnitsPerCell;
        var elevation = _landscape.DistantElevation(vertex);
        return _solids?.Top(vertex, elevation) ?? elevation;
    }

    /// <summary>Samples the base material at the canonical lower corner of an owned cell.</summary>
    public ushort SampleMaterial(LatticeCoordinate cell)
    {
        ValidateCoordinate(cell);
        if (_deposits is not null)
        {
            PlanetDeposits.Nearby nearby = default;
            var count = _deposits.Find(cell, 0, nearby);
            if (count != 0)
            {
                // The depth follows the ground without solids. Where one removed the rock there is nothing to mine.
                var ground = SampleGround(cell, 0);
                if (_deposits.Material(nearby[..count], cell, ground) is var deposit and not 0 && (_solids is null || _solids.Apply(cell, ground) < 0))
                    return deposit;
            }
        }
        return SampleRock(cell);
    }

    /// <summary>The material of a cell without deposits.</summary>
    internal ushort SampleRock(LatticeCoordinate cell)
    {
        ValidateCoordinate(cell);
        return Noise(cell, _recipe.MaterialScaleCells, MaterialStream) < 0
            ? _recipe.BaseMaterial : _recipe.AlternateMaterial;
    }

    /// <summary>Finds the deposits whose middle is near the place on the ground at a vertex, the nearest first. If there are more
    /// than fit, or more than 64, the farthest are left out. Fields without deposits have none.</summary>
    /// <returns>How many deposits were written.</returns>
    public int FindDeposits(LatticeCoordinate vertex, double reachCells, Span<PlanetDeposit> deposits)
    {
        ValidateCoordinate(vertex);
        if (!(reachCells >= 0) || reachCells > 4096)
            throw new ArgumentOutOfRangeException(nameof(reachCells), reachCells, "Expected 0 to 4096 cells.");
        return _deposits?.FindNear(vertex, reachCells, deposits) ?? 0;
    }

    // Every row starts from the immutable recipe, without a previous brick or persistent cache.
    internal void SampleDensityRow(LatticeCoordinate origin, Span<long> values)
    {
        if (values.IsEmpty)
            return;
        ValidateRow(origin, values.Length);
        if (_landscape is not null)
        {
            for (var index = 0; index < values.Length; index++)
                values[index] = SampleDensity(origin with { X = origin.X + index }, 0);
            return;
        }
        var continent = new NoiseRow(Descriptor.Seed, origin, _recipe.ContinentScaleCells, ContinentStream);
        var mountains = _recipe.Mountains.Amplitude == 0 ? default :
            new NoiseRow(Descriptor.Seed, origin, _recipe.Mountains.ScaleCells, MountainStream);
        var valleys = _recipe.Valleys.Amplitude == 0 ? default :
            new NoiseRow(Descriptor.Seed, origin, _recipe.Valleys.ScaleCells, ValleyStream);
        var detail = _recipe.Detail.Amplitude == 0 ? default :
            new NoiseRow(Descriptor.Seed, origin, _recipe.Detail.ScaleCells, DetailStream);
        const int blockSize = 32;
        Span<int> continental = stackalloc int[blockSize];
        Span<int> ridges = stackalloc int[blockSize];
        Span<int> cuts = stackalloc int[blockSize];
        Span<int> details = stackalloc int[blockSize];
        var mountainAmplitude = _recipe.Mountains.Amplitude;
        var valleyAmplitude = _recipe.Valleys.Amplitude;
        var detailAmplitude = _recipe.Detail.Amplitude;
        var squaredYZ = Square(origin.Y) + Square(origin.Z);
        for (var offset = 0; offset < values.Length;)
        {
            var count = Math.Min(blockSize, values.Length - offset);
            continent.Fill(continental[..count]);
            if (mountainAmplitude != 0)
                mountains.Fill(ridges[..count]);
            if (valleyAmplitude != 0)
                valleys.Fill(cuts[..count]);
            if (detailAmplitude != 0)
                detail.Fill(details[..count]);
            WriteDensityRow(origin.X + offset, squaredYZ, values.Slice(offset, count),
                continental, ridges, cuts, details);
            offset += count;
        }
    }

    internal void SampleMaterialRow(LatticeCoordinate origin, Span<ushort> values)
    {
        if (values.IsEmpty)
            return;
        ValidateRow(origin, values.Length);
        var material = new NoiseRow(Descriptor.Seed, origin, _recipe.MaterialScaleCells, MaterialStream);
        Span<int> samples = stackalloc int[32];
        for (var offset = 0; offset < values.Length;)
        {
            var count = Math.Min(samples.Length, values.Length - offset);
            material.Fill(samples[..count]);
            for (var index = 0; index < count; index++)
                values[offset + index] = samples[index] < 0 ? _recipe.BaseMaterial : _recipe.AlternateMaterial;
            offset += count;
        }
        for (var index = 0; _deposits is not null && index < values.Length; index++)
            values[index] = SampleMaterial(origin with { X = origin.X + index });
    }

    private void WriteDensityRow(long x, UInt128 squaredYZ, Span<long> values,
        ReadOnlySpan<int> continental, ReadOnlySpan<int> ridges, ReadOnlySpan<int> cuts, ReadOnlySpan<int> details)
    {
        var mountainAmplitude = _recipe.Mountains.Amplitude;
        var valleyAmplitude = _recipe.Valleys.Amplitude;
        var detailAmplitude = _recipe.Detail.Amplitude;
        // The maximum squared X is at an endpoint, including rows that cross zero.
        // Check the full row before scaling so the common path can square in Int64.
        var outerX = Math.Max(Math.Abs(x), Math.Abs(x + values.Length - 1));
        var fits64 = Square(outerX) + squaredYZ <= (ulong.MaxValue >> 16);
        var squaredYZ64 = unchecked((ulong)squaredYZ);
        const int continentDenominator = 2 * NoiseHalfRange - 1;
        var scaledLowElevation = (long)_recipe.LowElevation * continentDenominator;
        var elevationSpan = (long)_recipe.HighElevation - _recipe.LowElevation;
        for (var index = 0; index < values.Length; index++)
        {
            var elevation = RoundDivide(scaledLowElevation + elevationSpan * (continental[index] + NoiseHalfRange),
                continentDenominator);
            var mountain = mountainAmplitude == 0 ? 0 :
                RoundNoiseAmplitude((long)mountainAmplitude * (NoiseHalfRange - Math.Abs(ridges[index])));
            var valley = valleyAmplitude == 0 ? 0 :
                -RoundNoiseAmplitude((long)valleyAmplitude * (NoiseHalfRange - Math.Abs(cuts[index])));
            var fine = detailAmplitude == 0 ? 0 :
                RoundNoiseAmplitude((long)detailAmplitude * details[index]);
            var axis = x + index;
            var distance = fits64
                ? NearestSquareRoot64(((ulong)(axis * axis) + squaredYZ64) << 16)
                : NearestSquareRoot((Square(axis) + squaredYZ) << 16);
            values[index] = checked(distance - _radius - checked(elevation + mountain + valley + fine));
        }
    }

    private void WriteDensityRow(long x, UInt128 squaredYZ, Span<long> values, ReadOnlySpan<int> elevations)
    {
        var outerX = Math.Max(Math.Abs(x), Math.Abs(x + values.Length - 1));
        var fits64 = Square(outerX) + squaredYZ <= (ulong.MaxValue >> 16);
        var squaredYZ64 = unchecked((ulong)squaredYZ);
        var index = 0;
        if (Avx2.IsSupported && Square(outerX) + squaredYZ < (1UL << 47))
        {
            var radius = Vector256.Create(_radius);
            var yz = Vector256.Create((long)squaredYZ64);
            for (; index <= values.Length - 4; index += 4)
            {
                var axis = (Vector256.Create(x + index) + Vector256.Create(0L, 1, 2, 3)).AsInt32();
                var distance = NearestRoot16(Avx2.Multiply(axis, axis) + yz);
                var elevation = Avx2.ConvertToVector256Int64(Vector128.Create<int>(elevations.Slice(index, 4)));
                (distance - radius - elevation).CopyTo(values[index..]);
            }
        }
        for (; index < values.Length; index++)
        {
            var axis = x + index;
            var distance = fits64
                ? NearestSquareRoot64(((ulong)(axis * axis) + squaredYZ64) << 16)
                : NearestSquareRoot((Square(axis) + squaredYZ) << 16);
            values[index] = distance - _radius - elevations[index];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long RoundNoiseAmplitude(long numerator)
    {
        // Arithmetic shift and mask give a floor quotient and positive remainder
        // for either sign. The low quotient bit makes midpoint rounding ties-to-even.
        var quotient = numerator >> NoiseFractionBits;
        var remainder = numerator & (NoiseHalfRange - 1);
        return quotient + ((remainder + (NoiseHalfRange / 2 - 1) + (quotient & 1)) >> NoiseFractionBits);
    }

    internal bool SupportsBrickRowReuse => _landscape is not null || Vector128.IsHardwareAccelerated &&
        CanReuse(_recipe.ContinentScaleCells) && CanReuse(_recipe.MaterialScaleCells) &&
        (_recipe.Mountains.Amplitude == 0 || CanReuse(_recipe.Mountains.ScaleCells)) &&
        (_recipe.Valleys.Amplitude == 0 || CanReuse(_recipe.Valleys.ScaleCells)) &&
        (_recipe.Detail.Amplitude == 0 || CanReuse(_recipe.Detail.ScaleCells));

    internal static bool CanReuse(int scale) => scale is >= 24 and <= 32768 &&
        (scale >> (int)uint.TrailingZeroCount((uint)scale)) is 1 or 3;

    // The caller supplies scratch scoped to one validated, canonical brick. None of the
    // interpolated lines survive this generation request or contain edit-overlay data.
    internal ref struct BrickRows
    {
        internal const int ScratchLength = 5 * NoiseBrick.ScratchLength;
        private readonly PlanetDensityField _field;
        private readonly LatticeCoordinate _origin;
        private NoiseBrick _continent, _mountains, _valleys, _detail, _material;
        private PlanetLandscape.Brick _landscape;
        // The deposits that can reach into this brick. Most bricks have none.
        private PlanetDeposits.Nearby _nearby;
        private readonly int _nearbyCount;
        private SolidsNearby _solidsNearby;
        private readonly int _solidCount;

        internal BrickRows(PlanetDensityField field, LatticeCoordinate origin, Span<int> scratch)
        {
            _field = field;
            _origin = origin;
            var seed = field.Descriptor.Seed;
            var recipe = field._recipe;
            const int length = NoiseBrick.ScratchLength;
            if (field._landscape is { } landscape)
            {
                _landscape = new(landscape, origin, scratch[..PlanetLandscape.Brick.ScratchLength]);
                _material = new(seed, origin, recipe.MaterialScaleCells, MaterialStream, scratch.Slice(4 * length, length));
                _nearbyCount = field._deposits?.Find(origin, PlanetBrickStore.CellEdge, _nearby) ?? 0;
                _solidCount = field._solids?.Find(origin, _solidsNearby) ?? 0;
                return;
            }
            _continent = new(seed, origin, recipe.ContinentScaleCells, ContinentStream, scratch[..length]);
            _mountains = recipe.Mountains.Amplitude == 0 ? default :
                new(seed, origin, recipe.Mountains.ScaleCells, MountainStream, scratch.Slice(length, length));
            _valleys = recipe.Valleys.Amplitude == 0 ? default :
                new(seed, origin, recipe.Valleys.ScaleCells, ValleyStream, scratch.Slice(2 * length, length));
            _detail = recipe.Detail.Amplitude == 0 ? default :
                new(seed, origin, recipe.Detail.ScaleCells, DetailStream, scratch.Slice(3 * length, length));
            _material = new(seed, origin, recipe.MaterialScaleCells, MaterialStream, scratch.Slice(4 * length, length));
        }

        internal void SampleDensity(LatticeCoordinate row, scoped Span<long> values)
        {
            if (_field._landscape is not null)
            {
                SampleLandscape(row, values, 0);
                AddSolids(row, 0, values);
                return;
            }
            Span<int> continental = stackalloc int[NoiseBrick.LineStride];
            Span<int> ridges = stackalloc int[NoiseBrick.LineStride];
            Span<int> cuts = stackalloc int[NoiseBrick.LineStride];
            Span<int> details = stackalloc int[NoiseBrick.LineStride];
            _continent.Fill(row, continental);
            if (_field._recipe.Mountains.Amplitude != 0)
                _mountains.Fill(row, ridges);
            if (_field._recipe.Valleys.Amplitude != 0)
                _valleys.Fill(row, cuts);
            if (_field._recipe.Detail.Amplitude != 0)
                _detail.Fill(row, details);
            _field.WriteDensityRow(row.X, Square(row.Y) + Square(row.Z), values, continental, ridges, cuts, details);
        }

        // Writes only values[start..start + length) of a brick row, from the same full noise lines.
        internal void SampleDensity(LatticeCoordinate row, scoped Span<long> values, int start, int length)
        {
            if (start == 0 && length == values.Length)
            {
                SampleDensity(row, values);
                return;
            }
            if (_field._landscape is not null)
            {
                SampleLandscape(row, values.Slice(start, length), start);
                AddSolids(row, start, values.Slice(start, length));
                return;
            }
            Span<int> continental = stackalloc int[NoiseBrick.LineStride];
            Span<int> ridges = stackalloc int[NoiseBrick.LineStride];
            Span<int> cuts = stackalloc int[NoiseBrick.LineStride];
            Span<int> details = stackalloc int[NoiseBrick.LineStride];
            _continent.Fill(row, continental);
            if (_field._recipe.Mountains.Amplitude != 0)
                _mountains.Fill(row, ridges);
            if (_field._recipe.Valleys.Amplitude != 0)
                _valleys.Fill(row, cuts);
            if (_field._recipe.Detail.Amplitude != 0)
                _detail.Fill(row, details);
            _field.WriteDensityRow(row.X + start, Square(row.Y) + Square(row.Z), values.Slice(start, length),
                continental[start..], ridges[start..], cuts[start..], details[start..]);
        }

        private void AddSolids(LatticeCoordinate row, int start, scoped Span<long> values)
        {
            if (_solidCount != 0)
                _field._solids!.Apply(_solidsNearby[.._solidCount], _origin, row, start, values);
        }

        private void SampleLandscape(LatticeCoordinate row, scoped Span<long> values, int start)
        {
            Span<int> elevations = stackalloc int[PlanetLandscape.Brick.Stride];
            _landscape.Fill((int)(row.Y - _origin.Y), (int)(row.Z - _origin.Z), elevations);
            _field.WriteDensityRow(row.X + start, Square(row.Y) + Square(row.Z), values, elevations[start..]);
        }

        internal void SampleMaterial(LatticeCoordinate row, scoped Span<ushort> values, int start, int length)
        {
            Span<int> samples = stackalloc int[NoiseBrick.LineStride];
            _material.Fill(row, samples);
            var recipe = _field._recipe;
            for (var index = start; index < start + length; index++)
                values[index] = samples[index] < 0 ? recipe.BaseMaterial : recipe.AlternateMaterial;
            if (_nearbyCount != 0)
                AddDeposits(row, values, start, start + length);
        }

        internal void SampleMaterial(LatticeCoordinate row, scoped Span<ushort> values) => SampleMaterial(row, values, 0, values.Length);

        // The caller's row may hold edits. Deposits follow the natural ground, so the few rows with one sample it again.
        private void AddDeposits(LatticeCoordinate row, scoped Span<ushort> values, int start, int end)
        {
            var (first, last) = (end, start);
            foreach (var site in _nearby[.._nearbyCount])
            {
                var (from, to) = (start, end);
                if (site!.TryClip(row.X, row.Y, row.Z, ref from, ref to))
                    (first, last) = (Math.Min(first, from), Math.Max(last, to));
            }
            if (first >= last)
                return;
            Span<long> density = stackalloc long[PlanetBrickStore.VertexEdge];
            SampleLandscape(row, density, 0);
            // Depth counts from the ground without solids, and a cell that one of them removed has no deposit.
            scoped ReadOnlySpan<long> solid = density;
            if (_solidCount != 0)
            {
                Span<long> joined = stackalloc long[PlanetBrickStore.VertexEdge];
                density.CopyTo(joined);
                AddSolids(row, 0, joined);
                solid = joined;
            }
            for (var index = first; index < last; index++)
                if (solid[index] < 0 &&
                    _field._deposits!.Material(_nearby[.._nearbyCount], row with { X = row.X + index }, density[index]) is var deposit and not 0)
                    values[index] = deposit;
        }
    }

    [InlineArray(PlanetShapeRecipe.MaximumNearbyShapes)]
    private struct SolidsNearby
    {
        private PlanetSolidShapes.Nearby _first;
    }

    private ref struct NoiseBrick
    {
        // With scale >= 24, a span of 33 vertices intersects at most three cells per
        // axis, whose union has at most four corners. Pad X to complete SIMD groups.
        internal const int LineStride = (PlanetBrickStore.VertexEdge + 3) / 4 * 4;
        internal const int ScratchLength = 4 * 4 * LineStride;
        private readonly Span<int> _lines;
        private readonly NoiseRow _interpolator;
        private readonly ulong _seed;
        private readonly int _scale, _yCorners;
        private readonly long _baseY, _baseZ, _baseX, _firstXWeight;
        private uint _prepared;

        internal NoiseBrick(ulong seed, LatticeCoordinate origin, int scale, ulong stream, Span<int> lines)
        {
            _lines = lines;
            _interpolator = new(seed, origin, scale, stream);
            _seed = Mix(seed ^ stream);
            _scale = scale;
            (_baseX, _firstXWeight) = Grid(origin.X, scale);
            (_baseY, _) = Grid(origin.Y, scale);
            (_baseZ, _) = Grid(origin.Z, scale);
            _yCorners = (int)(Grid(origin.Y + PlanetDescriptor.BrickEdge, scale).Index - _baseY) + 2;
        }

        internal void Fill(LatticeCoordinate row, scoped Span<int> output)
        {
            var (y, dy) = Grid(row.Y, _scale);
            var (z, dz) = Grid(row.Z, _scale);
            var line = (int)(y - _baseY) + (int)(z - _baseZ) * _yCorners;
            ref var low0 = ref MemoryMarshal.GetReference(GetLine(line, y, z));
            ref var low1 = ref MemoryMarshal.GetReference(GetLine(line + 1, y + 1, z));
            ref var high0 = ref MemoryMarshal.GetReference(GetLine(line + _yCorners, y, z + 1));
            ref var high1 = ref MemoryMarshal.GetReference(GetLine(line + _yCorners + 1, y + 1, z + 1));
            ref var destination = ref MemoryMarshal.GetReference(output);
            nuint offset = 0;
            if (Avx2.IsSupported)
            {
                var wyWide = Vector256.Create((int)dy);
                var wzWide = Vector256.Create((int)dz);
                // The 33rd vertex and the three padded lanes stay in the 128-bit loop.
                for (; offset + (nuint)Vector256<int>.Count <= LineStride; offset += (nuint)Vector256<int>.Count)
                {
                    var low = _interpolator.InterpolateBlock(Vector256.LoadUnsafe(ref low0, offset),
                        Vector256.LoadUnsafe(ref low1, offset), wyWide);
                    var high = _interpolator.InterpolateBlock(Vector256.LoadUnsafe(ref high0, offset),
                        Vector256.LoadUnsafe(ref high1, offset), wyWide);
                    _interpolator.InterpolateBlock(low, high, wzWide).StoreUnsafe(ref destination, offset);
                }
            }

            var wy = Vector128.Create((int)dy);
            var wz = Vector128.Create((int)dz);
            for (; offset < LineStride; offset += 4)
            {
                var low = _interpolator.InterpolateBlock(Vector128.LoadUnsafe(ref low0, offset),
                    Vector128.LoadUnsafe(ref low1, offset), wy);
                var high = _interpolator.InterpolateBlock(Vector128.LoadUnsafe(ref high0, offset),
                    Vector128.LoadUnsafe(ref high1, offset), wy);
                _interpolator.InterpolateBlock(low, high, wz).StoreUnsafe(ref destination, offset);
            }
        }

        private Span<int> GetLine(int lineIndex, long y, long z)
        {
            var line = _lines.Slice(lineIndex * LineStride, LineStride);
            var flag = 1u << lineIndex;
            if ((_prepared & flag) != 0)
                return line;

            var x = _baseX;
            var dx = _firstXWeight;
            var left = Corner(x, y, z);
            for (var offset = 0; offset < PlanetBrickStore.VertexEdge; x++)
            {
                var right = Corner(x + 1, y, z);
                var stepper = new LinearRowStepper(left, right, dx, _scale);
                var end = offset + Math.Min(PlanetBrickStore.VertexEdge - offset, _scale - (int)dx);
                for (; offset < end; offset++)
                    line[offset] = (int)stepper.Next();
                left = right;
                dx = 0;
            }
            line[PlanetBrickStore.VertexEdge..].Clear();
            _prepared |= flag;
            return line;
        }

        private readonly int Corner(long x, long y, long z)
        {
            var prefix = Mix(Mix(_seed ^ unchecked((ulong)x)) ^ unchecked((ulong)y));
            return (int)(Mix(prefix ^ unchecked((ulong)z)) >> 48) - NoiseHalfRange;
        }
    }

    private static void ValidateRow(LatticeCoordinate origin, int length)
    {
        ValidateCoordinate(origin);
        ValidateCoordinate(origin with { X = checked(origin.X + length - 1L) });
    }

    // Noise corners are generated afresh for this row whenever X crosses a grid plane.
    // Interpolation and rounding retain the scalar X, then Y, then Z order exactly.
    private struct NoiseRow
    {
        private readonly int _scale;
        private readonly RoundedDivisor _divisor;
        private readonly int _shift, _odd;
        private readonly ulong _seed;
        private readonly long _y, _z, _dy, _dz;
        private long _gridX, _dx;
        private bool _refresh;
        private LinearRowStepper _low0, _low1, _high0, _high1;

        internal NoiseRow(ulong seed, LatticeCoordinate origin, int scale, ulong stream)
        {
            _scale = scale;
            _divisor = new RoundedDivisor(scale);
            _shift = (int)uint.TrailingZeroCount((uint)scale);
            _odd = scale >> _shift;
            _seed = Mix(seed ^ stream);
            (_y, _dy) = Grid(origin.Y, scale);
            (_z, _dz) = Grid(origin.Z, scale);
            (_gridX, _dx) = Grid(origin.X, scale);
            _refresh = true;
            _low0 = _low1 = _high0 = _high1 = default;
        }

        internal void Fill(Span<int> output)
        {
            if (!Vector128.IsHardwareAccelerated || _scale > 32768 || _odd is not (1 or 3))
            {
                for (var index = 0; index < output.Length; index++)
                    output[index] = Next();
                return;
            }

            // Work within one noise cell at a time. In the last group only the lanes within
            // that cell are emitted; the next group starts with the next cell's own corners.
            while (!output.IsEmpty)
            {
                var count = Math.Min(output.Length, _scale - (int)_dx);
                var (left, right) = GetCorners();
                for (var index = 0; index < count; index += Vector128<int>.Count)
                {
                    var x = Vector128.Create((int)_dx + index) + Vector128.Create(0, 1, 2, 3);
                    if (count - index < Vector128<int>.Count)
                        x = Vector128.Min(x, Vector128.Create((int)_dx + count - 1));
                    var lo0 = InterpolateBlock(left.GetElement(0), right.GetElement(0), x);
                    var lo1 = InterpolateBlock(left.GetElement(1), right.GetElement(1), x);
                    var hi0 = InterpolateBlock(left.GetElement(2), right.GetElement(2), x);
                    var hi1 = InterpolateBlock(left.GetElement(3), right.GetElement(3), x);
                    var lo = InterpolateBlock(lo0, lo1, Vector128.Create((int)_dy));
                    var hi = InterpolateBlock(hi0, hi1, Vector128.Create((int)_dy));
                    var result = InterpolateBlock(lo, hi, Vector128.Create((int)_dz));
                    if (count - index >= Vector128<int>.Count)
                        result.CopyTo(output[index..]);
                    else
                        for (var lane = 0; lane < count - index; lane++)
                            output[index + lane] = result.GetElement(lane);
                }
                output = output[count..];
                _dx += count;
                if (_dx == _scale)
                {
                    _dx = 0;
                    _gridX++;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly Vector128<int> InterpolateBlock(Vector128<int> a, Vector128<int> b, Vector128<int> weight)
        {
            // Noise corners and rounded intermediate values fit Int16. Bounded scale and
            // in-cell weights keep the weighted numerators within Int32.
            var numerator = a * _scale + (b - a) * weight;
            var sign = numerator >> 31;
            var magnitude = ((numerator ^ sign) - sign).AsUInt32();
            var quotient = magnitude >> _shift;
            if (_odd == 3)
            {
                // The shifted magnitude is below 2^17. The fixed reciprocal is at most
                // one quotient high for the emitted lanes (whose shifted magnitude is <= 98304).
                var divided = (quotient * 21846u) >> 16;
                quotient = divided + Vector128.GreaterThan(divided * 3u, quotient);
            }
            var remainder = magnitude - quotient * (uint)_scale;
            var twice = remainder + remainder;
            var divisor = Vector128.Create((uint)_scale);
            var increment = Vector128.GreaterThan(twice, divisor) |
                (Vector128.Equals(twice, divisor) & (Vector128<uint>.Zero - (quotient & Vector128<uint>.One)));
            return (((quotient - increment).AsInt32()) ^ sign) - sign;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly Vector256<int> InterpolateBlock(Vector256<int> a, Vector256<int> b, Vector256<int> weight)
        {
            // The same bounded numerators and ties-to-even rounding as the 128-bit path,
            // with independent lanes and an integer operation width supported by AVX2.
            var numerator = a * _scale + (b - a) * weight;
            var sign = numerator >> 31;
            var magnitude = ((numerator ^ sign) - sign).AsUInt32();
            var quotient = magnitude >> _shift;
            if (_odd == 3)
            {
                var divided = (quotient * 21846u) >> 16;
                quotient = divided + Vector256.GreaterThan(divided * 3u, quotient);
            }
            var remainder = magnitude - quotient * (uint)_scale;
            var twice = remainder + remainder;
            var divisor = Vector256.Create((uint)_scale);
            var increment = Vector256.GreaterThan(twice, divisor) |
                (Vector256.Equals(twice, divisor) & (Vector256<uint>.Zero - (quotient & Vector256<uint>.One)));
            return (((quotient - increment).AsInt32()) ^ sign) - sign;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly Vector128<int> InterpolateBlock(int a, int b, Vector128<int> weight) =>
            InterpolateBlock(Vector128.Create(a), Vector128.Create(b), weight);

        private readonly (Vector128<int> Left, Vector128<int> Right) GetCorners()
        {
            var left = Mix(_seed ^ unchecked((ulong)_gridX));
            var right = Mix(_seed ^ unchecked((ulong)(_gridX + 1)));
            return (CornersAtX(left), CornersAtX(right));
        }

        private readonly Vector128<int> CornersAtX(ulong x)
        {
            var lower = Mix(x ^ unchecked((ulong)_y));
            var upper = Mix(x ^ unchecked((ulong)(_y + 1)));
            return Vector128.Create(Corner(lower, _z), Corner(upper, _z),
                Corner(lower, _z + 1), Corner(upper, _z + 1));
        }

        private int Next()
        {
            if (_refresh)
            {
                var (left, right) = GetCorners();
                _low0 = new LinearRowStepper(left.GetElement(0), right.GetElement(0), _dx, _scale);
                _low1 = new LinearRowStepper(left.GetElement(1), right.GetElement(1), _dx, _scale);
                _high0 = new LinearRowStepper(left.GetElement(2), right.GetElement(2), _dx, _scale);
                _high1 = new LinearRowStepper(left.GetElement(3), right.GetElement(3), _dx, _scale);
                _refresh = false;
            }
            var low = Interpolate(_low0.Next(), _low1.Next(), _dy);
            var high = Interpolate(_high0.Next(), _high1.Next(), _dy);
            var result = (int)Interpolate(low, high, _dz);
            // Callers consume consecutive X samples. Advance only after evaluating this one.
            if (++_dx == _scale)
            {
                _dx = 0;
                _gridX++;
                _refresh = true;
            }
            return result;
        }

        private readonly long Interpolate(long a, long b, long weight) =>
            _divisor.Round(a * (_scale - weight) + b * weight);

        private static int Corner(ulong prefix, long axis) =>
            (int)(Mix(prefix ^ unchecked((ulong)axis)) >> 48) - NoiseHalfRange;
    }

    private struct LinearRowStepper
    {
        private readonly int _scale;
        private readonly long _stepQuotient, _stepRemainder;
        private long _quotient, _remainder;

        internal LinearRowStepper(int left, int right, long dx, int scale)
        {
            _scale = scale;
            var slope = (long)right - left;
            (_quotient, _remainder) = Grid((long)left * scale + slope * dx, scale);
            (_stepQuotient, _stepRemainder) = Grid(slope, scale);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal long Next()
        {
            // Euclidean q/r represents the exact weighted numerator, also when it is negative.
            // Adding the slope's q/r preserves it; round only the returned value, ties to even.
            var twice = 2 * _remainder;
            var result = _quotient + (twice > _scale || (twice == _scale && (_quotient & 1) != 0) ? 1 : 0);
            _quotient += _stepQuotient;
            _remainder += _stepRemainder;
            if (_remainder >= _scale)
            {
                _remainder -= _scale;
                _quotient++;
            }
            return result;
        }
    }

    private readonly struct RoundedDivisor
    {
        private readonly uint _denominator;
        private readonly ulong _reciprocal;
        private readonly int _shift;
        private readonly uint _odd;

        internal RoundedDivisor(int denominator)
        {
            _denominator = (uint)denominator;
            _reciprocal = denominator == 1 ? 0 : ulong.MaxValue / _denominator + 1;
            _shift = (int)uint.TrailingZeroCount(_denominator);
            _odd = _denominator >> _shift;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal long Round(long numerator)
        {
            if (_denominator == 1)
                return numerator;
            var magnitude = numerator < 0 ? unchecked((ulong)-numerator) : (ulong)numerator;
            ulong quotient;
            // floor(floor(n / odd) / 2^shift) equals floor(n / (odd * 2^shift)).
            if (_odd == 1)
                quotient = magnitude >> _shift;
            else if (_odd == 3)
                quotient = (magnitude / 3) >> _shift;
            else
            {
                // ceil(2^64 / d) overestimates its exact reciprocal by less than one.
                // For magnitude <= 2^63, the high product is at most one quotient too high.
                quotient = Math.BigMul(magnitude, _reciprocal, out _);
                if (quotient * _denominator > magnitude)
                    quotient--;
            }
            var remainder = magnitude - quotient * _denominator;
            var twice = remainder * 2;
            if (twice > _denominator || (twice == _denominator && (quotient & 1) != 0))
                quotient++;
            return numerator < 0 ? -(long)quotient : (long)quotient;
        }
    }

    private PlanetLandform Landform(LatticeCoordinate vertex)
    {
        var mask = Noise(vertex, _recipe.ContinentScaleCells, ContinentStream) + NoiseHalfRange;
        var elevation = Interpolate(_recipe.LowElevation, _recipe.HighElevation, mask, 2 * NoiseHalfRange - 1);
        var mountain = Ridge(vertex, _recipe.Mountains, MountainStream);
        var valley = -Ridge(vertex, _recipe.Valleys, ValleyStream);
        var detail = _recipe.Detail.Amplitude == 0 ? 0 :
            RoundDivide((long)_recipe.Detail.Amplitude * Noise(vertex, _recipe.Detail.ScaleCells, DetailStream), NoiseHalfRange);
        return new PlanetLandform(mask, elevation, mountain, valley, detail);
    }

    private long Ridge(LatticeCoordinate vertex, TerrainReliefLayer layer, ulong stream)
    {
        if (layer.Amplitude == 0)
            return 0;
        var ridge = NoiseHalfRange - Math.Abs(Noise(vertex, layer.ScaleCells, stream));
        return RoundDivide((long)layer.Amplitude * ridge, NoiseHalfRange);
    }

    /// <summary>Writes the noise of consecutive X samples, identical to <see cref="Noise"/>.</summary>
    internal void FillNoiseRow(LatticeCoordinate origin, int scale, ulong stream, Span<int> values) =>
        new NoiseRow(Descriptor.Seed, origin, scale, stream).Fill(values);

    // Version 1 value noise interpolates X, then Y, then Z with Euclidean grid coordinates.
    internal int Noise(LatticeCoordinate vertex, int scale, ulong stream)
    {
        var (x, dx) = Grid(vertex.X, scale);
        var (y, dy) = Grid(vertex.Y, scale);
        var (z, dz) = Grid(vertex.Z, scale);
        var seed = Mix(Descriptor.Seed ^ stream);
        // Share hash prefixes within this sample, preserving the version 1 corner values.
        var left = Mix(seed ^ unchecked((ulong)x));
        var right = Mix(seed ^ unchecked((ulong)(x + 1)));
        var lowerLeft = Mix(left ^ unchecked((ulong)y));
        var lowerRight = Mix(right ^ unchecked((ulong)y));
        var upperLeft = Mix(left ^ unchecked((ulong)(y + 1)));
        var upperRight = Mix(right ^ unchecked((ulong)(y + 1)));
        var low = Plane(z);
        var high = Plane(z + 1);
        return (int)Interpolate(low, high, dz, scale);

        long Plane(long plane)
        {
            var a = Interpolate(Corner(lowerLeft, plane), Corner(lowerRight, plane), dx, scale);
            var b = Interpolate(Corner(upperLeft, plane), Corner(upperRight, plane), dx, scale);
            return Interpolate(a, b, dy, scale);
        }

        static int Corner(ulong prefix, long k)
        {
            var h = Mix(prefix ^ unchecked((ulong)k));
            return (int)(h >> 48) - NoiseHalfRange;
        }
    }

    // SplitMix64 increment and finalizer, with intentional modulo-2^64 arithmetic.
    internal static ulong Mix(ulong value)
    {
        unchecked
        {
            value += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    internal static (long Index, long Remainder) Grid(long axis, int scale)
    {
        var (index, remainder) = Math.DivRem(axis, scale);
        return remainder < 0 ? (index - 1, remainder + scale) : (index, remainder);
    }

    private static long Interpolate(long a, long b, long weight, int scale) =>
        RoundDivide(a * (scale - weight) + b * weight, scale);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long RoundDivide(long numerator, int denominator)
    {
        var (quotient, remainder) = Math.DivRem(numerator, denominator);
        var twice = 2 * Math.Abs(remainder);
        if (twice > denominator || (twice == denominator && (quotient & 1) != 0))
            quotient += Math.Sign(remainder);
        return quotient;
    }

    private static UInt128 Square(long axis) => (UInt128)((Int128)axis * axis);

    internal static long NearestSquareRoot(UInt128 squared)
    {
        if (squared == 0)
            return 0;

        // Ordinary terrain coordinates fit here; retain the full-width path for the domain extremes.
        if (squared <= ulong.MaxValue)
            return NearestSquareRoot64((ulong)squared);

        var root = UInt128.One << (((int)UInt128.Log2(squared) + 2) / 2);
        while (true)
        {
            var next = (root + squared / root) >> 1;
            if (next >= root)
                return checked((long)(squared - root * root > root ? root + 1 : root));
            root = next;
        }
    }

    private static long NearestSquareRoot64(ulong squared)
    {
        var root = Math.Min((ulong)Math.Sqrt(squared), uint.MaxValue);
        while (root * root > squared)
            root--;
        while (root < uint.MaxValue && (root + 1) * (root + 1) <= squared)
            root++;
        return (long)(squared - root * root > root ? root + 1 : root);
    }

    // The same roots as NearestSquareRoot64(squared << 16), for squares below 2^47. Binary64 holds each of them exactly, so
    // the rounded root is the nearest whole number or, close to the middle between two, the one beside it. Integers decide.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<long> NearestRoot16(Vector256<long> squared)
    {
        // Adding 2^52 puts a whole number below it into the low bits of a binary64 value, and the other way round.
        var whole = Vector256.Create((double)(1L << 52));
        var wide = Vector256.BitwiseOr(squared, whole.AsInt64()).AsDouble() - whole;
        var root = (Vector256.Sqrt(wide * 65536d) + whole).AsInt64() ^ whole.AsInt64();
        var rest = (squared << 16) - Avx2.Multiply(root.AsUInt32(), root.AsUInt32()).AsInt64();
        // A true comparison is -1. Nothing lies below the root zero.
        var below = Vector256.LessThanOrEqual(rest, -root) & Vector256.GreaterThan(root, Vector256<long>.Zero);
        return root - Vector256.GreaterThan(rest, root) + below;
    }

    internal static void ValidateCoordinate(LatticeCoordinate coordinate)
    {
        if (Outside(coordinate.X) || Outside(coordinate.Y) || Outside(coordinate.Z))
            throw new ArgumentOutOfRangeException(nameof(coordinate), "Coordinate is outside the version 1 density domain.");

        static bool Outside(long value) => value < -MaximumCoordinate || value > MaximumCoordinate;
    }
}

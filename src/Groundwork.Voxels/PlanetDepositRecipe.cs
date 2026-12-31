using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Groundwork.Voxels;

/// <summary>Game-supplied parameters of one kind of deposit in a landscape. Lengths are in lattice cells.</summary>
public sealed record PlanetDepositShape
{
    public required ushort Material { get; init; }
    /// <summary>Edge of the grid that places the deposits. Where every place has one, about 1.4 of them lie in a square of this size.</summary>
    public required int ScaleCells { get; init; }
    /// <summary>Lowest ground above the sea level that has them, at least 4. It keeps beaches and the ground below water free.</summary>
    public required int LowestGroundCells { get; init; }
    /// <summary>Part of the places on the lowest ground that has a deposit, in thousandths.</summary>
    public required int LowlandPermille { get; init; }
    /// <summary>Ground from which on the part no longer changes. Below it the part changes evenly.</summary>
    public required int HighlandCells { get; init; }
    public required int HighlandPermille { get; init; }
    /// <summary>Part of the deposits that is left at the poles, in thousandths. It falls slowly near the equator.</summary>
    public int PolarPermille { get; init; } = 1000;
    /// <summary>Fewest and most cells of a deposit, on average over its ragged edge.</summary>
    public required int FewestCells { get; init; }
    public required int MostCells { get; init; }
    /// <summary>Height in the middle. A small value gives a flat layer.</summary>
    public required int ThicknessCells { get; init; }
    /// <summary>Depth of the middle below the ground. Where it is less than half of the thickness, the deposit shows on the surface.</summary>
    public required int LeastDepthCells { get; init; }
    public required int GreatestDepthCells { get; init; }

    /// <summary>Half of the width of a deposit with this many cells.</summary>
    internal double HalfWidth(double cells) => Math.Sqrt(cells * 1.5 / (Math.PI * ThicknessCells));
}

/// <summary>Validated and versioned identity of a landscape with two finite deposits in its ground. The shape of the ground
/// is that of the landscape alone.</summary>
public sealed class PlanetDepositRecipe
{
    /// <param name="landscape">The ground. A mined deposit leaves its base material behind.</param>
    /// <param name="ore">Counted by <see cref="VolumeOreDepletion.Deposits"/>. It takes a cell that both reach.</param>
    /// <param name="seam">Counted by <see cref="VolumeOreDepletion.SeamDeposits"/>.</param>
    /// <param name="polarAxis">Lattice axis through the poles: 0 for X, 1 for Y and 2 for Z.</param>
    public PlanetDepositRecipe(PlanetLandscapeRecipe landscape, PlanetDepositShape ore, PlanetDepositShape seam, int polarAxis)
    {
        ArgumentNullException.ThrowIfNull(landscape);
        ArgumentNullException.ThrowIfNull(ore);
        ArgumentNullException.ThrowIfNull(seam);
        Range(polarAxis, 0, 2, nameof(polarAxis));
        Validate(ore, nameof(ore));
        Validate(seam, nameof(seam));
        var ground = landscape.Envelope;
        if (ore.Material == seam.Material || ore.Material == ground.BaseMaterial || ore.Material == ground.AlternateMaterial ||
            seam.Material == ground.BaseMaterial || seam.Material == ground.AlternateMaterial || ore.Material == 0 || seam.Material == 0)
            throw new ArgumentException("Deposit material IDs must be nonzero and differ from each other and from the ground.", nameof(ore));

        (Landscape, Ore, Seam, PolarAxis) = (landscape, ore, seam, polarAxis);
        // PLD1, the digest of the landscape, the polar axis, then for each deposit its material and the eleven values in
        // declaration order as little-endian Int32.
        Span<byte> canonical = stackalloc byte[4 + 32 + 4 + 2 * 12 * 4];
        "PLD1"u8.CopyTo(canonical);
        Convert.FromHexString(landscape.ParameterSha256).CopyTo(canonical[4..]);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[36..], polarAxis);
        Write(ore, canonical[40..]);
        Write(seam, canonical[88..]);
        ParameterSha256 = Convert.ToHexStringLower(SHA256.HashData(canonical));

        static void Write(PlanetDepositShape shape, Span<byte> bytes)
        {
            ReadOnlySpan<int> values =
            [
                shape.Material, shape.ScaleCells, shape.LowestGroundCells, shape.LowlandPermille, shape.HighlandCells,
                shape.HighlandPermille, shape.PolarPermille, shape.FewestCells, shape.MostCells, shape.ThicknessCells,
                shape.LeastDepthCells, shape.GreatestDepthCells,
            ];
            for (var index = 0; index < values.Length; index++)
                BinaryPrimitives.WriteInt32LittleEndian(bytes[(4 * index)..], values[index]);
        }

        static void Validate(PlanetDepositShape shape, string name)
        {
            // A box around a brick then meets at most two cells of the grid per axis.
            Range(shape.ScaleCells, 128, 1 << 20, name);
            // The water of the sea and of rivers stands at zero, and the ground can fall towards the edge of a wide deposit.
            Range(shape.LowestGroundCells, 4, 8192, name);
            Range(shape.HighlandCells, shape.LowestGroundCells + 1, 16384, name);
            Range(shape.LowlandPermille, 0, 1000, name);
            Range(shape.HighlandPermille, 0, 1000, name);
            Range(shape.PolarPermille, 0, 1000, name);
            Range(shape.FewestCells, 1, 4096, name);
            Range(shape.MostCells, shape.FewestCells, 4096, name);
            Range(shape.ThicknessCells, 2, 16, name);
            Range(shape.LeastDepthCells, 0, 16, name);
            Range(shape.GreatestDepthCells, shape.LeastDepthCells, 16, name);
            if (shape.HalfWidth(shape.MostCells) > PlanetDeposits.WidestCells)
                throw new ArgumentOutOfRangeException(name, "The deposit is too wide for its thickness.");
        }

        static void Range(int value, int minimum, int maximum, string name)
        {
            if (value < minimum || value > maximum)
                throw new ArgumentOutOfRangeException(name, value, $"Expected {minimum} to {maximum}.");
        }
    }

    public PlanetLandscapeRecipe Landscape { get; }
    public PlanetDepositShape Ore { get; }
    public PlanetDepositShape Seam { get; }
    public int PolarAxis { get; }
    public string ParameterSha256 { get; }
}

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Groundwork.Voxels;

/// <summary>Game-supplied parameters for a planet with continents, sea basins and mountain ranges.
/// Lengths and heights are in lattice cells. The sea level is the reference radius of the planet.</summary>
public sealed record PlanetLandscapeShape
{
    /// <summary>Distance from one continent to the next.</summary>
    public required int ContinentScaleCells { get; init; }
    /// <summary>Distance from one mountain range to the next.</summary>
    public required int RangeScaleCells { get; init; }
    /// <summary>Distance from one ridge to the next within a range.</summary>
    public required int RidgeScaleCells { get; init; }
    public required int HillScaleCells { get; init; }
    /// <summary>Part of the planet below the sea level, in thousandths. It holds for every seed before hills are added.</summary>
    public required int SeaPermille { get; init; }
    /// <summary>Part of the land that mountains may cover, in thousandths. Coasts stay free of them.</summary>
    public required int MountainPermille { get; init; }
    public required int SeaDepthCells { get; init; }
    public required int PlainHeightCells { get; init; }
    public required int HillHeightCells { get; init; }
    public required int MountainHeightCells { get; init; }
    /// <summary>Rough ground in the mountains. Plains get a quarter of it and shores less.</summary>
    public required int DetailHeightCells { get; init; }
}

/// <summary>Validated and versioned identity of a <see cref="PlanetLandscapeShape"/>.</summary>
public sealed class PlanetLandscapeRecipe
{
    public PlanetLandscapeRecipe(PlanetLandscapeShape shape, int materialScaleCells, ushort baseMaterial, ushort alternateMaterial)
    {
        ArgumentNullException.ThrowIfNull(shape);
        Scale(shape.ContinentScaleCells, 256, nameof(shape));
        Scale(shape.RangeScaleCells, 256, nameof(shape));
        // The smallest octave of ridges and hills must stay wider than two control points.
        Scale(shape.RidgeScaleCells, 256, nameof(shape));
        Scale(shape.HillScaleCells, 64, nameof(shape));
        Range(shape.SeaPermille, 0, 950, nameof(shape));
        Range(shape.MountainPermille, 0, 1000, nameof(shape));
        Range(shape.SeaDepthCells, 0, 4096, nameof(shape));
        Range(shape.PlainHeightCells, 0, 4096, nameof(shape));
        Range(shape.HillHeightCells, 0, 1024, nameof(shape));
        Range(shape.MountainHeightCells, 0, 8192, nameof(shape));
        // More would let the ground lean over, because the detail also varies with height.
        Range(shape.DetailHeightCells, 0, 4, nameof(shape));
        if (!PlanetDensityField.CanReuse(materialScaleCells))
            throw new ArgumentOutOfRangeException(nameof(materialScaleCells), "Expected 24 to 32768 cells, a power of two or three times one.");

        Shape = shape;
        const int unit = PlanetDensityField.UnitsPerCell;
        var low = -(shape.SeaDepthCells + shape.HillHeightCells + shape.DetailHeightCells) * unit;
        var high = (shape.PlainHeightCells + shape.HillHeightCells + shape.MountainHeightCells + shape.DetailHeightCells) * unit;
        // Holds the materials and the outer bounds of the elevation for the shared parts of the field.
        Envelope = new(ContinentScale, low, high, new(1, 0), new(1, 0), new(1, 0), materialScaleCells, baseMaterial, alternateMaterial);

        // PLS1, the shape in declaration order as signed Int32, material scale, and both materials as UInt16, little endian.
        Span<byte> canonical = stackalloc byte[56];
        "PLS1"u8.CopyTo(canonical);
        ReadOnlySpan<int> values =
        [
            shape.ContinentScaleCells, shape.RangeScaleCells, shape.RidgeScaleCells, shape.HillScaleCells,
            shape.SeaPermille, shape.MountainPermille, shape.SeaDepthCells, shape.PlainHeightCells,
            shape.HillHeightCells, shape.MountainHeightCells, shape.DetailHeightCells, materialScaleCells,
        ];
        for (var index = 0; index < values.Length; index++)
            BinaryPrimitives.WriteInt32LittleEndian(canonical[(4 + 4 * index)..], values[index]);
        BinaryPrimitives.WriteUInt16LittleEndian(canonical[52..], baseMaterial);
        BinaryPrimitives.WriteUInt16LittleEndian(canonical[54..], alternateMaterial);
        ParameterSha256 = Convert.ToHexStringLower(SHA256.HashData(canonical));

        static void Scale(int value, int minimum, string name) => Range(value, minimum, 1 << 20, name);
        static void Range(int value, int minimum, int maximum, string name)
        {
            if (value < minimum || value > maximum)
                throw new ArgumentOutOfRangeException(name, value, $"Expected {minimum} to {maximum}.");
        }
    }

    private const int ContinentScale = 1024;

    public PlanetLandscapeShape Shape { get; }
    public string ParameterSha256 { get; }
    internal PlanetLandformRecipe Envelope { get; }
}

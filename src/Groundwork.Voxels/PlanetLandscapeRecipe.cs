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
    /// <summary>Depth of the channels that water has cut into the slopes of mountains, or 0 for smooth slopes.</summary>
    public int GullyDepthCells { get; init; }
    /// <summary>Thickness of the rock layers that form ledges and steps in the mountains, or 0 for none.</summary>
    public int LedgeHeightCells { get; init; }
    /// <summary>Distance from one river to the next, or 0 for a planet without rivers.</summary>
    public int RiverScaleCells { get; init; }
    /// <summary>Width of the water where a river meets the sea. It narrows to a quarter of that inland.</summary>
    public int RiverWidthCells { get; init; }
    /// <summary>Depth in the middle of a river mouth.</summary>
    public int RiverDepthCells { get; init; }
    /// <summary>Edge of the grid that places lakes above the sea level, or 0 for a planet without them.</summary>
    public int LakeScaleCells { get; init; }
    /// <summary>Width of the largest lakes. The smallest have half of it.</summary>
    public int LakeWidthCells { get; init; }
    /// <summary>Depth in the middle of a lake. Low lakes are less deep, because every bed lies above the sea level.</summary>
    public int LakeDepthCells { get; init; }
    /// <summary>Edge of the grid that places massifs with the shape of <see cref="Reliefs"/>, or 0 for mountains from noise.
    /// A smaller one puts them closer together, so that they join into ranges.</summary>
    public int ReliefScaleCells { get; init; }
    /// <summary>Shapes of the massifs, or none. With them the ridge scale sets the distance between the spurs at their edge, and the water has already cut its channels.</summary>
    public IReadOnlyList<PlanetReliefMap> Reliefs { get; init; } = [];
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
        var rivers = shape.RiverScaleCells != 0;
        if (rivers)
        {
            Scale(shape.RiverScaleCells, 1024, nameof(shape));
            // The narrow end needs three control points, or the spline would close it.
            Range(shape.RiverWidthCells, 96, shape.RiverScaleCells / 8, nameof(shape));
            // The bed stays inside the depth that the sea and its hills can reach.
            Range(shape.RiverDepthCells, 4, Math.Min(256, shape.SeaDepthCells + shape.HillHeightCells), nameof(shape));
        }
        else if (shape.RiverWidthCells != 0 || shape.RiverDepthCells != 0)
            throw new ArgumentException("A planet without rivers has no width or depth for them.", nameof(shape));
        var lakes = shape.LakeScaleCells != 0;
        if (lakes)
        {
            Scale(shape.LakeScaleCells, 384, nameof(shape));
            // Three control points across the smallest radius. A larger part of the grid would let a lake reach over two cells.
            Range(shape.LakeWidthCells, 96, shape.LakeScaleCells / 4, nameof(shape));
            Range(shape.LakeDepthCells, 4, shape.LakeWidthCells / 4, nameof(shape));
        }
        else if (shape.LakeWidthCells != 0 || shape.LakeDepthCells != 0)
            throw new ArgumentException("A planet without lakes has no width or depth for them.", nameof(shape));
        Range(shape.GullyDepthCells, 0, 32, nameof(shape));
        // Thinner layers would be steps of the lattice, thicker ones hills of their own.
        if (shape.LedgeHeightCells != 0)
            Range(shape.LedgeHeightCells, 6, 48, nameof(shape));
        ArgumentNullException.ThrowIfNull(shape.Reliefs);
        var reliefs = shape.Reliefs.Count != 0;
        if (reliefs)
        {
            Range(shape.Reliefs.Count, 1, 64, nameof(shape));
            var widest = 0d;
            foreach (var map in shape.Reliefs)
                widest = Math.Max(widest, (map ?? throw new ArgumentException("A relief map is missing.", nameof(shape))).RadiusCells);
            // A place would otherwise look at too many massifs.
            Scale(shape.ReliefScaleCells, Math.Max(256, (int)Math.Ceiling(widest * .5)), nameof(shape));
            if (shape.GullyDepthCells != 0)
                throw new ArgumentException("Channels follow the ridges of the noise, which a planet with relief maps does not have.", nameof(shape));
        }
        else if (shape.ReliefScaleCells != 0)
            throw new ArgumentException("A planet without relief maps has no distance between them.", nameof(shape));
        var eroded = reliefs || shape.GullyDepthCells != 0 || shape.LedgeHeightCells != 0;
        if (!PlanetDensityField.CanReuse(materialScaleCells))
            throw new ArgumentOutOfRangeException(nameof(materialScaleCells), "Expected 24 to 32768 cells, a power of two or three times one.");

        // The digest and the ground must not follow a later change of the list.
        Shape = reliefs ? shape with { Reliefs = [.. shape.Reliefs] } : shape;
        const int unit = PlanetDensityField.UnitsPerCell;
        // A ledge moves the ground by less than a tenth of its height.
        var ledge = (shape.LedgeHeightCells + 9) / 10;
        var low = -(shape.SeaDepthCells + shape.HillHeightCells + shape.DetailHeightCells + ledge + shape.GullyDepthCells) * unit;
        var high = (shape.PlainHeightCells + shape.HillHeightCells + shape.MountainHeightCells + shape.DetailHeightCells + ledge) * unit;
        // Holds the materials and the outer bounds of the elevation for the shared parts of the field.
        Envelope = new(ContinentScale, low, high, new(1, 0), new(1, 0), new(1, 0), materialScaleCells, baseMaterial, alternateMaterial);

        // PLS1, the eleven values without rivers as signed Int32, material scale, and both materials as UInt16, little endian.
        // With rivers it is PLS2, and their three values follow at the end. With lakes it is PLS3, and the three values of
        // the rivers, which may be zero, and of the lakes follow. With gullies or ledges it is PLS4: rivers, lakes, then those two.
        // With relief maps it is PLS5: the values of PLS4, the scale and the number of the maps, then the SHA-256 of each map.
        Span<byte> canonical = new byte[reliefs ? 96 + 32 * shape.Reliefs.Count : eroded ? 88 : lakes ? 80 : rivers ? 68 : 56];
        (reliefs ? "PLS5"u8 : eroded ? "PLS4"u8 : lakes ? "PLS3"u8 : rivers ? "PLS2"u8 : "PLS1"u8).CopyTo(canonical);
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
        if (rivers || lakes || eroded)
        {
            BinaryPrimitives.WriteInt32LittleEndian(canonical[56..], shape.RiverScaleCells);
            BinaryPrimitives.WriteInt32LittleEndian(canonical[60..], shape.RiverWidthCells);
            BinaryPrimitives.WriteInt32LittleEndian(canonical[64..], shape.RiverDepthCells);
        }
        if (lakes || eroded)
        {
            BinaryPrimitives.WriteInt32LittleEndian(canonical[68..], shape.LakeScaleCells);
            BinaryPrimitives.WriteInt32LittleEndian(canonical[72..], shape.LakeWidthCells);
            BinaryPrimitives.WriteInt32LittleEndian(canonical[76..], shape.LakeDepthCells);
        }
        if (eroded)
        {
            BinaryPrimitives.WriteInt32LittleEndian(canonical[80..], shape.GullyDepthCells);
            BinaryPrimitives.WriteInt32LittleEndian(canonical[84..], shape.LedgeHeightCells);
        }
        if (reliefs)
        {
            BinaryPrimitives.WriteInt32LittleEndian(canonical[88..], shape.ReliefScaleCells);
            BinaryPrimitives.WriteInt32LittleEndian(canonical[92..], shape.Reliefs.Count);
            for (var index = 0; index < shape.Reliefs.Count; index++)
                Convert.FromHexString(shape.Reliefs[index].Sha256).CopyTo(canonical[(96 + 32 * index)..]);
        }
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

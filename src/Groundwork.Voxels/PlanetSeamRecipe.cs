using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Groundwork.Voxels;

/// <summary>Immutable V4 settings: V3 terrain with a second finite deposit in its middle rock band.</summary>
public sealed class PlanetSeamRecipe
{
    public PlanetSeamRecipe(PlanetConnectedRecipe connected, int noiseCells, int threshold, int minimumDepthCells,
        ushort material)
    {
        ArgumentNullException.ThrowIfNull(connected);
        ArgumentOutOfRangeException.ThrowIfLessThan(noiseCells, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(noiseCells, 4096);
        ArgumentOutOfRangeException.ThrowIfNegative(threshold);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(threshold, 32768);
        ArgumentOutOfRangeException.ThrowIfNegative(minimumDepthCells);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimumDepthCells, 4096);
        var geology = connected.Geology;
        if (material == 0 || material == geology.ShallowRock || material == geology.MiddleRock ||
            material == geology.DeepRock || material == geology.Ore)
            throw new ArgumentException("The seam material ID must be nonzero and differ from the geology materials.",
                nameof(material));

        Connected = connected;
        NoiseCells = noiseCells;
        Threshold = threshold;
        MinimumDepthCells = minimumDepthCells;
        Material = material;
        Span<byte> canonical = stackalloc byte[50];
        "PLS4"u8.CopyTo(canonical);
        Convert.FromHexString(connected.ParameterSha256).CopyTo(canonical[4..36]);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[36..], noiseCells);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[40..], threshold);
        BinaryPrimitives.WriteInt32LittleEndian(canonical[44..], minimumDepthCells);
        BinaryPrimitives.WriteUInt16LittleEndian(canonical[48..], material);
        ParameterSha256 = Convert.ToHexStringLower(SHA256.HashData(canonical));
    }

    public PlanetConnectedRecipe Connected { get; }
    public int NoiseCells { get; }
    /// <summary>Minimum signed noise value for the seam. 32768 disables it.</summary>
    public int Threshold { get; }
    /// <summary>Minimum depth below the uncarved surface, in finest lattice cells.</summary>
    public int MinimumDepthCells { get; }
    public ushort Material { get; }
    public string ParameterSha256 { get; }
}

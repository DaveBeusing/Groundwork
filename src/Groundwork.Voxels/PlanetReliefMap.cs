using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Groundwork.Voxels;

/// <summary>Heights of a real or sculpted mountain massif on a square grid, for <see cref="PlanetLandscapeShape.Reliefs"/>.
/// The generator uses the circle that fits into the square and fades it out towards its edge.</summary>
public sealed class PlanetReliefMap
{
    public const int MinimumEdge = 16, MaximumEdge = 1024;
    private readonly ushort[] _heights;

    /// <param name="edge">Samples along one side.</param>
    /// <param name="spacingCells">Distance from one sample to the next. Control points of the ground lie eight cells apart, so a
    /// smaller distance would lose samples.</param>
    /// <param name="heights">Row by row. Zero is the valley floor and 65,535 is <see cref="PlanetLandscapeShape.MountainHeightCells"/>.</param>
    public PlanetReliefMap(int edge, int spacingCells, ReadOnlySpan<ushort> heights)
    {
        if (edge is < MinimumEdge or > MaximumEdge)
            throw new ArgumentOutOfRangeException(nameof(edge), edge, $"Expected {MinimumEdge} to {MaximumEdge}.");
        if (spacingCells is < PlanetLandscape.Spacing or > 64)
            throw new ArgumentOutOfRangeException(nameof(spacingCells), spacingCells, $"Expected {PlanetLandscape.Spacing} to 64.");
        if (heights.Length != edge * edge)
            throw new ArgumentException($"Expected {edge * edge} heights.", nameof(heights));
        (Edge, SpacingCells, _heights) = (edge, spacingCells, heights.ToArray());
        RadiusCells = (edge - 1) * .5 * spacingCells;

        // PRM1, edge and spacing as Int32, then the heights as UInt16, little endian.
        var canonical = new byte[12 + 2 * heights.Length];
        "PRM1"u8.CopyTo(canonical);
        BinaryPrimitives.WriteInt32LittleEndian(canonical.AsSpan(4), edge);
        BinaryPrimitives.WriteInt32LittleEndian(canonical.AsSpan(8), spacingCells);
        for (var index = 0; index < heights.Length; index++)
            BinaryPrimitives.WriteUInt16LittleEndian(canonical.AsSpan(12 + 2 * index), heights[index]);
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(canonical));
    }

    public int Edge { get; }
    public int SpacingCells { get; }
    /// <summary>Distance from the middle at which the massif ends.</summary>
    public double RadiusCells { get; }
    public string Sha256 { get; }

    /// <summary>Height from 0 to 1 at a distance from the middle along both axes, straight between the samples. The spline of the
    /// ground rounds the creases.</summary>
    internal float Sample(double alongCells, double acrossCells)
    {
        var u = (float)((alongCells + RadiusCells) / SpacingCells);
        var v = (float)((acrossCells + RadiusCells) / SpacingCells);
        int x = Math.Clamp((int)u, 0, Edge - 2), y = Math.Clamp((int)v, 0, Edge - 2);
        float tx = u - x, ty = v - y;
        var at = y * Edge + x;
        float a = _heights[at], b = _heights[at + 1], c = _heights[at + Edge], d = _heights[at + Edge + 1];
        var near = a + (b - a) * tx;
        var far = c + (d - c) * tx;
        return (near + (far - near) * ty) * (1f / ushort.MaxValue);
    }
}

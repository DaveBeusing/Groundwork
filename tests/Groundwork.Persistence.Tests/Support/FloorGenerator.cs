using Groundwork.Voxels;

namespace Groundwork.Persistence.Tests;

internal sealed class FloorGenerator : ISaveTerrainGenerator
{
    internal static FloorGenerator Instance { get; } = new();

    public void Generate(SaveWorldRecipe recipe, ChunkCoordinate coordinate, Span<byte> cells)
    {
        const int rowSize = ChunkSnapshot.Size;
        const int sliceSize = rowSize * rowSize;
        cells.Clear();
        for (var z = 0; z < rowSize; z++)
            cells.Slice(z * sliceSize, 4 * rowSize).Fill(1);
    }
}

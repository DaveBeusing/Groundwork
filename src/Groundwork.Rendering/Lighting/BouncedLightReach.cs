namespace Groundwork.Rendering;

/// <summary>Finds the probes that ground can ask for light: those within one step of a cell with surface.</summary>
internal static class BouncedLightReach
{
    internal static int RowWords(int cascade) => cascade == 0 ? 2 : 1;

    /// <param name="occupied">One bit per cell of the window, in rows of two words along X.</param>
    /// <returns>One bit per probe of each cascade inside the window.</returns>
    internal static ulong[][] Create(ulong[] occupied)
    {
        var active = new ulong[BouncedLightProbes.Cascades][];
        var level = occupied;
        for (var cascade = 0; cascade < active.Length; cascade++)
        {
            if (cascade > 0)
                level = Halve(level, BouncedLightSurface.WindowCells >> cascade - 1, RowWords(cascade - 1));
            active[cascade] = Widen(level, BouncedLightSurface.WindowCells >> cascade, RowWords(cascade));
        }
        return active;
    }

    private static ulong[] Halve(ulong[] source, int size, int rowWords)
    {
        var half = size / 2;
        var result = new ulong[half * half];
        for (var z = 0; z < size; z++)
        {
            for (var y = 0; y < size; y++)
            {
                var row = (z * size + y) * rowWords;
                var bits = Pairs(source[row]);
                if (rowWords == 2)
                    bits |= Pairs(source[row + 1]) << 32;
                result[(z >> 1) * half + (y >> 1)] |= bits;
            }
        }
        return result;

        static ulong Pairs(ulong bits)
        {
            bits = (bits | bits >> 1) & 0x5555555555555555;
            bits = (bits | bits >> 1) & 0x3333333333333333;
            bits = (bits | bits >> 2) & 0x0F0F0F0F0F0F0F0F;
            bits = (bits | bits >> 4) & 0x00FF00FF00FF00FF;
            bits = (bits | bits >> 8) & 0x0000FFFF0000FFFF;
            return (bits | bits >> 16) & 0xFFFFFFFF;
        }
    }

    // A probe sits on the lower corner of its cell. Points in cell n, moved by less than a step along a normal, read the
    // probes n - 1 to n + 2.
    private static ulong[] Widen(ulong[] source, int size, int rowWords)
    {
        var along = new ulong[source.Length];
        for (var row = 0; row < source.Length; row += rowWords)
        {
            if (rowWords == 1)
            {
                var bits = source[row];
                along[row] = bits | bits >> 1 | bits << 1 | bits << 2;
                continue;
            }
            ulong low = source[row], high = source[row + 1];
            along[row] = low | low >> 1 | high << 63 | low << 1 | low << 2;
            along[row + 1] = high | high >> 1 | high << 1 | low >> 63 | high << 2 | low >> 62;
        }
        // Rows along Y repeat in every layer. The layers along Z are one run.
        return Spread(Spread(along, rowWords, size, size), size * rowWords, size, 1);
    }

    private static ulong[] Spread(ulong[] source, int step, int size, int runs)
    {
        var result = new ulong[source.Length];
        var run = step * size;
        for (var first = 0; first < runs; first++)
        {
            for (var line = 0; line < size; line++)
            {
                var target = result.AsSpan(first * run + line * step, step);
                for (var from = Math.Max(line - 2, 0); from <= Math.Min(line + 1, size - 1); from++)
                {
                    var bits = source.AsSpan(first * run + from * step, step);
                    for (var word = 0; word < step; word++)
                        target[word] |= bits[word];
                }
            }
        }
        return result;
    }
}

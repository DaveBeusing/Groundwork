namespace Groundwork.Voxels;

/// <summary>A lake with a water level of its own. Its water fills every place whose direction from the planet centre is
/// closer to the axis than the radius and whose ground lies below the level.</summary>
/// <param name="X">Axis from the planet centre through the middle of the lake, with a length of one.</param>
/// <param name="LevelCells">Height of the water above the sea level.</param>
/// <param name="RadiusCells">Distance from the axis at the sea level that the water never passes. The shore lies inside of it,
/// and the ground at this distance is higher than the water.</param>
public readonly record struct PlanetLake(double X, double Y, double Z, double LevelCells, double RadiusCells);

internal sealed partial class PlanetLandscape
{
    private const int LakeSlots = 4096;
    // Parts of the radius of a lake. The shore wanders between the first two, the bank is closed at the third,
    // and the raised ground ends at the fourth.
    private const float NearestShore = .7f, FarthestShore = 1, BankPart = 1.3f, RimPart = 1.6f;
    // Banks stand this much above the water. It covers the fine detail and the smoothing of the ground.
    private const float BankCells = 6;
    private const float LakeDetail = .4f;
    // Lakes keep clear of the sea and of the rivers, which lie at its level.
    private const int LowestLakeCells = 6;

    // A lake leaves its grid cell by less than this part of the scale: a quarter to the sea level and a fifth for its rim.
    private const double LakeReach = .5;
    private const int MostLakesNearby = 27;

    // Every entry is a pure function of its grid cell. A lost race only repeats work.
    private readonly Lake?[] _sites = new Lake?[LakeSlots];
    private readonly Lake?[] _lakes = new Lake?[LakeSlots];
    private readonly uint _lakeSeed;

    [System.Runtime.CompilerServices.InlineArray(MostLakesNearby)]
    private struct Nearest
    {
        private Lake? _first;
    }

    // Radius zero stands for a grid cell without a lake.
    private sealed record Lake(int I, int J, int K, double X, double Y, double Z, float Level, float Radius);

    /// <summary>Writes the lakes that come closer than <paramref name="reach"/> to the direction of a vertex, the nearest first.
    /// If there are more than fit, the farthest are left out.</summary>
    internal int FindLakes(LatticeCoordinate vertex, double reach, Span<PlanetLake> lakes)
    {
        if (_shape.LakeScaleCells == 0 || lakes.IsEmpty)
            return 0;
        double x = vertex.X, y = vertex.Y, z = vertex.Z;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (length == 0)
            return 0;
        (x, y, z) = (x / length * _radius, y / length * _radius, z / length * _radius);
        double scale = _shape.LakeScaleCells, wide = reach + scale * LakeReach;
        int i0 = Cell(x - wide), i1 = Cell(x + wide), j0 = Cell(y - wide), j1 = Cell(y + wide), k0 = Cell(z - wide), k1 = Cell(z + wide);
        Span<double> distances = stackalloc double[Math.Min(lakes.Length, 64)];
        var count = 0;
        for (var k = k0; k <= k1; k++)
        for (var j = j0; j <= j1; j++)
        for (var i = i0; i <= i1; i++)
        {
            // Most cells of a wide box lie far above or below the sea level and never held a lake.
            if (!Crosses(i, j, k))
                continue;
            var lake = ReadLake(i, j, k);
            if (lake.Radius == 0)
                continue;
            var distance = Distance(lake, x, y, z) - lake.Radius * BankPart;
            if (distance > reach || count == distances.Length && distance >= distances[^1])
                continue;
            var at = count == distances.Length ? count - 1 : count++;
            for (; at > 0 && distances[at - 1] > distance; at--)
                (distances[at], lakes[at]) = (distances[at - 1], lakes[at - 1]);
            distances[at] = distance;
            lakes[at] = new(lake.X / _radius, lake.Y / _radius, lake.Z / _radius, lake.Level, lake.Radius * BankPart);
        }
        return count;

        int Cell(double value) => (int)Math.Floor(value / scale);
    }

    // All lakes that can touch the control points of a tile. One look then serves its 64 points.
    private int Nearby(long tileX, long tileY, long tileZ, Span<Lake?> lakes)
    {
        const double edge = TileEdge * Spacing, middle = (TileEdge - 1) * .5 * Spacing, half = middle * 1.7321;
        double x = tileX * edge + middle, y = tileY * edge + middle, z = tileZ * edge + middle;
        var lowest = Math.Sqrt(x * x + y * y + z * z) - half;
        // Deep in the planet a tile spans a wide angle. Its ground is far away, so the lakes there make no difference.
        return lowest < _radius * .5 ? 0 : Nearby(x, y, z, half * _radius / lowest + 1, lakes);
    }

    // All lakes whose rim comes closer than the reach to the direction of a point. For a point alone it looks at up to 8 cells
    // of the grid, for a tile at up to 27.
    private int Nearby(double x, double y, double z, double reach, Span<Lake?> lakes)
    {
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (length == 0)
            (y, length) = (1, 1);
        (x, y, z) = (x / length * _radius, y / length * _radius, z / length * _radius);
        double scale = _shape.LakeScaleCells, wide = reach + scale * LakeReach;
        int i0 = Cell(x - wide), i1 = Cell(x + wide), j0 = Cell(y - wide), j1 = Cell(y + wide), k0 = Cell(z - wide), k1 = Cell(z + wide);
        var count = 0;
        for (var k = k0; k <= k1; k++)
        for (var j = j0; j <= j1; j++)
        for (var i = i0; i <= i1; i++)
        {
            var lake = ReadLake(i, j, k);
            if (lake.Radius != 0 && Distance(lake, x, y, z) < lake.Radius * RimPart + reach)
                lakes[count++] = lake;
        }
        return count;

        int Cell(double value) => (int)Math.Floor(value / scale);
    }

    // A lake is a bowl in the ground. Its level lies below the lowest place on a ring around it, so the ground holds the
    // water on every side. Banks above the ring slope down to the shore, and lower ground between the samples is filled.
    private void Fill(ReadOnlySpan<Lake?> lakes, double x, double y, double z, ref Cell cell, ref float height, ref float rough)
    {
        foreach (var lake in lakes)
        {
            var distance = (float)Distance(lake!, x, y, z);
            var rim = lake!.Radius * RimPart;
            if (distance >= rim)
                continue;
            var frequency = 1.6d / lake.Radius;
            var shore = lake.Radius * Math.Clamp(.85f + .45f * Noise(x * frequency, y * frequency, z * frequency, _lakeSeed + 1, ref cell), NearestShore, FarthestShore);
            var bank = lake.Radius * BankPart;
            if (distance < shore)
            {
                var across = distance / shore;
                var bowl = 1 - across * across;
                // The bed stays above the sea level, or the surface of the sea would show inside of a low lake.
                // It starts flat at the shore, so that a body can walk out of a small lake too.
                height = lake.Level - Math.Min(_shape.LakeDepthCells, lake.Level - 1) * bowl * bowl;
            }
            else
            {
                var part = Math.Min(1, (distance - shore) / (bank - shore));
                var slope = Math.Max(0, height - lake.Level) * (.3f * part + .7f * Smooth(part));
                var ground = distance < bank ? lake.Level + slope : height;
                var missing = lake.Level + BankCells * part - ground;
                height = missing > 0 ? ground + missing * (1 - Smooth(Math.Clamp((distance - bank) / (rim - bank), 0, 1))) : ground;
            }
            rough *= LakeDetail + (1 - LakeDetail) * Smooth(Math.Clamp((distance - bank) / (rim - bank), 0, 1));
            // Two lakes never share ground.
            return;
        }
    }

    private Lake ReadLake(int i, int j, int k)
    {
        ref var slot = ref _lakes[Mix(i, j, k, 0) & (LakeSlots - 1)];
        var lake = Volatile.Read(ref slot);
        if (lake is not null && lake.I == i && lake.J == j && lake.K == k)
            return lake;
        lake = CreateLake(i, j, k);
        Volatile.Write(ref slot, lake);
        return lake;
    }

    private Lake CreateLake(int i, int j, int k)
    {
        var site = ReadSite(i, j, k);
        if (site.Radius == 0)
            return site;
        // Of two places that are too close, the one with the higher rank stays.
        var rank = Mix(i, j, k, 5);
        for (var c = -1; c <= 1; c++)
        for (var b = -1; b <= 1; b++)
        for (var a = -1; a <= 1; a++)
        {
            var other = (a, b, c) == (0, 0, 0) ? site : ReadSite(i + a, j + b, k + c);
            if (other == site || other.Radius == 0 || Distance(other, site.X, site.Y, site.Z) >= (site.Radius + other.Radius) * RimPart)
                continue;
            if ((Mix(i + a, j + b, k + c, 5), i + a, j + b, k + c).CompareTo((rank, i, j, k)) > 0)
                return new(i, j, k, 0, 0, 0, 0, 0);
        }
        return site;
    }

    private Lake ReadSite(int i, int j, int k)
    {
        ref var slot = ref _sites[Mix(i, j, k, 0) & (LakeSlots - 1)];
        var site = Volatile.Read(ref slot);
        if (site is not null && site.I == i && site.J == j && site.K == k)
            return site;
        site = CreateSite(i, j, k);
        Volatile.Write(ref slot, site);
        return site;
    }

    // A place for a lake, without a look at other places. Only cells that the sphere of the sea level crosses have one.
    private Lake CreateSite(int i, int j, int k)
    {
        var none = new Lake(i, j, k, 0, 0, 0, 0, 0);
        double scale = _shape.LakeScaleCells;
        const double part = 1d / (1 << 16);
        double x = (i + (Mix(i, j, k, 1) >> 16) * part) * scale, y = (j + (Mix(i, j, k, 2) >> 16) * part) * scale,
            z = (k + (Mix(i, j, k, 3) >> 16) * part) * scale;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (Math.Abs(length - _radius) > scale * .25)
            return none;
        (x, y, z) = (x / length * _radius, y / length * _radius, z / length * _radius);
        var radius = _shape.LakeWidthCells * .5f * (.5f + .5f * (Mix(i, j, k, 4) >> 8) * (1f / (1 << 24)));
        var least = LowestLakeCells + BankCells;
        ReadOnlySpan<double> turn = [1, .92387953, .70710678, .38268343, 0, -.38268343, -.70710678, -.92387953,
            -1, -.92387953, -.70710678, -.38268343, 0, .38268343, .70710678, .92387953];

        var (cx, cy, cz, dx, dy, dz) = Along(x, y, z);
        float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
        for (var step = 0; step < 16; step++)
        {
            double along = radius * BankPart * turn[step], across = radius * BankPart * turn[(step + 12) & 15];
            var bank = Ground(x + cx * along + dx * across, y + cy * along + dy * across, z + cz * along + dz * across);
            (lowest, highest) = (Math.Min(lowest, bank), Math.Max(highest, bank));
            // The bank must not become a wall.
            if (lowest < least || highest - lowest > radius * .8f)
                return none;
        }
        return new(i, j, k, x, y, z, MathF.Floor(lowest - BankCells), radius);
    }

    // Two directions along the ground.
    private static (double, double, double, double, double, double) Along(double x, double y, double z)
    {
        var length = Math.Sqrt(x * x + y * y + z * z);
        (x, y, z) = (x / length, y / length, z / length);
        var (ax, ay, az) = Math.Abs(x) < .6 ? (0d, z, -y) : (-z, 0d, x);
        var side = Math.Sqrt(ax * ax + ay * ay + az * az);
        (ax, ay, az) = (ax / side, ay / side, az / side);
        return (ax, ay, az, y * az - z * ay, z * ax - x * az, x * ay - y * ax);
    }

    private uint Mix(int i, int j, int k, uint use) => MixSeed(i, j, k, _lakeSeed + use * 0x9E3779B9u);

    private static uint MixSeed(int i, int j, int k, uint seed)
    {
        var hash = unchecked((uint)i * 0x8DA6B343u ^ (uint)j * 0xD8163841u ^ (uint)k * 0xCB1AB31Fu ^ seed);
        hash = unchecked((hash ^ (hash >> 16)) * 0x7FEB352Du);
        hash = unchecked((hash ^ (hash >> 15)) * 0x846CA68Bu);
        return hash ^ (hash >> 16);
    }

    private bool Crosses(int i, int j, int k)
    {
        double scale = _shape.LakeScaleCells, x = (i + .5) * scale, y = (j + .5) * scale, z = (k + .5) * scale;
        // Half the diagonal of a cell and the way of a place to the sea level.
        return Math.Abs(Math.Sqrt(x * x + y * y + z * z) - _radius) < scale * (.8661 + .25);
    }

    private static double Distance(Lake lake, double x, double y, double z)
    {
        double dx = x - lake.X, dy = y - lake.Y, dz = z - lake.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

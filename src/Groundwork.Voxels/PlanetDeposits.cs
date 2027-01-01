using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

/// <summary>A finite deposit in the ground of a landscape.</summary>
/// <param name="X">Direction from the planet centre through the middle of the deposit, with a length of one.</param>
/// <param name="GroundCells">Height of the ground above it over the sea level, to within a few cells.</param>
/// <param name="DepthCells">Depth of its middle below the ground.</param>
/// <param name="RadiusCells">Half of its width, without the ragged edge.</param>
/// <param name="Cells">Cells of the deposit before the surface cuts it, on average over its ragged edge.</param>
public readonly record struct PlanetDeposit(ushort Material, double X, double Y, double Z, double GroundCells, double DepthCells,
    double RadiusCells, int Cells);

/// <summary>Natural deposits that mining uses up, whatever generator placed them.</summary>
internal interface IPlanetDepositSource
{
    ushort OreMaterial { get; }
    /// <summary>The second deposit, or zero.</summary>
    ushort SeamMaterial { get; }
    /// <summary>The rock that a mined deposit leaves behind.</summary>
    ushort OreHostMaterial { get; }
    /// <summary>Whether a natural material is finite and leaves the host rock behind when it is mined.</summary>
    bool IsDeposit(ushort material);
}

/// <summary>
/// Places of the deposits of generator version 6. A grid gives each of its cells at most one deposit of a kind: a random
/// point of the cell moves along its direction to the ground, and only the cell that holds this place owns it. The deposit
/// is an ellipsoid whose height follows the depth below the exact ground, so it keeps its size on every slope.
/// All steps use binary64 additions, multiplications, divisions and square roots in a fixed order without fused operations.
/// </summary>
internal sealed class PlanetDeposits
{
    internal const double WidestCells = 8;
    // No cell of a deposit is farther from the place on the ground above it.
    private const double Reach = 40;
    private const double Ragged = .25;
    internal const int MostNearby = 16;
    private const int Slots = 1024;

    private readonly PlanetLandscape _landscape;
    private readonly double _radius, _lowest, _highest;
    private readonly int _polarAxis;
    private readonly Kind _ore, _seam;

    internal PlanetDeposits(ulong seed, double radiusCells, PlanetLandscape landscape, PlanetDepositRecipe recipe)
    {
        _landscape = landscape;
        _radius = radiusCells;
        _polarAxis = recipe.PolarAxis;
        _lowest = Math.Min(recipe.Ore.LowestGroundCells, recipe.Seam.LowestGroundCells);
        _highest = recipe.Landscape.Envelope.HighElevation / (double)PlanetDensityField.UnitsPerCell;
        _ore = new(recipe.Ore, Stream(0x4F524536));
        _seam = new(recipe.Seam, Stream(0x5345414D));

        uint Stream(uint stream) => (uint)(PlanetDensityField.Mix(seed ^ ((ulong)stream << 32)) >> 32);
    }

    private sealed class Kind(PlanetDepositShape shape, uint seed)
    {
        internal readonly PlanetDepositShape Shape = shape;
        internal readonly uint Seed = seed;
        // Every entry is a pure function of its grid cell. A lost race only repeats work.
        internal readonly Site?[] Sites = new Site?[Slots];
    }

    // The height is that of the ground above the middle. No material stands for a cell without a deposit.
    internal sealed record Site(int I, int J, int K, ushort Material, double X, double Y, double Z, double Height, double Depth,
        double HalfWidth, double HalfThickness, int Cells)
    {
        /// <summary>Whether a cell belongs to the deposit. The density is that of the natural ground at its lower corner.</summary>
        internal bool Contains(double radius, double x, double y, double z, long density)
        {
            if (density >= 0)
                return false;
            var along = x * X + y * Y + z * Z;
            var middle = radius + Height;
            double dx = x - X * middle, dy = y - Y * middle, dz = z - Z * middle;
            if (along <= 0 || dx * dx + dy * dy + dz * dz >= Reach * Reach)
                return false;
            var across = Across(x, y, z, along) / (HalfWidth * HalfWidth);
            if (across >= 1 + Ragged)
                return false;
            var up = (-density / (double)PlanetDensityField.UnitsPerCell - Depth) / HalfThickness;
            return across + up * up < 1 + Ragged * (Hash((int)x, (int)y, (int)z, Material) * (2d / uint.MaxValue) - 1);
        }

        private double Across(double x, double y, double z, double along)
        {
            double ax = x - X * along, ay = y - Y * along, az = z - Z * along;
            return ax * ax + ay * ay + az * az;
        }

        /// <summary>The part of an X row that can hold cells of the deposit.</summary>
        internal bool TryClip(double x, double y, double z, ref int first, ref int end)
        {
            // The distance from the axis is a parabola along the row.
            var tilt = Y * y + Z * z;
            var bend = 1 - X * X;
            var limit = HalfWidth * HalfWidth * (1 + Ragged) + .01;
            if (bend < 1e-3)
                return true;
            var center = X * tilt / bend;
            var least = y * y + z * z - tilt * tilt - X * X * tilt * tilt / bend;
            if (least >= limit)
                return false;
            var half = Math.Sqrt((limit - least) / bend) + 1;
            first = (int)Math.Max(first, Math.Floor(center - half - x));
            end = (int)Math.Min(end, Math.Ceiling(center + half - x) + 1);
            return first < end;
        }
    }

    [InlineArray(MostNearby)]
    internal struct Nearby
    {
        private Site? _first;
    }

    /// <summary>All deposits that can own a cell of an inclusive box of up to one brick, the ore first.</summary>
    internal int Find(LatticeCoordinate minimum, int edge, Span<Site?> sites)
    {
        double half = edge * .5, x = minimum.X + half, y = minimum.Y + half, z = minimum.Z + half;
        var length = Math.Sqrt(x * x + y * y + z * z);
        var around = half * 1.7321;
        if (length < _radius + _lowest - Reach - around || length > _radius + _highest + around)
            return 0;
        return Find(_seam, Find(_ore, 0, sites), sites);

        int Find(Kind kind, int count, Span<Site?> sites)
        {
            double scale = kind.Shape.ScaleCells, wide = half + Reach;
            int i0 = Cell(x - wide), i1 = Cell(x + wide), j0 = Cell(y - wide), j1 = Cell(y + wide), k0 = Cell(z - wide), k1 = Cell(z + wide);
            var width = kind.Shape.HalfWidth(kind.Shape.MostCells) * 1.12 + around;
            for (var k = k0; k <= k1; k++)
            for (var j = j0; j <= j1; j++)
            for (var i = i0; i <= i1; i++)
            {
                Direction(kind, i, j, k, out var ux, out var uy, out var uz);
                // Most axes pass at a distance. The ground there need not be known.
                var along = x * ux + y * uy + z * uz;
                if (along <= 0 || length * length - along * along >= width * width)
                    continue;
                var site = Read(kind, i, j, k);
                if (site.Material != 0 && Math.Abs(along - _radius - site.Height) < Reach + around)
                    sites[count++] = site;
            }
            return count;

            int Cell(double value) => (int)Math.Floor(value / scale);
        }
    }

    /// <summary>Writes the deposits whose middle is closer than <paramref name="reach"/> to the place on the ground at a vertex, the
    /// nearest first. If there are more than fit, the farthest are left out.</summary>
    internal int FindNear(LatticeCoordinate vertex, double reach, Span<PlanetDeposit> deposits)
    {
        double x = vertex.X, y = vertex.Y, z = vertex.Z;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (length == 0 || deposits.IsEmpty)
            return 0;
        var ground = _radius + Math.Max(0, _landscape.DistantElevation(vertex));
        (x, y, z) = (x / length * ground, y / length * ground, z / length * ground);
        Span<double> distances = stackalloc double[Math.Min(deposits.Length, 64)];
        var count = 0;
        foreach (var kind in (ReadOnlySpan<Kind>)[_ore, _seam])
        {
            double scale = kind.Shape.ScaleCells;
            int i0 = Cell(x - reach), i1 = Cell(x + reach), j0 = Cell(y - reach), j1 = Cell(y + reach), k0 = Cell(z - reach), k1 = Cell(z + reach);
            for (var k = k0; k <= k1; k++)
            for (var j = j0; j <= j1; j++)
            for (var i = i0; i <= i1; i++)
            {
                // Most cells of a wide box lie far above or below the ground.
                double cx = (i + .5) * scale, cy = (j + .5) * scale, cz = (k + .5) * scale;
                var middle = Math.Sqrt(cx * cx + cy * cy + cz * cz);
                if (middle < _radius + _lowest - scale * .8661 || middle > _radius + _highest + scale * .8661)
                    continue;
                var site = Read(kind, i, j, k);
                if (site.Material == 0)
                    continue;
                var at = _radius + site.Height;
                double dx = x - site.X * at, dy = y - site.Y * at, dz = z - site.Z * at;
                var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (distance >= reach || count == distances.Length && distance >= distances[^1])
                    continue;
                var to = count == distances.Length ? count - 1 : count++;
                for (; to > 0 && distances[to - 1] > distance; to--)
                    (distances[to], deposits[to]) = (distances[to - 1], deposits[to - 1]);
                distances[to] = distance;
                deposits[to] = new(site.Material, site.X, site.Y, site.Z, site.Height, site.Depth, site.HalfWidth, site.Cells);
            }

            int Cell(double value) => (int)Math.Floor(value / scale);
        }
        return count;
    }

    /// <summary>The deposit of a cell, or zero. The nearby ones come from <see cref="Find"/>.</summary>
    internal ushort Material(ReadOnlySpan<Site?> sites, LatticeCoordinate cell, long density)
    {
        foreach (var site in sites)
            if (site!.Contains(_radius, cell.X, cell.Y, cell.Z, density))
                return site.Material;
        return 0;
    }

    private static void Direction(Kind kind, int i, int j, int k, out double x, out double y, out double z)
    {
        const double part = 1d / (1 << 16);
        double scale = kind.Shape.ScaleCells;
        x = (i + (Hash(i, j, k, kind.Seed + 1) >> 16) * part) * scale;
        y = (j + (Hash(i, j, k, kind.Seed + 2) >> 16) * part) * scale;
        z = (k + (Hash(i, j, k, kind.Seed + 3) >> 16) * part) * scale;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (length == 0)
            (y, length) = (1, 1);
        (x, y, z) = (x / length, y / length, z / length);
    }

    private Site Read(Kind kind, int i, int j, int k)
    {
        ref var slot = ref kind.Sites[Hash(i, j, k, kind.Seed) & (Slots - 1)];
        var site = Volatile.Read(ref slot);
        if (site is not null && site.I == i && site.J == j && site.K == k)
            return site;
        site = Create(kind, i, j, k);
        Volatile.Write(ref slot, site);
        return site;
    }

    private Site Create(Kind kind, int i, int j, int k)
    {
        var none = new Site(i, j, k, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var shape = kind.Shape;
        var chance = Part(4);
        if (chance * 1000 >= Math.Max(shape.LowlandPermille, shape.HighlandPermille))
            return none;
        Direction(kind, i, j, k, out var x, out var y, out var z);
        var vertex = new LatticeCoordinate((long)Math.Round(x * _radius), (long)Math.Round(y * _radius), (long)Math.Round(z * _radius));
        double height = _landscape.Sample(vertex).Height, at = _radius + height;
        if (height < shape.LowestGroundCells || Cell(x * at) != i || Cell(y * at) != j || Cell(z * at) != k)
            return none;
        var high = Math.Min(1, (height - shape.LowestGroundCells) / (shape.HighlandCells - shape.LowestGroundCells));
        var pole = _polarAxis switch { 0 => x, 1 => y, _ => z };
        var part = (shape.LowlandPermille + (shape.HighlandPermille - shape.LowlandPermille) * high) *
            (1 - (1 - shape.PolarPermille / 1000d) * (pole * pole));
        Span<PlanetLake> lakes = stackalloc PlanetLake[1];
        if (chance * 1000 >= part || _landscape.FindLakes(vertex, 0, lakes) != 0)
            return none;
        var cells = shape.FewestCells + (int)(Part(5) * (shape.MostCells - shape.FewestCells + 1));
        var depth = shape.LeastDepthCells + Part(6) * (shape.GreatestDepthCells - shape.LeastDepthCells);
        return new(i, j, k, shape.Material, x, y, z, height, depth, shape.HalfWidth(cells), shape.ThicknessCells * .5, cells);

        double Part(uint use) => Hash(i, j, k, kind.Seed + use) * (1d / (1L << 32));
        int Cell(double value) => (int)Math.Floor(value / shape.ScaleCells);
    }

    private static uint Hash(int i, int j, int k, uint seed)
    {
        var hash = unchecked((uint)i * 0x8DA6B343u ^ (uint)j * 0xD8163841u ^ (uint)k * 0xCB1AB31Fu ^ seed * 0x9E3779B9u);
        hash = unchecked((hash ^ (hash >> 16)) * 0x7FEB352Du);
        hash = unchecked((hash ^ (hash >> 15)) * 0x846CA68Bu);
        return hash ^ (hash >> 16);
    }
}

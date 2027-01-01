namespace Groundwork.Voxels;

internal sealed partial class PlanetLandscape
{
    private const int MassifSlots = 4096;
    // A massif keeps its full height up to this part of its radius. Further out it sinks into the plain with all its relief.
    // Valleys open there first and ridges run out last, so its foot follows its own shape and not the circle of its map.
    private const float WholePart = .2f, SpurPart = .4f;
    // Height of the slopes of fallen rock at the foot, as a part of the mountain height.
    private const float ScreePart = .08f;
    // The lowest massifs reach this part of the height of their map.
    private const float LowestMassif = .75f;
    // Ground this far up a massif, as a part of the mountain height, counts as mountain and no longer as its foot.
    private const float FootPart = 1f / 8;
    private const float LeastInland = .2f;
    private const double MassifShift = .25;

    private readonly PlanetReliefMap[] _reliefs;
    private readonly uint _massifSeed;
    private readonly double _widestRelief, _massifBlock;
    // Pure functions of their grid cells, like the lakes.
    private readonly Massif?[] _massifs;
    private readonly Block?[] _blocks;

    // Middle on the sphere of the sea level, and the two axes of its map along the ground. Without a map the cell has no massif.
    private sealed record Massif(int I, int J, int K, PlanetReliefMap? Map, double X, double Y, double Z,
        double Ax, double Ay, double Az, double Bx, double By, double Bz, float Height);

    // The massifs that touch a small cube, so that a control point asks for them once.
    private sealed record Block(int I, int J, int K, Massif[] Massifs);

    // Height of the highest massif at a place on the sphere of the sea level. Where two meet, they leave a valley.
    // The coast, from 0 at the sea to 1 and more inland, lets them end in the same way as their edge.
    // The way into the nearest massif, from 0 at its edge to 1 in the middle, changes slowly, unlike its height.
    private float Massifs(double x, double y, double z, float coast, ref Cells cells, out float near)
    {
        near = 0;
        float foot = _shape.MountainHeightCells * ScreePart, highest = -foot, spur = -1;
        foreach (var massif in ReadBlock(Grid(x, _massifBlock), Grid(y, _massifBlock), Grid(z, _massifBlock)).Massifs)
        {
            double dx = x - massif.X, dy = y - massif.Y, dz = z - massif.Z;
            var part = (float)(Math.Sqrt(dx * dx + dy * dy + dz * dz) / massif.Map!.RadiusCells);
            if (part >= 1)
                continue;
            near = Math.Max(near, 1 - part);
            var height = massif.Height * massif.Map.Sample(dx * massif.Ax + dy * massif.Ay + dz * massif.Az, dx * massif.Bx + dy * massif.By + dz * massif.Bz);
            // Ridges reach further out than the ground between them, or a high map would end in a smooth ramp.
            var whole = Math.Min((1 - part) * (1 / (1 - WholePart)), coast);
            if (whole < 1)
            {
                if (spur < 0)
                    spur = Spurs(x, y, z, ref cells);
                whole += (spur - .35f) * SpurPart * Smooth(Math.Min(1, (1 - whole) * 3)) * Math.Min(1, whole * 4);
                whole = Math.Clamp(whole, 0, 1);
                height -= _shape.MountainHeightCells * (1 - whole);
                // A map that is high at its edge would still end in a step, as the fallen rock starts below the plain.
                if (height > -foot)
                    height = (height + foot) * Math.Min(1, (1 - part) * 12) - foot;
            }
            highest = Math.Max(highest, height);
        }
        // Fallen rock rounds the foot: the slope eases out below this height instead of ending in a fold.
        if (highest < foot)
            highest = (highest + foot) * (highest + foot) / (4 * foot);
        return highest * Math.Min(1, coast * 6);
    }

    // Two octaves of the ridged noise. More of them would make the edge steeper than the mountain.
    private float Spurs(double x, double y, double z, ref Cells cells)
    {
        var frequency = 1d / _shape.RidgeScaleCells;
        var wide = 1 - Math.Min(1, 1.6f * Math.Abs(Noise(x * frequency, y * frequency, z * frequency, _ridges, ref cells[Cells.Ridges])));
        frequency *= 2.11;
        var narrow = 1 - Math.Min(1, 1.6f * Math.Abs(Noise(x * frequency, y * frequency, z * frequency, _ridges + 7919, ref cells[Cells.Ridges + 1])));
        return .7f * wide * wide + .3f * narrow * narrow;
    }

    private static int Grid(double value, double scale) => (int)Math.Floor(value / scale);

    private Block ReadBlock(int i, int j, int k)
    {
        ref var slot = ref _blocks[MixSeed(i, j, k, _massifSeed) & (MassifSlots - 1)];
        var block = Volatile.Read(ref slot);
        if (block is not null && block.I == i && block.J == j && block.K == k)
            return block;
        double middle = _massifBlock * .5, x = i * _massifBlock + middle, y = j * _massifBlock + middle, z = k * _massifBlock + middle;
        double scale = _shape.ReliefScaleCells, near = _widestRelief + _massifBlock * .8661, wide = near + scale * MassifShift;
        var found = new List<Massif>();
        for (var c = Grid(z - wide, scale); c <= Grid(z + wide, scale); c++)
        for (var b = Grid(y - wide, scale); b <= Grid(y + wide, scale); b++)
        for (var a = Grid(x - wide, scale); a <= Grid(x + wide, scale); a++)
        {
            var massif = ReadMassif(a, b, c);
            double dx = x - massif.X, dy = y - massif.Y, dz = z - massif.Z;
            if (massif.Map is not null && dx * dx + dy * dy + dz * dz < near * near)
                found.Add(massif);
        }
        block = new(i, j, k, [.. found]);
        Volatile.Write(ref slot, block);
        return block;
    }

    private Massif ReadMassif(int i, int j, int k)
    {
        ref var slot = ref _massifs[MixSeed(i, j, k, _massifSeed) & (MassifSlots - 1)];
        var massif = Volatile.Read(ref slot);
        if (massif is not null && massif.I == i && massif.J == j && massif.K == k)
            return massif;
        massif = CreateMassif(i, j, k);
        Volatile.Write(ref slot, massif);
        return massif;
    }

    // At most one massif for each cell that the sphere of the sea level crosses, and only where the ranges of the planet lie.
    private Massif CreateMassif(int i, int j, int k)
    {
        var none = new Massif(i, j, k, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        double scale = _shape.ReliefScaleCells;
        double x = (i + Part(1)) * scale, y = (j + Part(2)) * scale, z = (k + Part(3)) * scale;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (Math.Abs(length - _radius) > scale * MassifShift)
            return none;
        (x, y, z) = (x / length * _radius, y / length * _radius, z / length * _radius);
        ref var cells = ref ThreadCells();
        Bend(x, y, z, ref cells, out var px, out var py, out var pz);
        // A narrow strip of land would turn a massif into a wall.
        if ((Continents(px, py, pz, ref cells) - _shore) * _inlandScale < LeastInland || Ranges(px, py, pz, ref cells) <= _rangeStart)
            return none;

        var map = _reliefs[Draw(4) % (uint)_reliefs.Length];
        // A turn without sine and cosine, whose bits may differ between platforms: a point inside a ring around the origin.
        double c = 1, s = 0;
        for (uint attempt = 0; attempt < 8; attempt++)
        {
            double a = 2 * Part(16 + 2 * attempt) - 1, b = 2 * Part(17 + 2 * attempt) - 1, size = a * a + b * b;
            if (size is < .0625 or > 1)
                continue;
            size = Math.Sqrt(size);
            (c, s) = (a / size, b / size);
            break;
        }
        var mirror = (Draw(5) & 1) == 0 ? 1 : -1;
        var (ax, ay, az, bx, by, bz) = Along(x, y, z);
        return new(i, j, k, map, x, y, z, c * ax + s * bx, c * ay + s * by, c * az + s * bz,
            mirror * (c * bx - s * ax), mirror * (c * by - s * ay), mirror * (c * bz - s * az),
            _shape.MountainHeightCells * (LowestMassif + (1 - LowestMassif) * (float)Part(6)));

        uint Draw(uint use) => MixSeed(i, j, k, unchecked(_massifSeed + use * 0x9E3779B9u));
        double Part(uint use) => (Draw(use) >> 16) * (1d / (1 << 16));
    }
}

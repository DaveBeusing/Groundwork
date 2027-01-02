using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Voxels;

/// <summary>Large forms of the ground at one direction from the planet centre, in cells above the sea level.</summary>
/// <param name="Height">Height without the fine detail. Negative below the sea level.</param>
/// <param name="Mountain">Part of the height that belongs to mountains.</param>
/// <param name="Inland">0 at the coast and over the sea, 1 deep inside a continent.</param>
public readonly record struct PlanetLandscapeSample(float Height, float Mountain, float Inland);

/// <summary>
/// Elevation of generator version 5. The large forms depend only on the direction from the planet centre, so a ray from
/// the centre meets the ground once. They are evaluated at control points every eight cells of the canonical lattice and
/// joined by a uniform cubic B-spline. All its weights are positive, so the control points around a box bound the ground
/// in it. Every step uses IEEE 754 binary32 or binary64 additions, multiplications, divisions and square roots in a fixed
/// order, without fused operations, so scalar and vector code give the same bits.
/// </summary>
internal sealed partial class PlanetLandscape
{
    internal const int Spacing = 8;
    private const int TileEdge = PlanetDescriptor.BrickEdge / Spacing;
    private const int TileNodes = TileEdge * TileEdge * TileEdge;
    internal const int TileSlots = 2048;
    private const int CalibrationEdge = 24;
    // One radius limit keeps every grid index of the direction noise inside Int32.
    private const double MaximumRadiusCells = 1 << 24;
    private const int CoarseDetail = 28, FineDetail = 11;
    private const float CoarseShare = .7f, FineShare = .3f;

    private readonly PlanetLandscapeShape _shape;
    private readonly PlanetGroundShapes? _ground;
    private readonly double _radius;
    private readonly uint _continents, _bends, _ranges, _ridges, _hills, _coarse, _fine, _rivers, _gullies;
    private readonly float _ledge, _inverseLedge, _ledgeShare;
    private readonly float _inverseFoot, _shore, _inlandScale, _basinScale, _rangeStart, _rangeScale;
    // Immutable tiles of pure function values. A lost race only repeats work.
    private readonly Tile?[] _tiles = new Tile?[TileSlots];

    internal PlanetLandscape(ulong seed, double radiusCells, PlanetLandscapeShape shape, PlanetGroundShapes? ground = null)
    {
        if (!(radiusCells <= MaximumRadiusCells))
            throw new ArgumentOutOfRangeException(nameof(radiusCells), "The landscape generator supports up to 16,777,216 cells.");
        _shape = shape;
        _ground = ground;
        _radius = radiusCells;
        _continents = Stream(0x434F4E54);
        _bends = Stream(0x42454E44);
        _ranges = Stream(0x52414E47);
        _ridges = Stream(0x52494447);
        _hills = Stream(0x48494C4C);
        _coarse = Stream(0x44455431);
        _fine = Stream(0x44455432);
        _rivers = Stream(0x52495645);
        _lakeSeed = Stream(0x4C414B45);
        _gullies = Stream(0x47554C4C);
        _massifSeed = Stream(0x4D415353);
        _inverseFoot = shape.MountainHeightCells == 0 ? 0 : 1 / (shape.MountainHeightCells * FootPart);
        _reliefs = [.. shape.Reliefs];
        _widestRelief = _reliefs.Length == 0 ? 0 : _reliefs.Max(map => map.RadiusCells);
        _massifBlock = Math.Max(128, shape.ReliefScaleCells * .125);
        _massifs = new Massif?[_reliefs.Length == 0 ? 0 : MassifSlots];
        _blocks = new Block?[_reliefs.Length == 0 ? 0 : MassifSlots];
        // Without mountain ground there is no rock to form ledges.
        _ledge = shape.DetailHeightCells == 0 ? 0 : shape.LedgeHeightCells;
        _inverseLedge = _ledge == 0 ? 0 : 1f / _ledge;
        _ledgeShare = shape.DetailHeightCells == 0 ? 0 : 2f / shape.DetailHeightCells;

        // Noise alone would give some seeds a dry planet and others a single sea. Fixed directions, weighted by the
        // area they stand for, set the shoreline and the edge of the ranges for this seed. Weights are integers, so
        // equal values cannot make the result depend on the sort.
        const int count = 6 * CalibrationEdge * CalibrationEdge;
        var values = new float[count];
        var ranges = new float[count];
        var weights = new long[count];
        ref var cells = ref ThreadCells();
        for (int face = 0, next = 0; face < 6; face++)
        for (var v = 0; v < CalibrationEdge; v++)
        for (var u = 0; u < CalibrationEdge; u++, next++)
        {
            double a = (2 * u + 1 - CalibrationEdge) / (double)CalibrationEdge, b = (2 * v + 1 - CalibrationEdge) / (double)CalibrationEdge;
            var side = (face & 1) == 0 ? 1d : -1d;
            var (x, y, z) = (face >> 1) switch { 0 => (side, a, b), 1 => (a, side, b), _ => (a, b, side) };
            var length = Math.Sqrt(x * x + y * y + z * z);
            weights[next] = (long)(1_000_000 / (length * length * length));
            Bend(x / length * _radius, y / length * _radius, z / length * _radius, ref cells, out var px, out var py, out var pz);
            values[next] = Continents(px, py, pz, ref cells);
            ranges[next] = Ranges(px, py, pz, ref cells);
        }
        var order = Order(values);
        _shore = shape.SeaPermille == 0 ? values[order[0]] - .05f : Quantile(values, order, shape.SeaPermille / 1000d, _ => true);
        _basinScale = 1 / Math.Max(.02f, _shore - values[order[0]]);
        _inlandScale = 1 / Math.Max(.02f, values[order[^1]] - _shore);
        var land = Order(ranges);
        _rangeStart = shape.MountainPermille == 0 ? 2 : Quantile(ranges, land, 1 - shape.MountainPermille / 1000d, i => values[i] > _shore);
        _rangeScale = 1 / .22f;

        uint Stream(uint stream) => (uint)(PlanetDensityField.Mix(seed ^ ((ulong)stream << 32)) >> 32);

        static int[] Order(float[] keys)
        {
            var sorted = (float[])keys.Clone();
            var result = Enumerable.Range(0, keys.Length).ToArray();
            Array.Sort(sorted, result);
            return result;
        }

        float Quantile(float[] keys, int[] sorted, double share, Func<int, bool> include)
        {
            var total = 0L;
            foreach (var index in sorted)
                total += include(index) ? weights[index] : 0;
            var wanted = (long)(total * share);
            var sum = 0L;
            foreach (var index in sorted)
            {
                sum += include(index) ? weights[index] : 0;
                if (sum >= wanted && include(index))
                    return keys[index];
            }
            return keys[sorted[^1]];
        }
    }

    /// <summary>The large forms at a vertex, straight from the noise. The ground differs from it by the spline and the detail.</summary>
    internal PlanetLandscapeSample Sample(LatticeCoordinate vertex)
    {
        Evaluate(vertex.X, vertex.Y, vertex.Z, out var height, out var mountain, out var inland, out _);
        return new(height, mountain, inland);
    }

    // Costs one control point instead of the 64 around a vertex. For drawing from a distance.
    internal double DistantElevation(LatticeCoordinate vertex)
    {
        Evaluate(vertex.X, vertex.Y, vertex.Z, out var height, out _, out _, out var rough);
        var detail = rough * Detail(vertex);
        return _ledge == 0 ? height + (double)detail : Step(height + detail, rough, Dip(vertex.X, vertex.Y, vertex.Z));
    }

    /// <summary>Elevation in density units, the same bits as in <see cref="Brick"/>.</summary>
    internal long Elevation(LatticeCoordinate vertex)
    {
        var (x, tx) = Node(vertex.X);
        var (y, ty) = Node(vertex.Y);
        var (z, tz) = Node(vertex.Z);
        Span<float> nodes = stackalloc float[2 * 4 * 4 * 4];
        CopyNodes(x - 1, y - 1, z - 1, 4, 4, 4, nodes);
        var (x0, x1, x2, x3) = Weights(tx);
        var (y0, y1, y2, y3) = Weights(ty);
        var (z0, z1, z2, z3) = Weights(tz);
        Span<float> result = stackalloc float[2];
        Span<float> line = stackalloc float[4];
        for (var channel = 0; channel < 2; channel++)
        {
            var part = nodes.Slice(channel * 64, 64);
            for (var i = 0; i < 4; i++)
                line[i] = Blend(Column(part, i), Column(part, i + 4), Column(part, i + 8), Column(part, i + 12), y0, y1, y2, y3);
            result[channel] = Blend(line[0], line[1], line[2], line[3], x0, x1, x2, x3);
        }
        var ground = result[0] + result[1] * Detail(vertex);
        if (_ledge != 0)
            ground = Step(ground, result[1], Dip(vertex.X, vertex.Y, vertex.Z));
        return (long)MathF.Round(ground * PlanetDensityField.UnitsPerCell, MidpointRounding.ToEven);

        float Column(ReadOnlySpan<float> part, int i) => Blend(part[i], part[i + 16], part[i + 32], part[i + 48], z0, z1, z2, z3);
    }

    /// <summary>Bounds of the elevation in an inclusive box in density units, or false if the box needs too many control points.</summary>
    internal bool TryBound(LatticeCoordinate minimum, LatticeCoordinate maximum, out long low, out long high)
    {
        low = high = 0;
        long x0 = Node(minimum.X).Index - 1, y0 = Node(minimum.Y).Index - 1, z0 = Node(minimum.Z).Index - 1;
        // A vertex on a control plane gives the plane after the next one no weight.
        long nx = Node(maximum.X - 1).Index + 3 - x0, ny = Node(maximum.Y - 1).Index + 3 - y0, nz = Node(maximum.Z - 1).Index + 3 - z0;
        if (nx > 8 || ny > 8 || nz > 8)
            return false;
        var count = (int)(nx * ny * nz);
        Span<float> nodes = stackalloc float[2 * 512];
        CopyNodes(x0, y0, z0, (int)nx, (int)ny, (int)nz, nodes);
        // At least three control points per axis, so the last eight may overlap the ones before.
        ref var first = ref MemoryMarshal.GetReference(nodes);
        var least = Vector256.LoadUnsafe(ref first);
        var (most, roughest) = (least, Vector256<float>.Zero);
        for (var index = 0; index < count; index += 8)
        {
            var at = (nuint)Math.Min(index, count - 8);
            var heights = Vector256.LoadUnsafe(ref first, at);
            (least, most) = (Vector256.Min(least, heights), Vector256.Max(most, heights));
            roughest = Vector256.Max(roughest, Vector256.LoadUnsafe(ref first, (nuint)count + at));
        }
        float lowest = least[0], highest = most[0], rough = roughest[0];
        for (var lane = 1; lane < 8; lane++)
            (lowest, highest, rough) = (Math.Min(lowest, least[lane]), Math.Max(highest, most[lane]), Math.Max(rough, roughest[lane]));
        // Two units cover the rounding of the spline, which is far below one unit for the heights a recipe allows.
        rough += _ledge * LedgeReach * Math.Clamp(rough * _ledgeShare - .8f, 0, 1);
        low = (long)MathF.Floor((lowest - rough) * PlanetDensityField.UnitsPerCell) - 2;
        high = (long)MathF.Ceiling((highest + rough) * PlanetDensityField.UnitsPerCell) + 2;
        return true;
    }

    private static (long Index, int Remainder) Node(long axis) => (axis >> 3, (int)(axis & (Spacing - 1)));

    // Uniform cubic B-spline. The four weights are positive and sum to one except for rounding.
    private static (float, float, float, float) Weights(int remainder)
    {
        var t = remainder / (float)Spacing;
        var s = 1 - t;
        return (s * s * s / 6, (4 - 6 * t * t + 3 * t * t * t) / 6, (4 - 6 * s * s + 3 * s * s * s) / 6, t * t * t / 6);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Blend(float a, float b, float c, float d, float wa, float wb, float wc, float wd) =>
        a * wa + b * wb + (c * wc + d * wd);

    // Heights first, then roughness, X fastest.
    private void CopyNodes(long x, long y, long z, int nx, int ny, int nz, Span<float> nodes)
    {
        var count = nx * ny * nz;
        for (var k = 0; k < nz;)
        {
            var (tz, lz) = (z + k >> 2, (int)(z + k & 3));
            var ez = Math.Min(nz - k, TileEdge - lz);
            for (var j = 0; j < ny;)
            {
                var (ty, ly) = (y + j >> 2, (int)(y + j & 3));
                var ey = Math.Min(ny - j, TileEdge - ly);
                for (var i = 0; i < nx;)
                {
                    var (tx, lx) = (x + i >> 2, (int)(x + i & 3));
                    var ex = Math.Min(nx - i, TileEdge - lx);
                    var values = Read(tx, ty, tz).Values;
                    for (var c = 0; c < ez; c++)
                    for (var b = 0; b < ey; b++)
                    {
                        var from = lx + TileEdge * (ly + b + TileEdge * (lz + c));
                        var to = i + nx * (j + b + ny * (k + c));
                        for (var a = 0; a < ex; a++)
                        {
                            nodes[to + a] = values[from + a];
                            nodes[count + to + a] = values[TileNodes + from + a];
                        }
                    }
                    i += ex;
                }
                j += ey;
            }
            k += ez;
        }
    }

    // Any 16 x 16 x 8 tiles side by side have slots of their own. One vertex reads up to eight tiles, and if two of them
    // shared a slot, they would replace each other for every single vertex.
    internal static int TileSlot(long x, long y, long z) => (int)(x & 15 | (y & 15) << 4 | (z & 7) << 8);

    private Tile Read(long x, long y, long z)
    {
        ref var slot = ref _tiles[TileSlot(x, y, z)];
        var tile = Volatile.Read(ref slot);
        if (tile is not null && tile.X == x && tile.Y == y && tile.Z == z)
            return tile;
        tile = Create(x, y, z);
        Volatile.Write(ref slot, tile);
        return tile;
    }

    private Tile Create(long x, long y, long z)
    {
        var values = new float[2 * TileNodes];
        Nearest nearest = default;
        ReadOnlySpan<Lake?> lakes = _shape.LakeScaleCells == 0 ? [] : nearest[..Nearby(x, y, z, nearest)];
        ref var cells = ref ThreadCells();
        for (var index = 0; index < TileNodes; index++)
        {
            Evaluate((x * TileEdge + index % TileEdge) * (double)Spacing, (y * TileEdge + index / TileEdge % TileEdge) * (double)Spacing,
                (z * TileEdge + index / (TileEdge * TileEdge)) * (double)Spacing, lakes, ref cells, out values[index], out _, out _, out values[TileNodes + index]);
        }
        return new(x, y, z, values);
    }

    private sealed record Tile(long X, long Y, long Z, float[] Values);

    private void Evaluate(double x, double y, double z, out float height, out float mountain, out float inland, out float rough)
    {
        Nearest nearest = default;
        ref var cells = ref ThreadCells();
        Evaluate(x, y, z, _shape.LakeScaleCells == 0 ? [] : nearest[..Nearby(x, y, z, 0, nearest)], ref cells, out height, out mountain, out inland, out rough);
    }

    // The lakes must hold each one whose rim covers the direction. More do no harm.
    private void Evaluate(double x, double y, double z, ReadOnlySpan<Lake?> lakes, ref Cells cells, out float height, out float mountain,
        out float inland, out float rough)
    {
        var length = Math.Sqrt(x * x + y * y + z * z);
        // The centre has no direction. It is deep inside the solid core, so any fixed one will do.
        if (length == 0)
            (y, length) = (1, 1);
        Raise(x, y, z, length, ref cells, out height, out mountain, out inland, out rough);
        if (!lakes.IsEmpty)
            Fill(lakes, x / length * _radius, y / length * _radius, z / length * _radius, ref cells[Cells.Shores], ref height, ref rough);
        _ground?.Apply(x / length * _radius, y / length * _radius, z / length * _radius, ref height, ref rough);
    }

    // Height of the ground without lakes.
    private float Ground(double x, double y, double z)
    {
        ref var cells = ref ThreadCells();
        Raise(x, y, z, Math.Sqrt(x * x + y * y + z * z), ref cells, out var height, out _, out _, out _);
        return height;
    }

    private void Raise(double x, double y, double z, double length, ref Cells cells, out float height, out float mountain, out float inland,
        out float rough)
    {
        Bend(x / length * _radius, y / length * _radius, z / length * _radius, ref cells, out var px, out var py, out var pz);
        var level = Continents(px, py, pz, ref cells) - _shore;
        inland = Math.Clamp(level * _inlandScale, 0, 1);
        var basin = Math.Clamp(-level * _basinScale, 0, 1);
        // Shallow shelves in front of the coast, then the slope into the basin.
        var ground = level < 0
            ? -_shape.SeaDepthCells * Smooth(Math.Min(1, basin * 1.6f))
            : _shape.PlainHeightCells * (inland * (2 - inland));

        // Hills fade out at the shore, so that beaches stay wide. Low hills behind it leave ponds at sea level.
        var hills = Fractal(px, py, pz, _shape.HillScaleCells, 3, _hills, ref cells[Cells.Hills]);
        ground += _shape.HillHeightCells * hills * Smooth(Math.Min(1, (inland + basin) * 8));

        mountain = 0;
        float range = 0, source;
        if (_reliefs.Length != 0)
        {
            source = 0;
            if (level > 0 && _shape.MountainHeightCells != 0)
            {
                mountain = Massifs(x / length * _radius, y / length * _radius, z / length * _radius, inland * 1.6f, ref cells, out var near);
                // Rivers begin in front of a massif. At a slope they would end in a wall.
                source = Math.Min(1, near * 5);
            }
            range = Smooth(Math.Min(1, mountain * _inverseFoot));
        }
        else
            source = range = level <= 0 ? 0 :
                Smooth(Math.Clamp((Ranges(px, py, pz, ref cells) - _rangeStart) * _rangeScale, 0, 1)) * Smooth(Math.Min(1, inland * 6));
        if (range > 0 && _reliefs.Length == 0)
            mountain = _shape.GullyDepthCells == 0
                ? _shape.MountainHeightCells * range * (.2f * range + .8f * Ridges(px, py, pz, ref cells))
                : Erode(px, py, pz, range, ref cells);
        height = ground + mountain;
        if (_shape.RiverScaleCells != 0 && height > -_shape.RiverDepthCells)
            height = Carve(px, py, pz, x / length, y / length, z / length, height, inland, source, ref cells);
        rough = _shape.DetailHeightCells * (.25f + .75f * range) * Math.Clamp(Math.Abs(height) * .125f, .15f, 1);
    }

    // Rivers follow the places where a smooth noise is zero. Such a line never ends, so a river runs on until it meets the
    // sea or the high ground, where its bed rises out of the water. All of them lie at the sea level. The slope of the
    // noise along the ground turns its value into a distance. Where the slope is small, the river widens into a lake.
    private float Carve(double x, double y, double z, double ux, double uy, double uz, float height, float inland, float range,
        ref Cells cells)
    {
        // 0 at the mouth, 1 at the source.
        var up = Math.Min(1, Smooth(Math.Clamp((inland - .1f) * (1 / .8f), 0, 1)) + 1.5f * range);
        var strength = 1 - Smooth(Math.Max(0, up - .8f) * 5);
        if (!(strength > 0))
            return height;
        var half = _shape.RiverWidthCells * .5f * (1 - .75f * up);
        var reach = half * 4 + 48;
        var frequency = 1d / _shape.RiverScaleCells;
        const double winding = 4.1;
        const float windingShare = .16f;
        const float steepest = 3, flattest = .35f;
        var value = Slope(x * frequency, y * frequency, z * frequency, _rivers, ref cells[Cells.Rivers], out var gx, out var gy, out var gz);
        // Both noises stay within one, so a high value cannot come back close enough to zero.
        if (Math.Abs(value) >= windingShare + reach * steepest * (float)frequency)
            return height;
        value += windingShare * Slope(x * frequency * winding, y * frequency * winding, z * frequency * winding, _rivers + 7919,
            ref cells[Cells.Rivers + 1], out var wx, out var wy, out var wz);
        const float inner = windingShare * (float)winding;
        gx += inner * wx;
        gy += inner * wy;
        gz += inner * wz;
        float rx = (float)ux, ry = (float)uy, rz = (float)uz;
        var radial = gx * rx + gy * ry + gz * rz;
        gx -= radial * rx;
        gy -= radial * ry;
        gz -= radial * rz;
        var slope = Math.Clamp(MathF.Sqrt(gx * gx + gy * gy + gz * gz), flattest, steepest) * (float)frequency;
        var distance = Math.Abs(value) / slope;
        if (distance >= reach)
            return height;
        float carved;
        if (distance < half)
        {
            var across = distance / half;
            carved = -_shape.RiverDepthCells * (1 - .5f * up) * (1 - across * across);
        }
        else
        {
            var bank = (distance - half) / (reach - half);
            carved = height * (.3f * bank + .7f * Smooth(bank));
        }
        return height + (Math.Min(height, carved) - height) * strength;
    }

    // Bends the noise space, so that coasts and ranges do not follow the noise grid.
    private void Bend(double x, double y, double z, ref Cells cells, out double px, out double py, out double pz)
    {
        var scale = 1d / _shape.ContinentScaleCells;
        double reach = _shape.ContinentScaleCells * .2;
        // The three noises differ only in their gradients.
        var place = new Place(x * scale * 1.7, y * scale * 1.7, z * scale * 1.7);
        var weight = place.Weight;
        px = x + reach * Noise(place, weight, _bends, ref cells[Cells.Bends]);
        py = y + reach * Noise(place, weight, _bends + 101, ref cells[Cells.Bends + 1]);
        pz = z + reach * Noise(place, weight, _bends + 202, ref cells[Cells.Bends + 2]);
    }

    private float Continents(double x, double y, double z, ref Cells cells) =>
        Fractal(x, y, z, _shape.ContinentScaleCells, 4, _continents, ref cells[Cells.Continents]);

    private float Ranges(double x, double y, double z, ref Cells cells) =>
        Fractal(x, y, z, _shape.RangeScaleCells, 2, _ranges, ref cells[Cells.Ranges]);

    private static float Fractal(double x, double y, double z, int scaleCells, int octaves, uint seed, ref Cell cells)
    {
        var frequency = 1d / scaleCells;
        float sum = 0, weight = 1, total = 0;
        for (var octave = 0; octave < octaves; octave++)
        {
            sum += weight * Noise(x * frequency, y * frequency, z * frequency, seed + (uint)octave * 7919, ref Unsafe.Add(ref cells, octave));
            total += weight;
            weight *= .5f;
            frequency *= 2.03;
        }
        return sum / total;
    }

    // Ridged noise. A lower octave opens the way for the next one, so valleys stay smooth and crests get rough.
    private float Ridges(double x, double y, double z, ref Cells cells)
    {
        var frequency = 1d / _shape.RidgeScaleCells;
        float sum = 0, weight = .54f, gate = 1;
        for (var octave = 0; octave < 4; octave++)
        {
            var ridge = 1 - Math.Min(1, 1.6f * Math.Abs(Noise(x * frequency, y * frequency, z * frequency, _ridges + (uint)octave * 7919, ref cells[Cells.Ridges + octave])));
            ridge *= ridge;
            sum += weight * ridge * gate;
            gate = Math.Min(1, ridge * 1.8f);
            weight *= .5f;
            frequency *= 2.11;
        }
        // The weights add up to 1.0125, so the highest crests are cut by at most that.
        return Math.Min(1, sum);
    }

    // Flat ledges between steep steps, as layers of hard and soft rock leave them. The step between two ledges keeps the mean
    // height, so the mountains stay as high as without it.
    private const float LedgeStrength = .55f, LedgeReach = LedgeStrength * .0963f;

    // The layers lean a little against the horizon, by this rise per cell along each axis. Along a ray from the centre the
    // ground moves by less than a tenth of the way, so the ray still meets it once.
    private const double DipX = .071, DipY = -.053, DipZ = .060;

    // Height of the layers at a vertex in layers, without the whole ones.
    private float Dip(long x, long y, long z)
    {
        var dip = (x * DipX + y * DipY + z * DipZ) * _inverseLedge;
        return (float)(dip - Math.Floor(dip));
    }

    private float Step(float height, float rough, float dip)
    {
        var layer = height * _inverseLedge + dip;
        var t = layer - MathF.Floor(layer);
        // No ledges on plains, all of them where at least nine tenths of the ground is mountain.
        var share = Math.Clamp(rough * _ledgeShare - .8f, 0, 1);
        return height - LedgeStrength * _ledge * share * (t * (1 - t) * (1 - 2 * t));
    }

    // Mountains with channels that run down their slopes. The two widest ridges give the direction of the slope.
    private float Erode(double x, double y, double z, float range, ref Cells cells)
    {
        var frequency = 1d / _shape.RidgeScaleCells;
        float sum = 0, weight = .54f, gate = 1, crest = 0;
        float gx = 0, gy = 0, gz = 0;
        for (var octave = 0; octave < 4; octave++)
        {
            var seed = _ridges + (uint)octave * 7919;
            float fold;
            if (octave >= 2)
                fold = 1 - Math.Min(1, 1.6f * Math.Abs(Noise(x * frequency, y * frequency, z * frequency, seed, ref cells[Cells.Ridges + octave])));
            else
            {
                var noise = Slope(x * frequency, y * frequency, z * frequency, seed, ref cells[Cells.Ridges + octave], out var nx, out var ny, out var nz);
                fold = 1 - Math.Min(1, 1.6f * Math.Abs(noise));
                if (octave == 0)
                    crest = Math.Abs(noise);
                // Derivative of the squared fold, in heights per cell. It turns smoothly over a crest, or the channels of both
                // sides would meet there at a wall.
                var lean = -3.2f * Math.Clamp(noise * 6, -1, 1) * fold * weight * gate * (float)frequency;
                (gx, gy, gz) = (gx + lean * nx, gy + lean * ny, gz + lean * nz);
            }
            var ridge = fold * fold;
            sum += weight * ridge * gate;
            gate = Math.Min(1, ridge * 1.8f);
            weight *= .5f;
            frequency *= 2.11;
        }
        sum = Math.Min(1, sum);
        var height = _shape.MountainHeightCells * range * (.2f * range + .8f * sum);

        var length = Math.Sqrt(x * x + y * y + z * z);
        float ux = (float)(x / length), uy = (float)(y / length), uz = (float)(z / length);
        // Along the contour: upwards times slope.
        float sx = uy * gz - uz * gy, sy = uz * gx - ux * gz, sz = ux * gy - uy * gx;
        var steep = MathF.Sqrt(sx * sx + sy * sy + sz * sz);
        // Channels need a slope, the same part of it for narrow and for wide mountains. Crests and valley floors stay whole.
        var slope = steep * _shape.MountainHeightCells * range * (_shape.RidgeScaleCells * (1f / 640));
        var strength = Smooth(Math.Clamp((slope - .03f) * 5, 0, 1)) * Smooth(Math.Min(1, crest * 6));
        if (!(strength > 0))
            return height;
        var unit = 1 / steep;
        (sx, sy, sz) = (sx * unit, sy * unit, sz * unit);
        // Narrower channels would be lost between the control points.
        var cut = .8f * Channels(x * (1d / 72), y * (1d / 72), z * (1d / 72), sx, sy, sz, _gullies, ref cells[Cells.Gullies]) +
            .2f * Channels(x * (1d / 46), y * (1d / 46), z * (1d / 46), sx, sy, sz, _gullies + 7919, ref cells[Cells.Gullies + 1]);
        return height - _shape.GullyDepthCells * strength * range * cut;
    }

    // Waves across a slope around scattered points, 0 on a rib and 1 in a channel. Neighbouring points shift them against each
    // other, so channels join and end like those of running water.
    private static float Channels(double x, double y, double z, float sx, float sy, float sz, uint seed, ref Cell cell)
    {
        var place = new Place(x - .5, y - .5, z - .5);
        cell.Move(place.CellX, place.CellY, place.CellZ, seed);
        // Up to a quarter of a cell beside the middle of each cell.
        const float jitter = .25f / 511.5f;
        var dx = place.X - cell.X * jitter;
        var dy = place.Y - cell.Y * jitter;
        var dz = place.Z - cell.Z * jitter;
        // The points of the cells behind these eight are at least three quarters of a cell away.
        var near = Vector256.Max(Vector256<float>.Zero, Vector256.Create(.5625f) - (dx * dx + dy * dy + dz * dz));
        var weight = near * near;
        var phase = (dx * sx + dy * sy + dz * sz) * 1.3f;
        var fold = Vector256.Abs(phase - Vector256.Floor(phase + Vector256.Create(.5f)));
        // A wave of straight lines, rounded: 1 at the point and -1 half a wave beside it.
        var wave = Vector256<float>.One - fold * 4;
        wave *= Vector256.Create(1.5f) - .5f * (wave * wave);
        return Math.Clamp(.5f - .5f * Sum(weight * wave) / (Sum(weight) + .004f), 0, 1);
    }

    private static float Smooth(float t) => t * t * (3 - 2 * t);

    // Gradients at the eight corners of one cell of a noise. The control points of a tile lie so close together that most of
    // them share their cells.
    private struct Cell
    {
        private int _x, _y, _z;
        private bool _known;
        internal Vector256<float> X, Y, Z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Move(int x, int y, int z, uint seed)
        {
            if (!_known || _x != x || _y != y || _z != z)
                Fill(x, y, z, seed);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Fill(int x, int y, int z, uint seed)
        {
            (_x, _y, _z, _known) = (x, y, z, true);
            var hash = Hash(Vector256.Create((uint)x) + Vector256.Create(0u, 1, 0, 1, 0, 1, 0, 1),
                Vector256.Create((uint)y) + Vector256.Create(0u, 0, 1, 1, 0, 0, 1, 1),
                Vector256.Create((uint)z) + Vector256.Create(0u, 0, 0, 0, 1, 1, 1, 1), seed);
            var mask = Vector256.Create(1023u);
            var half = Vector256.Create(511.5f);
            X = Vector256.ConvertToSingle((hash & mask).AsInt32()) - half;
            Y = Vector256.ConvertToSingle(((hash >>> 10) & mask).AsInt32()) - half;
            Z = Vector256.ConvertToSingle(((hash >>> 20) & mask).AsInt32()) - half;
        }
    }

    // One cell for each noise of a control point. Each noise has one seed, so its cell needs no key for it.
    [InlineArray(Count)]
    private struct Cells
    {
        internal const int Bends = 0, Continents = 3, Ranges = 7, Hills = 9, Ridges = 12, Rivers = 16, Gullies = 18, Shores = 20, Count = 21;
        private Cell _first;
    }

    // The last cells of a thread. Places one after the other are often close together, and clearing new cells for a single
    // place would take longer than it saves. Seeds differ between landscapes, so another one starts with empty cells.
    private sealed class Memory
    {
        internal long Owner;
        internal Cells Cells;
    }

    [ThreadStatic]
    private static Memory? _memory;
    private static long _landscapes;
    private readonly long _identity = Interlocked.Increment(ref _landscapes);

    private ref Cells ThreadCells()
    {
        var memory = _memory ??= new();
        if (memory.Owner != _identity)
            (memory.Cells, memory.Owner) = (default, _identity);
        return ref memory.Cells;
    }

    // A place inside a cell, and the ways to its eight corners.
    private readonly struct Place
    {
        internal readonly int CellX, CellY, CellZ;
        internal readonly float InX, InY, InZ;
        internal readonly Vector256<float> X, Y, Z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Place(double x, double y, double z)
        {
            double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
            (CellX, CellY, CellZ) = ((int)fx, (int)fy, (int)fz);
            (InX, InY, InZ) = ((float)(x - fx), (float)(y - fy), (float)(z - fz));
            X = Vector256.Create(InX) - Vector256.Create(0f, 1, 0, 1, 0, 1, 0, 1);
            Y = Vector256.Create(InY) - Vector256.Create(0f, 0, 1, 1, 0, 0, 1, 1);
            Z = Vector256.Create(InZ) - Vector256.Create(0f, 0, 0, 0, 1, 1, 1, 1);
        }

        internal Vector256<float> Weight
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                float ux = Fade(InX), uy = Fade(InY), uz = Fade(InZ), vx = 1 - ux, vy = 1 - uy, vz = 1 - uz;
                return Vector256.Create(vx, ux, vx, ux, vx, ux, vx, ux) * Vector256.Create(vy, vy, uy, uy, vy, vy, uy, uy) *
                    Vector256.Create(Vector128.Create(vz), Vector128.Create(uz));
            }
        }

        // The sum of the products with the gradients of the corners, before their weights.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Vector256<float> Product(in Cell cell) => cell.X * X + cell.Y * Y + cell.Z * Z;
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Sum(Vector256<float> lanes)
    {
        var sum = lanes.GetLower() + lanes.GetUpper();
        return sum.GetElement(0) + sum.GetElement(1) + (sum.GetElement(2) + sum.GetElement(3));
    }

    // Gradient noise in [-1, 1], usually within half of it.
    private static float Noise(double x, double y, double z, uint seed, ref Cell cell)
    {
        var place = new Place(x, y, z);
        return Noise(place, place.Weight, seed, ref cell);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Noise(in Place place, Vector256<float> weight, uint seed, ref Cell cell)
    {
        cell.Move(place.CellX, place.CellY, place.CellZ, seed);
        return Math.Clamp(Sum(place.Product(cell) * weight) * (1.4f / 511.5f), -1, 1);
    }

    // The same noise together with its derivatives, without the limit to one.
    private static float Slope(double x, double y, double z, uint seed, ref Cell cell, out float gradientX, out float gradientY, out float gradientZ)
    {
        var place = new Place(x, y, z);
        cell.Move(place.CellX, place.CellY, place.CellZ, seed);
        var product = place.Product(cell);
        float ux = Fade(place.InX), uy = Fade(place.InY), uz = Fade(place.InZ), vx = 1 - ux, vy = 1 - uy, vz = 1 - uz;
        var wx = Vector256.Create(vx, ux, vx, ux, vx, ux, vx, ux);
        var wy = Vector256.Create(vy, vy, uy, uy, vy, vy, uy, uy);
        var wz = Vector256.Create(Vector128.Create(vz), Vector128.Create(uz));
        float ax = Steepness(place.InX), ay = Steepness(place.InY), az = Steepness(place.InZ);
        var sx = Vector256.Create(-ax, ax, -ax, ax, -ax, ax, -ax, ax);
        var sy = Vector256.Create(-ay, -ay, ay, ay, -ay, -ay, ay, ay);
        var sz = Vector256.Create(Vector128.Create(-az), Vector128.Create(az));
        var weight = wx * wy * wz;
        const float scale = 1.4f / 511.5f;
        gradientX = Sum(cell.X * weight + product * (sx * wy * wz)) * scale;
        gradientY = Sum(cell.Y * weight + product * (wx * sy * wz)) * scale;
        gradientZ = Sum(cell.Z * weight + product * (wx * wy * sz)) * scale;
        return Sum(product * weight) * scale;

        static float Steepness(float t) => 30 * t * t * (t * (t - 2) + 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> Hash(Vector256<uint> x, Vector256<uint> y, Vector256<uint> z, uint seed)
    {
        var hash = x * 0x8DA6B343u ^ y * 0xD8163841u ^ z * 0xCB1AB31Fu ^ Vector256.Create(seed);
        hash = (hash ^ (hash >>> 15)) * 0x2C1B3C6Du;
        hash = (hash ^ (hash >>> 12)) * 0x297A2D39u;
        return hash ^ (hash >>> 15);
    }

    // Fine value noise in [-1, 1] at the vertex itself. It varies slowly enough with height to keep one ground per ray.
    private float Detail(LatticeCoordinate vertex) =>
        CoarseShare * Value(vertex, CoarseDetail, _coarse) + FineShare * Value(vertex, FineDetail, _fine);

    private static float Value(LatticeCoordinate vertex, int scale, uint seed)
    {
        var (x, dx) = PlanetDensityField.Grid(vertex.X, scale);
        var (y, dy) = PlanetDensityField.Grid(vertex.Y, scale);
        var (z, dz) = PlanetDensityField.Grid(vertex.Z, scale);
        float tx = Smooth(dx / (float)scale), ty = Smooth(dy / (float)scale), tz = Smooth(dz / (float)scale);
        return Mix(Plane(z), Plane(z + 1), tz);

        float Plane(long k) => Mix(
            Mix(Corner(x, y, k, seed), Corner(x, y + 1, k, seed), ty),
            Mix(Corner(x + 1, y, k, seed), Corner(x + 1, y + 1, k, seed), ty), tx);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Mix(float a, float b, float t) => a + (b - a) * t;

    private static float Corner(long x, long y, long z, uint seed)
    {
        var hash = unchecked(Fold(x) * 0x8DA6B343u ^ Fold(y) * 0xD8163841u ^ Fold(z) * 0xCB1AB31Fu ^ seed);
        hash = unchecked((hash ^ (hash >> 15)) * 0x2C1B3C6Du);
        hash = unchecked((hash ^ (hash >> 12)) * 0x297A2D39u);
        hash ^= hash >> 15;
        return ((int)(hash >> 16) - 32768) * (1f / 32768);

        static uint Fold(long axis) => unchecked((uint)axis ^ (uint)(axis >> 32) * 0x9E3779B9u);
    }

    /// <summary>Rows of one aligned brick, with the parts that its rows share.</summary>
    internal ref struct Brick
    {
        private const int Edge = 7; // control points per axis, from one before the brick to two after its last cell
        internal const int Stride = (PlanetBrickStore.VertexEdge + 7) / 8 * 8;
        // With at least 11 cells per grid step, 33 vertices touch at most five steps and six corners.
        private const int DetailCorners = 6;
        private const int DetailLength = DetailCorners * DetailCorners * DetailCorners + 2 * Stride;
        // A line of seven control points is read as eight lanes.
        private const int PlaneLength = 2 * Edge * Edge + 1;
        internal const int ScratchLength = 2 * Edge * Edge * Edge + PlaneLength + 2 * DetailLength;

        private readonly PlanetLandscape _landscape;
        private readonly Span<float> _nodes, _plane;
        private readonly LatticeCoordinate _origin;
        private DetailBrick _coarse, _fine;
        private int _preparedZ;

        internal Brick(PlanetLandscape landscape, LatticeCoordinate origin, Span<int> scratch)
        {
            _landscape = landscape;
            _origin = origin;
            var memory = MemoryMarshal.Cast<int, float>(scratch);
            _nodes = memory[..(2 * Edge * Edge * Edge)];
            _plane = memory.Slice(_nodes.Length, PlaneLength);
            _plane[^1] = 0;
            var detail = memory[(_nodes.Length + _plane.Length)..];
            landscape.CopyNodes((origin.X >> 3) - 1, (origin.Y >> 3) - 1, (origin.Z >> 3) - 1, Edge, Edge, Edge, _nodes);
            _coarse = new(origin, CoarseDetail, landscape._coarse, detail[..DetailLength]);
            _fine = new(origin, FineDetail, landscape._fine, detail.Slice(DetailLength, DetailLength));
            _preparedZ = -1;
        }

        /// <summary>Elevations in density units for the vertices 0 to 32 of a row. The rest of the 40 values is undefined.</summary>
        internal void Fill(int y, int z, scoped Span<int> elevations)
        {
            if (z != _preparedZ)
            {
                PreparePlane(z);
                _coarse.PreparePlane(z);
                _fine.PreparePlane(z);
                _preparedZ = z;
            }
            Span<float> lines = stackalloc float[2 * (Edge + 1)];
            var (w0, w1, w2, w3) = Weights(y & (Spacing - 1));
            for (var channel = 0; channel < 2; channel++)
            {
                // The last vertex lies on a control plane. It uses the weights of the span that starts there, and the fourth
                // line behind it has no weight.
                var at = Edge * (channel * Edge + (y >> 3));
                var last = y == PlanetDescriptor.BrickEdge ? Vector256<float>.Zero : Line(at + 3 * Edge);
                (Line(at) * w0 + Line(at + Edge) * w1 + (Line(at + 2 * Edge) * w2 + last * w3)).CopyTo(lines[(channel * (Edge + 1))..]);
            }
            Span<float> coarse = stackalloc float[Stride];
            Span<float> fine = stackalloc float[Stride];
            _coarse.Fill(y, coarse);
            _fine.Fill(y, fine);
            Join(lines, coarse, fine, y, z, elevations);
        }

        // Apart from the stack memory above, with which the runtime would compile the loop only once and before it knows the
        // weights of the spline.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private readonly void Join(ReadOnlySpan<float> lines, ReadOnlySpan<float> coarse, ReadOnlySpan<float> fine, int y, int z, Span<int> elevations)
        {
            var units = Vector256.Create((float)PlanetDensityField.UnitsPerCell);
            var share = Vector256.Create(CoarseShare);
            var rest = Vector256.Create(FineShare);
            for (var x = 0; x < Stride; x += Spacing)
            {
                var span = x / Spacing;
                var height = Span8(lines[span..]);
                var rough = Span8(lines[(Edge + 1 + span)..]);
                var detail = share * Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(coarse), (nuint)x) +
                    rest * Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(fine), (nuint)x);
                var ground = height + rough * detail;
                if (_landscape._ledge != 0)
                    ground = Step8(ground, rough, x, y, z);
                Round(ground * units).StoreUnsafe(ref MemoryMarshal.GetReference(elevations), (nuint)x);
            }
        }

        // Seven control points, and a finite value in the last lane that no vertex of the brick gives any weight.
        private readonly Vector256<float> Line(int at) => Vector256.Create<float>(_plane.Slice(at, Edge + 1));

        // The same operations as Step.
        private readonly Vector256<float> Step8(Vector256<float> height, Vector256<float> rough, int x, int y, int z)
        {
            var one = Vector256<float>.One;
            var share = Vector256.Min(Vector256.Max(rough * _landscape._ledgeShare - Vector256.Create(.8f), Vector256<float>.Zero), one);
            // Most ground is no mountain.
            if (share == Vector256<float>.Zero)
                return height;
            var first = Vector256.Create((double)(_origin.X + x)) + Vector256.Create(0d, 1, 2, 3);
            double inverse = _landscape._inverseLedge, dipY = (_origin.Y + y) * DipY, dipZ = (_origin.Z + z) * DipZ;
            var layer = height * _landscape._inverseLedge + Vector256.Narrow(Dip4(first), Dip4(first + Vector256.Create(4d)));
            var t = layer - Vector256.Floor(layer);
            return height - LedgeStrength * _landscape._ledge * share * (t * (one - t) * (one - 2 * t));

            Vector256<double> Dip4(Vector256<double> places)
            {
                var dip = (places * DipX + Vector256.Create(dipY) + Vector256.Create(dipZ)) * inverse;
                return dip - Vector256.Floor(dip);
            }
        }

        private readonly void PreparePlane(int z)
        {
            var (w0, w1, w2, w3) = Weights(z & (Spacing - 1));
            const int layer = Edge * Edge;
            for (var channel = 0; channel < 2; channel++)
            for (var index = 0; index < layer; index++)
            {
                var at = channel * Edge * layer + index + layer * (z >> 3);
                var last = z == PlanetDescriptor.BrickEdge ? 0 : _nodes[at + 3 * layer];
                _plane[channel * layer + index] = Blend(_nodes[at], _nodes[at + layer], _nodes[at + 2 * layer], last, w0, w1, w2, w3);
            }
        }

        // Eight vertices between two control planes. Behind the brick only its first lane is read.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<float> Span8(ReadOnlySpan<float> nodes)
        {
            float a = nodes[0], b = nodes[1], c = nodes[2], d = nodes.Length > 3 ? nodes[3] : 0;
            return a * WeightA + b * WeightB + (c * WeightC + d * WeightD);
        }

        private static readonly Vector256<float> WeightA = Lanes(0), WeightB = Lanes(1), WeightC = Lanes(2), WeightD = Lanes(3);

        private static Vector256<float> Lanes(int weight)
        {
            Span<float> lanes = stackalloc float[8];
            for (var lane = 0; lane < 8; lane++)
            {
                var (a, b, c, d) = Weights(lane);
                lanes[lane] = weight switch { 0 => a, 1 => b, 2 => c, _ => d };
            }
            return Vector256.Create<float>(lanes);
        }

        private static Vector256<int> Round(Vector256<float> values) =>
            Vector256.ConvertToInt32(Vector256.Round(values));
    }

    private ref struct DetailBrick
    {
        private const int Corners = 6;
        private readonly Span<float> _corners, _weights;
        private readonly Span<int> _cells;
        private readonly LatticeCoordinate _origin;
        private readonly int _scale;
        private readonly long _x, _y, _z;
        private float _tz;
        private int _k;

        internal DetailBrick(LatticeCoordinate origin, int scale, uint seed, Span<float> scratch)
        {
            const int stride = (PlanetBrickStore.VertexEdge + 7) / 8 * 8;
            _corners = scratch[..(Corners * Corners * Corners)];
            _weights = scratch.Slice(_corners.Length, stride);
            _cells = MemoryMarshal.Cast<float, int>(scratch.Slice(_corners.Length + stride, stride));
            _origin = origin;
            _scale = scale;
            _x = PlanetDensityField.Grid(origin.X, scale).Index;
            _y = PlanetDensityField.Grid(origin.Y, scale).Index;
            _z = PlanetDensityField.Grid(origin.Z, scale).Index;
            var (nx, ny, nz) = (Count(origin.X, _x), Count(origin.Y, _y), Count(origin.Z, _z));
            for (var k = 0; k < nz; k++)
            for (var j = 0; j < ny; j++)
            for (var i = 0; i < nx; i++)
                _corners[i + Corners * (j + Corners * k)] = Corner(_x + i, _y + j, _z + k, seed);
            for (var x = 0; x < stride; x++)
            {
                var (index, remainder) = PlanetDensityField.Grid(origin.X + Math.Min(x, PlanetDescriptor.BrickEdge), scale);
                _cells[x] = (int)(index - _x);
                _weights[x] = Smooth(remainder / (float)scale);
            }

            int Count(long axis, long first) =>
                (int)(PlanetDensityField.Grid(axis + PlanetDescriptor.BrickEdge, scale).Index - first) + 2;
        }

        internal void PreparePlane(int z)
        {
            var (index, remainder) = PlanetDensityField.Grid(_origin.Z + z, _scale);
            _k = (int)(index - _z);
            _tz = Smooth(remainder / (float)_scale);
        }

        // Same order as the scalar noise: Y between corners, then X, then Z.
        internal readonly void Fill(int y, scoped Span<float> values)
        {
            var (index, remainder) = PlanetDensityField.Grid(_origin.Y + y, _scale);
            var j = (int)(index - _y);
            var ty = Smooth(remainder / (float)_scale);
            var low = Line(_k, j, ty);
            var high = Line(_k + 1, j, ty);
            var tz = Vector256.Create(_tz);
            for (var x = 0; x < values.Length; x += 8)
            {
                var cell = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(_cells), (nuint)x);
                var tx = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(_weights), (nuint)x);
                var below = Across(low, cell, tx);
                (below + (Across(high, cell, tx) - below) * tz).StoreUnsafe(ref MemoryMarshal.GetReference(values), (nuint)x);
            }

            static Vector256<float> Across(Vector256<float> line, Vector256<int> cell, Vector256<float> tx)
            {
                var left = Vector256.ShuffleNative(line, cell);
                return left + (Vector256.ShuffleNative(line, cell + Vector256<int>.One) - left) * tx;
            }
        }

        // All corners of one X line after Y. Six of the eight lanes are in use.
        private readonly Vector256<float> Line(int k, int j, float ty)
        {
            ref var first = ref _corners[Corners * (j + Corners * k)];
            var a = Load(ref first);
            var b = Load(ref Unsafe.Add(ref first, Corners));
            return a + (b - a) * ty;

            static Vector256<float> Load(ref float corners) => Vector256.Create(
                Vector128.LoadUnsafe(ref corners), Vector128.Create(Vector64.LoadUnsafe(ref corners, 4), Vector64<float>.Zero));
        }
    }
}

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Rendering;

/// <summary>The steepest line of sight that the ground is sure to block, by direction and distance around one eye.</summary>
/// <remarks>
/// Four faces look along the two axes of the cover, like the sides of a cube. Each face has narrow sectors of equal width on
/// that side. A step goes out to the middle of the next row of tiles. There one sector crosses at most two tiles, and both are
/// sure to reach the lower one of their heights. Every line of sight in the sector with less slope is blocked.
/// Eight sectors are followed at a time, and only when a box in their direction is tested.
/// </remarks>
internal sealed class GroundHorizon
{
    private const int Faces = 4, Blocks = 16, Lanes = 8, Sectors = Blocks * Lanes;
    private const float SectorWidth = 2f / Sectors;
    private const int StepsPerRing = 4, Rings = 24;
    private const float NearestStep = GroundCover.FinestTile;
    // A sector is narrower than a tile up to here.
    private const float FineReach = 0.95f * GroundCover.FinestTile / SectorWidth, CoarseReach = 2 * FineReach;
    // Widens a sector, in metres, and steepens a tested box.
    private const float SidePadding = 0.002f, SlopePadding = 1e-4f;

    private readonly record struct Step(int Level, int Line, float Distance);

    private readonly Step[] _steps = new Step[Faces * Rings * StepsPerRing];
    private readonly float[] _ringDistances = new float[Faces * Rings];
    private readonly int[] _rings = new int[Faces];
    private readonly float[] _slopes = new float[Faces * Blocks * Rings * Lanes];
    // Rings that a block of sectors has passed, and the steepest slopes up to there.
    private readonly byte[] _followed = new byte[Faces * Blocks];
    private readonly float[] _steepest = new float[Faces * Blocks * Lanes];
    private GroundCover? _cover;
    private Vector3 _eye;

    internal static long Bytes => 12L * Faces * Rings * StepsPerRing + 4L * Faces * Rings + 4L * Faces +
        4L * Faces * Blocks * Rings * Lanes + Faces * Blocks + 4L * Faces * Blocks * Lanes + 6 * 32 + 64;

    /// <summary>The axes of the boxes, or null if this eye has no horizon.</summary>
    internal GroundFrame? Frame => _cover?.Frame;

    /// <summary>Sectors followed for this eye, in blocks of eight.</summary>
    internal int FollowedBlocks => _followed.Length - _followed.AsSpan().Count((byte)0);

    internal void Begin(GroundCover? cover, PropPoint eye)
    {
        _cover = null;
        if (cover is null)
            return;
        var offset = eye.RelativeTo(cover.Origin);
        // From outside the window a line of sight could enter the near ground through its open side.
        if (!(offset.X > cover.Minimum.X && offset.Y > cover.Minimum.Y && offset.Z > cover.Minimum.Z &&
            offset.X < cover.Maximum.X && offset.Y < cover.Maximum.Y && offset.Z < cover.Maximum.Z))
            return;
        _cover = cover;
        _eye = cover.Frame.Project(offset);
        Array.Clear(_followed);
        for (var face = 0; face < Faces; face++)
            PlaceSteps(face);
    }

    private void PlaceSteps(int face)
    {
        var (along, sign) = ((face & 1) == 0 ? _eye.X : _eye.Y, (face & 2) == 0 ? 1 : -1);
        var (level, count) = (0, 0);
        var line = First(level, NearestStep);
        for (; count < Rings * StepsPerRing; line += sign)
        {
            var distance = Distance(level, line);
            if (level == 0 && distance > FineReach)
            {
                line = First(++level, distance);
                distance = Distance(level, line);
            }
            if (distance > CoarseReach || line < 1 || line > GroundCover.Stride(level) - 2)
                break;
            _steps[face * Rings * StepsPerRing + count] = new(level, line, distance);
            if (++count % StepsPerRing == 0)
                _ringDistances[face * Rings + count / StepsPerRing - 1] = distance;
        }
        _rings[face] = count / StepsPerRing;

        float Distance(int level, int line) => sign * ((line - 0.5f) * GroundCover.Tile(level) - GroundCover.Reach - along);

        int First(int level, float least)
        {
            var place = (along + sign * least + GroundCover.Reach) / GroundCover.Tile(level) + 0.5f;
            var line = sign > 0 ? (int)MathF.Ceiling(place) : (int)MathF.Floor(place);
            return Distance(level, line) < least ? line + sign : line;
        }
    }

    /// <summary>Tests if the ground hides every point of a box from the eye.</summary>
    /// <param name="minimum">Corner of the box from the eye, in the axes of <see cref="Frame"/>.</param>
    internal bool Hides(Vector3 minimum, Vector3 maximum)
    {
        if (_cover is null)
            return false;
        for (var face = 0; face < Faces; face++)
        {
            var (near, far, left, right) = face switch
            {
                0 => (minimum.X, maximum.X, minimum.Y, maximum.Y),
                1 => (minimum.Y, maximum.Y, minimum.X, maximum.X),
                2 => (-maximum.X, -minimum.X, minimum.Y, maximum.Y),
                _ => (-maximum.Y, -minimum.Y, minimum.X, maximum.X),
            };
            // A face sees the points that lie at least as far along it as beside it.
            near = MathF.Max(near, MathF.Max(left, -right));
            if (far < near)
                continue;
            var rings = _ringDistances.AsSpan(face * Rings, _rings[face]);
            var ring = -1;
            while (ring + 1 < rings.Length && rings[ring + 1] < near)
                ring++;
            if (ring < 0)
                return false;
            var from = MathF.Max(left / (left < 0 ? near : far), -1);
            var to = MathF.Min(right / (right < 0 ? far : near), 1);
            var slope = maximum.Z / (maximum.Z < 0 ? far : near) + SlopePadding;
            var first = Math.Clamp((int)((from + 1) / SectorWidth - 0.01f), 0, Sectors - 1);
            var last = Math.Clamp((int)((to + 1) / SectorWidth + 0.01f), 0, Sectors - 1);
            for (var block = first / Lanes; block <= last / Lanes; block++)
            {
                if (_followed[face * Blocks + block] <= ring)
                    Follow(face, block, ring + 1);
                var wanted = 0xffu;
                if (block == first / Lanes) wanted &= 0xffu << first % Lanes;
                if (block == last / Lanes) wanted &= 0xffu >> (Lanes - 1 - last % Lanes);
                var blocked = Vector256.GreaterThan(Vector256.LoadUnsafe(ref _slopes[((face * Blocks + block) * Rings + ring) * Lanes]),
                    Vector256.Create(slope)).ExtractMostSignificantBits();
                if ((blocked & wanted) != wanted)
                    return false;
            }
        }
        return true;
    }

    private void Follow(int face, int block, int rings)
    {
        var done = _followed[face * Blocks + block];
        _followed[face * Blocks + block] = (byte)rings;
        var rowsAreSteps = (face & 1) != 0;
        var beside = rowsAreSteps ? _eye.X : _eye.Y;
        var from = (Vector256.Create(0f, 1, 2, 3, 4, 5, 6, 7) + Vector256.Create((float)(block * Lanes))) * SectorWidth - Vector256<float>.One;
        var to = from + Vector256.Create(SectorWidth);
        ref var steepest = ref _steepest[(face * Blocks + block) * Lanes];
        var best = done == 0 ? Vector256.Create(GroundCover.Open) : Vector256.LoadUnsafe(ref steepest);
        ref var slopes = ref _slopes[(face * Blocks + block) * Rings * Lanes];
        var steps = _steps.AsSpan(face * Rings * StepsPerRing, rings * StepsPerRing);
        for (var index = done * StepsPerRing; index < steps.Length; index++)
        {
            ref readonly var step = ref steps[index];
            var stride = GroundCover.Stride(step.Level);
            var scale = 1f / GroundCover.Tile(step.Level);
            var place = (beside + GroundCover.Reach) * scale + 1;
            var left = Tiles(from * (step.Distance * scale) + Vector256.Create(place - SidePadding * scale), stride);
            var right = Tiles(to * (step.Distance * scale) + Vector256.Create(place + SidePadding * scale), stride);
            if (rowsAreSteps)
            {
                left += Vector256.Create(step.Line * stride);
                right += Vector256.Create(step.Line * stride);
            }
            else
            {
                left = left * stride + Vector256.Create(step.Line);
                right = right * stride + Vector256.Create(step.Line);
            }
            ref var heights = ref MemoryMarshal.GetReference(_cover!.Heights(step.Level));
            var height = Read(ref heights, left);
            if (left != right)
                height = Vector256.Min(height, Read(ref heights, right));
            best = Vector256.Max(best, (height - Vector256.Create(_eye.Z)) * (1 / step.Distance));
            if (index % StepsPerRing == StepsPerRing - 1)
                best.StoreUnsafe(ref slopes, (nuint)(index / StepsPerRing * Lanes));
        }
        best.StoreUnsafe(ref steepest);
    }

    private static Vector256<int> Tiles(Vector256<float> place, int stride) => Vector256.ConvertToInt32(
        Vector256.Min(Vector256.Max(Vector256.Floor(place), Vector256<float>.Zero), Vector256.Create(stride - 1f)));

    // Tiles and the line of a step keep every index inside the cover.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Read(ref float heights, Vector256<int> indices)
    {
        var (low, high) = (indices.GetLower().AsInt64(), indices.GetUpper().AsInt64());
        long a = low.GetElement(0), b = low.GetElement(1), c = high.GetElement(0), d = high.GetElement(1);
        return Vector256.Create(
            Vector128.Create(Height(ref heights, (int)a), Height(ref heights, (int)(a >> 32)), Height(ref heights, (int)b), Height(ref heights, (int)(b >> 32))),
            Vector128.Create(Height(ref heights, (int)c), Height(ref heights, (int)(c >> 32)), Height(ref heights, (int)d), Height(ref heights, (int)(d >> 32))));

        static float Height(ref float heights, int index) => Unsafe.Add(ref heights, index);
    }
}

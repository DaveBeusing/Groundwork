using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    // Inside this domain no operation of the remaining-path proof can overflow or underflow to an undecided
    // interval. Everything outside it takes the scalar interval proof, which stays the reference.
    private const double LaneCoordinateLimit = 1 << 20, LaneSpeedLimit = 1024, LaneLengthMinimum = 1e-30;

    /// <summary>
    /// The three corners of a triangle, one corner per lane. Each lane performs the operations of the scalar
    /// code in the same order, without fused multiply-add, so every result has the same bits.
    /// </summary>
    internal readonly struct TriangleLanes
    {
        internal readonly Vector256<double> X, Y, Z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TriangleLanes(CollisionVector x, CollisionVector y, CollisionVector z)
        {
            X = Vector256.Create(x.X, y.X, z.X, 0);
            Y = Vector256.Create(x.Y, y.Y, z.Y, 0);
            Z = Vector256.Create(x.Z, y.Z, z.Z, 0);
        }

        // A comparison with NaN is false, so this also refuses every non-finite coordinate.
        internal bool Bounded
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var extent = Vector256.Max(Vector256.Max(Vector256.Abs(X), Vector256.Abs(Y)), Vector256.Abs(Z));
                return Vector256.LessThanOrEqualAll(extent, Vector256.Create(LaneCoordinateLimit));
            }
        }
    }

    /// <summary>SegmentTriangle for a point with positive coordinates and a bounded triangle.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double PointTriangle(CollisionVector p, CollisionVector x, CollisionVector y, CollisionVector z,
        in TriangleLanes corners, out CollisionVector separation)
    {
        separation = p - Closest(p, x, y, z);
        var best = CollisionVector.Dot(separation, separation);
        // PointSegment for the edges xy, yz and zx. Its terms with the zero segment axis only ever add a zero to a
        // positive coordinate or change the sign of a zero that such an addition absorbs.
        var px = Vector256.Create(p.X); var py = Vector256.Create(p.Y); var pz = Vector256.Create(p.Z);
        var vx = Next(corners.X) - corners.X; var vy = Next(corners.Y) - corners.Y; var vz = Next(corners.Z) - corners.Z;
        var length = vx * vx + vy * vy + vz * vz;
        var along = vx * (px - corners.X) + vy * (py - corners.Y) + vz * (pz - corners.Z);
        var ratio = Vector256.Min(Vector256.Max(along / length, Vector256<double>.Zero), Vector256<double>.One);
        var t = Vector256.AndNot(ratio, Vector256.Equals(length, Vector256<double>.Zero));
        var sx = px - (corners.X + vx * t); var sy = py - (corners.Y + vy * t); var sz = pz - (corners.Z + vz * t);
        var squared = sx * sx + sy * sy + sz * sz;
        // Rounded edge candidates rarely beat Closest, and only a strictly smaller one replaces it.
        if (Vector256.LessThanAny(squared, Vector256.Create(best, best, best, double.NegativeInfinity)))
            for (int i = 0; i < 3; i++)
                if (squared.GetElement(i) < best)
                {
                    best = squared.GetElement(i);
                    separation = new(sx.GetElement(i), sy.GetElement(i), sz.GetElement(i));
                }
        return Math.Sqrt(Math.Max(0, best));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector256<double> Next(Vector256<double> corner) => Vector256.Shuffle(corner, Vector256.Create(1L, 2, 0, 3));
    }

    /// <summary>
    /// SeparatingSkinMotion with one coordinate per lane. It holds the same bounds; Ready without Valid means that
    /// the scalar form must decide.
    /// </summary>
    internal struct SeparatingSkinLanes
    {
        internal bool Ready, Valid;
        internal double Speed, Threshold;
        internal Vector256<double> FirstLow, FirstHigh, LastLow, LastHigh;
    }

    private static void CreateSeparatingSkinLanes(ref SeparatingSkinLanes motion, CollisionVector a, CollisionVector d,
        double fraction, double radius, double skin, double speed)
    {
        motion = default;
        motion.Ready = true;
        if (!(Math.Abs(a.X) <= LaneCoordinateLimit && Math.Abs(a.Y) <= LaneCoordinateLimit && Math.Abs(a.Z) <= LaneCoordinateLimit) ||
            !(speed is >= LaneLengthMinimum and <= LaneSpeedLimit) || !(fraction is >= 0 and < 1) ||
            !(skin > 0) || !(radius > skin) || !(radius <= LaneCoordinateLimit)) return;
        var origin = Vector256.Create(a.X, a.Y, a.Z, 0);
        var direction = Vector256.Create(d.X, d.Y, d.Z, 0);
        // FacePosition at the start and at the end of the remaining motion.
        var product = direction * Vector256.Create(fraction);
        motion.FirstLow = Down(origin + Down(product)); motion.FirstHigh = Up(origin + Up(product));
        motion.LastLow = Down(origin + Down(direction)); motion.LastHigh = Up(origin + Up(direction));
        // FaceInterpolationError; the end of the motion bounds its products because the fraction is below one.
        var magnitude = Up(Vector256.Abs(direction));
        var sum = Up(Vector256.Abs(origin) + magnitude);
        var error = Up(Up(magnitude) - magnitude + (Up(sum) - sum));
        var squared = Up(error * error);
        double total = Up(Up(squared.GetElement(0) + squared.GetElement(1)) + squared.GetElement(2));
        motion.Threshold = Up(Up(radius - skin) + Up(Up(Math.Sqrt(total)) * 2));
        motion.Speed = speed;
        motion.Valid = true;
    }

    // SkinPrefixFails for the three corners. The length of a separation is its distance.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool SkinPrefixFails(CollisionVector end, in TriangleLanes corners, CollisionVector v, double distance,
        double threshold)
    {
        var projected = (Vector256.Create(end.X) - corners.X) * Vector256.Create(v.X) +
            (Vector256.Create(end.Y) - corners.Y) * Vector256.Create(v.Y) +
            (Vector256.Create(end.Z) - corners.Z) * Vector256.Create(v.Z);
        return Vector256.LessThanOrEqualAny(projected * Vector256.Create(1 / distance),
            Vector256.Create(threshold, threshold, threshold, double.NegativeInfinity));
    }

    /// <summary>
    /// SkinPrefixSeparated for the lane form of the motion. A bound is certified only by its lower end, so only that
    /// end is computed; in the bounded domain every upper end is finite.
    /// </summary>
    private static bool SkinPrefixSeparated(in SeparatingSkinLanes motion, in TriangleLanes corners, CollisionVector v)
    {
        double xx = v.X * v.X, yy = v.Y * v.Y, zz = v.Z * v.Z;
        // The inverse of the upper end of the length. Its lower end is positive in this domain.
        double inverse = Down(1 / Up(Math.Sqrt(Up(Up(Up(xx) + Up(yy)) + Up(zz)))));
        return Separated(motion.LastLow, motion.LastHigh, in corners, v, inverse, motion.Threshold) &&
            Separated(motion.FirstLow, motion.FirstHigh, in corners, v, inverse, motion.Threshold);

        static bool Separated(Vector256<double> low, Vector256<double> high, in TriangleLanes corners, CollisionVector v,
            double inverse, double threshold)
        {
            var projected = Down(Down(
                Term(low.GetElement(0), high.GetElement(0), corners.X, v.X) +
                Term(low.GetElement(1), high.GetElement(1), corners.Y, v.Y)) +
                Term(low.GetElement(2), high.GetElement(2), corners.Z, v.Z));
            // The threshold is positive, so a lower end that is not positive fails in the scalar form too.
            var bound = Down(projected * Vector256.Create(inverse));
            return Vector256.GreaterThanAll(bound.WithElement(3, double.PositiveInfinity), Vector256.Create(threshold));
        }

        // Lower end of (position - corner) * v.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector256<double> Term(double low, double high, Vector256<double> corner, double v) =>
            Down((v >= 0 ? Down(Vector256.Create(low) - corner) : Up(Vector256.Create(high) - corner)) * Vector256.Create(v));
    }

    /// <summary>The remaining-path exclusion of TryExcludeSeparatingSkinTriangle, with the same decisions.</summary>
    internal static bool TryExcludeSeparatingSkinLanes(scoped ref SeparatingSkinLanes motion, in CoherentMotion query,
        CollisionVector x, CollisionVector y, CollisionVector z, in TriangleLanes corners, double distance, CollisionVector separation)
    {
        double fraction = query.Fraction, radius = query.Radius, skin = query.Skin;
        if (!motion.Ready) CreateSeparatingSkinLanes(ref motion, query.Start, query.Delta, fraction, radius, skin, query.Speed);
        if (!motion.Valid || !(distance is >= LaneLengthMinimum and <= LaneCoordinateLimit) || !separation.Finite)
            return TryExcludeSeparatingSkinTriangle(in query, x, y, z, distance, separation);
        if (distance < radius - skin ||
            distance > radius + skin && !(fraction + (distance - radius - skin) / motion.Speed <= 1) ||
            !SkinPrefixSeparated(in motion, in corners, separation)) return false;
        // Degenerate and uncertain triangles are never excluded. With edge coordinates up to e, the interval form below
        // loses less than e^4 * 2^-44 of the squared face length, so a clearly larger one needs no intervals.
        var from = y - x; var to = z - x;
        var plain = CollisionVector.Cross(from, to);
        double edge = Math.Max(Largest(from), Largest(to)), square = edge * edge;
        if (CollisionVector.Dot(plain, plain) > Math.Max(square * square * (1d / (1L << 40)), LaneLengthMinimum)) return true;
        var ix = FaceIntervalVector.Point(x); var iy = FaceIntervalVector.Point(y); var iz = FaceIntervalVector.Point(z);
        var face = FaceIntervalVector.Cross(iy - ix, iz - ix);
        return FaceIntervalVector.Dot(face, face).Sqrt().Positive;

        static double Largest(CollisionVector v) => Math.Max(Math.Max(Math.Abs(v.X), Math.Abs(v.Y)), Math.Abs(v.Z));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryExcludeSeparatingSkinTriangle(in CoherentMotion query, CollisionVector x, CollisionVector y,
        CollisionVector z, double distance, CollisionVector separation) => TryExcludeSeparatingSkinTriangle(query.Start, query.Start,
            query.Delta, query.Delta, query.Fraction, query.Radius, query.Skin, x, y, z, distance, separation);

    // Math.BitIncrement and Math.BitDecrement for finite values. Adding zero turns -0 into +0.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<double> Up(Vector256<double> value)
    {
        var bits = (value + Vector256<double>.Zero).AsInt64();
        return (bits + (Vector256.LessThan(bits, Vector256<long>.Zero) | Vector256<long>.One)).AsDouble();
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<double> Down(Vector256<double> value) => -Up(-value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Up(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value + 0d);
        return BitConverter.Int64BitsToDouble(bits + (bits >> 63 | 1));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Down(double value) => -Up(-value);
}

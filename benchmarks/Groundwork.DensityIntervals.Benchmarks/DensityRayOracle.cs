using System.Numerics;
using Groundwork.Voxels;

// Portable reference only. Exact rational arithmetic is deliberately not a performance path.
internal static class DensityRayOracle
{
    internal enum Status { Hit, Clear, Inside, Missing, Stale, Disposed, Invalid, Uncertain, BudgetExceeded }
    internal readonly record struct Point(double X, double Y, double Z);
    internal readonly record struct Key(string Identity, ulong Epoch, ulong Revision);
    internal readonly record struct Result(Status Status, double Distance = 0, Point Position = default,
        Point Normal = default, ushort Material = 0, double ErrorBound = 0, bool StartedInside = false, int Cells = 0, int Work = 0);

    internal sealed class Snapshot
    {
        internal readonly Key Key;
        internal readonly Func<int, int, int, long> Read;
        internal readonly Func<int, int, int, ushort> Material;
        internal readonly DensityHierarchyBenchmark.Bounds Bounds;
        internal Snapshot(Key key, PlanetBrickStore.BrickLease lease) : this(key, lease.ReadDensity, lease.ReadMaterial) { }
        internal Snapshot(Key key, Func<int, int, int, long> read, Func<int, int, int, ushort> material)
        {
            if (string.IsNullOrEmpty(key.Identity) || key.Epoch == 0 || key.Revision == 0 || key.Revision > uint.MaxValue)
                throw new ArgumentException("A bounded local immutable snapshot identity is required.");
            Key = key; Read = read; Material = material;
            Bounds = new(read, 8, key.Identity, (uint)key.Revision);
        }
    }

    // Every finite binary64 coordinate is converted exactly, including subnormal/signed zero.
    internal readonly struct Q : IComparable<Q>, IEquatable<Q>
    {
        internal readonly BigInteger N, D;
        internal Q(BigInteger n, BigInteger d)
        {
            if (d.IsZero) throw new DivideByZeroException();
            if (d.Sign < 0) { n = -n; d = -d; }
            var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(n), d); N = n / gcd; D = d / gcd;
        }
        internal Q(long n) : this(n, 1) { }
        internal static Q From(double value)
        {
            if (!double.IsFinite(value)) throw new ArgumentException("Finite coordinates required.");
            var bits = BitConverter.DoubleToUInt64Bits(value); var exponent = (int)(bits >> 52 & 2047);
            var significand = bits & 0x000fffffffffffffUL;
            if (exponent != 0) significand |= 1UL << 52;
            var power = exponent == 0 ? -1074 : exponent - 1075;
            BigInteger n = significand; if ((bits >> 63) != 0) n = -n;
            return power >= 0 ? new(n << power, 1) : new(n, BigInteger.One << -power);
        }
        internal double Double
        {
            get
            {
                if (N.IsZero) return 0; // Rationals deliberately canonicalize both IEEE signed zeros.
                var absolute = BigInteger.Abs(N);
                var numeratorShift = checked((int)Math.Max(0, absolute.GetBitLength() - 53));
                var denominatorShift = checked((int)Math.Max(0, D.GetBitLength() - 53));
                var ratio = (double)(absolute >> numeratorShift) / (double)(D >> denominatorShift);
                var magnitude = Math.ScaleB(ratio, numeratorShift - denominatorShift);
                return N.Sign < 0 ? -magnitude : magnitude;
            }
        }
        internal int Floor { get { var quotient = BigInteger.DivRem(N, D, out var remainder); return checked((int)(quotient - (remainder.Sign < 0 ? 1 : 0))); } }
        internal bool Integer => N % D == 0;
        public int CompareTo(Q other) => (N * other.D).CompareTo(other.N * D);
        public bool Equals(Q other) => N == other.N && D == other.D;
        public override bool Equals(object? obj) => obj is Q q && Equals(q);
        public override int GetHashCode() => HashCode.Combine(N, D);
        public static Q operator +(Q a, Q b) => new(a.N * b.D + b.N * a.D, a.D * b.D);
        public static Q operator -(Q a, Q b) => new(a.N * b.D - b.N * a.D, a.D * b.D);
        public static Q operator *(Q a, Q b) => new(a.N * b.N, a.D * b.D);
        public static Q operator /(Q a, Q b) => new(a.N * b.D, a.D * b.N);
        public static bool operator <(Q a, Q b) => a.CompareTo(b) < 0;
        public static bool operator >(Q a, Q b) => a.CompareTo(b) > 0;
        public static bool operator <=(Q a, Q b) => a.CompareTo(b) <= 0;
        public static bool operator >=(Q a, Q b) => a.CompareTo(b) >= 0;
        public static bool operator ==(Q a, Q b) => a.Equals(b);
        public static bool operator !=(Q a, Q b) => !a.Equals(b);
    }
    private static readonly Q Zero = new(0), One = new(1), Two = new(2), Three = new(3);
    private readonly record struct Root(Status Status, Q Low, Q High);

    internal static Result Trace(Snapshot? snapshot, Key expected, Point start, Point end, int cellBudget = 512, int workBudget = 8192)
    {
        if (snapshot is null) return new(Status.Missing);
        if (snapshot.Key != expected || !snapshot.Bounds.Matches(snapshot.Read)) return new(Status.Stale);
        if (cellBudget is <= 0 or > 512 || workBudget is <= 0 or > 8192) return new(Status.Invalid);
        var a = new[] { start.X, start.Y, start.Z }; var b = new[] { end.X, end.Y, end.Z };
        if (a.Concat(b).Any(x => !double.IsFinite(x))) return new(Status.Invalid);
        if (a.Concat(b).Any(x => x < 0 || x > 32)) return new(Status.Missing);
        if (start == end) return new(Status.Invalid);
        var cells = 0; var work = 0;
        try
        {
            _ = snapshot.Read(0, 0, 0); // Validate borrowed lease even if metadata would skip every sample.
            var p = a.Select(Q.From).ToArray(); var delta = b.Select(Q.From).Zip(p, (x, y) => x - y).ToArray();
            // Exact DDA event fractions: at most 99 axis-plane events plus endpoints.
            // Coalescing exact equal fractions advances every tied axis together.
            var events = new SortedSet<Q> { Zero, One };
            for (var axis = 0; axis < 3; axis++) if (delta[axis] != Zero)
                for (var plane = 0; plane <= 32; plane++)
                { var t = (new Q(plane) - p[axis]) / delta[axis]; if (t > Zero && t < One) events.Add(t); }
            var times = events.ToArray(); var initial = Candidates(p).First();
            var inside = Evaluate(Corners(snapshot, initial), p, initial) < Zero;
            for (var interval = 0; interval + 1 < times.Length; interval++)
            {
                var lo = times[interval]; var hi = times[interval + 1];
                var middle = p.Zip(delta, (x, d) => x + d * ((lo + hi) / Two)).ToArray();
                Root? nearest = null; int[]? hitCell = null; Q[]? hitCorners = null;
                foreach (var cell in Candidates(middle))
                {
                    if (++cells > cellBudget) return new(Status.BudgetExceeded, StartedInside: inside, Cells: cells, Work: work);
                    var node = snapshot.Bounds.Nodes[9 + cell[0] / 8 + cell[1] / 8 * 4 + cell[2] / 8 * 16];
                    // Sign-homogeneous is insufficient: nonnegative nodes may contain zero tangencies.
                    if (node.Min > 0 || node.Max < 0) continue;
                    var corners = Corners(snapshot, cell);
                    var coefficients = Polynomial(corners, p.Zip(delta, (x, d) => x + d * lo).ToArray(), delta.Select(d => d * (hi - lo)).ToArray(), cell);
                    var bernstein = new[] { coefficients[0], coefficients[0] + coefficients[1] / Three,
                        coefficients[0] + coefficients[1] * Two / Three + coefficients[2] / Three,
                        coefficients.Aggregate(Zero, (sum, x) => sum + x) };
                    var root = Search(bernstein, Zero, One, 0, ref work, workBudget);
                    if (root.Status == Status.BudgetExceeded) return new(Status.BudgetExceeded, StartedInside: inside, Cells: cells, Work: work);
                    if (root.Status == Status.Clear) continue;
                    if (nearest is null || root.Low < nearest.Value.Low || root.Status != Status.Hit && root.Low <= nearest.Value.High)
                    { nearest = root; hitCell = cell; hitCorners = corners; }
                }
                if (nearest is { } found)
                {
                    if (found.Status != Status.Hit) return new(found.Status, StartedInside: inside, Cells: cells, Work: work);
                    var fraction = lo + (hi - lo) * ((found.Low + found.High) / Two);
                    var point = p.Zip(delta, (x, d) => x + d * fraction).ToArray();
                    var normal = Gradient(hitCorners!, point, hitCell!);
                    var length = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
                    if (!double.IsFinite(length) || length == 0) return new(Status.Uncertain, StartedInside: inside, Cells: cells, Work: work);
                    var distance = Math.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Sum());
                    // Independent 53-bit top scaling has <2^-50 relative conversion error.
                    // Positions stay in [0,32], segment length <=sqrt(3)*32, so the 1e-12
                    // allowance exceeds conversion/endpoint arithmetic error in local cell units.
                    return new(Status.Hit, fraction.Double * distance, new(point[0].Double, point[1].Double, point[2].Double),
                        new(normal.X / length, normal.Y / length, normal.Z / length),
                        // Geometry uses adjacent closed cells; material belongs to the reported point's
                        // half-open containing cell, with the snapshot's upper boundary clamped inward.
                        snapshot.Material(Math.Clamp(point[0].Floor, 0, 31), Math.Clamp(point[1].Floor, 0, 31), Math.Clamp(point[2].Floor, 0, 31)),
                        (hi - lo).Double * (found.High - found.Low).Double * distance + 1e-12, inside, cells, work);
                }
            }
            return new(inside ? Status.Inside : Status.Clear, StartedInside: inside, Cells: cells, Work: work);
        }
        catch (ObjectDisposedException) { return new(Status.Disposed, Cells: cells, Work: work); }
        catch (ArgumentOutOfRangeException) { return new(Status.Missing, Cells: cells, Work: work); }
    }

    private static IEnumerable<int[]> Candidates(Q[] point)
    {
        static int[] Axis(Q value) => value.Integer ? new[] { value.Floor - 1, value.Floor }.Where(x => x is >= 0 and < 32).ToArray() : [value.Floor];
        foreach (var z in Axis(point[2])) foreach (var y in Axis(point[1])) foreach (var x in Axis(point[0])) yield return [x, y, z];
    }
    private static Q[] Corners(Snapshot snapshot, int[] cell)
    {
        var values = new Q[8];
        for (var i = 0; i < 8; i++) values[i] = new(snapshot.Read(cell[0] + (i & 1), cell[1] + (i >> 1 & 1), cell[2] + (i >> 2)));
        return values;
    }
    private static Q Evaluate(Q[] corners, Q[] point, int[] cell)
    {
        var result = Zero;
        for (var i = 0; i < 8; i++)
        {
            var term = corners[i];
            for (var axis = 0; axis < 3; axis++) { var v = point[axis] - new Q(cell[axis]); term *= (i & 1 << axis) == 0 ? One - v : v; }
            result += term;
        }
        return result;
    }
    private static Q[] Polynomial(Q[] corners, Q[] origin, Q[] delta, int[] cell)
    {
        var result = Enumerable.Repeat(Zero, 4).ToArray();
        for (var i = 0; i < 8; i++)
        {
            var term = new[] { corners[i], Zero, Zero, Zero };
            for (var axis = 0; axis < 3; axis++)
            {
                var offset = origin[axis] - new Q(cell[axis]); var slope = delta[axis];
                if ((i & 1 << axis) == 0) { offset = One - offset; slope = Zero - slope; }
                var next = Enumerable.Repeat(Zero, 4).ToArray();
                for (var degree = 0; degree <= axis; degree++) { next[degree] += term[degree] * offset; next[degree + 1] += term[degree] * slope; }
                term = next;
            }
            for (var degree = 0; degree < 4; degree++) result[degree] += term[degree];
        }
        return result;
    }
    private static Root Search(Q[] b, Q lo, Q hi, int depth, ref int work, int limit)
    {
        if (++work > limit) return new(Status.BudgetExceeded, lo, hi);
        if (b.All(x => x == Zero)) return new(Status.Uncertain, lo, hi);
        if (b[0] == Zero) return new(Status.Hit, lo, lo);
        var changes = 0; var sign = 0;
        foreach (var value in b) if (value.N.Sign != 0) { if (sign != 0 && value.N.Sign != sign) changes++; sign = value.N.Sign; }
        if (changes == 0) return b[3] == Zero ? new(Status.Hit, hi, hi) : new(Status.Clear, lo, hi);
        if (changes == 1 && hi - lo <= new Q(1, BigInteger.One << 40)) return new(Status.Hit, lo, hi);
        if (depth == 48) return new(Status.Uncertain, lo, hi);
        var a = (b[0] + b[1]) / Two; var c = (b[1] + b[2]) / Two; var d = (b[2] + b[3]) / Two;
        var e = (a + c) / Two; var f = (c + d) / Two; var g = (e + f) / Two; var mid = (lo + hi) / Two;
        var left = Search([b[0], a, e, g], lo, mid, depth + 1, ref work, limit);
        return left.Status != Status.Clear ? left : Search([g, f, d, b[3]], mid, hi, depth + 1, ref work, limit);
    }
    private static Point Gradient(Q[] corners, Q[] point, int[] cell)
    {
        var values = new double[3];
        for (var axis = 0; axis < 3; axis++)
        {
            var derivative = Zero;
            for (var i = 0; i < 8; i++)
            {
                var term = corners[i] * new Q((i & 1 << axis) == 0 ? -1 : 1);
                for (var other = 0; other < 3; other++) if (other != axis)
                { var v = point[other] - new Q(cell[other]); term *= (i & 1 << other) == 0 ? One - v : v; }
                derivative += term;
            }
            values[axis] = derivative.Double;
        }
        return new(values[0], values[1], values[2]);
    }
}

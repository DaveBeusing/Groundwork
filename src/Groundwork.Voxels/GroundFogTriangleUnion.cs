using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

/// <summary>Projected mesh-union geometry only. This grants no source, height,
/// near-clearance, opacity, lease or current-frame authority.</summary>
internal static class GroundFogTriangleUnion
{
    private const int Edge = VolumeGroundFogCoverage.Edge;

    // The caller must reserve this storage before allocating it. The helper owns
    // no array/cache and sorts the supplied scratch in place.
    internal static long ScratchBytes(int triangles) => triangles is >= 0 and <= VolumeGroundFogCoverage.MaximumTriangles
        ? checked(3L * triangles * Unsafe.SizeOf<BoundaryEdge>() + 4096) : -1;

    internal static bool TryCover(ReadOnlySpan<PlanetVolumeMesh> meshes, NorthGroundFogFootprint footprint,
        double scale, Span<uint> words, Memory<BoundaryEdge> scratch, int maximumVisits, out int visits)
    {
        visits = 0;
        words.Clear();
        if (words.Length != 8 || maximumVisits is < 0 or > VolumeGroundFogCoverage.MaximumVisits || !double.IsFinite(scale) || scale <= 0 ||
            !double.IsFinite(footprint.MinimumRadiusMeters) || footprint.MinimumRadiusMeters <= 0 ||
            !double.IsFinite(footprint.MinimumU) || !double.IsFinite(footprint.MaximumU) ||
            !double.IsFinite(footprint.MinimumV) || !double.IsFinite(footprint.MaximumV) ||
            footprint.MinimumU < -1 || footprint.MaximumU > 1 || footprint.MinimumV < -1 || footprint.MaximumV > 1 ||
            !(footprint.MinimumU < footprint.MaximumU && footprint.MinimumV < footprint.MaximumV)) return false;
        int triangles = 0;
        foreach (var mesh in meshes)
        {
            if (mesh is null || mesh.Triangles.Length > VolumeGroundFogCoverage.MaximumTriangles - triangles) return false;
            triangles += mesh.Triangles.Length;
        }
        if (scratch.Length < triangles * 3) return false;
        Span<I> u = stackalloc I[Edge + 1], v = stackalloc I[Edge + 1];
        Span<I> pointU = stackalloc I[Edge], pointV = stackalloc I[Edge];
        if (!TryPlaceSides(footprint, u, v, pointU, pointV)) return false;

        Span<uint> witnessed = stackalloc uint[8], boundary = stackalloc uint[8];
        witnessed.Clear(); boundary.Clear();
        int edges;
        if (GroundFogTriangles.UsesWorkers(triangles)
            ? !TryCollectRanges(meshes, triangles, footprint, scale, scratch, maximumVisits, witnessed, out edges, out visits)
            : !TryCollect(meshes, 0, triangles, footprint, scale, scratch.Span, maximumVisits, witnessed, out edges, out visits))
            return false;
        var grouped = scratch.Span[..edges];
        grouped.Sort();
        for (int start = 0; start < edges;)
        {
            int end = start + 1;
            while (end < edges && grouped[start].CompareTo(grouped[end]) == 0) end++;
            if (end - start != 2 || grouped[start].Side != -grouped[start + 1].Side)
            {
                // Every uncertain, unmatched or nonmanifold edge stays a boundary
                // candidate. A closed AABB intentionally overrejects crossings.
                var box = Bounds.Of(grouped[start].A.Project(), grouped[start].B.Project());
                for (int y = 0; y < Edge; y++)
                for (int x = 0; x < Edge; x++)
                {
                    if (!box.Overlaps(u[x], u[x + 1], v[y], v[y + 1])) continue;
                    if (++visits > maximumVisits) return false;
                    int index = y * Edge + x;
                    boundary[index >> 5] |= 1u << (index & 31);
                }
            }
            start = end;
        }
        // Publish only after all grouping and boundary checks completed. The
        // caller must still intersect this result with its independent cone proof.
        for (int n = 0; n < words.Length; n++) words[n] = witnessed[n] & ~boundary[n];
        return true;
    }

    private static bool TryPlaceSides(NorthGroundFogFootprint footprint, Span<I> u, Span<I> v, Span<I> pointU, Span<I> pointV)
    {
        var uRange = new I(footprint.MaximumU) - new I(footprint.MinimumU);
        var vRange = new I(footprint.MaximumV) - new I(footprint.MinimumV);
        if (!uRange.Valid || !vRange.Valid || !double.IsNormal(uRange.Lo) || !double.IsNormal(vRange.Lo) ||
            uRange.Lo <= 0 || vRange.Lo <= 0) return false;
        for (int n = 0; n <= Edge; n++)
        {
            u[n] = new I(footprint.MinimumU) + uRange * new I(n / (double)Edge);
            v[n] = new I(footprint.MinimumV) + vRange * new I(n / (double)Edge);
            if (n == Edge) continue;
            // A fixed asymmetric point avoids the common square-mesh diagonal.
            pointU[n] = new I(footprint.MinimumU) + uRange * new I((n + .375) / Edge);
            pointV[n] = new I(footprint.MinimumV) + vRange * new I((n + .625) / Edge);
            if (pointU[n].Lo <= u[n].Hi || pointV[n].Lo <= v[n].Hi) return false;
        }
        for (int n = 0; n < Edge; n++)
            if (pointU[n].Hi >= u[n + 1].Lo || pointV[n].Hi >= v[n + 1].Lo) return false;
        return true;
    }

    private readonly record struct Collected(bool Complete, int Edges, int Visits, uint[] Witnessed);

    // Ranges are independent of each other: visits add up, witnesses combine, and the caller sorts all edges.
    // Each range fills the scratch that belongs to its own triangles.
    private static bool TryCollectRanges(ReadOnlySpan<PlanetVolumeMesh> meshes, int triangles, NorthGroundFogFootprint footprint,
        double scale, Memory<BoundaryEdge> scratch, int maximumVisits, Span<uint> witnessed, out int edges, out int visits)
    {
        var source = meshes.ToArray();
        var parts = new Collected[GroundFogTriangles.RangeCount(triangles)];
        Parallel.For(0, parts.Length, range =>
        {
            var (first, end) = GroundFogTriangles.Range(range, triangles);
            var words = new uint[8];
            var complete = TryCollect(source, first, end, footprint, scale, scratch.Span[(first * 3)..(end * 3)],
                maximumVisits, words, out var count, out var visited);
            parts[range] = new(complete, count, visited, words);
        });
        edges = 0;
        visits = 0;
        for (var range = 0; range < parts.Length; range++)
        {
            var part = parts[range];
            visits += part.Visits;
            if (!part.Complete || visits > maximumVisits) return false;
            var first = GroundFogTriangles.Range(range, triangles).First;
            scratch.Span.Slice(first * 3, part.Edges).CopyTo(scratch.Span[edges..]);
            edges += part.Edges;
            for (var word = 0; word < witnessed.Length; word++) witnessed[word] |= part.Witnessed[word];
        }
        return true;
    }

    private static bool TryCollect(ReadOnlySpan<PlanetVolumeMesh> meshes, int first, int end, NorthGroundFogFootprint footprint,
        double scale, Span<BoundaryEdge> scratch, int maximumVisits, Span<uint> witnessed, out int edges, out int visits)
    {
        edges = 0;
        visits = 0;
        Span<I> u = stackalloc I[Edge + 1], v = stackalloc I[Edge + 1];
        Span<I> pointU = stackalloc I[Edge], pointV = stackalloc I[Edge];
        if (!TryPlaceSides(footprint, u, v, pointU, pointV)) return false;
        double minimumU = u[0].Lo, maximumU = u[0].Hi, minimumV = v[0].Lo, maximumV = v[0].Hi;
        for (int n = 1; n <= Edge; n++)
        {
            minimumU = Math.Min(minimumU, u[n].Lo); maximumU = Math.Max(maximumU, u[n].Hi);
            minimumV = Math.Min(minimumV, v[n].Lo); maximumV = Math.Max(maximumV, v[n].Hi);
        }
        var outside = new GroundFogTriangles.Outside(minimumU, maximumU, minimumV, maximumV);
        int offset = 0;
        foreach (var mesh in meshes)
        foreach (ref readonly var triangle in GroundFogTriangles.Slice(mesh, first, end, ref offset))
        {
            if (!Vertex.TryCreate(mesh.Origin, triangle.A.Position, out var a) ||
                !Vertex.TryCreate(mesh.Origin, triangle.B.Position, out var b) ||
                !Vertex.TryCreate(mesh.Origin, triangle.C.Position, out var c)) return false;
            if (a.Y <= 0 || b.Y <= 0 || c.Y <= 0) return false;
            if (outside.Contains(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z)) continue;
            var pa = a.Project(); var pb = b.Project(); var pc = c.Project();
            bool projected = pa.Valid && pb.Valid && pc.Valid;
            var box = Bounds.Of(pa, pb, pc);
            uint columns = box.Columns(u), rows = box.Rows(v);
            // A decided triangle outside the footprint has no witness, visit or boundary cell.
            if (projected && (columns == 0 || rows == 0)) continue;
            if (!StaysAbove(a.Enclosed, b.Enclosed, c.Enclosed, scale, footprint.MinimumRadiusMeters))
                continue;
            if (!projected) return false;
            int orientation = Sign(Cross(pb.U - pa.U, pb.V - pa.V, pc.U - pa.U, pc.V - pa.V));
            if (orientation == 0) continue; // Cannot supply either a witness or a cancelling edge.
            // Equal edges share one box, so an edge outside the footprint has no effect either way.
            if (Reaches(pa, pb, u, v)) scratch[edges++] = new(a, b, orientation);
            if (Reaches(pb, pc, u, v)) scratch[edges++] = new(b, c, orientation);
            if (Reaches(pc, pa, u, v)) scratch[edges++] = new(c, a, orientation);
            for (uint row = rows; row != 0; row &= row - 1)
            for (uint column = columns; column != 0; column &= column - 1)
            {
                int y = BitOperations.TrailingZeroCount(row), x = BitOperations.TrailingZeroCount(column);
                if (++visits > maximumVisits) return false;
                int index = y * Edge + x;
                if ((witnessed[index >> 5] & (1u << (index & 31))) != 0) continue;
                var pu = pointU[x]; var pv = pointV[y];
                if (Sign(Cross(pb.U - pa.U, pb.V - pa.V, pu - pa.U, pv - pa.V)) == orientation &&
                    Sign(Cross(pc.U - pb.U, pc.V - pb.V, pu - pb.U, pv - pb.V)) == orientation &&
                    Sign(Cross(pa.U - pc.U, pa.V - pc.V, pu - pc.U, pv - pc.V)) == orientation)
                    witnessed[index >> 5] |= 1u << (index & 31);
            }
        }
        return true;
    }

    private static bool Reaches(Projected a, Projected b, ReadOnlySpan<I> u, ReadOnlySpan<I> v)
    {
        var box = Bounds.Of(a, b);
        return box.Columns(u) != 0 && box.Rows(v) != 0;
    }

    internal readonly struct BoundaryEdge : IComparable<BoundaryEdge>
    {
        internal readonly Vertex A, B;
        internal readonly int Side;
        internal BoundaryEdge(Vertex a, Vertex b, int side)
        {
            if (a.CompareTo(b) < 0) (A, B, Side) = (a, b, side);
            else (A, B, Side) = (b, a, -side);
        }
        public int CompareTo(BoundaryEdge other)
        {
            int first = A.CompareTo(other.A);
            return first != 0 ? first : B.CompareTo(other.B);
        }
    }

    internal readonly record struct Vertex(double X, double Y, double Z) : IComparable<Vertex>
    {
        internal static bool TryCreate(LatticeCoordinate origin, Vector3 local, out Vertex vertex)
        {
            vertex = default;
            if (Math.Abs((double)origin.X) > (1L << 40) || Math.Abs((double)origin.Y) > (1L << 40) ||
                Math.Abs((double)origin.Z) > (1L << 40) || !ExactAdd(origin.X, local.X, out var x) ||
                !ExactAdd(origin.Y, local.Y, out var y) || !ExactAdd(origin.Z, local.Z, out var z)) return false;
            vertex = new(x, y, z); return true;
        }
        private static bool ExactAdd(double a, double b, out double result)
        {
            result = a + b;
            if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(result)) return false;
            // Knuth TwoSum: only an exactly represented canonical endpoint may
            // participate in structural edge matching. No approximate welding.
            double bVirtual = result - a;
            double aVirtual = result - bVirtual;
            double bRoundoff = b - bVirtual;
            double aRoundoff = a - aVirtual;
            if (aRoundoff + bRoundoff != 0) return false;
            if (result == 0) result = 0; // Canonical positive zero.
            return true;
        }
        public int CompareTo(Vertex other)
        {
            int x = X.CompareTo(other.X); if (x != 0) return x;
            int y = Y.CompareTo(other.Y); return y != 0 ? y : Z.CompareTo(other.Z);
        }
        internal Point Enclosed => new(new(X), new(Y), new(Z));
        internal Projected Project() => new(new I(X) / new I(Y), new I(Z) / new I(Y));
    }

    internal readonly record struct Projected(I U, I V)
    { internal bool Valid => U.Valid && V.Valid; }
    private readonly record struct Bounds(double MinU, double MaxU, double MinV, double MaxV)
    {
        internal static Bounds Of(Projected a, Projected b) => new(Math.Min(a.U.Lo, b.U.Lo),
            Math.Max(a.U.Hi, b.U.Hi), Math.Min(a.V.Lo, b.V.Lo), Math.Max(a.V.Hi, b.V.Hi));
        internal static Bounds Of(Projected a, Projected b, Projected c) => new(Math.Min(a.U.Lo, Math.Min(b.U.Lo, c.U.Lo)),
            Math.Max(a.U.Hi, Math.Max(b.U.Hi, c.U.Hi)), Math.Min(a.V.Lo, Math.Min(b.V.Lo, c.V.Lo)), Math.Max(a.V.Hi, Math.Max(b.V.Hi, c.V.Hi)));
        internal uint Columns(ReadOnlySpan<I> sides) => Cells(sides, MinU, MaxU);
        internal uint Rows(ReadOnlySpan<I> sides) => Cells(sides, MinV, MaxV);
        // One bit per cell between consecutive sides, with the same comparisons as Overlaps.
        private static uint Cells(ReadOnlySpan<I> sides, double low, double high)
        {
            uint cells = 0;
            for (int n = 0; n < Edge; n++)
                if (!(high < sides[n].Lo || low > sides[n + 1].Hi)) cells |= 1u << n;
            return cells;
        }
        internal bool Overlaps(I u0, I u1, I v0, I v1) => !(MaxU < u0.Lo || MinU > u1.Hi || MaxV < v0.Lo || MinV > v1.Hi);
    }

    /// <summary>Whether the whole flat triangle lies outside the sphere of the given radius.</summary>
    /// <remarks>For any unit vector n, a point is at least dot(point, n) from the centre, and that value is
    /// smallest at a vertex. Two directions are tried: the chart axis, and the first vertex. The second
    /// stays tight away from the pole, where Y alone falls below the radius of the ground.</remarks>
    internal static bool StaysAbove(Point a, Point b, Point c, double scale, double minimumRadius)
    {
        var cells = new I(scale);
        if ((new I(Math.Min(a.Y.Lo, Math.Min(b.Y.Lo, c.Y.Lo))) * cells).Lo > minimumRadius) return true;
        var square = Dot(a, a);
        if (!square.Valid || square.Lo <= 0) return false;
        var length = new I(Math.BitIncrement(Math.Sqrt(square.Hi)));
        // The scale is positive, so the smaller product decides. Its strict sign rejects rounding doubt.
        double lowest = Math.Min(square.Lo, Math.Min(Dot(a, b).Lo, Dot(a, c).Lo));
        return Sign(new I(lowest) * cells - new I(minimumRadius) * length) > 0;
    }
    internal readonly record struct Point(I X, I Y, I Z);
    private static I Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static I Cross(I ax, I ay, I bx, I by) => ax * by - ay * bx;
    private static int Sign(I value) => !value.Valid ? 0 : value.Lo > 0 ? 1 : value.Hi < 0 ? -1 : 0;
    internal readonly record struct I(double Lo, double Hi)
    {
        internal I(double value) : this(value, value) { }
        internal bool Valid => double.IsFinite(Lo) && double.IsFinite(Hi) && Lo <= Hi;
        private static I Widen(double lo, double hi) => double.IsFinite(lo) && double.IsFinite(hi) && lo <= hi
            ? new(Math.BitDecrement(lo), Math.BitIncrement(hi)) : new(double.NaN);
        public static I operator +(I a, I b) => !a.Valid || !b.Valid ? new(double.NaN) : Widen(a.Lo + b.Lo, a.Hi + b.Hi);
        public static I operator -(I a, I b) => !a.Valid || !b.Valid ? new(double.NaN) : Widen(a.Lo - b.Hi, a.Hi - b.Lo);
        public static I operator *(I a, I b)
        {
            if (!a.Valid || !b.Valid) return new(double.NaN);
            double p = a.Lo * b.Lo, q = a.Lo * b.Hi, r = a.Hi * b.Lo, s = a.Hi * b.Hi;
            return Widen(Math.Min(Math.Min(p, q), Math.Min(r, s)), Math.Max(Math.Max(p, q), Math.Max(r, s)));
        }
        public static I operator /(I a, I b) => !a.Valid || !b.Valid || b.Lo <= 0 && b.Hi >= 0
            ? new(double.NaN) : a * Widen(1 / b.Hi, 1 / b.Lo);
    }
}

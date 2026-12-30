using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

/// <summary>Requested north-chart geometry (u=X/Y, v=Z/Y), not terrain heights or coverage authority.</summary>
/// <remarks>Only explicit engine preparation can issue bounds; a request never proves current-frame validity.</remarks>
public readonly record struct NorthGroundFogFootprint(double MinimumU, double MaximumU,
    double MinimumV, double MaximumV, double MinimumRadiusMeters);

/// <summary>Engine-issued sparse upper terrain bounds, never current-frame authority.</summary>
internal sealed class VolumeGroundFogCoverage
{
    internal const int Edge = 16, MaximumTriangles = 65536, MaximumVisits = 1048576;
    private readonly WeakReference<VolumeGeneration> _generation;
    private readonly VolumeOpticalCoverage _optical;
    private readonly double[] _heights = new double[Edge * Edge];
    private readonly uint[] _valid = new uint[8];
    // Optional optical proof only: 64-byte heights plus mask/prepared flag (72 bytes with alignment),
    // covered by the existing 4096-byte reservation; ordinary leases have no added storage.
    [InlineArray(CoarseCount)]
    private struct CoarseHeights { private float _element0; }
    private CoarseHeights _coarseHeights;
    private ushort _coarseMask;
    private bool _coarsePrepared;

    // Called only under the owning live lease gate. Transfer carries this same proof object.
    internal bool TryPrepareCoarse(VolumeGeneration generation)
    {
        if (!Matches(generation)) return false;
        if (_coarsePrepared) return true;
        Span<double> raw = stackalloc double[CoarseCount];
        if (!TryExportCoarse(generation, raw, _coarseHeights, out _, out var mask)) return false;
        _coarseMask = mask;
        _coarsePrepared = true; // mask 0 is a prepared result too.
        return true;
    }

    internal bool TryCopyPreparedCoarse(VolumeGeneration generation, Span<float> upperAltitudes,
        out NorthGroundFogFootprint footprint, out ushort validMask)
    {
        footprint = default;
        validMask = 0;
        if (upperAltitudes.Length < CoarseCount || !_coarsePrepared || !Matches(generation)) return false;
        ((ReadOnlySpan<float>)_coarseHeights).CopyTo(upperAltitudes);
        footprint = Footprint;
        validMask = _coarseMask;
        return true;
    }

    internal NorthGroundFogFootprint Footprint { get; }
    private VolumeGroundFogCoverage(VolumeGeneration generation, VolumeOpticalCoverage optical,
        NorthGroundFogFootprint footprint)
    {
        _generation = new(generation); _optical = optical; Footprint = footprint;
        Array.Fill(_heights, double.NegativeInfinity);
    }
    internal bool Matches(VolumeGeneration generation) => _generation.TryGetTarget(out var bound) &&
        ReferenceEquals(bound, generation) && _optical.Matches(generation);

    internal bool TryGetUpperAltitude(VolumeGeneration generation, int x, int y, out double altitude)
    {
        altitude = 0;
        if (!Matches(generation) || (uint)x >= Edge || (uint)y >= Edge) return false;
        int index = y * Edge + x;
        if ((_valid[index >> 5] & (1u << (index & 31))) == 0) return false;
        altitude = _heights[index]; return true;
    }

    internal const int CoarseEdge = 4, CoarseCount = CoarseEdge * CoarseEdge;

    /// <summary>Copies generation-bound geometric heights, not lease/frame authority or a conservative fog-density bound.</summary>
    /// <remarks>
    /// The caller owns both spans. The original double north-chart footprint is preserved: U=X/Y,
    /// V=Z/Y with Y strictly positive. Coarse boundaries are fine boundaries at indices 4*k.
    /// Rounding this footprint to F32 does not authorize neighbouring cells; native chart lookup
    /// requires a separate interval/membership proof. Unknown/unrepresentable cells have NaN values
    /// and a clear bit. The explicit mask is metadata, not a caller-supplied coverage assertion.
    /// Generation matching does not replace the lease/registration owner's live-frame checks.
    /// </remarks>
    internal bool TryExportCoarse(VolumeGeneration generation, Span<double> rawUpperAltitudes,
        Span<float> roundedUpperAltitudes, out NorthGroundFogFootprint footprint, out ushort validMask)
    {
        footprint = default; validMask = 0;
        if (rawUpperAltitudes.Length < CoarseCount || roundedUpperAltitudes.Length < CoarseCount ||
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(rawUpperAltitudes[..CoarseCount]).Overlaps(
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(roundedUpperAltitudes[..CoarseCount]))) return false;
        var raw = rawUpperAltitudes[..CoarseCount]; var rounded = roundedUpperAltitudes[..CoarseCount];
        raw.Fill(double.NaN); rounded.Fill(float.NaN);
        if (!Matches(generation)) return false;
        ushort mask = 0;
        for (int y = 0; y < CoarseEdge; y++)
        for (int x = 0; x < CoarseEdge; x++)
        {
            double upper = double.NegativeInfinity;
            bool known = true;
            for (int childY = 0; childY < 4 && known; childY++)
            for (int childX = 0; childX < 4; childX++)
            {
                int index = (y * 4 + childY) * Edge + x * 4 + childX;
                if ((_valid[index >> 5] & (1u << (index & 31))) == 0 || !double.IsFinite(_heights[index]))
                { known = false; break; }
                upper = Math.Max(upper, _heights[index]);
            }
            if (!known || !TryRoundUpperAltitude(upper, out var value)) continue;
            int coarse = y * CoarseEdge + x;
            raw[coarse] = upper; rounded[coarse] = value;
            mask |= (ushort)(1 << coarse);
        }
        if (!Matches(generation))
        { raw.Fill(double.NaN); rounded.Fill(float.NaN); return false; }
        footprint = Footprint; validMask = mask;
        return true;
    }

    // Numeric conversion only; this helper grants no coverage or lifetime authority.
    internal static bool TryRoundUpperAltitude(double upper, out float rounded)
    {
        rounded = float.NaN;
        if (!double.IsFinite(upper)) return false;
        float value = (float)upper;
        if (!float.IsFinite(value)) return false;
        if ((double)value < upper) value = MathF.BitIncrement(value);
        if (!float.IsFinite(value)) return false;
        rounded = value; return true;
    }

    internal static bool TryCreate(VolumeGeneration generation, VolumeOpticalCoverage optical,
        NorthGroundFogFootprint footprint, out VolumeGroundFogCoverage? result,
        VolumeStreamingCoordinator? scratchOwner = null)
    {
        result = null;
        if (!optical.Matches(generation) || !Valid(footprint) || generation.Artifacts is not { } artifacts)
            return false;
        long count = 0;
        foreach (var mesh in artifacts.Meshes)
        {
            if (Math.Abs((double)mesh.Origin.X) > (1L << 40) || Math.Abs((double)mesh.Origin.Y) > (1L << 40) ||
                Math.Abs((double)mesh.Origin.Z) > (1L << 40)) return false;
            count += mesh.Triangles.Length;
            if (count > MaximumTriangles) return false;
        }
        int triangles = (int)count;
        // All arithmetic below is interval-enclosed, including canonical origin addition.
        var built = new VolumeGroundFogCoverage(generation, optical, footprint);
        int visits;
        Span<uint> cones = stackalloc uint[8];
        FillCones(optical, footprint, cones);
        if (GroundFogTriangles.UsesWorkers(triangles)
            ? !TryScanRanges(artifacts.Meshes, triangles, optical, footprint, cones.ToArray(), built, out visits)
            : !TryScan(artifacts.Meshes, 0, triangles, optical, footprint, cones, built._heights, built._valid, out visits))
            return false;
        if (scratchOwner is not null && triangles > 0)
            built.TryEnhanceUnion(generation, optical, artifacts.Meshes, triangles, visits, cones, scratchOwner);
        if (!built._valid.Any(static word => word != 0)) return false;
        result = built; return true;
    }

    // The highest altitude and the witnesses of a cell do not depend on the order of the triangles.
    private static bool TryScanRanges(PlanetVolumeMesh[] meshes, int triangles, VolumeOpticalCoverage optical,
        NorthGroundFogFootprint footprint, uint[] cones, VolumeGroundFogCoverage built, out int visits)
    {
        int total = 0;
        bool complete = true;
        Parallel.For(0, GroundFogTriangles.RangeCount(triangles), range =>
        {
            var (first, end) = GroundFogTriangles.Range(range, triangles);
            Span<double> heights = stackalloc double[Edge * Edge];
            heights.Fill(double.NegativeInfinity);
            Span<uint> valid = stackalloc uint[8];
            valid.Clear();
            bool scanned = TryScan(meshes, first, end, optical, footprint, cones, heights, valid, out int visited);
            lock (built)
            {
                complete &= scanned;
                total += visited;
                for (int n = 0; n < heights.Length; n++) built._heights[n] = Math.Max(built._heights[n], heights[n]);
                for (int n = 0; n < valid.Length; n++) built._valid[n] |= valid[n];
            }
        });
        visits = total;
        return complete && total <= MaximumVisits;
    }

    private static bool TryScan(PlanetVolumeMesh[] meshes, int first, int end, VolumeOpticalCoverage optical,
        NorthGroundFogFootprint footprint, ReadOnlySpan<uint> cones, Span<double> heights, Span<uint> valid, out int visits)
    {
        visits = 0;
        // The cell sides depend only on the footprint. Evaluate each once.
        Span<Interval> sideU = stackalloc Interval[Edge + 1], sideV = stackalloc Interval[Edge + 1];
        FillSides(footprint, sideU, sideV);
        double minimumU = sideU[0].Low, maximumU = sideU[0].High, minimumV = sideV[0].Low, maximumV = sideV[0].High;
        for (int n = 1; n <= Edge; n++)
        {
            minimumU = Math.Min(minimumU, sideU[n].Low); maximumU = Math.Max(maximumU, sideU[n].High);
            minimumV = Math.Min(minimumV, sideV[n].Low); maximumV = Math.Max(maximumV, sideV[n].High);
        }
        var outside = new GroundFogTriangles.Outside(minimumU, maximumU, minimumV, maximumV);
        int offset = 0;
        foreach (var mesh in meshes)
        foreach (ref readonly var triangle in GroundFogTriangles.Slice(mesh, first, end, ref offset))
        {
            double ox = mesh.Origin.X, oy = mesh.Origin.Y, oz = mesh.Origin.Z;
            System.Numerics.Vector3 pa = triangle.A.Position, pb = triangle.B.Position, pc = triangle.C.Position;
            if (outside.Contains(ox + pa.X, oy + pa.Y, oz + pa.Z, ox + pb.X, oy + pb.Y, oz + pb.Z, ox + pc.X, oy + pc.Y, oz + pc.Z)) continue;
            var a = Point(mesh, pa); var b = Point(mesh, pb);
            var c = Point(mesh, pc);
            if (!a.Valid || !b.Valid || !c.Valid || a.Y.Low <= 0 || b.Y.Low <= 0 || c.Y.Low <= 0)
                return false;
            var ax = a.X / a.Y; var az = a.Z / a.Y;
            var bx = b.X / b.Y; var bz = b.Z / b.Y;
            var cx = c.X / c.Y; var cz = c.Z / c.Y;
            var radius = Interval.Max(a.Radius, Interval.Max(b.Radius, c.Radius)) * new Interval(optical.Descriptor.CellSizeMeters);
            if (!radius.Valid) return false;
            var altitude = Math.BitIncrement(radius.High - optical.Descriptor.RadiusMeters);
            // Most triangles lie outside the footprint and only need the checks above.
            uint columns = Overlaps(sideU, Math.Min(ax.Low, Math.Min(bx.Low, cx.Low)), Math.Max(ax.High, Math.Max(bx.High, cx.High)));
            if (columns == 0) continue;
            uint rows = Overlaps(sideV, Math.Min(az.Low, Math.Min(bz.Low, cz.Low)), Math.Max(az.High, Math.Max(bz.High, cz.High)));
            if (rows == 0) continue;
            bool above = GroundFogTriangleUnion.StaysAbove(a.Enclosed, b.Enclosed, c.Enclosed,
                optical.Descriptor.CellSizeMeters, footprint.MinimumRadiusMeters);
            int orientation = above ? Sign(Cross(bx - ax, bz - az, cx - ax, cz - az)) : 0;
            for (uint row = rows; row != 0; row &= row - 1)
            for (uint column = columns; column != 0; column &= column - 1)
            {
                int y = BitOperations.TrailingZeroCount(row), x = BitOperations.TrailingZeroCount(column);
                if (++visits > MaximumVisits) return false;
                int index = y * Edge + x;
                heights[index] = Math.Max(heights[index], altitude);
                // A full-cell projected triangle is a witness on every ray, if it stays above rLow.
                if (orientation == 0 || (cones[index >> 5] & (1u << (index & 31))) == 0) continue;
                bool inside = true;
                for (int corner = 0; corner < 4 && inside; corner++)
                {
                    var u = sideU[x + (corner & 1)]; var v = sideV[y + (corner >> 1)];
                    inside = Sign(Cross(bx - ax, bz - az, u - ax, v - az)) == orientation &&
                        Sign(Cross(cx - bx, cz - bz, u - bx, v - bz)) == orientation &&
                        Sign(Cross(ax - cx, az - cz, u - cx, v - cz)) == orientation;
                }
                if (inside) valid[index >> 5] |= 1u << (index & 31);
            }
        }
        return true;
    }

    private static void FillSides(NorthGroundFogFootprint footprint, Span<Interval> sideU, Span<Interval> sideV)
    {
        for (int n = 0; n <= Edge; n++)
        {
            sideU[n] = Boundary(footprint.MinimumU, footprint.MaximumU, n);
            sideV[n] = Boundary(footprint.MinimumV, footprint.MaximumV, n);
        }
    }

    private void TryEnhanceUnion(VolumeGeneration generation, VolumeOpticalCoverage optical,
        ReadOnlySpan<PlanetVolumeMesh> meshes, int triangles, int priorVisits, ReadOnlySpan<uint> cones,
        VolumeStreamingCoordinator owner)
    {
        // This optional scratch is independent of the retained 4096-byte proof.
        // Tight credits preserve the existing single-triangle results unchanged.
        int remaining = MaximumVisits - priorVisits;
        long bytes = GroundFogTriangleUnion.ScratchBytes(triangles);
        if (remaining <= 0 || bytes < 0 || !owner.TryChargeGroundFogScratch(generation, bytes)) return;
        try
        {
            // Only written entries are read. Clearing several megabytes would take longer than the scan.
            var scratch = GC.AllocateUninitializedArray<GroundFogTriangleUnion.BoundaryEdge>(checked(triangles * 3));
            Span<uint> union = stackalloc uint[8];
            if (!GroundFogTriangleUnion.TryCover(meshes, Footprint, optical.Descriptor.CellSizeMeters,
                    union, scratch, remaining, out _) || !Matches(generation)) return;
            // Union coverage replaces only the geometric witness. The same
            // radial fine-domain proof and all-triangle upper heights remain.
            for (int word = 0; word < _valid.Length; word++)
                _valid[word] |= union[word] & cones[word];
        }
        catch (Exception exception) when (exception is OutOfMemoryException ||
            exception is AggregateException workers && workers.InnerExceptions.All(static inner => inner is OutOfMemoryException))
        {
            // Optional visual preparation cannot invalidate existing sparse data.
        }
        finally { owner.ReleaseGroundFogScratch(bytes); }
    }

    private static bool Valid(NorthGroundFogFootprint f) => double.IsFinite(f.MinimumU) && double.IsFinite(f.MaximumU) &&
        double.IsFinite(f.MinimumV) && double.IsFinite(f.MaximumV) &&
        Math.Abs(f.MinimumU) <= 1 && Math.Abs(f.MaximumU) <= 1 && Math.Abs(f.MinimumV) <= 1 && Math.Abs(f.MaximumV) <= 1 &&
        f.MinimumU < f.MaximumU && f.MinimumV < f.MaximumV && double.IsFinite(f.MinimumRadiusMeters) && f.MinimumRadiusMeters > 0;

    private static Interval Boundary(double low, double high, int n) =>
        new Interval(low) + (new Interval(high) - new Interval(low)) * new Interval(n / 16d);

    // One bit per cell between consecutive sides. Undecidable NaN bounds overlap every cell.
    private static uint Overlaps(ReadOnlySpan<Interval> sides, double low, double high)
    {
        uint cells = 0;
        for (int n = 0; n < Edge; n++)
            if (!(high < sides[n].Low || low > sides[n + 1].High)) cells |= 1u << n;
        return cells;
    }

    private static void FillCones(VolumeOpticalCoverage optical, NorthGroundFogFootprint footprint, Span<uint> cones)
    {
        Span<Interval> sideU = stackalloc Interval[Edge + 1], sideV = stackalloc Interval[Edge + 1];
        FillSides(footprint, sideU, sideV);
        cones.Clear();
        for (int y = 0; y < Edge; y++)
        for (int x = 0; x < Edge; x++)
        {
            int index = y * Edge + x;
            if (ConeInside(optical, footprint.MinimumRadiusMeters, sideU[x], sideU[x + 1], sideV[y], sideV[y + 1]))
                cones[index >> 5] |= 1u << (index & 31);
        }
    }

    private static Interval Cross(Interval ax, Interval ay, Interval bx, Interval by) => ax * by - ay * bx;
    private static int Sign(Interval value) => !value.Valid ? 0 : value.Low > 0 ? 1 : value.High < 0 ? -1 : 0;
    private readonly record struct Position(Interval X, Interval Y, Interval Z)
    {
        internal bool Valid => X.Valid && Y.Valid && Z.Valid;
        internal GroundFogTriangleUnion.Point Enclosed => new(new(X.Low, X.High), new(Y.Low, Y.High), new(Z.Low, Z.High));
        internal Interval Radius => Interval.Sqrt(Interval.Square(X) + Interval.Square(Y) + Interval.Square(Z));
    }
    private static Position Point(PlanetVolumeMesh mesh, System.Numerics.Vector3 point) => new(
        new Interval(mesh.Origin.X) + new Interval(point.X), new Interval(mesh.Origin.Y) + new Interval(point.Y),
        new Interval(mesh.Origin.Z) + new Interval(point.Z));

    private static bool ConeInside(VolumeOpticalCoverage coverage, double lowRadius,
        Interval u0, Interval u1, Interval v0, Interval v1)
    {
        if (lowRadius >= coverage.MeshOuterRadiusMeters) return false;
        var u = new Interval(u0.Low, u1.High); var v = new Interval(v0.Low, v1.High);
        var norm = Interval.Sqrt(new Interval(1) + Interval.Square(u) + Interval.Square(v));
        var radial = new Interval(lowRadius, coverage.MeshOuterRadiusMeters) / new Interval(coverage.Descriptor.CellSizeMeters);
        var x = radial * (u / norm); var y = radial / norm; var z = radial * (v / norm);
        return x.Valid && y.Valid && z.Valid &&
            x.Low >= coverage.FineMinimum.X && x.High <= coverage.FineMaximum.X &&
            y.Low >= coverage.FineMinimum.Y && y.High <= coverage.FineMaximum.Y &&
            z.Low >= coverage.FineMinimum.Z && z.High <= coverage.FineMaximum.Z;
    }

    // Every primitive encloses the exact real result. Strict predicates reject
    // uncertain signs; no epsilon grants coverage. Invalid infinities reject.
    private readonly record struct Interval(double Low, double High)
    {
        internal Interval(double value) : this(value, value) { }
        internal bool Valid => double.IsFinite(Low) && double.IsFinite(High) && Low <= High;
        private static Interval Widen(double low, double high) => double.IsFinite(low) && double.IsFinite(high) && low <= high
            ? new(Math.BitDecrement(low), Math.BitIncrement(high)) : new(double.NaN);
        public static Interval operator +(Interval a, Interval b) => !a.Valid || !b.Valid ? new(double.NaN) : Widen(a.Low + b.Low, a.High + b.High);
        public static Interval operator -(Interval a, Interval b) => !a.Valid || !b.Valid ? new(double.NaN) : Widen(a.Low - b.High, a.High - b.Low);
        public static Interval operator *(Interval a, Interval b)
        {
            if (!a.Valid || !b.Valid) return new(double.NaN);
            double p = a.Low * b.Low, q = a.Low * b.High, r = a.High * b.Low, s = a.High * b.High;
            return Widen(Math.Min(Math.Min(p, q), Math.Min(r, s)), Math.Max(Math.Max(p, q), Math.Max(r, s)));
        }
        public static Interval operator /(Interval a, Interval b) => !a.Valid || !b.Valid || b.Low <= 0 && b.High >= 0
            ? new(double.NaN) : a * Widen(1 / b.High, 1 / b.Low);
        internal static Interval Square(Interval a) => !a.Valid ? new(double.NaN) : a.Low <= 0 && a.High >= 0
            ? new(0, Math.BitIncrement(Math.Max(a.Low * a.Low, a.High * a.High)))
            : Widen(Math.Min(a.Low * a.Low, a.High * a.High), Math.Max(a.Low * a.Low, a.High * a.High));
        internal static Interval Sqrt(Interval a) => !a.Valid || a.High < 0 ? new(double.NaN) : Widen(Math.Sqrt(Math.Max(0, a.Low)), Math.Sqrt(a.High));
        internal static Interval Max(Interval a, Interval b) => !a.Valid || !b.Valid ? new(double.NaN) : new(Math.Max(a.Low, b.Low), Math.Max(a.High, b.High));
    }
}

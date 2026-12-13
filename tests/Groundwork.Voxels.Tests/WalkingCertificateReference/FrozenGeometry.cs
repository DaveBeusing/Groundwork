using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

// Frozen source VolumeCollision.cs SHA256 BF8C763F1AC73060E41BD4B5C867B2213ABF2BB2183152E52FC3095C3E9CE3B0
// Frozen source VolumeCollisionBlocks.cs SHA256 2A0EA5D1CFEA9D67D553054140C1B936F7EA8AFB0C78F91568E45615C789031D
// Frozen source VolumeCollisionFaceCertificate.cs SHA256 61D9D6D5104CB1DF0C05DDC9F21AC8C6AD165D96FB7C41FEFD6A471A2FB8A179
// Frozen source VolumeCollisionWalkingHullProof.cs SHA256 5E52CFB87DE71CD5529AA54D54CDB856307D2A532D4EEFCCC04B648A098C5732
// Frozen source VolumeCollisionWalkingEligibilityWitness.cs SHA256 C253FC21D23A1EF21FD28D875B41F23E51FDE2AE398405C887082E97E724D13E
internal readonly record struct ReferenceVector(double X, double Y, double Z)
{
    public ReferenceVector(PlanetVector p) : this(p.X, p.Y, p.Z) { }
    public PlanetVector Planet => new(X, Y, Z);
    public double Length => Math.Sqrt(Dot(this, this));
    public bool Finite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
    public static ReferenceVector operator +(ReferenceVector a, ReferenceVector b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static ReferenceVector operator -(ReferenceVector a, ReferenceVector b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static ReferenceVector operator *(ReferenceVector a, double b) => new(a.X * b, a.Y * b, a.Z * b);
    public static ReferenceVector operator /(ReferenceVector a, double b) => a * (1 / b);
    public static double Dot(ReferenceVector a, ReferenceVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static ReferenceVector Cross(ReferenceVector a, ReferenceVector b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
internal readonly record struct ReferenceQueryBounds
{
    internal ReferenceVector Minimum { get; }
    internal ReferenceVector Maximum { get; }
    // Get-only cached domain: default(struct) deliberately cannot authorize the axis proof.
    internal bool AllowsAxisProof { get; }
    internal ReferenceQueryBounds(ReferenceVector minimum,ReferenceVector maximum)
    {
        Minimum=minimum; Maximum=maximum;
        AllowsAxisProof=minimum.Finite && maximum.Finite &&
            Math.Max(Math.Max(Math.Abs(minimum.X),Math.Abs(minimum.Y)),Math.Abs(minimum.Z))<=1024 &&
            Math.Max(Math.Max(Math.Abs(maximum.X),Math.Abs(maximum.Y)),Math.Abs(maximum.Z))<=1024;
    }
    internal static ReferenceQueryBounds Create(ReferenceVector a, ReferenceVector b) => new(
        new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Min(a.Z,b.Z)),
        new(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y),Math.Max(a.Z,b.Z)));
}
internal sealed class WalkingHullProjectionDiagnostic
{
    internal double? Threshold, NormLow, NormHigh, ProjectionLow, ProjectionHigh;
    internal int? Corner, Vertex;
    internal PlanetVector? CornerLow, CornerHigh, VertexLocal;
}
internal readonly record struct WalkingHullProjectionWitness(bool KernelAvailable, bool? KernelReturnedClear,
    string KernelReason, double? ReturnedPrefixMinimumLower, double? Threshold,
    double? NormLow, double? NormHigh, int? FirstFailedCorner, int? FirstFailedVertex,
    double? CurrentProjectionLow, double? CurrentProjectionHigh,
    PlanetVector? CornerLow, PlanetVector? CornerHigh, PlanetVector? VertexLocal);
internal readonly record struct WalkingHullTriangle(ReferenceVector A,ReferenceVector B,ReferenceVector C);

internal readonly record struct ReferenceBlock(ReferenceVector Minimum,ReferenceVector Maximum)
{
    internal bool CannotImprove(ReferenceVector offset, in ReferenceQueryBounds query, double nearest, double radius)
    {
        if (!double.IsFinite(nearest) || !Minimum.Finite || !Maximum.Finite) return false;
        var low = Minimum + offset; var high = Maximum + offset;
        if (!low.Finite || !high.Finite || Math.Max(Math.Max(Math.Abs(low.X),Math.Abs(low.Y)),Math.Abs(low.Z)) > 1024 ||
            Math.Max(Math.Max(Math.Abs(high.X),Math.Abs(high.Y)),Math.Abs(high.Z)) > 1024) return false;
        return CannotImproveTranslated(low,high,in query,nearest,radius,axisEarly:false);
    }
    private static bool CannotImproveTranslated(ReferenceVector low,ReferenceVector high,
        in ReferenceQueryBounds query,double nearest,double radius,bool axisEarly)
    {
        // This is the unchanged scalar threshold. The checked oracle passes axisEarly=false.
        double threshold=Math.Max(nearest + 1e-10, radius) + 1e-7;
        bool proveAxis=axisEarly && query.AllowsAxisProof;
        double axisGuard=threshold+1e-10;
        double x = Gap(query.Minimum.X,query.Maximum.X,low.X,high.X);
        if(proveAxis && AxisSeparates(x,axisGuard)) return true;
        double y = Gap(query.Minimum.Y,query.Maximum.Y,low.Y,high.Y);
        if(proveAxis && AxisSeparates(y,axisGuard)) return true;
        double z = Gap(query.Minimum.Z,query.Maximum.Z,low.Z,high.Z);
        if(proveAxis && AxisSeparates(z,axisGuard)) return true;
        // Bounded plan-local coordinates are at most 256 cells; expand by orders of magnitude
        // more than arithmetic roundoff, preserving the original 1e-10 transition tie.
        var lower = Math.Sqrt(x*x+y*y+z*z);
        return double.IsFinite(lower) && lower > threshold;
        static double Gap(double a, double b, double low, double high) => Math.Max(0, Math.Max(low-b,a-high));
        // Both immutable domains are finite within +/-1024, hence all gaps are <=2048.
        // For g>=1e-7 the rounded scalar lower is >=g-4.55e-13. This larger guard
        // therefore permits only answers already true in the original sqrt predicate.
        static bool AxisSeparates(double gap,double guard) => gap>=1e-7 && gap<=4096 && gap>guard;
    }
}

internal readonly record struct ReferenceTriangleBounds(System.Numerics.Vector3 Minimum,System.Numerics.Vector3 Maximum)
{
    internal static ReferenceTriangleBounds Create(in VolumeTriangle triangle) => new(
        System.Numerics.Vector3.Min(triangle.A.Position,
            System.Numerics.Vector3.Min(triangle.B.Position, triangle.C.Position)),
        System.Numerics.Vector3.Max(triangle.A.Position,
            System.Numerics.Vector3.Max(triangle.B.Position, triangle.C.Position)));
    internal bool CannotImprove(ReferenceVector offset, in ReferenceQueryBounds query, double nearest, double radius) =>
        new ReferenceBlock(new(Minimum.X,Minimum.Y,Minimum.Z),new(Maximum.X,Maximum.Y,Maximum.Z))
            .CannotImprove(offset,in query,nearest,radius);
}

internal static partial class FrozenCertificate
{
    private static ReferenceVector Vertex(ReferenceVector offset, System.Numerics.Vector3 p) =>
        new(offset.X + p.X, offset.Y + p.Y, offset.Z + p.Z);

    private static bool Intersect(ReferenceVector p, ReferenceVector d, ReferenceVector a, ReferenceVector b, ReferenceVector c, out double t)
    {
        var e = b - a; var f = c - a; var h = ReferenceVector.Cross(d, f); var det = ReferenceVector.Dot(e, h);
        t = 0;
        if (Math.Abs(det) < 1e-14) return false;
        var s = p - a; var u = ReferenceVector.Dot(s, h) / det;
        var q = ReferenceVector.Cross(s, e); var v = ReferenceVector.Dot(d, q) / det;
        t = ReferenceVector.Dot(f, q) / det;
        return u >= -1e-10 && v >= -1e-10 && u + v <= 1 + 1e-10 && t >= 0 && t <= 1;
    }

    private static double SegmentTriangle(ReferenceVector a, ReferenceVector b, ReferenceVector x, ReferenceVector y, ReferenceVector z, out ReferenceVector separation, bool pointFastPath = false)
    {
        // Bit-identical finite positive endpoints give an exactly +0 axis. Intersect cannot
        // accept that axis, and repeating Closest at b cannot strictly improve its result.
        var point = pointFastPath && a.Finite && a.X > 0 && a.Y > 0 && a.Z > 0 &&
            BitConverter.DoubleToInt64Bits(a.X) == BitConverter.DoubleToInt64Bits(b.X) &&
            BitConverter.DoubleToInt64Bits(a.Y) == BitConverter.DoubleToInt64Bits(b.Y) &&
            BitConverter.DoubleToInt64Bits(a.Z) == BitConverter.DoubleToInt64Bits(b.Z);
        if (!point && Intersect(a, b - a, x, y, z, out _)) { separation = default; return 0; }
        separation = a - Closest(a, x, y, z);
        var best = ReferenceVector.Dot(separation, separation);
        if (point)
        {
            // Rounded edge candidates can still beat Closest, even for a point axis.
            Keep(PointSegment(a, x, y), ref best, ref separation);
            Keep(PointSegment(a, y, z), ref best, ref separation);
            Keep(PointSegment(a, z, x), ref best, ref separation);
        }
        else
        {
            Keep(b - Closest(b, x, y, z), ref best, ref separation);
            Keep(Segments(a, b, x, y), ref best, ref separation);
            Keep(Segments(a, b, y, z), ref best, ref separation);
            Keep(Segments(a, b, z, x), ref best, ref separation);
        }
        return Math.Sqrt(Math.Max(0, best));
    }

    private static ReferenceVector PointSegment(ReferenceVector a, ReferenceVector c, ReferenceVector d)
    {
        var u = default(ReferenceVector); var v = d - c; var w = a - c;
        var bb = ReferenceVector.Dot(u, v); var cc = ReferenceVector.Dot(v, v); var ee = ReferenceVector.Dot(v, w);
        // Preserve the original signed-zero/NaN arithmetic, including bb * 0 and a + u * 0.
        var t = cc == 0 ? 0 : Math.Clamp((bb * 0d + ee) / cc, 0, 1);
        return a + u * 0d - (c + v * t);
    }

    private static void Keep(ReferenceVector v, ref double best, ref ReferenceVector result)
    { var squared = ReferenceVector.Dot(v, v); if (squared < best) { best = squared; result = v; } }

    private static ReferenceVector Closest(ReferenceVector p, ReferenceVector a, ReferenceVector b, ReferenceVector c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a; var d1 = ReferenceVector.Dot(ab, ap); var d2 = ReferenceVector.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b; var d3 = ReferenceVector.Dot(ab, bp); var d4 = ReferenceVector.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c; var d5 = ReferenceVector.Dot(ab, cp); var d6 = ReferenceVector.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
        var sum = va + vb + vc;
        if (sum <= 0) return a; // Degenerate input cannot produce an unbounded division.
        return a + ab * (vb / sum) + ac * (vc / sum);
    }

    private static ReferenceVector Segments(ReferenceVector a, ReferenceVector b, ReferenceVector c, ReferenceVector d)
    {
        var u = b - a; var v = d - c; var w = a - c;
        var aa = ReferenceVector.Dot(u, u); var bb = ReferenceVector.Dot(u, v); var cc = ReferenceVector.Dot(v, v);
        var dd = ReferenceVector.Dot(u, w); var ee = ReferenceVector.Dot(v, w); var denom = aa * cc - bb * bb;
        var s = aa == 0 ? 0 : Math.Clamp(denom > 1e-20 ? (bb * ee - cc * dd) / denom : -dd / aa, 0, 1);
        var t = cc == 0 ? 0 : Math.Clamp((bb * s + ee) / cc, 0, 1);
        s = aa == 0 ? 0 : Math.Clamp((bb * t - dd) / aa, 0, 1);
        return a + u * s - (c + v * t);
    }

    private static FaceIntervalVector FacePosition(ReferenceVector a,ReferenceVector d,double fraction) =>
        FaceIntervalVector.Point(a)+FaceIntervalVector.Point(d)*FaceInterval.Point(fraction);

    private static FaceInterval FaceInterpolationError(ReferenceVector a,ReferenceVector d,double first,double last)
    {
        // A whole ULP per rounded multiply and add encloses their error (including
        // subnormals). The magnitude bounds cover every t in [first,last].
        static FaceInterval Coordinate(double origin,double direction,double first,double last)
        {
            double product=Math.Max(Math.Abs(direction*first),Math.Abs(direction*last));
            product=Math.BitIncrement(product);
            double sum=(FaceInterval.Point(Math.Abs(origin))+FaceInterval.Point(product)).High;
            if(!double.IsFinite(sum)) return new(double.NaN,double.NaN);
            double pe=Math.BitIncrement(product)-product;
            double se=Math.BitIncrement(sum)-sum;
            return FaceInterval.Point(pe)+FaceInterval.Point(se);
        }
        var x=Coordinate(a.X,d.X,first,last); var y=Coordinate(a.Y,d.Y,first,last); var z=Coordinate(a.Z,d.Z,first,last);
        // Both the starting sample and any later interpolated sample may round:
        // |fl(a+d*t)-fl(a+d*t0)| <= |d|*|t-t0| + E(t) + E(t0).
        return (x*x+y*y+z*z).Sqrt()*FaceInterval.Point(2);
    }

    private readonly record struct FaceInterval(double Low,double High)
    {
        internal bool Finite => double.IsFinite(Low)&&double.IsFinite(High)&&Low<=High;
        internal bool Positive => Finite&&Low>0;
        internal static FaceInterval Point(double value)=>new(value,value);
        public static FaceInterval operator +(FaceInterval a,FaceInterval b)=>new(Math.BitDecrement(a.Low+b.Low),Math.BitIncrement(a.High+b.High));
        public static FaceInterval operator -(FaceInterval a)=>new(-a.High,-a.Low);
        public static FaceInterval operator -(FaceInterval a,FaceInterval b)=>a+-b;
        public static FaceInterval operator *(FaceInterval a,FaceInterval b)
        {
            double aa=a.Low*b.Low,ab=a.Low*b.High,ba=a.High*b.Low,bb=a.High*b.High;
            return new(Math.BitDecrement(Math.Min(Math.Min(aa,ab),Math.Min(ba,bb))),Math.BitIncrement(Math.Max(Math.Max(aa,ab),Math.Max(ba,bb))));
        }
        public static FaceInterval operator /(FaceInterval a,FaceInterval b) => !b.Positive
            ?new(double.NaN,double.NaN):a*new FaceInterval(Math.BitDecrement(1/b.High),Math.BitIncrement(1/b.Low));
        internal FaceInterval Sqrt()=>!Finite||High<0?new(double.NaN,double.NaN):
            new(Math.Max(0,Math.BitDecrement(Math.Sqrt(Math.Max(0,Low)))),Math.BitIncrement(Math.Sqrt(High)));
    }

    private readonly record struct FaceIntervalVector(FaceInterval X,FaceInterval Y,FaceInterval Z)
    {
        internal static FaceIntervalVector Point(ReferenceVector v)=>new(FaceInterval.Point(v.X),FaceInterval.Point(v.Y),FaceInterval.Point(v.Z));
        public static FaceIntervalVector operator +(FaceIntervalVector a,FaceIntervalVector b)=>new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
        public static FaceIntervalVector operator -(FaceIntervalVector a)=>new(-a.X,-a.Y,-a.Z);
        public static FaceIntervalVector operator -(FaceIntervalVector a,FaceIntervalVector b)=>a+-b;
        public static FaceIntervalVector operator *(FaceIntervalVector a,FaceInterval b)=>new(a.X*b,a.Y*b,a.Z*b);
        internal static FaceInterval Dot(FaceIntervalVector a,FaceIntervalVector b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        internal static FaceIntervalVector Cross(FaceIntervalVector a,FaceIntervalVector b)=>new(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
    }

    private static bool HullTriangleProjection(in WalkingHullMotion motion,
        ReferenceVector x, ReferenceVector y, ReferenceVector z, ReferenceVector axis,
        out double lower, out string reason

        , WalkingHullProjectionDiagnostic? diagnostic = null

    )
    {
        lower = double.PositiveInfinity;
        reason = "StrictHullSeparation";

        if (diagnostic is not null) diagnostic.Threshold = motion.Threshold;

        if (!x.Finite || !y.Finite || !z.Finite || !axis.Finite)
        { reason = "NonfiniteVertexOrAxis"; return false; }
        var iv = FaceIntervalVector.Point(axis);
        var norm = FaceIntervalVector.Dot(iv, iv).Sqrt();

        if (diagnostic is not null) { diagnostic.NormLow = norm.Low; diagnostic.NormHigh = norm.High; }

        if (!norm.Positive) { reason = "NonpositiveAxisNorm"; return false; }
        var ix = FaceIntervalVector.Point(x);
        var iy = FaceIntervalVector.Point(y);
        var iz = FaceIntervalVector.Point(z);
        var face = FaceIntervalVector.Cross(iy - ix, iz - ix);
        if (!FaceIntervalVector.Dot(face, face).Sqrt().Positive)
        { reason = "UncertainOrDegenerateTriangle"; return false; }
        Span<FaceIntervalVector> corners = stackalloc FaceIntervalVector[4]
            { motion.A0, motion.A1, motion.B0, motion.B1 };
        Span<FaceIntervalVector> vertices = stackalloc FaceIntervalVector[3] { ix, iy, iz };
        for (var corner = 0; corner < corners.Length; corner++)
        for (var vertex = 0; vertex < vertices.Length; vertex++)
        {
            var projected = FaceIntervalVector.Dot(corners[corner] - vertices[vertex], iv) / norm;

            if (diagnostic is not null)
            {
                diagnostic.Corner = corner; diagnostic.Vertex = vertex;
                diagnostic.ProjectionLow = projected.Low; diagnostic.ProjectionHigh = projected.High;
                diagnostic.CornerLow = new(corners[corner].X.Low, corners[corner].Y.Low, corners[corner].Z.Low);
                diagnostic.CornerHigh = new(corners[corner].X.High, corners[corner].Y.High, corners[corner].Z.High);
                diagnostic.VertexLocal = vertex == 0 ? x.Planet : vertex == 1 ? y.Planet : z.Planet;
            }

            if (!projected.Finite) { reason = "NonfiniteProjection"; return false; }
            lower = Math.Min(lower, projected.Low);
            if (!(projected.Low > motion.Threshold))
            { reason = "HullSupportNotStrictlyAboveThreshold"; return false; }
        }
        return true;
    }




    private static bool HullFiniteInput(ReferenceVector a, ReferenceVector b,
        ReferenceVector da, ReferenceVector db, double radius) =>
        a.Finite && b.Finite && da.Finite && db.Finite && double.IsFinite(da.Length) && double.IsFinite(db.Length) &&
        double.IsFinite(radius) && radius > 0 && radius <= 32 && (b - a).Length <= 64;
    private readonly record struct WalkingHullMotion(FaceIntervalVector A0, FaceIntervalVector A1,
        FaceIntervalVector B0, FaceIntervalVector B1, double Threshold);
}

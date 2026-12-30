using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Voxels;

// Query endpoints are immutable during each advancement iteration.
internal readonly record struct VolumeCollisionQueryBounds
{
    internal CollisionVector Minimum { get; }
    internal CollisionVector Maximum { get; }
    // Get-only cached domain: default(struct) deliberately cannot authorize the axis proof.
    internal bool AllowsAxisProof { get; }
    internal VolumeCollisionQueryBounds(CollisionVector minimum,CollisionVector maximum)
    {
        Minimum=minimum; Maximum=maximum;
        AllowsAxisProof=minimum.Finite && maximum.Finite &&
            Math.Max(Math.Max(Math.Abs(minimum.X),Math.Abs(minimum.Y)),Math.Abs(minimum.Z))<=1024 &&
            Math.Max(Math.Max(Math.Abs(maximum.X),Math.Abs(maximum.Y)),Math.Abs(maximum.Z))<=1024;
    }
    internal static VolumeCollisionQueryBounds Create(CollisionVector a, CollisionVector b) => new(
        new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Min(a.Z,b.Z)),
        new(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y),Math.Max(a.Z,b.Z)));
}

// Original-order blocks: acceleration never changes logical work charging or tie order.
internal readonly record struct VolumeCollisionBlock(CollisionVector Minimum, CollisionVector Maximum)
{
    internal const int Length = 32;
    internal static VolumeCollisionBlock[][] Build(PlanetVolumeMesh[] meshes, VolumeArtifacts? donor = null)
    {
        var result = new VolumeCollisionBlock[meshes.Length][];
        for (int m = 0; m < meshes.Length; m++)
        {
            if (donor?.SharesCollision(m, meshes[m]) == true)
            {
                result[m] = donor.CollisionBlocks[m];
                continue;
            }
            var triangles = meshes[m].Triangles;
            var blocks = new VolumeCollisionBlock[(triangles.Length + Length - 1) / Length];
            for (int b = 0; b < blocks.Length; b++)
            {
                var low = new CollisionVector(double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity);
                var high = new CollisionVector(double.NegativeInfinity,double.NegativeInfinity,double.NegativeInfinity);
                for (int t = b*Length; t < Math.Min(triangles.Length,(b+1)*Length); t++)
                {
                    Include(triangles[t].A.Position); Include(triangles[t].B.Position); Include(triangles[t].C.Position);
                }
                blocks[b] = new(low, high);
                void Include(System.Numerics.Vector3 p)
                {
                    low = new(Math.Min(low.X,p.X),Math.Min(low.Y,p.Y),Math.Min(low.Z,p.Z));
                    high = new(Math.Max(high.X,p.X),Math.Max(high.Y,p.Y),Math.Max(high.Z,p.Z));
                }
            }
            result[m] = blocks;
        }
        return result;
    }

    internal bool CannotImprove(CollisionVector offset, CollisionVector a, CollisionVector b, double nearest, double radius) =>
        CannotImprove(offset, VolumeCollisionQueryBounds.Create(a,b), nearest, radius);

    internal bool CannotImprove(CollisionVector offset, in VolumeCollisionQueryBounds query, double nearest, double radius)
    {
        if (!double.IsFinite(nearest) || !Minimum.Finite || !Maximum.Finite) return false;
        var low = Minimum + offset; var high = Maximum + offset;
        if (!low.Finite || !high.Finite || Math.Max(Math.Max(Math.Abs(low.X),Math.Abs(low.Y)),Math.Abs(low.Z)) > 1024 ||
            Math.Max(Math.Max(Math.Abs(high.X),Math.Abs(high.Y)),Math.Abs(high.Z)) > 1024) return false;
        return CannotImproveTranslated(low,high,in query,nearest,radius,axisEarly:false);
    }

    // Only the immutable builder-owned hierarchy root may certify this for its contained
    // descendants. Rounded addition is monotone, so translating any contained child bound
    // by the same finite offset stays inside these finite translated extrema.
    internal bool HasFiniteTranslatedDomain(CollisionVector offset)
    {
        if(!Minimum.Finite || !Maximum.Finite || Minimum.X>Maximum.X || Minimum.Y>Maximum.Y || Minimum.Z>Maximum.Z)
            return false;
        var low=Minimum+offset; var high=Maximum+offset;
        return low.Finite && high.Finite &&
            Math.Max(Math.Max(Math.Abs(low.X),Math.Abs(low.Y)),Math.Abs(low.Z))<=1024 &&
            Math.Max(Math.Max(Math.Abs(high.X),Math.Abs(high.Y)),Math.Abs(high.Z))<=1024;
    }

    /// <summary>Vector form of CannotImproveValidated for the caller's validated domain and threshold.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool CannotImproveValidated(in VolumeCollisionTriangleQuery query, double threshold) =>
        query.Exceeds(VolumeCollisionTriangleQuery.Load(Minimum) + query.Offset,
            VolumeCollisionTriangleQuery.Load(Maximum) + query.Offset, threshold);

    // The caller has proved this bound belongs to a validated immutable root domain.
    // Keep nearest's finite guard and ALL original gap/sqrt/threshold arithmetic.
    internal bool CannotImproveValidated(CollisionVector offset,in VolumeCollisionQueryBounds query,double nearest,double radius)
    {
        if(!double.IsFinite(nearest)) return false;
        var low=Minimum+offset; var high=Maximum+offset;
        return CannotImproveTranslated(low,high,in query,nearest,radius,axisEarly:true);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool CannotImproveTranslated(CollisionVector low,CollisionVector high,
        in VolumeCollisionQueryBounds query,double nearest,double radius,bool axisEarly)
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

// Compact local float bounds preserve the exact stored position extrema; conversion to double is exact.
internal readonly record struct VolumeCollisionTriangleBounds(System.Numerics.Vector3 Minimum, System.Numerics.Vector3 Maximum)
{
    // Same local float extrema and operand order as the former generation-owned array builder.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static VolumeCollisionTriangleBounds Create(in VolumeTriangle triangle) => new(
        System.Numerics.Vector3.Min(triangle.A.Position,
            System.Numerics.Vector3.Min(triangle.B.Position, triangle.C.Position)),
        System.Numerics.Vector3.Max(triangle.A.Position,
            System.Numerics.Vector3.Max(triangle.B.Position, triangle.C.Position)));
    // True only when every point of the bounds is farther than distance from p, beyond rounding.
    // Non-finite input compares false and keeps the exact path.
    internal bool DistanceExceeds(CollisionVector offset, CollisionVector p, double distance)
    {
        double x = Math.Max(0, Math.Max(offset.X + Minimum.X - p.X, p.X - (offset.X + Maximum.X)));
        double y = Math.Max(0, Math.Max(offset.Y + Minimum.Y - p.Y, p.Y - (offset.Y + Maximum.Y)));
        double z = Math.Max(0, Math.Max(offset.Z + Minimum.Z - p.Z, p.Z - (offset.Z + Maximum.Z)));
        double guarded = distance + 1e-9;
        return x * x + y * y + z * z > guarded * guarded;
    }
    /// <summary>Vector form of HasFiniteTranslatedDomain followed by CannotImprove, for collecting a whole leaf.
    /// Returns false when the translated domain is not finite and bounded.</summary>
    internal bool TryCannotImprove(in VolumeCollisionTriangleQuery query, double threshold, out bool result)
    {
        var low = Widen(Minimum) + query.Offset;
        var high = Widen(Maximum) + query.Offset;
        var limit = Vector256.Create(1024d);
        // A comparison with NaN is false, so this also refuses every non-finite coordinate.
        bool finite = Vector256.LessThanOrEqualAll(Vector256.Abs(low), limit) &&
            Vector256.LessThanOrEqualAll(Vector256.Abs(high), limit) && Vector256.LessThanOrEqualAll(low, high);
        result = finite && query.Exceeds(low, high, threshold);
        return finite;
    }
    /// <summary>Vector form of CannotImproveValidated. The caller has validated the domain and the threshold.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool CannotImproveValidated(in VolumeCollisionTriangleQuery query, double threshold) =>
        query.Exceeds(Widen(Minimum) + query.Offset, Widen(Maximum) + query.Offset, threshold);
    /// <summary>The same answer from the triangle itself. A validated domain has no NaN position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool CannotImproveValidated(in VolumeTriangle triangle, in VolumeCollisionTriangleQuery query, double threshold)
    {
        var a = triangle.A.Position.AsVector128(); var b = triangle.B.Position.AsVector128(); var c = triangle.C.Position.AsVector128();
        return query.Exceeds(
            Vector256.WidenLower(Vector128.MinNative(Vector128.MinNative(a, b), c).ToVector256Unsafe()) + query.Offset,
            Vector256.WidenLower(Vector128.MaxNative(Vector128.MaxNative(a, b), c).ToVector256Unsafe()) + query.Offset, threshold);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Widen(System.Numerics.Vector3 value) =>
        Vector256.WidenLower(value.AsVector128().ToVector256Unsafe());
    internal bool CannotImprove(CollisionVector offset, CollisionVector a, CollisionVector b, double nearest, double radius) =>
        new VolumeCollisionBlock(new(Minimum.X,Minimum.Y,Minimum.Z),new(Maximum.X,Maximum.Y,Maximum.Z))
            .CannotImprove(offset,a,b,nearest,radius);
    internal bool CannotImprove(CollisionVector offset, in VolumeCollisionQueryBounds query, double nearest, double radius) =>
        new VolumeCollisionBlock(new(Minimum.X,Minimum.Y,Minimum.Z),new(Maximum.X,Maximum.Y,Maximum.Z))
            .CannotImprove(offset,in query,nearest,radius);
    internal bool CannotImproveValidated(CollisionVector offset,in VolumeCollisionQueryBounds query,double nearest,double radius) =>
        new VolumeCollisionBlock(new(Minimum.X,Minimum.Y,Minimum.Z),new(Maximum.X,Maximum.Y,Maximum.Z))
            .CannotImproveValidated(offset,in query,nearest,radius);
}

/// <summary>One query against the triangles of one mesh. Every axis uses the operations of
/// VolumeCollisionBlock.CannotImprove in the same order, so both forms give the same answer. The query is finite and a
/// threshold is positive.</summary>
internal readonly struct VolumeCollisionTriangleQuery(CollisionVector offset, in VolumeCollisionQueryBounds query)
{
    private readonly Vector256<double> _minimum = Load(query.Minimum), _maximum = Load(query.Maximum);
    internal readonly Vector256<double> Offset = Load(offset);

    internal static double Threshold(double nearest, double radius) => Math.Max(nearest + 1e-10, radius) + 1e-7;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Exceeds(Vector256<double> low, Vector256<double> high, double threshold)
    {
        // Every operand is finite here, so the native maximum needs no NaN handling.
        var gap = Vector256.MaxNative(Vector256<double>.Zero, Vector256.MaxNative(low - _maximum, _minimum - high));
        var squared = gap * gap;
        double sum = squared.GetElement(0) + squared.GetElement(1) + squared.GetElement(2), square = threshold * threshold;
        // Both roundings are far smaller than this margin. Only a tie within it needs the original square root.
        if (sum > square * (1 + 1e-12)) return double.IsFinite(sum);
        return !(sum < square * (1 - 1e-12)) && Math.Sqrt(sum) > threshold;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<double> Load(CollisionVector value) => Vector256.Create(value.X, value.Y, value.Z, 0);
}

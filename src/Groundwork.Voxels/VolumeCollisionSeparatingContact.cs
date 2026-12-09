namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    /// <summary>
    /// Excludes one already touching triangle from a nonzero translating point-axis sweep only
    /// when a lower bound for the complete remaining motion is certified. A tangent or uncertain
    /// direction projection is not itself evidence; the distance calculation only proposes the
    /// separating direction and all endpoint/vertex bounds must still prove the exclusion.
    /// </summary>
    internal static bool TryExcludeSeparatingSkinTriangle(CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double radius, double skin,
        CollisionVector x, CollisionVector y, CollisionVector z, double distance, CollisionVector separation)
    {
        if(a!=b || da!=db || !a.Finite || !da.Finite || !x.Finite || !y.Finite || !z.Finite ||
            !separation.Finite || !double.IsFinite(currentFraction) || currentFraction<0 || currentFraction>=1 ||
            !double.IsFinite(radius) || !double.IsFinite(skin) || !(radius>skin) || !(skin>0) ||
            !double.IsFinite(distance) || distance<radius-skin || distance>radius+skin ||
            !double.IsFinite(radius+skin)) return false;

        var v=FaceIntervalVector.Point(separation);
        var motion=FaceIntervalVector.Point(da);
        if(!FaceIntervalVector.Dot(v,v).Sqrt().Positive ||
            !FaceIntervalVector.Dot(motion,motion).Sqrt().Positive) return false;
        var projection=FaceIntervalVector.Dot(motion,v);
        // Preserve certified inward contact. A nonnegative/ambiguous interval merely
        // permits attempting the full geometric proof; it can never authorize a skip.
        if(!projection.Finite || projection.High<0) return false;

        var ix=FaceIntervalVector.Point(x); var iy=FaceIntervalVector.Point(y); var iz=FaceIntervalVector.Point(z);
        var face=FaceIntervalVector.Cross(iy-ix,iz-ix);
        // A degenerate/uncertain triangle takes the old path. No geometric feature is dropped
        // merely because its floating-point normal or closest-point computation is troublesome.
        if(!FaceIntervalVector.Dot(face,face).Sqrt().Positive) return false;

        // Form both endpoints from the ORIGINAL a,da,fraction. Reassociating through the rounded
        // current point would require a different proof. The six endpoint/vertex projections
        // bound the full affine segment x triangle; the interpolation error also covers every
        // rounded interior evaluation a+da*t. Outward interval arithmetic encloses dot/norm error.
        var first=FacePosition(a,da,currentFraction);
        var last=FacePosition(a,da,1);
        var threshold=(FaceInterval.Point(radius)-FaceInterval.Point(skin))+
            FaceInterpolationError(a,da,currentFraction,1);
        if(!threshold.Finite) return false;
        // A strict comparison is intentionally more conservative than >= at the unchanged
        // radius-skin boundary. Zero motion is refused above; tangent/ambiguous motion
        // reaches here only to attempt this complete proof, and uncertainty falls back.
        return SkinPrefixSeparated(first,last,x,y,z,separation,threshold.High);
    }
}

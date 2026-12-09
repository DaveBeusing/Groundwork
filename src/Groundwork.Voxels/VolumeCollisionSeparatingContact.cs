namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    /// <summary>
    /// Excludes one triangle in the existing contact/AdvanceTolerance decision band only
    /// when a lower bound for the complete remaining motion is certified. Tangent and slightly
    /// inward motion can qualify only through that complete proof, never a direction-sign test.
    /// The distance calculation only proposes the support direction; every bound must succeed.
    /// </summary>
    internal static bool TryExcludeSeparatingSkinTriangle(CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double radius, double skin,
        CollisionVector x, CollisionVector y, CollisionVector z, double distance, CollisionVector separation)
    {
        if(a!=b || da!=db || !a.Finite || !da.Finite || !x.Finite || !y.Finite || !z.Finite ||
            !separation.Finite || !double.IsFinite(currentFraction) || currentFraction<0 || currentFraction>=1 ||
            !double.IsFinite(radius) || !double.IsFinite(skin) || !(radius>skin) || !(skin>0) ||
            !double.IsFinite(distance) || distance<radius-skin ||
            !double.IsFinite(radius+skin)) return false;

        double speed=da.Length;
        if(!double.IsFinite(speed) || !(speed>0)) return false;
        if(distance>radius+skin)
        {
            // Match the ORIGINAL AdvanceTolerance arithmetic and preceding end check.
            // This only permits attempting the proof; it changes no geometric threshold.
            double advance=(distance-radius-skin)/speed;
            if(!double.IsFinite(advance) || advance>1e-12 || !(currentFraction+advance<=1)) return false;
        }
        var v=FaceIntervalVector.Point(separation);
        var motion=FaceIntervalVector.Point(da);
        if(!FaceIntervalVector.Dot(v,v).Sqrt().Positive ||
            !FaceIntervalVector.Dot(motion,motion).Sqrt().Positive) return false;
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
        // radius-skin boundary. Zero motion is refused above; every nonzero direction
        // must satisfy this complete proof, and any unproved projection falls back.
        return SkinPrefixSeparated(first,last,x,y,z,separation,threshold.High);
    }
}

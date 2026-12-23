namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    /// <summary>
    /// Excludes one triangle eligible for an ordinary remaining-path proof only
    /// when a lower bound for the complete remaining motion is certified. Tangent and slightly
    /// inward motion can qualify only through that complete proof, never a direction-sign test.
    /// The distance calculation only proposes the support direction; every bound must succeed.
    /// </summary>
    internal static bool TryExcludeSeparatingSkinTriangle(CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double radius, double skin,
        CollisionVector x, CollisionVector y, CollisionVector z, double distance, CollisionVector separation, bool proofOnly=false)
    {
        if(!proofOnly && SkinPrefixFails(a+da,x,y,z,separation,radius-skin)) return false;
        var motion=CreateSeparatingSkinMotion(a,b,da,db,currentFraction,radius,skin);
        return TryExcludeSeparatingSkinTriangle(in motion,x,y,z,distance,separation);
    }

    // Builds the iteration's motion on first use. Creation is pure in its arguments, so the
    // lazily built value is the one the eager construction produced at the iteration start.
    private static bool TryExcludeSeparatingSkinTriangle(ref SeparatingSkinMotion motion, ref bool ready,
        CollisionVector a, CollisionVector b, CollisionVector da, CollisionVector db, double currentFraction,
        double radius, double skin, CollisionVector x, CollisionVector y, CollisionVector z, double distance,
        CollisionVector separation)
    {
        if(SkinPrefixFails(a+da,x,y,z,separation,radius-skin)) return false;
        if(!ready) { motion=CreateSeparatingSkinMotion(a,b,da,db,currentFraction,radius,skin); ready=true; }
        return TryExcludeSeparatingSkinTriangle(in motion,x,y,z,distance,separation);
    }

    // Immutable query-local invariants. Never retained across a query or fraction change.
    private readonly record struct SeparatingSkinMotion(bool Valid, double Speed, double Fraction,
        double Radius, double Skin, FaceIntervalVector First, FaceIntervalVector Last, double Threshold);

    private static SeparatingSkinMotion CreateSeparatingSkinMotion(CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double radius, double skin)
    {
        if(a!=b || da!=db || !a.Finite || !da.Finite ||
            !double.IsFinite(currentFraction) || currentFraction<0 || currentFraction>=1 ||
            !double.IsFinite(radius) || !double.IsFinite(skin) || !(radius>skin) || !(skin>0) ||
            !double.IsFinite(radius+skin)) return default;
        double speed=da.Length;
        if(!double.IsFinite(speed) || !(speed>0)) return default;
        var motion=FaceIntervalVector.Point(da);
        if(!FaceIntervalVector.Dot(motion,motion).Sqrt().Positive) return default;
        // ORIGINAL affine input and arithmetic; no reassociation through rounded current points.
        var first=FacePosition(a,da,currentFraction);
        var last=FacePosition(a,da,1);
        var threshold=(FaceInterval.Point(radius)-FaceInterval.Point(skin))+
            FaceInterpolationError(a,da,currentFraction,1);
        if(!threshold.Finite) return default;
        return new(true,speed,currentFraction,radius,skin,first,last,threshold.High);
    }

    private static bool TryExcludeSeparatingSkinTriangle(in SeparatingSkinMotion motion,
        CollisionVector x, CollisionVector y, CollisionVector z, double distance, CollisionVector separation)
    {
        if(!motion.Valid || !x.Finite || !y.Finite || !z.Finite || !separation.Finite ||
            !double.IsFinite(distance) || distance<motion.Radius-motion.Skin) return false;
        if(distance>motion.Radius+motion.Skin)
        {
            // Preserve the original conservative advance arithmetic and end check.
            // This only permits attempting the proof; it changes no geometric threshold.
            double advance=(distance-motion.Radius-motion.Skin)/motion.Speed;
            if(!double.IsFinite(advance) || !(motion.Fraction+advance<=1)) return false;
        }
        // Both existing predicates remain mandatory. A failed complete prefix avoids
        // the independent face arithmetic; no bound or rounding expression changes.
        if(!SkinPrefixSeparated(motion.First,motion.Last,x,y,z,separation,motion.Threshold)) return false;
        var ix=FaceIntervalVector.Point(x); var iy=FaceIntervalVector.Point(y); var iz=FaceIntervalVector.Point(z);
        var face=FaceIntervalVector.Cross(iy-ix,iz-ix);
        // Degenerate/uncertain triangles still take the old path even when every prefix bound passed.
        return FaceIntervalVector.Dot(face,face).Sqrt().Positive;
    }
}

using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

// Frozen source VolumeCollisionWalkingDefaultCheckedBound.cs SHA256 0B1BC4BCA4E9C9A29485813969FA125F2788766DA2779B46A3CBC1F7A528D156
// Frozen source VolumeCollisionWalkingAffinePolicyPrefix.cs SHA256 4368E3916085CCBCF55543D9CA1FF120D0D12A974B3C68D8B51F3E8D38E2E370
internal readonly record struct WalkingAffinePolicyPlaneBounds(bool? OriginalPerTriangleBranchAvailable,string Reason,
    PlanetVector? OriginalRoundedNormal,double Front,double Back,double? FromALow,double? FromAHigh,
    double? FromBLow,double? FromBHigh,double? ToALow,double? ToAHigh,double? ToBLow,double? ToBHigh,
    double? RoundoffRadiusA=null,double? RoundoffRadiusB=null,string Mode="CorrelatedAffineProjectionPlusOriginalRoundedDotError");
internal readonly record struct WalkingDefaultCheckedBoundProbe(bool Available,bool Certified,string Reason,
    bool ExactFloatRepresentation,bool EnvelopeAllowsAxisProof,double Speed,double Tmax,
    bool? OriginalCheckedEnvelopeResult,bool? OriginalCheckedAtStart,bool? OriginalCheckedAtEnd,
    PlanetVector? EnvelopeMinimum,PlanetVector? EnvelopeMaximum,int AdditionalTestSampleChecks=0);


internal static partial class FrozenCertificate
{
    private static WalkingDefaultCheckedBoundProbe DefaultCheckedBound(in AffinePolicyMotion motion,double speed,
        double radius,in VolumeTriangle triangle,ReferenceVector offset,bool? validMetadata,bool exhaustive,bool exact)
    {
        var minimum=new ReferenceVector(Math.Min(motion.CurrentA.X.Low,motion.CurrentB.X.Low),
            Math.Min(motion.CurrentA.Y.Low,motion.CurrentB.Y.Low),Math.Min(motion.CurrentA.Z.Low,motion.CurrentB.Z.Low));
        var maximum=new ReferenceVector(Math.Max(motion.CurrentA.X.High,motion.CurrentB.X.High),
            Math.Max(motion.CurrentA.Y.High,motion.CurrentB.Y.High),Math.Max(motion.CurrentA.Z.High,motion.CurrentB.Z.High));
        var envelope=new ReferenceQueryBounds(minimum,maximum);
        double fraction=0;
        var terminal=speed<=1024?radius+1e-4+speed*Math.Max(0,1-fraction):double.PositiveInfinity;
        WalkingDefaultCheckedBoundProbe Missing(string reason)=>new(false,false,reason,exact,
            envelope.AllowsAxisProof,speed,terminal,null,null,null,minimum.Planet,maximum.Planet);
        if(!exact)return Missing("TestGeometryNotExactFloatRoundTrip");
        if(exhaustive)return Missing("ExhaustiveContextUnavailable");
        if(validMetadata is null)return Missing("MetadataContextUnknown");
        if(validMetadata!=true)return Missing("MetadataNotValidForDefaultPath");
        if(!double.IsFinite(speed) || speed<0 || speed>1024 || !double.IsFinite(terminal))
            return Missing("SpeedOrTerminalOutsideFiniteDefaultGate");
        if(!envelope.AllowsAxisProof)return Missing("PrefixEnvelopeOutsideFiniteDomain");
        // ORIGINAL checked helper, actual raw float triangle and actual mesh offset.
        var checkedResult=ReferenceTriangleBounds.Create(in triangle).CannotImprove(offset,in envelope,terminal,radius-1e-4);
        return new(true,checkedResult,checkedResult?"OriginalDefaultCheckedEnvelopeCertified":"OriginalCheckedEnvelopeNotRejected",
            exact,envelope.AllowsAxisProof,speed,terminal,checkedResult,null,null,minimum.Planet,maximum.Planet);
    }

    private static bool AffinePolicyPlane(in AffinePolicyMotion motion,ReferenceVector x,ReferenceVector y,ReferenceVector z,
        bool? perTriangle,out WalkingAffinePolicyPlaneBounds bounds)
    {
        bounds=new(perTriangle,perTriangle==true?"FaceUnavailable":"SharedOrUnknownContext",null,motion.Front,motion.Back,
            null,null,null,null,null,null,null,null);
        if(perTriangle!=true || !x.Finite || !y.Finite || !z.Finite) return false;
        // EXACT original binary64 Cross/Length/guard/division order. This is a policy
        // normal, never asserted to be an exact geometric unit normal.
        var face=ReferenceVector.Cross(y-x,z-x);var length=face.Length;
        if(!(length>1e-12) || !double.IsFinite(length) || !face.Finite) return false;
        face/=length;
        if(!face.Finite) return false;
        var normal=FaceIntervalVector.Point(face);var vertex=FaceIntervalVector.Point(x);
        if(!AffineRoundedProjection(motion.Outer.A0,motion.Outer.A1,motion.CurrentA,vertex,normal,motion.ErrorA,
                out var fa,out var roundoffA) ||
            !AffineRoundedProjection(motion.Outer.B0,motion.Outer.B1,motion.CurrentB,vertex,normal,motion.ErrorB,
                out var fb,out var roundoffB))
        {
            bounds=new(perTriangle,"UncertainAffineProjectionOrRoundoff",face.Planet,motion.Front,motion.Back,
                null,null,null,null,null,null,null,null);
            return false;
        }
        var ta=FaceIntervalVector.Dot(FaceIntervalVector.Point(motion.LastA)-vertex,normal);
        var tb=FaceIntervalVector.Dot(FaceIntervalVector.Point(motion.LastB)-vertex,normal);
        var finite=fa.Finite && fb.Finite && ta.Finite && tb.Finite;
        bounds=new(perTriangle,finite?"OriginalRoundedPlaneBounds":"NonfiniteOriginalDotBounds",face.Planet,
            motion.Front,motion.Back,fa.Low,fa.High,fb.Low,fb.High,ta.Low,ta.High,tb.Low,tb.High,
            roundoffA,roundoffB);
        return finite && (Math.Min(Math.Min(fa.Low,fb.Low),Math.Min(ta.Low,tb.Low))>=motion.Front ||
            Math.Max(Math.Max(fa.High,fb.High),Math.Max(ta.High,tb.High))<=motion.Back);
    }

    private static bool TryAffinePolicyMotion(ReferenceVector a,ReferenceVector b,ReferenceVector da,ReferenceVector db,
        double radius,double candidate,out AffinePolicyMotion motion)
    {
        motion=default;
        var eA=FaceInterpolationError(a,da,0,candidate);var eB=FaceInterpolationError(b,db,0,candidate);
        if(!eA.Finite || !eB.Finite || eA.High<0 || eB.High<0) return false;
        var a0=FacePosition(a,da,0);var a1=FacePosition(a,da,candidate);
        var b0=FacePosition(b,db,0);var b1=FacePosition(b,db,candidate);
        static FaceInterval Hull(FaceInterval first,FaceInterval last,double error) =>
            new FaceInterval(Math.Min(first.Low,last.Low),Math.Max(first.High,last.High))+new FaceInterval(-error,error);
        static FaceIntervalVector Box(FaceIntervalVector first,FaceIntervalVector last,double error) =>
            new(Hull(first.X,last.X,error),Hull(first.Y,last.Y,error),Hull(first.Z,last.Z,error));
        var currentA=Box(a0,a1,eA.High);var currentB=Box(b0,b1,eB.High);
        var threshold=FaceInterval.Point(radius)+FaceInterval.Point(1e-4)+
            FaceInterval.Point(Math.Max(eA.High,eB.High))+FaceInterval.Point(1e-10);
        var lastA=a+da;var lastB=b+db;
        static bool Finite(FaceIntervalVector v)=>v.X.Finite && v.Y.Finite && v.Z.Finite;
        if(!threshold.Finite || !Finite(currentA) || !Finite(currentB) || !lastA.Finite || !lastB.Finite) return false;
        motion=new(currentA,currentB,lastA,lastB,radius-1e-4,-radius+1e-4,eA.High,eB.High,
            new WalkingHullMotion(a0,a1,b0,b1,threshold.High));
        return true;
    }

    private readonly record struct AffinePolicyMotion(FaceIntervalVector CurrentA,FaceIntervalVector CurrentB,
        ReferenceVector LastA,ReferenceVector LastB,double Front,double Back,double ErrorA,double ErrorB,WalkingHullMotion Outer);

    private static bool AffineRoundedProjection(FaceIntervalVector first,FaceIntervalVector last,
        FaceIntervalVector roundedCurrent,FaceIntervalVector vertex,FaceIntervalVector normal,double positionError,
        out FaceInterval projected,out double roundoff)
    {
        projected=default;roundoff=double.NaN;
        var firstProjection=FaceIntervalVector.Dot(first-vertex,normal);
        var lastProjection=FaceIntervalVector.Dot(last-vertex,normal);
        var norm=FaceIntervalVector.Dot(normal,normal).Sqrt();
        if(!firstProjection.Finite || !lastProjection.Finite || !norm.Positive ||
            !double.IsFinite(positionError) || positionError<0) return false;
        var difference=roundedCurrent-vertex;
        var px=difference.X*normal.X;var py=difference.Y*normal.Y;var pz=difference.Z*normal.Z;
        var sumXY=px+py;var sumXYZ=sumXY+pz; // Original Dot operation order.
        if(!TryAffineUlp(difference.X,out var dx) || !TryAffineUlp(difference.Y,out var dy) ||
            !TryAffineUlp(difference.Z,out var dz) || !TryAffineUlp(px,out var ex) ||
            !TryAffineUlp(py,out var ey) || !TryAffineUlp(pz,out var ez) ||
            !TryAffineUlp(sumXY,out var exy) || !TryAffineUlp(sumXYZ,out var exyz)) return false;
        var radius=FaceInterval.Point(positionError)*FaceInterval.Point(norm.High)+
            dx*FaceInterval.Point(Math.Abs(normal.X.High))+dy*FaceInterval.Point(Math.Abs(normal.Y.High))+
            dz*FaceInterval.Point(Math.Abs(normal.Z.High))+ex+ey+ez+exy+exyz;
        if(!radius.Finite || radius.High<0) return false;
        roundoff=radius.High;
        projected=new FaceInterval(Math.Min(firstProjection.Low,lastProjection.Low),
            Math.Max(firstProjection.High,lastProjection.High))+new FaceInterval(-roundoff,roundoff);
        return projected.Finite;
    }

    private static bool TryAffineUlp(FaceInterval range,out FaceInterval bound)
    {
        bound=default;
        if(!range.Finite) return false;
        var magnitude=Math.Max(Math.Abs(range.Low),Math.Abs(range.High));
        if(!double.IsFinite(magnitude)) return false;
        var next=Math.BitIncrement(magnitude);
        var ulp=next-magnitude;
        if(!double.IsFinite(next) || !double.IsFinite(ulp) || !(ulp>0)) return false;
        bound=FaceInterval.Point(ulp);return true;
    }
}

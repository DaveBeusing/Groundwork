using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

// R2 prefix evaluator only: independent frozen vector, interval and primitive kernels.
// This does not interpret candidate scans, blocked consumers or a complete H2 policy.
internal readonly record struct ReferencePhysicalPrefixResult(WalkingPhysicalPrefixStatus Status,
    int Charged,int Scan,int Support,int Completed,int FailTriangle,double? Threshold,double? Lower);

internal static partial class FrozenCertificate
{
    internal static ReferencePhysicalPrefixResult PhysicalRaw(ReferenceVector a,ReferenceVector b,
        ReferenceVector da,ReferenceVector db,double radius,double candidate,WalkingPhysicalPrefixMode mode,
        ReadOnlySpan<VolumeTriangle> triangles,ReferenceVector offset,int budget,bool prefixEndASupport=false)
    {
        if(budget is <0 or >2_000_000 || mode is not (WalkingPhysicalPrefixMode.StrictRadius or WalkingPhysicalPrefixMode.ExistingSkinTolerance) ||
            !offset.Finite || !HullFiniteInput(a,b,da,db,radius) || radius>32 || (b-a).Length>64 ||
            !double.IsFinite(candidate) || !(candidate>0) || candidate>1 ||
            !TryAffinePolicyMotion(a,b,da,db,radius,candidate,out var motion))
            return new(WalkingPhysicalPrefixStatus.Invalid,0,0,0,0,-1,null,null);
        var limit=FaceInterval.Point(radius);
        if(mode==WalkingPhysicalPrefixMode.ExistingSkinTolerance)limit-=FaceInterval.Point(1e-4);
        var threshold=limit+FaceInterval.Point(Math.Max(motion.ErrorA,motion.ErrorB))+FaceInterval.Point(1e-10);
        if(!limit.Positive || !threshold.Finite || !threshold.Positive)
            return new(WalkingPhysicalPrefixStatus.Invalid,0,0,0,0,-1,null,null);
        var hull=motion.Outer with {Threshold=threshold.High};
        var charged=0;var scans=0;var supports=0;var completed=0;var minimum=double.PositiveInfinity;
        for(var index=0;index<triangles.Length;index++)
        {
            if(charged==budget)return new(WalkingPhysicalPrefixStatus.BudgetExhausted,charged,scans,supports,completed,index,threshold.High,null);
            charged++;scans++;
            if(charged==budget)return new(WalkingPhysicalPrefixStatus.BudgetExhausted,charged,scans,supports,completed,index,threshold.High,null);
            charged++;supports++;
            var triangle=triangles[index];
            var x=Vertex(offset,triangle.A.Position);var y=Vertex(offset,triangle.B.Position);var z=Vertex(offset,triangle.C.Position);
            var distance=SegmentTriangle(a,b,x,y,z,out var axis,pointFastPath:false);
            double lower=default;
            if(!double.IsFinite(distance)||!axis.Finite || !HullTriangleProjection(in hull,x,y,z,axis,out lower,out _))
            {
                // Optional current scheduler only; default retains legacy and StrictRadius never opts in.
                if(!prefixEndASupport||mode!=WalkingPhysicalPrefixMode.ExistingSkinTolerance)
                    return new(WalkingPhysicalPrefixStatus.Refused,charged,scans,supports,completed,index,threshold.High,null);
                if(charged==budget)return new(WalkingPhysicalPrefixStatus.BudgetExhausted,charged,scans,supports,completed,index,threshold.High,null);
                charged++;supports++;
                var finalA=a+da*candidate;
                axis=finalA-Closest(finalA,x,y,z);
                if(!finalA.Finite||!axis.Finite||!HullTriangleProjection(in hull,x,y,z,axis,out lower,out _))
                    return new(WalkingPhysicalPrefixStatus.Refused,charged,scans,supports,completed,index,threshold.High,null);
            }
            completed++;minimum=Math.Min(minimum,lower);
        }
        return new(mode==WalkingPhysicalPrefixMode.StrictRadius?WalkingPhysicalPrefixStatus.StrictRadiusCertified:
            WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified,charged,scans,supports,completed,-1,threshold.High,
            double.IsFinite(minimum)?minimum:null);
    }
}

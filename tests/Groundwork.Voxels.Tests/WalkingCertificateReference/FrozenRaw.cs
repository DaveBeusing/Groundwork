using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

// Frozen source VolumeCollisionWalkingTemporalBoundPrefix.cs SHA256 C08F5D2DE7C0B9887E60918A9174D8FC19D23BFBC75FE2EF78812AA529220037
internal readonly record struct WalkingTemporalBoundPrefixResult(string Status,int AdditionalTriangleInspections,
    int ScanOrdinals,int ProofA0Inspections,int ProofAInspections,int ProofBInspections,int NumericUnits,int BoundCertified,int PlaneCertified,
    int OuterCertified,int ComputedNoContactCertified,int TemporalAttempts,int TemporalPiecesChecked,int TemporalCompletedPieces,
    int FirstFailMesh,int FirstFailTriangle,string Reason,
    WalkingDefaultCheckedBoundProbe? CheckedBound,WalkingAffinePolicyPlaneBounds? Plane,WalkingHullProjectionWitness? OuterWitness,
    WalkingTemporalComputedNoContactResult? Temporal,string Scope);


internal static partial class FrozenCertificate
{
    private static string InspectTemporalBoundTriangle(ReferenceVector a,ReferenceVector b,ReferenceVector da,
        ReferenceVector db,double radius,double candidate,in AffinePolicyMotion motion,ReferenceVector x,ReferenceVector y,ReferenceVector z,
        in VolumeTriangle rawTriangle,ReferenceVector offset,bool? validMetadata,bool exhaustive,
        bool? perTriangle,int budget,bool finalLowerASupport,ref TemporalBoundCounts counts,out string reason,out WalkingDefaultCheckedBoundProbe? bound,
        out WalkingAffinePolicyPlaneBounds? plane,out WalkingHullProjectionWitness? outer,
        out WalkingTemporalComputedNoContactResult? numeric)
    {
        bound=null;plane=null;outer=null;numeric=null;reason="ProofA0Budget";
        if(!TemporalCharge(ref counts,budget,3))return "BudgetExceeded";
        var checkedBound=DefaultCheckedBound(in motion,Math.Max(da.Length,db.Length),radius,in rawTriangle,offset,validMetadata,exhaustive,true);
        bound=checkedBound;
        if(checkedBound.Certified){counts.Bound++;reason="OriginalDefaultCheckedEnvelopeCertified";return "Certified";}
        reason="ProofABudget";
        if(!TemporalCharge(ref counts,budget,1))return "BudgetExceeded";
        var acceptedA=AffinePolicyPlane(in motion,x,y,z,perTriangle,out var bounds);plane=bounds;
        if(acceptedA){counts.Plane++;reason="ExistingPerTrianglePlaneForWholePrefix";return "Certified";}
        reason="ProofBBudget";if(!TemporalCharge(ref counts,budget,2))return "BudgetExceeded";
        var distance=SegmentTriangle(a,b,x,y,z,out var axis,pointFastPath:false);
        if((!double.IsFinite(distance)||!axis.Finite)&&!finalLowerASupport)
        {reason="NonfiniteOuterProposal";return "Rejected";}
        var diagnostic=new WalkingHullProjectionDiagnostic();var outerMotion=motion.Outer;
        double lower=double.NaN;
        var acceptedB=false;
        if(double.IsFinite(distance)&&axis.Finite)
            acceptedB=HullTriangleProjection(in outerMotion,x,y,z,axis,out lower,out reason,diagnostic);
        else reason="NonfiniteOuterProposal";
        if(!acceptedB&&finalLowerASupport)
        {
            reason="ProofBBudget";
            if(!TemporalCharge(ref counts,budget,2))return "BudgetExceeded";
            var lastA=a+da;
            axis=lastA-Closest(lastA,x,y,z);
            diagnostic=new WalkingHullProjectionDiagnostic();
            if(!lastA.Finite||!axis.Finite){reason="NonfiniteOuterProposal";return "Rejected";}
            acceptedB=HullTriangleProjection(in outerMotion,x,y,z,axis,out lower,out reason,diagnostic);
        }
        outer=new(true,acceptedB,reason,double.IsFinite(lower)?lower:null,diagnostic.Threshold,
            diagnostic.NormLow,diagnostic.NormHigh,acceptedB?null:diagnostic.Corner,acceptedB?null:diagnostic.Vertex,
            diagnostic.ProjectionLow,diagnostic.ProjectionHigh,diagnostic.CornerLow,diagnostic.CornerHigh,diagnostic.VertexLocal);
        if(!acceptedB)return "Rejected";
        counts.Outer++;
        reason="TemporalGuardBudget";
        // Fixed800 units atomically BEFORE any partition, piece motion or C25 work. No refund.
        if(budget-counts.Total<800)return "BudgetExceeded";
        counts.Total+=800;counts.Numeric+=800;counts.Attempts++;
        var computed=ProveWalkingTemporalComputedNoContact(a,b,da,db,radius,candidate,lower,x,y,z,axis);numeric=computed;
        counts.PiecesChecked+=computed.PiecesChecked;counts.PiecesCompleted+=computed.CompletedPieces;
        reason=computed.Reason;
        if(computed.Status=="ComputedNoContactProven"){counts.Computed++;return "Certified";}
        return computed.Status=="Unsupported"?"Unsupported":"Rejected";
    }

    private struct TemporalBoundCounts{internal int Total,Scan,A0,A,B,Numeric,Bound,Plane,Outer,Computed,Attempts,PiecesChecked,PiecesCompleted;}

    private static bool TemporalCharge(ref TemporalBoundCounts counts,int budget,int kind)
    {
        if(counts.Total>=budget)return false;counts.Total++;
        if(kind==0)counts.Scan++;else if(kind==1)counts.A++;else if(kind==2)counts.B++;else counts.A0++;return true;
    }

    private static WalkingTemporalBoundPrefixResult TemporalBoundResult(string status,TemporalBoundCounts counts,
        int mesh,int triangle,string reason,WalkingDefaultCheckedBoundProbe? bound=null,WalkingAffinePolicyPlaneBounds? plane=null,
        WalkingHullProjectionWitness? outer=null,WalkingTemporalComputedNoContactResult? numeric=null) =>
        new(status,counts.Total,counts.Scan,counts.A0,counts.A,counts.B,counts.Numeric,counts.Bound,counts.Plane,counts.Outer,counts.Computed,counts.Attempts,
            counts.PiecesChecked,counts.PiecesCompleted,
            mesh,triangle,reason,bound,plane,outer,numeric,
            "Pure DEFAULT original-order temporal prefix research: original checked bound A0 OR unchanged A OR (unchanged complete global B AND all32 contiguous C25 interval proofs). Not endpoint sampling, partial-prefix grant, exhaustive/default equivalence, movement/publication permission, global advance, shipping integration, scheduler/tie/normal equivalence or production qualification. Original local-double geometry and inherited guards only.");

    // Additive current-model proposal option; false preserves the historical frozen scheduler.
    // Projection/normalization and the complete 32-piece C25 remain the unchanged frozen operations.
    internal static WalkingTemporalBoundPrefixResult EvaluateRaw(ReferenceVector a,ReferenceVector b,
        ReferenceVector da,ReferenceVector db,double radius,ReadOnlySpan<VolumeTriangle> triangles,
        ReferenceVector offset,bool? metadata,bool? perTriangle,int budget,bool finalLowerASupport=false)
    {
        if(budget is <0 or >16_000_000||!offset.Finite||!HullFiniteInput(a,b,da,db,radius))
            return TemporalBoundResult("Invalid",default,-1,-1,"InvalidRawInput");
        if(!TryAffinePolicyMotion(a,b,da,db,radius,1,out var motion))
            return TemporalBoundResult("Rejected",default,-1,-1,"UncertainPrefixMotion");
        var counts=new TemporalBoundCounts();
        for(var index=0;index<triangles.Length;index++)
        {
            if(!TemporalCharge(ref counts,budget,0))
                return TemporalBoundResult("BudgetExceeded",counts,0,index,"ScanOrdinalBudget");
            ref readonly var triangle=ref triangles[index];
            var x=Vertex(offset,triangle.A.Position);var y=Vertex(offset,triangle.B.Position);
            var z=Vertex(offset,triangle.C.Position);
            var status=InspectTemporalBoundTriangle(a,b,da,db,radius,1,in motion,x,y,z,in triangle,offset,
                metadata,false,perTriangle,budget,finalLowerASupport,ref counts,out var reason,out var bound,out var plane,
                out var outer,out var numeric);
            if(status!="Certified")return TemporalBoundResult(status,counts,0,index,reason,bound,plane,outer,numeric);
        }
        return TemporalBoundResult("AllTrianglesDefaultBoundPlaneOrTemporalComputedNoContactPrefixCertified",
            counts,-1,-1,"AllRawDefaultOrdinalsCertified");
    }

    internal static WalkingEndpointComputedNoContactResult NumericRaw(ReferenceVector a,ReferenceVector b,
        ReferenceVector da,ReferenceVector db,double radius,in VolumeTriangle triangle,bool splitTemporal)
    {
        WalkingEndpointComputedNoContactResult Failed(string status,string reason)=>
            new(NResult(new WalkingNumericState(),status,reason),null,null,null,null,null);
        if(!HullFiniteInput(a,b,da,db,radius)||!TryAffinePolicyMotion(a,b,da,db,radius,1,out var motion))
            return Failed("Invalid","InvalidRawInput");
        var x=Vertex(default,triangle.A.Position);var y=Vertex(default,triangle.B.Position);var z=Vertex(default,triangle.C.Position);
        var distance=SegmentTriangle(a,b,x,y,z,out var axis,pointFastPath:false);
        var outerMotion=motion.Outer;
        if(!double.IsFinite(distance)||!axis.Finite||!HullTriangleProjection(in outerMotion,x,y,z,axis,out var lower,out _))
            return Failed("Rejected","RawSupportNotProven");
        if(!splitTemporal)return ProveWalkingEndpointComputedNoContact(a,b,da,db,radius,in motion,lower,x,y,z,axis);
        var result=ProveWalkingTemporalComputedNoContact(a,b,da,db,radius,1,lower,x,y,z,axis);
        return result.LastPieceResult??Failed(result.Status,result.Reason);
    }

}

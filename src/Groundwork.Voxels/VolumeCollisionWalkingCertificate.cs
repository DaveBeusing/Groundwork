using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

internal enum WalkingCertificateStatus { Proven, Refused, Unsupported, BudgetExhausted, Invalid }
internal enum WalkingCertificateFailure
{
    None, InvalidInput, InvalidArtifacts, InputMotion, ScanBudget, CheckedBoundBudget, PlaneBudget,
    SupportBudget, NumericBudget, Support, EndpointSupport, OriginalSpeed, AxisNotUniformlySeparated,
    ComputedIntersectMayAccept, CandidateInventory, NonpositivePhysicalSupport, NonfiniteCandidateError,
    CandidateErrorConsumesSupport, ComputedSquaredNorm, ContactDistance, AdvanceTolerance,
    NonfiniteCurrentAxis, NonfiniteComputedDistance, DivisionDenominatorMayBeZero,
    NonfiniteAdd, NonfiniteClampInput, NonfiniteDivisionDenominator, NonfiniteDivisionNumerator,
    NonfiniteErrorNorm, NonfiniteHull, NonfiniteMultiply, NonfiniteNegativeDivision, NonfinitePoint,
    NonfinitePositiveDivision, NonfiniteSubtract, NonfiniteVectorAdd, NonfiniteVectorMultiply,
    NonfiniteVectorSubtract, NonfiniteVertex, UncertainWholeUlp, UncertainXYDenominator,
    UncertainXZDenominator, UncertainYZDenominator, UncertainFaceSum, UncertainSegmentsAxisOrEdge,
    MissingSegmentsBranch
}

internal readonly record struct WalkingWholeMotionCertificateResult(
    WalkingCertificateStatus Status, WalkingCertificateFailure Reason, int Charged,
    int ScanOrdinals, int CheckedBoundInspections, int PlaneInspections, int SupportInspections,
    int NumericUnits, int CheckedBoundCertified, int PlaneCertified, int ComputedCertified,
    int NumericAttempts, int PiecesChecked, int PiecesCompleted, int FirstFailMesh, int FirstFailTriangle);

internal readonly record struct WalkingNumericProof(WalkingCertificateStatus Status,
    WalkingCertificateFailure Reason,int CandidateCount,int IntersectLobes,int SegmentMask0,
    int SegmentMask1,int SegmentMask2,double DistanceLow,double DistanceHigh,double AdvanceLow,
    byte ClosestMaskA=0,byte ClosestMaskB=0,int EndpointACandidateEnd=0,int EndpointBCandidateEnd=0);

internal static partial class VolumeCollision
{
    // Payload sizes, not a claim about total live stack frames or retained memory.
    internal const int WalkingBoundaryPayloadBytes = 33 * sizeof(double);
    internal const int WalkingCandidatePayloadBytes = 19 * sizeof(double);

    internal static (int MotionBytes,int HullBytes,int NumericStateBytes,int BoundariesBytes,int CandidatesBytes)
        MeasureWalkingCertificateStorage()=>new(Unsafe.SizeOf<WalkingCertificateMotion>(),
            Unsafe.SizeOf<WalkingCertificateHull>(),Unsafe.SizeOf<WalkingNumericKernel>(),
            WalkingBoundaryPayloadBytes,WalkingCandidatePayloadBytes);

    /// <summary>
    /// Evaluates only the H1 whole-motion certificate. The caller owns the original coherent
    /// query admission, Covers/Solid checks and reservation for the next ordinary scan.
    /// This method never creates a Sweep result, publishes state or changes a query limit.
    /// </summary>
    internal static WalkingWholeMotionCertificateResult CertifyWalkingWholeMotion(VolumeGeneration generation,
        CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,double radius,int budget)
    {
        if(generation.Artifacts is null)return WalkingResult(WalkingCertificateStatus.Invalid,WalkingCertificateFailure.InvalidArtifacts,default,-1,-1);
        if(!WalkingInput(a,b,da,db,radius,budget))return WalkingResult(WalkingCertificateStatus.Invalid,WalkingCertificateFailure.InvalidInput,default,-1,-1);
        if(!TryWalkingMotion(a,b,da,db,radius,0,1,out var motion))return WalkingResult(WalkingCertificateStatus.Refused,WalkingCertificateFailure.InputMotion,default,-1,-1);
        var work=new WalkingCertificateWork();
        Span<double> boundaries=stackalloc double[33];
        Span<double> errors=stackalloc double[19];
        var artifacts=generation.Artifacts;
        for(var meshIndex=0;meshIndex<artifacts.Meshes.Length;meshIndex++)
        {
            var mesh=artifacts.Meshes[meshIndex];var offset=MeshOffset(generation,mesh);
            bool? metadata=meshIndex<artifacts.CollisionMetadata.Length?artifacts.CollisionMetadata[meshIndex].Valid:null;
            bool? perTriangle=null;
            if(meshIndex<artifacts.CollisionMetadata.Length && meshIndex<artifacts.CollisionHierarchy.Length)
            {
                var hierarchy=artifacts.CollisionHierarchy[meshIndex];
                var shared=artifacts.CollisionMetadata[meshIndex].Valid &&
                    artifacts.Plan.Minimum==generation.Selection.Minimum && hierarchy.Length>0 &&
                    hierarchy[0].FirstTriangle==0 && hierarchy[0].TriangleCount==mesh.Triangles.Length &&
                    hierarchy[0].Escape==hierarchy.Length && hierarchy[0].Plane.Valid;
                perTriangle=!shared;
            }
            for(var index=0;index<mesh.Triangles.Length;index++)
            {
                if(!WalkingCharge(ref work,budget,0))return WalkingResult(WalkingCertificateStatus.BudgetExhausted,WalkingCertificateFailure.ScanBudget,work,meshIndex,index);
                var triangle=mesh.Triangles[index];
                var status=WalkingTriangle(a,b,da,db,radius,in motion,in triangle,offset,metadata,perTriangle,
                    budget,ref work,boundaries,errors,out var failure);
                if(status!=WalkingCertificateStatus.Proven)return WalkingResult(status,failure,work,meshIndex,index);
            }
        }
        return WalkingResult(WalkingCertificateStatus.Proven,WalkingCertificateFailure.None,work,-1,-1);
    }

    // Portable geometry seam: the same predicates and charges, with actual float vertices.
    internal static WalkingWholeMotionCertificateResult CertifyWalkingTriangles(CollisionVector a,CollisionVector b,
        CollisionVector da,CollisionVector db,double radius,ReadOnlySpan<VolumeTriangle> triangles,
        CollisionVector offset,bool? metadata,bool? perTriangle,int budget)
    {
        if(!WalkingInput(a,b,da,db,radius,budget)||!offset.Finite)
            return WalkingResult(WalkingCertificateStatus.Invalid,WalkingCertificateFailure.InvalidInput,default,-1,-1);
        if(!TryWalkingMotion(a,b,da,db,radius,0,1,out var motion))return WalkingResult(WalkingCertificateStatus.Refused,WalkingCertificateFailure.InputMotion,default,-1,-1);
        var work=new WalkingCertificateWork();
        Span<double> boundaries=stackalloc double[33];
        Span<double> errors=stackalloc double[19];
        for(var index=0;index<triangles.Length;index++)
        {
            if(!WalkingCharge(ref work,budget,0))return WalkingResult(WalkingCertificateStatus.BudgetExhausted,WalkingCertificateFailure.ScanBudget,work,0,index);
            ref readonly var triangle=ref triangles[index];
            var status=WalkingTriangle(a,b,da,db,radius,in motion,in triangle,offset,metadata,perTriangle,
                budget,ref work,boundaries,errors,out var failure);
            if(status!=WalkingCertificateStatus.Proven)return WalkingResult(status,failure,work,0,index);
        }
        return WalkingResult(WalkingCertificateStatus.Proven,WalkingCertificateFailure.None,work,-1,-1);
    }

    private static bool WalkingInput(CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,double radius,int budget)=>
        budget is >=0 and <=16_000_000 && a.Finite && b.Finite && da.Finite && db.Finite &&
        double.IsFinite(da.Length) && double.IsFinite(db.Length) && double.IsFinite(radius) &&
        radius>0 && radius<=32 && (b-a).Length<=64;

    private static WalkingCertificateStatus WalkingTriangle(CollisionVector a,CollisionVector b,CollisionVector da,
        CollisionVector db,double radius,in WalkingCertificateMotion motion,in VolumeTriangle triangle,CollisionVector offset,
        bool? metadata,bool? perTriangle,int budget,ref WalkingCertificateWork work,Span<double> boundaries,Span<double> errors,
        out WalkingCertificateFailure failure)
    {
        failure=WalkingCertificateFailure.CheckedBoundBudget;
        if(!WalkingCharge(ref work,budget,3))return WalkingCertificateStatus.BudgetExhausted;
        if(WalkingCheckedBound(in motion,Math.Max(da.Length,db.Length),radius,in triangle,offset,metadata))
        {work.Bounds++;failure=WalkingCertificateFailure.None;return WalkingCertificateStatus.Proven;}
        failure=WalkingCertificateFailure.PlaneBudget;
        if(!WalkingCharge(ref work,budget,1))return WalkingCertificateStatus.BudgetExhausted;
        var x=Vertex(offset,triangle.A.Position);var y=Vertex(offset,triangle.B.Position);var z=Vertex(offset,triangle.C.Position);
        if(WalkingPlane(in motion,x,y,z,perTriangle))
        {work.Planes++;failure=WalkingCertificateFailure.None;return WalkingCertificateStatus.Proven;}
        failure=WalkingCertificateFailure.SupportBudget;
        if(!WalkingCharge(ref work,budget,2))return WalkingCertificateStatus.BudgetExhausted;
        var distance=SegmentTriangle(a,b,x,y,z,out var axis,pointFastPath:false);
        double lower=default;
        if(!double.IsFinite(distance)||!axis.Finite||!WalkingHullProjection(motion.Outer,x,y,z,axis,out lower))
        {
            // One alternative proposal only. Charge BEFORE the endpoint/Closest/axis work;
            // the unchanged full-hull interval projection still decides support authority.
            if(!WalkingCharge(ref work,budget,2))return WalkingCertificateStatus.BudgetExhausted;
            var finalA=a+da;
            axis=finalA-Closest(finalA,x,y,z);
            if(!finalA.Finite||!axis.Finite||!WalkingHullProjection(motion.Outer,x,y,z,axis,out lower))
            {failure=WalkingCertificateFailure.Support;return WalkingCertificateStatus.Refused;}
        }
        failure=WalkingCertificateFailure.NumericBudget;
        // Reserve all32*25 units BEFORE constructing even the partition. No refunds.
        if(budget-work.Total<800)return WalkingCertificateStatus.BudgetExhausted;
        work.Total+=800;work.Numeric+=800;work.Attempts++;
        boundaries[0]=0;boundaries[32]=1;
        for(var i=1;i<32;i++)boundaries[i]=i/32d;
        for(var piece=0;piece<32;piece++)
        {
            if(!TryWalkingMotion(a,b,da,db,radius,boundaries[piece],boundaries[piece+1],out var current))
            {failure=WalkingCertificateFailure.InputMotion;return WalkingCertificateStatus.Refused;}
            work.PiecesChecked++;
            var numeric=new WalkingNumericKernel(errors);
            var proof=numeric.Prove(a,b,da,db,radius,in current,lower,x,y,z,axis);
            if(proof.Status!=WalkingCertificateStatus.Proven){failure=proof.Reason;return proof.Status;}
            work.PiecesCompleted++;
        }
        work.Computed++;failure=WalkingCertificateFailure.None;return WalkingCertificateStatus.Proven;
    }

    private static bool WalkingCheckedBound(in WalkingCertificateMotion motion,double speed,double radius,
        in VolumeTriangle triangle,CollisionVector offset,bool? metadata)
    {
        if(metadata!=true||!double.IsFinite(speed)||speed<0||speed>1024)return false;
        var minimum=new CollisionVector(Math.Min(motion.CurrentA.X.Low,motion.CurrentB.X.Low),
            Math.Min(motion.CurrentA.Y.Low,motion.CurrentB.Y.Low),Math.Min(motion.CurrentA.Z.Low,motion.CurrentB.Z.Low));
        var maximum=new CollisionVector(Math.Max(motion.CurrentA.X.High,motion.CurrentB.X.High),
            Math.Max(motion.CurrentA.Y.High,motion.CurrentB.Y.High),Math.Max(motion.CurrentA.Z.High,motion.CurrentB.Z.High));
        var envelope=new VolumeCollisionQueryBounds(minimum,maximum);
        double fraction=0;
        var terminal=radius+1e-4+speed*Math.Max(0,1-fraction);
        return double.IsFinite(terminal)&&envelope.AllowsAxisProof &&
            VolumeCollisionTriangleBounds.Create(in triangle).CannotImprove(offset,in envelope,terminal,radius-1e-4);
    }

    private static bool WalkingPlane(in WalkingCertificateMotion motion,CollisionVector x,CollisionVector y,CollisionVector z,bool? available)
    {
        if(available!=true||!x.Finite||!y.Finite||!z.Finite)return false;
        var face=CollisionVector.Cross(y-x,z-x);var length=face.Length;
        if(!(length>1e-12)||!double.IsFinite(length)||!face.Finite)return false;
        face/=length;if(!face.Finite)return false;
        var normal=FaceIntervalVector.Point(face);var vertex=FaceIntervalVector.Point(x);
        if(!WalkingRoundedProjection(motion.Outer.A0,motion.Outer.A1,motion.CurrentA,vertex,normal,motion.ErrorA,out var fa,out _) ||
            !WalkingRoundedProjection(motion.Outer.B0,motion.Outer.B1,motion.CurrentB,vertex,normal,motion.ErrorB,out var fb,out _))return false;
        var ta=FaceIntervalVector.Dot(FaceIntervalVector.Point(motion.LastA)-vertex,normal);
        var tb=FaceIntervalVector.Dot(FaceIntervalVector.Point(motion.LastB)-vertex,normal);
        return fa.Finite&&fb.Finite&&ta.Finite&&tb.Finite &&
            (Math.Min(Math.Min(fa.Low,fb.Low),Math.Min(ta.Low,tb.Low))>=motion.Front ||
             Math.Max(Math.Max(fa.High,fb.High),Math.Max(ta.High,tb.High))<=motion.Back);
    }

    private static bool TryWalkingMotion(CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,
        double radius,double first,double last,out WalkingCertificateMotion motion)
    {
        motion=default;
        if(!double.IsFinite(first)||!double.IsFinite(last)||first<0||!(last>first)||last>1)return false;
        var ea=FaceInterpolationError(a,da,first,last);var eb=FaceInterpolationError(b,db,first,last);
        if(!ea.Finite||!eb.Finite||ea.High<0||eb.High<0)return false;
        var a0=FacePosition(a,da,first);var a1=FacePosition(a,da,last);
        var b0=FacePosition(b,db,first);var b1=FacePosition(b,db,last);
        static FaceInterval Hull(FaceInterval x,FaceInterval y,double error)=>
            new FaceInterval(Math.Min(x.Low,y.Low),Math.Max(x.High,y.High))+new FaceInterval(-error,error);
        static FaceIntervalVector Box(FaceIntervalVector x,FaceIntervalVector y,double error)=>
            new(Hull(x.X,y.X,error),Hull(x.Y,y.Y,error),Hull(x.Z,y.Z,error));
        var currentA=Box(a0,a1,ea.High);var currentB=Box(b0,b1,eb.High);
        var threshold=FaceInterval.Point(radius)+FaceInterval.Point(1e-4)+
            FaceInterval.Point(Math.Max(ea.High,eb.High))+FaceInterval.Point(1e-10);
        var lastA=a+da;var lastB=b+db;
        static bool Finite(FaceIntervalVector v)=>v.X.Finite&&v.Y.Finite&&v.Z.Finite;
        if(!threshold.Finite||!Finite(currentA)||!Finite(currentB)||!lastA.Finite||!lastB.Finite)return false;
        motion=new(currentA,currentB,lastA,lastB,radius-1e-4,-radius+1e-4,ea.High,eb.High,
            new(a0,a1,b0,b1,threshold.High));return true;
    }

    private static bool WalkingHullProjection(in WalkingCertificateHull motion,CollisionVector x,CollisionVector y,
        CollisionVector z,CollisionVector axis,out double lower)
    {
        lower=double.PositiveInfinity;
        if(!x.Finite||!y.Finite||!z.Finite||!axis.Finite)return false;
        var iv=FaceIntervalVector.Point(axis);var norm=FaceIntervalVector.Dot(iv,iv).Sqrt();
        if(!norm.Positive)return false;
        var ix=FaceIntervalVector.Point(x);var iy=FaceIntervalVector.Point(y);var iz=FaceIntervalVector.Point(z);
        var face=FaceIntervalVector.Cross(iy-ix,iz-ix);
        if(!FaceIntervalVector.Dot(face,face).Sqrt().Positive)return false;
        Span<FaceIntervalVector> corners=stackalloc FaceIntervalVector[4]{motion.A0,motion.A1,motion.B0,motion.B1};
        Span<FaceIntervalVector> vertices=stackalloc FaceIntervalVector[3]{ix,iy,iz};
        for(var i=0;i<corners.Length;i++)
        for(var j=0;j<vertices.Length;j++)
        {
            var projected=FaceIntervalVector.Dot(corners[i]-vertices[j],iv)/norm;
            if(!projected.Finite)return false;
            lower=Math.Min(lower,projected.Low);
            if(!(projected.Low>motion.Threshold))return false;
        }
        return true;
    }

    private static bool WalkingCharge(ref WalkingCertificateWork work,int budget,int kind)
    {
        if(work.Total>=budget)return false;
        work.Total++;
        if(kind==0)work.Scan++;else if(kind==1)work.A++;else if(kind==2)work.B++;else work.A0++;
        return true;
    }
    private static WalkingWholeMotionCertificateResult WalkingResult(WalkingCertificateStatus status,
        WalkingCertificateFailure reason,WalkingCertificateWork work,int mesh,int triangle)=>
        new(status,reason,work.Total,work.Scan,work.A0,work.A,work.B,work.Numeric,work.Bounds,
            work.Planes,work.Computed,work.Attempts,work.PiecesChecked,work.PiecesCompleted,mesh,triangle);
    private struct WalkingCertificateWork
    {internal int Total,Scan,A0,A,B,Numeric,Bounds,Planes,Computed,Attempts,PiecesChecked,PiecesCompleted;}
    private readonly record struct WalkingCertificateHull(FaceIntervalVector A0,FaceIntervalVector A1,
        FaceIntervalVector B0,FaceIntervalVector B1,double Threshold);
    private readonly record struct WalkingCertificateMotion(FaceIntervalVector CurrentA,FaceIntervalVector CurrentB,
        CollisionVector LastA,CollisionVector LastB,double Front,double Back,double ErrorA,double ErrorB,WalkingCertificateHull Outer);
    private static bool WalkingRoundedProjection(FaceIntervalVector first,FaceIntervalVector last,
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
        if(!TryWalkingUlp(difference.X,out var dx) || !TryWalkingUlp(difference.Y,out var dy) ||
            !TryWalkingUlp(difference.Z,out var dz) || !TryWalkingUlp(px,out var ex) ||
            !TryWalkingUlp(py,out var ey) || !TryWalkingUlp(pz,out var ez) ||
            !TryWalkingUlp(sumXY,out var exy) || !TryWalkingUlp(sumXYZ,out var exyz)) return false;
        var radius=FaceInterval.Point(positionError)*FaceInterval.Point(norm.High)+
            dx*FaceInterval.Point(Math.Abs(normal.X.High))+dy*FaceInterval.Point(Math.Abs(normal.Y.High))+
            dz*FaceInterval.Point(Math.Abs(normal.Z.High))+ex+ey+ez+exy+exyz;
        if(!radius.Finite || radius.High<0) return false;
        roundoff=radius.High;
        projected=new FaceInterval(Math.Min(firstProjection.Low,lastProjection.Low),
            Math.Max(firstProjection.High,lastProjection.High))+new FaceInterval(-roundoff,roundoff);
        return projected.Finite;
    }

    private static bool TryWalkingUlp(FaceInterval range,out FaceInterval bound)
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

    internal static WalkingNumericProof InspectWalkingNumericTriangle(CollisionVector a,CollisionVector b,
        CollisionVector da,CollisionVector db,double radius,in VolumeTriangle triangle,bool splitTemporal)
    {
        var invalid=new WalkingNumericProof(WalkingCertificateStatus.Invalid,WalkingCertificateFailure.InvalidInput,0,0,0,0,0,double.NaN,double.NaN,double.NaN);
        if(!WalkingInput(a,b,da,db,radius,804)||!TryWalkingMotion(a,b,da,db,radius,0,1,out var motion))return invalid;
        var x=Vertex(default,triangle.A.Position);var y=Vertex(default,triangle.B.Position);var z=Vertex(default,triangle.C.Position);
        var distance=SegmentTriangle(a,b,x,y,z,out var axis,pointFastPath:false);
        if(!double.IsFinite(distance)||!WalkingHullProjection(motion.Outer,x,y,z,axis,out var lower))
            return invalid with {Status=WalkingCertificateStatus.Refused,Reason=WalkingCertificateFailure.Support};
        Span<double> errors=stackalloc double[19];
        var numeric=new WalkingNumericKernel(errors);
        if(!splitTemporal)return numeric.Prove(a,b,da,db,radius,in motion,lower,x,y,z,axis);
        var result=invalid;
        for(var i=0;i<32;i++)
        {
            if(!TryWalkingMotion(a,b,da,db,radius,i/32d,(i+1)/32d,out var current))return invalid;
            numeric=new WalkingNumericKernel(errors);
            result=numeric.Prove(a,b,da,db,radius,in current,lower,x,y,z,axis);
            if(result.Status!=WalkingCertificateStatus.Proven)return result;
        }
        return result;
    }
}

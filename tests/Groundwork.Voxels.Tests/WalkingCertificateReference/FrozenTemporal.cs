using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

// Frozen source VolumeCollisionWalkingTemporalComputedNoContact.cs SHA256 BDF98C60DF5A6A7AA71B4CA6A15824A0AEE6937B48C42E1A52343E7A405222D5
internal readonly record struct WalkingTemporalPartitionProbe(bool Valid,string Reason,double[] Boundaries);
internal readonly record struct WalkingTemporalComputedNoContactResult(string Status,string Reason,int ReservedUnits,
    int PiecesChecked,int CompletedPieces,int? FirstFailPiece,double[] Boundaries,double? FirstFailStart,
    double? FirstFailEnd,WalkingEndpointComputedNoContactResult? LastPieceResult);


internal static partial class FrozenCertificate
{
    private static WalkingTemporalPartitionProbe TemporalPartition(double candidate)
    {
        if(!double.IsFinite(candidate) || !(candidate>0) || candidate>1)
            return new(false,"InvalidTemporalCandidate",[]);
        var boundaries=new double[33];boundaries[0]=0;boundaries[32]=candidate;
        for(var index=1;index<32;index++)boundaries[index]=candidate*(index/32d);
        for(var index=0;index<33;index++)
            if(!double.IsFinite(boundaries[index]) || index>0 && !(boundaries[index]>boundaries[index-1]))
                return new(false,"CollapsedOrUnorderedTemporalBoundary",boundaries);
        return new(true,"ThirtyTwoClosedContiguousStoredIntervals",boundaries);
    }

    private static WalkingTemporalComputedNoContactResult ProveWalkingTemporalComputedNoContact(ReferenceVector a,
        ReferenceVector b,ReferenceVector da,ReferenceVector db,double radius,double candidate,double globalAll12Lower,
        ReferenceVector x,ReferenceVector y,ReferenceVector z,ReferenceVector globalAxis)
    {
        // Caller has atomically reserved ALL800 units BEFORE this partition/motion/C25 work.
        const int reserved=800;
        var partition=TemporalPartition(candidate);
        if(!partition.Valid)return new("Rejected",partition.Reason,reserved,0,0,null,partition.Boundaries,null,null,null);
        var boundaries=partition.Boundaries;var checkedPieces=0;var completed=0;
        WalkingEndpointComputedNoContactResult? last=null;
        for(var piece=0;piece<32;piece++)
        {
            // Adjacency reads the SAME stored array entry; no independently recomputed endpoint.
            var first=boundaries[piece];var end=boundaries[piece+1];
            if(!TryTemporalPieceMotion(a,b,da,db,radius,first,end,out var motion))
                return new("Rejected","UncertainTemporalPieceMotion",reserved,checkedPieces,completed,piece,
                    boundaries,first,end,last);
            checkedPieces++;
            // DIRECT unchanged C25, SAME successful global B axis/raw all12 minimum.
            // Original affine inputs/speed/FULL1 remain intact: no rounded rebasing or wrapper/new proposal.
            var result=ProveWalkingEndpointComputedNoContact(a,b,da,db,radius,in motion,globalAll12Lower,x,y,z,globalAxis);
            last=result;
            if(result.Status!="ComputedNoContactProven")
                return new(result.Status=="Unsupported"?"Unsupported":"Rejected",result.Reason,reserved,
                    checkedPieces,completed,piece,boundaries,first,end,last);
            completed++;
        }
        return new("ComputedNoContactProven","AllThirtyTwoUniformClosedIntervalsProven",reserved,
            checkedPieces,completed,null,boundaries,null,null,last);
    }

    private static bool TryTemporalPieceMotion(ReferenceVector a,ReferenceVector b,ReferenceVector da,ReferenceVector db,
        double radius,double first,double last,out AffinePolicyMotion motion)
    {
        motion=default;
        if(!double.IsFinite(first) || !double.IsFinite(last) || first<0 || !(last>first) || last>1)return false;
        var errorA=FaceInterpolationError(a,da,first,last);var errorB=FaceInterpolationError(b,db,first,last);
        if(!errorA.Finite || !errorB.Finite || errorA.High<0 || errorB.High<0)return false;
        // Original unrebased affine expressions for BOTH endpoints of this piece.
        var a0=FacePosition(a,da,first);var a1=FacePosition(a,da,last);
        var b0=FacePosition(b,db,first);var b1=FacePosition(b,db,last);
        static FaceInterval Hull(FaceInterval x,FaceInterval y,double error)=>
            new FaceInterval(Math.Min(x.Low,y.Low),Math.Max(x.High,y.High))+new FaceInterval(-error,error);
        static FaceIntervalVector Box(FaceIntervalVector x,FaceIntervalVector y,double error)=>
            new(Hull(x.X,y.X,error),Hull(x.Y,y.Y,error),Hull(x.Z,y.Z,error));
        var currentA=Box(a0,a1,errorA.High);var currentB=Box(b0,b1,errorB.High);
        var threshold=FaceInterval.Point(radius)+FaceInterval.Point(1e-4)+
            FaceInterval.Point(Math.Max(errorA.High,errorB.High))+FaceInterval.Point(1e-10);
        var fullLastA=a+da;var fullLastB=b+db;
        static bool Finite(FaceIntervalVector v)=>v.X.Finite && v.Y.Finite && v.Z.Finite;
        if(!threshold.Finite || !Finite(currentA) || !Finite(currentB) || !fullLastA.Finite || !fullLastB.Finite)return false;
        motion=new(currentA,currentB,fullLastA,fullLastB,radius-1e-4,-radius+1e-4,errorA.High,errorB.High,
            new WalkingHullMotion(a0,a1,b0,b1,threshold.High));
        return true;
    }
}

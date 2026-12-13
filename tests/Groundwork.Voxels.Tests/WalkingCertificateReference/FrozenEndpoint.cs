using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

// Frozen source VolumeCollisionWalkingEndpointComputedNoContact.cs SHA256 009B210169727C5E51235B005C8AA85CBBD6F0DCA536C07D7D83D52CFBBE28D6
internal readonly record struct WalkingEndpointComputedNoContactResult(WalkingComputedNoContactResult Numeric,
    double? EndpointASupportLow,double? EndpointBSupportLow,double? CommonSupportLow,
    int? EndpointACandidateEnd,int? EndpointBCandidateEnd)
{
    internal string Status=>Numeric.Status;
    internal string Reason=>Numeric.Reason;
}


internal static partial class FrozenCertificate
{
    private static WalkingEndpointComputedNoContactResult ProveWalkingEndpointComputedNoContact(ReferenceVector a,ReferenceVector b,
        ReferenceVector da,ReferenceVector db,double radius,in AffinePolicyMotion motion,double all12Lower,
        ReferenceVector x,ReferenceVector y,ReferenceVector z,ReferenceVector proposedAxis)
    {
        var state=new WalkingNumericState();
        double? supportA=null,supportB=null,common=null;
        int? endA=null,endB=null;
        WalkingEndpointComputedNoContactResult Finish(string status,string reason) =>
            new(NResult(state,status,reason),supportA,supportB,common,endA,endB);
        try
        {
            var speed=Math.Max(da.Length,db.Length); // EXACT original fixed speed, not interval-norm proposal.
            if(!double.IsFinite(speed) || !(speed>0))return Finish("Unsupported","NonpositiveOrNonfiniteOriginalSpeed");
            var currentA=NCheck(motion.CurrentA,"NonfiniteCurrentAxis");
            var currentB=NCheck(motion.CurrentB,"NonfiniteCurrentAxis");
            if(!(currentA.X.High<currentB.X.Low || currentB.X.High<currentA.X.Low ||
                currentA.Y.High<currentB.Y.Low || currentB.Y.High<currentA.Y.Low ||
                currentA.Z.High<currentB.Z.Low || currentB.Z.High<currentA.Z.Low))
                return Finish("Unsupported","NonpointAxisNotUniformlySeparated");
            var aMotion=new WalkingHullMotion(motion.Outer.A0,motion.Outer.A1,motion.Outer.A0,motion.Outer.A1,motion.Outer.Threshold);
            var bMotion=new WalkingHullMotion(motion.Outer.B0,motion.Outer.B1,motion.Outer.B0,motion.Outer.B1,motion.Outer.Threshold);
            if(!HullTriangleProjection(in aMotion,x,y,z,proposedAxis,out var aLower,out var aReason))
                return Finish("Rejected","EndpointASupportNotProven:"+aReason);
            if(!HullTriangleProjection(in bMotion,x,y,z,proposedAxis,out var bLower,out var bReason))
                return Finish("Rejected","EndpointBSupportNotProven:"+bReason);
            supportA=NSub(NPoint(aLower),NPoint(motion.ErrorA)).Low;
            supportB=NSub(NPoint(bLower),NPoint(motion.ErrorB)).Low;
            common=NSub(NPoint(all12Lower),NPoint(Math.Max(motion.ErrorA,motion.ErrorB))).Low;
            state.Support=common;
            if(!(supportA.Value>0) || !(supportB.Value>0) || !(common.Value>0))throw new WalkingNumericUncertain("NonpositivePhysicalSupport");
            if(!NIntersectFalse(currentA,currentB,x,y,z,state))return Finish("Rejected","ComputedIntersectMayAccept");
            NClosest(currentA,x,y,z,"A",state.ReturnsA,state.Candidates);
            endA=state.Candidates.Count;
            NClosest(currentB,x,y,z,"B",state.ReturnsB,state.Candidates);
            endB=state.Candidates.Count;
            state.Candidates.Add(NSegments(currentA,currentB,x,y,0,state));
            state.Candidates.Add(NSegments(currentA,currentB,y,z,1,state));
            state.Candidates.Add(NSegments(currentA,currentB,z,x,2,state));
            if(state.Candidates.Count is <5 or >19)throw new WalkingNumericUncertain("CandidateInventoryOutsideFiveToNineteen");
            var capsuleBox=NHull(currentA,currentB);var triangleBox=NHull(NHull(NPoint(x),NPoint(y)),NPoint(z));
            var bestLow=double.PositiveInfinity;var bestUpper=0d;
            for(var candidateIndex=0;candidateIndex<state.Candidates.Count;candidateIndex++)
            {
                var candidate=state.Candidates[candidateIndex];
                var support=candidateIndex<endA.Value?supportA.Value:candidateIndex<endB.Value?supportB.Value:common.Value;
                var error=candidate.Error;
                if(!double.IsFinite(error) || error<0)throw new WalkingNumericUncertain("NonfiniteCandidateError");
                // Build ranges BEFORE the returned subtraction. Each computed point is within
                // its geometric capsule/triangle plus at most this conservative total error.
                var preDifference=NSub(NExpand(capsuleBox,error),NExpand(triangleBox,error));
                var subtractionError=NNorm(NUlp(preDifference));
                var totalError=NSum(error,subtractionError);
                state.MaximumError=state.MaximumError is {} previous?Math.Max(previous,totalError):totalError;
                var normLow=NSub(NPoint(support),NPoint(totalError)).Low;
                if(!(normLow>0))throw new WalkingNumericUncertain("CandidateErrorConsumesSupport");
                var sx=NMul(preDifference.X,preDifference.X);
                var sy=NMul(preDifference.Y,preDifference.Y);
                var sz=NMul(preDifference.Z,preDifference.Z);
                var sumXY=NAdd(sx,sy);var sumXYZ=NAdd(sumXY,sz);
                var eq=NAdd(NAdd(NAdd(NAdd(NUlp(sx),NUlp(sy)),NUlp(sz)),NUlp(sumXY)),NUlp(sumXYZ));
                var squaredLow=NSub(NMul(NPoint(normLow),NPoint(normLow)),eq).Low;
                var squaredUpper=sumXYZ.High;
                if(!(squaredLow>0) || !double.IsFinite(squaredUpper) || squaredUpper<squaredLow)
                    throw new WalkingNumericUncertain("NonpositiveOrUnboundedComputedSquaredNorm");
                state.Bounds.Add(new(candidate.Name,error,subtractionError,normLow,squaredLow,squaredUpper));
                bestLow=Math.Min(bestLow,squaredLow);bestUpper=Math.Max(bestUpper,squaredUpper);
            }
            var distance=NCheck(new FaceInterval(bestLow,bestUpper).Sqrt(),"NonfiniteComputedDistance");
            state.DistanceLow=distance.Low;state.DistanceHigh=distance.High;
            var outer=radius+1e-4; // Actual original rounded radius+skin.
            if(!double.IsFinite(outer) || !(distance.Low>outer))return Finish("Rejected","DistanceNotAboveOuterContact");
            var advance=NDiv(NSub(NSub(distance,NPoint(radius)),NPoint(1e-4)),NPoint(speed));
            state.AdvanceLow=advance.Low;state.AdvanceHigh=advance.High;
            if(!(advance.Low>1e-12))return Finish("Rejected","AdvanceNotAboveMinimum");
            return Finish("ComputedNoContactProven","EveryPossiblePrimitiveCandidateAboveOriginalContactGuards");
        }
        catch(WalkingNumericUncertain uncertain){return Finish("Rejected",uncertain.Message);}
    }
}

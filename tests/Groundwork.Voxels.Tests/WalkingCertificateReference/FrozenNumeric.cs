using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

// Frozen source VolumeCollisionWalkingComputedNoContact.cs SHA256 683BE55B1CB515A49EF7C2DABF51FE75321257D9D32ACEED2B0D49E780E6848A
internal readonly record struct WalkingComputedCandidateBound(string Name,double MembershipAndReconstructionError,
    double ReturnedSubtractionError,double VectorNormLow,double SquaredLow,double SquaredHigh);
internal readonly record struct WalkingComputedNoContactResult(string Status,string Reason,int IntersectLobes,
    string[] ClosestReturnsA,string[] ClosestReturnsB,int CandidateCount,int[] SegmentsDenominatorBranchMasks,
    double? PhysicalSupportLow,double? MaximumCandidateError,double? DistanceLow,double? DistanceHigh,
    double? AdvanceLow,double? AdvanceHigh,WalkingComputedCandidateBound[] CandidateBounds);
internal readonly record struct WalkingComputedClosestProbe(bool Bounded,string Reason,string[] PossibleReturns,
    int CandidateCount,PlanetVector OriginalComputedPoint);
internal readonly record struct WalkingComputedSegmentsProbe(bool Bounded,string Reason,int DenominatorBranchMask,
    double? ReconstructionError,PlanetVector OriginalComputedSeparation);
internal readonly record struct WalkingComputedIntersectProbe(bool ProvenFalse,string Reason,int LobesChecked,
    bool OriginalComputedIntersect);


internal static partial class FrozenCertificate
{
    private static WalkingComputedNoContactResult NResult(WalkingNumericState state,string status,string reason) =>
        new(status,reason,state.Lobes,state.ReturnsA.ToArray(),state.ReturnsB.ToArray(),state.Candidates.Count,
            state.SegmentMasks,state.Support,state.MaximumError,state.DistanceLow,state.DistanceHigh,
            state.AdvanceLow,state.AdvanceHigh,state.Bounds.ToArray());

    private sealed class WalkingNumericUncertain(string reason):Exception(reason) { }
    private sealed class WalkingNumericState
    {
        internal int Lobes;internal readonly List<string> ReturnsA=[],ReturnsB=[];
        internal readonly List<WalkingNumericCandidate> Candidates=new(19);
        internal readonly List<WalkingComputedCandidateBound> Bounds=new(19);
        internal readonly int[] SegmentMasks=new int[3];
        internal double? Support,MaximumError,DistanceLow,DistanceHigh,AdvanceLow,AdvanceHigh;
    }
    private readonly record struct WalkingNumericCandidate(string Name,FaceIntervalVector CapsulePoint,
        FaceIntervalVector TrianglePoint,double Error);

    private static FaceInterval NCheck(FaceInterval x,string reason)
    {if(!x.Finite)throw new WalkingNumericUncertain(reason);return x;}
    private static FaceIntervalVector NCheck(FaceIntervalVector x,string reason)
    {NCheck(x.X,reason);NCheck(x.Y,reason);NCheck(x.Z,reason);return x;}
    private static FaceInterval NAdd(FaceInterval x,FaceInterval y)=>NCheck(x+y,"NonfiniteAdd");
    private static FaceInterval NSub(FaceInterval x,FaceInterval y)=>NCheck(x-y,"NonfiniteSubtract");
    private static FaceInterval NMul(FaceInterval x,FaceInterval y)=>NCheck(x*y,"NonfiniteMultiply");
    private static FaceInterval NDiv(FaceInterval x,FaceInterval y)
    {
        NCheck(x,"NonfiniteDivisionNumerator");NCheck(y,"NonfiniteDivisionDenominator");
        if(y.Low>0)return NCheck(x/y,"NonfinitePositiveDivision");
        if(y.High<0)return NCheck(-(x/(-y)),"NonfiniteNegativeDivision");
        throw new WalkingNumericUncertain("DivisionDenominatorMayBeZero");
    }
    private static FaceInterval NPositiveDiv(FaceInterval x,FaceInterval denominator,string reason)
    {if(!denominator.Positive)throw new WalkingNumericUncertain(reason);return NDiv(x,denominator);}
    private static FaceIntervalVector NAdd(FaceIntervalVector x,FaceIntervalVector y)=>NCheck(x+y,"NonfiniteVectorAdd");
    private static FaceIntervalVector NSub(FaceIntervalVector x,FaceIntervalVector y)=>NCheck(x-y,"NonfiniteVectorSubtract");
    private static FaceIntervalVector NScale(FaceIntervalVector x,FaceInterval y)=>NCheck(x*y,"NonfiniteVectorMultiply");
    private static FaceInterval NDot(FaceIntervalVector x,FaceIntervalVector y)=>
        NAdd(NAdd(NMul(x.X,y.X),NMul(x.Y,y.Y)),NMul(x.Z,y.Z));
    private static FaceIntervalVector NCross(FaceIntervalVector x,FaceIntervalVector y)=>new(
        NSub(NMul(x.Y,y.Z),NMul(x.Z,y.Y)),NSub(NMul(x.Z,y.X),NMul(x.X,y.Z)),
        NSub(NMul(x.X,y.Y),NMul(x.Y,y.X)));
    private static FaceInterval NPoint(double x)=>NCheck(FaceInterval.Point(x),"NonfinitePoint");
    private static FaceIntervalVector NPoint(ReferenceVector x)=>NCheck(FaceIntervalVector.Point(x),"NonfiniteVertex");
    private static FaceInterval NHull(FaceInterval x,FaceInterval y)=>NCheck(new FaceInterval(Math.Min(x.Low,y.Low),Math.Max(x.High,y.High)),"NonfiniteHull");
    private static FaceIntervalVector NHull(FaceIntervalVector x,FaceIntervalVector y)=>new(NHull(x.X,y.X),NHull(x.Y,y.Y),NHull(x.Z,y.Z));
    private static FaceIntervalVector NExpand(FaceIntervalVector x,double radius)
    {var e=new FaceInterval(-radius,radius);return new(NAdd(x.X,e),NAdd(x.Y,e),NAdd(x.Z,e));}
    private static FaceInterval NUlp(FaceInterval x)
    {if(!TryAffineUlp(x,out var error))throw new WalkingNumericUncertain("UncertainWholeUlp");return error;}
    private static FaceIntervalVector NUlp(FaceIntervalVector x)=>new(NUlp(x.X),NUlp(x.Y),NUlp(x.Z));
    private static double NNorm(FaceIntervalVector x)=>NCheck(NDot(x,x).Sqrt(),"NonfiniteErrorNorm").High;
    private static double NMaxAbs(FaceInterval x)=>Math.Max(Math.Abs(x.Low),Math.Abs(x.High));
    private static double NSum(params double[] values)
    {var x=NPoint(0);foreach(var value in values)x=NAdd(x,NPoint(value));return x.High;}
    private static double NProduct(double x,double y)=>NMul(NPoint(x),NPoint(y)).High;
    private static FaceInterval NClamp(FaceInterval x)
    {NCheck(x,"NonfiniteClampInput");return new(Math.Clamp(x.Low,0,1),Math.Clamp(x.High,0,1));}
    private readonly record struct NCondition(bool May,bool Must);
    private static NCondition NLe(FaceInterval a,FaceInterval b)=>new(a.Low<=b.High,a.High<=b.Low);
    private static NCondition NGe(FaceInterval a,FaceInterval b)=>NLe(b,a);
    private static NCondition NAnd(params NCondition[] conditions)=>new(conditions.All(x=>x.May),conditions.All(x=>x.Must));

    private static double NEdgeMembership(FaceIntervalVector edge,FaceInterval coefficient)
    {
        var excess=NSub(NPoint(coefficient.High),NPoint(1)).High;
        var nu=Math.Max(0,Math.Max(-coefficient.Low,excess));
        return NProduct(NNorm(edge),nu);
    }
    private static double NFaceMembership(FaceIntervalVector ab,FaceIntervalVector ac,FaceInterval u,FaceInterval v)
    {
        var nu=Math.Max(0,-u.Low);var nv=Math.Max(0,-v.Low);
        var excess=NSub(NAdd(NPoint(Math.Max(0,u.High)),NPoint(Math.Max(0,v.High))),NPoint(1)).High;
        var eta=NSum(nu,nv,Math.Max(0,excess));
        return NProduct(Math.Max(NNorm(ab),NNorm(ac)),eta);
    }
    private static (FaceIntervalVector Point,double Error) NEdgeReturn(FaceIntervalVector origin,
        FaceIntervalVector roundedEdge,FaceInterval q)
    {
        var product=NScale(roundedEdge,q);var point=NAdd(origin,product);
        var round=NAdd(NUlp(product),NUlp(point));
        var error=NSum(NProduct(NNorm(NUlp(roundedEdge)),NMaxAbs(q)),NNorm(round));
        return(point,error);
    }
    private static (FaceIntervalVector Point,double Error) NFaceReturn(FaceIntervalVector origin,
        FaceIntervalVector ab,FaceIntervalVector ac,FaceInterval u,FaceInterval v)
    {
        var pu=NScale(ab,u);var pv=NScale(ac,v);var first=NAdd(origin,pu);var point=NAdd(first,pv);
        var round=NAdd(NAdd(NUlp(pu),NUlp(pv)),NAdd(NUlp(first),NUlp(point)));
        var error=NSum(NProduct(NNorm(NUlp(ab)),NMaxAbs(u)),NProduct(NNorm(NUlp(ac)),NMaxAbs(v)),NNorm(round));
        return(point,error);
    }

    private static void NClosest(FaceIntervalVector p,ReferenceVector x,ReferenceVector y,ReferenceVector z,
        string prefix,List<string> returns,List<WalkingNumericCandidate> candidates)
    {
        var a=NPoint(x);var b=NPoint(y);var c=NPoint(z);
        var ab=NSub(b,a);var ac=NSub(c,a);var ap=NSub(p,a);
        var d1=NDot(ab,ap);var d2=NDot(ac,ap);var zero=NPoint(0);
        void Vertex(string label,FaceIntervalVector vertex)
        {returns.Add(label);candidates.Add(new(prefix+":"+label,p,vertex,0));}
        void Edge(string label,FaceIntervalVector origin,FaceIntervalVector edge,FaceInterval q)
        {
            var reconstruction=NEdgeReturn(origin,edge,q);
            returns.Add(label);candidates.Add(new(prefix+":"+label,p,reconstruction.Point,
                NSum(NEdgeMembership(edge,q),reconstruction.Error)));
        }
        var condition=NAnd(NLe(d1,zero),NLe(d2,zero));
        if(condition.May)Vertex("VertexX",a);if(condition.Must)return;
        var bp=NSub(p,b);var d3=NDot(ab,bp);var d4=NDot(ac,bp);
        condition=NAnd(NGe(d3,zero),NLe(d4,d3));
        if(condition.May)Vertex("VertexY",b);if(condition.Must)return;
        var vc=NSub(NMul(d1,d4),NMul(d3,d2));
        condition=NAnd(NLe(vc,zero),NGe(d1,zero),NLe(d3,zero));
        if(condition.May)Edge("EdgeXY",a,ab,NPositiveDiv(d1,NSub(d1,d3),"UncertainXYDenominator"));
        if(condition.Must)return;
        var cp=NSub(p,c);var d5=NDot(ab,cp);var d6=NDot(ac,cp);
        condition=NAnd(NGe(d6,zero),NLe(d5,d6));
        if(condition.May)Vertex("VertexZ",c);if(condition.Must)return;
        var vb=NSub(NMul(d5,d2),NMul(d1,d6));
        condition=NAnd(NLe(vb,zero),NGe(d2,zero),NLe(d6,zero));
        if(condition.May)Edge("EdgeXZ",a,ac,NPositiveDiv(d2,NSub(d2,d6),"UncertainXZDenominator"));
        if(condition.Must)return;
        var va=NSub(NMul(d3,d6),NMul(d5,d4));
        var bcNumerator=NSub(d4,d3);var d5MinusD6=NSub(d5,d6);
        condition=NAnd(NLe(va,zero),NGe(bcNumerator,zero),NGe(d5MinusD6,zero));
        // Preserve fl(fl(fl(d4-d3)+d5)-d6), not a regrouped sum.
        if(condition.May)Edge("EdgeYZ",b,NSub(c,b),NPositiveDiv(bcNumerator,
            NSub(NAdd(bcNumerator,d5),d6),"UncertainYZDenominator"));
        if(condition.Must)return;
        var sum=NAdd(NAdd(va,vb),vc);
        condition=NLe(sum,zero);
        if(condition.May)Vertex("DegenerateVertexX",a);if(condition.Must)return;
        var u=NPositiveDiv(vb,sum,"UncertainFaceSum");var v=NPositiveDiv(vc,sum,"UncertainFaceSum");
        var face=NFaceReturn(a,ab,ac,u,v);
        returns.Add("Face");candidates.Add(new(prefix+":Face",p,face.Point,
            NSum(NFaceMembership(ab,ac,u,v),face.Error)));
    }

    private static bool NIntersectFalse(FaceIntervalVector p,FaceIntervalVector currentB,
        ReferenceVector x,ReferenceVector y,ReferenceVector z,WalkingNumericState state)
    {
        var a=NPoint(x);var e=NSub(NPoint(y),a);var f=NSub(NPoint(z),a);
        var d=NSub(currentB,p);var h=NCross(d,f);var det=NDot(e,h);
        const double epsilon=1e-14;
        if(Math.Max(Math.Abs(det.Low),Math.Abs(det.High))<epsilon)return true;
        var s=NSub(p,a);var q=NCross(s,e);
        var uNumerator=NDot(s,h);var vNumerator=NDot(d,q);var tNumerator=NDot(f,q);
        bool Lobe(FaceInterval denominator)
        {
            state.Lobes++;
            var u=NDiv(uNumerator,denominator);var v=NDiv(vNumerator,denominator);
            var t=NDiv(tNumerator,denominator);var uv=NAdd(u,v);
            return u.High< -1e-10 || v.High< -1e-10 || uv.Low>1+1e-10 || t.High<0 || t.Low>1;
        }
        if(det.Low<=-epsilon && !Lobe(new(det.Low,Math.Min(det.High,-epsilon))))return false;
        if(det.High>=epsilon && !Lobe(new(Math.Max(det.Low,epsilon),det.High)))return false;
        return true;
    }

    private static WalkingNumericCandidate NSegments(FaceIntervalVector a,FaceIntervalVector b,
        ReferenceVector c0,ReferenceVector d0,int index,WalkingNumericState state)
    {
        var c=NPoint(c0);var d=NPoint(d0);var u=NSub(b,a);var v=NSub(d,c);var w=NSub(a,c);
        var aa=NDot(u,u);var bb=NDot(u,v);var cc=NDot(v,v);var dd=NDot(u,w);var ee=NDot(v,w);
        if(!aa.Positive || !cc.Positive)throw new WalkingNumericUncertain("UncertainSegmentsAxisOrEdge");
        var denom=NSub(NMul(aa,cc),NMul(bb,bb));
        FaceInterval? s0=null;var mask=0;
        if(denom.High>1e-20)
        {
            var denominator=new FaceInterval(Math.Max(denom.Low,1e-20),denom.High);
            s0=NClamp(NDiv(NSub(NMul(bb,ee),NMul(cc,dd)),denominator));mask|=1;
        }
        if(denom.Low<=1e-20)
        {
            var fallback=NClamp(NDiv(-dd,aa));s0=s0 is {} first?NHull(first,fallback):fallback;mask|=2;
        }
        if(s0 is not {} s)throw new WalkingNumericUncertain("MissingSegmentsBranch");
        var t0=NClamp(NDiv(NAdd(NMul(bb,s),ee),cc));
        var s1=NClamp(NDiv(NSub(NMul(bb,t0),dd),aa)); // NEVER recompute t after s1.
        state.SegmentMasks[index]=mask;
        var axisPoint=NEdgeReturn(a,u,s1);var edgePoint=NEdgeReturn(c,v,t0);
        return new("Segments"+index,axisPoint.Point,edgePoint.Point,NSum(axisPoint.Error,edgePoint.Error));
    }

}

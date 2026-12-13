namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    // The candidate buffer is reused sequentially by the 32 pieces. Uncertainty is sticky:
    // once an outward operation fails, no later branch can turn this invocation into proof.
    private ref struct WalkingNumericKernel(Span<double> errors)
    {
        private Span<double> candidates = errors;
        internal int Count;
        internal int Lobes;
        internal int SegmentMask0, SegmentMask1, SegmentMask2;
        private byte closestMask;
        internal byte MaskA, MaskB;
        internal int EndA, EndB;
        internal WalkingCertificateFailure Failure;
        internal readonly bool Valid => Failure == WalkingCertificateFailure.None;
        private void Fail(WalkingCertificateFailure failure)
        { if (Valid) Failure = failure; }
        private FaceInterval Invalid(WalkingCertificateFailure failure)
        { Fail(failure); return new(double.NaN,double.NaN); }
        private void AddCandidate(double error)
        {
            if(!Valid)return;
            if(Count>=candidates.Length){Fail(WalkingCertificateFailure.CandidateInventory);return;}
            candidates[Count++]=error;
        }
        private void AddVertex(byte branch)
        {
            if(!Valid)return;
            closestMask|=branch;
            AddCandidate(0);
        }
        private void AddEdge(FaceIntervalVector origin,FaceIntervalVector edge,FaceInterval q,byte branch)
        {
            if(!Valid)return;
            var reconstruction=NEdgeReturn(origin,edge,q);
            if(!Valid)return;
            closestMask|=branch;
            AddCandidate(NSum(NEdgeMembership(edge,q),reconstruction.Error));
        }
        private FaceInterval NCheck(FaceInterval x,WalkingCertificateFailure reason)
        {if(!x.Finite)Fail(reason);return x;}
        private FaceIntervalVector NCheck(FaceIntervalVector x,WalkingCertificateFailure reason)
        {NCheck(x.X,reason);NCheck(x.Y,reason);NCheck(x.Z,reason);return x;}
        private FaceInterval NAdd(FaceInterval x,FaceInterval y)=>NCheck(x+y,WalkingCertificateFailure.NonfiniteAdd);
        private FaceInterval NSub(FaceInterval x,FaceInterval y)=>NCheck(x-y,WalkingCertificateFailure.NonfiniteSubtract);
        private FaceInterval NMul(FaceInterval x,FaceInterval y)=>NCheck(x*y,WalkingCertificateFailure.NonfiniteMultiply);
        private FaceInterval NDiv(FaceInterval x,FaceInterval y)
        {
            NCheck(x,WalkingCertificateFailure.NonfiniteDivisionNumerator);NCheck(y,WalkingCertificateFailure.NonfiniteDivisionDenominator);
            if(y.Low>0)return NCheck(x/y,WalkingCertificateFailure.NonfinitePositiveDivision);
            if(y.High<0)return NCheck(-(x/(-y)),WalkingCertificateFailure.NonfiniteNegativeDivision);
            return Invalid(WalkingCertificateFailure.DivisionDenominatorMayBeZero);
        }
        private FaceInterval NPositiveDiv(FaceInterval x,FaceInterval denominator,WalkingCertificateFailure reason)
        {if(!denominator.Positive)return Invalid(reason);return NDiv(x,denominator);}
        private FaceIntervalVector NAdd(FaceIntervalVector x,FaceIntervalVector y)=>NCheck(x+y,WalkingCertificateFailure.NonfiniteVectorAdd);
        private FaceIntervalVector NSub(FaceIntervalVector x,FaceIntervalVector y)=>NCheck(x-y,WalkingCertificateFailure.NonfiniteVectorSubtract);
        private FaceIntervalVector NScale(FaceIntervalVector x,FaceInterval y)=>NCheck(x*y,WalkingCertificateFailure.NonfiniteVectorMultiply);
        private FaceInterval NDot(FaceIntervalVector x,FaceIntervalVector y)=>
            NAdd(NAdd(NMul(x.X,y.X),NMul(x.Y,y.Y)),NMul(x.Z,y.Z));
        private FaceIntervalVector NCross(FaceIntervalVector x,FaceIntervalVector y)=>new(
            NSub(NMul(x.Y,y.Z),NMul(x.Z,y.Y)),NSub(NMul(x.Z,y.X),NMul(x.X,y.Z)),
            NSub(NMul(x.X,y.Y),NMul(x.Y,y.X)));
        private FaceInterval NPoint(double x)=>NCheck(FaceInterval.Point(x),WalkingCertificateFailure.NonfinitePoint);
        private FaceIntervalVector NPoint(CollisionVector x)=>NCheck(FaceIntervalVector.Point(x),WalkingCertificateFailure.NonfiniteVertex);
        private FaceInterval NHull(FaceInterval x,FaceInterval y)=>NCheck(new FaceInterval(Math.Min(x.Low,y.Low),Math.Max(x.High,y.High)),WalkingCertificateFailure.NonfiniteHull);
        private FaceIntervalVector NHull(FaceIntervalVector x,FaceIntervalVector y)=>new(NHull(x.X,y.X),NHull(x.Y,y.Y),NHull(x.Z,y.Z));
        private FaceIntervalVector NExpand(FaceIntervalVector x,double radius)
        {var e=new FaceInterval(-radius,radius);return new(NAdd(x.X,e),NAdd(x.Y,e),NAdd(x.Z,e));}
        private FaceInterval NUlp(FaceInterval x)
        {if(!TryWalkingUlp(x,out var error))return Invalid(WalkingCertificateFailure.UncertainWholeUlp);return error;}
        private FaceIntervalVector NUlp(FaceIntervalVector x)=>new(NUlp(x.X),NUlp(x.Y),NUlp(x.Z));
        private double NNorm(FaceIntervalVector x)=>NCheck(NDot(x,x).Sqrt(),WalkingCertificateFailure.NonfiniteErrorNorm).High;
        private static double NMaxAbs(FaceInterval x)=>Math.Max(Math.Abs(x.Low),Math.Abs(x.High));
        private double NSum(double a,double b)
        {var x=NPoint(0);x=NAdd(x,NPoint(a));x=NAdd(x,NPoint(b));return x.High;}
        private double NSum(double a,double b,double c)
        {var x=NPoint(0);x=NAdd(x,NPoint(a));x=NAdd(x,NPoint(b));x=NAdd(x,NPoint(c));return x.High;}
        private double NProduct(double x,double y)=>NMul(NPoint(x),NPoint(y)).High;
        private FaceInterval NClamp(FaceInterval x)
        {NCheck(x,WalkingCertificateFailure.NonfiniteClampInput);return new(Math.Clamp(x.Low,0,1),Math.Clamp(x.High,0,1));}
        private readonly record struct NCondition(bool May,bool Must);
        private static NCondition NLe(FaceInterval a,FaceInterval b)=>new(a.Low<=b.High,a.High<=b.Low);
        private static NCondition NGe(FaceInterval a,FaceInterval b)=>NLe(b,a);
        private static NCondition NAnd(NCondition a,NCondition b)=>new(a.May&&b.May,a.Must&&b.Must);
        private static NCondition NAnd(NCondition a,NCondition b,NCondition c)=>new(a.May&&b.May&&c.May,a.Must&&b.Must&&c.Must);

        private double NEdgeMembership(FaceIntervalVector edge,FaceInterval coefficient)
        {
            var excess=NSub(NPoint(coefficient.High),NPoint(1)).High;
            var nu=Math.Max(0,Math.Max(-coefficient.Low,excess));
            return NProduct(NNorm(edge),nu);
        }
        private double NFaceMembership(FaceIntervalVector ab,FaceIntervalVector ac,FaceInterval u,FaceInterval v)
        {
            var nu=Math.Max(0,-u.Low);var nv=Math.Max(0,-v.Low);
            var excess=NSub(NAdd(NPoint(Math.Max(0,u.High)),NPoint(Math.Max(0,v.High))),NPoint(1)).High;
            var eta=NSum(nu,nv,Math.Max(0,excess));
            return NProduct(Math.Max(NNorm(ab),NNorm(ac)),eta);
        }
        private (FaceIntervalVector Point,double Error) NEdgeReturn(FaceIntervalVector origin,
            FaceIntervalVector roundedEdge,FaceInterval q)
        {
            var product=NScale(roundedEdge,q);var point=NAdd(origin,product);
            var round=NAdd(NUlp(product),NUlp(point));
            var error=NSum(NProduct(NNorm(NUlp(roundedEdge)),NMaxAbs(q)),NNorm(round));
            return(point,error);
        }
        private (FaceIntervalVector Point,double Error) NFaceReturn(FaceIntervalVector origin,
            FaceIntervalVector ab,FaceIntervalVector ac,FaceInterval u,FaceInterval v)
        {
            var pu=NScale(ab,u);var pv=NScale(ac,v);var first=NAdd(origin,pu);var point=NAdd(first,pv);
            var round=NAdd(NAdd(NUlp(pu),NUlp(pv)),NAdd(NUlp(first),NUlp(point)));
            var error=NSum(NProduct(NNorm(NUlp(ab)),NMaxAbs(u)),NProduct(NNorm(NUlp(ac)),NMaxAbs(v)),NNorm(round));
            return(point,error);
        }


        private void NClosest(FaceIntervalVector p,CollisionVector x,CollisionVector y,CollisionVector z)
        {
            closestMask=0;
            if(!Valid)return;
            var a=NPoint(x);var b=NPoint(y);var c=NPoint(z);
            var ab=NSub(b,a);var ac=NSub(c,a);var ap=NSub(p,a);
            var d1=NDot(ab,ap);var d2=NDot(ac,ap);var zero=NPoint(0);
            var condition=NAnd(NLe(d1,zero),NLe(d2,zero));
            if(condition.May)AddVertex(1);if(condition.Must||!Valid)return;
            var bp=NSub(p,b);var d3=NDot(ab,bp);var d4=NDot(ac,bp);
            condition=NAnd(NGe(d3,zero),NLe(d4,d3));
            if(condition.May)AddVertex(2);if(condition.Must||!Valid)return;
            var vc=NSub(NMul(d1,d4),NMul(d3,d2));
            condition=NAnd(NLe(vc,zero),NGe(d1,zero),NLe(d3,zero));
            if(condition.May)AddEdge(a,ab,NPositiveDiv(d1,NSub(d1,d3),WalkingCertificateFailure.UncertainXYDenominator),4);
            if(condition.Must||!Valid)return;
            var cp=NSub(p,c);var d5=NDot(ab,cp);var d6=NDot(ac,cp);
            condition=NAnd(NGe(d6,zero),NLe(d5,d6));
            if(condition.May)AddVertex(8);if(condition.Must||!Valid)return;
            var vb=NSub(NMul(d5,d2),NMul(d1,d6));
            condition=NAnd(NLe(vb,zero),NGe(d2,zero),NLe(d6,zero));
            if(condition.May)AddEdge(a,ac,NPositiveDiv(d2,NSub(d2,d6),WalkingCertificateFailure.UncertainXZDenominator),16);
            if(condition.Must||!Valid)return;
            var va=NSub(NMul(d3,d6),NMul(d5,d4));
            var bcNumerator=NSub(d4,d3);var d5MinusD6=NSub(d5,d6);
            condition=NAnd(NLe(va,zero),NGe(bcNumerator,zero),NGe(d5MinusD6,zero));
            // Preserve fl(fl(fl(d4-d3)+d5)-d6), not a regrouped sum.
            if(condition.May)AddEdge(b,NSub(c,b),NPositiveDiv(bcNumerator,
                NSub(NAdd(bcNumerator,d5),d6),WalkingCertificateFailure.UncertainYZDenominator),32);
            if(condition.Must||!Valid)return;
            var sum=NAdd(NAdd(va,vb),vc);
            condition=NLe(sum,zero);
            if(condition.May)AddVertex(64);if(condition.Must||!Valid)return;
            var u=NPositiveDiv(vb,sum,WalkingCertificateFailure.UncertainFaceSum);
            var v=NPositiveDiv(vc,sum,WalkingCertificateFailure.UncertainFaceSum);
            var face=NFaceReturn(a,ab,ac,u,v);
            if(!Valid)return;
            closestMask|=128;
            AddCandidate(NSum(NFaceMembership(ab,ac,u,v),face.Error));
        }

        private bool NLobe(FaceInterval uNumerator,FaceInterval vNumerator,FaceInterval tNumerator,FaceInterval denominator)
        {
            if(!Valid)return false;
            Lobes++;
            var u=NDiv(uNumerator,denominator);var v=NDiv(vNumerator,denominator);
            var t=NDiv(tNumerator,denominator);var uv=NAdd(u,v);
            return Valid&&(u.High< -1e-10 || v.High< -1e-10 || uv.Low>1+1e-10 || t.High<0 || t.Low>1);
        }
        private bool NIntersectFalse(FaceIntervalVector p,FaceIntervalVector currentB,
            CollisionVector x,CollisionVector y,CollisionVector z)
        {
            var a=NPoint(x);var e=NSub(NPoint(y),a);var f=NSub(NPoint(z),a);
            var d=NSub(currentB,p);var h=NCross(d,f);var det=NDot(e,h);
            const double epsilon=1e-14;
            if(Math.Max(Math.Abs(det.Low),Math.Abs(det.High))<epsilon)return Valid;
            var s=NSub(p,a);var q=NCross(s,e);
            var uNumerator=NDot(s,h);var vNumerator=NDot(d,q);var tNumerator=NDot(f,q);
            if(!Valid)return false;
            if(det.Low<=-epsilon && !NLobe(uNumerator,vNumerator,tNumerator,new(det.Low,Math.Min(det.High,-epsilon))))return false;
            if(det.High>=epsilon && !NLobe(uNumerator,vNumerator,tNumerator,new(Math.Max(det.Low,epsilon),det.High)))return false;
            return Valid;
        }
        private double NSegments(FaceIntervalVector a,FaceIntervalVector b,CollisionVector c0,CollisionVector d0,int index)
        {
            var c=NPoint(c0);var d=NPoint(d0);var u=NSub(b,a);var v=NSub(d,c);var w=NSub(a,c);
            var aa=NDot(u,u);var bb=NDot(u,v);var cc=NDot(v,v);var dd=NDot(u,w);var ee=NDot(v,w);
            if(!aa.Positive || !cc.Positive){Fail(WalkingCertificateFailure.UncertainSegmentsAxisOrEdge);return double.NaN;}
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
            if(s0 is not {} s){Fail(WalkingCertificateFailure.MissingSegmentsBranch);return double.NaN;}
            var t0=NClamp(NDiv(NAdd(NMul(bb,s),ee),cc));
            var s1=NClamp(NDiv(NSub(NMul(bb,t0),dd),aa)); // NEVER recompute t after s1.
            if(!Valid)return double.NaN;
            if(index==0)SegmentMask0=mask;else if(index==1)SegmentMask1=mask;else SegmentMask2=mask;
            var axisPoint=NEdgeReturn(a,u,s1);var edgePoint=NEdgeReturn(c,v,t0);
            return NSum(axisPoint.Error,edgePoint.Error);
        }

        internal WalkingNumericProof Prove(CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,
            double radius,in WalkingCertificateMotion motion,double all12Lower,CollisionVector x,CollisionVector y,
            CollisionVector z,CollisionVector proposedAxis)
        {
            var speed=Math.Max(da.Length,db.Length);
            if(!double.IsFinite(speed)||!(speed>0))return Result(WalkingCertificateStatus.Unsupported,WalkingCertificateFailure.OriginalSpeed);
            var currentA=NCheck(motion.CurrentA,WalkingCertificateFailure.NonfiniteCurrentAxis);
            var currentB=NCheck(motion.CurrentB,WalkingCertificateFailure.NonfiniteCurrentAxis);
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
            if(!(currentA.X.High<currentB.X.Low || currentB.X.High<currentA.X.Low ||
                currentA.Y.High<currentB.Y.Low || currentB.Y.High<currentA.Y.Low ||
                currentA.Z.High<currentB.Z.Low || currentB.Z.High<currentA.Z.Low))
                return Result(WalkingCertificateStatus.Unsupported,WalkingCertificateFailure.AxisNotUniformlySeparated);
            var am=new WalkingCertificateHull(motion.Outer.A0,motion.Outer.A1,motion.Outer.A0,motion.Outer.A1,motion.Outer.Threshold);
            var bm=new WalkingCertificateHull(motion.Outer.B0,motion.Outer.B1,motion.Outer.B0,motion.Outer.B1,motion.Outer.Threshold);
            if(!WalkingHullProjection(in am,x,y,z,proposedAxis,out var al)||!WalkingHullProjection(in bm,x,y,z,proposedAxis,out var bl))
                return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.EndpointSupport);
            var supportA=NSub(NPoint(al),NPoint(motion.ErrorA)).Low;
            var supportB=NSub(NPoint(bl),NPoint(motion.ErrorB)).Low;
            var common=NSub(NPoint(all12Lower),NPoint(Math.Max(motion.ErrorA,motion.ErrorB))).Low;
            if(!(supportA>0)||!(supportB>0)||!(common>0))return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.NonpositivePhysicalSupport);
            if(!NIntersectFalse(currentA,currentB,x,y,z))return Result(WalkingCertificateStatus.Refused,Valid?WalkingCertificateFailure.ComputedIntersectMayAccept:Failure);
            NClosest(currentA,x,y,z);var endA=Count;EndA=endA;MaskA=closestMask;
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
            NClosest(currentB,x,y,z);var endB=Count;EndB=endB;MaskB=closestMask;
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
            AddCandidate(NSegments(currentA,currentB,x,y,0));
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
            AddCandidate(NSegments(currentA,currentB,y,z,1));
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
            AddCandidate(NSegments(currentA,currentB,z,x,2));
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
            if(Count is <5 or >19)return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.CandidateInventory);
            var capsuleBox=NHull(currentA,currentB);var triangleBox=NHull(NHull(NPoint(x),NPoint(y)),NPoint(z));
            var bestLow=double.PositiveInfinity;var bestUpper=0d;
            for(var i=0;i<Count;i++)
            {
                var support=i<endA?supportA:i<endB?supportB:common;
                var error=candidates[i];
                if(!double.IsFinite(error)||error<0)return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.NonfiniteCandidateError);
                var preDifference=NSub(NExpand(capsuleBox,error),NExpand(triangleBox,error));
                var subtractionError=NNorm(NUlp(preDifference));
                var totalError=NSum(error,subtractionError);
                var normLow=NSub(NPoint(support),NPoint(totalError)).Low;
                if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
                if(!(normLow>0))return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.CandidateErrorConsumesSupport);
                var sx=NMul(preDifference.X,preDifference.X);var sy=NMul(preDifference.Y,preDifference.Y);var sz=NMul(preDifference.Z,preDifference.Z);
                var sumXY=NAdd(sx,sy);var sumXYZ=NAdd(sumXY,sz);
                var eq=NAdd(NAdd(NAdd(NAdd(NUlp(sx),NUlp(sy)),NUlp(sz)),NUlp(sumXY)),NUlp(sumXYZ));
                var squaredLow=NSub(NMul(NPoint(normLow),NPoint(normLow)),eq).Low;
                var squaredUpper=sumXYZ.High;
                if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
                if(!(squaredLow>0)||!double.IsFinite(squaredUpper)||squaredUpper<squaredLow)
                    return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.ComputedSquaredNorm);
                bestLow=Math.Min(bestLow,squaredLow);bestUpper=Math.Max(bestUpper,squaredUpper);
            }
            var distance=NCheck(new FaceInterval(bestLow,bestUpper).Sqrt(),WalkingCertificateFailure.NonfiniteComputedDistance);
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure);
            var outer=radius+1e-4;
            if(!double.IsFinite(outer)||!(distance.Low>outer))return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.ContactDistance,distance.Low,distance.High);
            var advance=NDiv(NSub(NSub(distance,NPoint(radius)),NPoint(1e-4)),NPoint(speed));
            if(!Valid)return Result(WalkingCertificateStatus.Refused,Failure,distance.Low,distance.High);
            if(!(advance.Low>1e-12))return Result(WalkingCertificateStatus.Refused,WalkingCertificateFailure.AdvanceTolerance,distance.Low,distance.High,advance.Low);
            return Result(WalkingCertificateStatus.Proven,WalkingCertificateFailure.None,distance.Low,distance.High,advance.Low);
        }
        private readonly WalkingNumericProof Result(WalkingCertificateStatus status,WalkingCertificateFailure reason,
            double low=double.NaN,double high=double.NaN,double advance=double.NaN)=>
            new(status,reason,Count,Lobes,SegmentMask0,SegmentMask1,SegmentMask2,low,high,advance,MaskA,MaskB,EndA,EndB);
    }
}

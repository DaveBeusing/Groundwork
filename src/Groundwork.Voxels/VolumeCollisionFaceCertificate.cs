namespace Groundwork.Voxels;

internal static partial class VolumeCollision
{
    // Optional terminal certificate, never an additional iterative sweep. All interval endpoints
    // enclose exact real arithmetic on the supplied binary64 values; uncertainty rejects the proof.
    internal static bool TryFinishFace(VolumeGeneration g, CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double r, double skin,
        int nearestMesh, int nearestTriangle, VolumeQueryLimits limits, ref int tests,
        out VolumeSweepResult result, bool exhaustive = false, scoped ReadOnlySpan<LeafRangeRef> leaves = default)
    {
        result=default;
        if(limits.Iterations<VolumeQueryLimits.Default.Iterations || !limits.Valid ||
            a!=b || da!=db || !a.Finite || !da.Finite || !double.IsFinite(currentFraction) ||
            currentFraction<0 || currentFraction>=1 || !(r>0) || !(skin>0) ||
            !double.IsFinite(r+skin) || nearestMesh<0 || nearestMesh>=g.Artifacts!.Meshes.Length)
            return false;
        var mesh=g.Artifacts.Meshes[nearestMesh];
        if(nearestTriangle<0 || nearestTriangle>=mesh.Triangles.Length || tests>=limits.TriangleTests) return false;
        tests++; // Selected feature inspection and interval proof.
        var triangle=mesh.Triangles[nearestTriangle];
        var offset=MeshOffset(g,mesh);
        var x=Vertex(offset,triangle.A.Position); var y=Vertex(offset,triangle.B.Position); var z=Vertex(offset,triangle.C.Position);
        var ix=FaceIntervalVector.Point(x); var iy=FaceIntervalVector.Point(y); var iz=FaceIntervalVector.Point(z);
        var face=FaceIntervalVector.Cross(iy-ix,iz-ix);
        var norm=FaceIntervalVector.Dot(face,face).Sqrt();
        if(!norm.Positive) return false;
        var current=a+da*currentFraction;
        var ip=FacePosition(a,da,currentFraction);
        var side=FaceIntervalVector.Dot(ip-ix,face);
        bool reverse=side.High<0;
        if(reverse) { face=-face; side=-side; }
        if(!side.Positive || !FaceInterior(ip,ix,iy,iz,face,reverse)) return false;
        var signed=side/norm;
        var closing=-FaceIntervalVector.Dot(FaceIntervalVector.Point(da),face)/norm;
        if(!closing.Positive || !signed.Finite) return false;

        // The midpoint only proposes a candidate. The interval checks below establish it.
        // Aim strictly inside the EXISTING skin band, with a quarter of the allowed
        // fraction guard. No radius, skin, contact threshold or query ceiling is enlarged.
        double approximateClosing=(closing.Low+closing.High)*0.5;
        double approximateDistance=(signed.Low+signed.High)*0.5;
        double outer=r+skin;
        double inset=Math.Min(skin*0.5,approximateClosing*2.5e-7);
        double candidate=currentFraction+(approximateDistance-(outer-inset))/approximateClosing;
        if(!double.IsFinite(candidate) || !(candidate>currentFraction) || candidate>1 ||
            candidate-currentFraction>1e-6) return false;
        var candidatePoint=a+da*candidate;
        var ic=FacePosition(a,da,candidate);
        if(!FaceInterior(ic,ix,iy,iz,face,reverse)) return false;
        var candidateSide=FaceIntervalVector.Dot(ic-ix,face);
        var candidateDistance=candidateSide/norm;
        // Strict same-side closing and a real distance in [r,R] are both certified.
        if(!candidateSide.Positive || !candidateDistance.Finite || candidateDistance.Low<r || candidateDistance.High>outer)
            return false;
        if(tests>=limits.TriangleTests) return false;
        tests++; // Original candidate geometry predicate, in addition to interval proof.
        double actual=SegmentTriangle(candidatePoint,candidatePoint,x,y,z,out var separation);
        if(!double.IsFinite(actual) || actual>outer || actual<r || !separation.Finite || separation.Length<=0) return false;

        var speed=FaceIntervalVector.Dot(FaceIntervalVector.Point(da),FaceIntervalVector.Point(da)).Sqrt();
        var delta=FaceInterval.Point(candidate)-FaceInterval.Point(currentFraction);
        var error=FaceInterpolationError(a,da,currentFraction,candidate);
        var threshold=FaceInterval.Point(outer)+speed*delta+error+FaceInterval.Point(1e-10);
        if(!threshold.Finite) return false;
        var queryBounds=VolumeCollisionQueryBounds.Create(current,current);
        // For arbitrary finite v: min_vertex Dot(p-vertex,v)/|v| <= distance(p,triangle).
        // Thus every other triangle stays outside R for the entire skipped segment:
        // distance is 1-Lipschitz and the interpolation rounding bound is explicit.
        if(!exhaustive && leaves.Length>0 && TryChargeLeafScan(g.Artifacts,leaves,1,limits,tests,out long leafTotal))
        {
            // Leaves collected for this sweep envelope exclude every other triangle for the whole
            // motion, so the same per-triangle proof over their eligible triangles suffices.
            long visited=0;
            foreach(var leaf in leaves)
            {
                var otherMesh=g.Artifacts.Meshes[leaf.MeshIndex];
                var otherOffset=MeshOffset(g,otherMesh);
                for(int relative=0;relative<leaf.TriangleCount;relative++)
                {
                    if((leaf.EligibilityMask&(1u<<relative))==0) continue;
                    int ti=leaf.FirstTriangle+relative;
                    visited++;
                    if(leaf.MeshIndex==nearestMesh && ti==nearestTriangle) continue;
                    if(tests>=limits.TriangleTests) return false;
                    tests++;
                    if(!FaceOtherTriangleClear(current,otherMesh.Triangles[ti],otherOffset,threshold.High)) return false;
                }
            }
            tests+=(int)(leafTotal-visited); // Retain the original logical ordinal charge.
        }
        else
        for(int mi=0;mi<g.Artifacts.Meshes.Length;mi++)
        {
            var otherMesh=g.Artifacts.Meshes[mi];
            var otherOffset=MeshOffset(g,otherMesh);
            var hierarchy=g.Artifacts.CollisionHierarchy[mi];
            int nodeIndex=0;
            for(int ti=0;ti<otherMesh.Triangles.Length;ti++)
            {
                if(!exhaustive && g.Artifacts.CollisionMetadata[mi].Valid &&
                    CertificateSkipRange(hierarchy,ref nodeIndex,ref ti,otherOffset,in queryBounds,
                        threshold.High,r,mi==nearestMesh?nearestTriangle:-1,1,limits,ref tests,out bool exhausted))
                {
                    if(exhausted) return false;
                    continue;
                }
                if(mi==nearestMesh && ti==nearestTriangle) continue;
                if(tests>=limits.TriangleTests) return false;
                tests++;
                if(!FaceOtherTriangleClear(current,otherMesh.Triangles[ti],otherOffset,threshold.High)) return false;
            }
        }
        // Preserve the original candidate normal calculation and normalization order.
        var normal=actual>1e-12?separation/actual:CollisionVector.Cross(y-x,z-x);
        if(normal.Length>0) normal/=normal.Length;
        result=new(VolumeQueryStatus.Contact,candidate,normal.Planet,g.Info,tests,triangle.IsTransition);
        return true;
    }

    private static bool FaceOtherTriangleClear(CollisionVector current, VolumeTriangle t, CollisionVector offset, double threshold)
    {
        var vx=Vertex(offset,t.A.Position); var vy=Vertex(offset,t.B.Position); var vz=Vertex(offset,t.C.Position);
        var v=current-Closest(current,vx,vy,vz);
        if(!v.Finite) return false;
        var iv=FaceIntervalVector.Point(v);
        var vn=FaceIntervalVector.Dot(iv,iv).Sqrt();
        if(!vn.Positive) return false;
        var pp=FaceIntervalVector.Point(current);
        var lx=FaceIntervalVector.Dot(pp-FaceIntervalVector.Point(vx),iv)/vn;
        var ly=FaceIntervalVector.Dot(pp-FaceIntervalVector.Point(vy),iv)/vn;
        var lz=FaceIntervalVector.Dot(pp-FaceIntervalVector.Point(vz),iv)/vn;
        return lx.Finite && ly.Finite && lz.Finite && Math.Min(lx.Low,Math.Min(ly.Low,lz.Low))>threshold;
    }

    /// <summary>Charges a leaf-restricted certificate scan like the complete ordinal scan. Returns false
    /// when the leaves are not in mesh order or the complete charge does not fit the budget; the
    /// caller then keeps the original complete scan.</summary>
    private static bool TryChargeLeafScan(VolumeArtifacts artifacts, scoped ReadOnlySpan<LeafRangeRef> leaves,
        long chargePerTriangle, VolumeQueryLimits limits, int tests, out long total)
    {
        total=0;
        foreach(var mesh in artifacts.Meshes) total+=mesh.Triangles.Length;
        for(int i=1;i<leaves.Length;i++)
            if(leaves[i].MeshIndex<leaves[i-1].MeshIndex) return false;
        return total*chargePerTriangle<=(long)limits.TriangleTests-tests;
    }

    /// <summary>Certifies emptiness of the entire remaining point-axis sweep using separating
    /// support planes. The separation returned by the existing distance routine merely proposes
    /// a vector; correctness does not depend on that routine finding the actual closest pair.</summary>
    internal static bool TryFinishSeparated(VolumeGeneration g, CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double r, double skin,
        VolumeQueryLimits limits, ref int tests, out VolumeSweepResult result, bool exhaustive = false,
        LooseBodyHoldTrace? rejectionTrace = null, int rejectionSweep = 0, scoped ReadOnlySpan<LeafRangeRef> leaves = default)
    {
        result=default;
        var rejection=default(HoldSeparatedRejection);
        if(rejectionTrace is not null)
        {
            rejection.Sweep=rejectionSweep; rejection.Mesh=rejection.Triangle=-1;
            rejection.CollisionIdentity=g.CollisionIdentity; rejection.Terrain=g.Info;
            rejection.Fraction=currentFraction; rejection.Radius=r; rejection.Skin=skin;
            rejection.OriginalA=a.Planet; rejection.OriginalB=b.Planet;
            rejection.MotionA=da.Planet; rejection.MotionB=db.Planet;
        }
        if(limits.Iterations<VolumeQueryLimits.Default.Iterations || !limits.Valid ||
            a!=b || da!=db || !a.Finite || !da.Finite || !double.IsFinite(currentFraction) ||
            currentFraction<0 || currentFraction>1 || !(r>0) || !(skin>0) ||
            !double.IsFinite(r+skin) || tests<0 || tests>limits.TriangleTests)
            return RejectSeparated(rejectionTrace,rejectionSweep,"Precondition",in rejection,tests,limits.TriangleTests);
        var current=a+da*currentFraction;
        var last=a+da;
        if(rejectionTrace is not null) { rejection.HasEndpoints=true; rejection.Current=current.Planet; rejection.Last=last.Planet; }
        if(!current.Finite || !last.Finite) return RejectSeparated(rejectionTrace,rejectionSweep,"NonfiniteEndpoints",in rejection,tests,limits.TriangleTests);
        var firstInterval=FacePosition(a,da,currentFraction);
        var lastInterval=FacePosition(a,da,1);
        // Endpoint intervals enclose the exact affine endpoints, hence by linearity
        // their support minimum bounds the entire ideal affine segment. For every
        // rounded interpolation inside that segment, additionally subtract the proved
        // interpolation error (implemented as a larger required separation).
        // FaceInterpolationError bounds TWO endpoint errors; that is conservative
        // here, where the endpoint proof already covers the ideal segment.
        var threshold=FaceInterval.Point(r)+FaceInterval.Point(1e-10)+
            FaceInterpolationError(a,da,currentFraction,1);
        if(rejectionTrace is not null) { rejection.HasThreshold=true; rejection.Threshold=threshold.High; }
        if(!threshold.Finite) return RejectSeparated(rejectionTrace,rejectionSweep,"NonfiniteThreshold",in rejection,tests,limits.TriangleTests);
        var baseRejection=rejection;
        var queryBounds=VolumeCollisionQueryBounds.Create(current,last);
        var artifacts=g.Artifacts!;
        if(!exhaustive && leaves.Length>0 && TryChargeLeafScan(artifacts,leaves,1,limits,tests,out long leafTotal))
        {
            long visited=0;
            foreach(var leaf in leaves)
            {
                int mi=leaf.MeshIndex;
                var mesh=artifacts.Meshes[mi];
                var offset=MeshOffset(g,mesh);
                for(int relative=0;relative<leaf.TriangleCount;relative++)
                {
                    if((leaf.EligibilityMask&(1u<<relative))==0) continue;
                    int ti=leaf.FirstTriangle+relative;
                    visited++;
                    if(rejectionTrace is not null) { rejection=baseRejection; rejection.Mesh=mi; rejection.Triangle=ti; }
                    if(tests>=limits.TriangleTests) return RejectSeparated(rejectionTrace,rejectionSweep,"TriangleBudget",in rejection,tests,limits.TriangleTests);
                    tests++;
                    if(SeparatedTriangleRejection(mesh.Triangles[ti],offset,current,last,firstInterval,lastInterval,threshold,rejectionTrace,ref rejection) is { } reason)
                        return RejectSeparated(rejectionTrace,rejectionSweep,reason,in rejection,tests,limits.TriangleTests);
                }
            }
            tests+=(int)(leafTotal-visited); // Retain the original logical ordinal charge.
            result=new(VolumeQueryStatus.Clear,1,default,g.Info,tests);
            return true;
        }
        for(int mi=0;mi<artifacts.Meshes.Length;mi++)
        {
            var mesh=artifacts.Meshes[mi];
            var offset=MeshOffset(g,mesh);
            var hierarchy=artifacts.CollisionHierarchy[mi];
            int nodeIndex=0;
            for(int ti=0;ti<mesh.Triangles.Length;ti++)
            {
                if(rejectionTrace is not null) { rejection=baseRejection; rejection.Mesh=mi; rejection.Triangle=ti; }
                if(!exhaustive && artifacts.CollisionMetadata[mi].Valid &&
                    CertificateSkipRange(hierarchy,ref nodeIndex,ref ti,offset,in queryBounds,
                        threshold.High,r,-1,1,limits,ref tests,out bool exhausted))
                {
                    if(exhausted)
                    {
                        if(rejectionTrace is not null) rejection.Triangle=ti;
                        return RejectSeparated(rejectionTrace,rejectionSweep,"TriangleBudgetSkippedRange",in rejection,tests,limits.TriangleTests);
                    }
                    continue;
                }
                if(tests>=limits.TriangleTests) return RejectSeparated(rejectionTrace,rejectionSweep,"TriangleBudget",in rejection,tests,limits.TriangleTests);
                tests++;
                if(SeparatedTriangleRejection(mesh.Triangles[ti],offset,current,last,firstInterval,lastInterval,threshold,rejectionTrace,ref rejection) is { } reason)
                    return RejectSeparated(rejectionTrace,rejectionSweep,reason,in rejection,tests,limits.TriangleTests);
            }
        }
        result=new(VolumeQueryStatus.Clear,1,default,g.Info,tests);
        return true;
    }

    // One triangle of the separated certificate. Returns a rejection reason, or null when the
    // triangle's support lower bound stays above the threshold for the whole remaining segment.
    private static string? SeparatedTriangleRejection(VolumeTriangle triangle, CollisionVector offset,
        CollisionVector current, CollisionVector last, FaceIntervalVector firstInterval, FaceIntervalVector lastInterval,
        FaceInterval threshold, LooseBodyHoldTrace? rejectionTrace, ref HoldSeparatedRejection rejection)
    {
        var x=Vertex(offset,triangle.A.Position); var y=Vertex(offset,triangle.B.Position); var z=Vertex(offset,triangle.C.Position);
        if(rejectionTrace is not null) { rejection.HasTriangle=true; rejection.TriangleA=x.Planet; rejection.TriangleB=y.Planet; rejection.TriangleC=z.Planet; }
        _=SegmentTriangle(current,last,x,y,z,out var v);
        if(rejectionTrace is not null) { rejection.HasProposal=true; rejection.Proposal=v.Planet; }
        if(!v.Finite) return "NonfiniteProposal";
        var iv=FaceIntervalVector.Point(v);
        var norm=FaceIntervalVector.Dot(iv,iv).Sqrt();
        if(rejectionTrace is not null) { rejection.HasNorm=true; rejection.NormLow=norm.Low; rejection.NormHigh=norm.High; }
        if(!norm.Positive) return "NonpositiveNorm";
        var ix=FaceIntervalVector.Point(x); var iy=FaceIntervalVector.Point(y); var iz=FaceIntervalVector.Point(z);
        var ax=FaceIntervalVector.Dot(firstInterval-ix,iv)/norm;
        var ay=FaceIntervalVector.Dot(firstInterval-iy,iv)/norm;
        var az=FaceIntervalVector.Dot(firstInterval-iz,iv)/norm;
        var bx=FaceIntervalVector.Dot(lastInterval-ix,iv)/norm;
        var by=FaceIntervalVector.Dot(lastInterval-iy,iv)/norm;
        var bz=FaceIntervalVector.Dot(lastInterval-iz,iv)/norm;
        if(rejectionTrace is not null)
        {
            rejection.HasBounds=true;
            rejection.FirstA=ax.Low; rejection.FirstB=ay.Low; rejection.FirstC=az.Low;
            rejection.LastA=bx.Low; rejection.LastB=by.Low; rejection.LastC=bz.Low;
            rejection.FirstAFinite=ax.Finite; rejection.FirstBFinite=ay.Finite; rejection.FirstCFinite=az.Finite;
            rejection.LastAFinite=bx.Finite; rejection.LastBFinite=by.Finite; rejection.LastCFinite=bz.Finite;
        }
        if(!ax.Finite || !ay.Finite || !az.Finite || !bx.Finite || !by.Finite || !bz.Finite)
            return "NonfiniteSupportBound";
        double lower=Math.Min(Math.Min(ax.Low,Math.Min(ay.Low,az.Low)),Math.Min(bx.Low,Math.Min(by.Low,bz.Low)));
        if(rejectionTrace is not null) { rejection.HasMinimum=true; rejection.MinimumLower=lower; }
        // Dot(p-q,v)/|v| is a lower bound for |p-q| by Cauchy-Schwarz.
        // Its minimum on segment x triangle occurs at endpoint/vertex pairs.
        if(lower<=threshold.High) return "SupportLowerNotAboveThreshold";
        return null;
    }

    private static bool RejectSeparated(LooseBodyHoldTrace? trace, int sweep, string reason,
        in HoldSeparatedRejection value, int tests, int budget)
    {
        if(trace is not null)
        {
            var rejection=value;
            rejection.Captured=true; rejection.Reason=reason;
            rejection.TriangleTests=tests; rejection.TriangleBudget=budget;
            trace.RecordSeparatedRejection(sweep,in rejection);
        }
        return false;
    }

    /// <summary>Resolves a previous iteration failure with the unchanged floating-point
    /// contact predicate and a separately certified nonpenetrating prefix. This does not
    /// certify the earliest skin-entry time or an interval upper bound for the real-valued
    /// contact distance. Analytic roots/minima only propose candidates; the original ordered
    /// narrowphase supplies contact, normal and transition ties.</summary>
    internal static bool TryFinishSkinContact(VolumeGeneration g, CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double r, double skin,
        int nearestMesh, int nearestTriangle, VolumeQueryLimits limits, ref int tests,
        out VolumeSweepResult result, bool exhaustive = false)
    {
        var manifold=default(VolumeCollisionContactManifold);
        return TryFinishSkinContact(g,a,b,da,db,currentFraction,r,skin,nearestMesh,nearestTriangle,limits,
            ref tests,ref manifold,out result,exhaustive);
    }

    internal static bool TryFinishSkinContact(VolumeGeneration g, CollisionVector a, CollisionVector b,
        CollisionVector da, CollisionVector db, double currentFraction, double r, double skin,
        int nearestMesh, int nearestTriangle, VolumeQueryLimits limits, ref int tests,
        scoped ref VolumeCollisionContactManifold manifold,out VolumeSweepResult result, bool exhaustive = false,
        scoped ReadOnlySpan<LeafRangeRef> leaves = default)
    {
        manifold.Invalidate(); // Preserve the original query anchor, never its iteration proposals.
        result=default;
        if(limits.Iterations<VolumeQueryLimits.Default.Iterations || !limits.Valid ||
            a!=b || da!=db || !a.Finite || !da.Finite || !double.IsFinite(currentFraction) ||
            currentFraction<0 || currentFraction>=1 || !(r>0) || !(skin>0) ||
            !double.IsFinite(r+skin) || tests<0 || tests>=limits.TriangleTests ||
            nearestMesh<0 || nearestMesh>=g.Artifacts!.Meshes.Length) return false;
        var selectedMesh=g.Artifacts.Meshes[nearestMesh];
        if(nearestTriangle<0 || nearestTriangle>=selectedMesh.Triangles.Length) return false;
        tests++; // Inspect the selected proposal feature once, before generating roots.
        var selected=selectedMesh.Triangles[nearestTriangle];
        var selectedOffset=MeshOffset(g,selectedMesh);
        var x=Vertex(selectedOffset,selected.A.Position); var y=Vertex(selectedOffset,selected.B.Position); var z=Vertex(selectedOffset,selected.C.Position);
        double outer=r+skin;
        double proposalRadius=r+skin*0.5;
        Span<double> candidates=stackalloc double[20];
        int count=0;
        var face=CollisionVector.Cross(y-x,z-x);
        double faceLength=face.Length;
        if(double.IsFinite(faceLength) && faceLength>0)
        {
            var unit=face/faceLength;
            double distance=CollisionVector.Dot(a-x,unit), slope=CollisionVector.Dot(da,unit);
            if(double.IsFinite(distance) && double.IsFinite(slope) && slope!=0)
            {
                SkinInsert(candidates,ref count,(proposalRadius-distance)/slope,currentFraction);
                SkinInsert(candidates,ref count,(-proposalRadius-distance)/slope,currentFraction);
            }
        }
        SkinEdgeCandidates(candidates,ref count,a,da,x,y,proposalRadius,currentFraction);
        SkinEdgeCandidates(candidates,ref count,a,da,y,z,proposalRadius,currentFraction);
        SkinEdgeCandidates(candidates,ref count,a,da,z,x,proposalRadius,currentFraction);
        SkinVertexCandidates(candidates,ref count,a,da,x,proposalRadius,currentFraction);
        SkinVertexCandidates(candidates,ref count,a,da,y,proposalRadius,currentFraction);
        SkinVertexCandidates(candidates,ref count,a,da,z,proposalRadius,currentFraction);
        var current=a+da*currentFraction;
        var last=a+da;
        if(!current.Finite || !last.Finite) return false;
        var startInterval=FacePosition(a,da,currentFraction);
        double frontLimit=r-skin, backLimit=-r+skin;
        var artifacts=g.Artifacts;
        double speed=da.Length;
        long leafTotal=0;
        bool useLeaves=!exhaustive && leaves.Length>0 && TryChargeLeafScan(artifacts,leaves,2L*count,limits,tests,out leafTotal);
        for(int ci=0;ci<count;ci++)
        {
            double fraction=candidates[ci];
            manifold.BeginIteration(fraction);
            var separatingMotion=CreateSeparatingSkinMotion(a,b,da,db,fraction,r,skin);
            var candidate=a+da*fraction;
            if(!candidate.Finite) continue;
            var candidateInterval=FacePosition(a,da,fraction);
            var interpolationError=FaceInterpolationError(a,da,currentFraction,fraction);
            var threshold=FaceInterval.Point(r)+FaceInterval.Point(1e-10)+interpolationError;
            var contactExclusion=FaceInterval.Point(outer)+interpolationError;
            if(!threshold.Finite || !contactExclusion.Finite) continue;
            double skipThreshold=Math.Max(threshold.High,contactExclusion.High);
            var queryBounds=VolumeCollisionQueryBounds.Create(current,candidate);
            bool safe=true, nearestTransition=false;
            double nearest=double.PositiveInfinity;
            var normal=default(CollisionVector);
            if(useLeaves)
            {
                long visited=0;
                foreach(var leaf in leaves)
                {
                    if(!safe) break;
                    int mi=leaf.MeshIndex;
                    var mesh=artifacts.Meshes[mi];
                    var offset=MeshOffset(g,mesh);
                    for(int relative=0;relative<leaf.TriangleCount;relative++)
                    {
                        if((leaf.EligibilityMask&(1u<<relative))==0) continue;
                        int ti=leaf.FirstTriangle+relative;
                        visited++;
                        var outcome=SkinContactTriangle(mesh.Triangles[ti],offset,mi,ti,current,candidate,last,startInterval,
                            candidateInterval,threshold.High,frontLimit,backLimit,r,skin,speed,fraction,in separatingMotion,limits,
                            ref tests,ref manifold,ref nearest,ref normal,ref nearestTransition);
                        if(outcome==SkinTriangleOutcome.Budget) { manifold.Invalidate(); return false; }
                        if(outcome==SkinTriangleOutcome.Unsafe) { safe=false; break; }
                    }
                }
                if(safe) tests+=(int)((leafTotal-visited)*2); // Original proof+candidate charge per ordinal.
            }
            else
            for(int mi=0;mi<artifacts.Meshes.Length && safe;mi++)
            {
                var mesh=artifacts.Meshes[mi];
                var offset=MeshOffset(g,mesh);
                var hierarchy=artifacts.CollisionHierarchy[mi];
                int nodeIndex=0;
                for(int ti=0;ti<mesh.Triangles.Length;ti++)
                {
                    if(!exhaustive && artifacts.CollisionMetadata[mi].Valid &&
                        CertificateSkipRange(hierarchy,ref nodeIndex,ref ti,offset,in queryBounds,
                            skipThreshold,r,-1,2,limits,ref tests,out bool exhausted))
                    {
                        if(exhausted) { manifold.Invalidate(); return false; }
                        continue;
                    }
                    var outcome=SkinContactTriangle(mesh.Triangles[ti],offset,mi,ti,current,candidate,last,startInterval,
                        candidateInterval,threshold.High,frontLimit,backLimit,r,skin,speed,fraction,in separatingMotion,limits,
                        ref tests,ref manifold,ref nearest,ref normal,ref nearestTransition);
                    if(outcome==SkinTriangleOutcome.Budget) { manifold.Invalidate(); return false; }
                    if(outcome==SkinTriangleOutcome.Unsafe) { safe=false; break; }
                }
            }
            if(safe && nearest>=r && nearest<=outer && normal.Finite && normal.Length>0)
            {
                result=new(VolumeQueryStatus.Contact,fraction,normal.Planet,g.Info,tests,nearestTransition);
                manifold.Confirm(fraction);
                return true;
            }
        }
        manifold.Invalidate();
        return false;
    }

    private enum SkinTriangleOutcome { Continue, Unsafe, Budget }

    // One triangle of the skin-contact certificate: prefix proof, then the original ordered
    // candidate predicate, manifold proposal and nearest/transition aggregation.
    private static SkinTriangleOutcome SkinContactTriangle(VolumeTriangle triangle, CollisionVector offset, int mi, int ti,
        CollisionVector current, CollisionVector candidate, CollisionVector last, FaceIntervalVector startInterval,
        FaceIntervalVector candidateInterval, double thresholdHigh, double frontLimit, double backLimit, double r,
        double skin, double speed, double fraction, in SeparatingSkinMotion separatingMotion, VolumeQueryLimits limits,
        ref int tests, scoped ref VolumeCollisionContactManifold manifold, ref double nearest, ref CollisionVector normal,
        ref bool nearestTransition)
    {
        if(tests>=limits.TriangleTests) return SkinTriangleOutcome.Budget;
        tests++; // Prefix support proposal AND outward-rounded proof for this triangle.
        var vx=Vertex(offset,triangle.A.Position); var vy=Vertex(offset,triangle.B.Position); var vz=Vertex(offset,triangle.C.Position);
        _=SegmentTriangle(current,candidate,vx,vy,vz,out var v);
        if(!SkinPrefixSeparated(startInterval,candidateInterval,vx,vy,vz,v,thresholdHigh))
            return SkinTriangleOutcome.Unsafe;
        if(tests>=limits.TriangleTests) return SkinTriangleOutcome.Budget;
        tests++; // Original ordered candidate plane predicate and narrowphase.
        var triangleFace=CollisionVector.Cross(vy-vx,vz-vx);
        double triangleFaceLength=triangleFace.Length;
        if(triangleFaceLength>1e-12)
        {
            triangleFace/=triangleFaceLength;
            var fromA=CollisionVector.Dot(candidate-vx,triangleFace);
            var fromB=CollisionVector.Dot(candidate-vx,triangleFace);
            var toA=CollisionVector.Dot(last-vx,triangleFace);
            var toB=CollisionVector.Dot(last-vx,triangleFace);
            if(Math.Min(Math.Min(fromA,fromB),Math.Min(toA,toB))>=frontLimit ||
                Math.Max(Math.Max(fromA,fromB),Math.Max(toA,toB))<=backLimit) return SkinTriangleOutcome.Continue;
        }
        double distance=SegmentTriangle(candidate,candidate,vx,vy,vz,out var separation);
        // This is the existing final candidate scan, after the unchanged prefix
        // proof and charged plane/narrowphase. No rescan or additional TOI/query.
        if(manifold.Wants(distance,r,skin,speed,fraction))
        {
            var proposalNormal=distance>1e-12?separation/distance:CollisionVector.Cross(vy-vx,vz-vx);
            if(proposalNormal.Length>0) proposalNormal/=proposalNormal.Length;
            manifold.Consider(new(proposalNormal,mi,ti,distance,triangle.IsTransition));
        }
        if(TryExcludeSeparatingSkinTriangle(in separatingMotion,
            vx,vy,vz,distance,separation)) return SkinTriangleOutcome.Continue;
        var n=distance>1e-12?separation/distance:CollisionVector.Cross(vy-vx,vz-vx);
        if(n.Length>0) n/=n.Length;
        if(distance<nearest-1e-10) { nearest=distance; normal=n; nearestTransition=triangle.IsTransition; }
        else if(Math.Abs(distance-nearest)<=1e-10 && triangle.IsTransition) nearestTransition=true;
        return SkinTriangleOutcome.Continue;
    }

    // Most prefixes fail an endpoint bound of SkinPrefixSeparated, so decide those without intervals. Every interval
    // operation contains the rounded result of the same operation on contained values: these plain values are never
    // below the lower bounds there, and the proof's threshold is never below radius-skin. A value at or below it
    // therefore refutes the proof. Anything else, including NaN, leaves the decision to the proof.
    private static bool SkinPrefixFails(CollisionVector end,CollisionVector x,CollisionVector y,CollisionVector z,
        CollisionVector v,double threshold)
    {
        double scale=1/v.Length;
        return CollisionVector.Dot(end-x,v)*scale<=threshold || CollisionVector.Dot(end-y,v)*scale<=threshold ||
            CollisionVector.Dot(end-z,v)*scale<=threshold;
    }

    private static bool SkinPrefixSeparated(FaceIntervalVector first,FaceIntervalVector last,
        CollisionVector x,CollisionVector y,CollisionVector z,CollisionVector v,double threshold)
    {
        if(!v.Finite) return false;
        var iv=FaceIntervalVector.Point(v);
        var norm=FaceIntervalVector.Dot(iv,iv).Sqrt();
        if(!norm.Positive) return false;
        var ix=FaceIntervalVector.Point(x); var iy=FaceIntervalVector.Point(y); var iz=FaceIntervalVector.Point(z);
        // The result is the conjunction of six independent, side-effect-free bounds, so the
        // evaluation order cannot change it. Remaining-path endpoint bounds go first: an
        // inward or grazing motion almost always fails there, before the start bounds.
        var bx=FaceIntervalVector.Dot(last-ix,iv)/norm;
        if(!bx.Finite || !(bx.Low>threshold)) return false;
        var by=FaceIntervalVector.Dot(last-iy,iv)/norm;
        if(!by.Finite || !(by.Low>threshold)) return false;
        var bz=FaceIntervalVector.Dot(last-iz,iv)/norm;
        if(!bz.Finite || !(bz.Low>threshold)) return false;
        var ax=FaceIntervalVector.Dot(first-ix,iv)/norm;
        if(!ax.Finite || !(ax.Low>threshold)) return false;
        var ay=FaceIntervalVector.Dot(first-iy,iv)/norm;
        if(!ay.Finite || !(ay.Low>threshold)) return false;
        var az=FaceIntervalVector.Dot(first-iz,iv)/norm;
        // Equivalent to all finite && minimum of all six Low values > threshold.
        // An early failure avoids later arithmetic; true still requires every bound.
        return az.Finite && az.Low>threshold;
    }

    private static void SkinEdgeCandidates(Span<double> candidates,ref int count,CollisionVector a,
        CollisionVector d,CollisionVector x,CollisionVector y,double radius,double currentFraction)
    {
        var edge=y-x;
        double lengthSquared=CollisionVector.Dot(edge,edge);
        if(!double.IsFinite(lengthSquared) || lengthSquared<=0) return;
        var from=a-x;
        var origin=from-edge*(CollisionVector.Dot(from,edge)/lengthSquared);
        var motion=d-edge*(CollisionVector.Dot(d,edge)/lengthSquared);
        SkinQuadratic(candidates,ref count,CollisionVector.Dot(motion,motion),
            2*CollisionVector.Dot(origin,motion),CollisionVector.Dot(origin,origin)-radius*radius,currentFraction);
    }

    private static void SkinVertexCandidates(Span<double> candidates,ref int count,CollisionVector a,
        CollisionVector d,CollisionVector vertex,double radius,double currentFraction)
    {
        var from=a-vertex;
        SkinQuadratic(candidates,ref count,CollisionVector.Dot(d,d),2*CollisionVector.Dot(from,d),
            CollisionVector.Dot(from,from)-radius*radius,currentFraction);
    }

    private static void SkinQuadratic(Span<double> candidates,ref int count,double aa,double bb,double cc,double currentFraction)
    {
        if(!double.IsFinite(aa) || !double.IsFinite(bb) || !double.IsFinite(cc) || aa<=0) return;
        double minimum=-bb/(2*aa);
        double discriminant=bb*bb-4*aa*cc;
        if(double.IsFinite(discriminant) && discriminant>=0)
        {
            double root=Math.Sqrt(discriminant);
            double q=-0.5*(bb+Math.CopySign(root,bb));
            if(q!=0)
            {
                SkinInsert(candidates,ref count,q/aa,currentFraction);
                SkinInsert(candidates,ref count,cc/q,currentFraction);
            }
            else SkinInsert(candidates,ref count,minimum,currentFraction);
        }
        SkinInsert(candidates,ref count,minimum,currentFraction);
    }

    private static void SkinInsert(Span<double> candidates,ref int count,double value,double currentFraction)
    {
        if(!double.IsFinite(value) || value<=currentFraction || value>1 || count>=candidates.Length) return;
        int slot=0;
        while(slot<count && candidates[slot]<value) slot++;
        if(slot<count && candidates[slot]==value) return;
        for(int i=count;i>slot;i--) candidates[i]=candidates[i-1];
        candidates[slot]=value;
        count++;
    }

    // Reuse the generation-owned original-order hierarchy. A successful bound proves
    // every triangle in the contiguous range irrelevant to the requested certificate.
    // No selected face range may escape its individual proof. Skin-contact ranges must
    // be irrelevant to BOTH the physical prefix and the candidate contact/tie scan.
    private static bool CertificateSkipRange(VolumeCollisionRange[] hierarchy,ref int nodeIndex,
        ref int triangleIndex,CollisionVector offset,in VolumeCollisionQueryBounds queryBounds,
        double threshold,double radius,int protectedTriangle,int chargePerTriangle,
        VolumeQueryLimits limits,ref int tests,out bool exhausted)
    {
        exhausted=false;
        while(nodeIndex<hierarchy.Length && hierarchy[nodeIndex].FirstTriangle==triangleIndex)
        {
            var node=hierarchy[nodeIndex];
            bool protects=protectedTriangle>=node.FirstTriangle &&
                protectedTriangle-node.FirstTriangle<node.TriangleCount;
            if(!protects && node.Bounds.CannotImprove(offset,in queryBounds,threshold,radius))
            {
                // Division before multiplication prevents overflow, including the 2*N
                // combined skin proof/contact charge. An unaffordable skip exhausts the
                // same fixed cap; it never becomes a free geometry certificate.
                if(node.TriangleCount>(limits.TriangleTests-tests)/chargePerTriangle)
                {
                    tests=limits.TriangleTests;
                    exhausted=true;
                    return true;
                }
                tests+=node.TriangleCount*chargePerTriangle;
                triangleIndex+=node.TriangleCount-1;
                nodeIndex=node.Escape;
                return true;
            }
            nodeIndex++;
        }
        return false;
    }

    private static FaceIntervalVector FacePosition(CollisionVector a,CollisionVector d,double fraction) =>
        FaceIntervalVector.Point(a)+FaceIntervalVector.Point(d)*FaceInterval.Point(fraction);

    private static bool FaceInterior(FaceIntervalVector p,FaceIntervalVector a,FaceIntervalVector b,
        FaceIntervalVector c,FaceIntervalVector orientedFace,bool reversed)
    {
        // Original winding determines the prism, even when the separating normal was flipped.
        var originalFace=reversed?-orientedFace:orientedFace;
        return FaceIntervalVector.Dot(FaceIntervalVector.Cross(b-a,p-a),originalFace).Positive &&
            FaceIntervalVector.Dot(FaceIntervalVector.Cross(c-b,p-b),originalFace).Positive &&
            FaceIntervalVector.Dot(FaceIntervalVector.Cross(a-c,p-c),originalFace).Positive;
    }

    private static FaceInterval FaceInterpolationError(CollisionVector a,CollisionVector d,double first,double last)
    {
        // A whole ULP per rounded multiply and add encloses their error (including
        // subnormals). The magnitude bounds cover every t in [first,last].
        static FaceInterval Coordinate(double origin,double direction,double first,double last)
        {
            double product=Math.Max(Math.Abs(direction*first),Math.Abs(direction*last));
            product=Math.BitIncrement(product);
            double sum=(FaceInterval.Point(Math.Abs(origin))+FaceInterval.Point(product)).High;
            if(!double.IsFinite(sum)) return new(double.NaN,double.NaN);
            double pe=Math.BitIncrement(product)-product;
            double se=Math.BitIncrement(sum)-sum;
            return FaceInterval.Point(pe)+FaceInterval.Point(se);
        }
        var x=Coordinate(a.X,d.X,first,last); var y=Coordinate(a.Y,d.Y,first,last); var z=Coordinate(a.Z,d.Z,first,last);
        // Both the starting sample and any later interpolated sample may round:
        // |fl(a+d*t)-fl(a+d*t0)| <= |d|*|t-t0| + E(t) + E(t0).
        return (x*x+y*y+z*z).Sqrt()*FaceInterval.Point(2);
    }

    private readonly record struct FaceInterval(double Low,double High)
    {
        internal bool Finite => double.IsFinite(Low)&&double.IsFinite(High)&&Low<=High;
        internal bool Positive => Finite&&Low>0;
        internal static FaceInterval Point(double value)=>new(value,value);
        public static FaceInterval operator +(FaceInterval a,FaceInterval b)=>new(Math.BitDecrement(a.Low+b.Low),Math.BitIncrement(a.High+b.High));
        public static FaceInterval operator -(FaceInterval a)=>new(-a.High,-a.Low);
        public static FaceInterval operator -(FaceInterval a,FaceInterval b)=>a+-b;
        public static FaceInterval operator *(FaceInterval a,FaceInterval b)
        {
            double aa=a.Low*b.Low,ab=a.Low*b.High,ba=a.High*b.Low,bb=a.High*b.High;
            return new(Math.BitDecrement(Math.Min(Math.Min(aa,ab),Math.Min(ba,bb))),Math.BitIncrement(Math.Max(Math.Max(aa,ab),Math.Max(ba,bb))));
        }
        public static FaceInterval operator /(FaceInterval a,FaceInterval b) => !b.Positive
            ?new(double.NaN,double.NaN):a*new FaceInterval(Math.BitDecrement(1/b.High),Math.BitIncrement(1/b.Low));
        internal FaceInterval Sqrt()=>!Finite||High<0?new(double.NaN,double.NaN):
            new(Math.Max(0,Math.BitDecrement(Math.Sqrt(Math.Max(0,Low)))),Math.BitIncrement(Math.Sqrt(High)));
    }
    private readonly record struct FaceIntervalVector(FaceInterval X,FaceInterval Y,FaceInterval Z)
    {
        internal static FaceIntervalVector Point(CollisionVector v)=>new(FaceInterval.Point(v.X),FaceInterval.Point(v.Y),FaceInterval.Point(v.Z));
        public static FaceIntervalVector operator +(FaceIntervalVector a,FaceIntervalVector b)=>new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
        public static FaceIntervalVector operator -(FaceIntervalVector a)=>new(-a.X,-a.Y,-a.Z);
        public static FaceIntervalVector operator -(FaceIntervalVector a,FaceIntervalVector b)=>a+-b;
        public static FaceIntervalVector operator *(FaceIntervalVector a,FaceInterval b)=>new(a.X*b,a.Y*b,a.Z*b);
        internal static FaceInterval Dot(FaceIntervalVector a,FaceIntervalVector b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
        internal static FaceIntervalVector Cross(FaceIntervalVector a,FaceIntervalVector b)=>new(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
    }
}

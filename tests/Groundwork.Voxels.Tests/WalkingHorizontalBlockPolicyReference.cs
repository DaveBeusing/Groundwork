using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

// Allocating TEST ONLY compositional DEFAULT H2 reference. Common original-affine
// NoPolicy scans are trusted primitives; neither geometric/exhaustive independence nor
// independence of that scanner is claimed. No production H1/H2/proof derives expectations.
internal static class WalkingHorizontalBlockPolicyReference
{
    internal sealed record PrefixMesh(int Mesh,ReferenceVector Offset,ReferencePhysicalPrefixResult Raw);
    internal sealed record CandidateRow(int Index,double Fraction,int Before,int After,
        WalkingPhysicalPrefixResult Prefix,IReadOnlyList<PrefixMesh> Meshes,WalkingScanObservation? Scan,bool Accepted);
    internal sealed record FeatureRow(string Source,int Mesh,int Triangle,IReadOnlyList<double> Proposals);
    internal sealed record Evaluation(VolumeSweepResult Result,WalkingPolicyObservation Policy,
        WalkingHorizontalBlockDecision Block,WalkingWholeMotionPolicyReference.Evaluation H1,
        IReadOnlyList<double> Proposals,IReadOnlyList<CandidateRow> Candidates,IReadOnlyList<FeatureRow> Features);

    internal static Evaluation Evaluate(VolumeGeneration generation,VolumeCapsule body,PlanetVector displacement,
        VolumeQueryLimits limits,PlanetVector? endA=null,PlanetVector? endB=null)
    {
        var h1=WalkingWholeMotionPolicyReference.Evaluate(generation,body,displacement,limits,endA,endB);
        var proposals=new List<double>();var rows=new List<CandidateRow>();var features=new List<FeatureRow>();
        Evaluation Done(VolumeSweepResult result,WalkingHorizontalBlockDecision block)=>new(result,h1.Policy,block,h1,proposals,rows,features);
        if(h1.Policy.Applied)return Done(h1.Result,default);
        if(h1.First.Outcome!=WalkingScanOutcome.WouldAdvance)
        {
            var pointGate=h1.Policy.SkipReason==WalkingPolicySkip.InitialPointAxis
                ?new WalkingHorizontalBlockDecision(false,false,WalkingHorizontalBlockReason.Ineligible,
                    h1.Policy.ConsumedBefore,h1.Policy.ConsumedBefore,0,0,0,null,null):default;
            return Done(h1.Result,pointGate);
        }
        var origin=generation.Selection.Minimum.Vertex(0,0,0);var cell=generation.Selection.Descriptor.CellSizeMeters;
        ReferenceVector Local(PlanetVector p)=>new(p.X/cell-origin.X,p.Y/cell-origin.Y,p.Z/cell-origin.Z);
        var a=Local(body.A);var b=Local(body.B);var d=new ReferenceVector(displacement)/cell;
        var da=endA is {} lastA?Local(lastA)-a:d;var db=endB is {} lastB?Local(lastB)-b:d;
        var radius=body.Radius/cell;var first=h1.First;
        var before=first.TriangleTests+h1.Policy.ProofCharged;var consumed=before;
        var block=new WalkingHorizontalBlockDecision(false,false,WalkingHorizontalBlockReason.Ineligible,
            before,consumed,0,0,0,null,null);
        var artifacts=generation.Artifacts;
        if(a==b||limits.Iterations<2||!limits.Valid||!double.IsFinite(first.Fraction)||first.Fraction!=0||
            !(radius>1e-4)||!a.Finite||!b.Finite||!da.Finite||!db.Finite||artifacts is null||
            first.Mesh<0||first.Mesh>=artifacts.Meshes.Length)return Done(h1.Result,block);
        var selectedMesh=artifacts.Meshes[first.Mesh];
        if(first.Triangle<0||first.Triangle>=selectedMesh.Triangles.Length)return Done(h1.Result,block);
        long n=artifacts.Meshes.Sum(mesh=>(long)mesh.Triangles.Length);
        if(n<=0||n>int.MaxValue||consumed<0||21+5*n>(long)limits.TriangleTests-consumed)
            return Done(h1.Result,block with {Reason=WalkingHorizontalBlockReason.NoCredit});
        // Hint expectations come only from the independent R1 raw failure, never production H2 telemetry.
        var hintMesh=h1.Proof?.FirstFailMesh??-1;var hintTriangle=h1.Proof?.FirstFailTriangle??-1;
        var distinct=h1.Policy.Attempted&&!h1.Policy.Applied&&hintMesh>=0&&hintMesh<artifacts.Meshes.Length&&
            hintTriangle>=0&&hintTriangle<artifacts.Meshes[hintMesh].Triangles.Length&&
            (hintMesh!=first.Mesh||hintTriangle!=first.Triangle);
        var featureCount=distinct&&42+5*n<=(long)limits.TriangleTests-consumed?2:1;
        var count=(int)n;consumed+=21*featureCount;
        var selected=selectedMesh.Triangles[first.Triangle];var offset=Offset(generation,selectedMesh);
        var nearestRoots=Propose(a,da,Vertex(offset,selected.A.Position),Vertex(offset,selected.B.Position),
            Vertex(offset,selected.C.Position),radius,first.Fraction);
        features.Add(new("ActualFirstScanNearest",first.Mesh,first.Triangle,nearestRoots));
        proposals.AddRange(nearestRoots);
        if(featureCount==2)
        {
            var mesh=artifacts.Meshes[hintMesh];var triangle=mesh.Triangles[hintTriangle];var hintOffset=Offset(generation,mesh);
            var hintRoots=Propose(a,da,Vertex(hintOffset,triangle.A.Position),Vertex(hintOffset,triangle.B.Position),
                Vertex(hintOffset,triangle.C.Position),radius,first.Fraction);
            features.Add(new("IndependentR1FirstUncertified",hintMesh,hintTriangle,hintRoots));
            // Allocating reference union deliberately differs from the production in-place insertion.
            proposals=proposals.Concat(hintRoots).Distinct().OrderBy(value=>value).Take(20).ToList();
        }
        block=new(true,false,WalkingHorizontalBlockReason.NoCandidate,before,consumed,count,proposals.Count,0,null,null)
            {ProposalFeatures=featureCount};
        var originalCount=proposals.Count;
        for(var pass=0;pass<2;pass++)
        {
            if(pass==1)
            {
                if(proposals.Count>=20||43L*featureCount+5L*count>(long)limits.TriangleTests-consumed)break;
                consumed+=43*featureCount;
                AppendBoundary(proposals,a,da,Vertex(offset,selected.A.Position),Vertex(offset,selected.B.Position),Vertex(offset,selected.C.Position),radius,first.Fraction);
                if(featureCount==2)
                {
                    var mesh=artifacts.Meshes[hintMesh];var triangle=mesh.Triangles[hintTriangle];var hintOffset=Offset(generation,mesh);
                    AppendBoundary(proposals,a,da,Vertex(hintOffset,triangle.A.Position),Vertex(hintOffset,triangle.B.Position),Vertex(hintOffset,triangle.C.Position),radius,first.Fraction);
                }
                block=block with {CandidateCount=proposals.Count,ConsumedAfter=consumed,BoundaryProposalFeatures=featureCount};
            }
            for(var ci=pass==0?0:originalCount;ci<proposals.Count;ci++)
            {
                if(5L*count>(long)limits.TriangleTests-consumed)
                {block=block with {Reason=WalkingHorizontalBlockReason.NoCredit,ConsumedAfter=consumed};break;}
                var candidate=proposals[ci];var rowBefore=consumed;
                var prefix=Physical(generation,a,b,da,db,radius,candidate,3*count,out var meshes);
                consumed=checked(consumed+prefix.Charged);
                block=block with {CandidatesAttempted=ci+1,Prefix=prefix,ConsumedAfter=consumed,
                    Reason=WalkingHorizontalBlockReason.PrefixRefused};
                if(prefix.Status!=WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified)
                {
                    block=block with {PrefixRefusals=block.PrefixRefusals+1};
                    rows.Add(new(ci,candidate,rowBefore,consumed,prefix,meshes,null,false));continue;
                }
                var scan=VolumeCollision.ObserveWalkingNoPolicyIteration(generation,body,displacement,
                    new(count,limits.Iterations),candidate,endA,endB);
                consumed=checked(consumed+scan.TriangleTests);
                var normal=new ReferenceVector(scan.Normal);
                var accepted=scan.ScanOccurred&&scan.ScanCompleted&&scan.Outcome==WalkingScanOutcome.Terminal&&
                    scan.TerminalStatus==VolumeQueryStatus.Contact&&
                    scan.Terminal is WalkingScanTerminal.ContactDistance or WalkingScanTerminal.AdvanceTolerance&&
                    double.IsFinite(scan.Nearest)&&scan.Nearest>=radius&&scan.Nearest<=radius+1e-4&&
                    normal.Finite&&double.IsFinite(normal.Length)&&normal.Length>0&&scan.Fraction==candidate;
                block=block with {CandidateScan=scan,ConsumedAfter=consumed,Blocked=accepted,
                    Reason=accepted?WalkingHorizontalBlockReason.Blocked:WalkingHorizontalBlockReason.CandidateRefused};
                rows.Add(new(ci,candidate,rowBefore,consumed,prefix,meshes,scan,accepted));
                if(accepted)return Done(new(VolumeQueryStatus.Invalid,0,default,generation.Info,consumed),block);
                block=block with {CandidateRefusals=block.CandidateRefusals+1,
                    DeepContactRefusals=block.DeepContactRefusals+
                        (scan.TerminalStatus==VolumeQueryStatus.Contact&&double.IsFinite(scan.Nearest)&&scan.Nearest<radius?1:0)};
            }
        }
        // H1+H2 work is removed before the trusted NONE run and restored only in totals.
        // Admission retained an entire next scan, hence the re-run's first scan cannot
        // exhaust before the original first seam. Subsequent ordinary credit is identical.
        var extra=checked(h1.Policy.ProofCharged+consumed-before);
        var ordinary=VolumeCollision.Sweep(generation,body,displacement,new(limits.TriangleTests-extra,limits.Iterations),endA,endB);
        return Done(ordinary with {TriangleTests=checked(ordinary.TriangleTests+extra)},block);
    }

    private static WalkingPhysicalPrefixResult Physical(VolumeGeneration generation,ReferenceVector a,ReferenceVector b,
        ReferenceVector da,ReferenceVector db,double radius,double candidate,int budget,out IReadOnlyList<PrefixMesh> rawMeshes)
    {
        var meshes=new List<PrefixMesh>();rawMeshes=meshes;
        var charged=0;var scans=0;var supports=0;var completed=0;double? minimum=null;double? threshold=null;
        for(var index=0;index<generation.Artifacts!.Meshes.Length;index++)
        {
            var mesh=generation.Artifacts.Meshes[index];var offset=Offset(generation,mesh);
            var raw=FrozenCertificate.PhysicalRaw(a,b,da,db,radius,candidate,WalkingPhysicalPrefixMode.ExistingSkinTolerance,
                mesh.Triangles,offset,budget-charged,prefixEndASupport:true);
            meshes.Add(new(index,offset,raw));charged+=raw.Charged;scans+=raw.Scan;supports+=raw.Support;completed+=raw.Completed;
            threshold=raw.Threshold;
            if(raw.Status!=WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified)
            {
                var reason=raw.Status switch
                {
                    WalkingPhysicalPrefixStatus.Refused=>WalkingPhysicalPrefixFailure.Support,
                    WalkingPhysicalPrefixStatus.Invalid=>WalkingPhysicalPrefixFailure.InvalidInput,
                    _=>raw.Scan>raw.Completed?WalkingPhysicalPrefixFailure.ProjectionBudget:WalkingPhysicalPrefixFailure.ScanBudget
                };
                return new(raw.Status,WalkingPhysicalPrefixMode.ExistingSkinTolerance,reason,charged,scans,supports,completed,
                    index,raw.FailTriangle,radius,candidate,threshold,null);
            }
            if(raw.Lower is {} lower)minimum=minimum is {} previous?Math.Min(previous,lower):lower;
        }
        return new(WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified,WalkingPhysicalPrefixMode.ExistingSkinTolerance,
            WalkingPhysicalPrefixFailure.None,charged,scans,supports,completed,-1,-1,radius,candidate,threshold,minimum);
    }

    private static ReferenceVector Offset(VolumeGeneration generation,PlanetVolumeMesh mesh)
    {
        var origin=generation.Selection.Minimum.Vertex(0,0,0);
        return new((double)((Int128)mesh.Origin.X-origin.X),(double)((Int128)mesh.Origin.Y-origin.Y),
            (double)((Int128)mesh.Origin.Z-origin.Z));
    }
    private static ReferenceVector Vertex(ReferenceVector offset,System.Numerics.Vector3 p)=>
        new(offset.X+p.X,offset.Y+p.Y,offset.Z+p.Z);

    // Frozen original lower-A proposal operations, using only independent ReferenceVector.
    internal static double[] Propose(ReferenceVector a,ReferenceVector d,ReferenceVector x,ReferenceVector y,
        ReferenceVector z,double radius,double current)
    {
        if(!a.Finite||!d.Finite||!x.Finite||!y.Finite||!z.Finite||!double.IsFinite(radius)||radius<=1e-4||
            !double.IsFinite(current)||current<0||current>=1)return [];
        return ProposeAtRadius(a,d,x,y,z,radius+1e-4*.5,current);
    }
    private static double[] ProposeAtRadius(ReferenceVector a,ReferenceVector d,ReferenceVector x,ReferenceVector y,ReferenceVector z,double target,double current)
    {
        var values=new double[20];var count=0;var face=ReferenceVector.Cross(y-x,z-x);var length=face.Length;
        if(double.IsFinite(length)&&length>0)
        {
            var unit=face/length;var distance=ReferenceVector.Dot(a-x,unit);var slope=ReferenceVector.Dot(d,unit);
            if(double.IsFinite(distance)&&double.IsFinite(slope)&&slope!=0)
            {Insert(values,ref count,(target-distance)/slope,current);Insert(values,ref count,(-target-distance)/slope,current);}
        }
        Edge(values,ref count,a,d,x,y,target,current);Edge(values,ref count,a,d,y,z,target,current);
        Edge(values,ref count,a,d,z,x,target,current);Point(values,ref count,a,d,x,target,current);
        Point(values,ref count,a,d,y,target,current);Point(values,ref count,a,d,z,target,current);
        return values[..count];
    }
    private static void AppendBoundary(List<double> values,ReferenceVector a,ReferenceVector d,
        ReferenceVector x,ReferenceVector y,ReferenceVector z,double radius,double current)
    {
        if(values.Count==20)return;
        var face=ReferenceVector.Cross(y-x,z-x);var length=face.Length;
        if(!double.IsFinite(length)||!(length>0))return;
        var unit=face/length;var distance=ReferenceVector.Dot(a-x,unit);var slope=ReferenceVector.Dot(d,unit);
        if(!double.IsFinite(distance)||!double.IsFinite(slope)||slope==0)return;
        var events=new[]{(radius-1e-4-distance)/slope,(-radius+1e-4-distance)/slope}
            .Where(value=>double.IsFinite(value)&&value>current).OrderBy(value=>value).ToArray();
        if(events.Length==0)return;
        var end=Math.Min(events[0],1);
        foreach(var entry in ProposeAtRadius(a,d,x,y,z,radius+1e-4,current))
        {
            var candidate=entry+(end-entry)*.5;
            if(!double.IsFinite(candidate)||!(entry<candidate&&candidate<end)||values.Contains(candidate))continue;
            values.Add(candidate);if(values.Count==20)break;
        }
    }
    private static void Edge(double[] values,ref int count,ReferenceVector a,ReferenceVector d,
        ReferenceVector x,ReferenceVector y,double radius,double current)
    {
        var edge=y-x;var length=ReferenceVector.Dot(edge,edge);if(!double.IsFinite(length)||length<=0)return;
        var from=a-x;var origin=from-edge*(ReferenceVector.Dot(from,edge)/length);
        var motion=d-edge*(ReferenceVector.Dot(d,edge)/length);
        Quadratic(values,ref count,ReferenceVector.Dot(motion,motion),2*ReferenceVector.Dot(origin,motion),
            ReferenceVector.Dot(origin,origin)-radius*radius,current);
    }
    private static void Point(double[] values,ref int count,ReferenceVector a,ReferenceVector d,
        ReferenceVector vertex,double radius,double current)
    {
        var from=a-vertex;Quadratic(values,ref count,ReferenceVector.Dot(d,d),2*ReferenceVector.Dot(from,d),
            ReferenceVector.Dot(from,from)-radius*radius,current);
    }
    private static void Quadratic(double[] values,ref int count,double aa,double bb,double cc,double current)
    {
        if(!double.IsFinite(aa)||!double.IsFinite(bb)||!double.IsFinite(cc)||aa<=0)return;
        var minimum=-bb/(2*aa);var discriminant=bb*bb-4*aa*cc;
        if(double.IsFinite(discriminant)&&discriminant>=0)
        {
            var root=Math.Sqrt(discriminant);var q=-.5*(bb+Math.CopySign(root,bb));
            if(q!=0){Insert(values,ref count,q/aa,current);Insert(values,ref count,cc/q,current);}
            else Insert(values,ref count,minimum,current);
        }
        Insert(values,ref count,minimum,current);
    }
    private static void Insert(double[] values,ref int count,double value,double current)
    {
        if(!double.IsFinite(value)||value<=current||value>1||count>=20)return;
        var slot=0;while(slot<count&&values[slot]<value)slot++;
        if(slot<count&&values[slot]==value)return;
        for(var i=count;i>slot;i--)values[i]=values[i-1];values[slot]=value;count++;
    }

    internal static void Compare(Evaluation expected,WalkingHorizontalQueryResult actual,WalkingPolicyObservation policy)
    {
        WalkingWholeMotionPolicyReference.CompareResult(expected.Result,actual.Ordinary);
        WalkingWholeMotionPolicyReference.ComparePolicy(expected.Policy,policy);
        CompareBlock(expected.Block,actual.Block);
    }
    internal static void CompareBlock(WalkingHorizontalBlockDecision expected,WalkingHorizontalBlockDecision actual)
    {
        Assert.AreEqual(expected,actual);
        if(expected.Prefix is {} p)
        {
            var q=actual.Prefix!.Value;Bits(p.ActualRadius,q.ActualRadius);Bits(p.Candidate,q.Candidate);
            NullableBits(p.Threshold,q.Threshold);NullableBits(p.CompleteProjectionLower,q.CompleteProjectionLower);
        }
        if(expected.CandidateScan is {} scan)CompareScan(scan,actual.CandidateScan!.Value);
    }
    private static void CompareScan(WalkingScanObservation a,WalkingScanObservation b)
    {
        Assert.AreEqual(a,b);Bits(a.Fraction,b.Fraction);VectorBits(a.CurrentA,b.CurrentA);VectorBits(a.CurrentB,b.CurrentB);
        Bits(a.Speed,b.Speed);Bits(a.Nearest,b.Nearest);VectorBits(a.Normal,b.Normal);
        Bits(a.Advance,b.Advance);Bits(a.NextFraction,b.NextFraction);
    }
    private static void NullableBits(double? a,double? b){Assert.AreEqual(a.HasValue,b.HasValue);if(a is {} value)Bits(value,b!.Value);}
    private static void VectorBits(PlanetVector a,PlanetVector b){Bits(a.X,b.X);Bits(a.Y,b.Y);Bits(a.Z,b.Z);}
    private static void Bits(double a,double b)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(a),BitConverter.DoubleToInt64Bits(b));
}

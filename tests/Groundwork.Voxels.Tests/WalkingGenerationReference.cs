using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

// Allocating TEST ONLY generation adapter. No production certificate, Local, MeshOffset,
// checked-bound or policy-scheduling implementation is called to derive expectations.
internal static class WalkingGenerationReference
{
    internal readonly record struct MeshEvaluation(int Mesh,ReferenceVector Offset,bool? Metadata,
        bool? PerTriangle,WalkingTemporalBoundPrefixResult Raw);

    internal sealed record Evaluation(string Status,string Reason,int FirstFailMesh,int FirstFailTriangle,
        WalkingTemporalBoundPrefixResult Prelude,IReadOnlyList<MeshEvaluation> Meshes)
    {
        internal int Charged=>Meshes.Sum(x=>x.Raw.AdditionalTriangleInspections);
        internal int ScanOrdinals=>Meshes.Sum(x=>x.Raw.ScanOrdinals);
        internal int CheckedBounds=>Meshes.Sum(x=>x.Raw.ProofA0Inspections);
        internal int Planes=>Meshes.Sum(x=>x.Raw.ProofAInspections);
        internal int Supports=>Meshes.Sum(x=>x.Raw.ProofBInspections);
        internal int Numeric=>Meshes.Sum(x=>x.Raw.NumericUnits);
        internal int BoundCertified=>Meshes.Sum(x=>x.Raw.BoundCertified);
        internal int PlaneCertified=>Meshes.Sum(x=>x.Raw.PlaneCertified);
        internal int ComputedCertified=>Meshes.Sum(x=>x.Raw.ComputedNoContactCertified);
        internal int NumericAttempts=>Meshes.Sum(x=>x.Raw.TemporalAttempts);
        internal int PiecesChecked=>Meshes.Sum(x=>x.Raw.TemporalPiecesChecked);
        internal int PiecesCompleted=>Meshes.Sum(x=>x.Raw.TemporalCompletedPieces);
    }

    internal static Evaluation EvaluateWorld(VolumeGeneration generation,VolumeCapsule body,
        PlanetVector displacement,int budget,PlanetVector? endA=null,PlanetVector? endB=null)
    {
        var origin=generation.Selection.Minimum.Vertex(0,0,0);
        var cell=generation.Selection.Descriptor.CellSizeMeters;
        ReferenceVector Local(PlanetVector p)=>new(p.X/cell-origin.X,p.Y/cell-origin.Y,p.Z/cell-origin.Z);
        var a=Local(body.A);var b=Local(body.B);
        var d=new ReferenceVector(displacement.X,displacement.Y,displacement.Z)/cell;
        var da=endA is {} targetA?Local(targetA)-a:d;
        var db=endB is {} targetB?Local(targetB)-b:d;
        return EvaluateLocal(generation,a,b,da,db,body.Radius/cell,budget);
    }

    internal static Evaluation EvaluateLocal(VolumeGeneration generation,ReferenceVector a,ReferenceVector b,
        ReferenceVector da,ReferenceVector db,double radius,int budget)
    {
        // Evaluate empty raw input first to retain the frozen input/motion gate even
        // for an empty committed mesh inventory. This has no ordinal/proof charge.
        var prelude=FrozenCertificate.EvaluateRaw(a,b,da,db,radius,[],default,null,null,budget,finalLowerASupport:true);
        var rows=new List<MeshEvaluation>();
        var artifacts=generation.Artifacts;
        if(artifacts is null)return new("Invalid","InvalidArtifacts",-1,-1,prelude,rows);
        if(!Proven(prelude.Status))return new(prelude.Status,prelude.Reason,-1,-1,prelude,rows);
        var origin=generation.Selection.Minimum.Vertex(0,0,0);
        var charged=0;
        for(var index=0;index<artifacts.Meshes.Length;index++)
        {
            var mesh=artifacts.Meshes[index];
            var offset=new ReferenceVector((double)((Int128)mesh.Origin.X-origin.X),
                (double)((Int128)mesh.Origin.Y-origin.Y),(double)((Int128)mesh.Origin.Z-origin.Z));
            bool? metadata=index<artifacts.CollisionMetadata.Length?artifacts.CollisionMetadata[index].Valid:null;
            bool? perTriangle=null;
            if(index<artifacts.CollisionMetadata.Length&&index<artifacts.CollisionHierarchy.Length)
            {
                var hierarchy=artifacts.CollisionHierarchy[index];
                var shared=artifacts.CollisionMetadata[index].Valid&&
                    artifacts.Plan.Minimum==generation.Selection.Minimum&&hierarchy.Length>0&&
                    hierarchy[0].FirstTriangle==0&&hierarchy[0].TriangleCount==mesh.Triangles.Length&&
                    hierarchy[0].Escape==hierarchy.Length&&hierarchy[0].Plane.Valid;
                perTriangle=!shared;
            }
            var raw=FrozenCertificate.EvaluateRaw(a,b,da,db,radius,mesh.Triangles,offset,
                metadata,perTriangle,budget-charged,finalLowerASupport:true);
            rows.Add(new(index,offset,metadata,perTriangle,raw));
            charged=checked(charged+raw.AdditionalTriangleInspections);
            if(!Proven(raw.Status))return new(raw.Status,raw.Reason,index,raw.FirstFailTriangle,prelude,rows);
        }
        return new("AllTrianglesDefaultBoundPlaneOrTemporalComputedNoContactPrefixCertified",
            "AllGenerationRawOrdinalsCertified",-1,-1,prelude,rows);
    }

    internal static bool Proven(string status)=>
        status=="AllTrianglesDefaultBoundPlaneOrTemporalComputedNoContactPrefixCertified";
}

using Groundwork.Voxels.Tests.WalkingCertificateReferenceFrozen;

namespace Groundwork.Voxels.Tests;

// R1 is an allocating, test-only frozen DEFAULT interpreter, not a geometric oracle.
// The frozen partials retain raw float vertices, offset arithmetic, metadata gates,
// old checked-bound/interval/primitive operations and original A0/A/B/C25/32-piece order.
// Their source SHA256 notes identify the reviewed pre-production snapshot. Renames and
// raw-data entry plumbing do not reuse any production certificate/proof implementation.
internal static class WalkingCertificateReference
{
    internal static WalkingTemporalBoundPrefixResult Evaluate(CollisionVector a,CollisionVector b,
        CollisionVector da,CollisionVector db,double radius,ReadOnlySpan<VolumeTriangle> triangles,
        CollisionVector offset,bool? metadata,bool? perTriangle,int budget)=>
        FrozenCertificate.EvaluateRaw(Convert(a),Convert(b),Convert(da),Convert(db),radius,triangles,
            Convert(offset),metadata,perTriangle,budget,finalLowerASupport:true);

    internal static WalkingEndpointComputedNoContactResult Numeric(CollisionVector a,CollisionVector b,
        CollisionVector da,CollisionVector db,double radius,in VolumeTriangle triangle,bool splitTemporal)=>
        FrozenCertificate.NumericRaw(Convert(a),Convert(b),Convert(da),Convert(db),radius,in triangle,splitTemporal);

    private static ReferenceVector Convert(CollisionVector value)=>new(value.X,value.Y,value.Z);
}

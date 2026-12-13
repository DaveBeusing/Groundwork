namespace Groundwork.Voxels;

internal enum WalkingPhysicalPrefixMode { StrictRadius, ExistingSkinTolerance }
internal enum WalkingPhysicalPrefixStatus
{
    Invalid, Refused, BudgetExhausted, StrictRadiusCertified, ExistingSkinToleranceCertified
}
internal enum WalkingPhysicalPrefixFailure { None, InvalidInput, InvalidArtifacts, InputMotion, ScanBudget, ProjectionBudget, Support }
internal readonly record struct WalkingPhysicalPrefixResult(
    WalkingPhysicalPrefixStatus Status, WalkingPhysicalPrefixMode Mode, WalkingPhysicalPrefixFailure Reason,
    int Charged, int ScanOrdinals, int SupportInspections, int CompletedTriangles,
    int FirstFailMesh, int FirstFailTriangle, double ActualRadius, double Candidate,
    double? Threshold, double? CompleteProjectionLower);

internal static partial class VolumeCollision
{
    // Geometry only. Neither result certifies a Contact or authorizes movement.
    // The caller retains coherent admission, original Covers/Solid and its shared allowance.
    internal static WalkingPhysicalPrefixResult CertifyWalkingPhysicalPrefix(VolumeGeneration generation,
        CollisionVector a, CollisionVector b, CollisionVector da, CollisionVector db, double radius,
        double candidate, WalkingPhysicalPrefixMode mode, int budget)
    {
        var work = new WalkingPhysicalPrefixWork();
        if (generation is null || generation.Artifacts is null)
            return PhysicalResult(WalkingPhysicalPrefixStatus.Invalid, mode, WalkingPhysicalPrefixFailure.InvalidArtifacts,
                work, -1, -1, radius, candidate, null);
        if (!TryWalkingPhysicalMotion(a, b, da, db, radius, candidate, mode, budget, out var hull))
            return PhysicalResult(WalkingPhysicalPrefixStatus.Invalid, mode, WalkingPhysicalPrefixFailure.InvalidInput,
                work, -1, -1, radius, candidate, null);
        for (var meshIndex = 0; meshIndex < generation.Artifacts.Meshes.Length; meshIndex++)
        {
            var mesh = generation.Artifacts.Meshes[meshIndex];
            var offset = MeshOffset(generation, mesh);
            for (var index = 0; index < mesh.Triangles.Length; index++)
            {
                ref readonly var triangle = ref mesh.Triangles[index];
                var failure = InspectWalkingPhysicalTriangle(a, b, da, candidate, mode, in hull, in triangle, offset, budget, ref work);
                if (failure != WalkingPhysicalPrefixFailure.None)
                    return PhysicalResult(PhysicalFailureStatus(failure), mode, failure, work,
                        meshIndex, index, radius, candidate, hull.Threshold);
            }
        }
        return PhysicalResult(PhysicalCertifiedStatus(mode), mode, WalkingPhysicalPrefixFailure.None,
            work, -1, -1, radius, candidate, hull.Threshold);
    }

    internal static WalkingPhysicalPrefixResult CertifyWalkingPhysicalTriangles(CollisionVector a,
        CollisionVector b, CollisionVector da, CollisionVector db, double radius, double candidate,
        WalkingPhysicalPrefixMode mode, ReadOnlySpan<VolumeTriangle> triangles, CollisionVector offset, int budget)
    {
        var work = new WalkingPhysicalPrefixWork();
        if (!offset.Finite || !TryWalkingPhysicalMotion(a, b, da, db, radius, candidate, mode, budget, out var hull))
            return PhysicalResult(WalkingPhysicalPrefixStatus.Invalid, mode, WalkingPhysicalPrefixFailure.InvalidInput,
                work, -1, -1, radius, candidate, null);
        for (var index = 0; index < triangles.Length; index++)
        {
            ref readonly var triangle = ref triangles[index];
            var failure = InspectWalkingPhysicalTriangle(a, b, da, candidate, mode, in hull, in triangle, offset, budget, ref work);
            if (failure != WalkingPhysicalPrefixFailure.None)
                return PhysicalResult(PhysicalFailureStatus(failure), mode, failure, work, 0, index,
                    radius, candidate, hull.Threshold);
        }
        return PhysicalResult(PhysicalCertifiedStatus(mode), mode, WalkingPhysicalPrefixFailure.None,
            work, -1, -1, radius, candidate, hull.Threshold);
    }

    private static bool TryWalkingPhysicalMotion(CollisionVector a, CollisionVector b, CollisionVector da,
        CollisionVector db, double radius, double candidate, WalkingPhysicalPrefixMode mode, int budget,
        out WalkingCertificateHull hull)
    {
        hull = default;
        if (budget is < 0 or > 2_000_000 ||
            mode is not (WalkingPhysicalPrefixMode.StrictRadius or WalkingPhysicalPrefixMode.ExistingSkinTolerance) ||
            !WalkingInput(a, b, da, db, radius, budget) || !double.IsFinite(candidate) ||
            !(candidate > 0) || candidate > 1 ||
            !TryWalkingMotion(a, b, da, db, radius, 0, candidate, out var motion)) return false;
        var limit = FaceInterval.Point(radius);
        if (mode == WalkingPhysicalPrefixMode.ExistingSkinTolerance) limit -= FaceInterval.Point(1e-4);
        if (!limit.Positive) return false;
        var threshold = limit + FaceInterval.Point(Math.Max(motion.ErrorA, motion.ErrorB)) + FaceInterval.Point(1e-10);
        if (!threshold.Finite || !threshold.Positive) return false;
        // Real radius was supplied unchanged above. Only the named proof obligation differs.
        hull = motion.Outer with { Threshold = threshold.High };
        return true;
    }

    private static WalkingPhysicalPrefixFailure InspectWalkingPhysicalTriangle(CollisionVector a,
        CollisionVector b, CollisionVector da, double candidate, WalkingPhysicalPrefixMode mode,
        in WalkingCertificateHull hull, in VolumeTriangle triangle,
        CollisionVector offset, int budget, ref WalkingPhysicalPrefixWork work)
    {
        if (work.Total >= budget) return WalkingPhysicalPrefixFailure.ScanBudget;
        work.Total++; work.Scan++;
        if (work.Total >= budget) return WalkingPhysicalPrefixFailure.ProjectionBudget;
        work.Total++; work.Support++;
        var x = Vertex(offset, triangle.A.Position);
        var y = Vertex(offset, triangle.B.Position);
        var z = Vertex(offset, triangle.C.Position);
        // Proposal only; all twelve outward interval inequalities provide the certificate.
        var distance = SegmentTriangle(a, b, x, y, z, out var axis, pointFastPath: false);
        double lower=default;
        if (!double.IsFinite(distance) || !axis.Finite ||
            !WalkingHullProjection(in hull, x, y, z, axis, out lower))
        {
            // Strict radius keeps its original proposal, work and refusal behavior.
            if(mode!=WalkingPhysicalPrefixMode.ExistingSkinTolerance)return WalkingPhysicalPrefixFailure.Support;
            if(work.Total>=budget)return WalkingPhysicalPrefixFailure.ProjectionBudget;
            work.Total++;work.Support++; // BEFORE truncated-endpoint/Closest/axis work; no refund.
            var prefixEndA=a+da*candidate;
            axis=prefixEndA-Closest(prefixEndA,x,y,z);
            if(!prefixEndA.Finite||!axis.Finite||!WalkingHullProjection(in hull,x,y,z,axis,out lower))
                return WalkingPhysicalPrefixFailure.Support;
        }
        work.Completed++;
        work.Minimum = work.Completed == 1 ? lower : Math.Min(work.Minimum, lower);
        return WalkingPhysicalPrefixFailure.None;
    }

    private static WalkingPhysicalPrefixStatus PhysicalCertifiedStatus(WalkingPhysicalPrefixMode mode) =>
        mode == WalkingPhysicalPrefixMode.StrictRadius ? WalkingPhysicalPrefixStatus.StrictRadiusCertified :
            WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified;
    private static WalkingPhysicalPrefixStatus PhysicalFailureStatus(WalkingPhysicalPrefixFailure failure) =>
        failure is WalkingPhysicalPrefixFailure.ScanBudget or WalkingPhysicalPrefixFailure.ProjectionBudget
            ? WalkingPhysicalPrefixStatus.BudgetExhausted : WalkingPhysicalPrefixStatus.Refused;
    private static WalkingPhysicalPrefixResult PhysicalResult(WalkingPhysicalPrefixStatus status,
        WalkingPhysicalPrefixMode mode, WalkingPhysicalPrefixFailure reason, WalkingPhysicalPrefixWork work,
        int mesh, int triangle, double radius, double candidate, double? threshold) =>
        new(status, mode, reason, work.Total, work.Scan, work.Support, work.Completed, mesh, triangle,
            radius, candidate, threshold,
            (status is WalkingPhysicalPrefixStatus.StrictRadiusCertified or WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified)
                && work.Completed > 0 ? work.Minimum : null);
    private struct WalkingPhysicalPrefixWork { internal int Total, Scan, Support, Completed; internal double Minimum; }
}

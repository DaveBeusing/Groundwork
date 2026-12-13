namespace Groundwork.Voxels;

internal enum WalkingHorizontalBlockReason
{
    NotReached, Ineligible, NoCredit, NoCandidate, PrefixRefused, CandidateRefused, StaticRefused, Blocked
}

// A blocked action is not a Sweep Contact and grants no travel to its evidence fraction.
internal readonly record struct WalkingHorizontalBlockDecision(bool Attempted, bool Blocked,
    WalkingHorizontalBlockReason Reason, int ConsumedBefore, int ConsumedAfter,
    int TriangleCount, int CandidateCount, int CandidatesAttempted,
    WalkingPhysicalPrefixResult? Prefix, WalkingScanObservation? CandidateScan)
{
    // Last prefix and last actual candidate scan are independently identified by their fractions.
    // Counts retain earlier declines even when a later candidate becomes the final reason.
    internal int PrefixRefusals { get; init; }
    internal int CandidateRefusals { get; init; }
    internal int DeepContactRefusals { get; init; }
}
internal readonly record struct WalkingHorizontalQueryResult(VolumeSweepResult Ordinary,
    WalkingHorizontalBlockDecision Block);

internal static partial class VolumeCollision
{
    private const int WalkingBlockProposalCharge = 21; // Selected feature plus all twenty bounded proposal slots.

    private static bool TryWalkingHorizontalBlock(VolumeGeneration generation, VolumeCapsule body,
        PlanetVector displacement, PlanetVector? endA, PlanetVector? endB,
        CollisionVector a, CollisionVector b, CollisionVector da, CollisionVector db, double radius,
        VolumeQueryLimits limits, bool pointInitialAxis, int iteration, double currentFraction,
        int nearestMesh, int nearestTriangle, ref int tests, out WalkingHorizontalBlockDecision decision)
    {
        var before = tests;
        decision = new(false, false, WalkingHorizontalBlockReason.Ineligible, before, tests, 0, 0, 0, null, null);
        if (pointInitialAxis || iteration != 0 || limits.Iterations < 2 || !limits.Valid ||
            !double.IsFinite(currentFraction) || currentFraction != 0 || !(radius > 1e-4) ||
            !a.Finite || !b.Finite || !da.Finite || !db.Finite || generation.Artifacts is null ||
            nearestMesh < 0 || nearestMesh >= generation.Artifacts.Meshes.Length) return false;
        var mesh = generation.Artifacts.Meshes[nearestMesh];
        if (nearestTriangle < 0 || nearestTriangle >= mesh.Triangles.Length) return false;
        long triangleCount = 0;
        foreach (var item in generation.Artifacts.Meshes) triangleCount += item.Triangles.Length;
        // Complete prefix (two units/triangle), complete candidate scan, and one ordinary
        // continuation scan must fit BEFORE any proposal work. Declines retain every charge.
        if (triangleCount <= 0 || triangleCount > int.MaxValue || tests < 0 ||
            WalkingBlockProposalCharge + 4 * triangleCount > (long)limits.TriangleTests - tests)
        {
            decision = decision with { Reason = WalkingHorizontalBlockReason.NoCredit };
            return false;
        }
        var count = (int)triangleCount;
        tests += WalkingBlockProposalCharge;
        ref readonly var selected = ref mesh.Triangles[nearestTriangle];
        var offset = MeshOffset(generation, mesh);
        var x = Vertex(offset, selected.A.Position);
        var y = Vertex(offset, selected.B.Position);
        var z = Vertex(offset, selected.C.Position);
        Span<double> candidates = stackalloc double[20];
        var candidateCount = WalkingBlockCandidates(candidates, a, da, x, y, z, radius, currentFraction);
        decision = new(true, false, WalkingHorizontalBlockReason.NoCandidate, before, tests,
            count, candidateCount, 0, null, null);
        for (var index = 0; index < candidateCount; index++)
        {
            // Reserve subsequent actual scan AND one ordinary continuation on every attempt.
            if (4L * count > (long)limits.TriangleTests - tests)
            {
                decision = decision with { Reason = WalkingHorizontalBlockReason.NoCredit, ConsumedAfter = tests };
                return false;
            }
            var candidate = candidates[index];
            var prefix = CertifyWalkingPhysicalPrefix(generation, a, b, da, db, radius, candidate,
                WalkingPhysicalPrefixMode.ExistingSkinTolerance, 2 * count);
            tests = checked(tests + prefix.Charged);
            decision = decision with { CandidatesAttempted = index + 1, Prefix = prefix,
                ConsumedAfter = tests, Reason = WalkingHorizontalBlockReason.PrefixRefused };
            if (prefix.Status != WalkingPhysicalPrefixStatus.ExistingSkinToleranceCertified)
            {
                decision = decision with { PrefixRefusals = decision.PrefixRefusals + 1 };
                continue;
            }
            var scan = ObserveWalkingNoPolicyIteration(generation, body, displacement,
                new(count, limits.Iterations), candidate, endA, endB);
            tests = checked(tests + scan.TriangleTests);
            var normal = new CollisionVector(scan.Normal);
            var accepted = scan.ScanOccurred && scan.ScanCompleted && scan.Outcome == WalkingScanOutcome.Terminal &&
                scan.TerminalStatus == VolumeQueryStatus.Contact &&
                scan.Terminal is WalkingScanTerminal.ContactDistance or WalkingScanTerminal.AdvanceTolerance &&
                double.IsFinite(scan.Nearest) && scan.Nearest >= radius && scan.Nearest <= radius + 1e-4 &&
                normal.Finite && double.IsFinite(normal.Length) && normal.Length > 0 && scan.Fraction == candidate;
            decision = decision with { CandidateScan = scan, ConsumedAfter = tests, Blocked = accepted,
                Reason = accepted ? WalkingHorizontalBlockReason.Blocked : WalkingHorizontalBlockReason.CandidateRefused };
            if (accepted) return true;
            decision = decision with { CandidateRefusals = decision.CandidateRefusals + 1,
                DeepContactRefusals = decision.DeepContactRefusals +
                    (scan.TerminalStatus == VolumeQueryStatus.Contact && double.IsFinite(scan.Nearest) && scan.Nearest < radius ? 1 : 0) };
        }
        return false;
    }

    // Lower-A roots only propose; the full-axis prefix and original scan decide authority.
    internal static int WalkingBlockCandidates(Span<double> candidates, CollisionVector a, CollisionVector da,
        CollisionVector x, CollisionVector y, CollisionVector z, double radius, double currentFraction)
    {
        if (candidates.Length != 20 || !a.Finite || !da.Finite || !x.Finite || !y.Finite || !z.Finite ||
            !double.IsFinite(radius) || radius <= 1e-4 || !double.IsFinite(currentFraction) ||
            currentFraction < 0 || currentFraction >= 1) return 0;
        int count = 0;
        double proposalRadius = radius + 1e-4 * .5;
        var face = CollisionVector.Cross(y - x, z - x);
        var faceLength = face.Length;
        if (double.IsFinite(faceLength) && faceLength > 0)
        {
            var unit = face / faceLength;
            var distance = CollisionVector.Dot(a - x, unit);
            var slope = CollisionVector.Dot(da, unit);
            if (double.IsFinite(distance) && double.IsFinite(slope) && slope != 0)
            {
                SkinInsert(candidates, ref count, (proposalRadius - distance) / slope, currentFraction);
                SkinInsert(candidates, ref count, (-proposalRadius - distance) / slope, currentFraction);
            }
        }
        SkinEdgeCandidates(candidates, ref count, a, da, x, y, proposalRadius, currentFraction);
        SkinEdgeCandidates(candidates, ref count, a, da, y, z, proposalRadius, currentFraction);
        SkinEdgeCandidates(candidates, ref count, a, da, z, x, proposalRadius, currentFraction);
        SkinVertexCandidates(candidates, ref count, a, da, x, proposalRadius, currentFraction);
        SkinVertexCandidates(candidates, ref count, a, da, y, proposalRadius, currentFraction);
        SkinVertexCandidates(candidates, ref count, a, da, z, proposalRadius, currentFraction);
        return count;
    }
}

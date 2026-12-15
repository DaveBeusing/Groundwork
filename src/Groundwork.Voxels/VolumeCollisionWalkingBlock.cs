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
    internal int ProposalFeatures { get; init; }
    internal int BoundaryProposalFeatures { get; init; }
}
internal readonly record struct WalkingHorizontalQueryResult(VolumeSweepResult Ordinary,
    WalkingHorizontalBlockDecision Block);

internal static partial class VolumeCollision
{
    internal const int WalkingBoundaryProposalCharge = 43; // Outer feature/20 roots, two plane events, 20 interior slots.
    private const int WalkingBlockProposalCharge = 21; // Selected feature plus all twenty bounded proposal slots.

    private static bool TryWalkingHorizontalBlock(VolumeGeneration generation, VolumeCapsule body,
        PlanetVector displacement, PlanetVector? endA, PlanetVector? endB,
        CollisionVector a, CollisionVector b, CollisionVector da, CollisionVector db, double radius,
        VolumeQueryLimits limits, bool pointInitialAxis, int iteration, double currentFraction,
        int nearestMesh, int nearestTriangle, WalkingFirstUncertifiedFeature firstUncertified,
        ref int tests, out WalkingHorizontalBlockDecision decision)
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
        // Complete prefix (up to three units/triangle), complete candidate scan, and one ordinary
        // continuation scan must fit BEFORE any proposal work. Declines retain every charge.
        var distinctHint=WalkingBlockDistinctFeature(generation,nearestMesh,nearestTriangle,
            firstUncertified.Available,firstUncertified.Mesh,firstUncertified.Triangle);
        var featureCount=WalkingBlockProposalFeatureCount(triangleCount,tests,limits.TriangleTests,distinctHint);
        if (featureCount==0)
        {
            decision = decision with { Reason = WalkingHorizontalBlockReason.NoCredit };
            return false;
        }
        var count = (int)triangleCount;
        tests += WalkingBlockProposalCharge*featureCount; // Both features charged before either triangle payload/root.
        ref readonly var selected = ref mesh.Triangles[nearestTriangle];
        var offset = MeshOffset(generation, mesh);
        var x = Vertex(offset, selected.A.Position);
        var y = Vertex(offset, selected.B.Position);
        var z = Vertex(offset, selected.C.Position);
        Span<double> candidates = stackalloc double[20];
        Span<double> proposalScratch = stackalloc double[20];
        var candidateCount = WalkingBlockCandidates(candidates, a, da, x, y, z, radius, currentFraction);
        if(featureCount==2)
        {
            var hintMesh=generation.Artifacts.Meshes[firstUncertified.Mesh];
            ref readonly var hint=ref hintMesh.Triangles[firstUncertified.Triangle];
            var hintOffset=MeshOffset(generation,hintMesh);
            var hintCount=WalkingBlockCandidates(proposalScratch,a,da,Vertex(hintOffset,hint.A.Position),
                Vertex(hintOffset,hint.B.Position),Vertex(hintOffset,hint.C.Position),radius,currentFraction);
            candidateCount=MergeWalkingBlockCandidates(candidates,candidateCount,proposalScratch[..hintCount],currentFraction);
        }
        // Both admitted feature lists are complete before the first candidate proof/scan.
        decision = new(true, false, WalkingHorizontalBlockReason.NoCandidate, before, tests,
            count, candidateCount, 0, null, null) {ProposalFeatures=featureCount};
        var originalCount = candidateCount;
        for (var pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
            {
                // Preserve every old attempt and old success before spending any new proposal work.
                if (!WalkingBoundaryCredit(count, tests, limits.TriangleTests, featureCount, candidateCount)) break;
                tests = checked(tests + WalkingBoundaryProposalCharge * featureCount);
                candidateCount = AppendWalkingBoundaryCandidates(candidates, candidateCount, proposalScratch, a, da, x, y, z, radius, currentFraction);
                if (featureCount == 2)
                {
                    var hintMesh = generation.Artifacts.Meshes[firstUncertified.Mesh];
                    ref readonly var hint = ref hintMesh.Triangles[firstUncertified.Triangle];
                    var hintOffset = MeshOffset(generation, hintMesh);
                    candidateCount = AppendWalkingBoundaryCandidates(candidates, candidateCount, proposalScratch, a, da,
                        Vertex(hintOffset, hint.A.Position), Vertex(hintOffset, hint.B.Position),
                        Vertex(hintOffset, hint.C.Position), radius, currentFraction);
                }
                decision = decision with { CandidateCount = candidateCount, ConsumedAfter = tests,
                    BoundaryProposalFeatures = featureCount };
            }
            for (var index = pass == 0 ? 0 : originalCount; index < candidateCount; index++)
            {
                // Reserve subsequent actual scan AND one ordinary continuation on every attempt.
                if (5L * count > (long)limits.TriangleTests - tests)
                {
                    decision = decision with { Reason = WalkingHorizontalBlockReason.NoCredit, ConsumedAfter = tests };
                    return false;
                }
                var candidate = candidates[index];
                var prefix = CertifyWalkingPhysicalPrefix(generation, a, b, da, db, radius, candidate,
                    WalkingPhysicalPrefixMode.ExistingSkinTolerance, 3 * count);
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
        }
        return false;
    }

    // Metadata-only eligibility. The private hint is obtained from H1 in this same SweepCore call.
    internal static bool WalkingBlockDistinctFeature(VolumeGeneration generation,int nearestMesh,int nearestTriangle,
        bool available,int hintMesh,int hintTriangle)=>available && generation.Artifacts is {} artifacts &&
        hintMesh>=0 && hintMesh<artifacts.Meshes.Length && hintTriangle>=0 &&
        hintTriangle<artifacts.Meshes[hintMesh].Triangles.Length &&
        (hintMesh!=nearestMesh || hintTriangle!=nearestTriangle);

    internal static int WalkingBlockProposalFeatureCount(long triangles,int consumed,int ceiling,bool distinctHint)
    {
        if(triangles<=0 || triangles>int.MaxValue || consumed<0 ||
            WalkingBlockProposalCharge+5*triangles>(long)ceiling-consumed)return 0;
        return distinctHint && 2*WalkingBlockProposalCharge+5*triangles<=(long)ceiling-consumed?2:1;
    }

    // Unlike the existing point SkinInsert, a full pool evicts its largest value when
    // a smaller new root arrives. At most20 incoming slots; each insertion is bounded20.
    internal static int MergeWalkingBlockCandidates(Span<double> candidates,int count,ReadOnlySpan<double> incoming,double current)
    {
        if(candidates.Length!=20 || count is <0 or >20 || incoming.Length>20 ||
            !double.IsFinite(current) || current<0 || current>=1)return 0;
        foreach(var value in incoming)
        {
            if(!double.IsFinite(value) || value<=current || value>1)continue;
            var slot=0;while(slot<count && candidates[slot]<value)slot++;
            if(slot<count && candidates[slot]==value || slot>=20)continue;
            var last=count<20?count:19;
            for(var i=last;i>slot;i--)candidates[i]=candidates[i-1];
            candidates[slot]=value;if(count<20)count++;
        }
        return count;
    }

    // Lower-A roots only propose; the full-axis prefix and original scan decide authority.
    internal static int WalkingBlockCandidates(Span<double> candidates, CollisionVector a, CollisionVector da,
        CollisionVector x, CollisionVector y, CollisionVector z, double radius, double currentFraction)
    {
        if (candidates.Length != 20 || !a.Finite || !da.Finite || !x.Finite || !y.Finite || !z.Finite ||
            !double.IsFinite(radius) || radius <= 1e-4 || !double.IsFinite(currentFraction) ||
            currentFraction < 0 || currentFraction >= 1) return 0;
        return WalkingBlockRoots(candidates, a, da, x, y, z, radius + 1e-4 * .5, currentFraction);
    }

    private static int WalkingBlockRoots(Span<double> candidates, CollisionVector a, CollisionVector da,
        CollisionVector x, CollisionVector y, CollisionVector z, double proposalRadius, double currentFraction)
    {
        int count = 0;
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

    internal static bool WalkingBoundaryCredit(int triangles, int consumed, int ceiling, int features, int candidates) =>
        triangles > 0 && consumed >= 0 && features is 1 or 2 && candidates is >= 0 and < 20 &&
        WalkingBoundaryProposalCharge * (long)features + 5L * triangles <= (long)ceiling - consumed;

    // Branch-event estimates suggest only. The unchanged full prefix and ordered Contact scan decide.
    // Old roots remain in their original order; new suggestions occupy only unused slots.
    internal static int AppendWalkingBoundaryCandidates(Span<double> candidates, int count, Span<double> scratch,
        CollisionVector a, CollisionVector da, CollisionVector x, CollisionVector y, CollisionVector z,
        double radius, double current)
    {
        if (candidates.Length != 20 || scratch.Length != 20 || count is < 0 or > 20) return 0;
        if (candidates.Overlaps(scratch)) return count;
        if (count == 20 || !a.Finite || !da.Finite || !x.Finite || !y.Finite || !z.Finite ||
            !double.IsFinite(radius) || radius <= 1e-4 || !double.IsFinite(current) || current < 0 || current >= 1) return count;
        var face = CollisionVector.Cross(y - x, z - x);
        var length = face.Length;
        if (!double.IsFinite(length) || !(length > 0)) return count;
        var unit = face / length;
        var distance = CollisionVector.Dot(a - x, unit);
        var slope = CollisionVector.Dot(da, unit);
        if (!double.IsFinite(distance) || !double.IsFinite(slope) || slope == 0) return count;
        var front = (radius - 1e-4 - distance) / slope;
        var back = (-radius + 1e-4 - distance) / slope;
        var planeEvent = double.PositiveInfinity;
        if (double.IsFinite(front) && front > current) planeEvent = front;
        if (double.IsFinite(back) && back > current) planeEvent = Math.Min(planeEvent, back);
        if (!double.IsFinite(planeEvent)) return count;
        planeEvent = Math.Min(planeEvent, 1); // The original query end also bounds an entered skin interval.
        var rootsCount = WalkingBlockRoots(scratch, a, da, x, y, z, radius + 1e-4, current);
        for (var i = 0; i < rootsCount && count < 20; i++)
        {
            var entry = scratch[i];
            var interior = entry + (planeEvent - entry) * .5;
            if (!double.IsFinite(interior) || !(entry < interior && interior < planeEvent)) continue;
            var duplicate = false;
            for (var j = 0; j < count; j++) if (candidates[j] == interior) { duplicate = true; break; }
            if (!duplicate) candidates[count++] = interior;
        }
        return count;
    }
}

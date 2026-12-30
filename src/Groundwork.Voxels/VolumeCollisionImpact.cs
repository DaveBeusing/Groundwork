namespace Groundwork.Voxels;

/// <summary>Per-triangle outcome of the exact time-of-impact kernel.</summary>
internal enum VolumeImpactOutcome : byte
{
    /// <summary>The swept body stays farther than the threshold for the whole motion.</summary>
    None,
    /// <summary>The body reaches the threshold; the reported time is at or before the first crossing.</summary>
    Hit,
    /// <summary>Non-finite input or arithmetic. Callers fall back to the conservative path.</summary>
    Uncertain
}

// Exact time of impact (TOI) for capsule and sphere sweeps against committed triangles.
//
// For a capsule axis translating by v, the axis/triangle distance d(t) is the distance from the
// linearly moving point t*v to the convex set (triangle (+) -axis). d is therefore convex on
// [0,1], so {t : d(t) <= threshold} is one closed interval. The kernel brackets the minimum of
// d with a golden-section search and the first crossing with bisection; both brackets stay
// valid for convex functions. Each result is certified at evaluated points only, and a
// Lipschitz bound (|d'| <= |v|) plus an explicit evaluation error covers the unevaluated
// remainder. Unresolved grazing contacts are reported as hits, never as clear motion.
internal static partial class VolumeCollision
{
    /// <summary>Absolute error allowance for one rounded distance evaluation in plan-local cells.</summary>
    internal const double ImpactEvaluationError = 1e-10;
    /// <summary>Allowed non-approach drift for a body that starts inside its threshold band.</summary>
    internal const double ImpactBandTolerance = 1e-9;
    private const double ImpactSkin = 1e-4;
    private const int ImpactSearchSteps = 72;
    private const int ImpactRootSteps = 64;
    private const double InverseGolden = 0.6180339887498949;

    /// <summary>
    /// Computes the earliest time in [0,1] at which a capsule axis A-B, translated by
    /// <paramref name="motion"/>, comes within <paramref name="threshold"/> of triangle x-y-z.
    /// </summary>
    /// <remarks>On <see cref="VolumeImpactOutcome.Hit"/>, every t in [0,time] was certified farther than
    /// the threshold (or time is 0 because the start already lies inside it). On
    /// <see cref="VolumeImpactOutcome.None"/>, the whole motion was certified farther than the threshold.
    /// Equal endpoints form a sphere.</remarks>
    internal static VolumeImpactOutcome CapsuleTriangleImpact(CollisionVector a, CollisionVector b,
        CollisionVector motion, double threshold, CollisionVector x, CollisionVector y, CollisionVector z,
        out double time, out double startDistance)
    {
        time = 0;
        startDistance = double.NaN;
        var speed = motion.Length;
        if (!a.Finite || !b.Finite || !motion.Finite || !double.IsFinite(speed) || !x.Finite || !y.Finite ||
            !z.Finite || !double.IsFinite(threshold) || threshold <= 0)
            return VolumeImpactOutcome.Uncertain;
        var start = ImpactDistance(a, b, motion, 0, x, y, z);
        startDistance = start;
        if (!double.IsFinite(start)) return VolumeImpactOutcome.Uncertain;
        if (start <= threshold) return VolumeImpactOutcome.Hit;
        if (speed == 0 || start - speed > threshold + ImpactEvaluationError) return VolumeImpactOutcome.None;

        // Golden-section search for the convex minimum. Any evaluated point at or inside the
        // threshold proves a crossing in [0, that point] and switches to root bracketing.
        double low = 0, high = 1;
        var left = high - InverseGolden * (high - low);
        var right = low + InverseGolden * (high - low);
        var leftValue = ImpactDistance(a, b, motion, left, x, y, z);
        if (!double.IsFinite(leftValue)) return VolumeImpactOutcome.Uncertain;
        if (leftValue <= threshold) return ImpactRoot(a, b, motion, threshold, x, y, z, left, out time);
        var rightValue = ImpactDistance(a, b, motion, right, x, y, z);
        if (!double.IsFinite(rightValue)) return VolumeImpactOutcome.Uncertain;
        if (rightValue <= threshold) return ImpactRoot(a, b, motion, threshold, x, y, z, right, out time);
        for (var step = 0; step < ImpactSearchSteps; step++)
        {
            // The minimizer lies in [low,high]; every point there is within high-low of both probes.
            if (Math.Min(leftValue, rightValue) - speed * (high - low) > threshold + ImpactEvaluationError)
                return VolumeImpactOutcome.None;
            if (leftValue <= rightValue)
            {
                high = right; right = left; rightValue = leftValue;
                left = high - InverseGolden * (high - low);
                leftValue = ImpactDistance(a, b, motion, left, x, y, z);
                if (!double.IsFinite(leftValue)) return VolumeImpactOutcome.Uncertain;
                if (leftValue <= threshold) return ImpactRoot(a, b, motion, threshold, x, y, z, left, out time);
            }
            else
            {
                low = left; left = right; leftValue = rightValue;
                right = low + InverseGolden * (high - low);
                rightValue = ImpactDistance(a, b, motion, right, x, y, z);
                if (!double.IsFinite(rightValue)) return VolumeImpactOutcome.Uncertain;
                if (rightValue <= threshold) return ImpactRoot(a, b, motion, threshold, x, y, z, right, out time);
            }
        }
        // Grazing within the certified resolution: refuse to call it clear. Bracket the earliest
        // point that could lie inside the inflated threshold instead.
        var inflated = threshold + speed * (high - low) + ImpactEvaluationError;
        if (start <= inflated) return VolumeImpactOutcome.Hit;
        var probe = leftValue <= rightValue ? left : right;
        return ImpactRoot(a, b, motion, inflated, x, y, z, probe, out time);
    }

    private static VolumeImpactOutcome ImpactRoot(CollisionVector a, CollisionVector b, CollisionVector motion,
        double threshold, CollisionVector x, CollisionVector y, CollisionVector z, double inside, out double time)
    {
        // d(0) > threshold and d(inside) <= threshold (or is treated so). The sublevel set is one
        // interval that excludes every evaluated point above the threshold, hence all of [0,low].
        double low = 0, high = inside;
        for (var step = 0; step < ImpactRootSteps && high - low > 1e-15; step++)
        {
            var middle = low + (high - low) * 0.5;
            var value = ImpactDistance(a, b, motion, middle, x, y, z);
            if (!double.IsFinite(value)) { time = 0; return VolumeImpactOutcome.Uncertain; }
            if (value > threshold) low = middle; else high = middle;
        }
        time = low;
        return VolumeImpactOutcome.Hit;
    }

    private static double ImpactDistance(CollisionVector a, CollisionVector b, CollisionVector motion, double t,
        CollisionVector x, CollisionVector y, CollisionVector z)
    {
        var offset = motion * t;
        return SegmentTriangle(a + offset, b + offset, x, y, z, out _);
    }

    /// <summary>Unit direction from the triangle toward the capsule axis at time t.</summary>
    private static CollisionVector ImpactNormal(CollisionVector a, CollisionVector b, CollisionVector motion, double t,
        CollisionVector x, CollisionVector y, CollisionVector z)
    {
        var offset = motion * t;
        var distance = SegmentTriangle(a + offset, b + offset, x, y, z, out var separation);
        var normal = distance > 1e-12 ? separation / distance : CollisionVector.Cross(y - x, z - x);
        var length = normal.Length;
        return length > 0 && double.IsFinite(length) ? normal / length : default;
    }

    /// <summary>
    /// One ordinal pass of exact TOI against every committed triangle. Charges exactly as one
    /// conservative-advancement iteration: one logical unit per triangle ordinal, including
    /// ordinals skipped by the immutable hierarchy.
    /// </summary>
    /// <param name="margin">Extra clearance beyond radius plus skin at which motion stops.</param>
    /// <param name="uncertain">True when some triangle could not be decided; the result is then Invalid
    /// and the caller must use the conservative path.</param>
    internal static VolumeSweepResult SweepImpact(VolumeGeneration g, VolumeCapsule capsule, PlanetVector displacement,
        VolumeQueryLimits limits, double margin, out bool uncertain, PlanetVector? endA = null, PlanetVector? endB = null)
    {
        uncertain = false;
        var a = Local(g, capsule.A); var b = Local(g, capsule.B);
        var cell = g.Selection.Descriptor.CellSizeMeters;
        var d = new CollisionVector(displacement) / cell; var r = capsule.Radius / cell;
        var da = endA is { } targetA ? Local(g, targetA) - a : d;
        var db = endB is { } targetB ? Local(g, targetB) - b : d;
        margin /= cell;
        if (!limits.Valid || !a.Finite || !b.Finite || !d.Finite || !da.Finite || !db.Finite ||
            !double.IsFinite(da.Length) || !double.IsFinite(db.Length) || !double.IsFinite(r) || r <= 0 || r > 32 ||
            (b - a).Length > 64 || !double.IsFinite(margin) || margin < 0 || margin > r)
            return new(VolumeQueryStatus.Invalid, 0, default, g.Info, 0);
        var lastA = a + da; var lastB = b + db;
        var contact = r + ImpactSkin + margin;
        // A non-uniform endpoint motion is the mean translation plus at most half the endpoint
        // difference at any axis point and time. Inflate by that deviation for full-motion safety.
        var motion = (da + db) * 0.5;
        var deviation = (db - da).Length * 0.5;
        var reach = contact + deviation;
        var padding = new CollisionVector(reach, reach, reach);
        var sweptLow = Min(Min(a, b), Min(lastA, lastB));
        var sweptHigh = Max(Max(a, b), Max(lastA, lastB));
        if (!Covers(g, sweptLow - new CollisionVector(r, r, r), sweptHigh + new CollisionVector(r, r, r)))
            return new(VolumeQueryStatus.CoverageUnavailable, 0, default, g.Info, 0);
        var tests = 0;
        if (Embedded(g, a, limits, ref tests) || Embedded(g, b, limits, ref tests) || Embedded(g, (a + b) * 0.5, limits, ref tests))
            return new(VolumeQueryStatus.InitialOverlap, 0, default, g.Info, tests);
        var queryLow = sweptLow - padding; var queryHigh = sweptHigh + padding;
        var frontLimit = r - ImpactSkin; var backLimit = -r + ImpactSkin;
        var best = double.PositiveInfinity; var bestNormal = default(CollisionVector); var bestTransition = false;
        var artifacts = g.Artifacts!;
        for (var meshIndex = 0; meshIndex < artifacts.Meshes.Length; meshIndex++)
        {
            var mesh = artifacts.Meshes[meshIndex];
            var offset = MeshOffset(g, mesh);
            var hierarchy = artifacts.CollisionHierarchy[meshIndex];
            var useHierarchy = artifacts.CollisionMetadata[meshIndex].Valid;
            var nodeIndex = 0;
            for (var triangleIndex = 0; triangleIndex < mesh.Triangles.Length; triangleIndex++)
            {
                var skipped = false;
                while (useHierarchy && nodeIndex < hierarchy.Length && hierarchy[nodeIndex].FirstTriangle == triangleIndex)
                {
                    ref readonly var node = ref hierarchy[nodeIndex];
                    if (Separated(node.Bounds.Minimum + offset, node.Bounds.Maximum + offset, queryLow, queryHigh))
                    {
                        if (node.TriangleCount > limits.TriangleTests - tests)
                            return new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, limits.TriangleTests);
                        tests += node.TriangleCount;
                        triangleIndex += node.TriangleCount - 1;
                        nodeIndex = node.Escape;
                        skipped = true;
                        break;
                    }
                    nodeIndex++;
                }
                if (skipped) continue;
                if (++tests > limits.TriangleTests)
                    return new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, limits.TriangleTests);
                var triangle = mesh.Triangles[triangleIndex];
                var x = Vertex(offset, triangle.A.Position); var y = Vertex(offset, triangle.B.Position); var z = Vertex(offset, triangle.C.Position);
                if (Separated(Min(Min(x, y), z), Max(Max(x, y), z), queryLow, queryHigh)) continue;
                // The signed plane distance of any axis point is bilinear in axis parameter and
                // time, so its extremes over the actual motion lie at the four endpoint states.
                var face = CollisionVector.Cross(y - x, z - x);
                var faceLength = face.Length;
                if (faceLength > 1e-12)
                {
                    face /= faceLength;
                    var fromA = CollisionVector.Dot(a - x, face); var fromB = CollisionVector.Dot(b - x, face);
                    var toA = CollisionVector.Dot(lastA - x, face); var toB = CollisionVector.Dot(lastB - x, face);
                    if (Math.Min(Math.Min(fromA, fromB), Math.Min(toA, toB)) >= frontLimit ||
                        Math.Max(Math.Max(fromA, fromB), Math.Max(toA, toB)) <= backLimit) continue;
                }
                var outcome = CapsuleTriangleImpact(a, b, motion, contact + deviation, x, y, z, out var time, out var startDistance);
                if (outcome == VolumeImpactOutcome.Uncertain) { uncertain = true; return new(VolumeQueryStatus.Invalid, 0, default, g.Info, tests); }
                if (startDistance < r - ImpactSkin)
                    return new(VolumeQueryStatus.InitialOverlap, 0, ImpactNormal(a, b, motion, 0, x, y, z).Planet, g.Info, tests);
                if (outcome == VolumeImpactOutcome.Hit && startDistance <= contact + deviation)
                {
                    // Already within the band: only an approach blocks, and then at the start.
                    var band = startDistance - ImpactBandTolerance;
                    var approach = deviation <= ImpactSkin * 0.25
                        ? CapsuleTriangleImpact(a, b, motion, band, x, y, z, out _, out _)
                        : VolumeImpactOutcome.Hit;
                    if (approach == VolumeImpactOutcome.Uncertain) { uncertain = true; return new(VolumeQueryStatus.Invalid, 0, default, g.Info, tests); }
                    // The approach test certifies the mean motion only; an axis point can come closer
                    // by the endpoint deviation. Let it pass only while that keeps r-skin (#329 review).
                    if (approach == VolumeImpactOutcome.None && band - deviation >= r - ImpactSkin) continue;
                    time = 0;
                }
                if (outcome != VolumeImpactOutcome.Hit) continue;
                if (time < best - 1e-12)
                {
                    best = time; bestNormal = ImpactNormal(a, b, motion, time, x, y, z); bestTransition = triangle.IsTransition;
                }
                else if (Math.Abs(time - best) <= 1e-12 && triangle.IsTransition) bestTransition = true;
            }
        }
        if (double.IsPositiveInfinity(best)) return new(VolumeQueryStatus.Clear, 1, default, g.Info, tests);
        if (!bestNormal.Finite || bestNormal.Length == 0) { uncertain = true; return new(VolumeQueryStatus.Invalid, 0, default, g.Info, tests); }
        return new(VolumeQueryStatus.Contact, best, bestNormal.Planet, g.Info, tests, bestTransition);

        static bool Separated(CollisionVector low, CollisionVector high, CollisionVector queryLow, CollisionVector queryHigh) =>
            low.X > queryHigh.X + 1e-7 || low.Y > queryHigh.Y + 1e-7 || low.Z > queryHigh.Z + 1e-7 ||
            high.X < queryLow.X - 1e-7 || high.Y < queryLow.Y - 1e-7 || high.Z < queryLow.Z - 1e-7;
    }
}

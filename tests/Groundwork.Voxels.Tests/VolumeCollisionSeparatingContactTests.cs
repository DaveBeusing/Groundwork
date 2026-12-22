using System.Numerics;

namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    // Exact local coordinates/motions from body1146 at tick10495 in the retained
    // core-values-late-slope-cpu-probe report. No historical report/hash is rewritten.
    private static readonly CollisionVector LateStart = new(55.97207025049261, 62.900721436073866, 63.24850260421107);
    private static readonly CollisionVector LateFirstMotion = new(3.166448768230462, .8575889102602019, .39308966392531525);
    private static readonly CollisionVector LateSecondMotion = new(3.1661136898327564, .8575889102602019, .3957702502038342);
    private static readonly CollisionVector LateFirstNormal = new(-.12403659811960269, 0, .9922776437705912);
    private static readonly CollisionVector LateSecondNormal = new(-.11174922344433705, 0, .9937364394343138);
    private static VolumeTriangle[] LateTriangles() =>
    [
        Triangle(new(56.00001525878906f, 62, 63), new(57, 63, 63.125f), new(56.00001525878906f, 63, 63)),
        Triangle(new(56, 62, 62.99998474121094f), new(56.00001525878906f, 62, 63), new(56.00001525878906f, 63, 63)),
    ];
    // Independent remaining late case: body1145, same tick, after the strict-positive
    // exclusion fix. The second displacement is tangent to the actual edge separation.
    private static readonly CollisionVector LateTangentStart = new(63.96695307264047, 65.15404538665834, 64.2478545830665);
    private static readonly CollisionVector LateTangentFirstMotion = new(-3.6335348807798553, -1.0003769934912083, -.4874135014460663);
    private static readonly CollisionVector LateTangentSecondMotion = new(-3.6338918432224716, -1.0003769934912083, -.4847374903381682);
    private static readonly CollisionVector LateTangentNormal = new(-.1322223001343454, 0, .9912200882484088);
    private static VolumeTriangle LateTangentTriangle() =>
        Triangle(new(64, 65, 63.99998474121094f), new(64.00001525878906f, 65, 64), new(64.00001525878906f, 66, 64));

    [TestMethod]
    public void RecordedAdvanceToleranceKeepsCrossingFirstMotionAndProvesTangentSecondClear()
    {
        var a = new CollisionVector(31.978679880809466, 59.34807933808631, 60.249159093998486);
        var firstMotion = new CollisionVector(3.0332685391416083, .47869735968133537, .257553890571516);
        var secondMotion = new CollisionVector(3.0331015595722066, .47869735968133537, .2595055482366823);
        var normal = new CollisionVector(-.08524637821085154, 0, .9963599023454991);
        const double distance = .2501000000000017;
        var triangle = Triangle(new(30, 58, 59.75f), new(32, 58, 59.999969482421875f), new(32, 60, 59.999969482421875f));
        Assert.IsGreaterThan(Radius + Skin, distance);
        Assert.IsLessThanOrEqualTo(1e-12, (distance - Radius - Skin) / secondMotion.Length);
        Assert.IsFalse(ExcludeAt(a, triangle, firstMotion, distance, normal));
        Assert.IsTrue(ExcludeAt(a, triangle, secondMotion, distance, normal));
        using var fixture = new Fixture(triangle);
        var first = SeparatingSweep(fixture.Generation, a, firstMotion, VolumeQueryLimits.Default);
        var second = SeparatingSweep(fixture.Generation, a, secondMotion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Contact, first.Status); Assert.AreEqual(0d, first.Fraction); Assert.AreEqual(normal.Planet, first.Normal);
        Assert.AreEqual(VolumeQueryStatus.Clear, second.Status); Assert.AreEqual(1d, second.Fraction); Assert.AreEqual(1, second.TriangleTests);
        Assert.AreEqual(first, SeparatingSweep(fixture.Generation, a, firstMotion, VolumeQueryLimits.Default, exhaustive: true));
        Assert.AreEqual(second, SeparatingSweep(fixture.Generation, a, secondMotion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    public void EarlyPrefixRejectionNeverChangesTheIntervalProof()
    {
        var random = new Random(420);
        double Next(double scale) => (random.NextDouble() * 2 - 1) * scale;
        int accepted = 0, rejected = 0;
        for (int i = 0; i < 20000; i++)
        {
            // A sphere at the contact band moves along a tilted face, from clearly inward over exactly tangent to outward.
            var normal = new CollisionVector(Next(1), Next(1), Next(1)); normal /= normal.Length;
            var tangent = CollisionVector.Cross(normal, new(Next(1), Next(1), Next(1))); tangent /= tangent.Length;
            var side = CollisionVector.Cross(normal, tangent);
            var foot = new CollisionVector(64 + Next(32), 64 + Next(32), 64 + Next(32));
            var x = foot - tangent - side; var y = foot + tangent * 2 - side; var z = foot + side * 2;
            double distance = Radius + Skin * (i % 3 - 1) * .5;
            var a = foot + normal * distance;
            double climb = (i % 5) switch { 0 => 0, 1 => Next(1e-15), 2 => Next(1e-9), 3 => Next(1e-4), _ => Next(.2) };
            var d = tangent * (random.NextDouble() * .25) + normal * climb;
            double fraction = i % 7 == 0 ? random.NextDouble() : 0;
            bool expected = VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, fraction, Radius, Skin, x, y, z, distance, normal * distance, proofOnly: true);
            Assert.AreEqual(expected, VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, fraction, Radius, Skin, x, y, z, distance, normal * distance), $"Case {i}");
            if (expected) accepted++; else rejected++;
        }
        Assert.IsGreaterThan(2000, accepted); Assert.IsGreaterThan(2000, rejected);
    }

    [TestMethod]
    public void OrdinaryProofEligibilityExtendsBeyondAdvanceToleranceButKeepsItsEndCheck()
    {
        double distance = Radius + Skin + .00000001;
        double numerator = distance - Radius - Skin;
        var a = new CollisionVector(16, 16, distance);
        var x = new CollisionVector(0, 0, 0); var y = new CollisionVector(128, 0, 0); var z = new CollisionVector(0, 128, 0);
        var v = new CollisionVector(0, 0, distance);
        var inside = new CollisionVector(numerator / .5e-12, 0, 0);
        var outside = new CollisionVector(numerator / 2e-12, 0, 0);
        Assert.IsLessThanOrEqualTo(1e-12, numerator / inside.Length);
        Assert.IsGreaterThan(1e-12, numerator / outside.Length);
        Assert.IsTrue(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, inside, inside, 0, Radius, Skin, x, y, z, distance, v));
        Assert.IsTrue(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, outside, outside, 0, Radius, Skin, x, y, z, distance, v), "The complete support proof is independent of the unchanged AdvanceTolerance cutoff.");
        double ulpDistance = Math.BitIncrement(Radius + Skin);
        var ulpStart = new CollisionVector(16, 16, ulpDistance); var d = new CollisionVector(.01, 0, 0);
        var ulpVector = new CollisionVector(0, 0, ulpDistance);
        Assert.IsTrue(VolumeCollision.TryExcludeSeparatingSkinTriangle(ulpStart, ulpStart, d, d, 0, Radius, Skin, x, y, z, ulpDistance, ulpVector));
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(ulpStart, ulpStart, d, d, Math.BitDecrement(1d), Radius, Skin,
            x, y, z, ulpDistance, ulpVector), "The conservative advance end check still bounds proof eligibility.");
    }

    [TestMethod]
    public void RecordedBody1086ThreeFeatureStepProgressesWithBitExactOracleParity()
    {
        // Actual mesh2 features 1806, 1808, 1809, in their original order.
        // This is a focused kernel fixture, not the complete retained 19,224-triangle world.
        VolumeTriangle[] triangles =
        [
            Triangle(new(55,64,62.875f),new(56,64,62.99998474121094f),new(56,65,62.99998474121094f)),
            Triangle(new(56,64,62.99998474121094f),new(56.00001525878906f,64,63),new(56.00001525878906f,65,63)),
            Triangle(new(56,64,62.99998474121094f),new(56.00001525878906f,65,63),new(56,65,62.99998474121094f)),
        ];
        using var fixture = new Fixture(triangles);
        var input = new LooseSphereState(new(-8.032037287046041,.11771733678559895,31.248032758515834),
            new Quaternion(0,0,-.22252682f,.9749266f),
            new(-2.9587307793244007,.08628196186364219,-.3698469908327412),new(0,0,1));
        var settings = new LooseSphereSettings(Radius,0,0);
        var trace = new LooseBodyHoldTrace(false);
        var result = LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,settings,VolumeQueryLimits.Default,trace);
        Assert.AreEqual(VolumeQueryStatus.Contact,result.Status);
        Assert.AreEqual(2,result.Sweeps);
        Assert.AreEqual(0d,trace.Sweeps[0].Result.Fraction);
        Assert.AreEqual(VolumeQueryStatus.Clear,trace.Sweeps[1].Result.Status);
        Assert.AreNotEqual(input.Position,result.State.Position);
        var oracle = LooseSpherePhysics.Step(ManifoldRead(fixture.Generation),input,settings,VolumeQueryLimits.Default,null,exhaustive:true);
        Assert.AreEqual(oracle,result);
        Assert.IsTrue(LooseBodyFailedStepKey.SameState(oracle.State,result.State));
    }

    [TestMethod]
    public void OrdinaryProofBeyondAdvanceToleranceStillRefusesEndpointBelowInnerSkin()
    {
        var a = new CollisionVector(16,16,64.25011);
        var safe = new CollisionVector(.05,0,-.00015);
        var crossing = new CollisionVector(.05,0,-.00022);
        Assert.IsGreaterThan(1e-12,(a.Z-64-Radius-Skin)/safe.Length);
        Assert.IsTrue(FlatExclusion(a,safe,0,a.Z-64));
        Assert.IsFalse(FlatExclusion(a,crossing,0,a.Z-64));
        using var fixture = new Fixture(FlatSeparatingTriangle());
        var hit = SeparatingSweep(fixture.Generation,a,crossing,VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Contact,hit.Status);
        Assert.AreEqual(hit,SeparatingSweep(fixture.Generation,a,crossing,VolumeQueryLimits.Default,exhaustive:true));
    }

    [TestMethod]
    public void RecordedLateTangentKeepsFirstInwardContactAndCertifiesCompleteSecondMotion()
    {
        var triangle = LateTangentTriangle();
        Assert.IsLessThan(0d, CollisionVector.Dot(LateTangentFirstMotion, LateTangentNormal));
        Assert.IsLessThanOrEqualTo(1e-14, Math.Abs(CollisionVector.Dot(LateTangentSecondMotion, LateTangentNormal)));
        Assert.IsFalse(ExcludeAt(LateTangentStart, triangle, LateTangentFirstMotion, .25004999999998373, LateTangentNormal));
        Assert.IsTrue(ExcludeAt(LateTangentStart, triangle, LateTangentSecondMotion, .25004999999998373, LateTangentNormal));
        using var fixture = new Fixture(triangle);
        var first = SeparatingSweep(fixture.Generation, LateTangentStart, LateTangentFirstMotion, VolumeQueryLimits.Default);
        var second = SeparatingSweep(fixture.Generation, LateTangentStart, LateTangentSecondMotion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Contact, first.Status); Assert.AreEqual(0d, first.Fraction);
        Assert.AreEqual(LateTangentNormal.Planet, first.Normal);
        Assert.AreEqual(VolumeQueryStatus.Clear, second.Status); Assert.AreEqual(1d, second.Fraction); Assert.AreEqual(1, second.TriangleTests);
        Assert.AreEqual(first, SeparatingSweep(fixture.Generation, LateTangentStart, LateTangentFirstMotion, VolumeQueryLimits.Default, exhaustive: true));
        Assert.AreEqual(second, SeparatingSweep(fixture.Generation, LateTangentStart, LateTangentSecondMotion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    public void CertifiedTangentFeatureCannotHideLaterWallOrItsTransitionTie()
    {
        var triangle = LateTangentTriangle();
        var wall = Triangle(new(62, 60, 60), new(62, 70, 60), new(62, 60, 70));
        using var plain = new Fixture(triangle, wall);
        using var tied = new Fixture(triangle, wall, wall with { IsTransition = true });
        var hit = SeparatingSweep(plain.Generation, LateTangentStart, LateTangentSecondMotion, VolumeQueryLimits.Default);
        var tie = SeparatingSweep(tied.Generation, LateTangentStart, LateTangentSecondMotion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Contact, hit.Status);
        Assert.IsGreaterThan(0d, hit.Fraction); Assert.IsLessThan(1d, hit.Fraction); Assert.IsGreaterThan(.99d, hit.Normal.X);
        Assert.AreEqual(hit.Status, tie.Status); Assert.AreEqual(hit.Fraction, tie.Fraction); Assert.AreEqual(hit.Normal, tie.Normal);
        Assert.IsFalse(hit.IsTransition); Assert.IsTrue(tie.IsTransition);
        Assert.AreEqual(hit, SeparatingSweep(plain.Generation, LateTangentStart, LateTangentSecondMotion, VolumeQueryLimits.Default, exhaustive: true));
        Assert.AreEqual(tie, SeparatingSweep(tied.Generation, LateTangentStart, LateTangentSecondMotion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    public void AmbiguousTangentProjectionWithoutFullSupportCannotExcludeTriangle()
    {
        var a = new CollisionVector(16, 16, 64 + Radius + Skin / 2); var d = new CollisionVector(.01, 0, 0);
        double distance = a.Z - 64;
        Assert.IsTrue(FlatExclusion(a, d, 0, distance), "A real nonzero tangent displacement can satisfy the full support proof.");
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, 0, Radius, Skin,
            new(0, 0, 64), new(128, 0, 64), new(0, 128, 66), distance, new(0, 0, distance)),
            "The same ambiguous dot must not authorize skipping a triangle that violates even one support projection.");
        Assert.IsFalse(FlatExclusion(a, default, 0, distance), "An exact zero step still cannot exclude a resting contact.");
        Assert.IsTrue(FlatExclusion(a, d, .375, distance), "Nonzero-fraction tangent proof uses the original affine endpoints.");
    }

    [TestMethod]
    public void RecordedTangentWithSmallInwardComponentStillHasCertifiedCompleteSkinSeparation()
    {
        var triangle = LateTangentTriangle();
        var motion = LateTangentSecondMotion - LateTangentNormal * .00001;
        Assert.IsLessThan(0d, CollisionVector.Dot(motion, LateTangentNormal));
        Assert.IsTrue(ExcludeAt(LateTangentStart, triangle, motion, .25004999999998373, LateTangentNormal),
            "A negative direction projection cannot veto the complete remaining support proof above the unchanged inner skin boundary.");
        using var fixture = new Fixture(triangle);
        var result = SeparatingSweep(fixture.Generation, LateTangentStart, motion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Clear, result.Status); Assert.AreEqual(1d, result.Fraction); Assert.AreEqual(1, result.TriangleTests);
        Assert.AreEqual(result, SeparatingSweep(fixture.Generation, LateTangentStart, motion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    public void SmallInwardMotionAboveInnerSkinQualifiesButActualCrossingDoesNot()
    {
        var a = new CollisionVector(16, 16, Radius + Skin / 2);
        var x = new CollisionVector(0, 0, 0); var y = new CollisionVector(128, 0, 0); var z = new CollisionVector(0, 128, 0);
        var v = new CollisionVector(0, 0, a.Z);
        var safeMotion = new CollisionVector(.01, 0, -.00001);
        Assert.IsLessThan(0d, CollisionVector.Dot(safeMotion, v));
        Assert.IsGreaterThan(Radius - Skin, a.Z + safeMotion.Z);
        Assert.IsTrue(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, safeMotion, safeMotion, 0, Radius, Skin,
            x, y, z, a.Z, v));
        var crossing = new CollisionVector(.01, 0, -.001);
        Assert.IsLessThan(Radius - Skin, a.Z + crossing.Z);
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, crossing, crossing, 0, Radius, Skin,
            x, y, z, a.Z, v), "The complete endpoint proof must reject actual crossing below radius-skin.");
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, default, default, 0, Radius, Skin,
            x, y, z, a.Z, v), "Zero movement remains excluded from the optional certificate.");
    }

    [TestMethod]
    public void RecordedLateSlopeKeepsFirstInwardContactAndExcludesSeparatingSecondSliver()
    {
        var triangles = LateTriangles();
        Assert.IsLessThan(0d, CollisionVector.Dot(LateFirstMotion, LateFirstNormal));
        Assert.IsGreaterThan(0d, CollisionVector.Dot(LateSecondMotion, LateSecondNormal));
        Assert.IsFalse(ExcludeRecorded(triangles[0], LateFirstMotion, .25004978234092834, LateFirstNormal));
        Assert.IsTrue(ExcludeRecorded(triangles[1], LateSecondMotion, .25006892607513664, LateSecondNormal));
        using var fixture = new Fixture(triangles);
        var first = SeparatingSweep(fixture.Generation, LateStart, LateFirstMotion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Contact, first.Status); Assert.AreEqual(0d, first.Fraction);
        Assert.AreEqual(LateFirstNormal.Planet, first.Normal);
        var second = SeparatingSweep(fixture.Generation, LateStart, LateSecondMotion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Clear, second.Status); Assert.AreEqual(1d, second.Fraction);
        Assert.AreEqual(2, second.TriangleTests, "Both original triangles remain logically charged.");
        Assert.AreEqual(first, SeparatingSweep(fixture.Generation, LateStart, LateFirstMotion, VolumeQueryLimits.Default, exhaustive: true));
        Assert.AreEqual(second, SeparatingSweep(fixture.Generation, LateStart, LateSecondMotion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    public void ExcludingOneSeparatingFeatureStillFindsLaterObstacleAndPreservesRelevantTransitionTie()
    {
        var wall = Triangle(new(57, 60, 60), new(57, 70, 60), new(57, 60, 70));
        using var plain = new Fixture([.. LateTriangles(), wall]);
        using var tied = new Fixture([.. LateTriangles(), wall, wall with { IsTransition = true }]);
        var hit = SeparatingSweep(plain.Generation, LateStart, LateSecondMotion, VolumeQueryLimits.Default);
        var tie = SeparatingSweep(tied.Generation, LateStart, LateSecondMotion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.Contact, hit.Status);
        Assert.IsGreaterThan(0d, hit.Fraction);
        Assert.IsLessThan(1d, hit.Fraction);
        Assert.IsLessThan(-.99d, hit.Normal.X, "The full sweep must still stop at the wall beyond the excluded starting feature.");
        Assert.AreEqual(hit.Status, tie.Status); Assert.AreEqual(hit.Fraction, tie.Fraction); Assert.AreEqual(hit.Normal, tie.Normal);
        Assert.IsFalse(hit.IsTransition); Assert.IsTrue(tie.IsTransition);
        Assert.AreEqual(hit, SeparatingSweep(plain.Generation, LateStart, LateSecondMotion, VolumeQueryLimits.Default, exhaustive: true));
        Assert.AreEqual(tie, SeparatingSweep(tied.Generation, LateStart, LateSecondMotion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void ZeroAndInwardCrossingKeepContactWhileFullyCertifiedTangentMotionClears(int variant)
    {
        var motion = variant switch { 0 => default, 1 => new CollisionVector(-.03, 0, -.01), _ => new CollisionVector(0, .01, 0) };
        var triangle = LateTriangles()[1];
        if (variant == 1)
        {
            var endpoint = LateStart + motion;
            Assert.IsGreaterThan(62d, endpoint.Y); Assert.IsLessThan(63d, endpoint.Y);
            double edgeDistance = Math.Sqrt(Math.Pow(endpoint.X - 56.00001525878906, 2) + Math.Pow(endpoint.Z - 63, 2));
            Assert.IsLessThan(Radius - Skin, edgeDistance,
                "This inward case actually reaches inside the triangle edge's inner boundary, not merely a negative direction dot.");
        }
        Assert.AreEqual(variant == 2, ExcludeRecorded(triangle, motion, .25006892607513664, LateSecondNormal));
        using var fixture = new Fixture(triangle);
        var result = SeparatingSweep(fixture.Generation, LateStart, motion, VolumeQueryLimits.Default);
        Assert.AreEqual(variant == 2 ? VolumeQueryStatus.Clear : VolumeQueryStatus.Contact, result.Status);
        Assert.AreEqual(variant == 2 ? 1d : 0d, result.Fraction);
        Assert.AreEqual(result, SeparatingSweep(fixture.Generation, LateStart, motion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    [DataRow(.24989, false)]
    [DataRow(.2499, false)]
    [DataRow(.24990001, true)]
    [DataRow(.25009999, true)]
    [DataRow(.25010001, true)]
    public void OrdinaryProofEligibilityKeepsUncertainInnerBoundaryAndUnchangedRadiusOrSkin(double height, bool expected)
    {
        var a = new CollisionVector(16, 16, 64 + height);
        double actual = a.Z - 64;
        Assert.AreEqual(expected, FlatExclusion(a, new(.001, 0, .001), 0, actual),
            "The inner equality cannot be certified after outward rounding; uncertainty falls back.");
    }

    [TestMethod]
    public void ExactOuterTouchBoundaryCanBeExcludedWithAFullSeparatingProof()
    {
        double distance = Radius + Skin;
        var a = new CollisionVector(16, 16, distance); var d = new CollisionVector(.001, 0, .001);
        Assert.IsTrue(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, 0, Radius, Skin,
            new(0, 0, 0), new(128, 0, 0), new(0, 128, 0), distance, new(0, 0, distance)));
    }

    [TestMethod]
    public void GenuineInitialOverlapRemainsInitialOverlapEvenWhenMotionSeparates()
    {
        using var fixture = new Fixture(FlatSeparatingTriangle());
        var a = new CollisionVector(16, 16, 64 + Radius - Skin - .00001);
        var motion = new CollisionVector(0, 0, .01);
        var result = SeparatingSweep(fixture.Generation, a, motion, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeQueryStatus.InitialOverlap, result.Status); Assert.AreEqual(0d, result.Fraction);
        Assert.AreEqual(result, SeparatingSweep(fixture.Generation, a, motion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    public void FullRemainingProjectionRejectsAFalseClosestPointDirection()
    {
        var a = new CollisionVector(16, 16, 64 + Radius + Skin / 2);
        var motion = new CollisionVector(.001, 0, .001);
        // Candidate +Z is positively separating, but this triangle has a vertex above
        // the point. Checking only one closest-point proposal or current distance is insufficient.
        var x = new CollisionVector(0, 0, 64); var y = new CollisionVector(128, 0, 64); var z = new CollisionVector(0, 128, 66);
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, motion, motion, 0, Radius, Skin,
            x, y, z, Radius + Skin / 2, new(0, 0, Radius + Skin / 2)));
        // A fabricated candidate with a positive dot also cannot authorize a crossing
        // motion: full support projections, not just that dot, must establish separation.
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, new(.001, 0, -.1), new(.001, 0, -.1), 0, Radius, Skin,
            new(0, 0, 64), new(128, 0, 64), new(0, 128, 64), Radius + Skin / 2, new(.2, 0, .001)));
    }

    [TestMethod]
    public void DegenerateNonfiniteSubnormalAndNonpointAxesFallBackWithoutProof()
    {
        var a = new CollisionVector(16, 16, 64 + Radius + Skin / 2); var d = new CollisionVector(.001, 0, .001);
        var x = new CollisionVector(0, 0, 64); var y = new CollisionVector(128, 0, 64); var z = new CollisionVector(0, 128, 64);
        var v = new CollisionVector(0, 0, a.Z - 64); double distance = v.Length;
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, 0, Radius, Skin, x, x, x, distance, v));
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, 0, Radius, Skin, x, y, z, distance, new(double.NaN, 0, 1)));
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, double.NaN, Radius, Skin, x, y, z, distance, v));
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a + new CollisionVector(0, .01, 0), d, d, 0, Radius, Skin, x, y, z, distance, v));
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d + new CollisionVector(0, .01, 0), 0, Radius, Skin, x, y, z, distance, v));
        Assert.IsFalse(FlatExclusion(a, new(0, 0, double.Epsilon), 0, distance), "An unproved positive dot after underflow is not separation evidence.");
        const double huge = 1L << 40;
        var shift = new CollisionVector(huge, huge, huge);
        var largeA = new CollisionVector(16, 16, Radius) + shift;
        Assert.IsFalse(VolumeCollision.TryExcludeSeparatingSkinTriangle(largeA, largeA, d, d, 0, Radius, Skin,
            new CollisionVector(0, 0, 0) + shift, new CollisionVector(128, 0, 0) + shift, new CollisionVector(0, 128, 0) + shift,
            Radius, new(0, 0, Radius)), "Large interpolation uncertainty must retain the old path.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NonzeroFractionUsesOriginalAffineInputsAndBothWindings(bool reverse)
    {
        var d = new CollisionVector(.001, 0, .000001);
        var a = new CollisionVector(16, 16, 64 + Radius + Skin / 2 - .0000005);
        var current = a + d * .5;
        double distance = current.Z - 64;
        var x = new CollisionVector(0, 0, 64); var y = new CollisionVector(128, 0, 64); var z = new CollisionVector(0, 128, 64);
        if (reverse) (y, z) = (z, y);
        Assert.IsTrue(VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, .5, Radius, Skin, x, y, z, distance, new(0, 0, distance)));
        var shift = new CollisionVector(1024, -256, 512);
        Assert.IsTrue(VolumeCollision.TryExcludeSeparatingSkinTriangle(a + shift, a + shift, d, d, .5, Radius, Skin,
            x + shift, y + shift, z + shift, distance, new(0, 0, distance)), "Conservative projection also supports a finite translated coordinate frame.");
    }

    [TestMethod]
    public void KernelFrameRebaseKeepsCanonicalResultAndOriginalTriangleCharges()
    {
        using var fixture = new Fixture(LateTriangles()); var source = fixture.Generation;
        var firstView = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
        Assert.IsTrue(firstView.Frame.TryRebase(new(1000, 0, 0), out var nextFrame));
        // This is a kernel fixture, not a Core publication. Populate detached generation
        // receipts exactly as coordinator readiness does; a synthetic constructor alone
        // does not initialize Info. Keep every real generation/view/revision field visible.
        var original = new VolumeGeneration(source.Id, source.Kind, source.Selection, source.SourceRevision, source.TargetRevision,
            firstView, source.MeshLimit, source.Resources, source.Source) { Artifacts = source.Artifacts };
        original.Info = new(original.Id, original.TargetRevision, original.View, original.Selection.Minimum,
            original.Selection.Width, original.Artifacts!.Plan.Identity);
        var rebased = new VolumeGeneration(checked(original.Id + 1), original.Kind, original.Selection, original.SourceRevision, original.TargetRevision,
            new(1, 2, nextFrame), original.MeshLimit, original.Resources, original.Source) { Artifacts = original.Artifacts };
        rebased.Info = new(rebased.Id, rebased.TargetRevision, rebased.View, rebased.Selection.Minimum,
            rebased.Selection.Width, rebased.Artifacts!.Plan.Identity);
        var a = SeparatingSweep(original, LateStart, LateSecondMotion, VolumeQueryLimits.Default);
        var b = SeparatingSweep(rebased, LateStart, LateSecondMotion, VolumeQueryLimits.Default);
        Assert.AreEqual(a.Status, b.Status); Assert.AreEqual(a.Fraction, b.Fraction); Assert.AreEqual(a.Normal, b.Normal); Assert.AreEqual(a.TriangleTests, b.TriangleTests);
        Assert.AreEqual(original.Info, a.Terrain); Assert.AreEqual(rebased.Info, b.Terrain);
        Assert.AreNotEqual(a.Terrain.Generation, b.Terrain.Generation);
        Assert.AreEqual(a.Terrain.TerrainRevision, b.Terrain.TerrainRevision);
        Assert.AreNotEqual(a.Terrain.View, b.Terrain.View, "Actual new frame identity is retained, not normalized to the old receipt.");
        Assert.AreEqual(b, SeparatingSweep(rebased, LateStart, LateSecondMotion, VolumeQueryLimits.Default, exhaustive: true));
    }

    [TestMethod]
    public void SeparatingExclusionPreservesEveryLogicalBudgetAndOptimizedOracleOrder()
    {
        var far = Triangle(new(110, 110, 110), new(120, 110, 110), new(110, 120, 110));
        var triangles = Enumerable.Repeat(far, 65).ToArray(); triangles[35] = LateTriangles()[1];
        using var fixture = new Fixture(triangles);
        foreach (int budget in new[] { 1, 34, 35, 36, 64, 65, 66, 2_000_000 })
        {
            var limits = new VolumeQueryLimits(budget, 64);
            var optimized = SeparatingSweep(fixture.Generation, LateStart, LateSecondMotion, limits);
            var oracle = SeparatingSweep(fixture.Generation, LateStart, LateSecondMotion, limits, exhaustive: true);
            Assert.AreEqual(oracle, optimized, $"Budget {budget}");
            Assert.IsLessThanOrEqualTo(budget, optimized.TriangleTests);
            Assert.AreEqual(budget < triangles.Length ? VolumeQueryStatus.BudgetExceeded : VolumeQueryStatus.Clear, optimized.Status);
            Assert.AreEqual(Math.Min(budget, triangles.Length), optimized.TriangleTests);
        }
    }

    [TestMethod]
    public void TerminalContactKeepsPhysicalPrefixProofAndStillStopsAtAnotherObstacle()
    {
        var floor = FlatSeparatingTriangle();
        var wall = Triangle(new(16.8f, 0, 60), new(16.8f, 40, 60), new(16.8f, 0, 100));
        using var fixture = new Fixture(floor, wall);
        var a = new CollisionVector(16, 16, 64 + Radius + Skin / 2); var d = new CollisionVector(1, 0, .01);
        int tests = 0;
        Assert.IsTrue(VolumeCollision.TryFinishSkinContact(fixture.Generation, a, a, d, d, 0, Radius, Skin, 0, 1,
            VolumeQueryLimits.Default, ref tests, out var contact));
        Assert.AreEqual(VolumeQueryStatus.Contact, contact.Status);
        Assert.IsGreaterThan(0d, contact.Fraction); Assert.IsLessThan(1d, contact.Fraction); Assert.IsLessThan(-.99d, contact.Normal.X);
        int repeatedTests = 0;
        Assert.IsTrue(VolumeCollision.TryFinishSkinContact(fixture.Generation, a, a, d, d, 0, Radius, Skin, 0, 1,
            new(tests, 64), ref repeatedTests, out var repeated, exhaustive: true));
        Assert.AreEqual(contact, repeated); Assert.AreEqual(tests, repeatedTests);
        int insufficient = 0;
        Assert.IsFalse(VolumeCollision.TryFinishSkinContact(fixture.Generation, a, a, d, d, 0, Radius, Skin, 0, 1,
            new(tests - 1, 64), ref insufficient, out _));
        Assert.IsLessThanOrEqualTo(tests - 1, insufficient);
    }

    [TestMethod]
    public void OrdinarySeparatingSkinExclusionCannotWeakenTerminalPhysicalPrefixThreshold()
    {
        var floor = FlatSeparatingTriangle();
        var wall = Triangle(new(16.8f, 0, 60), new(16.8f, 40, 60), new(16.8f, 0, 100));
        using var fixture = new Fixture(floor, wall);
        var a = new CollisionVector(16, 16, 64 + Radius - Skin / 2); var d = new CollisionVector(1, 0, .01);
        Assert.IsTrue(FlatExclusion(a, d, 0, a.Z - 64), "The ordinary unchanged r-skin band permits this separating feature exclusion.");
        int tests = 0;
        Assert.IsFalse(VolumeCollision.TryFinishSkinContact(fixture.Generation, a, a, d, d, 0, Radius, Skin, 0, 1,
            VolumeQueryLimits.Default, ref tests, out _), "The stronger terminal prefix still requires r+1e-10 and must refuse this prefix inside r.");
        Assert.IsLessThanOrEqualTo(VolumeQueryLimits.Default.TriangleTests, tests);
    }

    private static bool ExcludeRecorded(VolumeTriangle t, CollisionVector motion, double distance, CollisionVector normal) =>
        ExcludeAt(LateStart, t, motion, distance, normal);
    private static bool ExcludeAt(CollisionVector start, VolumeTriangle t, CollisionVector motion, double distance, CollisionVector normal) =>
        VolumeCollision.TryExcludeSeparatingSkinTriangle(start, start, motion, motion, 0, Radius, Skin,
            new(t.A.Position.X, t.A.Position.Y, t.A.Position.Z), new(t.B.Position.X, t.B.Position.Y, t.B.Position.Z),
            new(t.C.Position.X, t.C.Position.Y, t.C.Position.Z), distance, normal * distance);
    private static VolumeTriangle FlatSeparatingTriangle() => Triangle(new(0, 0, 64), new(128, 0, 64), new(0, 128, 64));
    private static bool FlatExclusion(CollisionVector a, CollisionVector d, double fraction, double distance) =>
        VolumeCollision.TryExcludeSeparatingSkinTriangle(a, a, d, d, fraction, Radius, Skin,
            new(0, 0, 64), new(128, 0, 64), new(0, 128, 64), distance, new(0, 0, distance));
    private static VolumeSweepResult SeparatingSweep(VolumeGeneration generation, CollisionVector a, CollisionVector d,
        VolumeQueryLimits limits, bool exhaustive = false)
    {
        var origin = generation.Selection.Minimum.Vertex(0, 0, 0);
        var position = new PlanetVector(origin.X + a.X, origin.Y + a.Y, origin.Z + a.Z);
        return VolumeCollision.Sweep(generation, new(position, position, Radius), d.Planet, limits, exhaustive: exhaustive);
    }
}

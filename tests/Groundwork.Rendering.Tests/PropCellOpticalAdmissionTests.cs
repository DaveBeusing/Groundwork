using System.Numerics;
using System.Reflection;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class PropCellOpticalAdmissionTests
{
    private static readonly PropCellKey First = new(0, 0, 0);
    private static readonly PropCellKey Second = new(1, 0, 0);
    private static readonly PropPublication Publication = new(new Guid("4601ac86-e628-46f1-8b7d-e458ce31618a"), 1, 1, 1);
    private static readonly PropPlacement Placement = new(1, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue);
    private static readonly BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestMethod]
    public void MissingPendingStagedAndAbandonedCellsNeverBecomeEmptyProofs()
    {
        var owner = Create();
        owner.Publish(Publication, [First]);
        Assert.IsFalse(Bounds(owner, default, out _));
        var before = Version(owner);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(First, 1, out var request));
        Assert.IsGreaterThan(before, Version(owner));
        Assert.IsFalse(Bounds(owner, default, out _));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, []));
        Assert.IsFalse(Bounds(owner, default, out _));
        Assert.IsTrue(owner.TryCancel(request));
        Assert.IsFalse(Bounds(owner, default, out _));
        Complete(owner, First, default, []);
        Assert.IsTrue(Bounds(owner, default, out var radius));
        Assert.AreEqual(0.0, radius);
    }

    [TestMethod]
    public void FinalEmptyReceiptsAreBoundedPreservedAndInvalidatedByActualOwnershipChanges()
    {
        var owner = Create();
        owner.Publish(Publication, [First, Second]);
        Complete(owner, First, default, []);
        Assert.IsFalse(Bounds(owner, default, out _));
        Complete(owner, Second, default, []);
        Assert.IsTrue(Bounds(owner, default, out _));
        owner.Publish(Publication with { CoverageGeneration = 2 }, [First, Second]);
        Assert.IsTrue(Bounds(owner, default, out _));
        owner.Publish(Publication with { CoverageGeneration = 3, TerrainRevision = 2 }, [First, Second], new HashSet<PropCellKey> { First });
        Assert.IsFalse(Bounds(owner, default, out _));
        Complete(owner, First, default, []);
        Assert.IsTrue(Bounds(owner, default, out _));
        Assert.IsTrue(owner.TryEvict(Second));
        Assert.IsFalse(Bounds(owner, default, out _));
        Complete(owner, Second, default, []);
        owner.Publish(Publication with { CoverageGeneration = 4, TerrainRevision = 3 }, [First, Second]);
        Assert.IsFalse(Bounds(owner, default, out _));
    }

    [TestMethod]
    public void EveryResidentBeyondRangeContributesAndClearanceTestsIndividualActors()
    {
        var owner = Create();
        owner.Publish(Publication, [First, Second]);
        Complete(owner, First, new(1000, 0, 0), [Placement]);
        Complete(owner, Second, new(50000, 0, 0), [Placement with { Translation = new(100, 0, 0) }]);
        Assert.IsTrue(Bounds(owner, default, out var radius));
        Assert.IsGreaterThan(50100.0, radius);
        // Camera lies inside the broad cell sphere but is far from each actual instance.
        Assert.IsTrue(Bounds(owner, new(1000, 0, 100), out _));
        Assert.IsFalse(Bounds(owner, new(1000, 0, 0), out _));
        Assert.IsFalse(Bounds(owner, new(50100, 0, 0), out _));
    }

    [TestMethod]
    public void NewRequestInvalidatesExistingVersionWithoutChangingExistingResidentData()
    {
        var owner = Create();
        owner.Publish(Publication, [First]);
        Complete(owner, First, new(1000, 0, 0), [Placement]);
        Assert.IsTrue(Bounds(owner, default, out _));
        var version = Version(owner);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(First, 1, out var request));
        Assert.IsGreaterThan(version, Version(owner));
        Assert.IsFalse(Bounds(owner, default, out _));
        Assert.IsTrue(owner.CompleteWorker(request));
        Assert.IsTrue(Bounds(owner, default, out _));
        Assert.IsGreaterThan(version, Version(owner));
    }

    [TestMethod]
    public void FloatingRotatedScaledActorAndInvalidClearanceFailClosed()
    {
        var owner = Create();
        owner.Publish(Publication, [First]);
        var rotation = Quaternion.CreateFromYawPitchRoll(0.7f, -1.3f, 2.2f);
        Complete(owner, First, new(9000000, -8000000, 7000000), [Placement with { Scale = 30, Orientation = rotation }]);
        Assert.IsTrue(Bounds(owner, default, out var radius));
        Assert.IsGreaterThan(Math.Sqrt(9000000d * 9000000 + 8000000d * 8000000 + 7000000d * 7000000), radius);
        Assert.IsFalse(Bounds(owner, new(9000000, -8000000, 7000000), out _));
        Assert.IsFalse(Bounds(owner, default, out _, double.NaN));
        Assert.IsFalse(Bounds(owner, default, out _, -1));
    }

    [TestMethod]
    public void VertexOperandExtentIncludesEveryFarActorAndIsZeroForCompletedEmpty()
    {
        var owner = Create();
        owner.Publish(Publication, [First]);
        Complete(owner, First, default, []);
        Assert.AreEqual(0.0, VertexExtent(owner, default));
        Complete(owner, First, new(50000, -70000, 90000), [Placement]);
        Assert.IsGreaterThan(90000.0, VertexExtent(owner, default));
        Assert.IsGreaterThan(50000.0, VertexExtent(owner, new(0, 0, 40000)));
    }

    [TestMethod]
    public void DormantTransparentDescriptorAllowsOpaqueResidentsButActualTransparentReplacementDenies()
    {
        var owner = Classified([new(1, 1, 2, 40, 10, 15), new(2, 2, 2, 40, 10, 15)], 1);
        owner.Publish(Publication, [First]);
        Complete(owner, First, new(50000, 0, 0), [Placement]);
        Assert.IsTrue(Bounds(owner, default, out _));
        var version = Version(owner);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(First, 1, out var request));
        Assert.IsGreaterThan(version, Version(owner));
        Assert.IsFalse(Bounds(owner, default, out _));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, new(50000, 0, 0), [Placement with { ModelIndex = 1 }]));
        Assert.IsFalse(Bounds(owner, default, out _));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        Assert.IsFalse(Bounds(owner, default, out _)); // Still denied beyond model range and any view.
        Complete(owner, First, new(50000, 0, 0), []);
        Assert.IsTrue(Bounds(owner, default, out _));
    }

    [TestMethod]
    public void PublicUnclassifiedRegistryAllowsOnlyAuthoritativelyCompletedEmptyCells()
    {
        var owner = new PropCellAdmission(new(2, 2, 2, 2, 2), 42, 1, [new(1, 1, 2, 40, 10, 15)]);
        owner.Publish(Publication, [First]);
        Assert.IsFalse(Bounds(owner, default, out _));
        Complete(owner, First, default, []);
        Assert.IsTrue(Bounds(owner, default, out var emptyRadius));
        Assert.AreEqual(0.0, emptyRadius);
        Complete(owner, First, new(50000, 0, 0), [Placement]);
        Assert.IsFalse(Bounds(owner, default, out _));
    }

    [TestMethod]
    public void FrozenRegistryModelCopyAndValidatedMaskCannotBeChangedByInputArrayMutation()
    {
        PropModel[] models = [new(1, 1, 2, 40, 10, 15), new(2, 2, 2, 40, 10, 15)];
        var owner = Classified(models, 1);
        models[0] = new(99, 99, 2000, 40, 10, 15);
        owner.Publish(Publication, [First]);
        Complete(owner, First, new(1000, 0, 0), [Placement]);
        Assert.IsTrue(Bounds(owner, default, out var radius));
        Assert.IsLessThan(1100.0, radius);
        Complete(owner, First, new(1000, 0, 0), [Placement with { ModelIndex = 1 }]);
        Assert.IsFalse(Bounds(owner, default, out _));
        var invalid = Assert.ThrowsExactly<TargetInvocationException>(() => Classified([new(1, 1, 2, 40, 10, 15)], 2));
        Assert.IsInstanceOfType<ArgumentOutOfRangeException>(invalid.InnerException);
    }
    [TestMethod]
    public void ClassificationUsesValidatedArrayIndexAndNeverSemanticUintModelKeyOrWrappedShift()
    {
        var owner = Classified([new(uint.MaxValue, uint.MaxValue, 2, 40, 10, 15), new(3, 4, 2, 40, 10, 15)], 1);
        owner.Publish(Publication, [First]);
        Complete(owner, First, new(1000, 0, 0), [Placement]);
        Assert.IsTrue(Bounds(owner, default, out _)); // Index zero, semantic key uint.MaxValue.
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(First, 1, out var request));
        Assert.AreEqual(PropCellResult.Invalid, owner.TryStage(request, new(1000, 0, 0), [Placement with { ModelIndex = 64 }]));
        Assert.AreEqual(PropCellResult.Invalid, owner.TryStage(request, new(1000, 0, 0), [Placement with { ModelIndex = -1 }]));
        Assert.IsFalse(Bounds(owner, default, out _));
        Assert.IsTrue(owner.CompleteWorker(request));
        Assert.IsTrue(Bounds(owner, default, out _));
        Complete(owner, First, new(1000, 0, 0), [Placement with { ModelIndex = 1 }]);
        Assert.IsFalse(Bounds(owner, default, out _)); // Index one remains unclassified regardless of semantic key.
    }
    [TestMethod]
    public void RefusalDetailFollowsActualDispositionAndClearsAfterCompletedEmpty()
    {
        var owner = Create();
        owner.Publish(Publication, [First]);
        AssertDiagnostic(owner, default, 1, false, "MissingCoveredDisposition");
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(First, 1, out var request));
        AssertDiagnostic(owner, default, 1, false, "PendingWork");
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, []));
        AssertDiagnostic(owner, default, 1, false, "PendingWork");
        Assert.IsTrue(owner.TryCancel(request));
        AssertDiagnostic(owner, default, 1, false, "MissingCoveredDisposition");
        Complete(owner, First, default, []);
        AssertDiagnostic(owner, default, 1, true, "None");
        AssertDiagnostic(owner, default, double.NaN, false, "InvalidState");
        AssertDiagnostic(owner, default, 1, true, "None");
    }

    [TestMethod]
    public void RefusalDetailSeparatesConservativeCameraBoundsFromUnclassifiedResidents()
    {
        var owner = Classified([new(1, 1, 2, 40, 10, 15), new(2, 2, 2, 40, 10, 15)], 1);
        owner.Publish(Publication, [First]);
        Complete(owner, First, new(1000, 0, 0), [Placement]);
        AssertDiagnostic(owner, new(1000, 0, 0), 0, false, "CameraBoundsOverlap", 1);
        AssertDiagnostic(owner, new(1000, 0, 100), 0, true, "None");
        Complete(owner, First, new(1000, 0, 0), [Placement with { ModelIndex = 1 }]);
        AssertDiagnostic(owner, default, 0, false, "UnclassifiedModel");
    }

    [TestMethod]
    public void OverlapReportsFirstRegisteredModelKeyAndClearsOnOtherOutcomes()
    {
        var owner = Classified([new(uint.MaxValue, 1, 2, 40, 10, 15), new(17, 2, 2, 40, 10, 15)], 3);
        owner.Publish(Publication, [First]);
        Complete(owner, First, new(1000, 0, 0),
            [Placement, Placement with { Ordinal = 2, ModelIndex = 1 }]);
        AssertDiagnostic(owner, new(1000, 0, 0), 0, false, "CameraBoundsOverlap", uint.MaxValue);
        AssertDiagnostic(owner, default, 0, true, "None");
        AssertDiagnostic(owner, new(double.NaN, 0, 0), 0, false, "InvalidState");
        AssertDiagnostic(owner, default, double.PositiveInfinity, false, "InvalidState");
        Complete(owner, First, default, [Placement with { ModelIndex = 1 }]);
        AssertDiagnostic(owner, default, 0, false, "CameraBoundsOverlap", 17);
        Complete(owner, First, default, []);
        AssertDiagnostic(owner, default, 0, true, "None");
    }

    private static void AssertDiagnostic(PropCellAdmission owner, PropPoint camera, double clearance,
        bool expected, string reason, uint overlapModel = 0)
    {
        var beforeVersion = Version(owner);
        var beforeUsage = owner.Usage;
        object?[] arguments = [camera, clearance, 0d, 0d, null, uint.MaxValue];
        var actualDiagnosticDecision = (bool)typeof(PropCellAdmission).GetMethods(Internal)
            .Single(method => method.Name == "TryGetOpticalOpaqueBoundsDiagnostic" && method.GetParameters().Length == 6)
            .Invoke(owner, arguments)!;
        Assert.AreEqual(overlapModel, (uint)arguments[5]!);
        Assert.AreEqual(expected, actualDiagnosticDecision);
        Assert.AreEqual(reason, arguments[4]!.ToString());
        Assert.AreEqual(beforeVersion, Version(owner), "Observing refusal never mutates admission version.");
        Assert.AreEqual(beforeUsage, owner.Usage, "Observing refusal never changes quotas or disposition.");
        var expectedOriginalDecision = Bounds(owner, camera, out var expectedOriginalRadius, clearance);
        var actualDiagnosticRadius = (double)arguments[2]!;
        Assert.AreEqual(expectedOriginalDecision, actualDiagnosticDecision, "Original API retains exactly the same decision.");
        Assert.AreEqual(expectedOriginalRadius, actualDiagnosticRadius);
    }

    private static double VertexExtent(PropCellAdmission owner, PropPoint camera)
    {
        object?[] arguments = [camera, 1d, 0d, 0d];
        var method = typeof(PropCellAdmission).GetMethod("TryGetOpticalOpaqueBounds", Internal, null,
            [typeof(PropPoint), typeof(double), typeof(double).MakeByRefType(), typeof(double).MakeByRefType()], null)!;
        Assert.IsTrue((bool)method.Invoke(owner, arguments)!);
        return (double)arguments[3]!;
    }
    private static PropCellAdmission Create() => Classified([new(1, 1, 2, 40, 10, 15)], 1);
    private static PropCellAdmission Classified(PropModel[] models, ulong opaqueMask) =>
        (PropCellAdmission)Activator.CreateInstance(typeof(PropCellAdmission), Internal, null,
            [new PropCellLimits(2, 2, 2, 2, 4), 42UL, 1U, models, opaqueMask], null)!;
    private static ulong Version(PropCellAdmission owner) => (ulong)typeof(PropCellAdmission).GetProperty("OpticalVersion", Internal)!.GetValue(owner)!;
    private static bool Bounds(PropCellAdmission owner, PropPoint camera, out double radius, double clearance = 1)
    {
        object?[] arguments = [camera, clearance, 0d];
        var result = (bool)typeof(PropCellAdmission).GetMethod("TryGetOpticalOpaqueBounds", Internal, null,
            [typeof(PropPoint), typeof(double), typeof(double).MakeByRefType()], null)!.Invoke(owner, arguments)!;
        radius = (double)arguments[2]!;
        return result;
    }
    private static void Complete(PropCellAdmission owner, PropCellKey key, PropPoint origin, PropPlacement[] placements)
    {
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, Math.Max(1, placements.Length), out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, origin, placements));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
    }
}

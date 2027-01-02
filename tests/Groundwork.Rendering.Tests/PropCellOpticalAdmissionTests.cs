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

    [TestMethod]
    public void ObservationCopiesFirstActualInstancePackedDataAndExistingBoundOperands()
    {
        PropModel[] models = [new(uint.MaxValue, 9, 2, 40, 10, 15), new(17, 7, 3, 40, 10, 15)];
        var owner = Classified(models, 3);
        var origin = new PropPoint(1000, 20, 30);
        var camera = new PropPoint(1003, 23, 30);
        var first = Placement with { ModelIndex = 1, Translation = new(3, 4, 0), Scale = 2,
            Orientation = Quaternion.CreateFromYawPitchRoll(0.7f, -0.3f, 0.2f), Tint = 0x12345678 };
        owner.Publish(Publication, [First]);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(First, 2, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, origin,
            [first, first with { Ordinal = 2, ModelIndex = 0, Tint = 0x87654321 }]));
        var packed = new PropInstanceData[2];
        Assert.AreEqual(PropCellResult.Accepted, owner.CopyStaged(request, packed, out var count, out var stagedOrigin));
        Assert.AreEqual(2, count);
        Assert.AreEqual(origin, stagedOrigin);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        object?[] arguments = [camera, 0.25d, 0d, 0d, null, 0U, default(PropOpticalOverlapObservation)];
        var version = Version(owner);
        var usage = owner.Usage;
        Assert.IsFalse((bool)typeof(PropCellAdmission).GetMethods(Internal)
            .Single(method => method.Name == "TryGetOpticalOpaqueBoundsDiagnostic" && method.GetParameters().Length == 7)
            .Invoke(owner, arguments)!);
        var observation = (PropOpticalOverlapObservation)arguments[6]!;
        Assert.IsTrue(observation.Available);
        Assert.AreEqual(new PropInstanceId(42, 1, First, first.Ordinal), observation.InstanceId);
        Assert.AreEqual(1, observation.ModelIndex);
        Assert.AreEqual(models[1], observation.Model);
        Assert.AreEqual(packed[0], observation.InstanceData, "All original packed bits, including quaternion and slot, must be copied.");
        Assert.AreNotEqual(packed[1], observation.InstanceData);
        Assert.AreEqual(origin, observation.CellOrigin);
        Assert.AreEqual(camera, observation.Camera);
        Assert.IsNull(observation.PreciseSceneOrigin);
        Assert.AreEqual(Publication, observation.Publication);
        Assert.AreEqual(version, observation.OpticalVersion);
        Assert.AreEqual(6d, observation.ScaledModelRadius);
        Assert.AreEqual(Math.BitIncrement(24d), observation.FourRRadius);
        Assert.AreEqual(observation.FourRRadius, observation.GeometricRadius);
        var guard = Math.ScaleB(3d + 3 + 0 + 3 + 4 + 0 + observation.FourRRadius + 1, -16);
        Assert.AreEqual(guard, observation.Guard);
        Assert.AreEqual(Math.BitIncrement(observation.GeometricRadius + guard), observation.InflatedRadius);
        Assert.AreEqual(0.25d, observation.ClearanceRadius);
        Assert.AreEqual(1d, observation.Distance);
        Assert.AreEqual(version, Version(owner));
        Assert.AreEqual(usage, owner.Usage);
    }

    private static void AssertDiagnostic(PropCellAdmission owner, PropPoint camera, double clearance,
        bool expected, string reason, uint overlapModel = 0)
    {
        var beforeVersion = Version(owner);
        var beforeUsage = owner.Usage;
        object?[] arguments = [camera, clearance, 0d, 0d, null, uint.MaxValue];
        var legacyDiagnosticDecision = (bool)typeof(PropCellAdmission).GetMethods(Internal)
            .Single(method => method.Name == "TryGetOpticalOpaqueBoundsDiagnostic" && method.GetParameters().Length == 6)
            .Invoke(owner, arguments)!;
        Assert.AreEqual(overlapModel, (uint)arguments[5]!);
        object?[] observedArguments = [camera, clearance, 0d, 0d, null, 0U, default(PropOpticalOverlapObservation)];
        var observedDecision = (bool)typeof(PropCellAdmission).GetMethods(Internal)
            .Single(method => method.Name == "TryGetOpticalOpaqueBoundsDiagnostic" && method.GetParameters().Length == 7)
            .Invoke(owner, observedArguments)!;
        Assert.AreEqual(legacyDiagnosticDecision, observedDecision);
        Assert.AreEqual(arguments[2], observedArguments[2]);
        Assert.AreEqual(arguments[3], observedArguments[3]);
        Assert.AreEqual(arguments[4], observedArguments[4]);
        Assert.AreEqual(arguments[5], observedArguments[5]);
        var observation = (PropOpticalOverlapObservation)observedArguments[6]!;
        Assert.AreEqual(overlapModel != 0, observation.Available);
        if (overlapModel == 0) Assert.AreEqual(default, observation);
        object?[] legacyArguments = [camera, clearance, 0d, 0d, null];
        Assert.AreEqual(legacyDiagnosticDecision, (bool)typeof(PropCellAdmission).GetMethods(Internal)
            .Single(method => method.Name == "TryGetOpticalOpaqueBoundsDiagnostic" && method.GetParameters().Length == 5)
            .Invoke(owner, legacyArguments)!);
        Assert.AreEqual(arguments[2], legacyArguments[2]);
        Assert.AreEqual(arguments[3], legacyArguments[3]);
        Assert.AreEqual(expected, legacyDiagnosticDecision);
        Assert.AreEqual(reason, arguments[4]!.ToString());
        Assert.AreEqual(beforeVersion, Version(owner), "Observing refusal never mutates admission version.");
        Assert.AreEqual(beforeUsage, owner.Usage, "Observing refusal never changes quotas or disposition.");
        var expectedOriginalDecision = Bounds(owner, camera, out var expectedOriginalRadius, clearance);
        var actualDiagnosticRadius = (double)arguments[2]!;
        Assert.AreEqual(expectedOriginalDecision, legacyDiagnosticDecision, "Original API retains exactly the same decision.");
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
            [new PropCellLimits(2, 2, 2, 2, 4), 42UL, 1U, models, new PropModelSet(opaqueMask, 0)], null)!;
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

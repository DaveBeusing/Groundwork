namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class DirectRetentionValidationTests
{
    private static readonly Guid SessionIdentity = new("7e4c04fa-105a-4882-9c4a-81eb243d02b1");
    private static readonly Guid OtherSessionIdentity = new("1292d82b-52f5-45eb-88e8-b0681c2038d1");
    private const D3D12DirectSkyVariants Mixed = D3D12DirectSkyVariants.Base | D3D12DirectSkyVariants.Sunlit;

    [TestMethod]
    [DataRow(D3D12DirectSkyVariants.Base, false, false)]
    [DataRow(D3D12DirectSkyVariants.Base, false, true)]
    [DataRow(D3D12DirectSkyVariants.Sunlit, false, false)]
    [DataRow(D3D12DirectSkyVariants.Sunlit, false, true)]
    [DataRow(Mixed, true, false)]
    [DataRow(Mixed, true, true)]
    [DataRow(Mixed, false, false)]
    [DataRow(Mixed, false, true)]
    public void ActiveHandoffAcceptsOnlyTheExactTypedPreparedInventory(
        D3D12DirectSkyVariants variants, bool sharedRoot, bool queue)
    {
        var snapshot = Snapshot(variants, sharedRoot, queue);
        var report = Report(snapshot);
        Assert.IsTrue(Validate(report));
        Assert.IsFalse(Validate(report, D3D12RetentionPhase.SessionEnded));
        // Identity, kind and roles matter, while inventory ordering does not.
        Assert.IsTrue(Validate(report with
        {
            DirectRetention = snapshot with { ObservedObjects = snapshot.ObservedObjects.Reverse().ToArray() },
        }));
    }

    [TestMethod]
    public void SessionEndedRequiresAnEmptyInventoryForTheSameKnownSession()
    {
        var ended = Snapshot(D3D12DirectSkyVariants.None) with { SessionActive = false };
        var report = Report(ended);
        Assert.IsTrue(Validate(report, D3D12RetentionPhase.SessionEnded));
        Assert.IsFalse(Validate(report));
        Assert.IsFalse(D3D12DirectRetentionValidation.IsValid(report, D3D12RetentionPhase.SessionEnded, OtherSessionIdentity));
        Assert.IsFalse(D3D12DirectRetentionValidation.IsValid(report, D3D12RetentionPhase.SessionEnded, Guid.Empty));
        Assert.IsFalse(Validate(report with { DirectRetention = ended with { SessionIdentity = Guid.Empty } },
            D3D12RetentionPhase.SessionEnded));
        Assert.IsFalse(Validate(report with { DirectRetention = ended with { SessionActive = true } },
            D3D12RetentionPhase.SessionEnded));
        Assert.IsFalse(Validate(report with { DirectRetention = ended with { PreparedVariants = D3D12DirectSkyVariants.Base } },
            D3D12RetentionPhase.SessionEnded));
        var retained = Snapshot(Mixed, sharedRoot: true, queue: true) with { SessionActive = false };
        Assert.IsFalse(Validate(Report(retained), D3D12RetentionPhase.SessionEnded));
        Assert.IsFalse(Validate(report with { DirectRetention = null }, D3D12RetentionPhase.SessionEnded));
        Assert.IsFalse(Validate(report with { LiveChildObjects = 1 }, D3D12RetentionPhase.SessionEnded));
        Assert.IsFalse(Validate(report with { RetainedSessionPreviewObjects = 1 }, D3D12RetentionPhase.SessionEnded));
        Assert.IsFalse(Validate(report with { RetainedSessionQueue = true }, D3D12RetentionPhase.SessionEnded));
    }

    [TestMethod]
    [DataRow("zero-identity")]
    [DataRow("duplicate-identity")]
    [DataRow("duplicate-role")]
    [DataRow("unknown-kind")]
    [DataRow("unknown-role")]
    [DataRow("empty-role")]
    [DataRow("wrong-root-kind")]
    [DataRow("wrong-pipeline-kind")]
    [DataRow("root-and-pipeline-role")]
    [DataRow("wrong-queue-kind")]
    [DataRow("duplicate-queue-role")]
    [DataRow("missing-pipeline")]
    [DataRow("missing-root")]
    [DataRow("unprepared-sunlit")]
    public void MatchingInventoriesCannotAuthorizeInvalidRolesKindsOrIdentities(string scenario)
    {
        var snapshot = Snapshot(D3D12DirectSkyVariants.Base);
        var objects = snapshot.ExpectedObjects.ToArray();
        var invalid = scenario switch
        {
            "zero-identity" => new[] { objects[0] with { Identity = 0 }, objects[1] },
            "duplicate-identity" => [objects[0], objects[1] with { Identity = objects[0].Identity }],
            "duplicate-role" => [.. objects, objects[0] with { Identity = 70 }],
            "unknown-kind" => [objects[0] with { Kind = (D3D12RetainedObjectKind)91 }, objects[1]],
            "unknown-role" => [objects[0] with { Roles = (D3D12DirectRetentionRole)32 }, objects[1]],
            "empty-role" => [objects[0] with { Roles = D3D12DirectRetentionRole.None }, objects[1]],
            "wrong-root-kind" => [objects[0] with { Kind = D3D12RetainedObjectKind.GraphicsPipeline }, objects[1]],
            "wrong-pipeline-kind" => [objects[0], objects[1] with { Kind = D3D12RetainedObjectKind.RootSignature }],
            "root-and-pipeline-role" => [objects[0] with
                { Roles = D3D12DirectRetentionRole.BaseRoot | D3D12DirectRetentionRole.BasePipeline }],
            "wrong-queue-kind" => [.. objects, new(5, D3D12RetainedObjectKind.GraphicsPipeline, D3D12DirectRetentionRole.SessionQueue)],
            "duplicate-queue-role" => [.. objects,
                new(5, D3D12RetainedObjectKind.CommandQueue, D3D12DirectRetentionRole.SessionQueue),
                new(6, D3D12RetainedObjectKind.CommandQueue, D3D12DirectRetentionRole.SessionQueue)],
            "missing-pipeline" => [objects[0]],
            "missing-root" => [objects[1]],
            "unprepared-sunlit" => [.. objects,
                new(3, D3D12RetainedObjectKind.RootSignature, D3D12DirectRetentionRole.SunlitRoot),
                new(4, D3D12RetainedObjectKind.GraphicsPipeline, D3D12DirectRetentionRole.SunlitPipeline)],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        Assert.IsFalse(Validate(Report(snapshot with { ExpectedObjects = invalid, ObservedObjects = invalid })), scenario);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DifferentShadersCannotShareAnInventoriedPipelineIdentity(bool combinedRole)
    {
        var snapshot = Snapshot(Mixed, sharedRoot: true);
        var objects = snapshot.ExpectedObjects.ToArray();
        D3D12RetainedDirectObject[] invalid = combinedRole
            ? [objects[0], objects[1] with
                { Roles = D3D12DirectRetentionRole.BasePipeline | D3D12DirectRetentionRole.SunlitPipeline }]
            : [objects[0], objects[1], objects[2] with { Identity = objects[1].Identity }];
        Assert.IsFalse(Validate(Report(snapshot with { ExpectedObjects = invalid, ObservedObjects = invalid })));
    }

    [TestMethod]
    public void SharedRootRolesMustDescribeOneActualObject()
    {
        var snapshot = Snapshot(Mixed, sharedRoot: false);
        var invalid = snapshot.ExpectedObjects.ToArray();
        invalid[2] = invalid[2] with { Identity = invalid[0].Identity };
        Assert.IsFalse(Validate(Report(snapshot with { ExpectedObjects = invalid, ObservedObjects = invalid })));
    }

    [TestMethod]
    [DataRow("missing-observation")]
    [DataRow("extra-queue")]
    [DataRow("different-identity")]
    public void ObservationsMustEqualTheWholeExpectedSetEvenWhenCountersMatch(string scenario)
    {
        var snapshot = Snapshot(D3D12DirectSkyVariants.Base);
        var objects = snapshot.ObservedObjects.ToArray();
        var observed = scenario switch
        {
            "missing-observation" => new[] { objects[0] },
            "extra-queue" => [.. objects, new(5, D3D12RetainedObjectKind.CommandQueue, D3D12DirectRetentionRole.SessionQueue)],
            "different-identity" => [objects[0] with { Identity = 90 }, objects[1]],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        // Report() derives the raw/preview/queue counters from the invalid
        // observations, preventing a mere scalar mismatch from proving rejection.
        Assert.IsFalse(Validate(Report(snapshot with { ObservedObjects = observed })), scenario);
    }

    [TestMethod]
    [DataRow("missing-snapshot")]
    [DataRow("incomplete")]
    [DataRow("not-direct-only")]
    [DataRow("empty-session-identity")]
    [DataRow("inactive-session")]
    [DataRow("unknown-variants")]
    [DataRow("negative-variants")]
    [DataRow("null-expected")]
    [DataRow("null-observed")]
    [DataRow("oversized-expected")]
    [DataRow("oversized-observed")]
    public void MissingUnknownOrUnboundedMetadataFailsClosed(string scenario)
    {
        var snapshot = Snapshot(D3D12DirectSkyVariants.Base);
        var report = Report(snapshot);
        var oversized = Enumerable.Range(1, 6).Select(id =>
            new D3D12RetainedDirectObject((ulong)id, D3D12RetainedObjectKind.RootSignature,
                D3D12DirectRetentionRole.BaseRoot)).ToArray();
        var invalid = scenario switch
        {
            "missing-snapshot" => null,
            "incomplete" => snapshot with { Complete = false },
            "not-direct-only" => snapshot with { DirectOnly = false },
            "empty-session-identity" => snapshot with { SessionIdentity = Guid.Empty },
            "inactive-session" => snapshot with { SessionActive = false },
            "unknown-variants" => snapshot with { PreparedVariants = (D3D12DirectSkyVariants)4 },
            "negative-variants" => snapshot with { PreparedVariants = (D3D12DirectSkyVariants)(-1) },
            "null-expected" => snapshot with { ExpectedObjects = null! },
            "null-observed" => snapshot with { ObservedObjects = null! },
            "oversized-expected" => snapshot with { ExpectedObjects = oversized },
            "oversized-observed" => snapshot with { ObservedObjects = oversized },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        Assert.IsFalse(Validate(report with { DirectRetention = invalid }), scenario);
    }

    [TestMethod]
    public void ValidMetadataFromAnotherSessionOrUnknownPhaseCannotBeReused()
    {
        var report = Report(Snapshot(Mixed, sharedRoot: true));
        Assert.IsFalse(D3D12DirectRetentionValidation.IsValid(report, D3D12RetentionPhase.ActiveSessionHandoff, OtherSessionIdentity));
        Assert.IsFalse(D3D12DirectRetentionValidation.IsValid(report, D3D12RetentionPhase.ActiveSessionHandoff, Guid.Empty));
        Assert.IsFalse(Validate(report, (D3D12RetentionPhase)91));
        Assert.IsFalse(Validate(null));
    }

    [TestMethod]
    [DataRow("error")]
    [DataRow("corruption")]
    [DataRow("discarded")]
    [DataRow("failed-hresult")]
    [DataRow("missing-hresult")]
    [DataRow("missing-raw-count")]
    [DataRow("negative-raw-count")]
    [DataRow("extra-raw-child")]
    [DataRow("wrong-preview-count")]
    [DataRow("negative-preview-count")]
    [DataRow("invented-queue")]
    public void InvalidNativeEvidenceAndUnidentifiedChildrenCannotPass(string scenario)
    {
        var report = Report(Snapshot(D3D12DirectSkyVariants.Base));
        var invalid = scenario switch
        {
            "error" => report with { Errors = 1 },
            "corruption" => report with { Corruption = 1 },
            "discarded" => report with { Discarded = 1 },
            "failed-hresult" => report with { LiveObjectReportResult = unchecked((int)0x80004005) },
            "missing-hresult" => report with { LiveObjectReportResult = null },
            "missing-raw-count" => report with { LiveChildObjects = null },
            "negative-raw-count" => report with { LiveChildObjects = -1 },
            "extra-raw-child" => report with { LiveChildObjects = report.LiveChildObjects + 1 },
            "wrong-preview-count" => report with { RetainedSessionPreviewObjects = 1 },
            "negative-preview-count" => report with { RetainedSessionPreviewObjects = -1 },
            "invented-queue" => report with { RetainedSessionQueue = true },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        Assert.IsFalse(Validate(invalid), scenario);
    }

    [TestMethod]
    public void AnObservedQueueCannotBeHiddenByTheBooleanOrPreviewCounter()
    {
        var report = Report(Snapshot(D3D12DirectSkyVariants.Sunlit, queue: true));
        Assert.IsTrue(Validate(report));
        Assert.IsFalse(Validate(report with { RetainedSessionQueue = false }));
        Assert.IsFalse(Validate(report with { RetainedSessionPreviewObjects = 3 }));
    }

    private static bool Validate(D3D12DebugMessages? report,
        D3D12RetentionPhase phase = D3D12RetentionPhase.ActiveSessionHandoff) =>
        D3D12DirectRetentionValidation.IsValid(report, phase, SessionIdentity);

    private static D3D12DebugMessages Report(D3D12DirectRetentionSnapshot snapshot) =>
        new(0, 0, 0, 0, 0, snapshot.ObservedObjects.Count)
        {
            DirectRetention = snapshot,
            RetainedSessionPreviewObjects = snapshot.ObservedObjects.Count(item => item.Kind != D3D12RetainedObjectKind.CommandQueue),
            RetainedSessionQueue = snapshot.ObservedObjects.Any(item => item.Kind == D3D12RetainedObjectKind.CommandQueue),
        };

    private static D3D12DirectRetentionSnapshot Snapshot(D3D12DirectSkyVariants variants,
        bool sharedRoot = false, bool queue = false)
    {
        List<D3D12RetainedDirectObject> objects = [];
        if ((variants & D3D12DirectSkyVariants.Base) != 0)
        {
            var roles = D3D12DirectRetentionRole.BaseRoot;
            if (sharedRoot && (variants & D3D12DirectSkyVariants.Sunlit) != 0)
                roles |= D3D12DirectRetentionRole.SunlitRoot;
            objects.Add(new(1, D3D12RetainedObjectKind.RootSignature, roles));
            objects.Add(new(2, D3D12RetainedObjectKind.GraphicsPipeline, D3D12DirectRetentionRole.BasePipeline));
        }
        if ((variants & D3D12DirectSkyVariants.Sunlit) != 0)
        {
            if (!sharedRoot || (variants & D3D12DirectSkyVariants.Base) == 0)
                objects.Add(new(3, D3D12RetainedObjectKind.RootSignature, D3D12DirectRetentionRole.SunlitRoot));
            objects.Add(new(4, D3D12RetainedObjectKind.GraphicsPipeline, D3D12DirectRetentionRole.SunlitPipeline));
        }
        if (queue)
            objects.Add(new(5, D3D12RetainedObjectKind.CommandQueue, D3D12DirectRetentionRole.SessionQueue));
        return new(SessionIdentity, true, variants, true, true, objects.ToArray(), objects.ToArray());
    }
}

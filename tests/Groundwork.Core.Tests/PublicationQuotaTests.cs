namespace Groundwork.Core.Tests;

[TestClass]
public sealed class PublicationQuotaTests
{
    // Generous reservation inputs, not an estimate of required storage bytes.
    // RequiredBackingBytes/layout-specific boundary tests belong to the runtime owner.
    private const long Backing = 1L << 40;

    [TestMethod]
    public void PositionalResourceQuotaRemainsLegacyOnlyAndReleasesExactlyOnce()
    {
        var quota = Legacy();
        Assert.AreEqual(default(PublicationQuota), quota.Publication);
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(2, quota));
        var reservation = budget.TryReserveRuntime(quota);
        Assert.IsNotNull(reservation);
        Assert.IsNull(budget.TryReserveRuntime(quota));
        reservation.Dispose();
        reservation.Dispose();
        using var replacement = budget.TryReserveRuntime(quota);
        Assert.IsNotNull(replacement);
        Assert.IsNull(budget.TryReserveRuntime(quota));
    }

    [TestMethod]
    public void DisabledParentRejectsEnabledChildWithoutSpendingLegacyCapacity()
    {
        var quota = Legacy();
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(2, quota));
        Assert.IsNull(budget.TryReserveRuntime(Enabled(quota)));
        using var legacy = budget.TryReserveRuntime(quota);
        Assert.IsNotNull(legacy);
    }

    [TestMethod]
    public void EnabledParentStillAdmitsExplicitLegacyChild()
    {
        // The parent also carries receipts for legacy worlds; those do not require
        // optional publication candidate storage in this aggregate reservation.
        var parent = Legacy(4) with { Publication = new PublicationQuota(1, 64, 16, Backing) };
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(4, parent));
        using var legacy = budget.TryReserveRuntime(Legacy());
        using var enabled = budget.TryReserveRuntime(Enabled(Legacy()));
        Assert.IsNotNull(legacy);
        Assert.IsNotNull(enabled);
    }

    [TestMethod]
    [DataRow(0, 64, 16, Backing)]
    [DataRow(1, 0, 16, Backing)]
    [DataRow(1, 64, 0, Backing)]
    [DataRow(1, 64, 16, 0L)]
    [DataRow(-1, 64, 16, Backing)]
    [DataRow(1, -1, 16, Backing)]
    [DataRow(1, 64, -1, Backing)]
    [DataRow(1, 64, 16, -1L)]
    [DataRow(1, 257, 16, Backing)]
    public void IncompleteOrUnsupportedProfileFailsAtBothAdmissionBoundaries(
        int participants, int payloadBytes, int candidates, long backingBytes)
    {
        var invalid = Legacy() with
        {
            Publication = new PublicationQuota(participants, payloadBytes, candidates, backingBytes)
        };
        Assert.ThrowsExactly<ArgumentException>(() =>
            new ProcessResourceBudget(new ProcessResourceLimits(1, invalid)));
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(4, Enabled(Legacy(4))));
        Assert.ThrowsExactly<ArgumentException>(() => budget.TryReserveRuntime(invalid));
        using var valid = budget.TryReserveRuntime(Enabled(Legacy()));
        Assert.IsNotNull(valid);
    }

    [TestMethod]
    public void AggregateCapsDoNotRequireCombinedWorldArraysOrNonlinearMapSizing()
    {
        // C=32 and C=1 are independent child shapes. H(33) would round to 128,
        // while H(32)+H(1) is 66; no combined backing exists at this boundary.
        // These byte counts are aggregate credits, not storage-layout estimates.
        var parent = Legacy(4) with { Publication = new PublicationQuota(2, 64, 33, 33) };
        var firstChild = Legacy() with { Publication = new PublicationQuota(1, 64, 32, 32) };
        var secondChild = Legacy() with
        {
            Jobs = Legacy().Jobs with { ReceiptRecords = 1 },
            Publication = new PublicationQuota(1, 64, 1, 1)
        };
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(4, parent));
        using (var first = budget.TryReserveRuntime(firstChild))
        using (var second = budget.TryReserveRuntime(secondChild))
        {
            Assert.IsNotNull(first);
            Assert.IsNotNull(second);
            Assert.IsNull(budget.TryReserveRuntime(secondChild));
        }
        using var replacement = budget.TryReserveRuntime(parent);
        Assert.IsNotNull(replacement);
    }

    [TestMethod]
    [DataRow("participants")]
    [DataRow("candidates")]
    [DataRow("backing")]
    public void SiblingsShareEveryPublicationCapacityAndReleaseRestoresIt(string dimension)
    {
        var publication = new PublicationQuota(8, 64, 128, 4 * Backing);
        publication = dimension switch
        {
            "participants" => publication with { Participants = 2 },
            "candidates" => publication with { CandidateBatches = 64 },
            "backing" => publication with { BackingBytes = 2 * Backing },
            _ => throw new InvalidOperationException()
        };
        var parent = Legacy(4) with { Publication = publication };
        var child = Legacy() with { Publication = new PublicationQuota(1, 64, 32, Backing) };
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(5, parent));
        var first = budget.TryReserveRuntime(child);
        var second = budget.TryReserveRuntime(child);
        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
        Assert.IsNull(budget.TryReserveRuntime(child));
        first.Dispose();
        using (var replacement = budget.TryReserveRuntime(child))
        {
            Assert.IsNotNull(replacement);
            Assert.IsNull(budget.TryReserveRuntime(child));
        }
        second.Dispose();
        // Failed admissions and disposed reservations leave no hidden charge.
        using var wholeParent = budget.TryReserveRuntime(parent);
        Assert.IsNotNull(wholeParent);
    }

    [TestMethod]
    public void PayloadIsAParentShapeBoundAndIsNotSummedAcrossSiblings()
    {
        var parent = Legacy(4) with { Publication = new PublicationQuota(4, 64, 64, 4 * Backing) };
        var child = Enabled(Legacy());
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(4, parent));
        Assert.IsNull(budget.TryReserveRuntime(child with
        {
            Publication = child.Publication with { MaximumPayloadBytes = 65 }
        }));
        using var first = budget.TryReserveRuntime(child);
        using var second = budget.TryReserveRuntime(child);
        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
    }

    [TestMethod]
    public void BackingAtLongLimitCannotWrapOrPartiallyChargeAFailedSibling()
    {
        var parent = Legacy(4) with { Publication = new PublicationQuota(4, 64, 64, long.MaxValue) };
        var child = Enabled(Legacy());
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(4, parent));
        using var first = budget.TryReserveRuntime(child with
        {
            Publication = child.Publication with { BackingBytes = long.MaxValue - 2 * Backing }
        });
        Assert.IsNotNull(first);
        // Sum would exceed Int64.MaxValue. Refuse before changing any dimension.
        Assert.IsNull(budget.TryReserveRuntime(child with
        {
            Publication = child.Publication with { BackingBytes = 3 * Backing }
        }));
        using var exactRemainder = budget.TryReserveRuntime(child with
        {
            Publication = child.Publication with { BackingBytes = 2 * Backing }
        });
        Assert.IsNotNull(exactRemainder);
    }

    [TestMethod]
    public void NewProfileDoesNotMakeAnyOriginalAggregateDimensionOptional()
    {
        var valid = Enabled(Legacy());
        ResourceQuota[] invalid =
        [
            valid with { Worlds = 0 },
            valid with { OutstandingOperations = 0 },
            valid with { Jobs = valid.Jobs with { Jobs = 0 } },
            valid with { Jobs = valid.Jobs with { Workers = 0 } },
            valid with { Jobs = valid.Jobs with { DependencyEdges = 0 } },
            valid with { Jobs = valid.Jobs with { RetentionHandles = 0 } },
            valid with { Jobs = valid.Jobs with { BorrowedLeases = 0 } },
            valid with { Jobs = valid.Jobs with { DeferredBatches = 0 } },
            valid with { Jobs = valid.Jobs with { ReceiptRecords = 0 } },
            valid with { Jobs = valid.Jobs with { DescriptorBytes = 0 } },
            valid with { Jobs = valid.Jobs with { SnapshotBytes = 0 } },
            valid with { Jobs = valid.Jobs with { ResultBytes = 0 } },
            valid with { Diagnostics = valid.Diagnostics with { NormalRecords = 0 } },
            valid with { Diagnostics = valid.Diagnostics with { NormalBytes = 0 } },
            valid with { Diagnostics = valid.Diagnostics with { EmergencyRecords = 0 } },
            valid with { Diagnostics = valid.Diagnostics with { EmergencyBytes = 0 } },
            valid with { Diagnostics = valid.Diagnostics with { RequiredEvidenceRecords = 0 } }
        ];
        foreach (var quota in invalid)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                new ProcessResourceBudget(new ProcessResourceLimits(1, quota)));
        }
    }

    private static ResourceQuota Enabled(ResourceQuota quota) => quota with
    {
        Publication = new PublicationQuota(1, 64, quota.Jobs.ReceiptRecords, Backing)
    };

    private static ResourceQuota Legacy(int scale = 1) => new(
        scale, 16 * scale,
        new JobQuota(8 * scale, 4 * scale, 16 * scale, 16 * scale,
            4 * scale, 8 * scale, 16 * scale, 65536L * scale, 65536L * scale, 65536L * scale),
        new DiagnosticQuota(scale, 16384L * scale, 12 * scale, 32768L * scale,
            4 * scale, 4, 64, 1024));
}

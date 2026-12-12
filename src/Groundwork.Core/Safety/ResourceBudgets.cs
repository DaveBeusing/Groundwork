using System.Runtime.CompilerServices;

namespace Groundwork.Core;

public readonly record struct RuntimeTimingLimits(
    TimeSpan Shutdown, TimeSpan BorrowedDrain, TimeSpan SupervisorResponse);

public readonly record struct DiagnosticQuota(
    int NormalRecords, long NormalBytes,
    int EmergencyRecords, long EmergencyBytes,
    int RequiredEvidenceRecords, int MaxTargetsPerRecord,
    int MaxTextCharsPerRecord, int MaxPayloadBytesPerRecord);

public readonly record struct JobQuota(
    int Jobs, int Workers, int DependencyEdges, int RetentionHandles,
    int BorrowedLeases, int DeferredBatches, int ReceiptRecords,
    long DescriptorBytes, long SnapshotBytes, long ResultBytes);

public readonly record struct ResourceQuota(
    int Worlds, int OutstandingOperations, JobQuota Jobs, DiagnosticQuota Diagnostics)
{
    public PublicationQuota Publication { get; init; }
}

public readonly record struct ProcessResourceLimits(int Runtimes, ResourceQuota Resources);

public sealed class ProcessResourceBudget
{
    private readonly Lock _gate = new();
    private readonly ProcessResourceLimits _limits;
    private readonly ResourceQuotaUsage _usage;
    private int _runtimes;

    public ProcessResourceBudget(ProcessResourceLimits limits)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.Runtimes);
        ResourceQuotaUsage.Validate(limits.Resources);
        _limits = limits;
        _usage = new(limits.Resources);
    }

    public ProcessRuntimeReservation? TryReserveRuntime(ResourceQuota quota)
    {
        ResourceQuotaUsage.Validate(quota);
        lock (_gate)
        {
            if (_runtimes == _limits.Runtimes || !_usage.TryCharge(quota))
            {
                return null;
            }

            try
            {
                var reservation = new ProcessRuntimeReservation(this, quota);
                _runtimes++;
                return reservation;
            }
            catch
            {
                _usage.Release(quota);
                throw;
            }
        }
    }

    internal void Release(ResourceQuota quota)
    {
        lock (_gate)
        {
            _usage.Release(quota);
            _runtimes--;
        }
    }
}

public sealed class ProcessRuntimeReservation : IDisposable
{
    private readonly ProcessResourceBudget _budget;
    private int _state;

    internal ProcessRuntimeReservation(ProcessResourceBudget budget, ResourceQuota quota)
        => (_budget, Quota) = (budget, quota);

    public ResourceQuota Quota { get; }

    internal bool TryAdopt() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;

    internal void ReleaseAdopted()
    {
        if (Interlocked.CompareExchange(ref _state, 2, 1) == 1)
        {
            _budget.Release(Quota);
        }
    }

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _state, 2, 0) == 0)
        {
            _budget.Release(Quota);
        }
    }
}

internal sealed class ResourceQuotaUsage(ResourceQuota quota)
{
    private const int LegacyQuantityCount = 17;
    private const int QuantityCount = LegacyQuantityCount + 3;
    private readonly long[] _used = new long[QuantityCount];

    internal static void Validate(ResourceQuota quota)
    {
        Span<long> quantities = stackalloc long[QuantityCount];
        CopyQuantities(quota, quantities, includeOperations: true);
        foreach (var quantity in quantities[..LegacyQuantityCount])
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity, nameof(quota));
        }

        ValidatePublication(quota);

        var diagnostic = quota.Diagnostics;
        if (quota.Jobs.Workers > quota.Jobs.Jobs ||
            diagnostic.MaxTargetsPerRecord <= 0 ||
            diagnostic.MaxTextCharsPerRecord <= 0 ||
            diagnostic.MaxPayloadBytesPerRecord < FaultLedger.MinimumSummaryPayload ||
            diagnostic.MaxPayloadBytesPerRecord > diagnostic.NormalBytes ||
            (long)diagnostic.RequiredEvidenceRecords + FaultLedger.EmergencySummaryCount > diagnostic.EmergencyRecords ||
            RequiredEvidenceBytes(diagnostic.RequiredEvidenceRecords) +
                (long)FaultLedger.EmergencySummaryCount * diagnostic.MaxPayloadBytesPerRecord > diagnostic.EmergencyBytes)
        {
            throw new ArgumentException("The quota cannot contain its configured workers and diagnostic reservations.", nameof(quota));
        }
    }

    private static void ValidatePublication(ResourceQuota quota)
    {
        var publication = quota.Publication;
        if (publication == default)
        {
            return;
        }

        if (publication.Participants <= 0 ||
            publication.MaximumPayloadBytes <= 0 || publication.MaximumPayloadBytes > 256 ||
            publication.CandidateBatches <= 0 ||
            publication.BackingBytes <= 0)
        {
            throw new ArgumentException("The publication quota must be disabled or a complete bounded profile.", nameof(quota));
        }

        // Process/runtime quotas are aggregate caps and allocate no combined arrays.
        // Actual OpenWorld admission separately validates receipt coverage, the frozen
        // storage layout and minimum BackingBytes before charging or acquiring backing.
    }

    internal static long RequiredEvidenceBytes(int records)
        => (long)Unsafe.SizeOf<RequiredFaultEvidence>() * records;

    internal bool TryCharge(ResourceQuota child, bool includeOperations = true)
    {
        var limits = quota.Diagnostics;
        var shape = child.Diagnostics;
        if (shape.MaxTargetsPerRecord > limits.MaxTargetsPerRecord ||
            shape.MaxTextCharsPerRecord > limits.MaxTextCharsPerRecord ||
            shape.MaxPayloadBytesPerRecord > limits.MaxPayloadBytesPerRecord ||
            child.OutstandingOperations > quota.OutstandingOperations ||
            child.Publication.MaximumPayloadBytes > quota.Publication.MaximumPayloadBytes)
        {
            return false;
        }

        // An enabled child has a positive payload bound, so the shape comparison
        // above also rejects it when the parent publication profile is disabled.
        Span<long> capacities = stackalloc long[QuantityCount];
        Span<long> amounts = stackalloc long[QuantityCount];
        CopyQuantities(quota, capacities, includeOperations);
        CopyQuantities(child, amounts, includeOperations);
        for (var i = 0; i < _used.Length; i++)
        {
            if (amounts[i] > checked(capacities[i] - _used[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < _used.Length; i++)
        {
            _used[i] = checked(_used[i] + amounts[i]);
        }

        return true;
    }

    internal void Release(ResourceQuota child, bool includeOperations = true)
    {
        Span<long> amounts = stackalloc long[QuantityCount];
        CopyQuantities(child, amounts, includeOperations);
        // Validate every dimension before mutating any of them.
        for (var i = 0; i < _used.Length; i++)
        {
            if (amounts[i] > _used[i])
            {
                throw new InvalidOperationException("The released quota is not reserved.");
            }
        }

        for (var i = 0; i < _used.Length; i++)
        {
            _used[i] = checked(_used[i] - amounts[i]);
        }
    }

    private static void CopyQuantities(ResourceQuota quota, Span<long> target, bool includeOperations)
    {
        var jobs = quota.Jobs;
        var diagnostics = quota.Diagnostics;
        ReadOnlySpan<long> quantities =
        [
            quota.Worlds, includeOperations ? quota.OutstandingOperations : 0,
            jobs.Jobs, jobs.Workers, jobs.DependencyEdges, jobs.RetentionHandles,
            jobs.BorrowedLeases, jobs.DeferredBatches, jobs.ReceiptRecords,
            jobs.DescriptorBytes, jobs.SnapshotBytes, jobs.ResultBytes,
            diagnostics.NormalRecords, diagnostics.NormalBytes, diagnostics.EmergencyRecords,
            diagnostics.EmergencyBytes, diagnostics.RequiredEvidenceRecords,
            quota.Publication.Participants, quota.Publication.CandidateBatches,
            quota.Publication.BackingBytes
        ];
        quantities.CopyTo(target);
    }
}

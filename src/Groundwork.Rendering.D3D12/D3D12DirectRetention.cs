namespace Groundwork.Rendering.D3D12;

/// <summary>Direct sky variants prepared by one device session.</summary>
[Flags]
public enum D3D12DirectSkyVariants
{
    None = 0,
    Base = 1,
    Sunlit = 2,
}

/// <summary>Semantic ownership roles of a direct sky session's retained native objects.</summary>
[Flags]
public enum D3D12DirectRetentionRole
{
    None = 0,
    BaseRoot = 1,
    BasePipeline = 2,
    SunlitRoot = 4,
    SunlitPipeline = 8,
    SessionQueue = 16,
}

/// <summary>Native object kinds admitted by the direct sky retention contract.</summary>
public enum D3D12RetainedObjectKind
{
    RootSignature,
    GraphicsPipeline,
    CommandQueue,
}

/// <summary>Whether a report describes an active session handoff or completed session shutdown.</summary>
public enum D3D12RetentionPhase
{
    ActiveSessionHandoff,
    SessionEnded,
}

/// <summary>An opaque, nonzero session-local object identity and its exact native kind and ownership roles.</summary>
/// <remarks>Identity is not a native address. Only root signatures may combine base and sunlit roles.</remarks>
public readonly record struct D3D12RetainedDirectObject(ulong Identity, D3D12RetainedObjectKind Kind,
    D3D12DirectRetentionRole Roles);

/// <summary>Detached expected ownership and observed native identities for one direct sky session.</summary>
/// <remarks>Complete indicates that native observations were available without truncation. DirectOnly
/// excludes lookup, atlas and other resource retention from this specialized contract.</remarks>
public sealed record D3D12DirectRetentionSnapshot(Guid SessionIdentity, bool SessionActive,
    D3D12DirectSkyVariants PreparedVariants, bool DirectOnly, bool Complete,
    IReadOnlyList<D3D12RetainedDirectObject> ExpectedObjects,
    IReadOnlyList<D3D12RetainedDirectObject> ObservedObjects);

/// <summary>Validates exact direct sky ownership rather than allowing a scalar number of live children.</summary>
public static class D3D12DirectRetentionValidation
{
    private const D3D12DirectSkyVariants AllVariants = D3D12DirectSkyVariants.Base | D3D12DirectSkyVariants.Sunlit;
    private const D3D12DirectRetentionRole RootRoles = D3D12DirectRetentionRole.BaseRoot | D3D12DirectRetentionRole.SunlitRoot;
    private const D3D12DirectRetentionRole QueueRole = D3D12DirectRetentionRole.SessionQueue;
    // Four distinct sky roles plus an optional queue. Root interning can reduce
    // the object count; this structural bound never permits an unidentified child.
    private const int InventoryCapacity = 5;

    /// <summary>Checks complete, typed object identities and counters against the caller's known session and phase.</summary>
    /// <remarks>A valid diagnostic snapshot is evidence for its stated scope, not a publication or lifecycle capability.</remarks>
    public static bool IsValid(D3D12DebugMessages? report, D3D12RetentionPhase phase, Guid expectedSessionIdentity)
    {
        if (expectedSessionIdentity == Guid.Empty ||
            phase is not (D3D12RetentionPhase.ActiveSessionHandoff or D3D12RetentionPhase.SessionEnded) ||
            report is null || report.Errors != 0 || report.Corruption != 0 || report.Discarded != 0 ||
            report.LiveObjectReportResult != 0 || report.LiveChildObjects is not >= 0 ||
            report.DirectRetention is not { Complete: true, DirectOnly: true } snapshot ||
            snapshot.SessionIdentity != expectedSessionIdentity || (snapshot.PreparedVariants & ~AllVariants) != 0)
            return false;

        Span<D3D12RetainedDirectObject> expected = stackalloc D3D12RetainedDirectObject[InventoryCapacity];
        Span<D3D12RetainedDirectObject> observed = stackalloc D3D12RetainedDirectObject[InventoryCapacity];
        if (!TryCopy(snapshot.ExpectedObjects, expected, out var expectedCount) ||
            !TryCopy(snapshot.ObservedObjects, observed, out var observedCount))
            return false;
        var expectedObjects = expected[..expectedCount];
        var observedObjects = observed[..observedCount];
        if (phase == D3D12RetentionPhase.SessionEnded)
        {
            return !snapshot.SessionActive && snapshot.PreparedVariants == D3D12DirectSkyVariants.None &&
                expectedObjects.IsEmpty && observedObjects.IsEmpty && report.LiveChildObjects == 0 &&
                report.RetainedSessionPreviewObjects == 0 && !report.RetainedSessionQueue;
        }

        if (!snapshot.SessionActive ||
            !ValidateInventory(expectedObjects, snapshot.PreparedVariants, out _, out _) ||
            !ValidateInventory(observedObjects, snapshot.PreparedVariants, out var previewCount, out var hasQueue) ||
            expectedCount != observedCount || report.LiveChildObjects != observedCount ||
            report.RetainedSessionPreviewObjects != previewCount || report.RetainedSessionQueue != hasQueue)
            return false;

        foreach (var item in expectedObjects)
        {
            var found = false;
            foreach (var candidate in observedObjects)
            {
                if (candidate == item)
                {
                    found = true;
                    break;
                }
            }
            if (!found)
                return false;
        }
        return true;
    }

    private static bool TryCopy(IReadOnlyList<D3D12RetainedDirectObject>? source,
        Span<D3D12RetainedDirectObject> destination, out int count)
    {
        count = source?.Count ?? -1;
        if (count < 0 || count > destination.Length)
            return false;
        for (var index = 0; index < count; index++)
            destination[index] = source![index];
        return true;
    }

    private static bool ValidateInventory(ReadOnlySpan<D3D12RetainedDirectObject> objects,
        D3D12DirectSkyVariants variants, out int previewCount, out bool hasQueue)
    {
        var required = D3D12DirectRetentionRole.None;
        if ((variants & D3D12DirectSkyVariants.Base) != 0)
            required |= D3D12DirectRetentionRole.BaseRoot | D3D12DirectRetentionRole.BasePipeline;
        if ((variants & D3D12DirectSkyVariants.Sunlit) != 0)
            required |= D3D12DirectRetentionRole.SunlitRoot | D3D12DirectRetentionRole.SunlitPipeline;
        var seen = D3D12DirectRetentionRole.None;
        previewCount = 0;
        hasQueue = false;
        for (var index = 0; index < objects.Length; index++)
        {
            var item = objects[index];
            if (item.Identity == 0 || item.Roles == D3D12DirectRetentionRole.None ||
                (item.Roles & ~(required | QueueRole)) != 0 || (seen & item.Roles) != 0)
                return false;
            for (var prior = 0; prior < index; prior++)
                if (objects[prior].Identity == item.Identity)
                    return false;
            switch (item.Kind)
            {
                case D3D12RetainedObjectKind.RootSignature:
                    if ((item.Roles & ~RootRoles) != 0)
                        return false;
                    previewCount++;
                    break;
                case D3D12RetainedObjectKind.GraphicsPipeline:
                    if (item.Roles is not (D3D12DirectRetentionRole.BasePipeline or D3D12DirectRetentionRole.SunlitPipeline))
                        return false;
                    previewCount++;
                    break;
                case D3D12RetainedObjectKind.CommandQueue:
                    if (item.Roles != QueueRole)
                        return false;
                    hasQueue = true;
                    break;
                default:
                    return false;
            }
            seen |= item.Roles;
        }
        return (seen & ~QueueRole) == required;
    }
}

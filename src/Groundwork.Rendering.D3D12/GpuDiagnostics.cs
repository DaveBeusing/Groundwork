using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // System debug settings apply to the process. Enabling the debug layer after
    // creating a device can remove that device.
    private static readonly object DiagnosticStartup = new();
    private static bool _openedDevice;
    private static int _activeDevices;

    internal static void CountDeviceReference() => Interlocked.Increment(ref _activeDevices);
    internal static void UncountDeviceReference() => Interlocked.Decrement(ref _activeDevices);
    private static bool _debugLayerEnabled;
    private static bool _dredEnabled;
    private const int DredEntryLimit = 16;
    private const uint BreadcrumbHistoryLength = 65536;
    private const int DebugMessageLimit = 1024;
    private const int DebugMessageBytes = 8192;

    internal D3D12AdapterInfo Adapter { get; private set; } = null!;
    internal bool DebugLayerEnabled { get; }
    internal bool DredEnabled { get; }
    internal D3D12DebugMessages? FinalDebugSummary { get; private set; }

    private static bool TryEnableDebugLayer()
    {
        ID3D12Debug* debug = null;
        try
        {
            if (GetDebugInterface(__uuidof<ID3D12Debug>(), (void**)&debug) < 0)
                return false;

            debug->EnableDebugLayer();
            return true;
        }
        finally
        {
            Release(debug);
        }
    }

    private static bool TryEnableDred()
    {
        ID3D12DeviceRemovedExtendedDataSettings* settings = null;
        try
        {
            if (GetDebugInterface(__uuidof<ID3D12DeviceRemovedExtendedDataSettings>(), (void**)&settings) < 0)
                return false;

            settings->SetAutoBreadcrumbsEnablement(D3D12_DRED_ENABLEMENT.D3D12_DRED_ENABLEMENT_FORCED_ON);
            settings->SetPageFaultEnablement(D3D12_DRED_ENABLEMENT.D3D12_DRED_ENABLEMENT_FORCED_ON);
            return true;
        }
        finally
        {
            Release(settings);
        }
    }

    private static D3D12AdapterInfo DescribeAdapter(IDXGIAdapter1* adapter, DXGI_ADAPTER_DESC1 description)
    {
        LARGE_INTEGER nativeVersion;
        var driverVersion = adapter->CheckInterfaceSupport(__uuidof<IDXGIDevice>(), &nativeVersion).Value >= 0
            ? FormatDriverVersion(unchecked((ulong)nativeVersion.QuadPart))
            : null;
        var name = new ReadOnlySpan<char>(&description.Description.e0, 128);
        var terminator = name.IndexOf('\0');
        if (terminator >= 0)
            name = name[..terminator];
        return new D3D12AdapterInfo(name.ToString(), description.VendorId, description.DeviceId,
            (description.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE) != 0, driverVersion);
    }

    private static string FormatDriverVersion(ulong version) =>
        FormattableString.Invariant($"{(ushort)(version >> 48)}.{(ushort)(version >> 32)}.{(ushort)(version >> 16)}.{(ushort)version}");

    private void ConfigureDebugQueue()
    {
        var queue = OpenDebugQueue();
        try
        {
            if (queue != null)
                queue->SetMessageCountLimit(DebugMessageLimit);
        }
        finally
        {
            Release(queue);
        }
    }

    // No optimized clear value fits every declared background color. The performance advice about it would repeat in every
    // such frame and push real messages out of the bounded queue. The filter covers one clear only: kept for the life of
    // the device, a storage filter made volume frames on WARP more than twice as slow.
    private ID3D12InfoQueue* MuteClearValueAdvice()
    {
        var queue = OpenDebugQueue();
        if (queue == null)
            return null;
        var advice = D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE;
        var filter = new D3D12_INFO_QUEUE_FILTER();
        filter.DenyList.NumIDs = 1;
        filter.DenyList.pIDList = &advice;
        if (queue->PushStorageFilter(&filter) >= 0)
            return queue;
        Release(queue);
        return null;
    }

    private static void RestoreClearValueAdvice(ID3D12InfoQueue* queue)
    {
        if (queue == null)
            return;
        queue->PopStorageFilter();
        Release(queue);
    }

    private ID3D12InfoQueue* OpenDebugQueue()
    {
        if (!DebugLayerEnabled || _device == null)
            return null;

        ID3D12InfoQueue* queue = null;
        _device->QueryInterface(__uuidof<ID3D12InfoQueue>(), (void**)&queue);
        return queue;
    }

    private static D3D12DebugMessages ReadDebugSummary(ID3D12InfoQueue* queue)
    {
        ulong warnings = 0;
        ulong errors = 0;
        ulong corruption = 0;
        ulong omitted = 0;
        var details = new List<D3D12DebugMessage>(64);
        var count = queue->GetNumStoredMessagesAllowedByRetrievalFilter();
        var limit = Math.Min(count, DebugMessageLimit);
        var discarded = queue->GetNumMessagesDiscardedByMessageCountLimit() + (count - limit);
        nint* buffer = stackalloc nint[DebugMessageBytes / sizeof(nint)];
        var message = (D3D12_MESSAGE*)buffer;
        for (ulong index = 0; index < limit; index++)
        {
            nuint size = DebugMessageBytes;
            if (queue->GetMessage(index, message, &size).Value < 0 || size < (nuint)sizeof(D3D12_MESSAGE) || size > DebugMessageBytes)
            {
                discarded++;
                continue;
            }

            switch (message->Severity)
            {
                case D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_CORRUPTION: corruption++; break;
                case D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_ERROR: errors++; break;
                case D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING: warnings++; break;
            }
            if (message->Severity is D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_CORRUPTION or
                D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_ERROR or D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING)
            {
                if (details.Count < 64)
                    details.Add(CopyDebugMessage(message, size)!);
                else
                    omitted++;
            }
        }

        return new D3D12DebugMessages(warnings, errors, corruption, discarded, null, null)
        {
            Details = details.AsReadOnly(),
            DetailsOmitted = omitted,
        };
    }

    // The info queue returns the description within the caller-owned message buffer.
    // Validate its complete declared range before reading even a bounded prefix.
    internal static D3D12DebugMessage? CopyDebugMessage(D3D12_MESSAGE* message, nuint bufferBytes)
    {
        if (message == null || bufferBytes < (nuint)sizeof(D3D12_MESSAGE) || bufferBytes > DebugMessageBytes)
            return null;
        var severity = message->Severity switch
        {
            D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_CORRUPTION => D3D12DebugMessageSeverity.Corruption,
            D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_ERROR => D3D12DebugMessageSeverity.Error,
            D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING => D3D12DebugMessageSeverity.Warning,
            D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_INFO => D3D12DebugMessageSeverity.Information,
            D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_MESSAGE => D3D12DebugMessageSeverity.Message,
            _ => D3D12DebugMessageSeverity.Unknown,
        };
        var start = (nuint)message;
        var description = (nuint)message->pDescription;
        var unavailable = description < start || description - start < (nuint)sizeof(D3D12_MESSAGE) ||
            description - start > bufferBytes || message->DescriptionByteLength > bufferBytes - (description - start);
        var text = string.Empty;
        var truncated = false;
        if (!unavailable)
        {
            var bytes = new ReadOnlySpan<byte>((void*)description, (int)message->DescriptionByteLength);
            var terminator = bytes.IndexOf((byte)0);
            if (terminator >= 0)
                bytes = bytes[..terminator];
            truncated = bytes.Length > 4096;
            text = Encoding.UTF8.GetString(bytes[..Math.Min(bytes.Length, 4096)]);
            if (text.Length > 1024)
            {
                var length = char.IsHighSurrogate(text[1023]) ? 1023 : 1024;
                text = text[..length];
                truncated = true;
            }
            text = string.Create(text.Length, text, static (target, source) =>
            {
                for (var index = 0; index < target.Length; index++)
                    target[index] = char.IsControl(source[index]) ? ' ' : source[index];
            });
        }
        return new((int)message->ID, message->ID.ToString(), (int)message->Category, severity, text, truncated, unavailable);
    }

    private void FinishDebugReport()
    {
        var queue = OpenDebugQueue();
        if (queue == null)
            return;

        ID3D12DebugDevice* debug = null;
        try
        {
            FinalDebugSummary = ReadDebugSummary(queue);
            if (_device->QueryInterface(__uuidof<ID3D12DebugDevice>(), (void**)&debug).Value < 0)
                return;

            var start = queue->GetNumStoredMessagesAllowedByRetrievalFilter();
            var discarded = queue->GetNumMessagesDiscardedByMessageCountLimit();
            var retained = _session?.CaptureRetainedDebugObjects() ?? new D3D12DeviceSession.RetainedDebugObjects(null, [],
                new(Guid.Empty, false, D3D12DirectSkyVariants.None, true, true,
                    Array.Empty<D3D12RetainedDirectObject>(), Array.Empty<D3D12RetainedDirectObject>()));
            var result = debug->ReportLiveDeviceObjects(D3D12_RLDO_FLAGS.D3D12_RLDO_SUMMARY |
                D3D12_RLDO_FLAGS.D3D12_RLDO_DETAIL | D3D12_RLDO_FLAGS.D3D12_RLDO_IGNORE_INTERNAL).Value;
            var retainedQueue = false;
            var retainedPreview = 0;
            D3D12RetainedDirectObject[] observedDirect = [];
            var observationsComplete = true;
            var directQueue = retained.DirectRetention.ExpectedObjects.FirstOrDefault(
                item => item.Roles == D3D12DirectRetentionRole.SessionQueue);
            var count = result >= 0 && discarded == queue->GetNumMessagesDiscardedByMessageCountLimit()
                ? CountLiveChildObjects(queue, start, retained.Queue, retained.Preview, directQueue,
                    out retainedQueue, out retainedPreview, out observedDirect, out observationsComplete)
                : null;
            FinalDebugSummary = FinalDebugSummary with
            {
                LiveObjectReportResult = result,
                LiveChildObjects = count,
                RetainedSessionQueue = count.HasValue && retainedQueue,
                RetainedSessionPreviewObjects = count.HasValue ? retainedPreview : 0,
                DirectRetention = retained.DirectRetention with
                {
                    Complete = retained.DirectRetention.Complete && count.HasValue && observationsComplete,
                    ObservedObjects = Array.AsReadOnly(observedDirect),
                },
            };
        }
        finally
        {
            Release(debug);
            Release(queue);
        }
    }

    private static int? CountLiveChildObjects(ID3D12InfoQueue* queue, ulong start, string? queueName,
        ReadOnlySpan<D3D12DeviceSession.NamedPreviewObject> previewObjects, D3D12RetainedDirectObject directQueue,
        out bool retainedQueue, out int retainedPreview, out D3D12RetainedDirectObject[] observedDirect,
        out bool observationsComplete)
    {
        retainedQueue = false;
        retainedPreview = 0;
        observedDirect = [];
        observationsComplete = true;
        var directObjects = new List<D3D12RetainedDirectObject>(5);
        var end = queue->GetNumStoredMessagesAllowedByRetrievalFilter();
        nint* buffer = stackalloc nint[DebugMessageBytes / sizeof(nint)];
        var message = (D3D12_MESSAGE*)buffer;
        var count = 0;
        var sawReport = false;
        var matchedPreviewObjects = 0u;
        for (var index = start; index < end && index - start < DebugMessageLimit; index++)
        {
            nuint size = DebugMessageBytes;
            if (queue->GetMessage(index, message, &size).Value < 0 || size < (nuint)sizeof(D3D12_MESSAGE) || size > DebugMessageBytes)
                return null;
            if (message->ID is D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_OBJECT_SUMMARY or D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_DEVICE)
                sawReport = true;
            else if (message->ID.ToString().StartsWith("D3D12_MESSAGE_ID_LIVE_", StringComparison.Ordinal))
            {
                count++;
                var detail = CopyDebugMessage(message, size);
                if (detail is not { DescriptionUnavailable: false, DescriptionTruncated: false })
                {
                    observationsComplete = false;
                    continue;
                }
                var description = detail.Description;
                if (queueName is not null && message->ID == D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_COMMANDQUEUE)
                {
                    if (!retainedQueue && MatchesLiveObjectName(description, queueName))
                    {
                        retainedQueue = true;
                        if (directQueue.Identity != 0)
                            directObjects.Add(directQueue);
                    }
                }

                for (var i = 0; i < previewObjects.Length; i++)
                {
                    var bit = 1u << i;
                    var expected = previewObjects[i];
                    if ((matchedPreviewObjects & bit) != 0 || message->ID != expected.Kind)
                        continue;
                    if (!MatchesLiveObjectName(description, expected.Name))
                        continue;
                    matchedPreviewObjects |= bit;
                    retainedPreview++;
                    if (expected.DirectObject is { } directObject)
                        directObjects.Add(directObject);
                    break;
                }
            }
        }

        observedDirect = directObjects.ToArray();
        return sawReport && end - start <= DebugMessageLimit ? count : null;
    }

    // Match the complete native Name field, never an identity embedded in a
    // different name or elsewhere in the live-object description.
    internal static bool MatchesLiveObjectName(string description, string expectedName)
    {
        const string prefix = "Name: ";
        var field = description.IndexOf(prefix, StringComparison.Ordinal);
        if (field < 0 || expectedName.Length == 0)
            return false;
        var value = description.AsSpan(field + prefix.Length);
        var separator = value.IndexOf(',');
        if (separator < 0)
            return false;
        value = value[..separator];
        if (value.Length >= 2 && (value[0] == '\'' && value[^1] == '\'' || value[0] == '"' && value[^1] == '"'))
            value = value[1..^1];
        return value.Equals(expectedName, StringComparison.Ordinal);
    }

    internal D3D12DeviceRemoval? CaptureDred()
    {
        var reason = RemovedReason;
        if (reason >= 0)
            return null;

        ID3D12DeviceRemovedExtendedData* dred = null;
        try
        {
            if (!DredEnabled || _device->QueryInterface(__uuidof<ID3D12DeviceRemovedExtendedData>(), (void**)&dred).Value < 0)
                return new D3D12DeviceRemoval(reason, null, null, [], null, [], []);

            D3D12_DRED_AUTO_BREADCRUMBS_OUTPUT breadcrumbs;
            D3D12_DRED_PAGE_FAULT_OUTPUT pageFault;
            var breadcrumbResult = dred->GetAutoBreadcrumbsOutput(&breadcrumbs).Value;
            var pageFaultResult = dred->GetPageFaultAllocationOutput(&pageFault).Value;
            return new D3D12DeviceRemoval(reason, breadcrumbResult, pageFaultResult,
                breadcrumbResult >= 0 ? ReadBreadcrumbs(breadcrumbs.pHeadAutoBreadcrumbNode) : [],
                pageFaultResult >= 0 ? pageFault.PageFaultVA != 0 : null,
                pageFaultResult >= 0 ? ReadAllocationTypes(pageFault.pHeadExistingAllocationNode) : [],
                pageFaultResult >= 0 ? ReadAllocationTypes(pageFault.pHeadRecentFreedAllocationNode) : []);
        }
        finally
        {
            Release(dred);
        }
    }

    internal static IReadOnlyList<D3D12Breadcrumb> ReadBreadcrumbs(D3D12_AUTO_BREADCRUMB_NODE* head)
    {
        var result = new List<D3D12Breadcrumb>();
        for (var node = head; node != null && result.Count < DredEntryLimit; node = node->pNext)
        {
            var total = node->BreadcrumbCount;
            var completed = node->pLastBreadcrumbValue == null ? 0 : Math.Min(*node->pLastBreadcrumbValue, total);
            var history = node->pCommandHistory;
            // DRED retains at most the last 64 Ki operations in a ring.
            var firstRetained = total - Math.Min(total, BreadcrumbHistoryLength);
            result.Add(new D3D12Breadcrumb(completed, total,
                history != null && completed > firstRetained ? (int)history[(completed - 1) % BreadcrumbHistoryLength] : null,
                history != null && completed >= firstRetained && completed < total
                    ? (int)history[completed % BreadcrumbHistoryLength] : null));
        }
        return result.AsReadOnly();
    }

    internal static IReadOnlyList<int> ReadAllocationTypes(D3D12_DRED_ALLOCATION_NODE* head)
    {
        var result = new List<int>();
        for (var node = head; node != null && result.Count < DredEntryLimit; node = node->pNext)
            result.Add((int)node->AllocationType);
        return result.AsReadOnly();
    }
}

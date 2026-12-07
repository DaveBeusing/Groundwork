using System.Diagnostics;

namespace Groundwork.Rendering.D3D12;

/// <summary>A real DXGI Present call bracket in the system QPC clock domain.</summary>
/// <remarks>Use the process and native thread with the call bracket to find the raw DXGI events.
/// The window and swap-chain addresses corroborate a join and can be reused across lifetimes.
/// A recorded result identifies a call, including an unsuccessful call. Display requires separate ETW evidence.</remarks>
public readonly record struct D3D12NativePresentMarker(
    long SwapChainLifetime, ulong CallOrdinal, int ProcessId, uint NativeThreadId, ulong WindowHandle,
    ulong SwapChainAddress, ulong QueueFence, long BeforeQpc, long AfterQpc, uint SyncInterval, uint Flags, int HResult)
{
    /// <summary>Actual last accepted render submission for this physical buffer. Zero is unavailable.</summary>
    public long RenderOwnerLifetime { get; init; }
    public ulong RenderFrameSequence { get; init; }
    /// <summary>The render signal fence, distinct from this marker's presentation-queue fence.</summary>
    public ulong RenderQueueFence { get; init; }
}

/// <summary>QPC boundaries up to the point where a renderer is ready to publish settlement.</summary>
/// <remarks>Queue settlement may follow confirmed device removal. The last timestamp precedes the owner settlement publication.</remarks>
public readonly record struct D3D12NativeTeardownMarker(long SwapChainLifetime, long StartedQpc,
    long QueueSettledQpc, long WatchdogStoppedQpc, long SwapChainReleasedQpc,
    long TargetReleasedQpc, long GpuReleasedQpc, long ReadyToSettleQpc);

/// <summary>A fixed-size, opt-in buffer of real DXGI Present calls from attached renderers.</summary>
/// <remarks>Present test probes and injected failures are excluded. The buffer retains its earliest records
/// and counts every discarded record. Read after the traced renderers stop to avoid contending with them.</remarks>
public sealed class D3D12NativePresentTrace
{
    private const int MaximumCapacity = 65_536;
    private static long _lastLifetime;
    private readonly Lock _gate = new();
    private readonly D3D12NativePresentMarker[] _records;
    private readonly D3D12NativeTeardownMarker[] _teardowns = new D3D12NativeTeardownMarker[64];
    private int _count;
    private long _dropped;
    private int _teardownCount;
    private long _droppedTeardowns;

    public D3D12NativePresentTrace(int capacity = 8192)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, MaximumCapacity);
        _records = new D3D12NativePresentMarker[capacity];
    }

    /// <summary>The frequency of the system QPC timestamps.</summary>
    public static long QpcFrequency => Stopwatch.Frequency;

    /// <summary>Copy retained records and return the number discarded due to capacity.</summary>
    public D3D12NativePresentMarker[] Read(out long dropped)
    {
        lock (_gate)
        {
            dropped = _dropped;
            return _records.AsSpan(0, _count).ToArray();
        }
    }

    /// <summary>Copy retained teardown markers and report any beyond the bounded inventory.</summary>
    public D3D12NativeTeardownMarker[] ReadTeardowns(out long dropped)
    {
        lock (_gate)
        {
            dropped = _droppedTeardowns;
            return _teardowns.AsSpan(0, _teardownCount).ToArray();
        }
    }

    internal static long NewSwapChainLifetime() => Interlocked.Increment(ref _lastLifetime);

    internal void Record(in D3D12NativePresentMarker marker)
    {
        lock (_gate)
        {
            if (_count == _records.Length)
                _dropped++;
            else
                _records[_count++] = marker;
        }
    }

    internal void RecordTeardown(in D3D12NativeTeardownMarker marker)
    {
        lock (_gate)
        {
            if (_teardownCount == _teardowns.Length)
                _droppedTeardowns++;
            else
                _teardowns[_teardownCount++] = marker;
        }
    }
}

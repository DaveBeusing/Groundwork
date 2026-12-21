using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12;

public enum D3D12FrameMeasurementStatus { Retired, Unavailable }
public enum D3D12FrameMeasurementMode { AsynchronousCommandList, SerializedLegacyTiming }

/// <summary>Raw retired command-list timestamps and owner-attempt QPC elapsed brackets.</summary>
/// <remarks>GPU boundaries enclose Record, including its transitions/optional diagnostic copies,
/// excluding the timestamp resolve itself, other upload command lists, DXGI Present and display.
/// CPU begins before successful-attempt frame acquisition and ends after TrySubmitFrame cleanup;
/// elapsed QPC includes waits and is not active CPU time or time since host acceptance.
/// OwnerLifetime is the actual attached native orbital owner, never the renderer epoch; zero is unavailable.</remarks>
public readonly record struct D3D12FrameMeasurement(long OwnerLifetime, ulong Sequence, ulong DrawFence,
    long SwapChainLifetime, ulong FrameStart, ulong FrameEnd, ulong GpuFrequency,
    long OwnerBeginQpc, long RecordBeginQpc, long SubmitEndQpc, long ReceiptQpc,
    long QpcFrequency, D3D12FrameMeasurementStatus Status, ulong DroppedSamples)
{
    public D3D12FrameMeasurementMode Mode { get; init; }
    public bool ReadbackRecorded { get; init; }
    /// <summary>Actual orbital recording request in this command list; scope metadata, not timing validity or proof authority.</summary>
    public bool OrbitalCaptureBound { get; init; }
    public bool IsComplete => Mode == D3D12FrameMeasurementMode.AsynchronousCommandList &&
        Status == D3D12FrameMeasurementStatus.Retired && DroppedSamples == 0 && OwnerLifetime > 0 && SwapChainLifetime > 0 &&
        Sequence != 0 && DrawFence != 0 && GpuFrequency != 0 && FrameEnd > FrameStart &&
        QpcFrequency > 0 && OwnerBeginQpc > 0 && RecordBeginQpc >= OwnerBeginQpc &&
        SubmitEndQpc >= RecordBeginQpc && ReceiptQpc >= SubmitEndQpc;
}

/// <summary>A bounded consumable FIFO. Full buffers retain existing rows and count every dropped new row.</summary>
/// <remarks>Contains no driver access. Read after owner settlement when possible. A nonzero drop count
/// or unavailable row prevents complete evidence; it never becomes a zero GPU duration.</remarks>
public sealed class D3D12FrameMeasurementTrace
{
    private readonly Lock _gate = new();
    private readonly D3D12FrameMeasurement[] _records;
    private int _read, _count;
    private long _dropped, _written;

    public D3D12FrameMeasurementTrace(int capacity = 8192)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, 65_536);
        _records = new D3D12FrameMeasurement[capacity];
    }
    public long DroppedCount => Volatile.Read(ref _dropped);
    public long WrittenCount => Volatile.Read(ref _written);
    /// <summary>Conservative x64 array/object/lock allowance plus fixed array payload; not whole-heap/driver accounting.</summary>
    public long RetainedCpuUpperBoundBytes => 256L + (long)_records.Length * Unsafe.SizeOf<D3D12FrameMeasurement>();

    public bool TryRead(out D3D12FrameMeasurement measurement)
    {
        lock (_gate)
        {
            measurement = default;
            if (_count == 0) return false;
            measurement = _records[_read];
            _records[_read] = default;
            _read = (_read + 1) % _records.Length;
            _count--;
            return true;
        }
    }
    internal void Record(in D3D12FrameMeasurement measurement)
    {
        lock (_gate)
        {
            if (_count == _records.Length) { _dropped++; return; }
            _records[(_read + _count) % _records.Length] = measurement;
            _count++;
            _written++;
        }
    }
}

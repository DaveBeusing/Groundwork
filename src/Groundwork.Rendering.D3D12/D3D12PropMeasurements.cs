namespace Groundwork.Rendering.D3D12;

public enum D3D12PropMeasurementStatus { Retired, Unavailable }

/// <summary>Opt-in retired direct-queue measurements. CPU byte counts describe owned array payloads,
/// excluding CLR object headers, collection backing tables and caller-owned placement results.
/// Null GPU durations mean unavailable; a retired frame without prop draws has a valid zero prop duration.</summary>
public readonly record struct D3D12PropMeasurement(
    ulong Epoch, ulong Sequence, ulong CompletedFence, ulong TimestampFrequency,
    D3D12PropMeasurementStatus Status, double? FrameGpuMicroseconds, double? PropGpuMicroseconds,
    double VisibilityCpuMicroseconds, double LodCpuMicroseconds, double DrawRecordingCpuMicroseconds,
    long RenderOwnerAllocatedBytes, long SourceCpuBytes, long ResidentCpuBytes, long PendingCpuBytes,
    long ScratchCpuBytes, ulong DroppedSamples)
{
    /// <summary>Conservative retained prop CPU bound on .NET 10 x64: payloads plus actual collection
    /// capacities, padded object/array headers and bounded required-scene cells. Excludes producer
    /// temporaries/caller placement arrays, native driver allocations and the measurement ring itself.</summary>
    public long RetainedCpuUpperBoundBytes { get; init; }
    /// <summary>Conservative managed measurement-ring overhead, separate from prop content.</summary>
    public long MeasurementCpuUpperBoundBytes { get; init; }
    /// <summary>Readback byte capacity; timestamp heap/driver metadata is implementation dependent.</summary>
    public int MeasurementReadbackBytes { get; init; }
}

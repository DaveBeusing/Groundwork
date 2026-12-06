using System.Diagnostics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Optional preallocated diagnostics. Exactly one render-owner writer; readers never retry or block.</summary>
internal sealed class GpuVolumeUploadTrace
{
    private int _sequence;
    private long _completed;
    private GpuVolumeUploadTraceSnapshot _snapshot;
    private GpuVolumeUploadTraceEvent _lastEvent;
    private GpuVolumePreparationSnapshot _preparation;
    private GpuVolumePreparationEvent _lastPreparationEvent;
    private long _lastPreparationTimestamp;

    // Public members allow the opt-in qualification consumer to bind this internal type by reflection.
    public GpuVolumeUploadTrace() { }

    internal void Begin(ulong rendererEpoch, ulong generation) =>
        Begin(rendererEpoch, generation, Stopwatch.GetTimestamp());

    internal void Begin(ulong rendererEpoch, ulong generation, long timestamp)
    {
        BeginWrite();
        Volatile.Write(ref _completed, 0);
        _lastEvent = GpuVolumeUploadTraceEvent.PreparationStarted;
        _snapshot = new(rendererEpoch, generation, Stopwatch.Frequency, timestamp, 0, 0, 0, 0, 0,
            false, false, rendererEpoch != 0 && generation != 0 && timestamp > 0);
        _preparation = new(rendererEpoch, generation, Stopwatch.Frequency, timestamp,
            0, 0, 0, 0, 0, 0, 0, 0, 0, false, false, _snapshot.Valid);
        _lastPreparationEvent = GpuVolumePreparationEvent.Started;
        _lastPreparationTimestamp = timestamp;
        EndWrite();
    }

    internal void Record(GpuVolumeUploadTraceEvent point, ulong rendererEpoch, ulong generation) =>
        Record(point, rendererEpoch, generation, Stopwatch.GetTimestamp());

    internal void Record(GpuVolumeUploadTraceEvent point, ulong rendererEpoch, ulong generation, long timestamp)
    {
        // Completion is optional after-lock metadata. Do not disturb a ready reader's
        // sequence merely because the owner publishes this later observation.
        if (point == GpuVolumeUploadTraceEvent.Completed && CanRecord(point, rendererEpoch, generation, timestamp))
        {
            _lastEvent = point;
            Volatile.Write(ref _completed, timestamp);
            return;
        }
        BeginWrite();
        if (!CanRecord(point, rendererEpoch, generation, timestamp))
        {
            _snapshot = _snapshot with { Valid = false, Ready = false };
        }
        else
        {
            _snapshot = point switch
            {
                GpuVolumeUploadTraceEvent.Prepared => _snapshot with { Prepared = timestamp },
                GpuVolumeUploadTraceEvent.ConfirmationRequested => _snapshot with { ConfirmationRequested = timestamp },
                GpuVolumeUploadTraceEvent.ConfirmationEntered => _snapshot with { ConfirmationEntered = timestamp },
                GpuVolumeUploadTraceEvent.NativeReadyWritten => _snapshot with { NativeReadyWritten = timestamp, Ready = true },
                _ => _snapshot with { Valid = false, Ready = false },
            };
            _lastEvent = point;
        }
        EndWrite();
    }

    internal void Reject()
    {
        BeginWrite();
        _snapshot = _snapshot with { Valid = false, Complete = true, Ready = false };
        _preparation = _preparation with { Valid = false };
        EndWrite();
    }

    /// <summary>A single bounded seqlock attempt. Partial valid captures become ready only after the actual native-ready write.</summary>
    public bool TryRead(out GpuVolumeUploadTraceSnapshot snapshot)
    {
        snapshot = default;
        var before = Volatile.Read(ref _sequence);
        if ((before & 1) != 0)
            return false;
        Thread.MemoryBarrier();
        var captured = _snapshot;
        var completed = Volatile.Read(ref _completed);
        Thread.MemoryBarrier();
        if (before != Volatile.Read(ref _sequence))
            return false;
        if (completed > 0 && captured.Valid && captured.Ready)
            captured = captured with { Completed = completed, Complete = true };
        snapshot = captured;
        return captured.Valid;
    }

    // Independent detail schema: it does not change the original readiness events.
    public bool TryReadPreparation(out GpuVolumePreparationSnapshot snapshot)
    {
        snapshot = default;
        var before = Volatile.Read(ref _sequence);
        if ((before & 1) != 0) return false;
        Thread.MemoryBarrier();
        var captured = _preparation;
        Thread.MemoryBarrier();
        if (before != Volatile.Read(ref _sequence)) return false;
        snapshot = captured;
        return captured.Valid;
    }

    internal void RecordPreparation(GpuVolumePreparationEvent point, ulong epoch, ulong generation, bool empty = false) =>
        RecordPreparation(point, epoch, generation, Stopwatch.GetTimestamp(), empty);

    internal void RecordPreparation(GpuVolumePreparationEvent point, ulong epoch, ulong generation, long timestamp, bool empty = false)
    {
        BeginWrite();
        if (!_preparation.Valid || _preparation.Complete || !_snapshot.Valid ||
            _lastEvent != GpuVolumeUploadTraceEvent.PreparationStarted ||
            epoch != _preparation.RendererEpoch || generation != _preparation.Generation ||
            point != _lastPreparationEvent + 1 || point > GpuVolumePreparationEvent.UnmappingCompleted ||
            timestamp <= 0 || timestamp < _lastPreparationTimestamp ||
            empty && point != GpuVolumePreparationEvent.LayoutCompleted)
            _preparation = _preparation with { Valid = false };
        else
        {
            _preparation = point switch
            {
                GpuVolumePreparationEvent.LayoutCompleted => _preparation with { LayoutCompleted = timestamp, Empty = empty, Complete = empty },
                GpuVolumePreparationEvent.AllocationQueryStarted => _preparation with { AllocationQueryStarted = timestamp },
                GpuVolumePreparationEvent.AllocationQueryCompleted => _preparation with { AllocationQueryCompleted = timestamp },
                GpuVolumePreparationEvent.ResourceCreationStarted => _preparation with { ResourceCreationStarted = timestamp },
                GpuVolumePreparationEvent.ResourceCreationCompleted => _preparation with { ResourceCreationCompleted = timestamp },
                GpuVolumePreparationEvent.MappingStarted => _preparation with { MappingStarted = timestamp },
                GpuVolumePreparationEvent.MappingCompleted => _preparation with { MappingCompleted = timestamp },
                GpuVolumePreparationEvent.PackingCompleted => _preparation with { PackingCompleted = timestamp },
                GpuVolumePreparationEvent.UnmappingCompleted => _preparation with { UnmappingCompleted = timestamp, Complete = true },
                _ => _preparation with { Valid = false },
            };
            _lastPreparationEvent = point;
            _lastPreparationTimestamp = timestamp;
        }
        EndWrite();
    }

    private bool CanRecord(GpuVolumeUploadTraceEvent point, ulong rendererEpoch, ulong generation, long timestamp) =>
        _snapshot.Valid && !_snapshot.Complete &&
        rendererEpoch == _snapshot.RendererEpoch && generation == _snapshot.Generation &&
        point == _lastEvent + 1 && point <= GpuVolumeUploadTraceEvent.Completed &&
        timestamp > 0 && timestamp >= LastTimestamp();

    private long LastTimestamp() => _lastEvent switch
    {
        GpuVolumeUploadTraceEvent.PreparationStarted => _snapshot.PreparationStarted,
        GpuVolumeUploadTraceEvent.Prepared => _snapshot.Prepared,
        GpuVolumeUploadTraceEvent.ConfirmationRequested => _snapshot.ConfirmationRequested,
        GpuVolumeUploadTraceEvent.ConfirmationEntered => _snapshot.ConfirmationEntered,
        GpuVolumeUploadTraceEvent.NativeReadyWritten => _snapshot.NativeReadyWritten,
        GpuVolumeUploadTraceEvent.Completed => _completed,
        _ => 0,
    };

    private void BeginWrite()
    {
        Volatile.Write(ref _sequence, unchecked(_sequence + 1));
        Thread.MemoryBarrier();
    }

    private void EndWrite()
    {
        Thread.MemoryBarrier();
        Volatile.Write(ref _sequence, unchecked(_sequence + 1));
    }
}

internal enum GpuVolumeUploadTraceEvent
{
    PreparationStarted,
    Prepared,
    ConfirmationRequested,
    ConfirmationEntered,
    NativeReadyWritten,
    Completed,
}

/// <summary>Host QPC observations, not GPU timestamps. NativeReadyWritten is the readiness endpoint.</summary>
internal readonly record struct GpuVolumeUploadTraceSnapshot(
    ulong RendererEpoch, ulong Generation, long Frequency,
    long PreparationStarted, long Prepared, long ConfirmationRequested, long ConfirmationEntered,
    long NativeReadyWritten, long Completed, bool Complete, bool Ready, bool Valid);

internal enum GpuVolumePreparationEvent
{
    Started, LayoutCompleted, AllocationQueryStarted, AllocationQueryCompleted,
    ResourceCreationStarted, ResourceCreationCompleted, MappingStarted, MappingCompleted,
    PackingCompleted, UnmappingCompleted,
}

/// <summary>Optional native preparation detail. Empty geometry performs no allocation or mapping.</summary>
internal readonly record struct GpuVolumePreparationSnapshot(
    ulong RendererEpoch, ulong Generation, long Frequency, long PreparationStarted,
    long LayoutCompleted, long AllocationQueryStarted, long AllocationQueryCompleted,
    long ResourceCreationStarted, long ResourceCreationCompleted, long MappingStarted,
    long MappingCompleted, long PackingCompleted, long UnmappingCompleted,
    bool Empty, bool Complete, bool Valid);

internal readonly record struct GpuVolumePreparationProbe(GpuVolumeUploadTrace? Trace, ulong RendererEpoch, ulong Generation)
{
    internal void Record(GpuVolumePreparationEvent point, bool empty = false) =>
        Trace?.RecordPreparation(point, RendererEpoch, Generation, empty);
}

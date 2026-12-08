using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private PropTiming? _propTiming;
    internal void EnablePropMeasurements(ulong epoch)
    {
        if (_propTiming is not null || !IsIdle || epoch == 0)
            throw new InvalidOperationException("Prop measurements require a fresh idle epoch.");
        _propTiming = new(_device, _queue, epoch);
    }
    internal void BeginPropMeasurement(ID3D12GraphicsCommandList* commands, ulong sequence) =>
        _propTiming?.Begin(commands, sequence);
    internal void EndPropMeasurement(ID3D12GraphicsCommandList* commands) => _propTiming?.End(commands);
    internal void SubmitPropMeasurement(ulong sequence, ulong drawFence) => _propTiming?.Submit(sequence, drawFence);
    internal void MarkPropMeasurementExecuted() => _propTiming?.MarkExecuted();
    internal void AbortPropMeasurement() => _propTiming?.Abort();
    internal void DisposePropMeasurements() { _propTiming?.Dispose(); _propTiming = null; }
    internal bool TryCollectPropMeasurement(out D3D12PropMeasurement measurement)
    {
        measurement = default;
        if (_propTiming is null || _fence == null) return false;
        var completed = _fence->GetCompletedValue();
        return completed != ulong.MaxValue && _propTiming.TryCollect(completed, out measurement);
    }
    internal long BeginPropCpuScope(PropAllocationScopeKind kind = PropAllocationScopeKind.Unclassified)
    {
        if (_propTiming is not { } timing) return 0;
        timing.BeginAllocationTrace(kind);
        var start = GC.GetAllocatedBytesForCurrentThread();
        timing.SetAllocationTraceStart(start);
        return start;
    }
    internal void EndPropCpuScope(long start)
    {
        if (_propTiming is { } timing)
        {
            var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            timing.Allocated += bytes;
            timing.EndAllocationTrace(bytes);
        }
    }
    private sealed class PropTiming : IDisposable
    {
        private const int Capacity = 8, QueriesPerSlot = 6;
        private ID3D12QueryHeap* _heap;
        private ID3D12Resource* _results;
        private readonly Slot[] _slots = new Slot[Capacity];
        private readonly ulong _epoch, _frequency;
        private readonly PropAllocationTrace? _allocationTrace;
        internal void BeginAllocationTrace(PropAllocationScopeKind kind) =>
            _allocationTrace?.Begin(_active < 0 ? 0 : _slots[_active].Sequence, _active >= 0, kind);
        internal void SetAllocationTraceStart(long start) => _allocationTrace?.SetStartCounter(start);
        internal void EndAllocationTrace(long bytes) => _allocationTrace?.End(bytes);
        internal void TraceAllocationPhase(PropAllocationPhase phase) => _allocationTrace?.Mark(phase);
        private int _active = -1;
        private ulong _dropped;
        private D3D12PropMeasurement? _unavailable;
        internal long Allocated;
        internal double Visibility, Lod, Recording;
        internal long Source, Resident, Pending, Scratch, RetainedBound;
        private struct Slot
        {
            internal ulong Sequence, Fence;
            internal bool Occupied, Ended, Opaque, Transparent, Executed;
            internal D3D12PropMeasurement Cpu;
        }
        internal PropTiming(ID3D12Device* device, ID3D12CommandQueue* queue, ulong epoch)
        {
            _epoch = epoch;
            ulong frequency = 0;
            Check(queue->GetTimestampFrequency(&frequency), "Read prop timestamp frequency");
            if (frequency == 0) throw new InvalidOperationException("GPU timestamp frequency is zero.");
            _frequency = frequency;
            D3D12_QUERY_HEAP_DESC desc = new()
            { Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP, Count = Capacity * QueriesPerSlot };
            ID3D12QueryHeap* heap = null;
            Check(device->CreateQueryHeap(&desc, __uuidof<ID3D12QueryHeap>(), (void**)&heap), "Create prop timestamp ring");
            _heap = heap;
            try
            {
                _results = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    Buffer(Capacity * QueriesPerSlot * sizeof(ulong)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                _allocationTrace = PropAllocationTrace.Create();
            }
            catch { Dispose(); throw; }
        }
        internal void Begin(ID3D12GraphicsCommandList* commands, ulong sequence)
        {
            Abort();
            Allocated = Source = Resident = Pending = Scratch = RetainedBound = 0;
            Visibility = Lod = Recording = 0;
            for (int i = 0; i < Capacity; i++)
                if (!_slots[i].Occupied)
                {
                    _active = i;
                    _slots[i] = new Slot { Sequence = sequence, Occupied = true };
                    Stamp(commands, 0);
                    return;
                }
            _dropped++;
            _unavailable = new(_epoch, sequence, 0, _frequency, D3D12PropMeasurementStatus.Unavailable,
                null, null, 0, 0, 0, 0, 0, 0, 0, 0, _dropped);
        }
        private void Stamp(ID3D12GraphicsCommandList* commands, int offset)
        {
            if (_active >= 0)
                commands->EndQuery(_heap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP,
                    (uint)(_active * QueriesPerSlot + offset));
        }
        internal void PropEdge(ID3D12GraphicsCommandList* commands, bool transparent, bool end)
        {
            if (_active < 0) return;
            ref var slot = ref _slots[_active];
            if (transparent) slot.Transparent = true; else slot.Opaque = true;
            Stamp(commands, (transparent ? 4 : 2) + (end ? 1 : 0));
        }
        internal void End(ID3D12GraphicsCommandList* commands)
        {
            if (_active < 0) return;
            Stamp(commands, 1);
            var start = (uint)(_active * QueriesPerSlot);
            // Resolve only initialized queries: absent passes never read undefined timestamp values.
            commands->ResolveQueryData(_heap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, start, 2, _results, start * sizeof(ulong));
            if (_slots[_active].Opaque)
                commands->ResolveQueryData(_heap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, start + 2, 2, _results, (start + 2) * sizeof(ulong));
            if (_slots[_active].Transparent)
                commands->ResolveQueryData(_heap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, start + 4, 2, _results, (start + 4) * sizeof(ulong));
            _slots[_active].Ended = true;
        }
        internal void Submit(ulong sequence, ulong fence)
        {
            if (_active < 0) return;
            ref var slot = ref _slots[_active];
            if (!slot.Ended || slot.Sequence != sequence || fence == 0)
                throw new InvalidOperationException("Prop query submission does not match the recorded frame.");
            slot.Fence = fence;
            slot.Cpu = new(_epoch, sequence, fence, _frequency, D3D12PropMeasurementStatus.Retired, null, null,
                Visibility, Lod, Recording, Allocated, Source, Resident, Pending, Scratch, _dropped)
            {
                RetainedCpuUpperBoundBytes = RetainedBound,
                MeasurementCpuUpperBoundBytes = Capacity * System.Runtime.CompilerServices.Unsafe.SizeOf<Slot>() + 1024 +
                    (_allocationTrace?.RetainedUpperBoundBytes ?? 0),
                MeasurementReadbackBytes = Capacity * QueriesPerSlot * sizeof(ulong),
            };
            _active = -1;
        }
        internal void MarkExecuted()
        {
            if (_active >= 0) _slots[_active].Executed = true;
        }
        internal void Abort()
        {
            // A failed Signal does not prove GPU retirement. Quarantine executed slots until device disposal.
            if (_active >= 0 && !_slots[_active].Executed) _slots[_active] = default;
            _active = -1;
        }
        internal bool TryCollect(ulong completed, out D3D12PropMeasurement measurement)
        {
            measurement = default;
            int selected = -1;
            for (int i = 0; i < Capacity; i++)
                if (_slots[i].Occupied && _slots[i].Fence != 0 && _slots[i].Fence <= completed &&
                    (selected < 0 || _slots[i].Sequence < _slots[selected].Sequence)) selected = i;
            if (selected < 0)
            {
                if (_unavailable is not { } unavailable) return false;
                measurement = unavailable;
                _unavailable = null;
                return true;
            }
            var slot = _slots[selected];
            var start = selected * QueriesPerSlot;
            D3D12_RANGE range = new() { Begin = (nuint)(start * sizeof(ulong)), End = (nuint)((start + QueriesPerSlot) * sizeof(ulong)) };
            void* data = null;
            Check(_results->Map(0, &range, &data), "Read retired prop timestamps");
            try
            {
                var ticks = (ulong*)data + start;
                double? frame = Duration(ticks[0], ticks[1]);
                double? props = 0;
                if (slot.Opaque) props += Duration(ticks[2], ticks[3]);
                if (slot.Transparent) props += Duration(ticks[4], ticks[5]);
                measurement = slot.Cpu with { FrameGpuMicroseconds = frame, PropGpuMicroseconds = props,
                    Status = frame.HasValue && props.HasValue ? D3D12PropMeasurementStatus.Retired : D3D12PropMeasurementStatus.Unavailable };
            }
            finally { D3D12_RANGE written = default; _results->Unmap(0, &written); }
            _slots[selected] = default;
            return true;
        }
        private double? Duration(ulong start, ulong end) => end < start ? null : (end - start) * 1_000_000d / _frequency;
        public void Dispose()
        {
            try { _allocationTrace?.Dispose(); }
            finally { Release(_results); Release(_heap); _results = null; _heap = null; }
        }
    }
}

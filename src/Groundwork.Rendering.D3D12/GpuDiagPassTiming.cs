using System.Diagnostics;
using System.Globalization;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

// LOCAL MEASUREMENT SWITCH, never committed. GROUNDWORK_DIAG_PASSES=<file> writes the GPU time of every pass without waiting for the GPU.
internal sealed unsafe partial class GpuDevice
{
    private const int DiagSlots = 8, DiagQueries = 32;
    private static readonly string? DiagFile = Environment.GetEnvironmentVariable("GROUNDWORK_DIAG_PASSES");
    private static readonly Lock DiagGate = new();
    private readonly record struct DiagFrame(ulong Sequence, ulong Fence, long Qpc, int Width, int Height, int OutputWidth, int OutputHeight,
        bool Foreground, bool Temporal, int Count);
    private readonly DiagFrame[] _diagFrames = new DiagFrame[DiagSlots];
    private readonly int[] _diagIds = new int[DiagSlots * DiagQueries];
    private ID3D12QueryHeap* _diagHeap;
    private ID3D12Resource* _diagResults;
    private ulong _diagFrequency;
    private int _diagActive = -1;
    private long _diagDropped;
    private List<string>? _diagRows;

    private void DiagBegin(ulong sequence, GpuTarget target, GpuTarget output)
    {
        if (DiagFile is null) return;
        if (_diagHeap == null)
        {
            ulong frequency = 0;
            Check(_queue->GetTimestampFrequency(&frequency), "Read diagnostic timestamp frequency");
            _diagFrequency = frequency;
            var description = new D3D12_QUERY_HEAP_DESC { Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP, Count = DiagSlots * DiagQueries };
            ID3D12QueryHeap* heap = null;
            Check(_device->CreateQueryHeap(&description, __uuidof<ID3D12QueryHeap>(), (void**)&heap), "Create diagnostic timestamp heap");
            _diagHeap = heap;
            _diagResults = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, Buffer(DiagSlots * DiagQueries * sizeof(ulong)),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _diagRows = new(65_536);
        }
        DiagCollect();
        _diagActive = -1;
        for (var slot = 0; slot < DiagSlots && _diagActive < 0; slot++)
            if (_diagFrames[slot].Fence == 0) _diagActive = slot;
        if (_diagActive < 0) { _diagDropped++; return; }
        _diagFrames[_diagActive] = new(sequence, 0, Stopwatch.GetTimestamp(), target.Width, target.Height, output.Width, output.Height,
            _recordingVolumeForeground, _recordingTemporalClouds, 0);
    }

    private void DiagMark(ID3D12GraphicsCommandList* commands, int id)
    {
        if (_diagActive < 0) return;
        ref var frame = ref _diagFrames[_diagActive];
        if (frame.Count == DiagQueries) return;
        var index = _diagActive * DiagQueries + frame.Count;
        _diagIds[index] = id;
        commands->EndQuery(_diagHeap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, (uint)index);
        frame = frame with { Count = frame.Count + 1 };
    }

    private void DiagEnd(ID3D12GraphicsCommandList* commands)
    {
        if (_diagActive < 0) return;
        DiagMark(commands, 0);
        var start = (uint)(_diagActive * DiagQueries);
        commands->ResolveQueryData(_diagHeap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, start, (uint)_diagFrames[_diagActive].Count,
            _diagResults, start * sizeof(ulong));
    }

    private void DiagSubmit(ulong fence)
    {
        if (_diagActive < 0) return;
        _diagFrames[_diagActive] = _diagFrames[_diagActive] with { Fence = fence };
        _diagActive = -1;
    }

    private void DiagCollect()
    {
        var completed = _fence == null ? 0 : _fence->GetCompletedValue();
        if (completed == ulong.MaxValue) return;
        for (var slot = 0; slot < DiagSlots; slot++)
        {
            var frame = _diagFrames[slot];
            if (frame.Fence == 0 || frame.Fence > completed) continue;
            var start = slot * DiagQueries;
            D3D12_RANGE range = new() { Begin = (nuint)(start * sizeof(ulong)), End = (nuint)((start + frame.Count) * sizeof(ulong)) };
            void* data = null;
            Check(_diagResults->Map(0, &range, &data), "Read diagnostic timestamps");
            var ticks = (ulong*)data + start;
            var row = new System.Text.StringBuilder().Append(CultureInfo.InvariantCulture,
                $"{frame.Qpc};{frame.Sequence};{frame.Width}x{frame.Height};{frame.OutputWidth}x{frame.OutputHeight};{(frame.Foreground ? 1 : 0)};{(frame.Temporal ? 1 : 0)};{(ticks[frame.Count - 1] - ticks[0]) * 1000d / _diagFrequency:F4}");
            for (var index = 0; index + 1 < frame.Count; index++)
                row.Append(CultureInfo.InvariantCulture, $";{_diagIds[start + index]}={(ticks[index + 1] - ticks[index]) * 1000d / _diagFrequency:F4}");
            D3D12_RANGE written = default;
            _diagResults->Unmap(0, &written);
            _diagRows!.Add(row.ToString());
            _diagFrames[slot] = default;
        }
    }

    private void DiagDispose()
    {
        if (_diagHeap == null) return;
        try
        {
            DiagCollect();
            var origin = Stopwatch.GetTimestamp() - (long)((DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds * Stopwatch.Frequency);
            lock (DiagGate)
                File.AppendAllLines(DiagFile!, [string.Create(CultureInfo.InvariantCulture,
                    $"# device rows={_diagRows!.Count} dropped={_diagDropped} limit={OpticalMaximumPixels} origin={origin} qpcFrequency={Stopwatch.Frequency}"), .. _diagRows!]);
        }
        finally
        {
            Release(_diagResults);
            Release(_diagHeap);
            _diagResults = null;
            _diagHeap = null;
        }
    }
}

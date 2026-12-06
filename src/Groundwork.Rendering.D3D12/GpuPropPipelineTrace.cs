using System.Runtime.CompilerServices;
using System.Text.Json;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private sealed partial class PropTiming
    {
        private readonly PipelineTrace? _pipelineTrace;

        // Diagnostic pipeline counters, read only through the existing retired
        // timestamp slot. No new waits, visibility readback or submission path.
        private sealed class PipelineTrace : IDisposable
        {
            private readonly record struct Sample(ulong Sequence, bool OpaquePresent, bool TransparentPresent, D3D12_QUERY_DATA_PIPELINE_STATISTICS Opaque,
                D3D12_QUERY_DATA_PIPELINE_STATISTICS Transparent, double? FrameUs, double? PropUs);
            private readonly Sample[] _samples = new Sample[4096];
            private readonly StreamWriter _output;
            private ID3D12QueryHeap* _heap;
            private ID3D12Resource* _readback;
            private int _count, _dropped;
            private bool _disposed;
            private static int ElementBytes => Unsafe.SizeOf<D3D12_QUERY_DATA_PIPELINE_STATISTICS>();
            internal static int ReadbackBytes => Capacity * 2 * ElementBytes;
            internal long RetainedUpperBoundBytes => _samples.Length * (long)Unsafe.SizeOf<Sample>() + 32768;

            internal static PipelineTrace? Create(ID3D12Device* device)
            {
                var path = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_PIPELINE_TRACE");
                if (string.IsNullOrEmpty(path)) return null;
                if (path.Length > 1024 || !Path.IsPathFullyQualified(path))
                    throw new ArgumentException("Prop pipeline trace requires an absolute diagnostic output path.");
                return new(device, path);
            }

            private PipelineTrace(ID3D12Device* device, string path)
            {
                _output = new(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read });
                try
                {
                    D3D12_QUERY_HEAP_DESC desc = new()
                    { Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_PIPELINE_STATISTICS, Count = Capacity * 2 };
                    ID3D12QueryHeap* heap = null;
                    Check(device->CreateQueryHeap(&desc, __uuidof<ID3D12QueryHeap>(), (void**)&heap), "Create prop pipeline query ring");
                    _heap = heap;
                    _readback = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                        Buffer((ulong)ReadbackBytes), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                }
                catch { Dispose(); throw; }
            }

            internal void Edge(ID3D12GraphicsCommandList* commands, int slot, bool transparent, bool end)
            {
                var index = (uint)(slot * 2 + (transparent ? 1 : 0));
                if (end) commands->EndQuery(_heap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_PIPELINE_STATISTICS, index);
                else commands->BeginQuery(_heap, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_PIPELINE_STATISTICS, index);
            }

            internal void Resolve(ID3D12GraphicsCommandList* commands, int slot, bool opaque, bool transparent)
            {
                if (opaque) ResolveOne(slot * 2);
                if (transparent) ResolveOne(slot * 2 + 1);
                void ResolveOne(int index) => commands->ResolveQueryData(_heap,
                    D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_PIPELINE_STATISTICS, (uint)index, 1, _readback, (ulong)(index * ElementBytes));
            }

            internal void Collect(int slot, ulong sequence, bool opaque, bool transparent, D3D12PropMeasurement timing)
            {
                if (_count == _samples.Length) { _dropped++; return; }
                D3D12_QUERY_DATA_PIPELINE_STATISTICS a = default, b = default;
                if (opaque || transparent)
                {
                    D3D12_RANGE range = new() { Begin = (nuint)(slot * 2 * ElementBytes), End = (nuint)((slot * 2 + 2) * ElementBytes) };
                    void* data = null;
                    Check(_readback->Map(0, &range, &data), "Read retired prop pipeline counters");
                    try
                    {
                        var statistics = (D3D12_QUERY_DATA_PIPELINE_STATISTICS*)data + slot * 2;
                        if (opaque) a = statistics[0];
                        if (transparent) b = statistics[1];
                    }
                    finally { D3D12_RANGE written = default; _readback->Unmap(0, &written); }
                }
                _samples[_count++] = new(sequence, opaque, transparent, a, b, timing.FrameGpuMicroseconds, timing.PropGpuMicroseconds);
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    using (_output)
                    {
                        _output.WriteLine("PROP PIPELINE TRACE " + JsonSerializer.Serialize(new
                        { pid = Environment.ProcessId, count = _count, dropped = _dropped, diagnosticOnly = true }));
                        for (var i = 0; i < _count; i++)
                        {
                            var sample = _samples[i];
                            _output.WriteLine("PROP PIPELINE SAMPLE " + JsonSerializer.Serialize(new
                            { sequence = sample.Sequence, frameUs = sample.FrameUs, propUs = sample.PropUs,
                                opaquePresent = sample.OpaquePresent, transparentPresent = sample.TransparentPresent,
                                opaque = Counters(sample.Opaque), transparent = Counters(sample.Transparent) }));
                        }
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    try { Console.Error.WriteLine("PROP PIPELINE TRACE FAILED: " + error.GetType().Name); }
                    catch (Exception reportError) when (reportError is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
                }
                finally { Release(_readback); Release(_heap); _readback = null; _heap = null; }
            }

            private static object Counters(D3D12_QUERY_DATA_PIPELINE_STATISTICS value) => new
            { value.IAVertices, value.IAPrimitives, value.VSInvocations, value.GSInvocations, value.GSPrimitives,
                value.CInvocations, value.CPrimitives, value.PSInvocations, value.HSInvocations, value.DSInvocations, value.CSInvocations };
        }
    }
}

using System.Diagnostics;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private readonly D3D12PipelineTrace? _pipelineTrace;

    private HRESULT CreateGraphicsState(D3D12_GRAPHICS_PIPELINE_STATE_DESC* description, ID3D12PipelineState** pipeline,
        string shader)
    {
        var started = StartPipeline();
        var result = _device->CreateGraphicsPipelineState(description, __uuidof<ID3D12PipelineState>(), (void**)pipeline);
        RecordPipeline(shader, started, result);
        return result;
    }

    private HRESULT CreateComputeState(D3D12_COMPUTE_PIPELINE_STATE_DESC* description, ID3D12PipelineState** pipeline,
        string shader)
    {
        var started = StartPipeline();
        var result = _device->CreateComputePipelineState(description, __uuidof<ID3D12PipelineState>(), (void**)pipeline);
        RecordPipeline(shader, started, result);
        return result;
    }

    private static long StartPipeline() => Stopwatch.GetTimestamp();

    private void RecordPipeline(string shader, long started, HRESULT result)
    {
        lock (ShaderComparison.Pipelines) ShaderComparison.Pipelines.Add((shader, Stopwatch.GetElapsedTime(started).TotalMilliseconds));
        _pipelineTrace?.Record(new(shader, started, Stopwatch.GetTimestamp(), result.Value));
    }
}

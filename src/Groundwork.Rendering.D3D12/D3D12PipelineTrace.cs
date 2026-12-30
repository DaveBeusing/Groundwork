using System.Diagnostics;

namespace Groundwork.Rendering.D3D12;

/// <summary>One call that created a pipeline state, in the system QPC clock domain.</summary>
/// <param name="Shader">Embedded name of the pixel or compute shader. Variants with another target format share it.</param>
public readonly record struct D3D12PipelineMarker(string Shader, long StartedQpc, long FinishedQpc, int HResult);

/// <summary>A fixed-size, opt-in buffer of pipeline creation times of all attached renderers.</summary>
/// <remarks>A driver compiles a pipeline that it does not know yet inside this call, or later in a frame.
/// The buffer keeps its earliest records and counts every discarded record.</remarks>
public sealed class D3D12PipelineTrace
{
    private const int MaximumCapacity = 4096;
    private readonly Lock _gate = new();
    private readonly D3D12PipelineMarker[] _records;
    private int _count;
    private long _dropped;

    public D3D12PipelineTrace(int capacity = 512)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, MaximumCapacity);
        _records = new D3D12PipelineMarker[capacity];
    }

    /// <summary>The frequency of the system QPC timestamps.</summary>
    public static long QpcFrequency => Stopwatch.Frequency;

    /// <summary>Copy retained records and return the number discarded due to capacity.</summary>
    public D3D12PipelineMarker[] Read(out long dropped)
    {
        lock (_gate)
        {
            dropped = _dropped;
            return _records.AsSpan(0, _count).ToArray();
        }
    }

    internal void Record(in D3D12PipelineMarker marker)
    {
        lock (_gate)
        {
            if (_count == _records.Length)
                _dropped++;
            else
                _records[_count++] = marker;
        }
    }
}

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12Renderer
{
    private readonly Lock _propMeasurementGate = new();
    private D3D12PropMeasurement _lastPropMeasurement;
    private bool _hasPropMeasurement;

    /// <summary>Reads the latest retired diagnostic sample without accessing the driver.</summary>
    /// <remarks>Opt in with EnablePropMeasurements. Sequence identifies the submitted frame;
    /// Epoch echoes the volume renderer epoch, or is one for a fixed mesh renderer.
    /// Unavailable samples must not be interpreted as zero GPU time.</remarks>
    public bool TryReadPropMeasurement(out D3D12PropMeasurement measurement)
    {
        lock (_propMeasurementGate)
        {
            measurement = _lastPropMeasurement;
            return _hasPropMeasurement;
        }
    }

    private void CollectPropMeasurements(GpuDevice gpu)
    {
        if (!_diagnosticsOptions.EnablePropMeasurements && _diagnosticsOptions.FrameMeasurements is null) return;
        // Bounded ring drain; only this owner thread accesses native query results.
        for (int i = 0; i < 9 && gpu.TryCollectMeasurements(out var sample, out var frame); i++)
        {
            if (_diagnosticsOptions.EnablePropMeasurements) lock (_propMeasurementGate)
            {
                _lastPropMeasurement = sample;
                _hasPropMeasurement = true;
            }
            _diagnosticsOptions.FrameMeasurements?.Record(frame);
        }
    }
}

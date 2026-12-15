using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12Renderer
{
    // Metadata read only: no preparation, mesh scan, terrain query or renderer height cache.
    // Existing IsCurrentOpticalCoverage remains the final BeforeExecute authority.
    internal bool TryReadCurrentGroundFogField(in RenderFrame frame, VolumeOpticalCoverage expected,
        Span<float> upperAltitudes, out NorthGroundFogFootprint footprint, out ushort validMask)
    {
        lock (_volumeGate)
        {
            footprint = default;
            validMask = 0;
            return TryReadCurrentOpticalCoverage(frame, out var actual) && ReferenceEquals(actual, expected) &&
                _volumeInstalled is { } installed &&
                installed.TryCopyPreparedGroundFogCoverage(upperAltitudes, out footprint, out validMask);
        }
    }
}

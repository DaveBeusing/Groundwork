using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12Renderer
{
    private WeakReference<VolumeFrameRegistration>? _opticalPreparedRegistration;
    private VolumeOpticalCoverage? _opticalPreparedCoverage;
    // The terrain that replaces the installed one has its own slot, because the old terrain still draws until then.
    private WeakReference<VolumeFrameRegistration>? _opticalNextRegistration;
    private VolumeOpticalCoverage? _opticalNextCoverage;

    // Called on the camera-submission path, before waking the GPU owner. Scans and
    // allocations belong to this explicit preparation, never command recording.
    private void PrepareVolumeOpticalCoverage(VolumeFrameRegistration registration)
    {
        if (_opticalNextRegistration?.TryGetTarget(out var next) == true && ReferenceEquals(next, registration))
        {
            _opticalPreparedRegistration = _opticalNextRegistration;
            _opticalPreparedCoverage = _opticalNextCoverage;
            _opticalNextRegistration = null;
            _opticalNextCoverage = null;
        }
        var same = _opticalPreparedRegistration?.TryGetTarget(out var existing) == true &&
            ReferenceEquals(existing, registration);
        if (same && _opticalPreparedCoverage is not null) return;
        if (!same)
        {
            _opticalPreparedCoverage = null;
            _opticalPreparedRegistration = new(registration);
        }
        if (registration.TryGetOpticalCoverage(out var prepared)) _opticalPreparedCoverage = prepared;
    }

    // The first frame of new terrain arrives together with it. Without this its sky would lack clouds, aurora and fog.
    private void PrepareNextVolumeOpticalCoverage(VolumeFrameRegistration registration)
    {
        _opticalNextRegistration = new(registration);
        _opticalNextCoverage = registration.TryGetOpticalCoverage(out var prepared) ? prepared : null;
    }

    private VolumeOpticalCoverage? PreparedOpticalCoverage(VolumeFrameRegistration installed) =>
        _opticalPreparedRegistration?.TryGetTarget(out var current) == true && ReferenceEquals(current, installed)
            ? _opticalPreparedCoverage
            : _opticalNextRegistration?.TryGetTarget(out var next) == true && ReferenceEquals(next, installed)
                ? _opticalNextCoverage : null;

    internal bool TryReadCurrentOpticalCoverage(in RenderFrame frame, out VolumeOpticalCoverage? coverage)
    {
        lock (_volumeGate)
        {
            coverage = null;
            if (frame.Scene is not { } scene || scene.PropOrigin is not { } origin ||
                _volumeInstalled is not { } installed || !CanDrawVolume(frame) ||
                PreparedOpticalCoverage(installed) is not { } prepared || prepared.Terrain != installed.Info)
                return false;
            var actual = installed.Info.View.Frame.Origin;
            if (origin != new PropPoint(actual.X, actual.Y, actual.Z)) return false;
            coverage = prepared;
            return true;
        }
    }

    // Also returns the bounds of a distant sheet that the same registration draws, or null without one.
    internal bool TryReadCurrentOpticalCoverage(in RenderFrame frame, out VolumeOpticalCoverage? coverage,
        out DistantTerrainBounds? distant)
    {
        lock (_volumeGate)
        {
            distant = null;
            if (!TryReadCurrentOpticalCoverage(frame, out coverage))
                return false;
            _volumeDistant.TryGetValue(_volumeInstalled!, out distant);
            return true;
        }
    }

    internal bool ProveCurrentOpticalNearClearance(in RenderFrame frame, VolumeOpticalCoverage coverage,
        PropPoint camera, double radius)
    {
        lock (_volumeGate)
            return TryReadCurrentOpticalCoverage(frame, out var actual) && ReferenceEquals(actual, coverage) &&
                _volumeInstalled!.TryProveOpticalNearClearance(coverage,
                    new PlanetVector(camera.X, camera.Y, camera.Z), radius);
    }

    internal bool IsCurrentOpticalCoverage(VolumeOpticalCoverage coverage)
    {
        lock (_volumeGate)
            return _volume is not null && _volumeInstalled is { } installed &&
                ReferenceEquals(coverage, PreparedOpticalCoverage(installed)) && installed.Info == coverage.Terrain &&
                VolumeAdmissionOpen && _volume.IsCurrentFrame(installed);
    }
}

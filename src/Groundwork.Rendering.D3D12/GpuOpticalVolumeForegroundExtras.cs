using System.Numerics;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private bool TryPrepareVolumeForegroundExtras(GpuTarget target, in RenderFrame frame,
        D3D12Renderer owner, in VolumeOpticalAdmission admission,
        out D3D12VolumeOpticalAdmissionReason reason)
    {
        reason = D3D12VolumeOpticalAdmissionReason.UnsupportedProfile;
        if (frame.Sky is not { } sky || frame.Scene is not { PropOrigin: { } origin } scene)
            return false;
        // The first native foreground slice provides depth-clipped cloud/atmosphere
        // transport. A nonempty local medium stays unsupported until its shader
        // lookup and integration are implemented; never silently drop requested fog.
        if (sky.GroundFog is { } requested && !GroundFogNativeConstants.IsEmpty(requested))
            return false;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)target.Width / target.Height, scene.NearPlane, scene.FarPlane);
        var coverage = admission.Coverage;
        var scale = coverage.Descriptor.CellSizeMeters;
        var minimum = coverage.FineMinimum;
        var maximum = coverage.FineMaximum;
        var fineMin = new PropPoint(Math.BitIncrement(minimum.X * scale),
            Math.BitIncrement(minimum.Y * scale), Math.BitIncrement(minimum.Z * scale));
        var fineMax = new PropPoint(Math.BitDecrement(maximum.X * scale),
            Math.BitDecrement(maximum.Y * scale), Math.BitDecrement(maximum.Z * scale));
        reason = D3D12VolumeOpticalAdmissionReason.RasterDomainUnsupported;
        if (!GpuOpticalRasterCoverage.TryCreateForegroundDepthBounds(admission.Rays, origin,
                projection, sky.PlanetRadiusMeters, fineMin, fineMax, target.Width, target.Height,
                out var depth)) return false;
        reason = D3D12VolumeOpticalAdmissionReason.CurrentSourceUnavailable;
        if (!owner.TryReadCurrentOpticalCoverage(frame, out var actual) ||
            !ReferenceEquals(actual, coverage)) return false;
        reason = D3D12VolumeOpticalAdmissionReason.OptionalResourcesUnavailable;
        if (_volumeOpticalMapped == null) return false;
        var extras = _volumeOpticalMapped + _nextFrame * VolumeOpticalConstantStride + 560;
        new Span<byte>(extras, 208).Clear();
        *(VolumeForegroundDepthConstants*)(extras + 128) = depth;
        reason = D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples;
        return true;
    }
}

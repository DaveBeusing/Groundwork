using System.Numerics;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // Like the depth of the session globe, but ground fog applies.
    private const float WholeGroundDepthMarker = 3;
    private bool _compositeOwnsOpaque;

    internal bool DrawsHiddenWorldForTests { get; set; }

    /// <summary>Whether the composite replaces every opaque pixel completely, because each one has a proven distance.
    /// This is so over the globe and with ground to the horizon. The replayed world then stays hidden and only its sky is
    /// drawn, which shows through where a clear pixel has no full proof. Elsewhere opaque pixels outside the proof show the replay.</summary>
    private bool ReadCompositeOwnsOpaque(in RenderFrame frame, D3D12Renderer? owner)
    {
        if (!_recordingVolumeForeground || !UsesSceneColor || DrawsHiddenWorldForTests) return false;
        ref readonly var admission = ref _volumeOpticalAdmission;
        return admission.SessionGlobe || admission.OpaqueInsideAtmosphere && owner is not null && frame.Scene is { } scene &&
            owner.TryReadCurrentOpticalCoverage(frame, out var coverage, out var distant) &&
            ReferenceEquals(coverage, admission.Coverage) && GroundCompletesScene(distant, admission.Rays, scene);
    }

    private static bool GroundCompletesScene(D3D12Renderer.DistantTerrainBounds? distant, in OpticalRasterRays rays,
        in RenderScene scene) => distant?.CompletesScene(new(rays.Eye.X, rays.Eye.Y, rays.Eye.Z), scene.FarPlane) == true;

    // Ground to the horizon proves every distance, so the composite covers the whole replay below it.
    private bool _foregroundCoversWholeGround;

    private bool TryPrepareVolumeForegroundExtras(GpuTarget target, in RenderFrame frame,
        D3D12Renderer owner, in VolumeOpticalAdmission admission,
        out D3D12VolumeOpticalAdmissionReason reason)
    {
        reason = D3D12VolumeOpticalAdmissionReason.UnsupportedProfile;
        if (frame.Sky is not { } sky || frame.Scene is not { PropOrigin: { } origin } scene)
            return false;
        GroundFogNativeConstants fog = default;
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
        reason = D3D12VolumeOpticalAdmissionReason.CurrentSourceUnavailable;
        if (!owner.TryReadCurrentOpticalCoverage(frame, out var actual, out var distant) ||
            !ReferenceEquals(actual, coverage)) return false;
        var completesScene = _foregroundCoversWholeGround = GroundCompletesScene(distant, admission.Rays, scene);
        // The pass plan already left out the replayed world for the ground that was current then.
        if (_compositeOwnsOpaque && !completesScene) return false;
        if (distant is not null)
            (fineMin, fineMax) = distant.ExpandForegroundSupport(fineMin, fineMax, scale);
        reason = D3D12VolumeOpticalAdmissionReason.RasterDomainUnsupported;
        if (!GpuOpticalRasterCoverage.TryCreateForegroundDepthBounds(admission.Rays, origin,
                projection, sky.PlanetRadiusMeters, fineMin, fineMax, target.Width, target.Height,
                out var depth)) return false;
        if (completesScene)
            depth = new(default, default, new(projection.M33, projection.M43 / sky.PlanetRadiusMeters, WholeGroundDepthMarker, 0),
                default, default);
        if (sky.GroundFog is { } requested && !GroundFogNativeConstants.IsEmpty(requested))
        {
            // Metadata only: preparation/triangle scans are never performed here.
            // Missing prepared terrain is the shared provider's zero local medium,
            // not an empty-space proof or authority to expand optical coverage.
            Span<float> heights = stackalloc float[16];
            if (owner.TryReadCurrentGroundFogField(frame, coverage, heights,
                    out var footprint, out var mask) && mask != 0)
            {
                reason = D3D12VolumeOpticalAdmissionReason.UnsupportedProfile;
                if (!GroundFogNativeConstants.TryCreate(requested, sky.PlanetRadiusMeters,
                        footprint, heights, mask, out fog)) return false;
            }
        }
        reason = D3D12VolumeOpticalAdmissionReason.OptionalResourcesUnavailable;
        if (_volumeOpticalMapped == null) return false;
        var extras = _volumeOpticalMapped + _nextFrame * VolumeOpticalConstantStride + 560;
        // Reset the complete prepared tail on every frame, including a disabled
        // prefix certificate. The composite preserves this tail when clearing
        // its original560-byte prefix; no prior frame can lend authority.
        new Span<byte>(extras, VolumeOpticalConstantStride - 560).Clear();
        *(GroundFogNativeConstants*)extras = fog;
        *(VolumeForegroundDepthConstants*)(extras + 128) = depth;
        if (admission.PrefixPlanes.IsValid)
            *(OpticalRasterPrefixPlanes*)(extras + VolumePrefixPlaneOffset - 560) = admission.PrefixPlanes;
        reason = D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples;
        return true;
    }
}

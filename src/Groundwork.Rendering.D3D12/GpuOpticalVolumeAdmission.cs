using System.Numerics;
using Groundwork.Voxels;
using OpticalOpaqueSnapshot = Groundwork.Rendering.D3D12.D3D12PropCells.OpticalOpaqueSnapshot;

namespace Groundwork.Rendering.D3D12;

internal unsafe struct VolumeOpticalAdmission
{
    internal OpticalRasterRays Rays;
    internal OpticalRasterPrefixPlanes PrefixPlanes;
    internal VolumeOpticalCoverage Coverage;
    internal D3D12Renderer Owner;
    internal OpticalOpaqueSnapshot? Props;
    // The foreground frame draws no prop because the props are not ready. Props stays unset.
    internal bool OmitsProps;
    // The immutable globe of the session. Owner, coverage and props stay unset.
    internal bool SessionGlobe;
    // Every ray to an opaque pixel then crosses the outer shell of the media, so the composite draws it.
    internal bool OpaqueInsideAtmosphere;
    private fixed uint _words[GpuOpticalRasterCoverage.WordCount];

    internal void SetTileWords(ReadOnlySpan<uint> words)
    {
        if (words.Length != GpuOpticalRasterCoverage.WordCount)
            throw new ArgumentException("The complete fixed tile mask is required.", nameof(words));
        fixed (uint* destination = _words)
            words.CopyTo(new Span<uint>(destination, GpuOpticalRasterCoverage.WordCount));
    }

    internal void CopyTileWordsTo(Span<uint> destination)
    {
        fixed (uint* source = _words)
            new ReadOnlySpan<uint>(source, GpuOpticalRasterCoverage.WordCount).CopyTo(destination);
    }
}

internal sealed unsafe partial class GpuDevice
{
    private bool TryAdmitVolumeOptical(GpuTarget target, in RenderFrame frame, D3D12Renderer? owner,
        out VolumeOpticalAdmission admission, bool foreground = false)
    {
        admission = default;
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.UnsupportedProfile;
        if (!frame.IsValid || owner is null || frame.Sky is not { Optical: { VolumeSky: true, ReferenceBody: false, Exposure: 1 } } sky ||
            !sky.IsValid || !sky.Optical.Value.IsValid ||
            (sky.Aurora is null && !sky.HasClouds && (!foreground || sky.GroundFog is null)) ||
            foreground && (!_volumeForegroundOpticalPreview || !sky.Optical.Value.VolumeForeground) ||
            frame.Scene is not { PropOrigin: { } origin } scene ||
            scene.World != Matrix4x4.Identity || !TwilightPreviewEnabledForTests || SkyLookupPrototypeEnabledForTests)
            return false;
        if (sky.Clouds is { } requestedCloud && !CloudNativeProfileIsSupported(requestedCloud, sky.PlanetRadiusMeters))
            return false;
        if (sky.CloudLayers.HasValue && !UsesSceneColor) return false;
        if (sky.HasClouds && scene.Sunlight is { } sunlight &&
            Vector3.DistanceSquared(Vector3.Normalize(sunlight.Direction), sky.SunDirection) > .000001f) return false;
        var omitsProps = foreground && PropStream is { } loading && (_missesPropMaterials || PropsCannotDrawYet(loading));
        // A terrain-only frame has no prop position arithmetic to authenticate.
        // Any actual prop stream still requires both exact compiled variants.
        if (PropStream is not null && !omitsProps && !_precisePropPositionVerified) return false;
        var preciseProps = new PropPrecisePositionContext(origin);
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.CurrentSourceUnavailable;
        if (!owner.TryReadCurrentOpticalCoverage(frame, out var coverage, out var distant) || coverage is null) return false;
        if (sky.PlanetRadiusMeters != coverage.Descriptor.RadiusMeters) return false;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)target.Width / target.Height, scene.NearPlane, scene.FarPlane);
        var scale = coverage.Descriptor.CellSizeMeters;
        // Initial finite raster profile: unchanged +/-32768 metre bounds authenticate
        // the native-only 1/16m conversion reserve added to near clearance below.
        if (scale is < .25 or > 4) return false;
        var minimum = coverage.FineMinimum;
        var maximum = coverage.FineMaximum;
        var fineMin = new PropPoint(Math.BitIncrement(minimum.X * scale), Math.BitIncrement(minimum.Y * scale),
            Math.BitIncrement(minimum.Z * scale));
        var fineMax = new PropPoint(Math.BitDecrement(maximum.X * scale), Math.BitDecrement(maximum.Y * scale),
            Math.BitDecrement(maximum.Z * scale));
        // The entire authenticated plan, not just a ray prefix, bounds terrain
        // vertex-shader dot operands. Include the same conservative meshing halo.
        var planMin = coverage.Terrain.Minimum.Vertex(0, 0, 0);
        var planMax = new LatticeBrick(coverage.Terrain.Minimum.X + coverage.Terrain.Width,
            coverage.Terrain.Minimum.Y + coverage.Terrain.Width,
            coverage.Terrain.Minimum.Z + coverage.Terrain.Width).Vertex(0, 0, 0);
        var vertexMin = new PropPoint(Math.BitDecrement((planMin.X - 8d) * scale),
            Math.BitDecrement((planMin.Y - 8d) * scale), Math.BitDecrement((planMin.Z - 8d) * scale));
        var vertexMax = new PropPoint(Math.BitIncrement((planMax.X + 8d) * scale),
            Math.BitIncrement((planMax.Y + 8d) * scale), Math.BitIncrement((planMax.Z + 8d) * scale));
        var opaqueRadius = coverage.MeshOuterRadiusMeters;
        if (distant is not null)
        {
            // The coarse sheet is drawn outside the authenticated plan. It is opaque and enters every bound.
            opaqueRadius = Math.Max(opaqueRadius, distant.OuterRadiusMeters);
            vertexMin = new(Math.Min(vertexMin.X, distant.Minimum.X), Math.Min(vertexMin.Y, distant.Minimum.Y),
                Math.Min(vertexMin.Z, distant.Minimum.Z));
            vertexMax = new(Math.Max(vertexMax.X, distant.Maximum.X), Math.Max(vertexMax.Y, distant.Maximum.Y),
                Math.Max(vertexMax.Z, distant.Maximum.Z));
        }
        Span<uint> words = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.RasterDomainUnsupported;
        // First derive the actual camera. Actor bounds can only enlarge the envelope on the second call.
        if (!GpuOpticalRasterCoverage.TryCreate(scene.View, projection, origin, fineMin, fineMax,
                opaqueRadius, target.Width, target.Height, words, out var rays, out var firstRasterTrace,
                sky.PlanetRadiusMeters, vertexMin, vertexMax))
            return false;
        var eye = new PropPoint(rays.Eye.X, rays.Eye.Y, rays.Eye.Z);
        OpticalOpaqueSnapshot? props = null;
        var propOuterRadius = 0d;
        if (!omitsProps && PropStream is { } stream)
        {
            _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.ActorCoverageUnavailable;
            OpticalOpaqueSnapshot snapshot;
            PropOpticalRefusalReason refusal;
            uint overlapModel = 0;
            PropOpticalOverlapObservation overlapObservation = default;
            // The foreground composite reads the depth of each pixel. It needs bounds of what this frame can draw,
            // not a complete scene around a free camera.
            if (!(foreground
                    ? stream.TryGetDrawnOpaqueBounds(coverage.Descriptor.WorldId, coverage.Terrain, eye, preciseProps,
                        out snapshot, out refusal)
                    : stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(coverage.Descriptor.WorldId, coverage.Terrain,
                        eye, 0, preciseProps, out snapshot, out refusal, out overlapModel, out overlapObservation)))
            {
                _volumeOpticalReason = VolumeActorRefusalReason(refusal, nearClearance: false);
                _volumeOpticalOverlapModel = refusal == PropOpticalRefusalReason.CameraBoundsOverlap ? overlapModel : 0;
                _volumeOpticalOverlapObservation = refusal == PropOpticalRefusalReason.CameraBoundsOverlap ? overlapObservation : default;
                return false;
            }
            props = snapshot;
            propOuterRadius = snapshot.OuterRadiusMeters;
            opaqueRadius = Math.Max(opaqueRadius, snapshot.OuterRadiusMeters);
            var extent = snapshot.VertexExtentMeters;
            if (!double.IsFinite(extent) || extent < 0)
            {
                _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.ActorInitialInvalidGeometry;
                return false;
            }
            vertexMin = new(Math.Min(vertexMin.X, Math.BitDecrement(eye.X - extent)),
                Math.Min(vertexMin.Y, Math.BitDecrement(eye.Y - extent)),
                Math.Min(vertexMin.Z, Math.BitDecrement(eye.Z - extent)));
            vertexMax = new(Math.Max(vertexMax.X, Math.BitIncrement(eye.X + extent)),
                Math.Max(vertexMax.Y, Math.BitIncrement(eye.Y + extent)),
                Math.Max(vertexMax.Z, Math.BitIncrement(eye.Z + extent)));
        }
        var inner = double.PositiveInfinity;
        var outer = (double)sky.PlanetRadiusMeters;
        if (sky.Aurora is { } aurora)
        {
            outer = (double)sky.PlanetRadiusMeters + aurora.BaseAltitudeMeters + aurora.ThicknessMeters;
            if (aurora.Activity > 0 && aurora.EmissionRadiance > 0)
                inner = (double)sky.PlanetRadiusMeters + aurora.BaseAltitudeMeters;
        }
        if (sky.HasClouds)
        {
            // Even a zero-coverage cloud request keeps this same transport branch and domain,
            // avoiding weather-driven switches between distinct atmosphere approximations.
            var clouds = sky.CloudRadiiMeters;
            inner = Math.Min(inner, clouds.Base);
            outer = Math.Max(Math.Max(outer, sky.AtmosphereRadiusMeters), clouds.Top);
        }
        // D3D's <=1 ULP sqrt/reciprocal and <=0.5 ULP basic operations, with
        // precise authority expressions, fit the conservative 256*u*outer ledger.
        // Eight cells is at least 2m in this finite profile; the ledger is <=1m.
        var reserve = Math.Max(8 * scale, Math.BitIncrement(Math.ScaleB(outer, -16)));
        _volumeOpticalReason = sky.HasClouds
            ? D3D12VolumeOpticalAdmissionReason.CloudSourceOverlapsGeometry
            : D3D12VolumeOpticalAdmissionReason.SourceOverlapsAurora;
        // Both endpoints of any opaque-hit segment are below the source shell. This profile
        // cannot silently drop foreground Aurora for an exterior eye or an outlying actor.
        if (!foreground && !(rays.EyeRadiusUpperBound < Math.BitDecrement(inner - reserve) &&
              opaqueRadius < Math.BitDecrement(inner - reserve))) return false;
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.RasterDomainUnsupported;
        OpticalRasterPrefixPlanes prefixPlanes = default;
        D3D12VolumeOpticalRasterTrace finalRasterTrace;
        bool classified = foreground
            ? GpuOpticalRasterCoverage.TryCreate(scene.View, projection, origin, fineMin, fineMax,
                opaqueRadius, target.Width, target.Height, words, out rays, out finalRasterTrace, out prefixPlanes,
                sky.PlanetRadiusMeters, vertexMin, vertexMax)
            : GpuOpticalRasterCoverage.TryCreate(scene.View, projection, origin, fineMin, fineMax,
                opaqueRadius, target.Width, target.Height, words, out rays, out finalRasterTrace,
                sky.PlanetRadiusMeters, vertexMin, vertexMax);
        if (!classified) return false;
        var clearance = Math.Max(rays.NearClearanceRadiusMeters,
            Math.BitIncrement((double)scene.NearPlane *
                (Length(rays.Forward) + Length(rays.Right) + Length(rays.Up))));
        // Existing authenticated +/-32768 world/origin/vertex profile bounds
        // canonical-to-uploaded terrain displacement below 1/16m. Keep the
        // complete matrix-derived radius and add this native-only reserve outward.
        clearance = Math.BitIncrement(clearance + 1d / 16);
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.NearClipCoverageUnavailable;
        if (!owner.ProveCurrentOpticalNearClearance(frame, coverage, eye, clearance)) return false;
        if (!foreground && props is { } initial)
        {
            _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.ActorCoverageUnavailable;
            if (!initial.Stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(coverage.Descriptor.WorldId, coverage.Terrain,
                    eye, clearance, preciseProps, out var final, out var refusal, out var overlapModel, out var overlapObservation))
            {
                _volumeOpticalReason = VolumeActorRefusalReason(refusal, nearClearance: true);
                _volumeOpticalOverlapModel = refusal == PropOpticalRefusalReason.CameraBoundsOverlap ? overlapModel : 0;
                _volumeOpticalOverlapObservation = refusal == PropOpticalRefusalReason.CameraBoundsOverlap ? overlapObservation : default;
                return false;
            }
            if (final.Version != initial.Version || final.Publication != initial.Publication)
            {
                _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.ActorPublicationChanged;
                return false;
            }
            props = final;
        }
        var any = false;
        foreach (var word in words) any |= word != 0;
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles;
        // Copy both actual classifiers only after all existing currentness/near guards.
        // Observe admitted frames too, including foreground with no certified sky tiles.
        // No admission predicate reads this diagnostic value.
        _volumeOpticalRasterObservation = D3D12VolumeOpticalRasterObservation.Create(
            firstRasterTrace, finalRasterTrace, props.HasValue, propOuterRadius);
        if (!any && !foreground) return false;
        admission = new() { Rays = rays, PrefixPlanes = prefixPlanes,
            Coverage = coverage, Owner = owner, Props = props, OmitsProps = omitsProps,
            OpaqueInsideAtmosphere = opaqueRadius < sky.AtmosphereRadiusMeters - reserve };
        admission.SetTileWords(words);
        return true;

        static double Length(Vector3 v) => Math.BitIncrement(Math.Sqrt(
            Math.BitIncrement((double)v.X * v.X + (double)v.Y * v.Y + (double)v.Z * v.Z)));
    }

    // Only maps the first already-evaluated refusal. It does not evaluate another predicate or scan.
    internal static D3D12VolumeOpticalAdmissionReason VolumeActorRefusalReason(PropOpticalRefusalReason reason,
        bool nearClearance) => reason switch
    {
        PropOpticalRefusalReason.PublicationMismatch => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearPublicationMismatch
            : D3D12VolumeOpticalAdmissionReason.ActorInitialPublicationMismatch,
        PropOpticalRefusalReason.InvalidState => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearStateUnavailable
            : D3D12VolumeOpticalAdmissionReason.ActorInitialStateUnavailable,
        PropOpticalRefusalReason.PendingWork => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearPendingWork
            : D3D12VolumeOpticalAdmissionReason.ActorInitialPendingWork,
        PropOpticalRefusalReason.IncompleteCoveredCell => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearIncompleteCoveredCell
            : D3D12VolumeOpticalAdmissionReason.ActorInitialIncompleteCoveredCell,
        PropOpticalRefusalReason.MissingCoveredDisposition => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearMissingDisposition
            : D3D12VolumeOpticalAdmissionReason.ActorInitialMissingDisposition,
        PropOpticalRefusalReason.IncompleteResidentCell => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearIncompleteResidentCell
            : D3D12VolumeOpticalAdmissionReason.ActorInitialIncompleteResidentCell,
        PropOpticalRefusalReason.UnclassifiedModel => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearUnclassifiedModel
            : D3D12VolumeOpticalAdmissionReason.ActorInitialUnclassifiedModel,
        PropOpticalRefusalReason.InvalidGeometry => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearInvalidGeometry
            : D3D12VolumeOpticalAdmissionReason.ActorInitialInvalidGeometry,
        PropOpticalRefusalReason.CameraBoundsOverlap => nearClearance
            ? D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap
            : D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap,
        _ => D3D12VolumeOpticalAdmissionReason.ActorCoverageUnavailable,
    };

    private bool VolumeOpticalAdmissionIsCurrent()
    {
        if (!_recordingVolumeOptical) return true;
        var admitted = _volumeOpticalAdmission;
        if (admitted.SessionGlobe) return PropStream is null;
        return admitted.Owner.IsCurrentOpticalCoverage(admitted.Coverage) &&
            (admitted.Props is not { } props || props.Stream.MatchesOpticalSnapshot(props,
                admitted.Coverage.Descriptor.WorldId, admitted.Coverage.Terrain));
    }
}

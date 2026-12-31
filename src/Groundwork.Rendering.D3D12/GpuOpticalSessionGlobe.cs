using System.Numerics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Admission of clouds and aurora over the immutable globe of an orbital session renderer.
/// The globe is the whole drawn scene, so its depth buffer holds every occluder and needs no fine coverage proof.</summary>
internal sealed unsafe partial class GpuDevice
{
    // Terrain below this share of the radius is not expected. It bounds the farthest visible terrain.
    private const double SessionGlobeInnerShare = 0.9;
    // VolumeForeground.hlsli reads the depth as a plain perspective depth.
    private const float SessionGlobeDepthMarker = 2;
    private readonly bool _drawsSessionGlobe;

    internal bool DrawsHiddenGlobeWaterForTests { get; set; }

    // Over the globe the composite replaces every opaque pixel completely, because each one has a proven distance.
    // The replay below it then stays hidden, so it needs no water. Elsewhere pixels outside the proof show the replay.
    // Only its alpha stays, the mark of point sources. The sea is not higher than the planet radius of the sky, so rays
    // to it meet no stars.
    private bool CompositeOwnsOpaque => _recordingVolumeForeground && _volumeOpticalAdmission.SessionGlobe &&
        !DrawsHiddenGlobeWaterForTests;

    private bool DrawsSessionGlobe(D3D12Renderer? owner) => owner?.DrawsSessionGlobe ?? _drawsSessionGlobe;

    private bool TryAdmitSessionGlobe(GpuTarget target, in RenderFrame frame, out VolumeOpticalAdmission admission)
    {
        admission = default;
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.UnsupportedProfile;
        if (!frame.IsValid || !UsesSceneColor || PropStream is not null || ActiveMeshGeometry is null ||
            frame.Sky is not { Optical: { VolumeSky: true, VolumeForeground: true, Exposure: 1 } profile } sky ||
            !sky.HasClouds && sky.Aurora is null ||
            sky.Clouds is { } cloud && !CloudNativeProfileIsSupported(cloud, sky.PlanetRadiusMeters) ||
            frame.Scene is not { PropOrigin: null } scene || scene.World != Matrix4x4.Identity)
            return false;
        var forward = Vector3.Normalize(sky.Forward);
        var right = Vector3.Normalize(Vector3.Cross(forward, sky.Up));
        var up = Vector3.Cross(right, forward);
        // The meshes are planet-centred. The comparison with the sky eye also detects a caller with another origin.
        if (!OpticalViewMatchesSky(scene, sky with { Up = up }, profile.SceneOrigin ?? new PropPoint(0, 0, 0), null))
            return false;
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.RasterDomainUnsupported;
        // Terrain behind the far plane would look like sky, with clouds behind the planet. It stays below every medium.
        var highest = sky.Aurora is { } aurora
            ? Math.Min(sky.CloudRadiiMeters.Base, (double)sky.PlanetRadiusMeters + aurora.BaseAltitudeMeters)
            : sky.CloudRadiiMeters.Base;
        if (scene.FarPlane < FarthestSessionTerrain(sky.EyeMeters, (double)sky.PlanetRadiusMeters, highest))
            return false;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)target.Width / target.Height, scene.NearPlane, scene.FarPlane);
        admission = new()
        {
            SessionGlobe = true,
            Rays = new(sky.EyeMeters, forward, right / projection.M11, up / projection.M22,
                new(2f / target.Width, -2f / target.Height), new(-1, 1))
            { ClipUniform = scene.World * scene.View * projection },
        };
        Span<uint> words = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        words.Fill(uint.MaxValue);
        admission.SetTileWords(words);
        return true;
    }

    /// <summary>Longest straight line from the eye over the inner radius to terrain below the media.</summary>
    internal static double FarthestSessionTerrain(Vector3 eye, double planetRadius, double highest)
    {
        var inner = planetRadius * SessionGlobeInnerShare;
        var eyeSquared = (double)eye.X * eye.X + (double)eye.Y * eye.Y + (double)eye.Z * eye.Z;
        return Math.Sqrt(Math.Max(0, eyeSquared - inner * inner)) + Math.Sqrt(Math.Max(0, highest * highest - inner * inner));
    }

    private bool TryPrepareSessionGlobeExtras(in RenderFrame frame, out D3D12VolumeOpticalAdmissionReason reason)
    {
        reason = D3D12VolumeOpticalAdmissionReason.OptionalResourcesUnavailable;
        if (_volumeOpticalMapped == null) return false;
        var scene = frame.Scene!.Value;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, 1, scene.NearPlane, scene.FarPlane);
        var extras = _volumeOpticalMapped + _nextFrame * VolumeOpticalConstantStride + 560;
        // No fog and no prefix planes. A former frame must not leave any here.
        new Span<byte>(extras, VolumeOpticalConstantStride - 560).Clear();
        *(VolumeForegroundDepthConstants*)(extras + 128) = new(default, default,
            new(projection.M33, projection.M43 / frame.Sky!.Value.PlanetRadiusMeters, SessionGlobeDepthMarker, 0), default, default);
        reason = D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples;
        return true;
    }
}

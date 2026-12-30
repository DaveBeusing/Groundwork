namespace Groundwork.Rendering;

/// <summary>Opt-in scene-linear, full-frame optical composition. Quality fixes work before recording.</summary>
/// <param name="Exposure">Shared exposure applied once, after optical composition.</param>
/// <param name="Quality">Bounded integration profile without automatic frame-time adaptation. Only TemporalCloudLayers uses
/// earlier frames.</param>
public readonly record struct RenderOpticalProfile(float Exposure = 1,
    RenderOpticalQuality Quality = RenderOpticalQuality.FullResolution128)
{
    public RenderOpticalProfile() : this(1, RenderOpticalQuality.FullResolution128) { }

    /// <summary>Explicit canonical origin for a direct scene lacking the renderer's volume-origin metadata.
    /// Adds to the inverse-view local eye; it never replaces canonical volume metadata.</summary>
    public PropPoint? SceneOrigin { get; init; }

    /// <summary>Explicit standalone opaque spherical reference body. It is not a current-world proof.
    /// Streamed/planet/session-world renderers cannot use this opt-in to authorize optical no-hit coverage.</summary>
    public bool ReferenceBody { get; init; }

    /// <summary>Requests authenticated Volume sky-sample composition. This flag grants no coverage.
    /// The native owner must prove the current installed raster domain; opaque and unproven
    /// samples retain legacy output. Unsupported worlds or cameras fall back before recording.</summary>
    public bool VolumeSky { get; init; }

    /// <summary>Requests authenticated current-world foreground optical composition.
    /// Requires VolumeSky; it grants no raster or terrain coverage authority.</summary>
    public bool VolumeForeground { get; init; }

    /// <summary>Requires VolumeForeground. The caller declares that a pixel without a surface shows the sky. The scene then
    /// has no missing terrain above the horizon of the planet radius, and the far plane does not cut any. Clouds, air and
    /// aurora then cover every such pixel above that horizon, also where the installed terrain cannot prove it. Below the
    /// horizon and in front of surfaces nothing changes. It is a statement about the scene, not a proof by the renderer.</summary>
    public bool ClearDepthIsSky { get; init; }

    internal bool IsValid => (!ClearDepthIsSky || VolumeForeground) && !(ReferenceBody && VolumeSky) && (!VolumeForeground || VolumeSky && !ReferenceBody) && (SceneOrigin is null || SceneOrigin.Value.IsValid) && Exposure is >= 0.01f and <= 16 &&
        (Quality is RenderOpticalQuality.FullResolution64 or RenderOpticalQuality.FullResolution128 ||
            Quality == RenderOpticalQuality.ReducedClouds && VolumeSky ||
            Quality == RenderOpticalQuality.TemporalCloudLayers && VolumeSky);
}

public enum RenderOpticalQuality : byte
{
    FullResolution64 = 1,
    FullResolution128 = 2,

    /// <summary>Requires VolumeSky. Clouds and air above clear pixels use a quarter of the width and height, with 128 samples
    /// each. Terrain, fog, aurora, stars and the solar disk keep full resolution. Without clouds, linear scene color output or
    /// the extra targets, the result is FullResolution128.</summary>
    ReducedClouds = 3,

    /// <summary>Requires VolumeSky. Every frame marches one of four clear pixels through RenderSky.CloudLayers. The others come
    /// from the last frame, moved with the camera and the wind. A still view reaches the full resolution after four frames.
    /// After a cut, a resize or a jump of weather or light, clouds are soft for up to four frames. Everything else keeps full
    /// resolution. Without CloudLayers, linear scene color output or the extra targets, the result is FullResolution128.</summary>
    TemporalCloudLayers = 4,
}

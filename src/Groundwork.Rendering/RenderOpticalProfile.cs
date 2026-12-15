namespace Groundwork.Rendering;

/// <summary>Opt-in scene-linear, full-frame optical composition. Quality fixes work before recording.</summary>
/// <param name="Exposure">Shared exposure applied once, after optical composition.</param>
/// <param name="Quality">Bounded integration profile; no temporal history or automatic frame-time adaptation.</param>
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

    internal bool IsValid => !(ReferenceBody && VolumeSky) && (!VolumeForeground || VolumeSky && !ReferenceBody) && (SceneOrigin is null || SceneOrigin.Value.IsValid) && Exposure is >= 0.01f and <= 16 &&
        Quality is RenderOpticalQuality.FullResolution64 or RenderOpticalQuality.FullResolution128;
}

public enum RenderOpticalQuality : byte
{
    FullResolution64 = 1,
    FullResolution128 = 2,
}

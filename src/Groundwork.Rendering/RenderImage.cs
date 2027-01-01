namespace Groundwork.Rendering;

/// <summary>Optional last steps of one frame, between the scene and the display. Only the scene color output runs them.
/// Every part is off on its own: null, zero and false leave the image exactly as it is without this value.</summary>
public readonly record struct RenderImage
{
    public const float MaximumGlow = 0.5f;

    /// <summary>Null keeps the fixed exposure of the renderer, for example in captures that are compared.</summary>
    public RenderAutoExposure? AutoExposure { get; init; }

    /// <summary>Part of the light that spreads around its source, 0 to 0.5. The same part leaves the sharp image, so the
    /// image does not get brighter. There is no threshold: every pixel spreads, but only strong light is seen doing it.</summary>
    public float Glow { get; init; }

    /// <summary>Adds noise below one step of the display, so that skies and fog show no bands.</summary>
    public bool Dither { get; init; }

    internal bool IsValid => Glow is >= 0 and <= MaximumGlow && (AutoExposure is null || AutoExposure.Value.IsValid);
    internal bool IsEmpty => AutoExposure is null && Glow == 0 && !Dither;
}

/// <summary>
/// Exposure that follows the brightness of the image like an eye. All stops are relative to the fixed exposure of the
/// renderer, and one stop doubles the light. The measurement stays on the GPU. The defaults are not tuned on a game yet.
/// </summary>
/// <param name="Seconds">Running time of the host. The exposure follows the difference to the last frame that was drawn, so
/// frames that were replaced or drawn twice do not change its speed. It holds while this time stands still.</param>
public readonly record struct RenderAutoExposure(double Seconds)
{
    public const float StopLimit = 16;
    public const float MaximumSeconds = 60;

    /// <summary>Number of camera cuts and teleports so far. With another number than in the last drawn frame, the image takes
    /// its own exposure at once.</summary>
    public uint Cuts { get; init; }

    /// <summary>Limit for bright places.</summary>
    public float MinimumStops { get; init; } = -2;

    /// <summary>Limit for dark places.</summary>
    public float MaximumStops { get; init; } = 3;

    /// <summary>Makes every image brighter or darker. The limits apply afterwards.</summary>
    public float BiasStops { get; init; }

    /// <summary>1 brings every place to the same brightness, 0 none. Values between keep a night darker than a day.</summary>
    public float Strength { get; init; } = 0.6f;

    /// <summary>Time in which about two thirds of the change are done when the image gets brighter than the eye expects.</summary>
    public float BrightSeconds { get; init; } = 0.35f;

    /// <summary>The same for an image that gets darker.</summary>
    public float DarkSeconds { get; init; } = 1.5f;

    internal bool IsValid => double.IsFinite(Seconds) &&
        MinimumStops is >= -StopLimit and <= StopLimit && MaximumStops is >= -StopLimit and <= StopLimit &&
        MinimumStops <= MaximumStops && BiasStops is >= -StopLimit and <= StopLimit && Strength is >= 0 and <= 1 &&
        BrightSeconds is >= 0 and <= MaximumSeconds && DarkSeconds is >= 0 and <= MaximumSeconds;
}

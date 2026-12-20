namespace Groundwork.Rendering.Celestial;

/// <summary>Continuous celestial visibility over solar elevation, independent of scene exposure.</summary>
/// <param name="VisibleBelowRadians">Solar elevation at which celestial radiance starts to appear.</param>
/// <param name="FullBelowRadians">Lower solar elevation at which the full night radiance applies.</param>
/// <remarks>The consumer authors the full-night <see cref="RenderCelestialSky"/> radiances once and keeps the
/// rest of the night scene dark through its own exposure and lighting. This band only scales those celestial
/// radiances, so stars and background share one factor and relative stellar brightness is preserved. The cubic
/// smoothstep has a continuous first derivative at both band edges, so moving through twilight cannot pop.
/// Atmospheric masking by the sky luminance remains in the renderer and is not repeated here.</remarks>
public readonly record struct CelestialTwilight(float VisibleBelowRadians, float FullBelowRadians)
{
    /// <summary>Civil (−6°) to astronomical (−18°) twilight.</summary>
    public static CelestialTwilight Astronomical { get; } = new(-6 * (MathF.PI / 180), -18 * (MathF.PI / 180));

    /// <summary>True for finite edges inside the horizon-relative range with a non-empty band.</summary>
    public bool IsValid => float.IsFinite(VisibleBelowRadians) && float.IsFinite(FullBelowRadians) &&
        VisibleBelowRadians is >= -MathF.PI / 2 and <= MathF.PI / 2 && FullBelowRadians >= -MathF.PI / 2 &&
        VisibleBelowRadians - FullBelowRadians >= 0.0001f;

    /// <summary>Visibility in [0, 1]: zero at or above the visible edge, one at or below the full edge.</summary>
    /// <param name="sunElevationSine">Sine of the solar elevation above the local horizon, i.e. the dot product
    /// of the unit local up and the unit sun direction. Values within 0.0001 outside [-1, 1] are clamped.</param>
    public bool TryGain(float sunElevationSine, out float gain)
    {
        gain = 0;
        if (!IsValid || !float.IsFinite(sunElevationSine) || MathF.Abs(sunElevationSine) > 1.0001f)
            return false;
        var elevation = MathF.Asin(Math.Clamp(sunElevationSine, -1, 1));
        var t = Math.Clamp((VisibleBelowRadians - elevation) / (VisibleBelowRadians - FullBelowRadians), 0, 1);
        gain = t * t * (3 - 2 * t);
        return true;
    }

    /// <summary>Scales a valid full-night profile by <see cref="TryGain"/>. Orientation and catalogue are unchanged.</summary>
    public bool TryApply(RenderCelestialSky night, float sunElevationSine, out RenderCelestialSky sky)
    {
        sky = default;
        if (!night.IsValid || !TryGain(sunElevationSine, out var gain))
            return false;
        sky = night with { StarRadiance = night.StarRadiance * gain, BackgroundRadiance = night.BackgroundRadiance * gain };
        return true;
    }
}

using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>
/// A sea around a planet in one frame. Its surface is a sphere, computed for each pixel, so it needs no mesh and no
/// streaming. Terrain and objects above it hide it, and shallow ground shows through. Only the scene color output draws
/// water. The axes of the scene must be parallel to the axes of the planet.
/// </summary>
/// <param name="RadiusMeters">Distance of the surface from the planet center.</param>
/// <param name="Eye">The camera relative to the planet center. Below the surface, the view is under water.</param>
/// <param name="Seconds">Time of the sea. The waves stand still while it does.</param>
/// <param name="Wind">0 is a calm sea, 0.5 a fresh breeze and 1 a storm. The wind changes the slope of the waves only.
/// The surface itself stays a sphere.</param>
/// <param name="Extinction">Part of the light lost per metre of water in red, green and blue.</param>
/// <param name="Deep">Linear radiance that deep water sends back, in the light of the current time of day.</param>
/// <param name="Zenith">Linear radiance of the sky above, for the reflection.</param>
/// <param name="Horizon">Linear radiance of the sky near the horizon, for the reflection.</param>
/// <remarks>The glint and the ice follow <see cref="Sunlight"/>.</remarks>
public readonly record struct RenderWater(double RadiusMeters, PropPoint Eye, double Seconds, float Wind,
    Vector3 Extinction, Vector3 Deep, Vector3 Zenith, Vector3 Horizon)
{
    /// <summary>Lakes above the sea, in the same light and wind. They need no order. Null draws the sea alone.</summary>
    public RenderLakes? Lakes { get; init; }

    /// <summary>Ice on the sea. Null draws open water. Ice is black without sunlight.</summary>
    public RenderIce? Ice { get; init; }

    /// <summary>Light on the water and its ice. Null takes <see cref="RenderScene.Sunlight"/>. A scene that lights its ground
    /// with a tint alone, such as a globe without normals, sets it here.</summary>
    public RenderSunlight? Sunlight { get; init; }

    /// <summary>Where the waves run to, in the axes of the planet. Its part along the surface counts. Zero takes a steady wind
    /// around the planet.</summary>
    public Vector3 WindDirection { get; init; }

    /// <summary>Ground around the camera, for the spray of waves that break on it. Without it only the crests of the open sea
    /// spray.</summary>
    public RenderShore? Shore { get; init; }

    /// <summary>A cheaper sea on the smooth sphere. It has fewer waves, which only change the slope, and no foam.</summary>
    public bool Simple { get; init; }

    /// <summary>The pattern of sunlight that waves draw on shallow ground. It needs sunlight, and a simple sea has none.</summary>
    public bool SeabedLight { get; init; }

    /// <summary>The water shows the scene around it instead of the computed sky alone. What the image does not show stays sky. A
    /// simple sea has none.</summary>
    public bool Reflections { get; init; }

    public const double MinimumRadiusMeters = 256;
    public const double MaximumRadiusMeters = 1e8;
    public const float MaximumRadiance = 1024;
    public const double MaximumSeconds = 1e9;

    internal bool IsValid => RadiusMeters is >= MinimumRadiusMeters and <= MaximumRadiusMeters &&
        Eye.IsValid && Eye.LengthSquared > 1 && Seconds is >= 0 and <= MaximumSeconds && Wind is >= 0 and <= 1 &&
        Within(Extinction, 0.001f, 100) && Within(Deep, 0, MaximumRadiance) &&
        Within(Zenith, 0, MaximumRadiance) && Within(Horizon, 0, MaximumRadiance) &&
        float.IsFinite(WindDirection.LengthSquared()) && (Sunlight is null || Sunlight.Value.IsValid);

    private static bool Within(Vector3 value, float low, float high) => value.X >= low && value.X <= high &&
        value.Y >= low && value.Y <= high && value.Z >= low && value.Z <= high;
}

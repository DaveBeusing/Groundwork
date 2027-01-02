using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Height at which rain ends in each square metre around the camera. The map is immutable, so the host makes
/// a new one only when a column changed.</summary>
public sealed class RenderRainGround
{
    public const int Width = 24;
    public const int Columns = Width * Width;
    /// <summary>Tops below this depth count as open and tops above this height as covered.</summary>
    public const float MaximumHeightMeters = 256;
    internal const ushort Open = 0, Covered = ushort.MaxValue;
    // Half a centimetre at most from the given value.
    internal const float StepsPerMeter = 100;
    private readonly ushort[] _tops = new ushort[Columns];

    /// <param name="minimumX">Column of the first entry along <see cref="RenderRain.East"/>.</param>
    /// <param name="minimumY">Column of the first entry along the northern axis.</param>
    /// <param name="topMeters">Row after row to the north, on the height axis of <see cref="RenderRain.EyeMeters"/>.
    /// Negative infinity lets rain fall through. NaN stands for an unknown column and keeps it dry.</param>
    public RenderRainGround(int minimumX, int minimumY, ReadOnlySpan<float> topMeters)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(topMeters.Length, Columns, nameof(topMeters));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Abs((long)minimumX), RenderRain.MaximumEyeMeters, nameof(minimumX));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Abs((long)minimumY), RenderRain.MaximumEyeMeters, nameof(minimumY));
        (MinimumX, MinimumY) = (minimumX, minimumY);
        for (var index = 0; index < Columns; index++)
        {
            var top = topMeters[index];
            _tops[index] = !(top <= MaximumHeightMeters) ? Covered : top < -MaximumHeightMeters ? Open :
                (ushort)(1 + MathF.Round((top + MaximumHeightMeters) * StepsPerMeter));
        }
    }

    public int MinimumX { get; }
    public int MinimumY { get; }
    internal ReadOnlySpan<ushort> Tops => _tops;
}

/// <summary>
/// Rain around the camera in one frame. The host decides where and when it rains. It also chooses a fixed upright frame
/// near the camera: a point on the ground, a unit axis to the east and one upwards. As long as it keeps that frame, the
/// streaks stay in place in the world while the camera moves. Only the scene color output draws rain.
/// </summary>
/// <param name="Strength">0 is dry and adds no pass, 0.5 is ordinary and 1 is a downpour.</param>
/// <param name="East">Unit axis in the world directions of the scene. North is the cross product of up and east.</param>
/// <param name="Up">Unit axis against the fall of the rain, perpendicular to <paramref name="East"/>.</param>
/// <param name="EyeMeters">The camera in the upright frame: metres to the east, to the north and upwards.</param>
/// <param name="Seconds">Time of the weather. The streaks stand still while it does.</param>
/// <param name="Light">Linear radiance that a drop or flake sends to the camera, such as the mean of sky and clouds around it.</param>
/// <param name="Ground">Where the rain ends. Columns outside this map stay dry.</param>
public readonly record struct RenderRain(float Strength, Vector3 East, Vector3 Up, Vector3 EyeMeters, double Seconds,
    Vector3 Light, RenderRainGround Ground)
{
    public const float MaximumEyeMeters = 4096;
    public const float MaximumRadiance = 1024;
    public const double MaximumSeconds = 1e9;

    /// <summary>Part of the precipitation that is frozen: 0 is rain, 1 is snow and values between are sleet.</summary>
    public float Snow { get; init; }

    /// <summary>Transient whitening of exposed upward terrain during snowfall, from 0 (off) to 1.
    /// Uses the measured ground map; it never accumulates or changes world data.</summary>
    public float GroundSnow { get; init; }

    /// <summary>How wet exposed terrain is, from 0 (off) to 1. Wet ground is darker, reflects <see cref="Light"/> and the sun,
    /// and holds puddles. It does not depend on <see cref="Strength"/>, so the host can let the ground dry after the rain.</summary>
    public float GroundWet { get; init; }

    /// <summary>Wet ground and puddles show the scene around them instead of <see cref="Light"/> alone. It follows rays over the
    /// image on screen. What the image does not show keeps that light. An opt-in preview without a qualified GPU time.</summary>
    public bool GroundReflections { get; init; }

    internal bool IsValid => GroundSnow is >= 0 and <= 1 && GroundWet is >= 0 and <= 1 && Strength is >= 0 and <= 1 && Snow is >= 0 and <= 1 && Ground is not null &&
        Near(East.LengthSquared(), 1) && Near(Up.LengthSquared(), 1) && Near(Vector3.Dot(East, Up), 0) &&
        Within(EyeMeters, -MaximumEyeMeters, MaximumEyeMeters) && Within(Light, 0, MaximumRadiance) &&
        Seconds is >= 0 and <= MaximumSeconds;

    private static bool Near(float value, float expected) => MathF.Abs(value - expected) <= 0.0001f;

    private static bool Within(Vector3 value, float low, float high) => value.X >= low && value.X <= high &&
        value.Y >= low && value.Y <= high && value.Z >= low && value.Z <= high;
}

using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>A light in the scene, such as a lamp, a fire or an engine. It is a value of one frame.</summary>
/// <param name="Position">Metres from the local render origin.</param>
/// <param name="Color">Linear RGB at one metre, in the scale of <see cref="RenderSunlight.Direct"/>. It falls with the square of
/// the distance.</param>
/// <param name="RangeMeters">At this distance the light has faded to exactly zero.</param>
public readonly record struct RenderLamp(Vector3 Position, Vector3 Color, float RangeMeters)
{
    public const float MaximumRangeMeters = 200;
    public const float MaximumGain = 4096;

    /// <summary>Unit vector along the middle of a cone. Only for lamps with a cone.</summary>
    public Vector3 Direction { get; init; }

    /// <summary>Whole opening angle of the cone. Zero shines to all sides.</summary>
    public float ConeDegrees { get; init; }

    /// <summary>Whole angle with the full light. It fades from there to <see cref="ConeDegrees"/>.</summary>
    public float InnerConeDegrees { get; init; }

    /// <summary>Names the same lamp in later frames. Zero for lamps without a name. Nothing reads it yet: maps of shadows
    /// will stay with their lamp through it.</summary>
    public uint Id { get; init; }

    internal bool IsValid => RenderMesh.IsFinite(Position) && Gain(Color.X) && Gain(Color.Y) && Gain(Color.Z) &&
        RangeMeters is >= 0.1f and <= MaximumRangeMeters &&
        (ConeDegrees == 0 || ConeDegrees is >= 1 and <= 360 && InnerConeDegrees >= 0 && InnerConeDegrees <= ConeDegrees &&
            MathF.Abs(Direction.LengthSquared() - 1) <= 0.0001f);

    private static bool Gain(float value) => value is >= 0 and <= MaximumGain;
}

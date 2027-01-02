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

    /// <summary>Names the same lamp in later frames. Zero for lamps without a name. A lamp that casts a shadow and moves keeps
    /// its place among the lamps with a shadow through it.</summary>
    public uint Id { get; init; }

    /// <summary>Lets terrain and props stop the light. At most <see cref="RenderScene.MaximumLampShadows"/> lamps get a shadow, the
    /// strongest for the camera. The others shine through everything, like lamps without this option.</summary>
    public bool CastsShadow { get; init; }

    /// <summary>Half edge in metres of a cube along the axes of the scene around the lamp. Nothing inside it casts a shadow, such as
    /// the body of the lamp itself. Zero takes <see cref="DefaultShadowStartMeters"/>.</summary>
    public float ShadowStartMeters { get; init; }

    public const float DefaultShadowStartMeters = 0.05f;

    internal bool IsValid => RenderMesh.IsFinite(Position) && Gain(Color.X) && Gain(Color.Y) && Gain(Color.Z) &&
        RangeMeters is >= 0.1f and <= MaximumRangeMeters &&
        (ShadowStartMeters == 0 || ShadowStartMeters >= 0.01f && ShadowStartMeters <= 0.9f * RangeMeters) &&
        (ConeDegrees == 0 || ConeDegrees is >= 1 and <= 360 && InnerConeDegrees >= 0 && InnerConeDegrees <= ConeDegrees &&
            MathF.Abs(Direction.LengthSquared() - 1) <= 0.0001f);

    private static bool Gain(float value) => value is >= 0 and <= MaximumGain;
}

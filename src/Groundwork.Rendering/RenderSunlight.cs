using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Linear RGB gains and a unit world direction toward the sun.</summary>
public readonly record struct RenderSunlight(Vector3 Direction, Vector3 Direct, Vector3 Ambient)
{
    /// <summary>Zero for the sun. A range from 1 to 1000 puts the direct light beside the eye like a head lamp. It is rounded to
    /// whole metres, and at that distance half of the light is left. Terrain and props with a material still take parallel light:
    /// terrain from the view direction and props from <see cref="Direction"/>, so point it against the view.</summary>
    public float EyeRangeMeters { get; init; }

    /// <summary>Gives terrain and props with a material the sunlight that the same color gets without one. A material spreads
    /// <see cref="Direct"/> over all directions and shows one part in pi of it, but takes <see cref="Ambient"/> in full, so its
    /// shadows are pale. Off keeps that. The shine of a material grows with its light. Lamps stay as they are.</summary>
    public bool FullOnMaterials { get; init; }

    /// <summary>Zero for a scene without a planet of its own. Otherwise positions count from the centre of a planet with this radius,
    /// whose body hides the sun. High ground sees the sun longer, and the last light fades softly. This needs meshes with normals in
    /// an identity-world scene without shadow maps, and terrain with one material ignores it.</summary>
    public float PlanetRadiusMeters { get; init; }

    /// <summary>Part of the direct light that reaches a place of a planet, from 0 to 1. The CPU reference of PlanetSunlight in
    /// Cube.hlsl. A place sees down to the edge of the planet, which lies lower for high ground. The light reaches its full
    /// strength about 7 degrees above that.</summary>
    internal float PassPlanet(Vector3 position)
    {
        if (PlanetRadiusMeters <= 0)
            return 1;
        var length = MathF.Sqrt(MathF.Max(position.LengthSquared(), 1));
        var low = MathF.Min(PlanetRadiusMeters / length, 1);
        var part = Math.Clamp((Vector3.Dot(position, Direction) / length + MathF.Sqrt(1 - low * low)) / .12f, 0, 1);
        return part * part * (3 - 2 * part);
    }

    /// <summary>The direct light in the units of a material: what its share of one in pi is taken from.</summary>
    internal Vector3 MaterialDirect => FullOnMaterials ? Direct * MathF.PI : Direct;

    /// <summary>Metres from the eye to the lamp, to the right and up. A light in the eye itself would hide all relief.</summary>
    internal static readonly Vector2 EyeOffset = new(0.25f, 0.3f);

    internal bool IsValid => MathF.Abs(Direction.LengthSquared() - 1) <= 0.0001f &&
        EyeRangeMeters is 0 or (>= 1 and <= 1000) &&
        (PlanetRadiusMeters == 0 || PlanetRadiusMeters is >= 1 and <= 1e8f && EyeRangeMeters == 0) && Gain(Direct) && Gain(Ambient);

    private static bool Gain(Vector3 value) =>
        value.X is >= 0 and <= 4 && value.Y is >= 0 and <= 4 && value.Z is >= 0 and <= 4;
}

/// <summary>Canonical double-precision offset of the local terrain render origin, in metres.</summary>
public readonly record struct RenderShadowOrigin(double X, double Y, double Z)
{
    internal bool IsValid => Math.Abs(X) <= 1e12 && Math.Abs(Y) <= 1e12 && Math.Abs(Z) <= 1e12;
}

using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Input of Shaders/BouncedLight.hlsli. Lengths are metres, and places are local to the render origin.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BouncedLightConstants
{
    /// <summary>Direction to the sun, or the place of a lamp.</summary>
    internal Vector3 Light;
    /// <summary>Zero for the sun, else the distance at which half the light of the lamp is left.</summary>
    internal float LampRange;
    internal Vector3 Direct;
    internal float Strength;
    /// <summary>Light of the sky above the horizon.</summary>
    internal Vector3 Sky;
    internal uint Probes;
    /// <summary>Light of the ground below the horizon, outside the window.</summary>
    internal Vector3 Ground;
    private readonly float _padding0;
    internal Vector3 Up;
    private readonly float _padding1;
    internal Vector3 East;
    private readonly float _padding2;
    internal Vector3 North;
    private readonly float _padding3;
    /// <summary>Canonical place of the local origin: the part below a metre, then the whole metres modulo
    /// <see cref="BouncedLightProbes.Period"/>.</summary>
    internal Vector3 Fraction;
    private readonly float _padding4;
    internal GridPoint Anchor;
    internal uint Epoch;
    /// <summary>First cell of the surface window, from the whole metres of the local origin.</summary>
    internal GridPoint Window;
    internal uint FirstCellWord;
    /// <summary>First probe of each cascade, on a grid that starts <see cref="Anchor"/> before the local origin.</summary>
    internal GridPoint Cascade0;
    private readonly float _padding5;
    internal GridPoint Cascade1;
    private readonly float _padding6;
    internal GridPoint Cascade2;
    private readonly float _padding7;
    /// <summary>The one lamp whose light comes back from the ground.</summary>
    internal RenderLampGrid.Packed Lamp;

    internal readonly GridPoint Cascade(int index) => index == 0 ? Cascade0 : index == 1 ? Cascade1 : Cascade2;

    /// <param name="sun">Already without the part that clouds take.</param>
    /// <param name="eye">Local place of the eye.</param>
    /// <param name="up">Canonical direction away from the planet.</param>
    /// <param name="lamps">Lamps of the scene. The one that is strongest at the eye counts.</param>
    /// <param name="reflectance">Share of the light that ground outside the window gives back. Null takes the mean of the window.</param>
    internal static BouncedLightConstants Create(BouncedLightSurface surface, in RenderSunlight sun, float strength, Vector3 eye,
        Vector3 lamp, Vector3 up, (double X, double Y, double Z) origin, Vector3? reflectance, uint epoch,
        ReadOnlySpan<RenderLamp> lamps = default)
    {
        var anchor = GridPoint.Floor(origin.X, origin.Y, origin.Z);
        const int mask = BouncedLightProbes.Period - 1;
        var wrapped = new GridPoint(anchor.X & mask, anchor.Y & mask, anchor.Z & mask);
        var fraction = BouncedLightSurface.Fraction(origin, anchor);
        // A frame without jumps over a whole side of the planet. Only the seam where Z changes its sign turns it.
        var sign = up.Z < 0 ? -1f : 1f;
        var a = -1 / (sign + up.Z);
        var b = up.X * up.Y * a;
        var center = eye + fraction;
        return new()
        {
            Light = sun.EyeRangeMeters > 0 ? lamp : sun.Direction,
            LampRange = sun.EyeRangeMeters,
            Direct = sun.Direct,
            Strength = strength,
            Sky = sun.Ambient,
            Ground = PropSkyLight.GroundLight(up, reflectance ?? surface.MeanAlbedo, sun),
            Up = up,
            East = new(1 + sign * up.X * up.X * a, sign * b, -sign * up.X),
            North = new(b, sign + up.Y * up.Y * a, -up.Y),
            Fraction = fraction,
            Anchor = wrapped,
            Epoch = epoch & BouncedLightProbes.EpochMask,
            Window = surface.Minimum - anchor,
            FirstCellWord = (uint)(BouncedLightSurface.BrickTable + surface.Bricks * BouncedLightSurface.BrickWords),
            Cascade0 = First(0),
            Cascade1 = First(1),
            Cascade2 = First(2),
            Lamp = Strongest(lamps, eye),
        };

        GridPoint First(int cascade)
        {
            const int half = BouncedLightProbes.ProbesPerAxis / 2 - 1;
            return (GridPoint.Floor(center) + wrapped).Shift(cascade) - new GridPoint(half, half, half);
        }
    }

    // The shape of its cone does not matter, so a head lamp stays the same lamp while it turns.
    private static RenderLampGrid.Packed Strongest(ReadOnlySpan<RenderLamp> lamps, Vector3 eye)
    {
        var (best, chosen) = (0f, -1);
        for (var index = 0; index < lamps.Length; index++)
        {
            ref readonly var lamp = ref lamps[index];
            var squared = Vector3.DistanceSquared(lamp.Position, eye);
            var window = Math.Clamp(1 - MathF.Pow(squared / (lamp.RangeMeters * lamp.RangeMeters), 2), 0, 1);
            var score = Vector3.Dot(lamp.Color, new(0.2126f, 0.7152f, 0.0722f)) * window * window / (1 + squared);
            if (score > best)
                (best, chosen) = (score, index);
        }
        return chosen < 0 ? default : RenderLampGrid.Pack(lamps[chosen]);
    }
}

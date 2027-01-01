using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>
/// CPU reference for untextured props between sky and ground. See PropSkyLight in Cube.hlsl.
/// A surface that faces up gets the ambient light of the scene, like the ground beside it. One that faces down gets what
/// the sunlit ground gives back. Leaves pass sunlight through, and part of their light comes from the leaves around them.
/// </summary>
internal static class PropSkyLight
{
    // Three numbers of 12 bits and two of 12 bits fill three constants. Each stays a whole number that a float holds exactly.
    private const int Steps = 4095, Middle = 2047;
    // Ground light is at most eight: the sum of two gains of four. The root gives dark nights enough steps.
    private const float MaximumGroundLight = 8;
    // Light that leaves spread among each other, and light of the sun on the seen side of a leaf.
    internal const float LeafShared = 0.6f, LeafDirect = 0.4f;
    // Green and yellow pass through a leaf. Only light that the leaves do not already share can, so no side gets more than all.
    internal static readonly Vector3 LeafThrough = new(0.48f, 0.52f, 0.20f);

    internal static Vector3 GroundLight(Vector3 up, Vector3 reflectance, in RenderSunlight sun) =>
        reflectance * (sun.Ambient + (sun.EyeRangeMeters > 0 ? Vector3.Zero : sun.Direct * MathF.Max(Vector3.Dot(up, sun.Direction), 0)));

    /// <param name="normal">Unit normal on the seen side.</param>
    /// <param name="leaf">0 for wood and stone, 1 for a leaf.</param>
    internal static Vector3 Evaluate(Vector3 normal, float leaf, Vector3 up, Vector3 groundLight, in RenderSunlight sun)
    {
        var ambient = Vector3.Lerp(groundLight, sun.Ambient, 0.5f + 0.5f * Vector3.Dot(normal, up));
        var facing = Vector3.Dot(normal, sun.Direction);
        var front = new Vector3(Math.Clamp(facing, 0, 1));
        // A lamp at the eye lights only the seen side, so leaves share as much of it as that side takes.
        var shared = LeafShared * Math.Clamp(sun.EyeRangeMeters > 0 ? facing : Vector3.Dot(up, sun.Direction), 0, 1);
        var through = new Vector3(shared) + LeafDirect * front + LeafThrough * ((1 - shared) * Math.Clamp(-facing, 0, 1));
        return ambient + sun.Direct * Vector3.Lerp(front, through, leaf);
    }

    /// <summary>The direction up and the light from the ground in the three constants that untextured props leave free.</summary>
    internal static Vector3 Pack(Vector3 up, Vector3 groundLight)
    {
        var flat = new Vector2(up.X, up.Y) / (MathF.Abs(up.X) + MathF.Abs(up.Y) + MathF.Abs(up.Z));
        if (up.Z < 0)
            flat = new((1 - MathF.Abs(flat.Y)) * (flat.X < 0 ? -1 : 1), (1 - MathF.Abs(flat.X)) * (flat.Y < 0 ? -1 : 1));
        return new(Pair(Middle + MathF.Round(flat.X * Middle), Middle + MathF.Round(flat.Y * Middle)),
            Pair(Root(groundLight.X), Root(groundLight.Y)), Root(groundLight.Z));

        static float Pair(float high, float low) => high * (Steps + 1) + low;
        static float Root(float value) => MathF.Round(Steps * MathF.Sqrt(Math.Clamp(value / MaximumGroundLight, 0, 1)));
    }

    internal static (Vector3 Up, Vector3 GroundLight) Unpack(Vector3 packed)
    {
        var (x, y) = Split(packed.X);
        var flat = new Vector2(x - Middle, y - Middle) / Middle;
        var up = new Vector3(flat, 1 - MathF.Abs(flat.X) - MathF.Abs(flat.Y));
        if (up.Z < 0)
            (up.X, up.Y) = ((1 - MathF.Abs(flat.Y)) * (flat.X < 0 ? -1 : 1), (1 - MathF.Abs(flat.X)) * (flat.Y < 0 ? -1 : 1));
        var (red, green) = Split(packed.Y);
        var root = new Vector3(red, green, packed.Z) / Steps;
        return (Vector3.Normalize(up), MaximumGroundLight * root * root);

        static (float High, float Low) Split(float value)
        {
            var high = MathF.Floor(value / (Steps + 1));
            return (high, value - high * (Steps + 1));
        }
    }
}

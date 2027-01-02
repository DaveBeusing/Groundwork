using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Rendering;

/// <summary>Constants of one model in one frame. The layout is that of the constant buffer in PropWind.hlsli.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PropWindConstants(
    Vector3 Direction, float Strength,
    Vector4 Gust,
    Vector3 Eye, float FadeEnd,
    float FadeScale, float InverseHeight, float RootScale, float SwayPhase,
    float BranchPhase, float LeafPhase, float TrunkBend, float BranchBend,
    Vector3 Padding, float LeafBend);

/// <summary>CPU reference of the wind in PropWind.hlsli. Both use the same operations in the same order.</summary>
internal static class PropWind
{
    internal const int ConstantBytes = 96;
    /// <summary>Near the change to the far mesh, which does not move, plants come to rest over this share of the distance.</summary>
    internal const float FadeShare = 0.3f;
    // Waves of 47, 61, 83 and 113 meters, in cycles per meter. They point to the corners of a tetrahedron, so gusts cross
    // the ground at every place of a planet.
    private static readonly Vector4 WaveX = Waves(1, -1, -1, 1);
    private static readonly Vector4 WaveY = Waves(1, 1, -1, -1);
    private static readonly Vector4 WaveZ = Waves(1, -1, 1, -1);

    private static Vector4 Waves(float a, float b, float c, float d) =>
        new(a * 0.012284f, b * 0.0094647f, c * 0.0069560f, d * 0.0051093f);

    /// <param name="eye">The camera and <paramref name="origin"/>, the local origin of the frame, in canonical meters.</param>
    internal static PropWindConstants Constants(in RenderWind wind, PropWindWeights weights, in PropModel model, PropPoint eye, PropPoint origin)
    {
        var relative = eye.RelativeTo(origin);
        // Tall plants swing slower.
        var swing = 0.9 / Math.Sqrt(weights.Height);
        return new(wind.Direction, wind.Strength,
            GustPhases(wind.TravelMeters, origin),
            new((float)relative.X, (float)relative.Y, (float)relative.Z), model.NearEnter,
            1 / MathF.Max(model.NearEnter * FadeShare, 1e-3f), 1 / weights.Height, weights.RootExtent / short.MaxValue,
            Cycle(wind.Seconds * swing), Cycle(wind.Seconds * swing * 1.7), Cycle(wind.Seconds * 2.3),
            weights.Bend.Trunk, weights.Bend.Branch, default, weights.Bend.Leaf);
    }

    /// <summary>The waves of the gusts at a canonical place, after the air has moved.</summary>
    private static Vector4 GustPhases(PropPoint travel, PropPoint place)
    {
        var air = place.RelativeTo(travel);
        return new(Phase(WaveX.X, WaveY.X, WaveZ.X), Phase(WaveX.Y, WaveY.Y, WaveZ.Y), Phase(WaveX.Z, WaveY.Z, WaveZ.Z), Phase(WaveX.W, WaveY.W, WaveZ.W));

        float Phase(float x, float y, float z) => Cycle(air.X * x + air.Y * y + air.Z * z);
    }

    private static float Cycle(double value) => (float)(value - Math.Floor(value));

    private static float Gust(Vector4 phases) => Saturate(0.5f + 0.25f * Vector4.Dot(Wave(phases), Vector4.One));

    internal static float Gust(PropPoint travel, PropPoint place) => Gust(GustPhases(travel, place));

    /// <summary>A place of the near mesh in the wind, still in the space of the mesh.</summary>
    /// <param name="translation">Place of the plant in its cell. It does not change with the local origin.</param>
    /// <param name="cellOffset">Place of the cell from the local origin.</param>
    internal static Vector3 Bend(in PropWindConstants wind, PropWindWeights weights, int vertex, Vector3 translation, Vector3 cellOffset,
        Quaternion rotation)
    {
        var position = weights.Mesh.Positions[vertex];
        var (root, branch, flexibility, leaf) = weights.Unpack(vertex);
        var place = translation + cellOffset;
        var near = Saturate((wind.FadeEnd - Vector3.Distance(place, wind.Eye)) * wind.FadeScale);
        var gust = Gust(wind.Gust + WaveX * place.X + WaveY * place.Y + WaveZ * place.Z);
        var strength = wind.Strength * near * (0.25f + 0.75f * gust);

        // The wind in the space of the mesh, without its part along the trunk.
        var back = new Vector3(-rotation.X, -rotation.Y, -rotation.Z);
        var along = wind.Direction + 2 * Vector3.Cross(back, Vector3.Cross(back, wind.Direction) + rotation.W * wind.Direction);
        along.Y = 0;

        // One phase for a plant, one for each branch and one for each leaf.
        var plant = Vector3.Dot(translation, new(0.7549f, 0.5698f, 0.4302f));
        var limb = plant + Vector3.Dot(root, new(1.3247f, 2.1479f, 1.7549f)) + Vector3.Dot(branch, new(0.8192f, 0.6710f, 0.5497f));
        var blade = plant + Vector3.Dot(leaf, new(3.2361f, 2.6180f, 4.2361f));
        var swing = Wave(new(wind.SwayPhase + plant, wind.BranchPhase + limb, wind.BranchPhase + limb + 0.31f, wind.LeafPhase + blade));
        var flutter = Wave(new(wind.LeafPhase + blade + 0.37f, wind.LeafPhase + blade + 0.71f, 0, 0));

        var moved = position + Turn(new Vector3(swing.W, flutter.X, flutter.Y) * (0.5773f * wind.LeafBend * strength), position - leaf);
        // Branches lean with the wind and swing, and rise and sink a little.
        var lean = Vector3.Cross(branch, along) * (0.5f + 0.3f * swing.Y) + new Vector3(branch.Z, 0, -branch.X) * (0.2f * swing.Z);
        moved += Turn(lean * (flexibility * wind.BranchBend * strength), moved - root);

        // The trunk is an arc that keeps its length. A branch follows the trunk at its root.
        var height = MathF.Max(flexibility > 0 ? root.Y : position.Y, 0);
        var turn = wind.TrunkBend * strength * (0.65f + 0.35f * swing.X) * height * wind.InverseHeight;
        var axis = new Vector3(along.Z, 0, -along.X) * turn;
        var square = Vector3.Dot(axis, axis);
        var arc = along * (height * turn * (0.5f - square * (1 / 24f - square * (1 / 720f)))) -
            Vector3.UnitY * (height * square * (1 / 6f - square * (1 / 120f - square * (1 / 5040f))));
        return moved + arc + Turn(axis, moved - Vector3.UnitY * height);
    }

    /// <summary>How far a turn by a vector moves an arm. The vector is the axis, and its length the angle.</summary>
    internal static Vector3 Turn(Vector3 turn, Vector3 arm)
    {
        var square = Vector3.Dot(turn, turn);
        var side = Vector3.Cross(turn, arm);
        return side * (1 - square * (1 / 6f - square * (1 / 120f - square * (1 / 5040f)))) +
            Vector3.Cross(turn, side) * (0.5f - square * (1 / 24f - square * (1 / 720f - square * (1 / 40320f))));
    }

    /// <summary>A smooth wave between -1 and 1 that repeats after 1.</summary>
    internal static Vector4 Wave(Vector4 phase)
    {
        var part = Vector4.Abs(2 * (phase - Vector128.Floor(phase.AsVector128()).AsVector4()) - Vector4.One);
        return part * part * (new Vector4(6) - 4 * part) - Vector4.One;
    }

    private static float Saturate(float value) => MathF.Min(MathF.Max(value, 0), 1);
}

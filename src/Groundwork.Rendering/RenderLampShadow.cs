using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>What decides the depth maps of one lamp. Color and power are no part of it.</summary>
/// <param name="Start">Half edge of a cube around the lamp, in metres. Nothing inside it casts a shadow.</param>
/// <param name="Faces">One bit for each face of the cube that the light reaches.</param>
/// <remarks>The atlas has a row for each lamp and a square for each face: +X, -X, +Y, -Y, +Z and -Z. Lamps.hlsli reads it and
/// repeats <see cref="Find"/>.</remarks>
internal readonly record struct RenderLampShadow(Vector3 Position, float Range, float Start, uint Faces)
{
    internal const int Lamps = 4, FaceCount = 6, Edge = 512;
    // The filter takes three texels. So each face sees a little more than a quarter turn.
    private const float Scale = 1 - 4f / Edge;

    internal static RenderLampShadow Create(in RenderLamp lamp)
    {
        uint faces = 0;
        // Half the diagonal angle of a face, a little wider.
        var reach = lamp.ConeDegrees * 0.5f + 55.5f;
        for (var face = 0; face < FaceCount; face++)
            if (lamp.ConeDegrees == 0 || reach >= 180 || Vector3.Dot(lamp.Direction, Axis(face)) >= MathF.Cos(reach * (MathF.PI / 180)))
                faces |= 1u << face;
        return new(lamp.Position, lamp.RangeMeters, lamp.ShadowStartMeters == 0 ? RenderLamp.DefaultShadowStartMeters : lamp.ShadowStartMeters, faces);
    }

    /// <summary>Depth is X + Y / distance along the axis of the face.</summary>
    internal Vector2 DepthTerms => new(Range / (Range - Start), -Range * Start / (Range - Start));

    /// <summary>From local metres to the clip space of a face, for row vectors.</summary>
    internal Matrix4x4 Matrix(int face)
    {
        var forward = Axis(face);
        var right = Next(Vector3.Abs(forward));
        var up = Next(right);
        var (far, near) = (DepthTerms.X, DepthTerms.Y);
        return new(
            right.X * Scale, up.X * Scale, forward.X * far, forward.X,
            right.Y * Scale, up.Y * Scale, forward.Y * far, forward.Y,
            right.Z * Scale, up.Z * Scale, forward.Z * far, forward.Z,
            -Vector3.Dot(right, Position) * Scale, -Vector3.Dot(up, Position) * Scale,
            near - Vector3.Dot(forward, Position) * far, -Vector3.Dot(forward, Position));
    }

    /// <summary>Whether a box can cast a shadow into a face. It may also say so for boxes that just miss it.</summary>
    internal bool Reaches(int face, Vector3 center, Vector3 extent)
    {
        var forward = Axis(face);
        var right = Next(Vector3.Abs(forward));
        var away = center - Position;
        var depth = Vector3.Dot(away, forward);
        var size = Vector3.Dot(extent, Vector3.Abs(forward));
        var side = (depth + size) / Scale;
        // Negated, so that values that are no numbers stay in.
        return (Faces >> face & 1) != 0 && !(depth + size < Start) && !(depth - size > Range) &&
            !(MathF.Abs(Vector3.Dot(away, right)) - Vector3.Dot(extent, right) > side) &&
            !(MathF.Abs(Vector3.Dot(away, Next(right))) - Vector3.Dot(extent, Next(right)) > side);
    }

    /// <summary>Face, place on it in texels and depth of a point, as the shader finds them.</summary>
    internal (int Face, Vector2 Texel, float Depth) Find(Vector3 position)
    {
        var away = position - Position;
        var size = Vector3.Abs(away);
        var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        var distance = size[axis];
        var place = new Vector2(away[(axis + 1) % 3], away[(axis + 2) % 3]) * (Scale / distance);
        return (axis * 2 + (away[axis] < 0 ? 1 : 0), (place * new Vector2(0.5f, -0.5f) + new Vector2(0.5f)) * Edge,
            DepthTerms.X + DepthTerms.Y / distance);
    }

    /// <summary>Where a surface asks for its shadow. So far along its normal, the filter finds no texel of the surface itself
    /// in front of it.</summary>
    internal Vector3 Lift(Vector3 position, Vector3 normal)
    {
        var size = Vector3.Abs(position - Position);
        var texel = 2 * MathF.Max(size.X, MathF.Max(size.Y, size.Z)) / (Edge * Scale);
        var parts = Vector3.Abs(normal);
        return position + normal * (texel * 1.7f * (parts.X + parts.Y + parts.Z - MathF.Min(parts.X, MathF.Min(parts.Y, parts.Z))) + 0.002f);
    }

    private static Vector3 Axis(int face)
    {
        var axis = Vector3.Zero;
        axis[face / 2] = (face & 1) == 0 ? 1 : -1;
        return axis;
    }

    // X to Y, Y to Z and Z to X.
    private static Vector3 Next(Vector3 axis) => new(axis.Z, axis.X, axis.Y);
}

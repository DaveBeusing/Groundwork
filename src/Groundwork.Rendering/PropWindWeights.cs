using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>How one vertex of a plant belongs to its branch and to its leaf. All places are in the space of the mesh.</summary>
/// <param name="BranchRoot">Where the branch leaves the trunk, or where a blade leaves the ground. Not above the mesh. Equal for the whole branch.</param>
/// <param name="BranchDirection">Unit vector along the branch. Equal for the whole branch.</param>
/// <param name="BranchFlexibility">1 bends as far as <see cref="PropWindBend.Branch"/>, less is stiffer. Equal for the whole branch.
/// 0 is a part of the trunk, and the branch values are ignored.</param>
/// <param name="LeafRoot">Where the leaf is attached. Equal for the whole leaf. The vertex itself stands for no leaf.</param>
public readonly record struct PropWindVertex(Vector3 BranchRoot, Vector3 BranchDirection, float BranchFlexibility, Vector3 LeafRoot)
{
    /// <summary>A vertex that only follows the trunk.</summary>
    public static PropWindVertex Trunk(Vector3 position) => new(default, default, 0, position);
}

/// <summary>Largest turns in radians at full strength: of the top of the trunk, of a flexible branch and of a leaf.</summary>
public readonly record struct PropWindBend(float Trunk, float Branch, float Leaf)
{
    /// <summary>The series for turns are exact to the last digits of a float up to here.</summary>
    public const float Maximum = 0.8f;

    internal bool IsValid => Trunk is >= 0 and <= Maximum && Branch is >= 0 and <= Maximum && Leaf is >= 0 and <= Maximum;
}

/// <summary>Immutable wind weights for the near mesh of a plant. The plant stands on the origin and grows along the Y axis.</summary>
public sealed class PropWindWeights
{
    internal const int VertexBytes = 16;
    private readonly PackedVertex[] _vertices;

    /// <summary>Four words: the two roots as signed shares of <see cref="RootExtent"/>, and the branch as signed bytes.</summary>
    internal readonly record struct PackedVertex(uint RootXY, uint RootZLeafX, uint LeafYZ, uint Branch);

    private PropWindWeights(RenderMesh mesh, PackedVertex[] vertices, PropWindBend bend, float extent, float height)
    {
        (Mesh, _vertices, Bend, RootExtent, Height) = (mesh, vertices, bend, extent, height);
        Radius = MeasureRadius();
    }

    internal RenderMesh Mesh { get; }
    internal ReadOnlySpan<PackedVertex> Vertices => _vertices;
    internal PropWindBend Bend { get; }
    internal float RootExtent { get; }
    internal float Height { get; }

    /// <summary>No vertex gets farther from the origin of the model than this in any wind, at scale 1.</summary>
    public float Radius { get; }

    /// <summary>Checks and packs one value for each vertex of the mesh.</summary>
    /// <exception cref="ArgumentException">A value is not finite, out of range or outside of the mesh.</exception>
    public static PropWindWeights Create(RenderMesh mesh, ReadOnlySpan<PropWindVertex> vertices, PropWindBend bend)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Positions.IsEmpty || vertices.Length != mesh.Positions.Length)
            throw new ArgumentException("Wind weights need one value for each vertex of the mesh.", nameof(vertices));
        if (!bend.IsValid)
            throw new ArgumentOutOfRangeException(nameof(bend));
        float extent = 0, height = 0;
        foreach (var position in mesh.Positions)
        {
            extent = MathF.Max(extent, MathF.Max(MathF.Abs(position.X), MathF.Max(MathF.Abs(position.Y), MathF.Abs(position.Z))));
            height = MathF.Max(height, position.Y);
        }
        if (!(height > 0))
            throw new ArgumentException("A plant must reach above its origin.", nameof(mesh));

        var packed = new PackedVertex[vertices.Length];
        for (var index = 0; index < packed.Length; index++)
        {
            var (root, direction, flexibility, leaf) = vertices[index];
            if (flexibility is not (>= 0 and <= 1) || !Inside(leaf) ||
                flexibility > 0 && (!Inside(root) || root.Y > height || !(MathF.Abs(direction.LengthSquared() - 1) <= 0.001f)))
                throw new ArgumentException($"Wind weights of vertex {index} are out of range.", nameof(vertices));
            if (flexibility == 0) (root, direction) = (default, default);
            // A small flexibility must not turn a branch into a part of the trunk.
            var stiff = flexibility == 0 ? 0 : Math.Max(1, (int)MathF.Round(flexibility * 127));
            packed[index] = new(Pair(root.X, root.Y), Pair(root.Z, leaf.X), Pair(leaf.Y, leaf.Z),
                Byte(direction.X) | Byte(direction.Y) << 8 | Byte(direction.Z) << 16 | (uint)stiff << 24);
        }
        return new(mesh, packed, bend, extent, height);

        bool Inside(Vector3 value) => MathF.Abs(value.X) <= extent && MathF.Abs(value.Y) <= extent && MathF.Abs(value.Z) <= extent;
        uint Pair(float low, float high) => (ushort)Step(low / extent, short.MaxValue) | (uint)(ushort)Step(high / extent, short.MaxValue) << 16;
        static uint Byte(float value) => (byte)(sbyte)Step(value, 127);
        static int Step(float value, int steps) => (int)MathF.Round(Math.Clamp(value, -1, 1) * steps);
    }

    // The trunk moves the root of a part along an arc, whose chord is never longer than the height of that root. From there the part
    // keeps its length. Its angle to the chord shrinks by at most the turn of the branch and half the turn of the trunk. A turned
    // leaf adds no more than its arc.
    private float MeasureRadius()
    {
        var radius = 0d;
        for (var index = 0; index < _vertices.Length; index++)
        {
            var position = Mesh.Positions[index];
            var (root, direction, flexibility, leafRoot) = Unpack(index);
            double height = Math.Max(flexibility > 0 ? root.Y : position.Y, 0);
            var onTrunk = new Vector3(0, (float)height, 0);
            if (flexibility == 0) root = onTrunk;
            var part = position - root;
            double length = part.Length();
            var trunk = Bend.Trunk * height / Height;
            var branch = flexibility * (double)Bend.Branch * Math.Max(1, direction.Length());
            var angle = length > 0 ? Math.Acos(Math.Clamp(part.Y / length, -1, 1)) : 0;
            var turned = 2 * length * Math.Cos(Math.Max(0, angle - branch - trunk / 2));
            // The longest and the shortest chord. Lengths between them never reach farther than both.
            var chord = height * (1 - trunk * trunk / 24);
            var reach = Math.Sqrt(Math.Max(0, length * length + Math.Max(height * (height + turned), chord * (chord + turned))));
            radius = Math.Max(radius, reach + Vector3.Distance(root, onTrunk) + Bend.Leaf * (double)Vector3.Distance(position, leafRoot));
        }
        return MathF.BitIncrement((float)(radius * 1.0001));
    }

    /// <summary>The values that the vertex shader reads.</summary>
    internal (Vector3 Root, Vector3 Direction, float Flexibility, Vector3 Leaf) Unpack(int index)
    {
        var (rootXY, rootZLeafX, leafYZ, branch) = _vertices[index];
        var scale = RootExtent / short.MaxValue;
        return (scale * new Vector3(Low(rootXY), High(rootXY), Low(rootZLeafX)),
            new Vector3((sbyte)(byte)branch, (sbyte)(byte)(branch >> 8), (sbyte)(byte)(branch >> 16)) / 127, (branch >> 24) / 127f,
            scale * new Vector3(High(rootZLeafX), Low(leafYZ), High(leafYZ)));

        static float Low(uint value) => (short)(ushort)value;
        static float High(uint value) => (short)(ushort)(value >> 16);
    }
}

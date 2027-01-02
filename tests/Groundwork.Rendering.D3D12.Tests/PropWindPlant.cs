using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Groundwork.Rendering.Assets;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>A small tree with weights for the wind, for the tests of #617.</summary>
internal static class PropWindPlant
{
    internal static readonly PropWindBend Bend = new(.16f, .5f, .6f);
    internal static readonly RenderWind Storm = new(Vector3.Normalize(new(.8f, 0, .6f)), 1, 12.3, new(40, 0, 30));

    internal sealed record Plant(RenderMesh Mesh, PropWindVertex[] Vertices)
    {
        internal PropWindWeights Weights { get; } = PropWindWeights.Create(Mesh, Vertices, Bend);

        // Each triangle has its own plane and half of a texture.
        internal CookedVertexAttributes Attributes()
        {
            var positions = Mesh.Positions;
            var (count, normals, coordinates) = (positions.Length, 16, 16 + positions.Length * 12);
            var bytes = new byte[16 + count * 36];
            "GWVA"u8.CopyTo(bytes);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), count);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 7);
            for (var vertex = 0; vertex < count; vertex++)
            {
                var (first, corner) = (vertex / 3 * 3, vertex % 3);
                var edge = positions[first + 1] - positions[first];
                MemoryMarshal.Write(bytes.AsSpan(normals + vertex * 12), Vector3.Normalize(Vector3.Cross(edge, positions[first + 2] - positions[first])));
                MemoryMarshal.Write(bytes.AsSpan(coordinates + vertex * 8), new Vector2(corner == 1 ? 1 : 0, corner == 2 ? 1 : 0));
                MemoryMarshal.Write(bytes.AsSpan(coordinates + count * 8 + vertex * 16), new Vector4(Vector3.Normalize(edge), 1));
            }
            Assert.AreEqual(CookedAssetReadError.None, CookedVertexAttributesReader.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)),
                count, new(bytes.Length, bytes.Length, count), out var attributes));
            return attributes!;
        }
    }

    // A trunk of 3 m with sixteen branches that carry six leaves each.
    internal static Plant Create(uint leafColor = 0xff287838)
    {
        var random = new Random(617);
        List<Vector3> positions = [];
        List<uint> colors = [];
        List<PropWindVertex> wind = [];
        for (var part = 0; part < 6; part++)
            for (var side = 0; side < 5; side++)
            {
                var (low, high) = (part * .5f, part * .5f + .5f);
                Trunk(Ring(side, low), Ring(side + 1, low), Ring(side + 1, high));
                Trunk(Ring(side, low), Ring(side + 1, high), Ring(side, high));
            }
        for (var branch = 0; branch < 16; branch++)
        {
            var root = new Vector3(0, 1.1f + branch * .12f, 0);
            var direction = Vector3.Normalize(new(MathF.Cos(branch * 2.4f), .25f, MathF.Sin(branch * 2.4f)));
            var side = .05f * Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitY));
            var flexibility = .4f + .04f * branch;
            Add(0xff203c58, root - side, root + side, root + direction, new(root, direction, flexibility, default), leaf: false);
            for (var leaf = 0; leaf < 6; leaf++)
            {
                var foot = root + direction * (.35f + .11f * leaf);
                var along = Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .6f, random.NextSingle() - .5f)) * .42f;
                var across = Vector3.Normalize(Vector3.Cross(along, direction)) * .15f;
                Add(leafColor, foot, foot + along * .6f + across, foot + along, new(root, direction, flexibility, foot), leaf: true);
            }
        }
        return new(RenderMesh.Create(positions.ToArray(), Enumerable.Range(0, positions.Count).Select(static index => (uint)index).ToArray(),
            colors.ToArray()), wind.ToArray());

        static Vector3 Ring(int side, float height) =>
            new((.14f - .03f * height) * MathF.Cos(side * MathF.Tau / 5), height, (.14f - .03f * height) * MathF.Sin(side * MathF.Tau / 5));

        void Trunk(Vector3 a, Vector3 b, Vector3 c)
        {
            positions.AddRange([a, b, c]);
            colors.AddRange([0xff203c58, 0xff203c58, 0xff203c58]);
            wind.AddRange([PropWindVertex.Trunk(a), PropWindVertex.Trunk(b), PropWindVertex.Trunk(c)]);
        }

        void Add(uint color, Vector3 a, Vector3 b, Vector3 c, PropWindVertex vertex, bool leaf)
        {
            foreach (var position in new[] { a, b, c })
            {
                positions.Add(position);
                colors.Add(color);
                wind.Add(leaf ? vertex : vertex with { LeafRoot = position });
            }
        }
    }

    internal static Vector3[] Moved(Plant plant, in RenderWind wind, in PropModel model, PropPoint eye, PropPoint origin, PropPoint cell,
        Vector3 translation, Quaternion rotation)
    {
        var constants = PropWind.Constants(wind, plant.Weights, model, eye, origin);
        var offset = cell.RelativeTo(origin);
        var moved = new Vector3[plant.Mesh.Positions.Length];
        for (var vertex = 0; vertex < moved.Length; vertex++)
            moved[vertex] = PropWind.Bend(constants, plant.Weights, vertex, translation, new((float)offset.X, (float)offset.Y, (float)offset.Z), rotation);
        return moved;
    }
}

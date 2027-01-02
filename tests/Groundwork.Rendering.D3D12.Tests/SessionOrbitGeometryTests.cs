using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SessionOrbitGeometryTests
{
    private static readonly PlanetVector[] Points =
        [new(-2, -1, 4096), new(2, -1, 4096), new(2, 1, 4096), new(-2, 1, 4096)];

    [TestMethod]
    public void OrbitalVerticesKeepCanonicalMaterialColorsAndWinding()
    {
        uint[] colors = [0xff010203, 0xff040506, 0xff070809, 0xff0a0b0c];
        var source = RenderMesh.Create([new(-2, -1, 4096), new(2, -1, 4096), new(2, 1, 4096), new(-2, 1, 4096)],
            [0, 1, 2, 0, 2, 3], colors);

        Assert.IsTrue(D3D12Renderer.TryBuildOrbitalTerrainMesh(source, Points, [7, 19, 19, 7], out var mesh));
        Assert.IsNotNull(mesh);
        CollectionAssert.AreEqual(new uint[] { 1, 2, 0, 3, 4, 5 }, mesh.Indices.ToArray());
        CollectionAssert.AreEqual(new[] { colors[0], colors[1], colors[2], colors[0], colors[2], colors[3] },
            mesh.Colors.ToArray());
        CollectionAssert.AreEqual(new ushort[] { 7, 19, 19, 7, 19, 7 },
            mesh.TerrainAppearance.ToArray().Select(static vertex => vertex.Material).ToArray());
        Assert.AreEqual(source.Positions[0], mesh.Positions[0]);
        Assert.AreEqual(mesh.Positions[0], mesh.Positions[3]);
        Assert.AreEqual(mesh.PackedNormals[0], mesh.PackedNormals[3]);

        var a = PlanetTriplanarMapping.FromCanonical(Points[0]);
        var b = PlanetTriplanarMapping.FromCanonical(Points[1]);
        var c = PlanetTriplanarMapping.FromCanonical(Points[2]);
        Assert.IsTrue(PlanetTriplanarMapping.TryGetTriangleAnchor(a, b, c, out var anchor));
        Assert.AreEqual(PlanetTriplanarMapping.ToLocalTexels(a, anchor), mesh.TerrainAppearance[0].Texels);
        Assert.IsTrue(mesh.TerrainAppearance[0].HasMapping);
    }

    [TestMethod]
    public void OrbitalVerticesKeepTheNormalsOfTheirSource()
    {
        Vector3[] positions = [new(-2, -1, 4096), new(2, -1, 4096), new(2, 1, 4096), new(-2, 1, 4096)];
        Vector3[] normals = [new(3, 0, 4), Vector3.UnitY, Vector3.UnitX, new(0, -2, 2)];
        var source = RenderMesh.Create(positions, [0, 1, 2, 0, 2, 3], [], normals);
        Assert.IsTrue(D3D12Renderer.TryBuildOrbitalTerrainMesh(source, Points, [7, 7, 7, 7], out var mesh));
        CollectionAssert.AreEqual(source.Indices.ToArray().Select(index => PackedTerrainNormal.Encode(normals[index])).ToArray(),
            mesh!.PackedNormals.ToArray());
        Assert.ThrowsExactly<ArgumentException>(() => RenderMesh.Create(positions, [0, 1, 2], [], [Vector3.UnitX]));
    }

    [TestMethod]
    public void WideOrbitalTriangleUsesTheExistingMaterialFallback()
    {
        var source = RenderMesh.Create([new(-1250, 0, 4096), new(1250, 0, 4096), new(0, 5, 4096)], [0, 1, 2]);
        Assert.IsTrue(D3D12Renderer.TryBuildOrbitalTerrainMesh(source,
            [new(-1250, 0, 4096), new(1250, 0, 4096), new(0, 5, 4096)], [7, 7, 7], out var mesh));
        Assert.IsNotNull(mesh);
        foreach (var vertex in mesh.TerrainAppearance)
        {
            Assert.AreEqual((ushort)7, vertex.Material);
            Assert.IsFalse(vertex.HasMapping);
            Assert.AreEqual(Vector3.Zero, vertex.Texels);
        }
    }

    [TestMethod]
    public void OrbitalSourceRejectsGeometryFromADifferentCanonicalCut()
    {
        var source = RenderMesh.Create([new(-1, 0, 4096), new(1, 0, 4096), new(0, 1, 4096)], [0, 1, 2]);
        Assert.ThrowsExactly<ArgumentException>(() => D3D12Renderer.TryBuildOrbitalTerrainMesh(source,
            [new(-1, 0, 4096), new(1, 0, 4096), new(0, 1, 4097)], [7, 7, 7], out _));
    }

    [TestMethod]
    public void LargeOrbitalMeshSharesVerticesAndKeepsEveryTriangle()
    {
        // 48,672 triangles of 8 m. With vertices of their own they would need 146,016.
        const int edge = 157;
        var canonical = new PlanetVector[edge * edge];
        var materials = new ushort[canonical.Length];
        var colors = new uint[canonical.Length];
        for (var index = 0; index < canonical.Length; index++)
        {
            var (x, y) = (index % edge, index / edge);
            canonical[index] = new((x - edge / 2) * 8 + .3, (y - edge / 2) * 8 - .7, 8_192 + 20 * Math.Sin(x * .1) * Math.Cos(y * .07));
            materials[index] = (ushort)(x / 9 % 3 + 1);
            colors[index] = 0xff000000u | (uint)index;
        }
        var triangles = new List<uint>();
        for (var y = 0u; y + 1 < edge; y++)
        for (var x = 0u; x + 1 < edge; x++)
        {
            var a = y * edge + x;
            triangles.AddRange([a, a + 1, a + edge + 1, a, a + edge + 1, a + edge]);
        }
        var positions = Array.ConvertAll(canonical, static point => new Vector3((float)point.X, (float)point.Y, (float)point.Z));
        Assert.IsGreaterThan(RenderMesh.MaximumVertexCount, triangles.Count);
        Assert.IsTrue(D3D12Renderer.TryBuildOrbitalTerrainMesh(RenderMesh.Create(positions, triangles.ToArray(), colors), canonical, materials, out var shared));
        Assert.AreEqual(triangles.Count, shared!.Indices.Length);
        Assert.IsLessThan(canonical.Length * 3 / 2, shared.Positions.Length);

        // Halves with vertices of their own are the reference.
        var half = triangles.Count / 6 * 3;
        foreach (var start in new[] { 0, half })
        {
            var part = triangles.GetRange(start, start == 0 ? half : triangles.Count - half).ToArray();
            Assert.IsTrue(D3D12Renderer.TryBuildOrbitalTerrainMesh(RenderMesh.Create(positions, part, colors), canonical, materials, out var own));
            for (var corner = 0; corner < part.Length; corner++)
            {
                var (one, other) = ((int)shared.Indices[start + corner], (int)own!.Indices[corner]);
                Assert.AreEqual(own.Positions[other], shared.Positions[one]);
                Assert.AreEqual(own.Colors[other], shared.Colors[one]);
                Assert.AreEqual(own.PackedNormals[other], shared.PackedNormals[one]);
                Assert.AreEqual(own.TerrainAppearance[other].MaterialAndMapping, shared.TerrainAppearance[one].MaterialAndMapping);
                // Both anchors lie whole repeats apart, by the same amount at all corners of a triangle.
                var apart = Apart(corner);
                Assert.AreEqual(Apart(corner - corner % 3), apart);
                Assert.AreEqual(Vector3.Zero, apart - 256 * Round(apart / 256));

                Vector3 Apart(int at) => Round(64 * (shared.TerrainAppearance[(int)shared.Indices[start + at]].Texels -
                    own.TerrainAppearance[(int)own.Indices[at]].Texels)) / 64;
            }
        }

        static Vector3 Round(Vector3 value) => new(MathF.Round(value.X), MathF.Round(value.Y), MathF.Round(value.Z));
    }

    [TestMethod]
    public void OrbitalMeshAboveTheVertexLimitIsDeclined()
    {
        // No two triangles share a vertex here.
        var canonical = new PlanetVector[RenderMesh.MaximumVertexCount];
        for (var index = 0; index < canonical.Length; index++)
            canonical[index] = new(index % 3 - 1, index / 3 * .01, 4_096);
        var positions = Array.ConvertAll(canonical, static point => new Vector3((float)point.X, (float)point.Y, (float)point.Z));
        var materials = Enumerable.Repeat((ushort)7, canonical.Length).ToArray();
        // One more triangle connects two places that are far apart, so its anchor is another one.
        var indices = Enumerable.Range(0, canonical.Length).Select(static index => (uint)index).Append(0u).Append(1u).Append((uint)canonical.Length - 1).ToArray();
        Assert.IsFalse(D3D12Renderer.TryBuildOrbitalTerrainMesh(RenderMesh.Create(positions, indices), canonical, materials, out var mesh));
        Assert.IsNull(mesh);
    }
}

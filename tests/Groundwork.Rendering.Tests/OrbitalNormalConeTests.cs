using System.Globalization;
using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class OrbitalNormalConeTests
{
    [TestMethod]
    public void FlatPatchFacesAwayOnlyFromCamerasBehindItsPlane()
    {
        // A unit square at z = 1 facing +Z on a shell of radius 1.
        Vector3[] positions = [new(-.1f, -.1f, 1), new(.1f, -.1f, 1), new(.1f, .1f, 1), new(-.1f, .1f, 1)];
        uint[] indices = [0, 1, 2, 0, 2, 3];
        Assert.IsTrue(OrbitalNormalCone.TryCreate(positions, indices, Vector3.Zero, out var cone));
        Assert.IsTrue(OrbitalMeshBounds.TryCreate(positions, Vector3.Zero, out var bounds));

        Assert.IsFalse(Horizon(new(0, 0, 5)).IsBackFacing(cone, bounds), "Seen from the front.");
        Assert.IsTrue(Horizon(new(0, 0, -5)).IsBackFacing(cone, bounds), "Seen from behind.");
        Assert.IsTrue(Horizon(new(5, 0, .5f)).IsBackFacing(cone, bounds), "Below the plane of the patch.");
        // In the patch plane the faces are edge-on: a boundary keeps the group.
        Assert.IsFalse(Horizon(new(5, 0, 1)).IsBackFacing(cone, bounds));
        Assert.IsFalse(Horizon(new(5, 0, 1.0001f)).IsBackFacing(cone, bounds));
        Assert.IsFalse(default(OrbitalHorizon).IsBackFacing(cone, bounds), "A default horizon never rejects.");
        Assert.IsFalse(Horizon(new(0, 0, -5)).IsBackFacing(default, bounds), "An invalid cone never rejects.");
    }

    [TestMethod]
    public void UnresolvableOrWideGroupsHaveNoCone()
    {
        Vector3[] square = [new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1)];
        // Opposite windings span 180 degrees.
        Assert.IsFalse(OrbitalNormalCone.TryCreate(square, [0, 1, 2, 2, 1, 0], Vector3.Zero, out _));
        // A ridge folded almost flat back on itself: normals nearly opposite, the cone is too wide.
        Vector3[] fold = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 1, -1e-4f)];
        Assert.IsFalse(OrbitalNormalCone.TryCreate(fold, [0, 1, 2, 1, 0, 3], Vector3.Zero, out _));
        // Only exactly degenerate triangles, a nonfinite vertex, an index out of range, or no triangles.
        Assert.IsFalse(OrbitalNormalCone.TryCreate(square, [0, 0, 1], Vector3.Zero, out _));
        Assert.IsFalse(OrbitalNormalCone.TryCreate([new(float.NaN, 0, 0), square[1], square[2]], [0, 1, 2], Vector3.Zero, out _));
        Assert.IsFalse(OrbitalNormalCone.TryCreate(square, [0, 1, 4], Vector3.Zero, out _));
        Assert.IsFalse(OrbitalNormalCone.TryCreate(square, [], Vector3.Zero, out _));
        // Float differences and their products are exact in binary64, so even a thin sliver keeps its true normal.
        Vector3[] sliver = [new(0, 0, 1), new(1, 1, 1), new(1 + 1.1920929e-7f, 1, 1)];
        Assert.IsTrue(OrbitalNormalCone.TryCreate(sliver, [0, 2, 1], Vector3.Zero, out _));
        // An exactly degenerate triangle beside a valid one is skipped: it covers no pixels.
        Assert.IsTrue(OrbitalNormalCone.TryCreate(square, [0, 1, 2, 0, 0, 3], Vector3.Zero, out var cone));
        Assert.IsTrue(cone.IsValid);
    }

    [TestMethod]
    public void ReliefShellRejectsOnlyBackFacingTrianglesAndAddsToTheHorizon()
    {
        var tiles = ReliefShell(.012f);
        Assert.IsTrue(OrbitalHorizon.TryGetClosedShellRadiusBounds(tiles, Vector3.Zero, out var inner, out var outer));
        var cones = new OrbitalNormalCone[tiles.Length];
        var bounds = new OrbitalMeshBounds[tiles.Length];
        var withCone = 0;
        for (var index = 0; index < tiles.Length; index++)
        {
            var mesh = tiles[index].Mesh;
            if (OrbitalNormalCone.TryCreate(mesh.Positions, mesh.Indices, Vector3.Zero, out cones[index]))
                withCone++;
            Assert.IsTrue(OrbitalMeshBounds.TryCreate(mesh.Positions, Vector3.Zero, out bounds[index]));
        }
        Assert.AreEqual(tiles.Length, withCone, "Every relief tile must have a usable cone.");

        var random = new Random(212);
        long total = 0, horizonOnly = 0, combined = 0, coneChecks = 0;
        var perDistance = new Dictionary<double, (long Total, long Horizon, long Combined)>();
        foreach (var distance in new[] { 1.15, 1.5, 3, 10, 40 })
        for (var view = 0; view < 40; view++)
        {
            var direction = Vector3.Normalize(new Vector3(
                (float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1)));
            var eye = direction * (float)distance;
            Assert.IsTrue(OrbitalHorizon.TryCreate(eye, Vector3.Zero, inner, outer, .01, out var horizon));
            long viewTotal = 0, viewHorizon = 0, viewCombined = 0;
            for (var index = 0; index < tiles.Length; index++)
            {
                var triangles = tiles[index].Mesh.Indices.Length / 3;
                var occluded = horizon.IsOccluded(bounds[index]);
                var back = horizon.IsBackFacing(cones[index], bounds[index]);
                viewTotal += triangles;
                if (!occluded) viewHorizon += triangles;
                if (!occluded && !back) viewCombined += triangles;
                if (!back)
                    continue;
                // Oracle: every triangle of a rejected group faces away from the eye at all three vertices.
                coneChecks++;
                AssertEveryTriangleFacesAway(tiles[index].Mesh, eye, $"d={distance} view={view} tile={index}");
            }
            total += viewTotal;
            horizonOnly += viewHorizon;
            combined += viewCombined;
            var sum = perDistance.GetValueOrDefault(distance);
            perDistance[distance] = (sum.Total + viewTotal, sum.Horizon + viewHorizon, sum.Combined + viewCombined);
        }

        Assert.IsGreaterThan(0L, coneChecks);
        Assert.IsLessThan(horizonOnly, combined, "The cone must reject groups the horizon keeps.");
        foreach (var (distance, value) in perDistance)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"distance {distance}: submitted horizon {value.Horizon}/{value.Total}, horizon+cone {value.Combined}/{value.Total} " +
                $"({100d * (value.Horizon - value.Combined) / value.Horizon:F1}% fewer)"));
    }

    private static void AssertEveryTriangleFacesAway(RenderMesh mesh, Vector3 eye, string message)
    {
        var positions = mesh.Positions;
        var indices = mesh.Indices;
        for (var index = 0; index < indices.Length; index += 3)
        {
            var a = positions[(int)indices[index]];
            var b = positions[(int)indices[index + 1]];
            var c = positions[(int)indices[index + 2]];
            var n = Cross(Sub(b, a), Sub(c, a));
            foreach (var p in new[] { a, b, c })
            {
                var v = Sub(eye, p);
                Assert.IsLessThan(0d, n.X * v.X + n.Y * v.Y + n.Z * v.Z, $"{message} triangle {index / 3}");
            }
        }

        static (double X, double Y, double Z) Sub(Vector3 l, Vector3 r) =>
            ((double)l.X - r.X, (double)l.Y - r.Y, (double)l.Z - r.Z);
        static (double X, double Y, double Z) Cross((double X, double Y, double Z) l, (double X, double Y, double Z) r) =>
            (l.Y * r.Z - l.Z * r.Y, l.Z * r.X - l.X * r.Z, l.X * r.Y - l.Y * r.X);
    }

    private static OrbitalHorizon Horizon(Vector3 eye)
    {
        Assert.IsTrue(OrbitalHorizon.TryCreate(eye, Vector3.Zero, .5, 1.5, 0, out var horizon) ||
            OrbitalHorizon.TryCreate(eye, Vector3.Zero, .5, eye.Length() * .9, 0, out horizon));
        return horizon;
    }

    // A closed 96-tile cube-sphere of radius 1 with deterministic relief, wound outward.
    internal static RenderMeshInstance[] ReliefShell(float relief)
    {
        const int tilesPerSide = 4, cells = 16, row = cells + 1;
        var tiles = new List<RenderMeshInstance>(RenderMeshRegion.FixedOrbitalTileCount);
        Vector3[] normals = [Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitZ];
        foreach (var normal in normals)
        {
            var axis = MathF.Abs(normal.Y) > .5f ? Vector3.UnitZ : Vector3.UnitY;
            var horizontal = Vector3.Cross(axis, normal);
            var vertical = Vector3.Cross(normal, horizontal);
            for (var tileY = 0; tileY < tilesPerSide; tileY++)
            for (var tileX = 0; tileX < tilesPerSide; tileX++)
            {
                var positions = new Vector3[row * row];
                for (var y = 0; y < row; y++)
                for (var x = 0; x < row; x++)
                {
                    var u = (tileX * cells + x) * (2f / (tilesPerSide * cells)) - 1;
                    var v = (tileY * cells + y) * (2f / (tilesPerSide * cells)) - 1;
                    var direction = Vector3.Normalize(normal + u * horizontal + v * vertical);
                    // Depends only on the direction, so shared edge vertices stay identical.
                    var height = relief * MathF.Sin(9 * direction.X + 2) * MathF.Cos(7 * direction.Y - 1) * MathF.Sin(5 * direction.Z + 3);
                    positions[y * row + x] = direction * (1 + height);
                }
                var indices = new uint[cells * cells * 6];
                var next = 0;
                for (uint y = 0; y < cells; y++)
                for (uint x = 0; x < cells; x++)
                {
                    var a = y * row + x;
                    indices[next++] = a;
                    indices[next++] = a + 1;
                    indices[next++] = a + row;
                    indices[next++] = a + 1;
                    indices[next++] = a + row + 1;
                    indices[next++] = a + row;
                }
                tiles.Add(new(RenderMesh.Create(positions, indices), Vector3.Zero));
            }
        }
        return tiles.ToArray();
    }
}

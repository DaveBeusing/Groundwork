using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeOpticalDistantTerrainTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SheetIsAppendedWithoutChangingNearMeshes(bool appearance)
    {
        var (sheet, frame) = Sheet();
        var near = Near(sheet, frame, appearance);
        Assert.IsTrue(D3D12Renderer.TryAppendDistantTerrain(near, sheet, frame, long.MaxValue, long.MaxValue, null, out var combined));
        Assert.IsNotNull(combined);
        Assert.AreEqual(near.Instances.Length + 1, combined.Instances.Length);
        for (var index = 0; index < near.Instances.Length; index++)
            Assert.AreSame(near.Instances[index].Mesh, combined.Instances[index].Mesh);
        var added = combined.Instances[^1].Mesh;
        Assert.AreEqual(sheet.Triangles.Length * 3, added.Positions.Length);
        Assert.AreEqual(appearance, !added.TerrainAppearance.IsEmpty);
        for (var vertex = 0; vertex < added.TerrainAppearance.Length; vertex += 3)
        {
            Assert.IsTrue(added.TerrainAppearance[vertex].HasMapping && added.TerrainAppearance[vertex + 1].HasMapping);
            // Texels keep the physical scale of 64 per metre beyond the near window.
            var texels = added.TerrainAppearance[vertex + 1].Texels - added.TerrainAppearance[vertex].Texels;
            var expected = (added.Positions[vertex + 1] - added.Positions[vertex]) * PlanetTriplanarMapping.TexelsPerMeter;
            Assert.IsLessThan(0.05f, Vector3.Distance(expected, texels));
        }
    }

    [TestMethod]
    [DataRow(false, 24, 24)]
    [DataRow(true, 40, 40)]
    public void SheetIsLeftOutWhenItNeedsMoreThanTheRemainingCredits(bool appearance, int nativeStride, int packingStride)
    {
        var (sheet, frame) = Sheet();
        var near = Near(sheet, frame, appearance);
        var vertices = sheet.Triangles.Length * 3L;
        // Near and sheet have the same size here. Native buffers round up to 64 KiB.
        var native = 2 * vertices * nativeStride + 65535 & ~65535L;
        var packing = 3 * vertices * packingStride;
        Assert.IsTrue(D3D12Renderer.TryAppendDistantTerrain(near, sheet, frame, native, packing, null, out _));
        Assert.IsFalse(D3D12Renderer.TryAppendDistantTerrain(near, sheet, frame, native - 1, packing, null, out var combined));
        Assert.IsNull(combined);
        Assert.IsFalse(D3D12Renderer.TryAppendDistantTerrain(near, sheet, frame, native, packing - 1, null, out combined),
            "A textured near region must never receive an untextured sheet.");
        Assert.IsNull(combined);
        Assert.IsFalse(D3D12Renderer.TryAppendDistantTerrain(near, sheet, frame, native, packing, (_, _, _) => null, out combined));
        Assert.IsNull(combined);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PackingBesideTheNearTerrainGivesTheSameRegion(bool appearance)
    {
        var (sheet, frame) = Sheet();
        var near = Near(sheet, frame, appearance);
        Assert.IsTrue(D3D12Renderer.TryAppendDistantTerrain(near, sheet, frame, long.MaxValue, long.MaxValue, null, out var expected));
        var stride = appearance ? 40 : 24;
        // Near and sheet have the same size here: one live and one copied batch each, or one after the other.
        var peak = 4 * sheet.Triangles.Length * 3L * stride;
        foreach (var packing in new[] { long.MaxValue, peak, peak - 1 })
        {
            var actual = D3D12Renderer.PackVolumeTerrainWithDistant([sheet], sheet, frame, long.MaxValue, packing, null,
                out _, out var included, appearance);
            Assert.IsTrue(included);
            AssertSame(expected!, actual!);
        }
        var alone = D3D12Renderer.PackVolumeTerrainWithDistant([sheet], sheet, frame, long.MaxValue,
            3 * sheet.Triangles.Length * 3L * stride - 1, null, out _, out var fits, appearance);
        Assert.IsFalse(fits);
        AssertSame(near, alone!);
    }

    [TestMethod]
    public void ColorsFollowTheGroundOfTheirOwnVertex()
    {
        var (sheet, frame) = Sheet();
        var mesh = D3D12Renderer.PackVolumeTerrain([sheet], frame, long.MaxValue, long.MaxValue,
            static (_, normal, _) => PackedTerrainNormal.Encode(normal), out var rejected, false)!.Instances[0].Mesh;
        Assert.IsFalse(rejected);
        Assert.IsTrue(mesh.Colors.SequenceEqual(mesh.PackedNormals));
        Assert.IsGreaterThan(100, mesh.PackedNormals.ToArray().Distinct().Count());
        // The normal points out of the planet in the axes of the planet.
        var vertex = sheet.Triangles[0].A;
        var up = Vector3.Normalize(new Vector3(sheet.Origin.X, sheet.Origin.Y, sheet.Origin.Z) + vertex.Position);
        Assert.IsGreaterThan(.5f, Vector3.Dot(vertex.Normal, up));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void VolumePackingInRangesKeepsEveryVertexInPlace(bool appearance)
    {
        var (sheet, frame) = Sheet();
        static uint? Color(PlanetVector position, Vector3 normal, ushort material) =>
            (uint)(long)(position.X * 64) ^ PackedTerrainNormal.Encode(normal) ^ material;
        // One sheet is packed in a single pass. Enough copies fill several worker ranges and a second batch.
        Assert.IsLessThan(8192, sheet.Triangles.Length);
        PlanetVolumeMesh[] copies = [.. Enumerable.Repeat(sheet, 40_000 / sheet.Triangles.Length + 1)];
        var single = Pack([sheet]).Instances[0].Mesh;
        var whole = Pack(copies);
        Assert.HasCount(2, whole.Instances.ToArray());
        for (var index = 0; index < copies.Length * single.Positions.Length; index++)
        {
            var (batch, place) = Math.DivRem(index, RenderMesh.MaximumVertexCount);
            var (mesh, vertex) = (whole.Instances[batch].Mesh, index % single.Positions.Length);
            Assert.IsTrue(single.Positions[vertex] == mesh.Positions[place] && single.Colors[vertex] == mesh.Colors[place] &&
                single.PackedNormals[vertex] == mesh.PackedNormals[place] &&
                single.Indices[vertex] % 3 == mesh.Indices[place] % 3 && mesh.Indices[place] / 3 == place / 3 &&
                (!appearance || single.TerrainAppearance[vertex] == mesh.TerrainAppearance[place]), $"Vertex {index} differs.");
        }

        Assert.IsNull(D3D12Renderer.PackVolumeTerrain(copies, frame, long.MaxValue, long.MaxValue,
            static (position, _, _) => position.X > 0 ? null : 1u, out var refused, appearance));
        Assert.IsTrue(refused);
        // An origin too far away fails like in a single pass, not with the exception of a worker group.
        var remote = PlanetLocalFrame.Create(new(0, 1e60, 0));
        Assert.AreEqual(Failure([sheet]), Failure(copies));

        RenderMeshRegion Pack(PlanetVolumeMesh[] meshes)
        {
            var region = D3D12Renderer.PackVolumeTerrain(meshes, frame, long.MaxValue, long.MaxValue, Color, out var rejected, appearance);
            Assert.IsFalse(rejected);
            Assert.IsNotNull(region);
            return region;
        }
        Type Failure(PlanetVolumeMesh[] meshes) => Assert.Throws<ArgumentException>(() => D3D12Renderer.PackVolumeTerrain(meshes,
            remote, long.MaxValue, long.MaxValue, null, out _, appearance)).GetType();
    }

    [TestMethod]
    public void RejectedColorsAndFailuresWaitForTheSheet()
    {
        var (sheet, frame) = Sheet();
        var running = 0;
        uint? Reject(PlanetVector position, Vector3 normal, ushort material)
        {
            Interlocked.Increment(ref running);
            Thread.Yield();
            Interlocked.Decrement(ref running);
            return position.X > 0 ? null : uint.MaxValue;
        }
        Assert.IsNull(D3D12Renderer.PackVolumeTerrainWithDistant([sheet], sheet, frame, long.MaxValue, long.MaxValue, Reject,
            out var rejected, out var included, false));
        Assert.IsTrue(rejected && !included);
        Assert.AreEqual(0, Volatile.Read(ref running));
    }

    private static void AssertSame(RenderMeshRegion expected, RenderMeshRegion actual)
    {
        Assert.AreEqual(expected.Instances.Length, actual.Instances.Length);
        for (var index = 0; index < expected.Instances.Length; index++)
        {
            var (first, second) = (expected.Instances[index].Mesh, actual.Instances[index].Mesh);
            Assert.IsTrue(first.Positions.SequenceEqual(second.Positions) && first.Indices.SequenceEqual(second.Indices) &&
                first.Colors.SequenceEqual(second.Colors) && first.TerrainAppearance.SequenceEqual(second.TerrainAppearance));
        }
    }

    [TestMethod]
    public void ForegroundSupportCoversTheFineBoxAndEveryHill()
    {
        var (field, window, frame) = Source();
        var sheet = PlanetDistantTerrain.Build(field, window, 800);
        var low = window.Minimum.Vertex(0, 0, 0);
        var edge = window.Width * PlanetDescriptor.BrickEdge;
        PropPoint fineMinimum = new(low.X, low.Y, low.Z), fineMaximum = new(low.X + edge, low.Y + edge, low.Z + edge);
        var (minimum, maximum) = new D3D12Renderer.DistantTerrainBounds(sheet).ExpandForegroundSupport(fineMinimum, fineMaximum, 1);
        Assert.IsTrue(minimum.X <= fineMinimum.X && minimum.Y <= fineMinimum.Y && minimum.Z <= fineMinimum.Z);
        Assert.IsTrue(maximum.X >= fineMaximum.X && maximum.Y >= fineMaximum.Y && maximum.Z >= fineMaximum.Z);
        // The composite fades within half a metre of the box.
        Assert.IsTrue(sheet.MinimumMeters.X - minimum.X > 1 && sheet.MinimumMeters.Y - minimum.Y > 1 && sheet.MinimumMeters.Z - minimum.Z > 1);
        Assert.IsTrue(maximum.X - sheet.MaximumMeters.X > 1 && maximum.Y - sheet.MaximumMeters.Y > 1 && maximum.Z - sheet.MaximumMeters.Z > 1);

        // Low and high flight cameras inside the box keep valid depth bounds at the longer range.
        foreach (var height in new[] { 2f, 60f })
        {
            var view = Matrix4x4.CreateLookTo(new(16, height, 16), Vector3.Normalize(new(1.5f, -1, 0)), Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.05f, 16f / 9, .08f, 2400);
            PropPoint origin = new(frame.Origin.X, frame.Origin.Y, frame.Origin.Z);
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, origin, fineMinimum, fineMaximum,
                sheet.OuterRadiusMeters, 2560, 1440, new uint[GpuOpticalRasterCoverage.WordCount], out var rays, 4096, minimum, maximum));
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreateForegroundDepthBounds(rays, origin, projection, 4096,
                minimum, maximum, 2560, 1440, out var bounds));
            // The composite needs W - Z above this rounding ledger. A tight far plane leaves the last hills without haze.
            var corner = 800 * Math.Sqrt(2) + 120;
            Assert.IsGreaterThan(1.2 * bounds.FineMaximum.W, .08 * (1 - corner / 2400), "The last hills must pass the far-plane proof.");
        }
    }

    [TestMethod]
    public void OnlyGroundToTheHorizonCompletesTheScene()
    {
        var (field, window, _) = Source();
        PropPoint eye = new(16, 4140, 16);
        var sheet = new D3D12Renderer.DistantTerrainBounds(PlanetDistantTerrain.Build(field, window, 400));
        Assert.IsFalse(sheet.CompletesScene(eye, 100_000), "Ground beyond the sheet is missing.");
        var ground = PlanetDistantTerrain.Build(new PlanetHorizon(field), window, 400, 0, 70_000);
        Assert.IsTrue(ground.ReachesHorizon, $"The ground ends after {ground.SheetTriangles} triangles.");
        var whole = new D3D12Renderer.DistantTerrainBounds(ground);
        Assert.IsTrue(whole.CompletesScene(eye, 100_000));
        // The far plane must lie behind every vertex.
        var (low, high) = (ground.MinimumMeters, ground.MaximumMeters);
        var farthest = new[] { low.X, high.X }.SelectMany(x => new[] { low.Z, high.Z }.Select(z =>
            Math.Sqrt((x - eye.X) * (x - eye.X) + (low.Y - eye.Y) * (low.Y - eye.Y) + (z - eye.Z) * (z - eye.Z)))).Max();
        Assert.IsTrue(whole.CompletesScene(eye, farthest + 1));
        Assert.IsFalse(whole.CompletesScene(eye, farthest - 1));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ASurfaceColorsAndRaisesOnlyTheSheet(bool appearance)
    {
        var (field, window, frame) = Source();
        var natural = PlanetDistantTerrain.Build(field, window, 200);
        var wooded = natural.WithSurface(static (in PlanetDistantPlace place) => new(0x40002000u | place.Material, 3));
        static uint? Near(PlanetVector position, Vector3 normal, ushort material) => 0xff0000ff;
        var before = D3D12Renderer.PackVolumeTerrainWithDistant([natural.Mesh], natural.Mesh, frame, long.MaxValue, long.MaxValue, Near,
            out _, out _, appearance)!;
        var after = D3D12Renderer.PackVolumeTerrainWithDistant([natural.Mesh], wooded.Mesh, frame, long.MaxValue, long.MaxValue, Near,
            out var rejected, out var included, appearance)!;
        Assert.IsTrue(included && !rejected);
        Assert.IsTrue(before.Instances[0].Mesh.Colors.SequenceEqual(after.Instances[0].Mesh.Colors) &&
            before.Instances[0].Mesh.Positions.SequenceEqual(after.Instances[0].Mesh.Positions));
        var sheet = after.Instances[1].Mesh;
        Assert.IsTrue(sheet.Colors.SequenceEqual(wooded.Mesh.Colors));
        Assert.IsFalse(sheet.Positions.SequenceEqual(before.Instances[1].Mesh.Positions));
        Assert.IsTrue(sheet.PackedNormals.SequenceEqual(before.Instances[1].Mesh.PackedNormals));
        Assert.AreEqual(appearance, !sheet.TerrainAppearance.IsEmpty);
        // The policy of the renderer is not asked for the sheet, whether it follows or lies beside the near terrain.
        var near = D3D12Renderer.PackVolumeTerrain([natural.Mesh], frame, long.MaxValue, long.MaxValue, Near, out _, appearance)!;
        Assert.IsTrue(D3D12Renderer.TryAppendDistantTerrain(near, wooded.Mesh, frame, long.MaxValue, long.MaxValue,
            static (_, _, _) => null, out var appended));
        AssertSame(after, appended!);
    }

    [TestMethod]
    public void AnEditReusesTheSheetOnlyWithTheSameColors()
    {
        var (field, window, frame) = Source();
        var natural = PlanetDistantTerrain.Build(field, window, 200);
        var green = natural.WithSurface(static (in PlanetDistantPlace _) => new(0xff00ff00, 0)).Mesh;
        var same = natural.WithSurface(static (in PlanetDistantPlace _) => new(0xff00ff00, 0)).Mesh;
        var snow = natural.WithSurface(static (in PlanetDistantPlace _) => new(0xffffffff, 0)).Mesh;
        var first = Pack(green, null);
        Assert.AreNotEqual(0, Pack(same, first).SharedTriangles);
        foreach (var other in new[] { snow, natural.Mesh })
        {
            var pack = Pack(other, first);
            Assert.AreEqual(0, pack.SharedTriangles);
            Assert.IsFalse(pack.Slices[^1].Mesh.Colors.SequenceEqual(first.Slices[^1].Mesh.Colors));
        }

        D3D12Renderer.VolumeTerrainPack Pack(PlanetVolumeMesh sheet, D3D12Renderer.VolumeTerrainPack? previous) =>
            D3D12Renderer.PackVolumeTerrainReusing([natural.Mesh], sheet, frame, long.MaxValue, long.MaxValue, null, out _, out _, false, previous)!;
    }

    private static RenderMeshRegion Near(PlanetVolumeMesh mesh, PlanetLocalFrame frame, bool appearance)
    {
        var near = D3D12Renderer.PackVolumeTerrain([mesh], frame, long.MaxValue, long.MaxValue, null, out _, appearance);
        Assert.IsNotNull(near);
        return near;
    }

    private static (PlanetVolumeMesh Mesh, PlanetLocalFrame Frame) Sheet()
    {
        var (field, window, frame) = Source();
        return (PlanetDistantTerrain.Build(field, window, 200).Mesh, frame);
    }

    private static (PlanetDensityField Field, VolumeStreamingSelection Window, PlanetLocalFrame Frame) Source()
    {
        const int unit = PlanetDensityField.UnitsPerCell;
        var recipe = new PlanetLandformRecipe(1024, -24 * unit, 32 * unit,
            new(192, 24 * unit), new(96, 12 * unit), new(24, 2 * unit), 48, 1, 2);
        var descriptor = new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("144ad5db-7b9f-48fc-b316-beb39905c48e"), 42, 1, 1, 1, recipe.ParameterSha256, 4096);
        var center = new PlanetVector(0, 4096, 0);
        var window = VolumeStreamingSelection.Select(descriptor, center, new(1, 0, 0));
        return (new PlanetDensityField(descriptor, recipe), window, PlanetLocalFrame.Create(center));
    }
}

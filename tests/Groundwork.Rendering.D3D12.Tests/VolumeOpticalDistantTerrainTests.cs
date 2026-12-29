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
        Assert.IsFalse(D3D12Renderer.TryAppendDistantTerrain(near, sheet, frame, native, packing, (_, _) => null, out combined));
        Assert.IsNull(combined);
    }

    private static RenderMeshRegion Near(PlanetVolumeMesh mesh, PlanetLocalFrame frame, bool appearance)
    {
        var near = D3D12Renderer.PackVolumeTerrain([mesh], frame, long.MaxValue, long.MaxValue, null, out _, appearance);
        Assert.IsNotNull(near);
        return near;
    }

    private static (PlanetVolumeMesh Mesh, PlanetLocalFrame Frame) Sheet()
    {
        const int unit = PlanetDensityField.UnitsPerCell;
        var recipe = new PlanetLandformRecipe(1024, -24 * unit, 32 * unit,
            new(192, 24 * unit), new(96, 12 * unit), new(24, 2 * unit), 48, 1, 2);
        var descriptor = new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("144ad5db-7b9f-48fc-b316-beb39905c48e"), 42, 1, 1, 1, recipe.ParameterSha256, 4096);
        var center = new PlanetVector(0, 4096, 0);
        var window = VolumeStreamingSelection.Select(descriptor, center, new(1, 0, 0));
        return (PlanetDistantTerrain.Build(new PlanetDensityField(descriptor, recipe), window, 200).Mesh,
            PlanetLocalFrame.Create(center));
    }
}

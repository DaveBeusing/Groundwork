using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSnowGroundBrightensOnlyExposedTerrainAndKeepsDepth(bool pbr)
    {
        const int width = 128, height = 80;
        using var gpu = SnowGroundDevice(0xff303030, sceneColor: true);
        var scene = SceneOutputScene() with { Fog = null,
            TerrainMaterial = pbr ? new PbrMaterialDescriptor(new(.15f), 0, .8f, 1, Vector3.Zero, 1) : null };
        ulong sequence = 0;
        var snow = SnowGroundRain(-4);
        var baseline = Render(snow with { GroundSnow = 0 });
        AssertSameImage(baseline, Render(snow with { GroundSnow = 0 }));
        var whitened = Render(snow);
        var changed = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(baseline.DepthAt(x, y), whitened.DepthAt(x, y));
            if (!Changed(baseline, whitened, x, y)) continue;
            changed++;
            Assert.IsLessThan(width / 2, x, "Downward terrain changed.");
            for (var channel = 0; channel < 3; channel++)
                Assert.IsGreaterThanOrEqualTo(baseline.ColorAt(x, y)[channel], whitened.ColorAt(x, y)[channel]);
        }
        Assert.IsGreaterThan(300, changed);
        foreach (var top in new[] { float.NaN, float.NegativeInfinity, 0f, -6f })
        {
            var sheltered = SnowGroundRain(top);
            AssertSameImage(Render(sheltered with { GroundSnow = 0 }), Render(sheltered));
        }
        var transformed = scene with { World = Matrix4x4.CreateTranslation(.1f, 0, 0), TerrainMaterial = null };
        AssertSameImage(Draw(transformed with { Rain = snow with { GroundSnow = 0 } }), Draw(transformed with { Rain = snow }));
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderRain rain) => Draw(scene with { Rain = rain });
        OffscreenFrame Draw(RenderScene value) => GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, value));
    }

    [TestMethod]
    public void WarpSnowGroundNeverDarkensBrightTerrainAndLegacyOutputStaysUnchanged()
    {
        foreach (var sceneColor in new[] { false, true })
        {
            using var gpu = SnowGroundDevice(uint.MaxValue, sceneColor);
            var scene = SceneOutputScene() with { Fog = null };
            var snow = SnowGroundRain(-4);
            var before = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene with { Rain = snow with { GroundSnow = 0 } }));
            var after = GpuDevice.RenderOffscreen(gpu, 96, 64, new(2, Vector4.UnitW, scene with { Rain = snow }));
            AssertSameImage(before, after);
            CloseFilteringDevice(gpu);
            Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
        }
    }

    private static RenderRain SnowGroundRain(float top) => new(1, Vector3.UnitX, Vector3.UnitZ, Vector3.Zero, 2,
        new(.2f), RainGround((_, _) => top)) { Snow = 1, GroundSnow = 1 };

    private static GpuDevice SnowGroundDevice(uint color, bool sceneColor)
    {
        Vector3[] positions = [new(-1.6f, -1, -4), new(0, -1, -4), new(-1.6f, 1, -4), new(0, 1, -4),
            new(0, -1, -4), new(1.6f, -1, -4), new(0, 1, -4), new(1.6f, 1, -4)];
        var facing = PackedTerrainNormal.Encode(Vector3.UnitZ);
        var averted = PackedTerrainNormal.Encode(-Vector3.UnitZ);
        var mesh = RenderMesh.CreateWithTerrainNormals(positions, [0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7],
            Enumerable.Repeat(color, 8).ToArray(), [facing, facing, facing, facing, averted, averted, averted, averted]);
        return new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(mesh, Vector3.Zero)]), sceneColorOutput: sceneColor ? new(1, SmoothEdges: false) : null);
    }
}

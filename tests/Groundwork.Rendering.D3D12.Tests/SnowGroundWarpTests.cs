using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSnowGroundBrightensOnlyExposedTerrainAndKeepsDepth(bool pbr) =>
        VerifySnowGroundBrightensOnlyExposedTerrainAndKeepsDepth(warp: true, pbr);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(false)]
    [DataRow(true)]
    public void HardwareSnowGroundBrightensOnlyExposedTerrainAndKeepsDepth(bool pbr)
    {
        RequireHardwareSnowGround();
        VerifySnowGroundBrightensOnlyExposedTerrainAndKeepsDepth(warp: false, pbr);
    }

    private static void VerifySnowGroundBrightensOnlyExposedTerrainAndKeepsDepth(bool warp, bool pbr)
    {
        const int width = 128, height = 80;
        using var gpu = SnowGroundDevice(0xff303030, sceneColor: true, warp);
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
    public void WarpSnowGroundNeverDarkensBrightTerrainAndLegacyOutputStaysUnchanged() =>
        VerifySnowGroundNeverDarkensBrightTerrainAndLegacyOutputStaysUnchanged(warp: true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void HardwareSnowGroundNeverDarkensBrightTerrainAndLegacyOutputStaysUnchanged()
    {
        RequireHardwareSnowGround();
        VerifySnowGroundNeverDarkensBrightTerrainAndLegacyOutputStaysUnchanged(warp: false);
    }

    private static void VerifySnowGroundNeverDarkensBrightTerrainAndLegacyOutputStaysUnchanged(bool warp)
    {
        foreach (var sceneColor in new[] { false, true })
        {
            using var gpu = SnowGroundDevice(uint.MaxValue, sceneColor, warp);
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

    private static void RequireHardwareSnowGround()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SNOW_GROUND_HARDWARE") != "1")
            Assert.Inconclusive("NOT RUN: set GROUNDWORK_SNOW_GROUND_HARDWARE=1 in an exclusive NVIDIA validation window.");
    }

    private static GpuDevice SnowGroundDevice(uint color, bool sceneColor, bool warp)
    {
        Vector3[] positions = [new(-1.6f, -1, -4), new(0, -1, -4), new(-1.6f, 1, -4), new(0, 1, -4),
            new(0, -1, -4), new(1.6f, -1, -4), new(0, 1, -4), new(1.6f, 1, -4)];
        var facing = PackedTerrainNormal.Encode(Vector3.UnitZ);
        var averted = PackedTerrainNormal.Encode(-Vector3.UnitZ);
        var mesh = RenderMesh.CreateWithTerrainNormals(positions, [0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7],
            Enumerable.Repeat(color, 8).ToArray(), [facing, facing, facing, facing, averted, averted, averted, averted]);
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new([new(mesh, Vector3.Zero)]), sceneColorOutput: sceneColor ? new(1, SmoothEdges: false) : null);
        try
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            if (!warp)
            {
                Assert.IsFalse(gpu.Adapter.IsSoftware);
                Assert.AreEqual(0x10deU, gpu.Adapter.VendorId, "The bounded hardware snow smoke requires NVIDIA.");
                Console.WriteLine($"Snow ground adapter: {gpu.Adapter.Description}; vendor=0x{gpu.Adapter.VendorId:x}; driver={gpu.Adapter.DriverVersion}");
            }
            return gpu;
        }
        catch
        {
            gpu.Dispose();
            throw;
        }
    }
}

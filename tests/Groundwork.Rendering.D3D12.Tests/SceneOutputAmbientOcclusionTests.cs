using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly RenderAmbientOcclusion FullOcclusion = new(1.5f, 1);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanPutsAmbientOcclusionBetweenObjectsAndWater(bool foreground)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            Optical: foreground, ForegroundReplay: foreground, ForegroundWorld: foreground, Water: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var open));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { AmbientOcclusion = true }, out var plan));
        var order = plan!.Passes.Select(pass => pass.Id).ToArray();
        RenderPassId[] added = foreground
            ? [GpuPassPlan.AmbientOcclusion, GpuPassPlan.ForegroundLegacyAmbientOcclusionApply, GpuPassPlan.AmbientOcclusionApply]
            : [GpuPassPlan.AmbientOcclusion, GpuPassPlan.AmbientOcclusionApply];
        Assert.IsTrue(added.SequenceEqual(order.Where(added.Contains)));
        Assert.IsTrue(open!.Passes.Select(pass => pass.Id).SequenceEqual(order.Except(added)));
        Assert.AreEqual(Array.IndexOf(order, GpuPassPlan.Props) + (foreground ? 1 : 2), Array.IndexOf(order, GpuPassPlan.AmbientOcclusionApply));
        Assert.AreEqual(Array.IndexOf(order, GpuPassPlan.Water) - 1, Array.IndexOf(order, GpuPassPlan.AmbientOcclusionApply));
        if (foreground)
        {
            Assert.AreEqual(Array.IndexOf(order, GpuPassPlan.ForegroundLegacyTerrain) + 1, Array.IndexOf(order, GpuPassPlan.AmbientOcclusion));
            Assert.AreEqual(Array.IndexOf(order, GpuPassPlan.ForegroundLegacyWater) - 1,
                Array.IndexOf(order, GpuPassPlan.ForegroundLegacyAmbientOcclusionApply));
            // Without a visible replay, the first pass moves to the optical world.
            Assert.IsTrue(GpuPassPlan.TryCreate(shape with { AmbientOcclusion = true, CompositeOwnsOpaque = true }, out var owned));
            var single = owned!.Passes.Select(pass => pass.Id).ToArray();
            Assert.IsFalse(single.Contains(GpuPassPlan.ForegroundLegacyAmbientOcclusionApply));
            Assert.AreEqual(Array.IndexOf(single, GpuPassPlan.Props) + 1, Array.IndexOf(single, GpuPassPlan.AmbientOcclusion));
            Assert.AreEqual(Array.IndexOf(single, GpuPassPlan.Props) + 2, Array.IndexOf(single, GpuPassPlan.AmbientOcclusionApply));
        }
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { AmbientOcclusion = true, SceneColor = false, Water = false }, out _));
    }

    [TestMethod]
    public void WarpSceneOutputAmbientOcclusionMatchesTheReference()
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        using var gpu = OcclusionCornerDevice(new(1, SmoothEdges: false), diagnostics);
        var scene = SceneOutputScene() with
        {
            Tint = new(.5f, .5f, .5f, 1), Sunlight = new(Vector3.Normalize(new(0, 1, 1)), new(.5f), new(.4f)),
        };
        ulong sequence = 0;
        var plain = Render(null);
        AssertPasses(false);
        var drawn = Render(FullOcclusion);
        AssertPasses(true);
        AssertSameImage(drawn, Render(FullOcclusion));
        AssertSameImage(plain, Render(FullOcclusion with { Strength = 0 }));
        AssertPasses(false);
        AssertSameImage(plain, Render(null));

        var constants = AmbientOcclusion.Prepare(FullOcclusion, scene.View, scene.VerticalFieldOfView, width, height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog);
        var (places, rows) = AmbientOcclusion.Reduced(width, height);
        var visibility = new float[places * rows];
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < places; x++)
            visibility[y * places + x] = (float)(Half)AmbientOcclusion.Visibility(constants, plain.DepthAt, x, y);
        int dark = 0, open = 0, different = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), drawn.DepthAt(x, y));
            var factor = AmbientOcclusion.Filter(constants, plain.DepthAt, (px, py) => visibility[py * places + px], x, y);
            var before = plain.ColorAt(x, y);
            var after = drawn.ColorAt(x, y);
            Assert.AreEqual(before[3], after[3]);
            if (factor == 1) open++;
            if (factor < .8f) dark++;
            var color = 255 * GpuDevice.EncodeSceneColor(factor * new Vector3(Linear(before[0]), Linear(before[1]), Linear(before[2])), 1);
            // One step of the display value before the effect and one after it.
            for (var channel = 0; channel < 3; channel++)
                if (MathF.Abs(color[channel] - after[channel]) > 2.5f)
                {
                    different++;
                    break;
                }
        }
        // A sample on the border between two pixels can round to either of them.
        Assert.IsLessThan(width * height / 1000, different);
        Assert.IsGreaterThan(500, dark);
        Assert.IsGreaterThan(width * height / 4, open);

        // Another extent needs another target.
        AssertSameSize(GpuDevice.RenderOffscreen(gpu, 96, 64, new(++sequence, Vector4.UnitW, scene with { AmbientOcclusion = FullOcclusion })));
        // An odd extent rounds the reduced one up.
        var odd = GpuDevice.RenderOffscreen(gpu, 97, 65, new(++sequence, Vector4.UnitW, scene with { AmbientOcclusion = FullOcclusion }));
        Assert.AreEqual((97, 65), (odd.Width, odd.Height));
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        static void AssertSameSize(OffscreenFrame frame) => Assert.AreEqual((96, 64), (frame.Width, frame.Height));

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }

        OffscreenFrame Render(RenderAmbientOcclusion? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { AmbientOcclusion = value }));

        void AssertPasses(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.AmbientOcclusion, out _));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.AmbientOcclusionApply, out _));
        }
    }

    [TestMethod]
    public void WarpSceneOutputWithoutLinearColorIgnoresAmbientOcclusion()
    {
        using var gpu = OcclusionCornerDevice(null);
        var scene = SceneOutputScene();
        var plain = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene));
        AssertSameImage(plain, GpuDevice.RenderOffscreen(gpu, 96, 64, new(2, Vector4.UnitW, scene with { AmbientOcclusion = FullOcclusion })));
        CloseFilteringDevice(gpu);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputAmbientOcclusionOnlyDarkensBelowCloudsAndFog()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: -.15f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: -.15f)) };
        var open = await run.Draw(camera);
        var drawn = await run.Draw(camera with { AmbientOcclusion = new(8, 1) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, open.Snapshot.OpticalStatus);
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus);
        foreach (var pass in new[] { GpuPassPlan.AmbientOcclusion, GpuPassPlan.AmbientOcclusionApply, GpuPassPlan.ForegroundLegacyAmbientOcclusionApply })
        {
            Assert.IsFalse(open.Snapshot.TryGetPass(pass, out _));
            Assert.IsTrue(drawn.Snapshot.TryGetPass(pass, out _));
        }
        for (var y = 0; y < open.Pixels.Height; y++)
        for (var x = 0; x < open.Pixels.Width; x++)
        {
            Assert.AreEqual(open.Pixels.DepthAt(x, y), drawn.Pixels.DepthAt(x, y));
            for (var channel = 0; channel < 3; channel++)
                Assert.IsLessThanOrEqualTo(open.Pixels.ColorAt(x, y)[channel] + 1, drawn.Pixels.ColorAt(x, y)[channel], $"Pixel {x},{y}.");
            if (open.Pixels.DepthAt(x, y) == 1)
                Assert.IsFalse(Changed(open.Pixels, drawn.Pixels, x, y), $"Sky at {x},{y}.");
        }
    }

    // Ground one metre below the camera that ends at a wall six metres ahead.
    private static GpuDevice OcclusionCornerDevice(D3D12SceneColorOutput? output, ResourceDiagnostics? diagnostics = null)
    {
        var up = PackedTerrainNormal.Encode(Vector3.UnitY);
        var facing = PackedTerrainNormal.Encode(Vector3.UnitZ);
        Vector3[] positions = [new(-8, -1, -1), new(8, -1, -1), new(-8, -1, -6), new(8, -1, -6),
            new(-8, -1, -6), new(8, -1, -6), new(-8, 8, -6), new(8, 8, -6)];
        var mesh = RenderMesh.CreateWithTerrainNormals(positions, [0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7],
            Enumerable.Repeat(uint.MaxValue, 8).ToArray(), [up, up, up, up, facing, facing, facing, facing]);
        var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(mesh, Vector3.Zero)]), resourceDiagnostics: diagnostics,
            skyLookupPrototype: false, skySolarTable: false, sceneColorOutput: output);
        AssertPlanetAdapter(gpu.Adapter, true);
        return gpu;
    }
}

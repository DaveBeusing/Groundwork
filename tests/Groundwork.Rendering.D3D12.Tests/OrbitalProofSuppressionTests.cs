using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void OrbitalProofSuppressionPreservesPixelsAndInvalidatesRetainedColor(bool warp)
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REUSE_BACKGROUND") != "1")
            Assert.Inconclusive("The preserved Atlas swapchain is an opt-in prototype.");
        const int width = 128, height = 96;
        var tiles = ClosedCubeTiles();
        var marker = new RenderMeshInstance(RenderMesh.Create(
            [new(20, 0, -1.05f), new(20.1f, 0, -1.05f), new(20, .1f, -1.05f)],
            [0, 1, 2, 2, 1, 0]), Vector3.Zero);
        var region = RenderMeshRegion.CreateFixedOrbital(tiles, marker, true, true, .9);
        Assert.IsTrue(region.UsesOrbitalHorizon);
        using var gpu = new GpuDevice(warp: warp, enableDebugLayer: true, enableDred: true,
            region: region, twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            fuseTerrainSky: true, flatFusedSky: true, sessionOrbitalMeshes: true);
        AssertPlanetAdapter(gpu.Adapter, warp);
        using (var target = gpu.CreateSkyTimingTargetForTests(width, height, preservesColor: true))
        {
            var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
                Matrix4x4.CreateLookAt(new(0, 0, 4), Vector3.Zero, Vector3.UnitY), 1, .1f, 20);
            var frame = new RenderFrame(1, new(.15f, .25f, .35f, 1), scene) { Sky = SkyFixture() };
            var before = gpu.RenderDamageReadbackForTests(target, frame, out var first);
            Assert.IsNull(first);
            var mesh = gpu.ActiveMeshGeometry;
            var buffers = gpu.LiveMeshBuffers;
            var bytes = gpu.LiveMeshBytes;
            frame = frame with { Sequence = 2, Scene = scene with { SuppressOrbitalHorizon = true } };
            var revealed = gpu.RenderDamageReadbackForTests(target, frame, out var suppressedDamage);
            Assert.IsNull(suppressedDamage, "Invalidating a proof requires full retained-color refresh.");
            var full = GpuDevice.RenderOffscreen(gpu, width, height, frame);
            Assert.AreSame(mesh, gpu.ActiveMeshGeometry);
            Assert.AreEqual(buffers, gpu.LiveMeshBuffers);
            Assert.AreEqual(bytes, gpu.LiveMeshBytes);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.IsTrue(full.ColorAt(x, y).SequenceEqual(revealed.ColorAt(x, y)), $"Fallback RGBA {x},{y}.");
                Assert.AreEqual(full.DepthAt(x, y), revealed.DepthAt(x, y), $"Fallback depth {x},{y}.");
            }
            frame = frame with { Sequence = 3, Scene = scene };
            var restored = gpu.RenderDamageReadbackForTests(target, frame, out var restoredDamage);
            Assert.IsNull(restoredDamage, "A new admitted proof must also refresh retained coverage.");
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.IsTrue(before.ColorAt(x, y).SequenceEqual(restored.ColorAt(x, y)), $"Readmitted RGBA {x},{y}.");
                Assert.AreEqual(before.DepthAt(x, y), restored.DepthAt(x, y), $"Readmitted depth {x},{y}.");
            }
        }
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled,
            gpu.FinalDebugSummary, null), true);
    }
}

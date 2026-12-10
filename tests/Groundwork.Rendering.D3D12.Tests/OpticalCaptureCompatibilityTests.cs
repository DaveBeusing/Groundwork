using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpActualOpticalCompositionIsUnqualifiedButLegacyFallbackCaptureRemainsComplete()
    {
        var marker = new RenderMeshInstance(RenderMesh.Create(
            [new(20, 0, -1.05f), new(20.1f, 0, -1.05f), new(20, .1f, -1.05f)], [0, 1, 2, 2, 1, 0]), Vector3.Zero);
        var region = RenderMeshRegion.CreateFixedOrbital(ClosedCubeTiles(), marker, true, true, .9);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(new(0, 0, 4), Vector3.Zero, Vector3.UnitY), 1, .1f, 20);
        var sky = new RenderSky(new(0, 0, 4), -Vector3.UnitZ, Vector3.UnitY, 1,
            1, 1.1f, .01f, .005f, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero,
            Vector3.UnitX, 0, .01f, 7)
        {
            Celestial = new(Quaternion.Identity, 0, 0),
            Optical = new(1) { ReferenceBody = true, SceneOrigin = new PropPoint(0, 0, 0) },
        };
        var frame = new RenderFrame(1, Vector4.Zero, scene) { Sky = sky, OrbitalCaptureBinding = OrbitalBindingA };
        foreach (var enabled in new[] { false, true })
        {
            var trace = new GpuOrbitalCaptureTrace(4);
            using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
                twilightPreview: true, opticalPreview: enabled, skySolarTable: false, fuseTerrainSky: false,
                region: region, orbitalCapture: trace);
            _ = GpuDevice.RenderOffscreen(gpu, 128, 96, frame);
            Assert.IsTrue(trace.TryRead(out var captured));
            Assert.AreEqual(frame, captured.Frame);
            Assert.AreEqual(!enabled, captured.Complete,
                "Actual optical composition is outside the admitted capture profile; a merely requested legacy fallback is not.");
            Assert.IsTrue(captured.MatrixAvailable);
            Assert.AreEqual(97, captured.GroupCount);
            Assert.IsGreaterThan(0UL, captured.QueueFence);
            Assert.AreEqual(enabled ? D3D12OpticalStatus.Ready : D3D12OpticalStatus.LegacyFallback, gpu.OpticalStatusForTests);
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }
    }
}

using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class MeshUploadObservationTests
{
    [TestMethod]
    public void MeshUploadTotalsSaturateAndSurviveRecordingAndResourceRelease()
    {
        var diagnostics = new ResourceDiagnostics();
        Assert.IsFalse(diagnostics.TryRead(out var unavailable));
        Assert.AreEqual(default(D3D12MeshUploadObservation), unavailable.MeshUploads);
        diagnostics.RecordMeshBufferCreation(ulong.MaxValue - 7);
        diagnostics.RecordMeshBufferCreation(16);
        diagnostics.RecordMeshMapAttempt();
        Assert.IsTrue(diagnostics.TryRead(out var attempted));
        Assert.AreEqual(new D3D12MeshUploadObservation(2, ulong.MaxValue, 1, 0), attempted.MeshUploads);
        Assert.IsTrue(attempted.LedgerOverflowed);
        diagnostics.RecordMeshMapSuccess();
        diagnostics.Track(123, D3D12ResourceOwner.Terrain, 8192);
        diagnostics.BeginRecording();
        diagnostics.BeginPass(GpuPassPlan.Terrain);
        diagnostics.Release(123);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(new D3D12MeshUploadObservation(2, ulong.MaxValue, 1, 1), released.MeshUploads);
        Assert.IsTrue(released.LedgerOverflowed);
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("D3D12MeshReplacementWarp")]
    public void WarpMeshUploadsCountWidthAndKeepSuccessfulWorkAfterPackingFailure()
    {
        var diagnostics = new ResourceDiagnostics();
        var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new RenderMeshRegion([new(RenderMesh.Create([], []), Vector3.Zero)]), resourceDiagnostics: diagnostics);
        using (gpu)
        {
            AssertAdapter(gpu.Adapter, useWarp: true);
            Assert.IsFalse(diagnostics.TryRead(out _));
            var emptyFrame = new RenderFrame(1, new(0, 0, 0, 1), new RenderScene(Matrix4x4.Identity,
                new(1, 0, 0, 1), Matrix4x4.Identity, MathF.PI / 2, NearPlane, FarPlane));
            _ = GpuDevice.RenderOffscreen(gpu, TerrainWidth, TerrainHeight, emptyFrame);
            Assert.IsTrue(diagnostics.TryRead(out var empty));
            Assert.AreEqual(default(D3D12MeshUploadObservation), empty.MeshUploads);
            var triangle = RenderMesh.Create([new(-1, -1, -64), new(1, -1, -64), new(0, 1, -64)], [0, 1, 2]);
            var previous = gpu.ActiveMeshGeometry;
            var prepared = gpu.PrepareMeshGeometry(new RenderMeshRegion([new(triangle, Vector3.Zero)]));
            previous?.Dispose();
            gpu.ActiveMeshGeometry = prepared;
            Assert.IsTrue(diagnostics.TryRead(out var packed));
            Assert.AreEqual(new D3D12MeshUploadObservation(1, 56, 1, 1), packed.MeshUploads);
            Assert.AreEqual(56, prepared.PackedBytes);
            var active = gpu.ActiveMeshGeometry;
            var nativeBytes = gpu.LiveMeshBytes;
            var overflow = RenderMesh.Create([Vector3.Zero, new Vector3(float.MaxValue, 0, 0), Vector3.UnitY], [0, 1, 2]);
            var candidate = new RenderMeshPair(new(triangle, Vector3.Zero), new(overflow, new(float.MaxValue, 0, 0)));
            Assert.ThrowsExactly<ArgumentException>(() => { using var unexpected = gpu.PrepareMeshGeometry(candidate); });
            Assert.AreSame(active, gpu.ActiveMeshGeometry);
            Assert.AreEqual(1, gpu.LiveMeshBuffers);
            Assert.AreEqual(nativeBytes, gpu.LiveMeshBytes);
            Assert.IsTrue(diagnostics.TryRead(out var failed));
            Assert.AreEqual(new D3D12MeshUploadObservation(2, 168, 2, 2), failed.MeshUploads);
            var frame = new RenderFrame(2, new(0, 0, 0, 1), new RenderScene(Matrix4x4.Identity,
                new(1, 0, 0, 1), Matrix4x4.Identity, MathF.PI / 2, NearPlane, FarPlane));
            _ = GpuDevice.RenderOffscreen(gpu, TerrainWidth, TerrainHeight, frame);
            Assert.IsTrue(diagnostics.TryRead(out var readback));
            Assert.AreEqual(failed.MeshUploads, readback.MeshUploads);
            Assert.IsNull(gpu.CaptureDred());
        }
        AssertCleanDiagnostics(new D3D12DiagnosticsSnapshot(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled,
            gpu.FinalDebugSummary, null), diagnosticsRequested: true);
        if (gpu.DebugLayerEnabled)
            Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
    }

    [TestMethod]
    [TestCategory("D3D12WarpDebugLayer")]
    public void WarpLegacyCubeUploadsOneBufferAndReadbackDoesNotCountAsMeshMapping()
    {
        var diagnostics = new ResourceDiagnostics();
        var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, resourceDiagnostics: diagnostics);
        using (gpu)
        {
            AssertAdapter(gpu.Adapter, useWarp: true);
            Assert.IsNull(gpu.ActiveMeshGeometry);
            // CreateCubeGeometry's one buffer contains 36 vertices, each float3 + uint color.
            // This is description.Width, not the aligned backing size or number of draw instances.
            const ulong cubeDescriptionWidthBytes = 36 * (3 * sizeof(float) + sizeof(uint));
            Assert.IsTrue(diagnostics.TryRead(out var cube));
            Assert.AreEqual(new D3D12MeshUploadObservation(1, cubeDescriptionWidthBytes, 1, 1), cube.MeshUploads);
            var near = new RenderScene(Matrix4x4.CreateTranslation(0, 0, -2), new Vector4(1, 0, 0, 1),
                Matrix4x4.Identity, 1, .2f, 10);
            var far = near with { World = Matrix4x4.CreateTranslation(0, 0, -4) };
            _ = GpuDevice.RenderOffscreen(gpu, 160, 96, new RenderFrame(1, new(0, 0, 0, 1), near), far);
            Assert.IsTrue(diagnostics.TryRead(out var readback));
            Assert.AreEqual(cube.MeshUploads, readback.MeshUploads);
            Assert.IsNull(gpu.CaptureDred());
        }
        AssertCleanDiagnostics(new D3D12DiagnosticsSnapshot(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled,
            gpu.FinalDebugSummary, null), diagnosticsRequested: true);
        if (gpu.DebugLayerEnabled)
            Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);
    }
}

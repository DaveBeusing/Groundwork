namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class OpticalPipelineTraceTests
{
    [TestMethod]
    public void PipelineTraceKeepsTheFirstRecordsAndCountsDrops()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12PipelineTrace(0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12PipelineTrace(int.MaxValue));
        var trace = new D3D12PipelineTrace(1);
        var first = new D3D12PipelineMarker("Cube.ps.dxil", 3, 5, 0);
        trace.Record(first);
        trace.Record(first with { Shader = "Sky.ps.dxil" });
        CollectionAssert.AreEqual(new[] { first }, trace.Read(out var dropped));
        Assert.AreEqual(1L, dropped);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpPipelineTraceRecordsEachCreatedPipeline()
    {
        var trace = new D3D12PipelineTrace();
        using var gpu = new GpuDevice(warp: true, pipelineTrace: trace);
        _ = GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(1, System.Numerics.Vector4.UnitW,
            new RenderScene(System.Numerics.Matrix4x4.Identity, System.Numerics.Vector4.One,
                System.Numerics.Matrix4x4.CreateLookAt(new(0, 0, 3), default, System.Numerics.Vector3.UnitY), 1, .1f, 10)));
        var records = trace.Read(out var dropped);
        Assert.AreEqual(0L, dropped);
        Assert.IsTrue(records.Any(static record => record.Shader == "Cube.ps.dxil"));
        foreach (var record in records)
        {
            Assert.AreEqual(0, record.HResult);
            Assert.IsGreaterThan(record.StartedQpc, record.FinishedQpc);
        }
    }
}

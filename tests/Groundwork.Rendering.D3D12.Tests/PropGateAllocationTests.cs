using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropGateAllocationTests
{
    [TestMethod]
    public void FirstContendedPropGateAfterOwnerWarmupAllocatesNothing()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        for (var i = 0; i < 64; i++) _ = props.ReadStatistics();
        var ready = 0;
        var worker = new Thread(() =>
        {
            lock (props.Gate)
            {
                Volatile.Write(ref ready, 1);
                Thread.Sleep(100);
            }
        });
        worker.Start();
        while (Volatile.Read(ref ready) == 0) Thread.SpinWait(64);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var statistics = props.ReadStatistics();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        worker.Join();
        Assert.AreEqual(default(D3D12PropStatistics), statistics);
        Console.WriteLine($"PROP FIRST CONTENTION: allocated={allocated}; runtime={Environment.Version}");
        Assert.AreEqual(0L, allocated);
    }
}

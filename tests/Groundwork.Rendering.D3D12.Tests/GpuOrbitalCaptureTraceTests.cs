using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class GpuOrbitalCaptureTraceTests
{
    private const string Binding = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    [TestMethod]
    public void CaptureQueuePreservesEarliestRecordsAndReportsCapacityLoss()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new GpuOrbitalCaptureTrace(0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new GpuOrbitalCaptureTrace(GpuOrbitalCaptureTrace.MaximumCapacity + 1));
        var trace = new GpuOrbitalCaptureTrace(2);
        var owner = trace.TryAttach();
        Assert.IsGreaterThan(0L, owner);
        trace.Record(owner, Sample(1)); trace.Record(owner, Sample(2)); trace.Record(owner, Sample(3));
        Assert.AreEqual(1L, trace.DroppedCount);
        Assert.AreEqual(2L, trace.WrittenCount);
        Assert.IsTrue(trace.TryRead(out var first)); Assert.AreEqual(1UL, first.Sequence);
        Assert.IsTrue(trace.TryRead(out var second)); Assert.AreEqual(2UL, second.Sequence);
        Assert.IsFalse(trace.TryRead(out _));
        trace.Record(owner, Sample(4)); Assert.IsTrue(trace.TryRead(out var next)); Assert.AreEqual(4UL, next.Sequence);
    }

    [TestMethod]
    public void AttachmentMisuseNeverCreatesASecondWriterOrSilentlyPublishes()
    {
        var trace = new GpuOrbitalCaptureTrace(2);
        var first = trace.TryAttach();
        Assert.AreEqual(0L, trace.TryAttach()); Assert.AreEqual(1L, trace.AttachmentFailures);
        trace.Detach(first + 1);
        Assert.AreEqual(0L, trace.TryAttach()); Assert.AreEqual(2L, trace.AttachmentFailures);
        trace.Record(first, Sample(1)); trace.Detach(first);
        var second = trace.TryAttach(); Assert.IsGreaterThan(first, second);
        trace.Record(first, Sample(2)); trace.Record(second, Sample(3));
        Assert.AreEqual(1L, trace.DroppedCount);
        Assert.IsTrue(trace.TryRead(out var one)); Assert.AreEqual(1UL, one.Sequence);
        Assert.IsTrue(trace.TryRead(out var three)); Assert.AreEqual(3UL, three.Sequence);
    }

    [TestMethod]
    public async Task SingleProducerConsumerPublishesWholeRecordsWithoutDuplicates()
    {
        const int count = 20_000;
        var trace = new GpuOrbitalCaptureTrace(7);
        var owner = trace.TryAttach();
        var done = 0;
        var producer = Task.Run(() =>
        {
            for (ulong sequence = 1; sequence <= count; sequence++) trace.Record(owner, Sample(sequence));
            Volatile.Write(ref done, 1);
        });
        long read = 0; ulong prior = 0;
        while (Volatile.Read(ref done) == 0 || read < trace.WrittenCount)
        {
            if (!trace.TryRead(out var record)) { await Task.Yield(); continue; }
            Assert.IsGreaterThan(prior, record.Sequence);
            Assert.AreEqual(record.Sequence, record.Frame.Sequence);
            Assert.AreEqual(record.Sequence * 3, record.QueueFence);
            Assert.AreEqual(Binding, record.Frame.OrbitalCaptureBinding);
            prior = record.Sequence; read++;
        }
        await producer;
        Assert.AreEqual((long)count, read + trace.DroppedCount);
    }

    [TestMethod]
    public void WarmedRecordAndDrainDoNotAllocate()
    {
        var trace = new GpuOrbitalCaptureTrace(2); var owner = trace.TryAttach();
        var record = Sample(1);
        for (var index = 0; index < 100; index++) { trace.Record(owner, record); Assert.IsTrue(trace.TryRead(out _)); }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 1000; index++) { trace.Record(owner, record); _ = trace.TryRead(out _); }
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreEqual(0L, trace.DroppedCount);
    }

    [TestMethod]
    public void CaptureMetadataDoesNotAuthorizeOrRejectAFrame()
    {
        var frame = new RenderFrame(1, Vector4.One);
        Assert.IsTrue(frame.IsValid);
        Assert.IsTrue((frame with { OrbitalCaptureBinding = "not-a-proof" }).IsValid);
        Assert.IsFalse((frame with { Sequence = 0, OrbitalCaptureBinding = Binding }).IsValid);
        Assert.IsNull(default(D3D12DiagnosticsOptions).OrbitalCapture);
        var mask = new D3D12OrbitalGroupMask(1UL << 63, 1UL << 32);
        Assert.IsTrue(mask.Contains(63)); Assert.IsTrue(mask.Contains(96));
        Assert.IsFalse(mask.Contains(-1)); Assert.IsFalse(mask.Contains(128)); Assert.IsFalse(mask.Contains(95));
    }

    private static D3D12OrbitalFrameRecord Sample(ulong sequence) => new()
    {
        Sequence = sequence, QueueFence = sequence * 3,
        Frame = new RenderFrame(sequence, Vector4.One) { OrbitalCaptureBinding = Binding },
    };
}

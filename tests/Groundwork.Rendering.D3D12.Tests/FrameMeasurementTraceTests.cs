namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class FrameMeasurementTraceTests
{
    private static D3D12FrameMeasurement Valid(ulong sequence = 1) => new(2, sequence, 3, 4,
        100, 120, 10_000_000, 10, 12, 14, 16, 10_000_000, D3D12FrameMeasurementStatus.Retired, 0);

    [TestMethod]
    public void BoundedTraceRetainsOrderedRowsCountsDropsAndReusesConsumedCapacity()
    {
        var trace = new D3D12FrameMeasurementTrace(2);
        Assert.IsFalse(trace.TryRead(out _));
        trace.Record(Valid()); trace.Record(Valid(2)); trace.Record(Valid(3));
        Assert.AreEqual(1L, trace.DroppedCount);
        Assert.AreEqual(2L, trace.WrittenCount);
        Assert.IsTrue(trace.TryRead(out var first)); Assert.AreEqual(1UL, first.Sequence);
        trace.Record(Valid(4));
        Assert.IsTrue(trace.TryRead(out var second)); Assert.AreEqual(2UL, second.Sequence);
        Assert.IsTrue(trace.TryRead(out var fourth)); Assert.AreEqual(4UL, fourth.Sequence);
        Assert.IsFalse(trace.TryRead(out _));
        Assert.IsGreaterThan(0L, trace.RetainedCpuUpperBoundBytes);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12FrameMeasurementTrace(0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new D3D12FrameMeasurementTrace(65_537));
    }

    [TestMethod]
    public void MissingIdentityUnretiredAndBackwardClockEvidenceNeverBecomesComplete()
    {
        var valid = Valid();
        Assert.IsTrue(valid.IsComplete);
        Assert.IsFalse(valid.OrbitalCaptureBound, "Generic timing validity does not require orbital capture.");
        Assert.IsTrue((valid with { OrbitalCaptureBound = true }).IsComplete);
        Assert.AreEqual(D3D12FrameMeasurementMode.AsynchronousCommandList, valid.Mode);
        D3D12FrameMeasurement[] invalid = [valid with { OwnerLifetime = 0 }, valid with { DrawFence = 0 },
            valid with { Sequence = 0 }, valid with { GpuFrequency = 0 }, valid with { QpcFrequency = 0 },
            valid with { SwapChainLifetime = 0 }, valid with { FrameEnd = valid.FrameStart },
            valid with { FrameStart = 0, FrameEnd = 0 }, valid with { FrameEnd = 99 }, valid with { RecordBeginQpc = 9 },
            valid with { SubmitEndQpc = 11 }, valid with { ReceiptQpc = 13 },
            valid with { Status = D3D12FrameMeasurementStatus.Unavailable },
            valid with { DroppedSamples = 1 },
            valid with { Mode = D3D12FrameMeasurementMode.SerializedLegacyTiming }];
        foreach (var sample in invalid) Assert.IsFalse(sample.IsComplete);
    }
}

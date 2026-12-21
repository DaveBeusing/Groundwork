using System.Diagnostics;

namespace Groundwork.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsAudioTimingTests
{
    private static long Ticks(double microseconds) => (long)Math.Round(microseconds * Stopwatch.Frequency / 1_000_000);

    [TestMethod]
    public void PercentilesBoundTheWholeSessionAndEmptyWakesAreCounted()
    {
        var recorder = new WindowsAudioTimingRecorder();
        recorder.BeginSession(10_000, elevated: true);
        long wake = Ticks(1_000_000);
        for (int i = 0; i < 1000; i++)
        {
            // Twelve slow fills put the 99th percentile in the slow group.
            recorder.Record(wake, wake + Ticks(i % 90 == 0 ? 400.5 : 50.5), queuedFrames: i < 3 ? 0u : 480u);
            wake += Ticks(10_000.5);
        }
        var timing = recorder.Snapshot();
        Assert.AreEqual(1000L, timing.Callbacks);
        Assert.AreEqual(3L, timing.EmptyBufferWakes);
        Assert.IsTrue(timing.MultimediaPriority);
        Assert.AreEqual(51d, timing.FillP50, 1);
        Assert.AreEqual(400.5, timing.FillP99, 1);
        Assert.AreEqual(400.5, timing.FillMaximum, 1);
        Assert.AreEqual(10_000.5, timing.WakeIntervalP50, 1);
    }

    [TestMethod]
    public void EmptyOverflowingAndNewSessionsStayBounded()
    {
        var recorder = new WindowsAudioTimingRecorder();
        recorder.BeginSession(0, elevated: false);
        Assert.AreEqual(default, recorder.Snapshot());
        recorder.Record(Ticks(1_000_000), Ticks(3_000_000), 1);
        recorder.Record(Ticks(9_000_000), Ticks(9_000_000) - 1, 1);
        var timing = recorder.Snapshot();
        Assert.AreEqual(2_000_000, timing.FillP99, 1);
        Assert.AreEqual(8_000_000, timing.WakeIntervalP50, 1);
        recorder.BeginSession(0, elevated: false);
        Assert.AreEqual(default, recorder.Snapshot());
    }

    [TestMethod]
    public void WarmedRecordingAllocatesZeroBytes()
    {
        var recorder = new WindowsAudioTimingRecorder();
        recorder.BeginSession(10_000, elevated: false);
        const int repetitions = 100_000;
        long wake = Ticks(1_000_000), step = Ticks(100);
        for (int i = 0; i < repetitions; i++) recorder.Record(wake += step, wake + step, 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long began = Stopwatch.GetTimestamp();
        for (int i = 0; i < repetitions; i++) recorder.Record(wake += step, wake + step, 1);
        double nanoseconds = Stopwatch.GetElapsedTime(began).TotalNanoseconds / repetitions;
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Console.WriteLine($"Audio timing record cost: {nanoseconds:F1} ns per callback.");
    }
}

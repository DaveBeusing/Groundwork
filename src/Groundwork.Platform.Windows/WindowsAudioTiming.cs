using System.Diagnostics;

namespace Groundwork.Platform.Windows;

/// <summary>
/// Timing of the latest opened audio device session, in microseconds. Percentiles are upper
/// bounds at one-microsecond resolution. Observations only; they qualify no device by themselves.
/// </summary>
/// <param name="Callbacks">Completed device-signaled fills, excluding the prefill before start.</param>
/// <param name="PeriodMicroseconds">Endpoint engine period, or zero when the endpoint did not report one.</param>
/// <param name="FillP50">Median time from wake to released packet.</param>
/// <param name="FillP99">99th percentile time from wake to released packet.</param>
/// <param name="FillMaximum">Longest time from wake to released packet.</param>
/// <param name="WakeIntervalP50">Median time between consecutive wakes.</param>
/// <param name="WakeIntervalP99">99th percentile time between consecutive wakes.</param>
/// <param name="WakeIntervalMaximum">Longest time between consecutive wakes.</param>
/// <param name="EmptyBufferWakes">Wakes that found no queued frames: an upper bound for audible underruns.</param>
/// <param name="MultimediaPriority">Whether the output thread ran under MMCSS.</param>
public readonly record struct WindowsAudioTiming(long Callbacks, double PeriodMicroseconds,
    double FillP50, double FillP99, double FillMaximum,
    double WakeIntervalP50, double WakeIntervalP99, double WakeIntervalMaximum,
    long EmptyBufferWakes, bool MultimediaPriority);

// Written only by the output thread. Snapshot is valid on that thread or after it has stopped.
internal sealed class WindowsAudioTimingRecorder
{
    private readonly Histogram fill = new();
    private readonly Histogram interval = new();
    private double period;
    private long previousWake;
    private long emptyWakes;
    private bool multimediaPriority;

    internal void BeginSession(double periodMicroseconds, bool elevated)
    {
        fill.Clear();
        interval.Clear();
        period = periodMicroseconds;
        previousWake = 0;
        emptyWakes = 0;
        multimediaPriority = elevated;
    }

    /// <summary>Records one completed callback from Stopwatch timestamps without allocation or locks.</summary>
    internal void Record(long wake, long released, uint queuedFrames)
    {
        fill.Add(released - wake);
        if (previousWake != 0) interval.Add(wake - previousWake);
        previousWake = wake;
        if (queuedFrames == 0) emptyWakes++;
    }

    internal WindowsAudioTiming Snapshot() => new(fill.Count, period,
        fill.Percentile(50), fill.Percentile(99), fill.Maximum,
        interval.Percentile(50), interval.Percentile(99), interval.Maximum, emptyWakes, multimediaPriority);

    private sealed class Histogram
    {
        // One-microsecond buckets up to 32.8 ms. The last bucket also holds everything longer.
        private readonly int[] buckets = new int[32_768];
        private long maximumTicks;

        internal long Count { get; private set; }
        internal double Maximum => Microseconds(maximumTicks);

        internal void Clear()
        {
            Array.Clear(buckets);
            maximumTicks = 0;
            Count = 0;
        }

        internal void Add(long ticks)
        {
            ticks = Math.Max(0, ticks);
            int bucket = (int)Math.Min(buckets.Length - 1, Microseconds(ticks));
            if (buckets[bucket] != int.MaxValue) buckets[bucket]++;
            maximumTicks = Math.Max(maximumTicks, ticks);
            Count++;
        }

        internal double Percentile(int percent)
        {
            if (Count == 0) return 0;
            long rank = (Count * percent + 99) / 100;
            long seen = 0;
            for (int bucket = 0; bucket < buckets.Length - 1; bucket++)
            {
                seen += buckets[bucket];
                if (seen >= rank) return Math.Min(bucket + 1, Maximum);
            }
            return Maximum;
        }

        private static double Microseconds(long ticks) => ticks * 1_000_000d / Stopwatch.Frequency;
    }
}

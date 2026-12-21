using System.Diagnostics;
using Groundwork.Audio;

namespace Groundwork.Platform.Windows;

public enum WindowsAudioOutputState { Opening, Running, Unavailable, Stopped }

/// <summary>
/// Owns the sole mixer consumer on a background output thread. Device failure is isolated
/// from simulation. Dispose belongs to host shutdown, never a simulation or render callback.
/// </summary>
public sealed class WindowsAudioOutput : IDisposable
{
    private readonly SpatialAudioMixer mixer;
    private readonly Func<IWindowsAudioDevice> open;
    private readonly IWindowsAudioThreadPriority? priority;
    private readonly WindowsAudioTimingRecorder timing = new();
    private readonly ManualResetEvent stopping = new(false);
    private readonly Thread thread;
    private readonly float[] discard;
    private readonly object shutdownGate = new();
    private readonly int shutdownTimeoutMilliseconds;
    private bool disposed;
    private int state;
    private int lastError;

    public WindowsAudioOutput(SpatialAudioMixer mixer)
        : this(mixer, () => new WindowsAudioDevice(mixer.Options.SampleRate), priority: new WindowsAudioThreadPriority()) { }

    internal WindowsAudioOutput(SpatialAudioMixer mixer, Func<IWindowsAudioDevice> open, int shutdownTimeoutMilliseconds = 5000,
        IWindowsAudioThreadPriority? priority = null)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentOutOfRangeException.ThrowIfLessThan(shutdownTimeoutMilliseconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(shutdownTimeoutMilliseconds, 5000);
        this.shutdownTimeoutMilliseconds = shutdownTimeoutMilliseconds;
        this.mixer = mixer;
        this.open = open;
        this.priority = priority;
        discard = new float[mixer.Options.MaximumBlockFrames * 2];
        thread = new Thread(Run) { IsBackground = true, Name = "Groundwork audio output" };
        thread.SetApartmentState(ApartmentState.STA);
        try { thread.Start(); }
        catch { stopping.Dispose(); throw; }
    }

    public WindowsAudioOutputState State => (WindowsAudioOutputState)Volatile.Read(ref state);
    public int LastError => Volatile.Read(ref lastError);

    /// <summary>
    /// Timing of the latest opened device session. Null until the output thread has stopped,
    /// so reading it never contends with a callback.
    /// </summary>
    public WindowsAudioTiming? Timing => State == WindowsAudioOutputState.Stopped ? timing.Snapshot() : null;

    private void Run()
    {
        try
        {
            while (!stopping.WaitOne(0))
            {
                Volatile.Write(ref state, (int)WindowsAudioOutputState.Opening);
                try
                {
                    using var device = open();
                    if (stopping.WaitOne(0)) return;
                    // Only the device session is elevated; opening and the unavailable timeline are not.
                    bool elevated = priority?.TryEnter() == true;
                    try
                    {
                        timing.BeginSession(device.PeriodMicroseconds, elevated);
                        if (!RunSession(device)) return;
                    }
                    finally { if (elevated) priority!.Leave(); }
                }
                catch (Exception error) when (error is IOException or System.Runtime.InteropServices.COMException or
                    UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
                {
                    Volatile.Write(ref lastError, error.HResult);
                    Volatile.Write(ref state, (int)WindowsAudioOutputState.Unavailable);
                }
                // Continue the bounded audio timeline while unavailable: queued old footsteps
                // must not replay on reopen, and the world producer must not wait for a device.
                long began = Stopwatch.GetTimestamp();
                long rendered = 0;
                while (Stopwatch.GetTimestamp() - began < Stopwatch.Frequency)
                {
                    if (stopping.WaitOne(0)) return;
                    long elapsed = Stopwatch.GetTimestamp() - began;
                    long due = (long)((double)elapsed * mixer.Options.SampleRate / Stopwatch.Frequency) - rendered;
                    if (due <= 0) { if (stopping.WaitOne(1)) return; continue; }
                    int count = (int)Math.Min(due, mixer.Options.MaximumBlockFrames);
                    mixer.Render(discard.AsSpan(0, count * 2));
                    rendered += count;
                }
            }
        }
        catch (Exception error) { Volatile.Write(ref lastError, error.HResult); }
        finally { Volatile.Write(ref state, (int)WindowsAudioOutputState.Stopped); }
    }

    /// <summary>Returns false for shutdown and true when the device is lost.</summary>
    private bool RunSession(IWindowsAudioDevice device)
    {
        WaitHandle[] events = [stopping, device.Ready];
        if (!TryFill(device)) return true;
        device.Start();
        Volatile.Write(ref state, (int)WindowsAudioOutputState.Running);
        int timeouts = 0;
        while (true)
        {
            int signal = WaitHandle.WaitAny(events, 1000);
            long wake = Stopwatch.GetTimestamp();
            if (signal == 0) return false;
            if (signal == WaitHandle.WaitTimeout)
            {
                if (++timeouts >= 3) throw new IOException("Audio endpoint stopped signaling.");
                continue;
            }
            timeouts = 0;
            if (!TryFill(device)) return true;
            timing.Record(wake, Stopwatch.GetTimestamp(), device.QueuedFrames);
        }
    }

    private bool TryFill(IWindowsAudioDevice device)
    {
        int status = device.Fill(mixer);
        if (status >= 0) return true;
        Volatile.Write(ref lastError, status);
        Volatile.Write(ref state, (int)WindowsAudioOutputState.Unavailable);
        return false;
    }

    public void Dispose()
    {
        // Host-shutdown serialization only; never acquired by the audio consumer.
        lock (shutdownGate)
        {
            if (disposed) return;
            stopping.Set();
            // A timed-out stop is retryable. Keep every live owner resource intact.
            if (!thread.Join(shutdownTimeoutMilliseconds))
                throw new TimeoutException("Audio shutdown is still owned by its output thread.");
            stopping.Dispose();
            disposed = true;
        }
    }
}

internal interface IWindowsAudioDevice : IDisposable
{
    WaitHandle Ready { get; }
    /// <summary>Engine period, or zero when unknown.</summary>
    double PeriodMicroseconds { get; }
    /// <summary>Frames still queued at the endpoint when the last fill began.</summary>
    uint QueuedFrames { get; }
    void Start();
    int Fill(SpatialAudioMixer mixer);
}

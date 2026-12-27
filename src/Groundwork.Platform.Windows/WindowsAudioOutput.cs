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
    private readonly Func<IWindowsAudioDeviceChanges>? observeChanges;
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
        : this(mixer, () => new WindowsAudioDevice(mixer.Options.SampleRate), priority: new WindowsAudioThreadPriority(), observeChanges: () => new WindowsAudioDeviceChanges()) { }

    internal WindowsAudioOutput(SpatialAudioMixer mixer, Func<IWindowsAudioDevice> open, int shutdownTimeoutMilliseconds = 5000,
        IWindowsAudioThreadPriority? priority = null, Func<IWindowsAudioDeviceChanges>? observeChanges = null)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentOutOfRangeException.ThrowIfLessThan(shutdownTimeoutMilliseconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(shutdownTimeoutMilliseconds, 5000);
        this.shutdownTimeoutMilliseconds = shutdownTimeoutMilliseconds;
        this.mixer = mixer;
        this.open = open;
        this.priority = priority;
        this.observeChanges = observeChanges;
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
        IWindowsAudioDeviceChanges? changes = null;
        try
        {
            while (!stopping.WaitOne(0))
            {
                Volatile.Write(ref state, (int)WindowsAudioOutputState.Opening);
                bool changed = false;
                try
                {
                    changes ??= observeChanges?.Invoke();
                    // Consume earlier notifications before resolving the current default.
                    _ = changes?.Changed.WaitOne(0);
                    using var device = open();
                    if (stopping.WaitOne(0)) return;
                    // Only the device session is elevated; opening and the unavailable timeline are not.
                    bool elevated = priority?.TryEnter() == true;
                    try
                    {
                        timing.BeginSession(device.PeriodMicroseconds, elevated);
                        int result = RunSession(device, changes);
                        if (result == 0) return;
                        changed = result == 2;
                    }
                    finally { if (elevated) priority!.Leave(); }
                }
                catch (Exception error) when (error is IOException or System.Runtime.InteropServices.COMException or
                    UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
                {
                    Volatile.Write(ref lastError, error.HResult);
                    Volatile.Write(ref state, (int)WindowsAudioOutputState.Unavailable);
                }
                if (changed) continue; // Endpoint and priority have settled before replacement.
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
        finally
        {
            // A failed unregister retains exactly one inert registration on this owner.
            // Shutdown remains retryable; never release callback storage on failure.
            if (changes is not null)
                while (true)
                {
                    try { changes.Dispose(); break; }
                    catch (Exception error) when (error is IOException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                    {
                        Volatile.Write(ref lastError, error.HResult);
                        Volatile.Write(ref state, (int)WindowsAudioOutputState.Unavailable);
                        Thread.Sleep(100);
                    }
                }
            Volatile.Write(ref state, (int)WindowsAudioOutputState.Stopped);
        }
    }

    /// <summary>0: shutdown; 1: endpoint fault; 2: default changed.</summary>
    private int RunSession(IWindowsAudioDevice device, IWindowsAudioDeviceChanges? changes)
    {
        WaitHandle[] events = changes is null ? [stopping, device.Ready] : [stopping, changes.Changed, device.Ready];
        if (changes?.Changed.WaitOne(0) == true) return 2;
        if (!TryFill(device)) return 1;
        device.Start();
        Volatile.Write(ref state, (int)WindowsAudioOutputState.Running);
        int timeouts = 0;
        while (true)
        {
            int signal = WaitHandle.WaitAny(events, 1000);
            long wake = Stopwatch.GetTimestamp();
            if (signal == 0) return 0;
            if (changes is not null && signal == 1) return 2;
            if (signal == WaitHandle.WaitTimeout)
            {
                if (++timeouts >= 3) throw new IOException("Audio endpoint stopped signaling.");
                continue;
            }
            timeouts = 0;
            if (!TryFill(device)) return 1;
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

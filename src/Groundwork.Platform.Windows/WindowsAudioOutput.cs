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
    private readonly ManualResetEvent stopping = new(false);
    private readonly Thread thread;
    private readonly float[] discard;
    private readonly object shutdownGate = new();
    private readonly int shutdownTimeoutMilliseconds;
    private bool disposed;
    private int state;
    private int lastError;

    public WindowsAudioOutput(SpatialAudioMixer mixer) : this(mixer, () => new WindowsAudioDevice(mixer.Options.SampleRate)) { }

    internal WindowsAudioOutput(SpatialAudioMixer mixer, Func<IWindowsAudioDevice> open, int shutdownTimeoutMilliseconds = 5000)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentOutOfRangeException.ThrowIfLessThan(shutdownTimeoutMilliseconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(shutdownTimeoutMilliseconds, 5000);
        this.shutdownTimeoutMilliseconds = shutdownTimeoutMilliseconds;
        this.mixer = mixer;
        this.open = open;
        discard = new float[mixer.Options.MaximumBlockFrames * 2];
        thread = new Thread(Run) { IsBackground = true, Name = "Groundwork audio output" };
        thread.SetApartmentState(ApartmentState.STA);
        try { thread.Start(); }
        catch { stopping.Dispose(); throw; }
    }

    public WindowsAudioOutputState State => (WindowsAudioOutputState)Volatile.Read(ref state);
    public int LastError => Volatile.Read(ref lastError);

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
                    WaitHandle[] events = [stopping, device.Ready];
                    if (TryFill(device))
                    {
                        device.Start();
                        Volatile.Write(ref state, (int)WindowsAudioOutputState.Running);
                        int timeouts = 0;
                        while (true)
                        {
                            int signal = WaitHandle.WaitAny(events, 1000);
                            if (signal == 0) return;
                            if (signal == WaitHandle.WaitTimeout)
                            {
                                if (++timeouts >= 3) throw new IOException("Audio endpoint stopped signaling.");
                                continue;
                            }
                            timeouts = 0;
                            if (!TryFill(device)) break;
                        }
                    }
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
    void Start();
    int Fill(SpatialAudioMixer mixer);
}

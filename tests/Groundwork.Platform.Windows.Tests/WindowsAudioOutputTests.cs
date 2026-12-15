using Groundwork.Audio;
using System.Numerics;

namespace Groundwork.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsAudioOutputTests
{
    private static SpatialAudioMixer Mixer() => new(new(), [new PcmClip(new float[480], 48000)]);

    [TestMethod]
    public void OutputOwnsRenderAndReleasesDeviceOnShutdown()
    {
        var mixer = Mixer();
        var device = new FakeDevice();
        using (var output = new WindowsAudioOutput(mixer, () => device))
        {
            Assert.IsTrue(device.Started.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(SpinWait.SpinUntil(() => output.State == WindowsAudioOutputState.Running, 5000));
            Assert.AreNotEqual(Environment.CurrentManagedThreadId, device.OwnerThread);
            Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 10, 1, 0, 1, false, out _));
            device.Signal();
            Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref device.Fills) >= 2, 5000));
        }
        Assert.IsTrue(device.Disposed);
        Assert.AreEqual(device.OwnerThread, device.DisposalThread);
    }

    [TestMethod]
    public void UnavailableDeviceDrainsBoundedQueueAndReopensWithoutProducerWait()
    {
        var mixer = new SpatialAudioMixer(new(CommandCapacity: 1), [new PcmClip(new float[480])]);
        Assert.IsTrue(mixer.TrySetMuted(true));
        Assert.IsFalse(mixer.TrySetMuted(false));
        var device = new FakeDevice();
        using var reopen = new ManualResetEventSlim(false);
        int opens = 0;
        using var output = new WindowsAudioOutput(mixer, () =>
        {
            if (Interlocked.Increment(ref opens) == 1) throw new IOException("Owned absent-device fixture");
            if (!reopen.Wait(TimeSpan.FromSeconds(5))) throw new IOException("Reopen gate fixture timed out.");
            return device;
        });
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => mixer.TrySetMuted(false), 5000));
            // Reopen cannot prefill until this assertion has established fallback drain.
            Assert.IsFalse(device.Started.IsSet);
            reopen.Set();
            Assert.IsTrue(device.Started.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsGreaterThanOrEqualTo(2, opens);
            Assert.AreNotEqual(0, output.LastError);
        }
        finally { reopen.Set(); }
    }

    [TestMethod]
    public void DisconnectClosesOldOwnerBeforeRecoveryAndShutdownIsIdempotent()
    {
        var mixer = Mixer();
        var first = new FakeDevice { DisconnectAfterPrefill = true };
        var second = new FakeDevice();
        int opens = 0;
        var output = new WindowsAudioOutput(mixer, () => Interlocked.Increment(ref opens) == 1 ? first : second);
        try
        {
            Assert.IsTrue(first.Started.Wait(TimeSpan.FromSeconds(5)));
            first.Signal();
            Assert.IsTrue(second.Started.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(first.Disposed);
            Assert.AreEqual(FakeDevice.DeviceLost, output.LastError);
            Assert.AreEqual(first.OwnerThread, first.DisposalThread);
        }
        finally { output.Dispose(); }
        output.Dispose();
        Assert.IsTrue(second.Disposed);
        Assert.AreEqual(WindowsAudioOutputState.Stopped, output.State);
    }

    [TestMethod]
    public void SlowOpenShutdownIsRetryableAndNeverStartsAfterStop()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var device = new FakeDevice();
        var output = new WindowsAudioOutput(Mixer(), () =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new IOException("Slow open fixture timed out.");
            return device;
        }, shutdownTimeoutMilliseconds: 20);
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.ThrowsExactly<TimeoutException>(() => output.Dispose());
            Assert.IsFalse(device.Disposed);
            release.Set();
            Assert.IsTrue(SpinWait.SpinUntil(() => output.State == WindowsAudioOutputState.Stopped, 5000));
            output.Dispose();
            output.Dispose();
            Assert.IsTrue(device.Disposed);
            Assert.IsFalse(device.Started.IsSet);
        }
        finally { release.Set(); output.Dispose(); }
    }

    private sealed class FakeDevice : IWindowsAudioDevice
    {
        private readonly AutoResetEvent ready = new(false);
        private readonly float[] scratch = new float[512];
        internal readonly ManualResetEventSlim Started = new(false);
        internal int Fills;
        internal int OwnerThread;
        internal int DisposalThread;
        internal bool Disposed;
        internal bool DisconnectAfterPrefill;
        public WaitHandle Ready => ready;
        public void Start() { OwnerThread = Environment.CurrentManagedThreadId; Started.Set(); }
        public void Signal() => ready.Set();
        internal const int DeviceLost = unchecked((int)0x88890004);
        public int Fill(SpatialAudioMixer mixer)
        {
            if (DisconnectAfterPrefill && Fills > 0) return DeviceLost;
            mixer.Render(scratch);
            Interlocked.Increment(ref Fills);
            return 0;
        }
        public void Dispose()
        {
            DisposalThread = Environment.CurrentManagedThreadId;
            Disposed = true;
            ready.Dispose();
            // Started remains readable by the fixture until its assertions finish.
        }
    }
}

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
    public void StartFailureReleasesEndpointAndPriorityBeforeReopen()
    {
        var failed = new FakeDevice { StartResult = FakeDevice.DeviceLost };
        var recovered = new FakeDevice();
        var priority = new FakePriority();
        int opens = 0;
        bool releasedBeforeReopen = false;
        var output = new WindowsAudioOutput(Mixer(), () =>
        {
            if (Interlocked.Increment(ref opens) == 1) return failed;
            releasedBeforeReopen = failed.Disposed && !priority.Held && priority.Leaves == 1;
            return recovered;
        }, priority: priority);
        try
        {
            Assert.IsTrue(recovered.Started.Wait(TimeSpan.FromSeconds(5)));
            SignalAndAwaitFill(recovered, 2);
            Assert.AreEqual(WindowsAudioOutputState.Running, output.State);
            Assert.AreEqual(FakeDevice.DeviceLost, output.LastError);
            Assert.AreEqual(2, opens);
            Assert.AreEqual(1, failed.Fills, "Only prefill is allowed on the failed endpoint.");
            Assert.IsFalse(failed.Started.IsSet);
            Assert.IsTrue(releasedBeforeReopen);
            Assert.AreEqual(failed.OwnerThread, failed.DisposalThread);
        }
        finally { output.Dispose(); }
        Assert.IsTrue(recovered.Disposed);
        Assert.AreEqual(2, priority.Enters);
        Assert.AreEqual(2, priority.Leaves);
    }

    [TestMethod]
    public void PrefillFailureSkipsStartAndReleasesEndpointAndPriorityBeforeReopen()
    {
        var failed = new FakeDevice { PrefillResult = FakeDevice.DeviceLost };
        var recovered = new FakeDevice();
        var priority = new FakePriority();
        int opens = 0;
        bool releasedBeforeReopen = false;
        var output = new WindowsAudioOutput(Mixer(), () =>
        {
            if (Interlocked.Increment(ref opens) == 1) return failed;
            releasedBeforeReopen = failed.Disposed && !priority.Held && priority.Leaves == 1 &&
                failed.OwnerThread == failed.DisposalThread && failed.OwnerThread == priority.LeaveThread;
            return recovered;
        }, priority: priority);
        try
        {
            Assert.IsTrue(recovered.Started.Wait(TimeSpan.FromSeconds(5)));
            SignalAndAwaitFill(recovered, 2);
            Assert.AreEqual(WindowsAudioOutputState.Running, output.State);
            Assert.AreEqual(FakeDevice.DeviceLost, output.LastError);
            Assert.AreEqual(2, opens);
            Assert.AreEqual(1, failed.FillAttempts);
            Assert.AreEqual(0, failed.Fills);
            Assert.IsFalse(failed.Started.IsSet, "An endpoint with failed prefill must never start.");
            Assert.AreNotEqual(Environment.CurrentManagedThreadId, failed.OwnerThread);
            Assert.IsTrue(releasedBeforeReopen);
        }
        finally { output.Dispose(); }
        Assert.IsTrue(recovered.Disposed);
        Assert.AreEqual(recovered.OwnerThread, recovered.DisposalThread);
        Assert.AreEqual(2, priority.Enters);
        Assert.AreEqual(2, priority.Leaves);
        Assert.IsFalse(priority.Held);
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

    [TestMethod]
    public void TimingIsWithheldUntilStopAndCoversOnlySignaledFills()
    {
        var device = new FakeDevice { PeriodMicroseconds = 10_000, NextQueuedFrames = 480 };
        var output = new WindowsAudioOutput(Mixer(), () => device);
        try
        {
            Assert.IsTrue(device.Started.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsNull(output.Timing);
            SignalAndAwaitFill(device, 2);
            device.NextQueuedFrames = 0;
            SignalAndAwaitFill(device, 3);
        }
        finally { output.Dispose(); }
        var timing = output.Timing;
        Assert.IsNotNull(timing);
        Assert.AreEqual(2L, timing.Value.Callbacks);
        Assert.AreEqual(1L, timing.Value.EmptyBufferWakes);
        Assert.AreEqual(10_000d, timing.Value.PeriodMicroseconds);
        Assert.IsFalse(timing.Value.MultimediaPriority);
        Assert.IsGreaterThan(0d, timing.Value.WakeIntervalMaximum);
        Assert.IsGreaterThanOrEqualTo(timing.Value.FillP50, timing.Value.FillP99);
        Assert.IsGreaterThanOrEqualTo(timing.Value.FillP99, timing.Value.FillMaximum);
    }

    [TestMethod]
    public void PriorityIsHeldOnlyForDeviceSessionsOnTheirOwnerThread()
    {
        var first = new FakeDevice { DisconnectAfterPrefill = true };
        var second = new FakeDevice();
        var priority = new FakePriority();
        int opens = 0;
        int heldWhileOpening = 0;
        var output = new WindowsAudioOutput(Mixer(), () =>
        {
            if (priority.Held) heldWhileOpening++;
            return Interlocked.Increment(ref opens) == 1 ? first : second;
        }, priority: priority);
        try
        {
            Assert.IsTrue(first.Started.Wait(TimeSpan.FromSeconds(5)));
            first.Signal();
            Assert.IsTrue(second.Started.Wait(TimeSpan.FromSeconds(5)));
        }
        finally { output.Dispose(); }
        Assert.AreEqual(0, heldWhileOpening);
        Assert.AreEqual(2, priority.Enters);
        Assert.AreEqual(2, priority.Leaves);
        Assert.IsFalse(priority.Held);
        Assert.AreEqual(second.OwnerThread, priority.EnterThread);
        Assert.AreEqual(second.OwnerThread, priority.LeaveThread);
        Assert.IsTrue(output.Timing!.Value.MultimediaPriority);
    }

    [TestMethod]
    public void RefusedPriorityKeepsAudioRunningAndIsReported()
    {
        var device = new FakeDevice();
        var priority = new FakePriority { Refuse = true };
        using var output = new WindowsAudioOutput(Mixer(), () => device, priority: priority);
        Assert.IsTrue(device.Started.Wait(TimeSpan.FromSeconds(5)));
        SignalAndAwaitFill(device, 2);
        Assert.AreEqual(WindowsAudioOutputState.Running, output.State);
        output.Dispose();
        Assert.AreEqual(1, priority.Enters);
        Assert.AreEqual(0, priority.Leaves);
        Assert.IsFalse(output.Timing!.Value.MultimediaPriority);
    }

    [TestMethod]
    public void NativePriorityRegistrationIsBalancedAndRepeatable()
    {
        var priority = new WindowsAudioThreadPriority();
        priority.Leave();
        bool entered = priority.TryEnter();
        priority.Leave();
        priority.Leave();
        if (!entered) Assert.Inconclusive("MMCSS is unavailable on this host.");
        Assert.IsTrue(priority.TryEnter());
        priority.Leave();
    }

    private static void SignalAndAwaitFill(FakeDevice device, int fills)
    {
        device.Signal();
        Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref device.Fills) >= fills, 5000));
    }

    private sealed class FakePriority : IWindowsAudioThreadPriority
    {
        internal bool Refuse;
        internal volatile bool Held;
        internal int Enters, Leaves, EnterThread, LeaveThread;
        public bool TryEnter()
        {
            Enters++;
            EnterThread = Environment.CurrentManagedThreadId;
            return Held = !Refuse;
        }
        public void Leave()
        {
            Leaves++;
            LeaveThread = Environment.CurrentManagedThreadId;
            Held = false;
        }
    }

    private sealed class FakeDevice : IWindowsAudioDevice
    {
        private readonly AutoResetEvent ready = new(false);
        private readonly float[] scratch = new float[512];
        internal readonly ManualResetEventSlim Started = new(false);
        internal int Fills;
        internal int FillAttempts;
        internal int OwnerThread;
        internal int DisposalThread;
        internal bool Disposed;
        internal bool DisconnectAfterPrefill;
        internal int StartResult { get; init; }
        internal int PrefillResult { get; init; }
        internal volatile uint NextQueuedFrames;
        public WaitHandle Ready => ready;
        public double PeriodMicroseconds { get; init; }
        public uint QueuedFrames { get; private set; }
        public void Start()
        {
            OwnerThread = Environment.CurrentManagedThreadId;
            System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(StartResult);
            Started.Set();
        }
        public void Signal() => ready.Set();
        internal const int DeviceLost = unchecked((int)0x88890004);
        public int Fill(SpatialAudioMixer mixer)
        {
            OwnerThread = Environment.CurrentManagedThreadId;
            FillAttempts++;
            if (Fills == 0 && PrefillResult < 0) return PrefillResult;
            if (DisconnectAfterPrefill && Fills > 0) return DeviceLost;
            QueuedFrames = NextQueuedFrames;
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

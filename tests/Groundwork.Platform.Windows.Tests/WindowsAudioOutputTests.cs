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

    [TestMethod]
    public void HealthyEndpointFollowsCoalescedDefaultChangeAndReleasesPriorityBeforeOpen()
    {
        var first = new FakeDevice();
        var second = new FakeDevice();
        var changes = new FakeChanges();
        var priority = new FakePriority();
        int opens = 0;
        bool settled = false;
        using var release = new ManualResetEventSlim(false);
        using var fillEntered = new ManualResetEventSlim(false);
        using var fillRelease = new ManualResetEventSlim(false);
        first.OnSignaledFill = () => { fillEntered.Set(); if (!fillRelease.Wait(TimeSpan.FromSeconds(5))) throw new IOException("Fill gate expired."); };
        var output = new WindowsAudioOutput(Mixer(), () =>
        {
            if (Interlocked.Increment(ref opens) == 1) return first;
            settled = first.Disposed && !priority.Held && priority.Leaves == 1;
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new IOException("Replacement gate expired.");
            return second;
        }, priority: priority, observeChanges: () => changes);
        try
        {
            Assert.IsTrue(first.Started.Wait(TimeSpan.FromSeconds(5)));
            first.Signal();
            Assert.IsTrue(fillEntered.Wait(TimeSpan.FromSeconds(5)));
            for (int n = 0; n < 1000; n++) changes.Signal.Notify(0, 0);
            fillRelease.Set();
            Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref opens) == 2, 5000));
            release.Set();
            Assert.IsTrue(second.Started.Wait(TimeSpan.FromSeconds(5)));
            SignalAndAwaitFill(second, 2);
            Assert.IsTrue(settled);
            Assert.AreEqual(0, output.LastError);
            Assert.AreEqual(2, opens);
        }
        finally { fillRelease.Set(); release.Set(); output.Dispose(); }
        Assert.IsTrue(changes.Disposed);
        Assert.AreEqual(first.OwnerThread, changes.DisposalThread);
        Assert.AreEqual(2, priority.Leaves);
    }

    [TestMethod]
    public void DefaultChangeSignalFiltersRolesCoalescesAndToleratesCloseRaces()
    {
        var signal = new WindowsAudioChangeSignal();
        signal.Notify(1, 0); signal.Notify(0, 1);
        Assert.IsFalse(signal.Changed.WaitOne(0));
        for (int n = 0; n < 1000; n++) signal.Notify(0, 0);
        Assert.IsTrue(signal.Changed.WaitOne(0));
        Assert.IsFalse(signal.Changed.WaitOne(0));
        var producer = Task.Run(() => { for (int n = 0; n < 10000; n++) signal.Notify(0, 0); });
        signal.Dispose();
        Assert.IsTrue(producer.Wait(TimeSpan.FromSeconds(5)));
        signal.Notify(0, 0);
    }

    [TestMethod]
    public void FailedUnregisterRetainsOwnerUntilRetryAndShutdownIsRetryable()
    {
        var changes = new FakeChanges { RefuseDisposal = true };
        var device = new FakeDevice();
        var output = new WindowsAudioOutput(Mixer(), () => device, shutdownTimeoutMilliseconds: 20,
            observeChanges: () => changes);
        try
        {
            Assert.IsTrue(device.Started.Wait(TimeSpan.FromSeconds(5)));
            Assert.ThrowsExactly<TimeoutException>(() => output.Dispose());
            Assert.IsTrue(changes.Failed.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsFalse(changes.Disposed);
            changes.Signal.Notify(0, 0);
            changes.RefuseDisposal = false;
            Assert.IsTrue(SpinWait.SpinUntil(() => output.State == WindowsAudioOutputState.Stopped, 5000));
        }
        finally { changes.RefuseDisposal = false; output.Dispose(); }
        Assert.IsTrue(changes.Disposed);
        Assert.AreEqual(device.OwnerThread, changes.DisposalThread);
        Assert.AreNotEqual(0, output.LastError);
    }

    [TestMethod]
    public unsafe void ExportedNotificationIsAgileAndDispatchesWhileStaOwnerDoesNotPump()
    {
        using var signal = new WindowsAudioChangeSignal();
        using var exported = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        nint callback = 0;
        Exception? error = null;
        var owner = new Thread(() =>
        {
            try
            {
                callback = WindowsAudioDeviceChanges.ExportCallback(signal);
                exported.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5))) throw new IOException("Callback fixture timed out.");
            }
            catch (Exception caught) { error = caught; exported.Set(); }
            finally { if (callback != 0) System.Runtime.InteropServices.Marshal.Release(callback); }
        });
        owner.SetApartmentState(ApartmentState.STA);
        owner.Start();
        try
        {
            Assert.IsTrue(exported.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsNull(error);
            var agile = new Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
            Assert.AreEqual(0, System.Runtime.InteropServices.Marshal.QueryInterface(callback, in agile, out nint marker));
            System.Runtime.InteropServices.Marshal.Release(marker);
            nint pointer = callback;
            var dispatch = Task.Run(() =>
            {
                var table = *(nint**)pointer;
                return ((delegate* unmanaged[Stdcall]<nint, int, int, nint, int>)table[6])(pointer, 0, 0, 0);
            });
            Assert.IsTrue(dispatch.Wait(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(0, dispatch.Result);
            Assert.IsTrue(signal.Changed.WaitOne(0));
        }
        finally { release.Set(); Assert.IsTrue(owner.Join(TimeSpan.FromSeconds(5))); }
        Assert.IsNull(error);
    }

    [TestMethod]
    public void NotificationRegistrationFailureRetriesBeforeOpeningEndpoint()
    {
        var changes = new FakeChanges();
        var device = new FakeDevice();
        int attempts = 0;
        using var output = new WindowsAudioOutput(Mixer(), () => device, observeChanges: () =>
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new IOException("Owned registration failure");
            return changes;
        });
        Assert.IsTrue(device.Started.Wait(TimeSpan.FromSeconds(5)));
        SignalAndAwaitFill(device, 2);
        Assert.AreEqual(2, attempts);
        Assert.AreNotEqual(0, output.LastError);
        output.Dispose();
        Assert.IsTrue(changes.Disposed);
    }

    [TestMethod]
    public void FailedReplacementOpenKeepsOneMonitorAndRecoversAfterDefaultChange()
    {
        var first = new FakeDevice();
        var recovered = new FakeDevice();
        var changes = new FakeChanges();
        var priority = new FakePriority();
        int opens = 0, registrations = 0;
        using var output = new WindowsAudioOutput(Mixer(), () =>
        {
            int attempt = Interlocked.Increment(ref opens);
            if (attempt == 1) return first;
            if (attempt == 2) throw new IOException("Owned replacement-open failure");
            return recovered;
        }, priority: priority, observeChanges: () => { registrations++; return changes; });
        Assert.IsTrue(first.Started.Wait(TimeSpan.FromSeconds(5)));
        changes.Signal.Notify(0, 0);
        Assert.IsTrue(recovered.Started.Wait(TimeSpan.FromSeconds(5)));
        SignalAndAwaitFill(recovered, 2);
        Assert.IsTrue(first.Disposed);
        Assert.AreEqual(3, opens);
        Assert.AreEqual(1, registrations);
        Assert.AreNotEqual(0, output.LastError);
        output.Dispose();
        Assert.AreEqual(2, priority.Enters);
        Assert.AreEqual(2, priority.Leaves);
        Assert.IsTrue(changes.Disposed);
    }

    [TestMethod]
    public void UnregisterAccessDeniedRetainsCustodyAndPreservesNativeErrorUntilRetry()
    {
        const int accessDenied = unchecked((int)0x80070005);
        var error = Assert.ThrowsExactly<IOException>(() => WindowsAudioDeviceChanges.CheckUnregisterResult(accessDenied));
        Assert.AreEqual(accessDenied, error.HResult);
        var changes = new FakeChanges { RefuseDisposal = true, DisposalFailureCode = accessDenied };
        var device = new FakeDevice();
        var output = new WindowsAudioOutput(Mixer(), () => device, shutdownTimeoutMilliseconds: 20,
            observeChanges: () => changes);
        try
        {
            Assert.IsTrue(device.Started.Wait(TimeSpan.FromSeconds(5)));
            Assert.ThrowsExactly<TimeoutException>(() => output.Dispose());
            Assert.IsTrue(changes.Failed.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(SpinWait.SpinUntil(() => output.LastError == accessDenied, 5000));
            Assert.IsFalse(changes.Disposed);
            changes.Signal.Notify(0, 0);
            Assert.IsFalse(changes.Changed.WaitOne(0), "Failed unregister must retain an inert callback.");
        }
        finally
        {
            changes.RefuseDisposal = false;
            Assert.IsTrue(SpinWait.SpinUntil(() => output.State == WindowsAudioOutputState.Stopped, 5000));
            output.Dispose();
        }
        Assert.IsTrue(changes.Disposed);
        Assert.AreEqual(device.OwnerThread, changes.DisposalThread);
        Assert.AreEqual(accessDenied, output.LastError);
    }

    private sealed class FakeChanges : IWindowsAudioDeviceChanges
    {
        internal readonly WindowsAudioChangeSignal Signal = new();
        internal readonly ManualResetEventSlim Failed = new(false);
        internal volatile bool RefuseDisposal;
        internal int DisposalFailureCode;
        internal bool Disposed;
        internal int DisposalThread;
        public WaitHandle Changed => Signal.Changed;
        public void Dispose()
        {
            Signal.Deactivate();
            if (RefuseDisposal)
            {
                Failed.Set();
                WindowsAudioDeviceChanges.CheckUnregisterResult(DisposalFailureCode);
                throw new IOException("Owned unregister failure");
            }
            DisposalThread = Environment.CurrentManagedThreadId;
            Signal.Dispose(); Disposed = true;
        }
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
        internal Action? OnSignaledFill;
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
            if (Fills > 0) OnSignaledFill?.Invoke();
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

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeReadinessNotificationTests
{
    [TestMethod]
    public async Task ReadyBeforeRegistrationSucceedsButNativePreparationPendingDoesNot()
    {
        var notification = new VolumeReadinessNotification();
        var gate = new Lock();
        Assert.IsTrue(await notification.WaitAsync(gate, () => VolumeReadinessState.Ready, CancellationToken.None));
        var state = VolumeReadinessState.Pending;
        var waiting = notification.WaitAsync(gate, () => state, CancellationToken.None).AsTask();
        Assert.IsFalse(waiting.IsCompleted);
        lock (gate) { state = VolumeReadinessState.Ready; notification.Signal(); }
        Assert.IsTrue(await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [TestMethod]
    public async Task CloseBeforeRegistrationCannotLoseItsWake()
    {
        var notification = new VolumeReadinessNotification();
        var calls = 0;
        VolumeReadinessState Read()
        {
            if (++calls != 1) return VolumeReadinessState.Invalid;
            // Close does not acquire the renderer gate and can occur between the
            // first predicate result and notification registration.
            notification.Signal();
            return VolumeReadinessState.Pending;
        }
        Assert.IsFalse(await notification.WaitAsync(new Lock(), Read, CancellationToken.None));
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task CancellingOneWaiterDoesNotCancelAnotherOrFutureReadiness()
    {
        var notification = new VolumeReadinessNotification();
        var gate = new Lock();
        var state = VolumeReadinessState.Pending;
        using var cancellation = new CancellationTokenSource();
        var first = notification.WaitAsync(gate, () => state, cancellation.Token).AsTask();
        var second = notification.WaitAsync(gate, () => state, CancellationToken.None).AsTask();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => first);
        Assert.IsFalse(second.IsCompleted);
        lock (gate) { state = VolumeReadinessState.Ready; notification.Signal(); }
        Assert.IsTrue(await second.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [TestMethod]
    public async Task NotificationAloneCannotCertifyReadiness()
    {
        var notification = new VolumeReadinessNotification();
        var gate = new Lock();
        var reads = 0;
        var rechecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = VolumeReadinessState.Pending;
        VolumeReadinessState Read()
        {
            if (++reads >= 3) rechecked.TrySetResult();
            return state;
        }
        var waiting = notification.WaitAsync(gate, Read, CancellationToken.None).AsTask();
        notification.Signal();
        await rechecked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsFalse(waiting.IsCompleted);
        lock (gate) { state = VolumeReadinessState.Invalid; notification.Signal(); }
        Assert.IsFalse(await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [TestMethod]
    public async Task ReplacementCannotSatisfyWaitForOriginalStage()
    {
        var notification = new VolumeReadinessNotification();
        var gate = new Lock();
        var original = new object();
        object current = original;
        var ready = false;
        VolumeReadinessState Read() => !ReferenceEquals(current, original)
            ? VolumeReadinessState.Invalid : ready ? VolumeReadinessState.Ready : VolumeReadinessState.Pending;
        var waiting = notification.WaitAsync(gate, Read, CancellationToken.None).AsTask();
        lock (gate) { current = new object(); ready = true; notification.Signal(); }
        Assert.IsFalse(await waiting.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [TestMethod]
    public async Task InvalidOrCancelledCallDoesNotRegisterForFutureStage()
    {
        var notification = new VolumeReadinessNotification();
        Assert.IsFalse(await notification.WaitAsync(new Lock(), () => VolumeReadinessState.Invalid, CancellationToken.None));
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await notification.WaitAsync(new Lock(), () => VolumeReadinessState.Ready, new CancellationToken(true)));
    }
}

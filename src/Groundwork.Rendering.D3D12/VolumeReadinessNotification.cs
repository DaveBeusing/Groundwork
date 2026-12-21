namespace Groundwork.Rendering.D3D12;

internal enum VolumeReadinessState { Pending, Ready, Invalid }

/// <summary>Notification only; the caller's locked predicate remains the readiness authority.</summary>
internal sealed class VolumeReadinessNotification
{
    private TaskCompletionSource? _changed;

    internal async ValueTask<bool> WaitAsync(Lock gate, Func<VolumeReadinessState> read, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task changed;
            lock (gate)
            {
                var state = read();
                if (state != VolumeReadinessState.Pending)
                    return state == VolumeReadinessState.Ready;

                var source = Volatile.Read(ref _changed);
                if (source is null)
                {
                    var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    source = Interlocked.CompareExchange(ref _changed, created, null) ?? created;
                }
                changed = source.Task;
                // Close/revocation notification cannot take the renderer gate. In particular,
                // close may have signalled before the source above was registered.
                state = read();
                if (state != VolumeReadinessState.Pending)
                    return state == VolumeReadinessState.Ready;
            }
            await changed.WaitAsync(token).ConfigureAwait(false);
        }
    }

    internal void Signal() => Interlocked.Exchange(ref _changed, null)?.TrySetResult();
}

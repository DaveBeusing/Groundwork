namespace Groundwork.Rendering;

/// <summary>Builds covers away from the caller and from the frame, one at a time.</summary>
/// <remarks>Nothing waits in a queue. A ground that is refused now asks again with its next frame, so only the ground
/// that is drawn gets a cover, however fast the edits follow each other.</remarks>
/// <param name="run">Starts the work. The default is the thread pool.</param>
internal sealed class GroundCoverBuilder(Action<Action>? run = null)
{
    private readonly Action<Action> _run = run ?? (static work => ThreadPool.UnsafeQueueUserWorkItem(static state => state(), work, preferLocal: false));
    private int _busy;
    // Written only by the one that holds _busy. Its tiles of the sheet serve the next cover.
    private GroundCover? _latest;

    internal void TryStart(GroundCoverSource source)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return;
        // The source can have become ready since the caller looked.
        if (source.IsSettled)
        {
            Volatile.Write(ref _busy, 0);
            return;
        }
        try
        {
            _run(() =>
            {
                try
                {
                    _latest = source.Build(_latest) ?? _latest;
                }
                finally
                {
                    Volatile.Write(ref _busy, 0);
                }
            });
        }
        catch
        {
            Volatile.Write(ref _busy, 0);
            throw;
        }
    }
}

/// <summary>The cover of one drawn ground. There is none until it is built, and then nothing is hidden.</summary>
internal sealed class GroundCoverSource
{
    private readonly GroundCoverBuilder? _builder;
    private Func<GroundCover?, GroundCover>? _create;
    private volatile GroundCover? _cover;
    private volatile bool _settled;

    internal GroundCoverSource(GroundCover cover) => (_cover, _settled) = (cover, true);

    /// <param name="create">Builds the cover from the immutable ground. Gets an earlier cover to take over tiles.</param>
    internal GroundCoverSource(GroundCoverBuilder builder, Func<GroundCover?, GroundCover> create) => (_builder, _create) = (builder, create);

    /// <summary>True when the cover is built, or can not be built.</summary>
    internal bool IsSettled => _settled;

    /// <summary>The cover, or null while it is missing. Then the work starts unless another cover is being built.</summary>
    internal GroundCover? Read()
    {
        if (!_settled)
            _builder!.TryStart(this);
        return _cover;
    }

    internal GroundCover? Build(GroundCover? previous)
    {
        try
        {
            _cover = _create!(previous);
        }
        catch (Exception error) when (error is ArgumentException or ArithmeticException or OutOfMemoryException)
        {
            // Without a cover every prop is drawn. The same ground would fail again.
        }
        // The ground stays alive no longer than it is needed.
        _create = null;
        _settled = true;
        return _cover;
    }
}

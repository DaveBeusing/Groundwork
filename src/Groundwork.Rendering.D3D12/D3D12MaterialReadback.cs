namespace Groundwork.Rendering.D3D12;

/// <summary>Owned packed pixels copied after a successfully presented material frame's GPU fence retires.</summary>
/// <remarks>Top-down row-major RGBA8 output and nonlinear D32_FLOAT device depth in [0,1], clear/far=1.
/// This is native back-buffer evidence, not a physical display measurement.</remarks>
public sealed record D3D12MaterialFrame(ulong Sequence, int Width, int Height,
    ReadOnlyMemory<byte> Color, ReadOnlyMemory<float> Depth)
{
    /// <summary>Unique identity of this renderer's readback registration; distinct from orbital trace owner identities.</summary>
    public long RendererOwner { get; init; }
    public long SwapChainLifetime { get; init; }
    public ulong TargetRevision { get; init; }
    public ulong DrawFence { get; init; }
    public ulong PresentFence { get; init; }
}

public sealed partial class D3D12Renderer
{
    private MaterialReadback? _materialReadback;
    private ulong _materialReadbackSequence;
    private ulong _materialReadbackTargetRevision;
    private long _materialReadbackChain;

    internal static bool ValidateMaterialRetirement(ulong sequence, long expectedChain, ulong expectedRevision,
        long chain, ulong revision, in D3D12ResourceSnapshot evidence)
    {
        if (sequence == 0 || expectedChain == 0 || chain != expectedChain || revision != expectedRevision ||
            evidence.FrameSequence != sequence || evidence.Custody != D3D12CustodyStatus.None)
            throw new InvalidOperationException("The material readback target or submission changed before retirement.");
        return evidence.PresentedSequence == sequence && evidence.DrawFence > 0 && evidence.PresentFence > evidence.DrawFence &&
            evidence.RetiredPresentSequence == sequence && evidence.RetiredPresentFence == evidence.PresentFence &&
            evidence.CompletedFence >= evidence.PresentFence;
    }

    /// <summary>Opt in to at most 21 requested volume-material back-buffer captures, no larger than 1920x1080.</summary>
    /// <remarks>Configure once before startup with Debug Layer, DRED, resource snapshots and a native Present trace enabled.
    /// Both callbacks run synchronously on the render owner and must not block or reenter the renderer.
    /// Callback failures fault the renderer. Captures add copy/readback work and cannot qualify performance.
    /// The completion owns managed copies and exposes no native resource or mapped memory.</remarks>
    /// <param name="frameLimit">Number of captures, from 1 to 21.</param>
    /// <param name="requested">Returns true for each frame sequence to capture.</param>
    /// <param name="completed">Receives each capture.</param>
    /// <param name="includeUserInterface">False leaves the <see cref="SetUserInterface">interface</see> out of captured
    /// frames. Such a frame also appears without it in the window.</param>
    public void ConfigureMaterialPresentReadback(int frameLimit, Func<ulong, bool> requested,
        Action<D3D12MaterialFrame> completed, bool includeUserInterface = true)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frameLimit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frameLimit, 21);
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(completed);
        lock (_lifecycle)
        {
            if (_volume is null || _threadStarted || Stopping || _materialReadback is not null ||
                !_diagnosticsOptions.EnableDebugLayer || !_diagnosticsOptions.EnableDred ||
                !_diagnosticsOptions.EnableResourceSnapshots || _diagnosticsOptions.NativePresentTrace is null)
                throw new InvalidOperationException("Configure material readback once before starting a diagnostic volume renderer.");
            _materialReadback = new(frameLimit, requested, completed) { IncludesUserInterface = includeUserInterface };
        }
    }

    internal sealed class MaterialReadback(int frameLimit, Func<ulong, bool> requested, Action<D3D12MaterialFrame> completed)
    {
        private static long _nextOwner;
        private readonly long _owner = Interlocked.Increment(ref _nextOwner);
        private int _attempts;
        private ulong _lastCompleted;

        internal bool IncludesUserInterface { get; init; } = true;

        internal bool Requests(ulong sequence, int width, int height)
        {
            if (sequence == 0 || sequence <= _lastCompleted || !requested(sequence)) return false;
            if (_attempts >= frameLimit || width is <= 0 or > 1920 || height is <= 0 or > 1080)
                throw new InvalidOperationException("The material readback exceeded its declared frame or extent bound.");
            return true;
        }

        internal void Submitted() => _attempts++;

        internal void Complete(ulong sequence, OffscreenFrame pixels, long chain = 0, ulong revision = 0,
            ulong drawFence = 0, ulong presentFence = 0)
        {
            var width = pixels.Width;
            var height = pixels.Height;
            var color = new byte[checked(width * height * 4)];
            var depth = new float[checked(width * height)];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    pixels.ColorAt(x, y).CopyTo(color.AsSpan((y * width + x) * 4, 4));
                    var value = pixels.DepthAt(x, y);
                    if (value is not (>= 0 and <= 1))
                        throw new InvalidDataException("Invalid native material depth.");
                    depth[y * width + x] = value;
                }
            _lastCompleted = sequence;
            completed(new(sequence, width, height, color, depth)
            { RendererOwner = _owner, SwapChainLifetime = chain, TargetRevision = revision,
                DrawFence = drawFence, PresentFence = presentFence });
        }
    }
}

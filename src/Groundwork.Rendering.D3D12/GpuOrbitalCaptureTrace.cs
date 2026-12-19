using System.Diagnostics;
using System.Numerics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Up to 128 immutable geometry groups, in their uploaded source order.</summary>
public readonly record struct D3D12OrbitalGroupMask(ulong Low, ulong High)
{
    public bool Contains(int group) => group is >= 0 and < 128 &&
        (group < 64 ? (Low & (1UL << group)) != 0 : (High & (1UL << (group - 64))) != 0);
}

/// <summary>Actual native command submission, after ExecuteCommandLists and a successful queue signal.
/// No GPU completion, Present, display, opacity authority or cross-arm visual equivalence is inferred.</summary>
public readonly record struct D3D12OrbitalFrameRecord
{
    public long OwnerLifetime { get; init; }
    /// <summary>Actual attached swap-chain trace lifetime; zero means no Present identity is available.</summary>
    public long SwapChainLifetime { get; init; }
    public int ProcessId { get; init; }
    public uint NativeThreadId { get; init; }
    public ulong Sequence { get; init; }
    public ulong QueueFence { get; init; }
    public long RecordingStartedQpc { get; init; }
    public long SubmittedQpc { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public RenderFrame Frame { get; init; }
    public string? GeometrySha256 { get; init; }
    public string? PositionsSha256 { get; init; }
    public string? TrianglePositionsSha256 { get; init; }
    public int GroupCount { get; init; }
    public int MarkerIndex { get; init; }
    public bool FrustumEnabled { get; init; }
    /// <summary>Whether opt-in normal-cone rejection (#212) was configured; it acts only in frames with an admitted horizon.</summary>
    public bool NormalConeEnabled { get; init; }
    public bool HorizonAvailable { get; init; }
    public double? HorizonInnerRadius { get; init; }
    public double? HorizonOuterRadius { get; init; }
    public bool HorizonEvaluated { get; init; }
    public bool HorizonAdmitted { get; init; }
    public Matrix4x4 WorldViewProjection { get; init; }
    public bool MatrixAvailable { get; init; }
    public bool TexturedDrawPath { get; init; }
    public bool ShadowedDrawPath { get; init; }
    public bool MaterialPipelineBound { get; init; }
    /// <summary>Actual fused shader style: 0 color, 1 shadow, 2 appearance, 3 appearance-shadow, 4 PBR, 5 PBR-shadow.</summary>
    public int? FusedTerrainStyle { get; init; }
    public bool Complete { get; init; }
    public bool BindingValid { get; init; }
    public bool PreservedColor { get; init; }
    public bool PartialDamage { get; init; }
    public ulong ColorSourceSequence { get; init; }
    public ulong ColorSourceFence { get; init; }
    public bool ColorLineageAvailable { get; init; }
    public D3D12OrbitalGroupMask FrustumRejected { get; init; }
    public D3D12OrbitalGroupMask HorizonRejected { get; init; }
    /// <summary>Groups rejected because every outward normal faces away from the camera (#212).</summary>
    public D3D12OrbitalGroupMask BackFacingRejected { get; init; }
    public D3D12OrbitalGroupMask DamageRejected { get; init; }
    public D3D12OrbitalGroupMask TerrainSubmitted { get; init; }
    public D3D12OrbitalGroupMask Unknown { get; init; }
    public ulong TerrainColorDrawCalls { get; init; }
    public ulong FusedSkyOnlyDrawCalls { get; init; }
    public ulong SubmittedTerrainTriangles { get; init; }
    public ulong FusedSkyTriangles { get; init; }
}

/// <summary>Opt-in bounded single-producer/single-consumer native orbital capture queue.</summary>
/// <remarks>The render owner never waits, invokes host callbacks or performs IO. The consumer must
/// drain from one thread. Capacity loss and concurrent renderer attachment are explicit, not zero data.
/// Records contain immutable managed frame values only, never GPU/COM resources or terrain leases.</remarks>
public sealed class GpuOrbitalCaptureTrace
{
    public const int MaximumCapacity = 65_536;
    private readonly D3D12OrbitalFrameRecord[] _records;
    private long _written;
    private long _read;
    private long _dropped;
    private long _attachmentFailures;
    private long _lastOwner;
    private long _attachedOwner;
    private int _reading;

    public GpuOrbitalCaptureTrace(int capacity = 4096)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, MaximumCapacity);
        _records = new D3D12OrbitalFrameRecord[capacity];
    }

    public static long QpcFrequency => Stopwatch.Frequency;
    public long DroppedCount => Volatile.Read(ref _dropped);
    public long AttachmentFailures => Volatile.Read(ref _attachmentFailures);
    public long WrittenCount => Volatile.Read(ref _written);

    /// <summary>Copies the next actual record. False means no record, never a zero-valued observation.</summary>
    public bool TryRead(out D3D12OrbitalFrameRecord record)
    {
        record = default;
        if (Interlocked.CompareExchange(ref _reading, 1, 0) != 0)
            throw new InvalidOperationException("Capture requires one consumer.");
        try
        {
            var read = _read;
            if (read == Volatile.Read(ref _written))
                return false;
            var index = (int)(read % _records.Length);
            record = _records[index];
            _records[index] = default;
            Volatile.Write(ref _read, read + 1);
            return true;
        }
        finally { Volatile.Write(ref _reading, 0); }
    }

    internal long TryAttach()
    {
        var owner = Interlocked.Increment(ref _lastOwner);
        if (owner > 0 && Interlocked.CompareExchange(ref _attachedOwner, owner, 0) == 0)
            return owner;
        Interlocked.Increment(ref _attachmentFailures);
        return 0;
    }

    internal void Detach(long owner) => Interlocked.CompareExchange(ref _attachedOwner, 0, owner);

    internal void Record(long owner, in D3D12OrbitalFrameRecord record)
    {
        if (owner <= 0 || Volatile.Read(ref _attachedOwner) != owner)
        {
            Interlocked.Increment(ref _dropped);
            return;
        }
        var written = _written;
        if (written == long.MaxValue || written - Volatile.Read(ref _read) == _records.Length)
        {
            Interlocked.Increment(ref _dropped);
            return;
        }
        _records[(int)(written % _records.Length)] = record;
        Volatile.Write(ref _written, written + 1);
    }
}

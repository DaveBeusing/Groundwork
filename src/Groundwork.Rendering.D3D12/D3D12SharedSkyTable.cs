using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12;

// One immutable bundle per exact native device and baked payload/profile.
// The reserved bundle is private to its uploader until its transition and
// upload have retired. Once published, all direct queues may read its SRVs.
internal sealed unsafe class D3D12SharedSkyTable
{
    internal const ulong ExplicitByteLimit = 4 * 1024 * 1024;
    private static readonly Lock Gate = new();
    private static ulong _reservedBytes;
    private static readonly Dictionary<(nint Device, string Payload, string Profile), D3D12SharedSkyTable> Tables = [];

    private readonly (nint Device, string Payload, string Profile) _key;
    private int _references = 1;
    private bool _ready;
    private ulong _reservedDefault;
    private ulong _reservedStaging;
    private nint[] _resources = [];
    private D3D12DeviceSession.NamedPreviewObject[]? _debugNames;

    private D3D12SharedSkyTable((nint Device, string Payload, string Profile) key) => _key = key;

    internal ID3D12DescriptorHeap* Descriptors { get; private set; }
    internal ReadOnlySpan<nint> Resources => _resources;
    internal ulong AllocatedBytes { get; private set; }

    internal static D3D12SharedSkyTable? TryAcquire(ID3D12Device* device, string payload, string profile,
        out bool uploader, ulong deferredBudget = 0, bool readyOnly = false)
    {
        var key = ((nint)device, payload, profile);
        lock (Gate)
        {
            if (Tables.TryGetValue(key, out var table))
            {
                uploader = false;
                if (!table._ready)
                    return null;
                checked { table._references++; }
                return table;
            }
            // A previously declined owner can retry current exact-device
            // sharing above without requiring any new bytes. Only a new
            // allocation needs to wait for headroom before requerying layout.
            if (readyOnly || deferredBudget > ExplicitByteLimit - _reservedBytes)
            {
                uploader = false;
                return null;
            }
            uploader = true;
            var reserved = new D3D12SharedSkyTable(key);
            Tables.Add(key, reserved);
            return reserved;
        }
    }

    internal static bool TryReserveTransient(ulong bytes)
    {
        lock (Gate)
        {
            if (bytes == 0 || bytes > ExplicitByteLimit - _reservedBytes)
                return false;
            _reservedBytes += bytes;
            return true;
        }
    }

    internal static void ReleaseTransient(ulong bytes)
    {
        lock (Gate)
            _reservedBytes = checked(_reservedBytes - bytes);
    }

    // Reserve before creating any DEFAULT or staging backing on the native
    // device. Other exact devices may have bundles of their own, but share
    // this cap. Existing readers already covered by a bundle do not reserve.
    internal bool TryReserveStorage(ulong defaultBytes, ulong stagingBytes)
    {
        if (defaultBytes == 0 || stagingBytes == 0 || stagingBytes > ExplicitByteLimit ||
            defaultBytes > ExplicitByteLimit - stagingBytes)
            throw new ArgumentOutOfRangeException(nameof(defaultBytes), "The atlas reservation exceeds the explicit allocation limit.");
        lock (Gate)
        {
            if (_references != 1 || _ready || _reservedDefault != 0 || Descriptors != null)
                throw new InvalidOperationException("The shared sky table already has a reservation or a reader.");
            ulong requested = defaultBytes + stagingBytes;
            if (requested > ExplicitByteLimit - _reservedBytes)
                return false;
            _reservedBytes += requested;
            _reservedDefault = defaultBytes;
            _reservedStaging = stagingBytes;
            return true;
        }
    }

    // Ownership of these native references moves to the bundle on success.
    internal void InstallStorage(ReadOnlySpan<nint> resources, ID3D12DescriptorHeap* descriptors, ulong bytes)
    {
        if (resources.IsEmpty || descriptors == null || bytes is 0 or ulong.MaxValue)
            throw new ArgumentException("A shared sky table requires complete native storage.");
        lock (Gate)
        {
            if (_references != 1 || _ready || Descriptors != null || _reservedDefault != bytes)
                throw new InvalidOperationException("The shared sky table has no matching private reservation.");
            _resources = resources.ToArray();
            Descriptors = descriptors;
            AllocatedBytes = bytes;
        }
    }

    internal void PublishRetiredUpload()
    {
        lock (Gate)
        {
            if (Descriptors == null || _references == 0 || _reservedStaging == 0 || _ready)
                throw new InvalidOperationException("The shared sky table has no pending reserved upload.");
            _reservedBytes -= _reservedStaging;
            _reservedStaging = 0;
            _ready = true;
        }
    }

    internal void RetainReady()
    {
        lock (Gate)
        {
            if (!_ready || _references == 0)
                throw new InvalidOperationException("The shared sky table upload has not retired.");
            checked { _references++; }
        }
    }

    internal bool Release()
    {
        lock (Gate)
        {
            if (--_references != 0)
                return false;
            Tables.Remove(_key);
            GpuNative.Release(Descriptors);
            foreach (var resource in _resources)
                GpuNative.Release((ID3D12Resource*)resource);
            _reservedBytes -= _reservedDefault + _reservedStaging;
            _reservedDefault = _reservedStaging = 0;
            Descriptors = null;
            _resources = [];
            AllocatedBytes = 0;
            _ready = false;
            _debugNames = null;
            return true;
        }
    }

    internal D3D12DeviceSession.NamedPreviewObject[] GetDebugNames()
    {
        lock (Gate)
        {
            if (_debugNames is { } names)
                return names;
            var identity = Guid.NewGuid();
            List<D3D12DeviceSession.NamedPreviewObject> objects = [];
            for (var index = 0; index < _resources.Length; index++)
                Add((ID3D12Object*)_resources[index], D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_RESOURCE, $"texture-{index}");
            Add((ID3D12Object*)Descriptors, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_DESCRIPTORHEAP, "descriptors");
            return _debugNames = objects.ToArray();

            void Add(ID3D12Object* child, D3D12_MESSAGE_ID kind, string role)
            {
                var name = $"|Groundwork shared Sky {identity:N}:{role}|";
                fixed (char* native = name)
                    if (child->SetName(native).Value >= 0)
                        objects.Add(new(kind, name));
            }
        }
    }

    internal static ulong ReservedBytesForTests
    {
        get
        {
            lock (Gate)
                return _reservedBytes;
        }
    }

    internal static ulong GetAllocatedBytesForTests(nint device, string payload, string profile)
    {
        lock (Gate)
            return Tables.TryGetValue((device, payload, profile), out var table) ? table.AllocatedBytes : 0;
    }
}

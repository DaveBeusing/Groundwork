using System.Diagnostics;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed unsafe partial class NativeSceneE0Tests
{
    public TestContext TestContext { get; set; } = null!;
    private const uint Capacity = 96;
    private const uint OutputCount = 128;
    private const uint Sentinel = 0xfeed1234;
    private const ulong InputBytes = Capacity * 16;
    private const ulong OutputBytes = OutputCount * 4;
    private const ulong NativeLimit = 8 * 1024 * 1024;

    [TestMethod]
    public void WarpComputeVisibilityMatchesConservativeCpuOracle()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")))
            Assert.Inconclusive("E0 requires a recorded exclusive hardware window before native dispatch.");
        Run(warp: true, TestContext.WriteLine);
    }

    [TestMethod]
    public void WarpPersistentSceneAppliesOnlyAcknowledgedChangedRanges()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")))
            Assert.Inconclusive("E0 requires a recorded exclusive hardware window before native dispatch.");
        Run(warp: true, TestContext.WriteLine, persistent: true);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void HardwareComputeVisibilityMatchesConservativeCpuOracle()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")))
            Assert.Inconclusive("E0 hardware dispatch requires a separately recorded coordinated window.");
        Run(warp: false, TestContext.WriteLine);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void HardwarePersistentSceneAppliesOnlyAcknowledgedChangedRanges()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")))
            Assert.Inconclusive("E0 hardware dispatch requires a separately recorded coordinated window.");
        Run(warp: false, TestContext.WriteLine, persistent: true);
    }

    private sealed class PersistentFixture
    {
        private readonly uint _epoch;
        internal const int HeaderBytes = 32;
        internal const int SceneStride = 64;
        internal const int BoundsStride = 32;
        internal const int GeometryStride = 64;
        internal const int BoundsOffset = HeaderBytes + (int)Capacity * SceneStride;
        internal const int GeometryOffset = BoundsOffset + (int)Capacity * BoundsStride;
        internal const int ByteCount = GeometryOffset + (int)Capacity * GeometryStride;
        internal const int GeometryBackingBytes = (int)Capacity * 64;
        internal readonly byte[] Initial = new byte[ByteCount];
        internal readonly byte[] Revised;
        // Canonical identity is independent of slot, generation, offsets and camera.
        internal readonly ulong[] CanonicalKeys = new ulong[Capacity];
        internal readonly (int First, int Count)[] Changed =
            [(0, HeaderBytes + SceneStride), (BoundsOffset, BoundsStride)];

        internal PersistentFixture(uint epoch = 1)
        {
            ArgumentOutOfRangeException.ThrowIfZero(epoch);
            _epoch = epoch;
            Word(Initial, 0, 1); // ABI revision 1.
            Word(Initial, 4, epoch); // Renderer epoch low.
            Word(Initial, 12, 1); // Publication low.
            Word(Initial, 20, Capacity);
            Word(Initial, 24, Capacity);
            for (uint i = 0; i < Capacity; i++)
            {
                CanonicalKeys[i] = 1000UL + i;
                var scene = HeaderBytes + (int)i * SceneStride;
                Word(Initial, scene, i + 1);
                Word(Initial, scene + 4, 1);
                Word(Initial, scene + 8, i + 1);
                Word(Initial, scene + 12, 1);
                Word(Initial, scene + 16, 1); // Shared immutable synthetic material slot.
                Word(Initial, scene + 20, 1);
                Word(Initial, scene + 40, 0); // Identity transform in this fixed fixture.
                Word(Initial, scene + 44, i);
                Word(Initial, scene + 48, 1); // Terrain revision low.
                var bounds = BoundsOffset + (int)i * BoundsStride;
                Word(Initial, bounds, BitConverter.SingleToUInt32Bits((int)(i % 8) * 4 - 14));
                Word(Initial, bounds + 4, BitConverter.SingleToUInt32Bits((int)((i / 8) % 4) * 8 - 12));
                Word(Initial, bounds + 8, BitConverter.SingleToUInt32Bits((int)(i / 32) * 10 - 10));
                for (var field = 12; field < 28; field += 4)
                    Word(Initial, bounds + field, BitConverter.SingleToUInt32Bits(i % 3));
                var geometry = GeometryOffset + (int)i * GeometryStride;
                Word(Initial, geometry, 1); // One fixture backing allocation.
                Word(Initial, geometry + 4, 1);
                Word(Initial, geometry + 8, i * 64);
                Word(Initial, geometry + 12, 36);
                Word(Initial, geometry + 16, 12);
                Word(Initial, geometry + 20, i * 64 + 36);
                Word(Initial, geometry + 24, 6);
                Word(Initial, geometry + 28, 2);
                Word(Initial, geometry + 32, (i * 64 + 36) / 2);
                Word(Initial, geometry + 36, 3);
                Word(Initial, geometry + 44, 3);
                Word(Initial, geometry + 48, 4); // D3D triangle-list topology.
                Word(Initial, geometry + 52, 1);
            }
            Revised = (byte[])Initial.Clone();
            Word(Revised, 12, 2);
            Word(Revised, HeaderBytes + 48, 2);
            // Enlarge a previously rejected bound without invalidating geometry coverage.
            for (var field = 12; field < 28; field += 4)
                Word(Revised, BoundsOffset + field, BitConverter.SingleToUInt32Bits(16));
            ValidatePublication(Initial, 0, 1);
            ValidatePublication(Revised, 1, 2);
            Assert.ThrowsExactly<InvalidOperationException>(() => ValidatePublication(Revised, 0, 2));
            var stale = (byte[])Revised.Clone();
            Word(stale, HeaderBytes + 4, 0);
            Assert.ThrowsExactly<InvalidOperationException>(() => ValidatePublication(stale, 1, 2));
            Word(stale, HeaderBytes + 4, 2);
            Assert.ThrowsExactly<InvalidOperationException>(() => ValidatePublication(stale, 1, 2));
            Word(stale, HeaderBytes + 4, uint.MaxValue);
            Assert.ThrowsExactly<InvalidOperationException>(() => ValidatePublication(stale, 1, 2));
            stale = (byte[])Revised.Clone();
            Word(stale, GeometryOffset + 20, uint.MaxValue);
            Assert.ThrowsExactly<InvalidOperationException>(() => ValidatePublication(stale, 1, 2));
            foreach (var mutation in new (int Field, uint Value)[]
            {
                (32, uint.MaxValue), (24, 0), (36, uint.MaxValue), (44, uint.MaxValue),
                (20, 37), (24, 5), (12, 35), (16, 0), (28, 0),
            })
            {
                var invalid = (byte[])Revised.Clone();
                Word(invalid, GeometryOffset + mutation.Field, mutation.Value);
                Assert.ThrowsExactly<InvalidOperationException>(() => ValidatePublication(invalid, 1, 2));
            }
            var applied = (byte[])Initial.Clone();
            foreach (var range in Changed)
                Revised.AsSpan(range.First, range.Count).CopyTo(applied.AsSpan(range.First, range.Count));
            CollectionAssert.AreEqual(Revised, applied, "The declared ranges must cover the exact revision delta.");
        }

        internal static void Word(byte[] target, int offset, uint value) =>
            BinaryPrimitives.WriteUInt32LittleEndian(target.AsSpan(offset, 4), value);
        internal static uint Word(byte[] source, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(offset, 4));

        internal void ValidatePublication(byte[] bytes, uint acknowledged, uint revision)
        {
            if (bytes.Length != ByteCount || acknowledged == uint.MaxValue || revision == 0 || revision != acknowledged + 1 ||
                Word(bytes, 0) != 1 || Word(bytes, 4) != _epoch || Word(bytes, 8) != 0 ||
                Word(bytes, 12) != revision || Word(bytes, 16) != 0 ||
                Word(bytes, 20) != Capacity || Word(bytes, 24) != Capacity || Word(bytes, 28) != 0)
                throw new InvalidOperationException("E0 snapshot does not match the acknowledged ABI/epoch/revision.");
            var previousEnd = 0;
            foreach (var range in Changed)
            {
                if (range.First < previousEnd || range.Count <= 0 || range.First > ByteCount || range.Count > ByteCount - range.First)
                    throw new InvalidOperationException("E0 changed ranges are malformed.");
                previousEnd = range.First + range.Count;
            }
            for (uint i = 0; i < Capacity; i++)
            {
                var scene = HeaderBytes + (int)i * SceneStride;
                var geometry = GeometryOffset + (int)i * GeometryStride;
                var vertexStride = Word(bytes, geometry + 16);
                var indexStride = Word(bytes, geometry + 28);
                var indexOffset = Word(bytes, geometry + 20);
                var indexLength = Word(bytes, geometry + 24);
                if (vertexStride == 0 || indexStride is not (2 or 4) ||
                    indexOffset % indexStride != 0 || indexLength % indexStride != 0 ||
                    Word(bytes, geometry + 32) != indexOffset / indexStride ||
                    Word(bytes, geometry + 36) > indexLength / indexStride ||
                    Word(bytes, geometry + 44) > Word(bytes, geometry + 12) / vertexStride)
                    throw new InvalidOperationException("E0 packed geometry addressing or counts are invalid.");
                if (CanonicalKeys[i] != 1000UL + i || Word(bytes, scene) != i + 1 || Word(bytes, scene + 4) != 1 ||
                    Word(bytes, scene + 8) != i + 1 || Word(bytes, scene + 12) != 1 ||
                    Word(bytes, scene + 16) != 1 || Word(bytes, scene + 20) != 1 ||
                    Word(bytes, scene + 24) != 0 || Word(bytes, scene + 28) != 0 ||
                    Word(bytes, scene + 32) != 0 || Word(bytes, scene + 36) != 0 ||
                    Word(bytes, scene + 40) != 0 || Word(bytes, scene + 44) != i ||
                    Word(bytes, scene + 52) != 0 || Word(bytes, scene + 56) != 0 || Word(bytes, scene + 60) != 0 ||
                    Word(bytes, geometry) != 1 || Word(bytes, geometry + 4) != 1 ||
                    Word(bytes, geometry + 16) != 12 || Word(bytes, geometry + 28) != 2 ||
                    Word(bytes, geometry + 36) != 3 || Word(bytes, geometry + 40) != 0 ||
                    Word(bytes, geometry + 44) != 3 || Word(bytes, geometry + 48) != 4 ||
                    Word(bytes, geometry + 52) != 1 || Word(bytes, geometry + 56) != 0 || Word(bytes, geometry + 60) != 0 ||
                    Word(bytes, geometry + 8) > GeometryBackingBytes ||
                    Word(bytes, geometry + 12) > GeometryBackingBytes - Word(bytes, geometry + 8) ||
                    Word(bytes, geometry + 20) > GeometryBackingBytes ||
                    Word(bytes, geometry + 24) > GeometryBackingBytes - Word(bytes, geometry + 20))
                    throw new InvalidOperationException("E0 scene identity or geometry range is invalid.");
                var bounds = BoundsOffset + (int)i * BoundsStride;
                for (var field = 0; field < 28; field += 4)
                {
                    var value = BitConverter.UInt32BitsToSingle(Word(bytes, bounds + field));
                    if (!float.IsFinite(value) || field >= 12 && value < 0)
                        throw new InvalidOperationException("E0 bounds must be finite and conservative.");
                }
                if (Word(bytes, bounds + 28) != 0)
                    throw new InvalidOperationException("E0 reserved bounds word must remain zero.");
            }
        }
    }

    private static readonly object AdmissionGate = new();
    private static bool _running;
    private static Custody? _quarantine;

    private sealed class Custody(GpuDevice owner, AutoResetEvent? wake, nint[] resources, Action? releaseTracked = null)
    {
        internal bool CanSettle => owner.IsIdle || owner.IsRemoved;
        internal void Settle()
        {
            if (!CanSettle)
                throw new InvalidOperationException("E0 custody has not retired.");
            releaseTracked?.Invoke();
            foreach (var resource in resources)
                Release((IUnknown*)resource);
            owner.Dispose();
            wake?.Dispose();
            var messages = owner.FinalDebugSummary;
            Assert.IsNotNull(messages);
            Assert.AreEqual(0UL, messages.Errors);
            Assert.AreEqual(0UL, messages.Corruption);
            Assert.AreEqual(0UL, messages.Discarded);
            Assert.AreEqual(0, messages.LiveObjectReportResult);
            Assert.AreEqual(0, messages.LiveChildObjects);
        }
    }

    private static void Run(bool warp, Action<string> writeEvidence, bool persistent = false)
    {
        lock (AdmissionGate)
        {
            if (_running)
                throw new InvalidOperationException("E0 already has an active admission.");
            if (_quarantine is { } held)
            {
                if (!held.CanSettle)
                    throw new InvalidOperationException("E0 admission closed by unretired custody.");
                _quarantine = null;
                held.Settle();
            }
            _running = true;
        }
        try { RunOwned(warp, writeEvidence, persistent); }
        finally { lock (AdmissionGate) { _running = false; } }
    }

    private static void RunOwned(bool warp, Action<string> writeEvidence, bool persistent, uint sceneEpoch = 1)
    {
        var ledger = new ResourceDiagnostics();
        var owner = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, resourceDiagnostics: ledger,
            skyLookupPrototype: false, skyLookupResourceReuse: false, twilightPreview: false,
            skySolarTable: false, fuseTerrainSky: false, skyAtlasPrefilter: false, flatFusedSky: false,
            skyFallbackAtlas: false, parallelSkyChart: false, opticalPreview: false);
        ID3D12Resource* input = null;
        ID3D12Resource* metadata = null;
        ID3D12Resource* output = null;
        ID3D12Resource* readback = null;
        ID3D12RootSignature* root = null;
        ID3D12PipelineState* pipeline = null;
        ID3D12CommandAllocator* allocator = null;
        ID3D12GraphicsCommandList* commands = null;
        ID3DBlob* code = null;
        ID3DBlob* errors = null;
        ID3DBlob* signature = null;
        bool submitted = false;
        AutoResetEvent? wake = null;
        try
        {
            Assert.IsTrue(owner.DebugLayerEnabled, "E0 requires an active Debug Layer.");
            Assert.IsTrue(owner.DredEnabled, "E0 requires active DRED.");
            if (!warp)
            {
                Assert.IsFalse(owner.Adapter.IsSoftware, "E0 physical-hardware evidence cannot use a software adapter.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(owner.Adapter.DriverVersion), "E0 physical-hardware evidence requires an actual driver identity.");
            }
            writeEvidence($"E0 adapter {owner.Adapter}, DebugLayer={owner.DebugLayerEnabled}, DRED={owner.DredEnabled}, window={Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")}");
            var device = owner.Device;
            var fixture = persistent ? new PersistentFixture(sceneEpoch) : null;
            var metadataBytes = persistent ? (ulong)PersistentFixture.ByteCount : 0;
            var geometryBytes = persistent ? (ulong)PersistentFixture.GeometryBackingBytes : 0;
            var seedOffset = persistent ? metadataBytes * 2 + geometryBytes : InputBytes;
            var support = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0 };
            Check(device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &support,
                (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)), "E0 shader capability");
            if (support.HighestShaderModel < D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0)
                throw new PlatformNotSupportedException("E0 requires the existing shader-model-6 device baseline.");
            var inputDesc = Buffer(seedOffset + OutputBytes);
            var metadataDesc = Buffer(persistent ? metadataBytes : 4);
            var outputDesc = Buffer(OutputBytes);
            outputDesc.Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            var readbackDesc = Buffer(OutputBytes + metadataBytes);
            // Count logical committed resources including the tracked baseline cube.
            // Driver-private heaps and physical residency are not measured by this API.
            Assert.IsTrue(ledger.TryRead(out var baseline));
            Assert.IsFalse(baseline.LedgerOverflowed || baseline.LedgerHasUnknownSizes);
            ulong baselineBytes = 0;
            foreach (var kind in Enum.GetValues<D3D12ResourceOwner>())
            {
                var balance = baseline.GetBalance(kind);
                Assert.AreEqual(kind == D3D12ResourceOwner.Terrain ? 1 : 0, balance.Live);
                Assert.AreEqual(0, balance.Retained);
                baselineBytes = checked(baselineBytes + balance.LiveBytes + balance.RetainedBytes);
            }
            var reserved = checked(baselineBytes + device->GetResourceAllocationInfo(0, 1, &inputDesc).SizeInBytes +
                device->GetResourceAllocationInfo(0, 1, &outputDesc).SizeInBytes +
                device->GetResourceAllocationInfo(0, 1, &readbackDesc).SizeInBytes +
                (persistent ? device->GetResourceAllocationInfo(0, 1, &metadataDesc).SizeInBytes : 0));
            if (reserved > NativeLimit || reserved == 0)
                throw new InvalidOperationException("E0 committed resource quota exceeded.");
            input = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, inputDesc,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            if (persistent)
                metadata = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, metadataDesc,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            output = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, outputDesc,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            readback = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, readbackDesc,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            void* mapped = null;
            var noRead = new D3D12_RANGE();
            Check(input->Map(0, &noRead, &mapped), "E0 upload map");
            try
            {
                if (fixture is not null)
                {
                    fixture.Initial.CopyTo(new Span<byte>(mapped, PersistentFixture.ByteCount));
                    fixture.Revised.CopyTo(new Span<byte>((byte*)mapped + metadataBytes, PersistentFixture.ByteCount));
                    var backing = new Span<byte>((byte*)mapped + metadataBytes * 2, (int)geometryBytes);
                    backing.Clear();
                    for (uint i = 0; i < Capacity; i++)
                    {
                        var center = PersistentFixture.BoundsOffset + (int)i * PersistentFixture.BoundsStride;
                        for (var vertex = 0; vertex < 3; vertex++)
                            fixture.Initial.AsSpan(center, 12).CopyTo(backing.Slice((int)i * 64 + vertex * 12, 12));
                        BinaryPrimitives.WriteUInt16LittleEndian(backing.Slice((int)i * 64 + 36, 2), 0);
                        BinaryPrimitives.WriteUInt16LittleEndian(backing.Slice((int)i * 64 + 38, 2), 1);
                        BinaryPrimitives.WriteUInt16LittleEndian(backing.Slice((int)i * 64 + 40, 2), 2);
                    }
                }
                else
                {
                var spheres = new Span<float>(mapped, (int)Capacity * 4);
                for (uint i = 0; i < Capacity; i++)
                {
                    var index = (int)i * 4;
                    spheres[index] = (int)(i % 8) * 4 - 14;
                    spheres[index + 1] = (int)((i / 8) % 4) * 8 - 12;
                    spheres[index + 2] = (int)(i / 32) * 10 - 10;
                    spheres[index + 3] = i % 3;
                }
                }
                new Span<uint>((byte*)mapped + seedOffset, (int)OutputCount).Fill(Sentinel);
            }
            finally { input->Unmap(0, null); }

            var source = Encoding.ASCII.GetBytes(persistent ? """
                ByteAddressBuffer scene : register(t0);
                RWStructuredBuffer<uint> visible : register(u0);
                cbuffer Camera : register(b0) { float cameraX; };
                [numthreads(64,1,1)]
                void main(uint3 id : SV_DispatchThreadID) {
                    if (id.x >= 96) return;
                    uint2 identity = scene.Load2(32 + id.x * 64);
                    if (scene.Load(0) != 1 || scene.Load(20) != 96 || identity.x != id.x + 1 || identity.y == 0) {
                        visible[id.x] = 1; return;
                    }
                    float4 b = asfloat(scene.Load4(6176 + id.x * 32));
                    if (!all(isfinite(b)) || b.w < 0) { visible[id.x] = 1; return; }
                    b.x -= cameraX;
                    visible[id.x] = all(abs(b.xyz) <= 10.0 + b.w) ? 1 : 0;
                }
                """ : """
                StructuredBuffer<float4> bounds : register(t0);
                RWStructuredBuffer<uint> visible : register(u0);
                [numthreads(64,1,1)]
                void main(uint3 id : SV_DispatchThreadID) {
                    if (id.x >= 96) return;
                    float4 b = bounds[id.x];
                    visible[id.x] = all(abs(b.xyz) <= 10.0 + b.w) ? 1 : 0;
                }
                """);
            fixed (byte* bytes = source)
            fixed (byte* entry = "main\0"u8)
            fixed (byte* target = "cs_5_1\0"u8)
                Check(Compile(bytes, (nuint)source.Length, null, null, null, entry, target, 1, 0, &code, &errors), "E0 compute compilation");
            D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[3];
            parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV };
            parameters[1] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV };
            parameters[2] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
                Constants = new() { Num32BitValues = 1 } };
            var rootDesc = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = persistent ? 3u : 2u, pParameters = parameters };
            Check(SerializeRootSignature(&rootDesc, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &signature, null), "E0 root serialization");
            Check(device->CreateRootSignature(0, signature->GetBufferPointer(), signature->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root), "E0 root creation");
            var pipelineDesc = new D3D12_COMPUTE_PIPELINE_STATE_DESC
            {
                pRootSignature = root,
                CS = new() { pShaderBytecode = code->GetBufferPointer(), BytecodeLength = code->GetBufferSize() },
            };
            Check(device->CreateComputePipelineState(&pipelineDesc, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "E0 compute pipeline");
            Check(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                __uuidof<ID3D12CommandAllocator>(), (void**)&allocator), "E0 allocator");
            Check(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, allocator,
                pipeline, __uuidof<ID3D12GraphicsCommandList>(), (void**)&commands), "E0 command list");
            var metadataCopies = 0;
            wake = new AutoResetEvent(false);
            for (var phase = 0; phase < (persistent ? 3 : 1); phase++)
            {
            if (phase != 0)
            {
                Check(allocator->Reset(), "E0 retired allocator reset");
                Check(commands->Reset(allocator, pipeline), "E0 retired command reset");
                Transition(commands, output, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            }
            var phaseCopies = metadataCopies;
            if (fixture is not null)
            {
                if (phase == 0)
                {
                    commands->CopyBufferRegion(metadata, 0, input, 0, metadataBytes);
                    metadataCopies++;
                }
                else if (phase == 1)
                {
                    fixture.ValidatePublication(fixture.Revised, 1, 2);
                    Transition(commands, metadata, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                    foreach (var changed in fixture.Changed)
                    {
                        commands->CopyBufferRegion(metadata, (ulong)changed.First, input,
                            metadataBytes + (ulong)changed.First, (ulong)changed.Count);
                        metadataCopies++;
                    }
                }
                if (phase < 2)
                    Transition(commands, metadata, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            }
            commands->CopyBufferRegion(output, 0, input, seedOffset, OutputBytes);
            Transition(commands, output, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            commands->SetComputeRootSignature(root);
            commands->SetComputeRootShaderResourceView(0, persistent ? metadata->GetGPUVirtualAddress() : input->GetGPUVirtualAddress());
            commands->SetComputeRootUnorderedAccessView(1, output->GetGPUVirtualAddress());
            if (persistent)
                commands->SetComputeRoot32BitConstant(2, BitConverter.SingleToUInt32Bits(phase == 2 ? 8f : 0f), 0);
            commands->Dispatch(2, 1, 1);
            var barrier = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_UAV };
            barrier.UAV.pResource = output;
            commands->ResourceBarrier(1, &barrier);
            Transition(commands, output, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            commands->CopyBufferRegion(readback, 0, output, 0, OutputBytes);
            if (persistent)
            {
                Transition(commands, metadata, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
                commands->CopyBufferRegion(readback, OutputBytes, metadata, 0, metadataBytes);
                Transition(commands, metadata, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            }
            Check(commands->Close(), "E0 command close");
            var fence = owner.BeginQueueWork();
            ID3D12CommandList* list = (ID3D12CommandList*)commands;
            submitted = true;
            owner.Queue->ExecuteCommandLists(1, &list);
            Check(owner.SignalQueueWork(fence), "E0 existing owner fence signal");
            if (!owner.WakeOnQueueRetirement(wake))
                throw new InvalidOperationException("E0 retirement wake registration failed.");
            var deadline = Stopwatch.StartNew();
            while (!owner.IsIdle && !owner.IsRemoved && deadline.Elapsed < TimeSpan.FromSeconds(30))
                wake.WaitOne(10);
            if (!owner.IsIdle)
                throw new InvalidOperationException("E0 did not retire. Native resources remain quarantined.");
            var range = new D3D12_RANGE { End = (nuint)(OutputBytes + metadataBytes) };
            Check(readback->Map(0, &range, &mapped), "E0 fenced readback map");
            try
            {
                var actual = new ReadOnlySpan<uint>(mapped, (int)OutputCount);
                for (uint i = 0; i < Capacity; i++)
                {
                    var x = (int)(i % 8) * 4 - 14;
                    var y = (int)((i / 8) % 4) * 8 - 12;
                    var z = (int)(i / 32) * 10 - 10;
                    var radius = fixture is not null && phase > 0 && i == 0 ? 16u : i % 3;
                    if (phase == 2) x -= 8;
                    var expected = Math.Abs(x) <= 10 + radius && Math.Abs(y) <= 10 + radius && Math.Abs(z) <= 10 + radius ? 1u : 0u;
                    Assert.AreEqual(expected, actual[(int)i], $"E0 sphere {i}");
                }
                for (uint i = Capacity; i < OutputCount; i++)
                    Assert.AreEqual(Sentinel, actual[(int)i], $"E0 dispatch guard {i}");
                if (fixture is not null)
                {
                    var expectedMetadata = phase == 0 ? fixture.Initial : fixture.Revised;
                    Assert.IsTrue(new ReadOnlySpan<byte>((byte*)mapped + OutputBytes, PersistentFixture.ByteCount)
                        .SequenceEqual(expectedMetadata), "Persistent metadata differs from the exact published snapshot.");
                    Assert.AreEqual(phase == 0 ? 1 : phase == 1 ? fixture.Changed.Length : 0,
                        metadataCopies - phaseCopies, "Only acknowledged changes may upload, and camera-only motion uploads none.");
                }
            }
            finally { readback->Unmap(0, &noRead); }
            }
            if (persistent)
                writeEvidence($"E0 persistent ABI=1 slots=96 phases=3 metadataCopies={metadataCopies} cameraOnlyMetadataCopies=0 epoch={sceneEpoch}");
        }
        finally
        {
            Release(signature); Release(errors); Release(code);
            var custody = new Custody(owner, wake,
                [(nint)commands, (nint)allocator, (nint)pipeline, (nint)root,
                 (nint)readback, (nint)output, (nint)metadata, (nint)input]);
            if (!submitted || custody.CanSettle)
                custody.Settle();
            else
                lock (AdmissionGate) { _quarantine = custody; }
        }
    }

    [LibraryImport("d3dcompiler_47.dll", EntryPoint = "D3DCompile")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int Compile(void* source, nuint bytes, byte* sourceName, void* defines,
        void* include, byte* entry, byte* target, uint flags1, uint flags2, ID3DBlob** code, ID3DBlob** errors);
}

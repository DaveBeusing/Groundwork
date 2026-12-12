using System.Diagnostics;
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

    private static readonly object AdmissionGate = new();
    private static bool _running;
    private static Custody? _quarantine;

    private sealed class Custody(GpuDevice owner, AutoResetEvent? wake, nint[] resources)
    {
        internal bool CanSettle => owner.IsIdle || owner.IsRemoved;
        internal void Settle()
        {
            if (!CanSettle)
                throw new InvalidOperationException("E0 custody has not retired.");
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

    private static void Run(bool warp, Action<string> writeEvidence)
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
        try { RunOwned(warp, writeEvidence); }
        finally { lock (AdmissionGate) { _running = false; } }
    }

    private static void RunOwned(bool warp, Action<string> writeEvidence)
    {
        var ledger = new ResourceDiagnostics();
        var owner = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, resourceDiagnostics: ledger,
            skyLookupPrototype: false, skyLookupResourceReuse: false, twilightPreview: false,
            skySolarTable: false, fuseTerrainSky: false, skyAtlasPrefilter: false, flatFusedSky: false,
            skyFallbackAtlas: false, parallelSkyChart: false, opticalPreview: false);
        ID3D12Resource* input = null;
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
            writeEvidence($"E0 adapter {owner.Adapter}, DebugLayer={owner.DebugLayerEnabled}, DRED={owner.DredEnabled}, window={Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")}");
            var device = owner.Device;
            var support = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0 };
            Check(device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &support,
                (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)), "E0 shader capability");
            if (support.HighestShaderModel < D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0)
                throw new PlatformNotSupportedException("E0 requires the existing shader-model-6 device baseline.");
            var inputDesc = Buffer(InputBytes + OutputBytes);
            var outputDesc = Buffer(OutputBytes);
            outputDesc.Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            var readbackDesc = Buffer(OutputBytes);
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
                device->GetResourceAllocationInfo(0, 1, &readbackDesc).SizeInBytes);
            if (reserved > NativeLimit || reserved == 0)
                throw new InvalidOperationException("E0 committed resource quota exceeded.");
            input = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, inputDesc,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            output = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, outputDesc,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            readback = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, readbackDesc,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            void* mapped = null;
            var noRead = new D3D12_RANGE();
            Check(input->Map(0, &noRead, &mapped), "E0 upload map");
            try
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
                new Span<uint>((byte*)mapped + InputBytes, (int)OutputCount).Fill(Sentinel);
            }
            finally { input->Unmap(0, null); }

            var source = Encoding.ASCII.GetBytes("""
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
            D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[2];
            parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV };
            parameters[1] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV };
            var rootDesc = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 2, pParameters = parameters };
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
            commands->CopyBufferRegion(output, 0, input, InputBytes, OutputBytes);
            Transition(commands, output, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            commands->SetComputeRootSignature(root);
            commands->SetComputeRootShaderResourceView(0, input->GetGPUVirtualAddress());
            commands->SetComputeRootUnorderedAccessView(1, output->GetGPUVirtualAddress());
            commands->Dispatch(2, 1, 1);
            var barrier = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_UAV };
            barrier.UAV.pResource = output;
            commands->ResourceBarrier(1, &barrier);
            Transition(commands, output, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            commands->CopyBufferRegion(readback, 0, output, 0, OutputBytes);
            Check(commands->Close(), "E0 command close");
            wake = new AutoResetEvent(false);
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
            var range = new D3D12_RANGE { End = (nuint)OutputBytes };
            Check(readback->Map(0, &range, &mapped), "E0 fenced readback map");
            try
            {
                var actual = new ReadOnlySpan<uint>(mapped, (int)OutputCount);
                for (uint i = 0; i < Capacity; i++)
                {
                    var x = (int)(i % 8) * 4 - 14;
                    var y = (int)((i / 8) % 4) * 8 - 12;
                    var z = (int)(i / 32) * 10 - 10;
                    var radius = i % 3;
                    var expected = Math.Abs(x) <= 10 + radius && Math.Abs(y) <= 10 + radius && Math.Abs(z) <= 10 + radius ? 1u : 0u;
                    Assert.AreEqual(expected, actual[(int)i], $"E0 sphere {i}");
                }
                for (uint i = Capacity; i < OutputCount; i++)
                    Assert.AreEqual(Sentinel, actual[(int)i], $"E0 dispatch guard {i}");
            }
            finally { readback->Unmap(0, &noRead); }
        }
        finally
        {
            Release(signature); Release(errors); Release(code);
            var custody = new Custody(owner, wake,
                [(nint)commands, (nint)allocator, (nint)pipeline, (nint)root,
                 (nint)readback, (nint)output, (nint)input]);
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

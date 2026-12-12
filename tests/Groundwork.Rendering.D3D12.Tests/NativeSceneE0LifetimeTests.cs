using System.Diagnostics;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed unsafe partial class NativeSceneE0Tests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void WarpSceneGenerationsRetainCustodyAndRecoverAfterDeviceRemoval()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")))
            Assert.Inconclusive("E0 lifetime dispatch requires its reviewed coordinated window.");
        lock (AdmissionGate)
        {
            if (_running) throw new InvalidOperationException("E0 already has an active admission.");
            if (_quarantine is { } held)
            {
                if (!held.CanSettle) throw new InvalidOperationException("E0 has unresolved native custody.");
                _quarantine = null;
                held.Settle();
            }
            _running = true;
        }
        try
        {
            RunLifetimeFault(TestContext.WriteLine);
            var oldEpoch = new PersistentFixture(1);
            var nextEpoch = new PersistentFixture(2);
            CollectionAssert.AreEqual(oldEpoch.CanonicalKeys, nextEpoch.CanonicalKeys);
            Assert.ThrowsExactly<InvalidOperationException>(() => nextEpoch.ValidatePublication(oldEpoch.Initial, 0, 1));
            // The old owner and every native child have settled before a new owner opens.
            // This rebuilds and dispatches the existing full compute control in epoch 2.
            RunOwned(warp: true, TestContext.WriteLine, persistent: true, sceneEpoch: 2);
            TestContext.WriteLine("E0 lifetime generationsMax=2 thirdDenied=True signalFailureRetained=True actualRemoval=True recoveredEpoch=2");
        }
        finally { lock (AdmissionGate) { _running = false; } }
    }

    private sealed class LifetimeFaultState
    {
        internal bool HoldCompletion = true;
        internal bool FailSignal;
        internal bool Sentinel;
    }

    // Test-only custody for two resource generations. The existing owner remains
    // the sole source of native allocation, queue, fence and removal observations.
    private sealed class MetadataSlots(GpuDevice owner, uint epoch, D3D12_RESOURCE_DESC description)
    {
        private readonly nint[] _resources = new nint[2];
        private readonly uint[] _generations = new uint[2];
        private readonly D3D12_RESOURCE_STATES[] _states = new D3D12_RESOURCE_STATES[2];
        private uint _lastGeneration;
        internal int Count => (_resources[0] != 0 ? 1 : 0) + (_resources[1] != 0 ? 1 : 0);

        internal void Create(uint targetEpoch, uint generation)
        {
            if (targetEpoch != epoch || epoch == 0 || generation == 0 || _lastGeneration == uint.MaxValue ||
                generation != _lastGeneration + 1 || owner.IsRemoved || owner.ReadObservedCustody() != D3D12CustodyStatus.None)
                throw new InvalidOperationException("E0 generation admission is stale, exhausted or closed by custody.");
            var slot = _resources[0] == 0 ? 0 : _resources[1] == 0 ? 1 : -1;
            if (slot < 0) throw new InvalidOperationException("E0 already owns two resource generations.");
            var resource = CreateResource(owner.Device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _resources[slot] = (nint)resource;
            _generations[slot] = generation;
            _states[slot] = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST;
            _lastGeneration = generation;
            owner.ObserveResource(resource, D3D12ResourceOwner.Terrain);
        }

        private int Find(uint targetEpoch, uint generation)
        {
            if (targetEpoch != epoch || generation == 0)
                throw new InvalidOperationException("E0 resource identity belongs to another epoch.");
            for (var slot = 0; slot < 2; slot++)
                if (_resources[slot] != 0 && _generations[slot] == generation) return slot;
            throw new InvalidOperationException("E0 resource generation is absent.");
        }

        internal ID3D12Resource* Bind(uint targetEpoch, uint generation)
        {
            if (!owner.IsIdle || owner.IsRemoved || owner.ReadObservedCustody() != D3D12CustodyStatus.None)
                throw new InvalidOperationException("E0 cannot install a generation before owner retirement.");
            return (ID3D12Resource*)_resources[Find(targetEpoch, generation)];
        }

        internal D3D12_RESOURCE_STATES State(uint generation) => _states[Find(epoch, generation)];
        internal void RecordedState(uint generation, D3D12_RESOURCE_STATES state) => _states[Find(epoch, generation)] = state;

        internal void ReleaseGeneration(uint generation)
        {
            if (!owner.IsRemoved && !owner.IsIdle)
                throw new InvalidOperationException("E0 metadata remains owned by an unretired submission.");
            var slot = Find(epoch, generation);
            owner.ReleaseObservedResource((ID3D12Resource*)_resources[slot]);
            _resources[slot] = 0;
            _generations[slot] = 0;
        }

        internal void ReleaseAll()
        {
            if (!owner.IsRemoved && !owner.IsIdle)
                throw new InvalidOperationException("E0 metadata cleanup requires actual retirement or removal.");
            for (var slot = 0; slot < 2; slot++)
                if (_resources[slot] != 0) ReleaseGeneration(_generations[slot]);
        }
    }

    private static void RunLifetimeFault(Action<string> writeEvidence)
    {
        const int signalError = unchecked((int)0x80004005);
        var state = new LifetimeFaultState();
        var hooks = new GpuRetirementTestHooks(
            SignalFailure: (_, _) =>
            {
                if (!state.FailSignal) return null;
                state.Sentinel = true;
                return signalError;
            },
            CompletedValue: (_, actual) => state.Sentinel ? ulong.MaxValue : state.HoldCompletion ? 0 : actual);
        var ledger = new ResourceDiagnostics();
        var owner = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            retirementHooks: hooks, resourceDiagnostics: ledger, skyLookupPrototype: false,
            skyLookupResourceReuse: false, twilightPreview: false, skySolarTable: false,
            fuseTerrainSky: false, skyAtlasPrefilter: false, flatFusedSky: false,
            skyFallbackAtlas: false, parallelSkyChart: false, opticalPreview: false);
        ID3D12Resource* upload = null;
        ID3D12Resource* readback = null;
        ID3D12CommandAllocator* allocator = null;
        ID3D12GraphicsCommandList* commands = null;
        AutoResetEvent? wake = null;
        MetadataSlots? slots = null;
        try
        {
            Assert.IsTrue(owner.DebugLayerEnabled);
            Assert.IsTrue(owner.DredEnabled);
            Assert.IsTrue(owner.Adapter.IsSoftware, "Intentional removal is confined to the WARP device.");
            writeEvidence($"E0 adapter {owner.Adapter}, DebugLayer={owner.DebugLayerEnabled}, DRED={owner.DredEnabled}, window={Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")}");
            var support = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0 };
            Check(owner.Device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &support,
                (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)), "E0 lifetime shader capability");
            Assert.IsGreaterThanOrEqualTo((uint)D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0, (uint)support.HighestShaderModel);
            var description = Buffer(PersistentFixture.ByteCount);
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
            var aligned = owner.Device->GetResourceAllocationInfo(0, 1, &description).SizeInBytes;
            // Two metadata generations, upload and readback are all reserved up front.
            var reserved = checked(baselineBytes + 4 * aligned);
            if (aligned == 0 || aligned > 2 * 1024 * 1024 || reserved > NativeLimit)
                throw new InvalidOperationException("E0 lifetime committed resource reservation exceeds its quota.");
            slots = new(owner, 1, description);
            upload = CreateResource(owner.Device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, description,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            readback = CreateResource(owner.Device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, description,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            Check(owner.Device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                __uuidof<ID3D12CommandAllocator>(), (void**)&allocator), "E0 lifetime allocator");
            Check(owner.Device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, allocator,
                null, __uuidof<ID3D12GraphicsCommandList>(), (void**)&commands), "E0 lifetime command list");
            wake = new AutoResetEvent(false);
            var fixture = new PersistentFixture(1);
            slots.Create(1, 1);
            Check(SubmitLifetimeCopy(owner, slots, allocator, commands, upload, readback, fixture.Initial, 1, first: true), "E0 first lifetime signal");
            Assert.IsTrue(owner.WakeOnQueueRetirement(wake));
            Assert.IsFalse(owner.IsIdle, "The observer must retain the real submission's custody.");
            slots.Create(1, 2);
            Assert.ThrowsExactly<InvalidOperationException>(() => slots.Create(1, 3));
            Assert.ThrowsExactly<InvalidOperationException>(() => { _ = slots.Bind(1, 2); });
            Assert.ThrowsExactly<InvalidOperationException>(() => slots.ReleaseGeneration(1));
            Assert.AreEqual(2, slots.Count);
            AssertMetadataLive(ledger, 3);
            state.HoldCompletion = false;
            AwaitLifetimeIdle(owner, wake);
            AssertLifetimeReadback(owner, readback, fixture.Initial);
            slots.ReleaseGeneration(1);
            Assert.AreEqual(1, slots.Count);
            AssertMetadataLive(ledger, 2);
            Assert.ThrowsExactly<InvalidOperationException>(() => slots.Create(2, 3));
            Check(SubmitLifetimeCopy(owner, slots, allocator, commands, upload, readback, fixture.Revised, 2, first: false), "E0 replacement lifetime signal");
            Assert.IsTrue(owner.WakeOnQueueRetirement(wake));
            AwaitLifetimeIdle(owner, wake);
            AssertLifetimeReadback(owner, readback, fixture.Revised);
            slots.Create(1, 3);
            state.FailSignal = true;
            Assert.AreEqual(signalError, SubmitLifetimeCopy(owner, slots, allocator, commands, upload, readback,
                fixture.Revised, 2, first: false).Value);
            Assert.IsFalse(owner.IsIdle);
            Assert.IsFalse(owner.IsRemoved, "A synthetic fence sentinel is not confirmed native removal.");
            Assert.IsTrue(owner.ReadObservedCustody().HasFlag(D3D12CustodyStatus.UnassignedSubmission));
            Assert.IsTrue(owner.ReadObservedCustody().HasFlag(D3D12CustodyStatus.FenceSentinelObserved));
            Assert.ThrowsExactly<InvalidOperationException>(() => slots.Create(1, 4));
            Assert.ThrowsExactly<InvalidOperationException>(() => slots.ReleaseGeneration(2));
            Assert.ThrowsExactly<InvalidOperationException>(() => slots.ReleaseAll());
            Assert.ThrowsExactly<InvalidOperationException>(() => { _ = slots.Bind(1, 2); });
            Assert.AreEqual(2, slots.Count);
            AssertMetadataLive(ledger, 3);
            ID3D12Device5* removable = null;
            Check(owner.Device->QueryInterface(__uuidof<ID3D12Device5>(), (void**)&removable), "E0 WARP removal capability");
            try { removable->RemoveDevice(); }
            finally { Release(removable); }
            Assert.IsTrue(owner.IsRemoved, "Only actual native removal can settle this failed signal.");
            var removal = owner.CaptureDred();
            Assert.IsNotNull(removal);
            Assert.IsLessThan(0, removal.Reason);
            writeEvidence($"E0 lifetime actualRemovalReason={removal.Reason} breadcrumbResult={removal.BreadcrumbResult} pageFaultResult={removal.PageFaultResult}");
        }
        finally
        {
            var custody = new Custody(owner, wake, [(nint)commands, (nint)allocator, (nint)readback, (nint)upload],
                slots is null ? null : slots.ReleaseAll);
            if (custody.CanSettle)
            {
                try { custody.Settle(); }
                finally
                {
                    if (owner.FinalDebugSummary is { } summary)
                    {
                        writeEvidence($"E0 lifetime final errors={summary.Errors} corruption={summary.Corruption} discarded={summary.Discarded} liveChildren={summary.LiveChildObjects}");
                        foreach (var detail in summary.Details.Take(8))
                            writeEvidence($"E0 lifetime diagnostic {detail.Id} {detail.Name} {detail.Severity}");
                    }
                }
            }
            else lock (AdmissionGate) { _quarantine = custody; }
        }
    }

    private static HRESULT SubmitLifetimeCopy(GpuDevice owner, MetadataSlots slots, ID3D12CommandAllocator* allocator,
        ID3D12GraphicsCommandList* commands, ID3D12Resource* upload, ID3D12Resource* readback,
        byte[] snapshot, uint generation, bool first)
    {
        var target = slots.Bind(1, generation);
        Assert.HasCount(PersistentFixture.ByteCount, snapshot);
        if (!first)
        {
            Check(allocator->Reset(), "E0 lifetime retired allocator reset");
            Check(commands->Reset(allocator, null), "E0 lifetime retired commands reset");
        }
        var empty = new D3D12_RANGE();
        void* mapped = null;
        Check(upload->Map(0, &empty, &mapped), "E0 lifetime upload map");
        try { snapshot.AsSpan().CopyTo(new Span<byte>(mapped, snapshot.Length)); }
        finally { upload->Unmap(0, null); }
        var before = slots.State(generation);
        if (before != D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST)
            Transition(commands, target, before, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
        commands->CopyBufferRegion(target, 0, upload, 0, (ulong)snapshot.Length);
        Transition(commands, target, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
        commands->CopyBufferRegion(readback, 0, target, 0, (ulong)snapshot.Length);
        Transition(commands, target, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
        slots.RecordedState(generation, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
        Check(commands->Close(), "E0 lifetime command close");
        var fence = owner.BeginQueueWork();
        ID3D12CommandList* list = (ID3D12CommandList*)commands;
        owner.Queue->ExecuteCommandLists(1, &list);
        return owner.SignalQueueWork(fence);
    }

    private static void AwaitLifetimeIdle(GpuDevice owner, AutoResetEvent wake)
    {
        var clock = Stopwatch.StartNew();
        while (!owner.IsIdle && !owner.IsRemoved && clock.Elapsed < TimeSpan.FromSeconds(30)) wake.WaitOne(10);
        if (!owner.IsIdle) throw new InvalidOperationException("E0 lifetime work did not retire.");
    }

    private static void AssertLifetimeReadback(GpuDevice owner, ID3D12Resource* readback, byte[] expected)
    {
        Assert.IsTrue(owner.IsIdle);
        var range = new D3D12_RANGE { End = (nuint)expected.Length };
        void* mapped = null;
        Check(readback->Map(0, &range, &mapped), "E0 lifetime fenced readback");
        try { Assert.IsTrue(new ReadOnlySpan<byte>(mapped, expected.Length).SequenceEqual(expected)); }
        finally { var unwritten = new D3D12_RANGE(); readback->Unmap(0, &unwritten); }
    }

    private static void AssertMetadataLive(ResourceDiagnostics ledger, int expected)
    {
        Assert.IsTrue(ledger.TryRead(out var snapshot));
        Assert.IsFalse(snapshot.LedgerOverflowed || snapshot.LedgerHasUnknownSizes);
        Assert.AreEqual(expected, snapshot.GetBalance(D3D12ResourceOwner.Terrain).Live);
    }
}

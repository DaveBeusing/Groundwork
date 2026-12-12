using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using Groundwork.Rendering.Passes;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed unsafe partial class NativeSceneE0Tests
{
    private const int IndirectSize = 64;
    private const int IndirectSceneStride = 48;
    private const int IndirectSceneBytes = (int)Capacity * IndirectSceneStride;
    private const int IndirectStride = 20;
    private const int IndirectPayload = (int)Capacity * IndirectStride;
    private const int IndirectArgsBytes = IndirectPayload + 64;
    private const int IndirectStatusBytes = 16 + (int)OutputCount * 4;
    private const int FallbackOffset = IndirectSceneBytes;
    private const int CompactOffset = FallbackOffset + IndirectArgsBytes;
    private const int FinalOffset = CompactOffset + IndirectArgsBytes;
    private const int StatusOffset = FinalOffset + IndirectArgsBytes;
    private const int IndirectUploadBytes = StatusOffset + IndirectStatusBytes;
    private const int IndirectGeometryBytes = 56;
    private const int DiagnosticStatusOffset = 2 * IndirectArgsBytes;
    private const int DiagnosticGeometryOffset = DiagnosticStatusOffset + IndirectStatusBytes;
    private const int IndirectDiagnosticBytes = DiagnosticGeometryOffset + IndirectGeometryBytes;

    private sealed record IndirectDebugGroups(bool OwnerIdle, int QueryResult, ulong Stored, ulong Read,
        ulong ReadFailures, ulong NativeDiscarded, bool EnumerationTruncated, bool QueueChanged,
        ulong Warnings, (int Id, D3D12_MESSAGE_SEVERITY Severity, ulong Count, D3D12DebugMessage? Detail)[] Groups);

    // Observe the existing queue without clearing/filtering it or retaining a COM reference into settlement.
    private static IndirectDebugGroups ReadIndirectDebugGroups(GpuDevice owner)
    {
        if (!owner.IsIdle) return new(false, 0, 0, 0, 0, 0, false, false, 0, []);
        ID3D12InfoQueue* queue = null;
        try
        {
            var result = owner.Device->QueryInterface(__uuidof<ID3D12InfoQueue>(), (void**)&queue).Value;
            if (result < 0 || queue == null) return new(true, result < 0 ? result : unchecked((int)0x80004003), 0, 0, 0, 0, false, false, 0, []);
            var stored = queue->GetNumStoredMessagesAllowedByRetrievalFilter();
            var limit = Math.Min(stored, 1024UL);
            var groups = new Dictionary<(int, D3D12_MESSAGE_SEVERITY), (ulong Count, D3D12DebugMessage? Detail)>();
            ulong read = 0, failures = 0, warnings = 0;
            var details = 0;
            nint* buffer = stackalloc nint[8192 / sizeof(nint)];
            var message = (D3D12_MESSAGE*)buffer;
            for (ulong index = 0; index < limit; index++)
            {
                nuint size = 8192;
                if (queue->GetMessage(index, message, &size).Value < 0 || size < (nuint)sizeof(D3D12_MESSAGE) || size > 8192)
                { failures++; continue; }
                read++;
                if (message->Severity == D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING) warnings++;
                var key = ((int)message->ID, message->Severity);
                if (groups.TryGetValue(key, out var existing)) groups[key] = (existing.Count + 1, existing.Detail);
                else
                {
                    // At most 64 representatives, each bounded by the existing validated copier.
                    var detail = details < 64 ? GpuDevice.CopyDebugMessage(message, size) : null;
                    if (details < 64) details++;
                    groups.Add(key, (1, detail));
                }
            }
            return new(true, result, stored, read, failures, queue->GetNumMessagesDiscardedByMessageCountLimit(),
                stored > limit, queue->GetNumStoredMessagesAllowedByRetrievalFilter() != stored, warnings,
                groups.OrderBy(pair => pair.Key.Item1).ThenBy(pair => pair.Key.Item2)
                    .Select(pair => (pair.Key.Item1, pair.Key.Item2, pair.Value.Count, pair.Value.Detail)).ToArray());
        }
        finally { Release((IUnknown*)queue); }
    }

    private static void WriteIndirectDebugGroups(IndirectDebugGroups? groups, D3D12DebugMessages? final, Action<string> evidence)
    {
        if (groups is null) { evidence("E0 indirect diagnostic classification unavailable: reader did not complete."); return; }
        evidence($"E0 indirect pre-settle diagnostics ownerIdle={groups.OwnerIdle} queryHr={groups.QueryResult} stored={groups.Stored} read={groups.Read} readFailures={groups.ReadFailures} nativeDiscarded={groups.NativeDiscarded} enumerationTruncated={groups.EnumerationTruncated} queueChanged={groups.QueueChanged} warnings={groups.Warnings} groups={groups.Groups.Length} representatives={groups.Groups.Count(group => group.Detail is not null)}");
        foreach (var group in groups.Groups)
        {
            var detail = group.Detail;
            evidence($"E0 indirect diagnostic group id={group.Id} name={(D3D12_MESSAGE_ID)group.Id} severity={group.Severity} count={group.Count} representativeAvailable={detail is not null} descriptionUnavailable={detail?.DescriptionUnavailable} descriptionTruncated={detail?.DescriptionTruncated} description={detail?.Description}");
        }
        if (final is not null)
            evidence($"E0 indirect diagnostic comparison preSettleWarnings={groups.Warnings} finalWarnings={final.Warnings} warningCountsEqual={groups.OwnerIdle && groups.QueryResult >= 0 && groups.ReadFailures == 0 && !groups.EnumerationTruncated && !groups.QueueChanged && groups.NativeDiscarded == 0 && groups.Warnings == final.Warnings} finalDetails={final.Details.Count} finalDetailsOmitted={final.DetailsOmitted}; final-only warnings remain unclassified by this pre-settle reader.");
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void WarpIndexedIndirectMatchesCurrentOracleAndSameFrameOverflowFallback()
        => RunIndirectAdmission(warp: true, TestContext.WriteLine);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void HardwareIndexedIndirectMatchesCurrentOracleAndSameFrameOverflowFallback()
        => RunIndirectAdmission(warp: false, TestContext.WriteLine);

    private static void RunIndirectAdmission(bool warp, Action<string> evidence)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")))
            Assert.Inconclusive("Indexed indirect E0 requires its reviewed coordinated native window.");
        lock (AdmissionGate)
        {
            if (_running) throw new InvalidOperationException("E0 already has an active admission.");
            if (_quarantine is { } held)
            {
                if (!held.CanSettle) throw new InvalidOperationException("E0 retains unresolved native custody.");
                _quarantine = null; held.Settle();
            }
            _running = true;
        }
        try { RunIndirectExperiment(warp, evidence); }
        finally { lock (AdmissionGate) { _running = false; } }
    }

    [TestMethod]
    public void IndirectE0RejectsUnsafeRangesAndKeepsSignedBaseVertex()
    {
        CheckIndirectRange(3, 24, 0, 0, 0, 8, IndirectArgsBytes, IndirectStatusBytes);
        CheckIndirectRange(3, 24, -1, 1, 0, 8, IndirectArgsBytes, IndirectStatusBytes);
        foreach (var invalid in new (uint Count, uint Index, int Base, uint Vertex, uint Args, uint Counter, int Bytes, int CounterBytes)[]
        {
            (4,24,0,0,0,8,IndirectArgsBytes,IndirectStatusBytes),
            (3,uint.MaxValue,0,0,0,8,IndirectArgsBytes,IndirectStatusBytes),
            (3,24,-1,0,0,8,IndirectArgsBytes,IndirectStatusBytes),
            (3,24,0,0,2,8,IndirectArgsBytes,IndirectStatusBytes),
            (3,24,0,0,0,2,IndirectArgsBytes,IndirectStatusBytes),
            (3,24,0,0,0,8,16,IndirectStatusBytes),
            (3,24,0,0,0,8,IndirectArgsBytes,3),
        })
            Assert.ThrowsExactly<InvalidOperationException>(() => CheckIndirectRange(invalid.Count, invalid.Index,
                invalid.Base, invalid.Vertex, invalid.Args, invalid.Counter, invalid.Bytes, invalid.CounterBytes));
        Assert.ThrowsExactly<InvalidOperationException>(() => CheckIndirectCapacity(97));
        Assert.ThrowsExactly<InvalidOperationException>(() => CheckIndirectCapacity(uint.MaxValue));
        CheckIndirectCapacity(0); CheckIndirectCapacity(Capacity);
        Assert.AreEqual(0u, IndirectSlot(1)); Assert.AreEqual(95u, IndirectSlot(96));
        Assert.ThrowsExactly<InvalidOperationException>(() => IndirectSlot(0));
        Assert.ThrowsExactly<InvalidOperationException>(() => IndirectSlot(97));
        Assert.ThrowsExactly<InvalidOperationException>(() => IndirectSlot(uint.MaxValue));
        var stale = new IndirectFixture("stale", 1); stale.Word(0, 36, 0);
        Assert.ThrowsExactly<InvalidOperationException>(stale.Validate);
        var unsafeTransform = new IndirectFixture("unsafe", 1); unsafeTransform.Float(0, 0, float.NaN);
        Assert.ThrowsExactly<InvalidOperationException>(unsafeTransform.Validate);
        foreach (var fixture in CreateIndirectFixtures())
        {
            fixture.Validate();
            if (fixture.Name == "all-rejected")
                for (var i = 0; i < (int)fixture.Count; i++) Assert.IsFalse(fixture.Visible(i));
            if (fixture.Name == "conservative-tangent") Assert.IsTrue(fixture.Visible(0), "A tangent conservative sphere remains admitted even when its smaller triangle is raster-clipped.");
            if (fixture.Name == "stale-proof-fail-open") Assert.IsTrue(fixture.Visible(0), "A stale rejection proof cannot hide current geometry.");
            if (fixture.ForceSaturatedCount) { Assert.IsFalse(fixture.Visible(0)); Assert.IsTrue(fixture.Visible(1)); }
        }
        CheckIndirectPortableDeclarations();
    }

    private static void CheckIndirectCapacity(uint count)
    {
        if (count > Capacity) throw new InvalidOperationException("Indirect E0 capacity exceeded before allocation.");
    }

    private static uint IndirectSlot(uint logicalIdentity)
    {
        if (logicalIdentity is 0 or > Capacity) throw new InvalidOperationException("E0 IA scene identity outside its fixed slot map.");
        return logicalIdentity - 1;
    }

    private static void CheckIndirectRange(uint count, uint firstIndex, int baseVertex, uint firstVertex,
        uint argsOffset, uint countOffset, int argsBytes, int countBytes)
    {
        var minimumVertex = (long)firstVertex + baseVertex;
        if (count != 3 || firstIndex != 24 || minimumVertex < 0 || minimumVertex + 2 >= 3 ||
            argsBytes < 0 || countBytes < 0 || argsOffset % 4 != 0 || countOffset % 4 != 0 ||
            argsOffset > argsBytes || (ulong)Capacity * IndirectStride > (ulong)argsBytes - argsOffset ||
            countOffset > countBytes || 4UL > (ulong)countBytes - countOffset)
            throw new InvalidOperationException("Unsafe indexed argument or mesh-local vertex/shared-index range.");
    }

    private static void CheckIndirectPortableDeclarations()
    {
        RenderSubresourceRange whole = new(0, 1);
        RenderResourceDescriptor Resource(ulong slot, int bytes) => new(new(slot, 1), new(slot), RenderResourceOrigin.Produced,
            RenderResourceFormat.Buffer, new(RenderExtentClass.Buffer, bytes, 1), 1, 1,
            RenderResourceUsage.CopyDestination | RenderResourceUsage.UnorderedAccess | RenderResourceUsage.IndirectArguments, RenderResourceAdmission.Required, []);
        var compactArgs = Resource(1, IndirectArgsBytes); var args = Resource(2, IndirectArgsBytes); var count = Resource(3, IndirectStatusBytes);
        RenderPassOutput Output(RenderResourceDescriptor resource, bool initialize) => new(resource.Id, whole,
            initialize ? RenderResourceState.CopyDestination : RenderResourceState.UnorderedAccess, initialize ? RenderLoadAction.Discard : RenderLoadAction.Load,
            RenderStoreAction.Store, initialize ? RenderWriteCoverage.Complete : RenderWriteCoverage.Partial);
        RenderComputeDispatch dispatch = new(new(2, 1, 1), new(64, 1, 1), new(Capacity, 1, 1));
        RenderPassDescriptor initialize = new(new(1), [], [], [Output(compactArgs, true), Output(args, true), Output(count, true)]);
        RenderPassDescriptor compact = new(new(2), [initialize.Id], [], [Output(compactArgs, false), Output(count, false)]) { Dispatch = dispatch };
        RenderPassDescriptor select = new(new(3), [compact.Id], [new(compactArgs.Id, whole, RenderResourceState.UnorderedAccess)], [Output(args, false), Output(count, false)]) { Dispatch = dispatch };
        RenderPassDescriptor draw = new(new(4), [select.Id], [new(args.Id, whole, RenderResourceState.IndirectArguments), new(count.Id, whole, RenderResourceState.IndirectArguments)], [])
        { IndexedIndirect = new(args.Id, 0, IndirectStride, Capacity, count.Id, 8) };
        RenderPlanDescriptor descriptor = new([compactArgs, args, count], [initialize, compact, select, draw]);
        var capabilities = RenderPlanCapabilities.UnorderedAccess | RenderPlanCapabilities.ComputeDispatch | RenderPlanCapabilities.IndexedIndirect;
        Assert.IsTrue(RenderPlanValidator.TryValidate(descriptor, capabilities, out var validated, out var failure), failure.ToString());
        Assert.IsNotNull(validated); Assert.IsNotEmpty(validated.UavOrderingRequirements);
        Assert.IsFalse(RenderPlanValidator.TryValidate(descriptor, RenderPlanCapabilities.None, out _, out _));
    }

    // Auxiliary immutable transform/bounds/proof records for this test only.
    // This 48-byte input does not replace the persistent Shared GPU Scene ABI 1.
    private sealed class IndirectFixture
    {
        internal readonly byte[] Bytes = new byte[IndirectSceneBytes];
        internal readonly ulong[] StableKeys = new ulong[Capacity];
        internal readonly string Name;
        internal readonly uint Count;
        internal readonly uint Revision;
        internal uint CompactCapacity = Capacity;
        internal float CameraX;
        internal bool ReuseScene;
        internal bool ForceSaturatedCount;
        internal IndirectFixture(string name, uint count, uint revision = 1)
        {
            CheckIndirectCapacity(count); Name = name; Count = count; Revision = revision;
            for (var i = 0; i < (int)Capacity; i++)
            {
                StableKeys[i] = 1000UL + (uint)i;
                var x = ((i % 12 * 5 + 2) + .5f) / 32 - 1;
                var y = 1 - ((i / 12 * 7 + 3) + .5f) / 32;
                Float(i, 0, x); Float(i, 4, y); Float(i, 8, .5f);
                Float(i, 16, x); Float(i, 20, y); Float(i, 24, .5f); Float(i, 28, .06f);
                Word(i, 32, (uint)i + 1); Word(i, 36, 1); Word(i, 40, revision);
            }
        }
        internal void Word(int slot, int field, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Bytes.AsSpan(slot * IndirectSceneStride + field, 4), value);
        internal uint Word(int slot, int field) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(slot * IndirectSceneStride + field, 4));
        internal void Float(int slot, int field, float value) => Word(slot, field, BitConverter.SingleToUInt32Bits(value));
        internal float Float(int slot, int field) => BitConverter.UInt32BitsToSingle(Word(slot, field));
        internal bool Visible(int slot)
        {
            var x = Float(slot, 16) - CameraX; var y = Float(slot, 20); var z = Float(slot, 24); var radius = Float(slot, 28);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(radius) || radius < 0) return true;
            if (Word(slot, 32) != (uint)slot + 1 || Word(slot, 36) != 1 || Word(slot, 40) != Revision) return true;
            return (Word(slot, 44) & 1) == 0 && MathF.Abs(x) <= 1 + radius && MathF.Abs(y) <= 1 + radius && z >= -radius && z <= 1 + radius;
        }
        internal void Validate()
        {
            CheckIndirectCapacity(Count);
            if (Revision == 0 || CompactCapacity > Capacity) throw new InvalidOperationException("Indirect E0 revision/capacity invalid.");
            for (var i = 0; i < (int)Count; i++)
                if (StableKeys[i] != 1000UL + (uint)i || Word(i, 32) != (uint)i + 1 || Word(i, 36) != 1 ||
                    !float.IsFinite(Float(i, 0)) || !float.IsFinite(Float(i, 4)) || !float.IsFinite(Float(i, 8)))
                    throw new InvalidOperationException("Indirect E0 identity or transform invalid.");
        }
    }

    private static IndirectFixture[] CreateIndirectFixtures()
    {
        var rejected = new IndirectFixture("current-revision-rejection", Capacity);
        for (var i = 0; i < (int)Capacity; i++)
        {
            if (i % 4 == 0) rejected.Word(i, 44, 1);
            if (i % 4 == 1) { rejected.Float(i, 0, 4); rejected.Float(i, 16, 4); }
        }
        var revision = new IndirectFixture("revision-2", Capacity, 2);
        for (var i = 0; i < (int)Capacity; i++) if (i % 3 == 0) revision.Word(i, 44, 1);
        var camera = new IndirectFixture("camera-root-only", Capacity, 2) { CameraX = 2f / 64, ReuseScene = true };
        revision.Bytes.CopyTo(camera.Bytes, 0);
        var uncertain = new IndirectFixture("uncertain-fail-open", Capacity); uncertain.Float(0, 16, float.NaN);
        var overflow = new IndirectFixture("same-frame-overflow", Capacity) { CompactCapacity = 2 };
        for (var i = 0; i < (int)Capacity; i++) if (i % 5 == 0) overflow.Word(i, 44, 1);
        var saturated = new IndirectFixture("saturated-count-fallback", Capacity) { ForceSaturatedCount = true };
        for (var i = 0; i < (int)Capacity; i++) if (i % 5 == 0) saturated.Word(i, 44, 1);
        var outside = new IndirectFixture("all-rejected", Capacity);
        for (var i = 0; i < (int)Capacity; i++) outside.Word(i, 44, 1);
        var tangent = new IndirectFixture("conservative-tangent", Capacity);
        tangent.Float(0, 0, 1.06f); tangent.Float(0, 16, 1.06f);
        var staleProof = new IndirectFixture("stale-proof-fail-open", Capacity);
        staleProof.Word(0, 40, 0); staleProof.Word(0, 44, 1);
        return [new("empty", 0), new("single", 1), new("capacity", Capacity), rejected, revision, camera, uncertain, overflow, saturated, outside, tangent, staleProof];
    }

    private static void RunIndirectExperiment(bool warp, Action<string> evidence)
    {
        var hostClock = Stopwatch.StartNew();
        CheckIndirectPortableDeclarations();
        var triangle = RenderMesh.Create([new(-.04f, -.04f, 0), new(.04f, -.04f, 0), new(0, .04f, 0)], [0, 1, 2]);
        var ledger = new ResourceDiagnostics();
        var owner = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new RenderMeshRegion([new(triangle, Vector3.Zero)]), resourceDiagnostics: ledger,
            skyLookupPrototype: false, skyLookupResourceReuse: false, twilightPreview: false, skySolarTable: false,
            fuseTerrainSky: false, skyAtlasPrefilter: false, flatFusedSky: false, skyFallbackAtlas: false, parallelSkyChart: false, opticalPreview: false);
        var context = new IndirectContext(owner, triangle, hostClock, evidence);
        try
        {
            Assert.IsTrue(owner.DebugLayerEnabled && owner.DredEnabled);
            Assert.AreEqual(warp, owner.Adapter.IsSoftware);
            if (!warp) Assert.IsFalse(string.IsNullOrWhiteSpace(owner.Adapter.DriverVersion));
            evidence($"E0 adapter {owner.Adapter}, DebugLayer={owner.DebugLayerEnabled}, DRED={owner.DredEnabled}, window={Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")}, experiment=indexed-indirect");
            context.Initialize(ledger);
            var submissions = 0;
            foreach (var fixture in CreateIndirectFixtures())
            {
                fixture.Validate();
                byte[]? expected = null;
                var previousSceneCopies = context.SceneCopies;
                for (var control = 0; control < 4; control++)
                {
                    var image = context.RecordAndRead(fixture, control);
                    CheckIndirectPixels(image, fixture);
                    if (expected is null) expected = image;
                    else CollectionAssert.AreEqual(expected, image, fixture.Name + " control " + control);
                    submissions++;
                }
                Assert.AreEqual(fixture.ReuseScene ? 0 : 1, context.SceneCopies - previousSceneCopies);
                evidence($"E0 indirect case={fixture.Name} controls=A/B/C0/C count={fixture.Count} revision={fixture.Revision} sceneCopies={context.SceneCopies - previousSceneCopies} effectiveCapacity={fixture.CompactCapacity}");
            }
            evidence($"E0 indirect submissions={submissions} sceneCopies={context.SceneCopies} stride=20 capacity=96 fallback=same-frame-current-oracle");
        }
        finally { context.Dispose(); }
    }

    // Test-local native children. Submission and retirement remain exclusively on Owner.
    private sealed class IndirectContext(GpuDevice owner, RenderMesh triangle, Stopwatch hostClock, Action<string> evidence) : IDisposable
    {
        internal readonly List<nint> Native = [];
        private readonly Dictionary<nint, D3D12_RESOURCE_STATES> _states = [];
        internal AutoResetEvent? Wake;
        internal int SceneCopies;
        private bool _disposed;
        private byte[]? _lastSceneBytes;
        private ID3D12Resource* _upload;
        private ID3D12Resource* _scene;
        private ID3D12Resource* _compact;
        private ID3D12Resource* _arguments;
        private ID3D12Resource* _status;
        private ID3D12Resource* _color;
        private ID3D12Resource* _depth;
        private ID3D12Resource* _pixels;
        private ID3D12Resource* _diagnostics;
        private ID3D12Resource* _geometry;
        private ID3D12RootSignature* _computeRoot;
        private ID3D12RootSignature* _graphicsRoot;
        private ID3D12PipelineState* _computePipeline;
        private ID3D12PipelineState* _graphicsPipeline;
        private ID3D12CommandSignature* _signature;
        private ID3D12CommandAllocator* _allocator;
        private ID3D12GraphicsCommandList* _commands;
        private D3D12_CPU_DESCRIPTOR_HANDLE _rtv, _dsv;
        private D3D12_PLACED_SUBRESOURCE_FOOTPRINT _colorFootprint, _depthFootprint;
        private ulong _pixelBytes;
        private D3D12_VERTEX_BUFFER_VIEW _vertices;
        private D3D12_INDEX_BUFFER_VIEW _indices;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Native.Reverse();
            var custody = new Custody(owner, Wake, Native.ToArray());
            if (!custody.CanSettle) { lock (AdmissionGate) { _quarantine = custody; } return; }
            // Diagnostic failures must still pass through the unchanged settlement gate.
            IndirectDebugGroups? debugGroups = null;
            try { debugGroups = ReadIndirectDebugGroups(owner); }
            finally
            {
                // Shared E0 settlement asserts errors/corruption/discard/live children after disposal.
                try { custody.Settle(); }
                finally
                {
                    if (owner.FinalDebugSummary is { } summary)
                        evidence($"E0 indirect final warnings={summary.Warnings} errors={summary.Errors} corruption={summary.Corruption} discarded={summary.Discarded} liveChildren={summary.LiveChildObjects} elapsedMs={hostClock.Elapsed.TotalMilliseconds}");
                    WriteIndirectDebugGroups(debugGroups, owner.FinalDebugSummary, evidence);
                }
            }
            if (hostClock.Elapsed >= TimeSpan.FromMinutes(10)) throw new InvalidOperationException("E0 indirect host deadline exceeded.");
        }

        private void RequireWorkBudget()
        {
            // Keep a full 30-second retirement allowance and 30 seconds for settlement.
            if (hostClock.Elapsed >= TimeSpan.FromMinutes(9)) throw new InvalidOperationException("E0 indirect admission stopped before host/cleanup reserve expires.");
        }

        private ID3D12Resource* Resource(D3D12_RESOURCE_DESC description, D3D12_HEAP_TYPE heap, D3D12_RESOURCE_STATES state)
        {
            var resource = CreateResource(owner.Device, heap, description, state);
            Native.Add((nint)resource); _states.Add((nint)resource, state); return resource;
        }
        private ID3D12DescriptorHeap* Heap(D3D12_DESCRIPTOR_HEAP_TYPE type)
        {
            var description = new D3D12_DESCRIPTOR_HEAP_DESC { Type = type, NumDescriptors = 1 };
            ID3D12DescriptorHeap* heap = null;
            Check(owner.Device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "E0 indirect descriptor heap");
            Native.Add((nint)heap); return heap;
        }
        private void Change(ID3D12Resource* resource, D3D12_RESOURCE_STATES next)
        {
            var before = _states[(nint)resource];
            if (before == next) return;
            Transition(_commands, resource, before, next); _states[(nint)resource] = next;
        }
        internal void Initialize(ResourceDiagnostics ledger)
        {
            RequireWorkBudget();
            var device = owner.Device;
            var support = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0 };
            Check(device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &support, (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)), "E0 indirect shader capability");
            Assert.IsGreaterThanOrEqualTo((uint)D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0, (uint)support.HighestShaderModel);
            Assert.IsNotNull(owner.ActiveMeshGeometry);
            Assert.AreEqual(IndirectGeometryBytes, owner.ActiveMeshGeometry.PackedBytes);
            _geometry = owner.ActiveMeshGeometry.Resource;
            CheckIndirectRange(3, 24, 0, 0, 0, 8, IndirectArgsBytes, IndirectStatusBytes);
            _vertices = new() { BufferLocation = _geometry->GetGPUVirtualAddress(), SizeInBytes = 48, StrideInBytes = 16 };
            _indices = new() { BufferLocation = _geometry->GetGPUVirtualAddress(), SizeInBytes = IndirectGeometryBytes, Format = DXGI_FORMAT.DXGI_FORMAT_R16_UINT };
            var color = Texture(IndirectSize, IndirectSize, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
            var depth = Texture(IndirectSize, IndirectSize, DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT cf, df; ulong colorBytes, depthBytes;
            device->GetCopyableFootprints(&color, 0, 1, 0, &cf, null, null, &colorBytes);
            var depthOffset = (colorBytes + 511) & ~511UL;
            device->GetCopyableFootprints(&depth, 0, 1, depthOffset, &df, null, null, &depthBytes);
            _colorFootprint = cf; _depthFootprint = df; _pixelBytes = depthOffset + depthBytes;
            var descriptions = new[] { Buffer(IndirectUploadBytes), Buffer(IndirectSceneBytes), Buffer(IndirectArgsBytes), Buffer(IndirectArgsBytes), Buffer(IndirectStatusBytes),
                color, depth, Buffer(_pixelBytes), Buffer(IndirectDiagnosticBytes) };
            descriptions[2].Flags = descriptions[3].Flags = descriptions[4].Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            Assert.IsTrue(ledger.TryRead(out var baseline));
            Assert.IsFalse(baseline.LedgerOverflowed || baseline.LedgerHasUnknownSizes);
            ulong reserved = 0;
            foreach (var kind in Enum.GetValues<D3D12ResourceOwner>()) { var balance = baseline.GetBalance(kind); reserved = checked(reserved + balance.LiveBytes + balance.RetainedBytes); }
            foreach (var value in descriptions) { var description = value; reserved = checked(reserved + device->GetResourceAllocationInfo(0, 1, &description).SizeInBytes); }
            // Dedicated one-entry RTV/DSV heaps are reserved conservatively at heap placement granularity.
            reserved = checked(reserved + 2 * 64UL * 1024);
            if (reserved > NativeLimit || IndirectUploadBytes + _pixelBytes > NativeLimit)
                throw new InvalidOperationException("E0 indirect aligned native/staging quota exceeded before allocation.");
            _upload = Resource(descriptions[0], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            _scene = Resource(descriptions[1], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _compact = Resource(descriptions[2], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _arguments = Resource(descriptions[3], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _status = Resource(descriptions[4], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _color = Resource(descriptions[5], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
            _depth = Resource(descriptions[6], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
            _pixels = Resource(descriptions[7], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _diagnostics = Resource(descriptions[8], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            var rtv = Heap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV); _rtv = rtv->GetCPUDescriptorHandleForHeapStart();
            var dsv = Heap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV); _dsv = dsv->GetCPUDescriptorHandleForHeapStart();
            device->CreateRenderTargetView(_color, null, _rtv); device->CreateDepthStencilView(_depth, null, _dsv);
            _computeRoot = CreateIndirectRoot(device, true); Native.Add((nint)_computeRoot);
            _graphicsRoot = CreateIndirectRoot(device, false); Native.Add((nint)_graphicsRoot);
            ID3DBlob* compute = null; ID3DBlob* vs = null; ID3DBlob* ps = null;
            try
            {
                compute = CompileIndirect(IndirectComputeSource, "main", "cs_5_1");
                vs = CompileIndirect(IndirectGraphicsSource, "vsMain", "vs_5_1"); ps = CompileIndirect(IndirectGraphicsSource, "psMain", "ps_5_1");
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC { pRootSignature = _computeRoot, CS = new() { pShaderBytecode = compute->GetBufferPointer(), BytecodeLength = compute->GetBufferSize() } };
                ID3D12PipelineState* pipeline = null;
                Check(device->CreateComputePipelineState(&description, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "E0 indirect compute pipeline");
                _computePipeline = pipeline; Native.Add((nint)pipeline);
                _graphicsPipeline = CreateIndirectGraphicsPipeline(device, _graphicsRoot, vs, ps); Native.Add((nint)_graphicsPipeline);
            }
            finally { Release(ps); Release(vs); Release(compute); }
            D3D12_INDIRECT_ARGUMENT_DESC argument = new() { Type = D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DRAW_INDEXED };
            var signatureDescription = new D3D12_COMMAND_SIGNATURE_DESC { ByteStride = IndirectStride, NumArgumentDescs = 1, pArgumentDescs = &argument };
            ID3D12CommandSignature* signature = null;
            Check(device->CreateCommandSignature(&signatureDescription, null, __uuidof<ID3D12CommandSignature>(), (void**)&signature), "E0 indexed command signature capability");
            _signature = signature; Native.Add((nint)signature);
            ID3D12CommandAllocator* allocator = null;
            Check(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, __uuidof<ID3D12CommandAllocator>(), (void**)&allocator), "E0 indirect allocator");
            _allocator = allocator; Native.Add((nint)allocator);
            ID3D12GraphicsCommandList* commands = null;
            Check(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, allocator, null, __uuidof<ID3D12GraphicsCommandList>(), (void**)&commands), "E0 indirect commands");
            _commands = commands; Native.Add((nint)commands); Check(commands->Close(), "E0 initial indirect close");
            Wake = new AutoResetEvent(false);
        }

        internal byte[] RecordAndRead(IndirectFixture fixture, int control)
        {
            RequireWorkBudget();
            Assert.IsTrue(owner.IsIdle);
            Check(_allocator->Reset(), "E0 retired indirect allocator reset"); Check(_commands->Reset(_allocator, null), "E0 retired indirect command reset");
            FillIndirectUpload(_upload, fixture);
            if (fixture.ReuseScene && (_lastSceneBytes is null || !_lastSceneBytes.AsSpan().SequenceEqual(fixture.Bytes)))
                throw new InvalidOperationException("Camera-only fixture changed its supposedly persistent scene bytes.");
            if (control == 0 && !fixture.ReuseScene)
            {
                Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                _commands->CopyBufferRegion(_scene, 0, _upload, 0, IndirectSceneBytes); SceneCopies++;
                _lastSceneBytes = (byte[])fixture.Bytes.Clone();
            }
            Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE | D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_VERTEX_AND_CONSTANT_BUFFER);
            Change(_compact, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST); Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _commands->CopyBufferRegion(_compact, 0, _upload, CompactOffset, IndirectArgsBytes);
            _commands->CopyBufferRegion(_arguments, 0, _upload, (ulong)(control == 2 ? FallbackOffset : FinalOffset), IndirectArgsBytes);
            _commands->CopyBufferRegion(_status, 0, _upload, StatusOffset, IndirectStatusBytes);
            if (control is 1 or 3)
            {
                Change(_compact, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS); Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
                _commands->SetPipelineState(_computePipeline); _commands->SetComputeRootSignature(_computeRoot);
                _commands->SetComputeRootShaderResourceView(0, _scene->GetGPUVirtualAddress());
                _commands->SetComputeRootUnorderedAccessView(1, _compact->GetGPUVirtualAddress()); _commands->SetComputeRootUnorderedAccessView(2, _arguments->GetGPUVirtualAddress());
                _commands->SetComputeRootUnorderedAccessView(3, _status->GetGPUVirtualAddress()); _commands->SetComputeRootShaderResourceView(4, _upload->GetGPUVirtualAddress() + FallbackOffset);
                uint* constants = stackalloc uint[5] { fixture.CompactCapacity, fixture.Count, fixture.Revision, 0, BitConverter.SingleToUInt32Bits(fixture.CameraX) };
                _commands->SetComputeRoot32BitConstants(5, 5, constants, 0); _commands->Dispatch(2, 1, 1);
                IndirectUavBarrier(_commands, _compact); IndirectUavBarrier(_commands, _status);
                if (fixture.ForceSaturatedCount)
                {
                    constants[3] = 2; _commands->SetComputeRoot32BitConstants(5, 5, constants, 0); _commands->Dispatch(2, 1, 1);
                    IndirectUavBarrier(_commands, _status);
                }
                constants[3] = 1; _commands->SetComputeRoot32BitConstants(5, 5, constants, 0); _commands->Dispatch(2, 1, 1);
                IndirectUavBarrier(_commands, _arguments); IndirectUavBarrier(_commands, _status);
            }
            Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT);
            Change(_color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET); Change(_depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
            float* clear = stackalloc float[4] { 0, 0, 0, 1 };
            _commands->ClearRenderTargetView(_rtv, clear, 0, null); _commands->ClearDepthStencilView(_dsv, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH, 1, 0, 0, null);
            var rtv = _rtv; var dsv = _dsv; _commands->OMSetRenderTargets(1, &rtv, false, &dsv);
            var viewport = new D3D12_VIEWPORT { Width = IndirectSize, Height = IndirectSize, MinDepth = 0, MaxDepth = 1 };
            RECT scissor = new() { right = IndirectSize, bottom = IndirectSize };
            _commands->RSSetViewports(1, &viewport); _commands->RSSetScissorRects(1, &scissor);
            _commands->SetPipelineState(_graphicsPipeline); _commands->SetGraphicsRootSignature(_graphicsRoot);
            _commands->SetGraphicsRootShaderResourceView(0, _scene->GetGPUVirtualAddress()); _commands->SetGraphicsRoot32BitConstant(1, BitConverter.SingleToUInt32Bits(fixture.CameraX), 0);
            _commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            D3D12_VERTEX_BUFFER_VIEW* vertices = stackalloc D3D12_VERTEX_BUFFER_VIEW[2]
            {
                _vertices,
                new() { BufferLocation = _scene->GetGPUVirtualAddress(), SizeInBytes = IndirectSceneBytes, StrideInBytes = IndirectSceneStride },
            };
            var indices = _indices; _commands->IASetVertexBuffers(0, 2, vertices); _commands->IASetIndexBuffer(&indices);
            if (control is 0 or 1)
            {
                for (uint i = 0; i < fixture.Count; i++) if (fixture.Visible((int)i)) _commands->DrawIndexedInstanced(3, 1, 24, 0, i);
            }
            else _commands->ExecuteIndirect(_signature, Capacity, _arguments, 0, _status, 8);
            Change(_color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            IndirectCopyTexture(_commands, _color, _pixels, _colorFootprint); IndirectCopyTexture(_commands, _depth, _pixels, _depthFootprint);
            Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            Change(_compact, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            _commands->CopyBufferRegion(_diagnostics, 0, _arguments, 0, IndirectArgsBytes);
            _commands->CopyBufferRegion(_diagnostics, IndirectArgsBytes, _compact, 0, IndirectArgsBytes);
            _commands->CopyBufferRegion(_diagnostics, DiagnosticStatusOffset, _status, 0, IndirectStatusBytes);
            _commands->CopyBufferRegion(_diagnostics, DiagnosticGeometryOffset, _geometry, 0, IndirectGeometryBytes);
            Check(_commands->Close(), "E0 indirect close");
            RequireWorkBudget();
            var fence = owner.BeginQueueWork(); ID3D12CommandList* list = (ID3D12CommandList*)_commands;
            owner.Queue->ExecuteCommandLists(1, &list); Check(owner.SignalQueueWork(fence), "E0 indirect existing fence signal");
            Assert.IsNotNull(Wake); Assert.IsTrue(owner.WakeOnQueueRetirement(Wake));
            var clock = Stopwatch.StartNew();
            var available = TimeSpan.FromMinutes(10) - hostClock.Elapsed - TimeSpan.FromSeconds(30);
            var waitLimit = available < TimeSpan.FromSeconds(30) ? available : TimeSpan.FromSeconds(30);
            while (!owner.IsIdle && !owner.IsRemoved && clock.Elapsed < waitLimit) Wake.WaitOne(10);
            if (!owner.IsIdle) throw new InvalidOperationException("E0 indirect did not retire; retain native children and wake.");
            CheckIndirectDiagnostics(_diagnostics, fixture, control, triangle);
            return ReadIndirectPixels(_pixels, _pixelBytes, _colorFootprint, _depthFootprint);
        }
    }

    private static void FillIndirectUpload(ID3D12Resource* upload, IndirectFixture fixture)
    {
        void* mapped = null; var empty = new D3D12_RANGE(); Check(upload->Map(0, &empty, &mapped), "E0 indirect upload map");
        try
        {
            var bytes = new Span<byte>(mapped, IndirectUploadBytes); bytes.Clear(); fixture.Bytes.CopyTo(bytes);
            for (var i = 0; i < (int)Capacity; i++)
            {
                var offset = FallbackOffset + i * IndirectStride;
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(offset, 4), 3);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(offset + 4, 4), i < fixture.Count && fixture.Visible(i) ? 1u : 0u);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(offset + 8, 4), 24);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(offset + 16, 4), (uint)i);
            }
            for (var offset = IndirectPayload; offset < IndirectArgsBytes; offset += 4)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(FallbackOffset + offset, 4), Sentinel);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(CompactOffset + offset, 4), Sentinel);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(FinalOffset + offset, 4), Sentinel);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(StatusOffset + 8, 4), fixture.Count);
            for (var i = (int)Capacity; i < (int)OutputCount; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(StatusOffset + 16 + i * 4, 4), Sentinel);
        }
        finally { upload->Unmap(0, null); }
    }

    private static byte[] ReadIndirectPixels(ID3D12Resource* buffer, ulong bytes, D3D12_PLACED_SUBRESOURCE_FOOTPRINT color, D3D12_PLACED_SUBRESOURCE_FOOTPRINT depth)
    {
        var image = new byte[IndirectSize * IndirectSize * 8]; void* mapped = null; var range = new D3D12_RANGE { End = (nuint)bytes };
        Check(buffer->Map(0, &range, &mapped), "E0 indirect pixel readback");
        try
        {
            for (var y = 0; y < IndirectSize; y++)
            for (var x = 0; x < IndirectSize; x++)
            {
                var destination = (y * IndirectSize + x) * 8;
                new ReadOnlySpan<byte>((byte*)mapped + color.Offset + (ulong)y * color.Footprint.RowPitch + (ulong)x * 4, 4).CopyTo(image.AsSpan(destination, 4));
                new ReadOnlySpan<byte>((byte*)mapped + depth.Offset + (ulong)y * depth.Footprint.RowPitch + (ulong)x * 4, 4).CopyTo(image.AsSpan(destination + 4, 4));
            }
        }
        finally { var empty = new D3D12_RANGE(); buffer->Unmap(0, &empty); }
        return image;
    }

    private static void CheckIndirectPixels(byte[] image, IndirectFixture fixture)
    {
        if (fixture.Count == 0)
            for (var pixel = 0; pixel < IndirectSize * IndirectSize; pixel++)
            {
                Assert.AreEqual(0xff000000u, BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(pixel * 8, 4)));
                Assert.AreEqual(1f, BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(pixel * 8 + 4, 4))));
            }
        for (var i = 0; i < (int)fixture.Count; i++)
        {
            var x = (int)((fixture.Float(i, 0) - fixture.CameraX + 1) * 32);
            var y = (int)((1 - fixture.Float(i, 4)) * 32);
            if (x < 0 || x >= IndirectSize || y < 0 || y >= IndirectSize) continue;
            var pixel = image.AsSpan((y * IndirectSize + x) * 8, 8);
            var visible = fixture.Visible(i);
            Assert.AreEqual(visible ? (byte)255 : (byte)0, pixel[0]);
            Assert.AreEqual(visible && (i & 1) != 0 ? (byte)255 : (byte)0, pixel[1]);
            Assert.AreEqual(visible && (i & 2) != 0 ? (byte)255 : (byte)0, pixel[2]);
            Assert.AreEqual((byte)255, pixel[3]);
            Assert.AreEqual(visible ? .5f : 1f, BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(pixel[4..])));
        }
    }

    private static uint IndirectWord(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, 4));
    private static void CheckIndirectDiagnostics(ID3D12Resource* readback, IndirectFixture fixture, int control, RenderMesh triangle)
    {
        void* mapped = null; var range = new D3D12_RANGE { End = IndirectDiagnosticBytes };
        Check(readback->Map(0, &range, &mapped), "E0 indirect bounded diagnostic map");
        try
        {
            var data = new ReadOnlySpan<byte>(mapped, (int)range.End);
            for (var offset = IndirectPayload; offset < IndirectArgsBytes; offset += 4)
            {
                Assert.AreEqual(Sentinel, IndirectWord(data, offset));
                Assert.AreEqual(Sentinel, IndirectWord(data, IndirectArgsBytes + offset));
            }
            for (var i = (int)Capacity; i < (int)OutputCount; i++) Assert.AreEqual(Sentinel, IndirectWord(data, DiagnosticStatusOffset + 16 + i * 4));
            if (control is 1 or 3)
                for (var i = 0; i < (int)Capacity; i++) Assert.AreEqual(i < fixture.Count && fixture.Visible(i) ? 1u : 0u, IndirectWord(data, DiagnosticStatusOffset + 16 + i * 4));
            var visibleCount = 0u; for (var i = 0; i < (int)fixture.Count; i++) if (fixture.Visible(i)) visibleCount++;
            var overflow = visibleCount > fixture.CompactCapacity || fixture.ForceSaturatedCount;
            if (control is 1 or 3)
            {
                Assert.AreEqual(overflow ? 1u : 0u, IndirectWord(data, DiagnosticStatusOffset));
                Assert.AreEqual(fixture.ForceSaturatedCount ? uint.MaxValue : Math.Min(visibleCount, fixture.CompactCapacity), IndirectWord(data, DiagnosticStatusOffset + 4));
            }
            var commands = IndirectWord(data, DiagnosticStatusOffset + 8);
            Assert.IsLessThanOrEqualTo(Capacity, commands);
            if (control is 1 or 3) Assert.AreEqual(overflow ? fixture.Count : visibleCount, commands);
            var seen = new HashSet<uint>();
            if (control is 1 or 2 or 3)
                for (var command = 0; command < commands; command++)
                {
                    var offset = command * IndirectStride;
                    Assert.AreEqual(3u, IndirectWord(data, offset)); Assert.AreEqual(24u, IndirectWord(data, offset + 8)); Assert.AreEqual(0u, IndirectWord(data, offset + 12));
                    var id = IndirectWord(data, offset + 16); Assert.IsLessThan(fixture.Count, id); Assert.IsTrue(seen.Add(id));
                    Assert.AreEqual(fixture.Visible((int)id) ? 1u : 0u, IndirectWord(data, offset + 4));
                }
            var geometry = data.Slice(DiagnosticGeometryOffset, IndirectGeometryBytes);
            for (var vertex = 0; vertex < 3; vertex++)
            {
                var p = triangle.Positions[vertex];
                Assert.AreEqual(BitConverter.SingleToUInt32Bits(p.X), IndirectWord(geometry, vertex * 16));
                Assert.AreEqual(BitConverter.SingleToUInt32Bits(p.Y), IndirectWord(geometry, vertex * 16 + 4));
                Assert.AreEqual(BitConverter.SingleToUInt32Bits(p.Z), IndirectWord(geometry, vertex * 16 + 8));
                Assert.AreEqual((ushort)vertex, BinaryPrimitives.ReadUInt16LittleEndian(geometry.Slice(48 + vertex * 2, 2)));
            }
        }
        finally { var empty = new D3D12_RANGE(); readback->Unmap(0, &empty); }
    }

    private static ID3DBlob* CompileIndirect(string source, string entry, string target)
    {
        var sourceBytes = Encoding.ASCII.GetBytes(source); var entryBytes = Encoding.ASCII.GetBytes(entry + "\0"); var targetBytes = Encoding.ASCII.GetBytes(target + "\0");
        ID3DBlob* code = null; ID3DBlob* errors = null;
        try
        {
            fixed (byte* s = sourceBytes, e = entryBytes, t = targetBytes) Check(Compile(s, (nuint)sourceBytes.Length, null, null, null, e, t, 1, 0, &code, &errors), "E0 indirect shader compilation");
            return code;
        }
        catch { Release(code); throw; }
        finally { Release(errors); }
    }

    private static ID3D12RootSignature* CreateIndirectRoot(ID3D12Device* device, bool compute)
    {
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[6];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV };
        if (compute)
        {
            for (uint i = 1; i <= 3; i++) parameters[i] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV, Descriptor = new() { ShaderRegister = i - 1 } };
            parameters[4] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV, Descriptor = new() { ShaderRegister = 1 } };
        }
        parameters[compute ? 5 : 1] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS, Constants = new() { Num32BitValues = compute ? 5u : 1u } };
        var description = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = compute ? 6u : 2u, pParameters = parameters,
            Flags = compute ? D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_NONE : D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT };
        ID3DBlob* serialized = null; ID3D12RootSignature* root = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1, &serialized, null), "E0 indirect root serialization");
            Check(device->CreateRootSignature(0, serialized->GetBufferPointer(), serialized->GetBufferSize(), __uuidof<ID3D12RootSignature>(), (void**)&root), "E0 indirect root creation"); return root;
        }
        finally { Release(serialized); }
    }

    private static ID3D12PipelineState* CreateIndirectGraphicsPipeline(ID3D12Device* device, ID3D12RootSignature* root, ID3DBlob* vs, ID3DBlob* ps)
    {
        fixed (byte* position = "POSITION\0"u8, slot = "SCENE\0"u8)
        {
            D3D12_INPUT_ELEMENT_DESC* elements = stackalloc D3D12_INPUT_ELEMENT_DESC[2]
            {
                new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT },
                new() { SemanticName = (sbyte*)slot, Format = DXGI_FORMAT.DXGI_FORMAT_R32_UINT, InputSlot = 1,
                    AlignedByteOffset = 32, InputSlotClass = D3D12_INPUT_CLASSIFICATION.D3D12_INPUT_CLASSIFICATION_PER_INSTANCE_DATA, InstanceDataStepRate = 1 },
            };
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = root, VS = new() { pShaderBytecode = vs->GetBufferPointer(), BytecodeLength = vs->GetBufferSize() },
                PS = new() { pShaderBytecode = ps->GetBufferPointer(), BytecodeLength = ps->GetBufferSize() },
                InputLayout = new() { NumElements = 2, pInputElementDescs = elements }, SampleMask = uint.MaxValue,
                RasterizerState = new() { FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID, CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE, DepthClipEnable = true },
                DepthStencilState = new() { DepthEnable = true, DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL, DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = 1, DSVFormat = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, SampleDesc = new() { Count = 1 },
            };
            description.RTVFormats[0] = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
            description.BlendState.RenderTarget[0] = new() { SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE, DestBlend = D3D12_BLEND.D3D12_BLEND_ZERO, BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE, DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO, BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                LogicOp = D3D12_LOGIC_OP.D3D12_LOGIC_OP_NOOP, RenderTargetWriteMask = 15 };
            ID3D12PipelineState* pipeline = null; Check(device->CreateGraphicsPipelineState(&description, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "E0 indirect graphics pipeline"); return pipeline;
        }
    }

    private static void IndirectUavBarrier(ID3D12GraphicsCommandList* commands, ID3D12Resource* resource)
    {
        var barrier = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_UAV };
        barrier.UAV.pResource = resource; commands->ResourceBarrier(1, &barrier);
    }

    private static void IndirectCopyTexture(ID3D12GraphicsCommandList* commands, ID3D12Resource* texture, ID3D12Resource* destination, D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint)
    {
        var source = new D3D12_TEXTURE_COPY_LOCATION { pResource = texture, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX };
        var target = new D3D12_TEXTURE_COPY_LOCATION { pResource = destination, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT };
        target.PlacedFootprint = footprint; commands->CopyTextureRegion(&target, 0, 0, 0, &source, null);
    }

    private const string IndirectGraphicsSource = """
        ByteAddressBuffer scene : register(t0);
        cbuffer Camera : register(b0) { float cameraX; };
        struct Vertex { float4 position : SV_Position; nointerpolation float4 color : COLOR0; };
        Vertex vsMain(float3 position : POSITION, uint slot : SCENE) {
            Vertex v;
            if (slot == 0 || slot > 96) { v.position=float4(2,2,2,1); v.color=0; return v; }
            uint instance = slot - 1;
            float3 translation = asfloat(scene.Load3(instance * 48));
            v.position = float4(position + translation - float3(cameraX,0,0), 1);
            v.color = float4(1, (instance & 1) != 0 ? 1 : 0, (instance & 2) != 0 ? 1 : 0, 1); return v;
        }
        float4 psMain(Vertex v) : SV_Target { return v.color; }
        """;

    private const string IndirectComputeSource = """
        ByteAddressBuffer scene : register(t0);
        ByteAddressBuffer fallback : register(t1);
        RWByteAddressBuffer compact : register(u0);
        RWByteAddressBuffer arguments : register(u1);
        RWByteAddressBuffer status : register(u2);
        cbuffer Limits : register(b0) { uint capacity; uint active; uint revision; uint mode; uint cameraBits; };
        bool visible(uint i) {
            float4 b = asfloat(scene.Load4(i * 48 + 16)); b.x -= asfloat(cameraBits);
            uint4 identity = scene.Load4(i * 48 + 32);
            if (!all(isfinite(b)) || b.w < 0 || identity.x != i + 1 || identity.y != 1 || identity.z != revision) return true;
            return (identity.w & 1) == 0 && all(abs(b.xy) <= 1 + b.w) && b.z >= -b.w && b.z <= 1 + b.w;
        }
        [numthreads(64,1,1)]
        void main(uint3 id : SV_DispatchThreadID) {
            if (id.x != 0) return;
            if (active > 96 || capacity > 96) { status.Store(0,1); status.Store(8,0); return; }
            if (mode == 0) {
                uint count = 0; uint overflow = 0;
                for (uint i=0; i<active; i++) {
                    bool keep = visible(i); status.Store(16 + i * 4, keep ? 1 : 0);
                    if (keep) {
                        if (count < capacity) {
                            uint o=count * 20; compact.Store4(o,uint4(3,1,24,0)); compact.Store(o+16,i); count++;
                        } else overflow=1;
                    }
                }
                status.Store(0,overflow); status.Store(4,count);
            } else if (mode == 2) {
                status.Store(4, 0xffffffff);
            } else {
                uint compactCount = status.Load(4);
                bool full = status.Load(0) != 0 || compactCount > capacity;
                uint count = full ? active : compactCount;
                for (uint i=0; i<count; i++) {
                    uint o=i*20; uint4 a=full ? fallback.Load4(o) : compact.Load4(o);
                    uint b=full ? fallback.Load(o+16) : compact.Load(o+16);
                    arguments.Store4(o,a); arguments.Store(o+16,b);
                }
                status.Store(0,full ? 1 : 0); status.Store(8,count);
            }
        }
        """;
}

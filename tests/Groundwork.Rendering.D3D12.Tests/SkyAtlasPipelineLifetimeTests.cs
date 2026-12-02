using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SkyAtlasPipelineLifetimeTests
{
    [TestMethod]
    [DataRow(unchecked((int)0x8007000E))]
    [DataRow(unchecked((int)0x887A0004))]
    public void WarpSolarPipelineFailurePreservesAtlasForPrefilter(int failure)
    {
        var sky = new RenderSky(new(0, 4097, 0), -Vector3.UnitZ, Vector3.UnitY, 1f,
            4096, 4208, 40, 14, new(.0012f, .0026f, .005f), new(.002f),
            new(.0014f, .003f, .006f), new(.0024f), Vector3.Normalize(new(0, -.02f, -1)), 16, .009f, 42);
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        var attempts = 0;
        var hooks = new GpuRetirementTestHooks
        {
            SkySolarPipelineCreationFailure = () => { attempts++; return failure; },
        };
        nint[] resources;
        using (var owner = Create(false, hooks))
        {
            var direct = Read(owner, 1);
            for (ulong sequence = 2; sequence <= 8; sequence++)
            {
                var actual = Read(owner, sequence);
                for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    Assert.IsTrue(direct.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)));
                    Assert.AreEqual(direct.DepthAt(x, y), actual.DepthAt(x, y));
                }
            }
            Assert.AreEqual(1, attempts, "A failed optional PSO must not retry every frame.");
            Assert.AreEqual((nint)0, owner.AtlasSolarPipelineForTests);
            Assert.AreEqual((nint)0, owner.AtlasSolarRootForTests);
            Assert.AreEqual((nint)0, owner.AtlasStagingForTests);
            Assert.AreEqual(0UL, owner.SkySolarTableDrawsForTests,
                "Direct fallback must not publish an Atlas draw.");
            resources = owner.AtlasResourcesForTests.ToArray();
            Assert.IsTrue(resources.All(resource => resource != 0));
        }
        using var prefilter = Create(true, hooks);
        _ = Read(prefilter, 1);
        Assert.AreEqual(1, attempts, "Prefilter must not request the unavailable Solar PSO.");
        Assert.AreEqual(1UL, prefilter.SkySolarTableDrawsForTests);
        Assert.AreEqual(1UL, prefilter.SkyPrefilterDispatchesForTests);
        CollectionAssert.AreEqual(resources, prefilter.AtlasResourcesForTests.ToArray());
        Assert.AreEqual((nint)0, prefilter.AtlasSolarPipelineForTests);
        session.Dispose();
        prefilter.Dispose();
        Assert.IsNotNull(prefilter.FinalDebugSummary);
        Assert.AreEqual(0UL, prefilter.FinalDebugSummary.Errors);
        Assert.AreEqual(0UL, prefilter.FinalDebugSummary.Corruption);
        Assert.AreEqual(0, prefilter.FinalDebugSummary.RetainedSessionPreviewObjects);

        GpuDevice Create(bool prefilter, GpuRetirementTestHooks hooks) => new(warp: true,
            enableDebugLayer: true, enableDred: true, session: session, retirementHooks: hooks,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
            skyAtlasPrefilter: prefilter, fuseTerrainSky: false, skyFallbackAtlas: false);
        OffscreenFrame Read(GpuDevice gpu, ulong sequence) => GpuDevice.RenderOffscreen(gpu,
            64, 64, new RenderFrame(sequence, Vector4.Zero) { Sky = sky });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpStandaloneAtlasAcquiresDirectOnlyForFallback(bool prefilter)
    {
        const int width = 64, height = 64;
        var supported = new RenderSky(new(0, 4097, 0), -Vector3.UnitZ, Vector3.UnitY, 1f,
            4096, 4208, 40, 14, new(.0012f, .0026f, .005f), new(.002f),
            new(.0014f, .003f, .006f), new(.0024f), Vector3.Normalize(new(0, -.02f, -1)), 16, .009f, 42);
        var fallback = supported with { SunRadiance = 12 };
        OffscreenFrame expectedDirect;
        bool debugLayerEnabled;
        using (var direct = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skyLookupPrototype: false, skySolarTable: false))
        {
            debugLayerEnabled = direct.DebugLayerEnabled;
            if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REQUIRE_DEBUG") == "1")
                Assert.IsTrue(debugLayerEnabled);
            expectedDirect = Read(direct, 1, fallback);
        }

        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        var pipelineHits = new List<bool>();
        var draws = 0;
        var hooks = new GpuRetirementTestHooks(
            AfterSkyPipelineReady: (_, _, reused) => pipelineHits.Add(reused),
            SkyDrawRecorded: () => draws++);
        (nint Root, nint Graphics, nint Compute) directHandles;
        OffscreenFrame expectedAtlas;
        using (var first = CreateOwner())
        {
            var coldFallback = Read(first, 1, fallback);
            Assert.AreEqual(0UL, first.SkySolarTableDrawsForTests);
            Assert.AreEqual((nint)0, first.AtlasStagingForTests);
            Assert.HasCount(1, pipelineHits);
            Assert.IsFalse(pipelineHits[0]);
            directHandles = first.SkyLookupPipelineHandlesForTests;
            Assert.AreNotEqual((nint)0, directHandles.Root);
            Assert.AreNotEqual((nint)0, directHandles.Graphics);
            Assert.AreEqual((nint)0, directHandles.Compute);
            Compare(expectedDirect, coldFallback);

            for (var member = 0; member < first.AtlasResourcesForTests.Length; member++)
            {
                _ = Read(first, (ulong)member + 2, supported);
                Assert.AreEqual((nint)0, first.AtlasSolarPipelineForTests,
                    "Uploading Atlas storage must not prepare the unused Solar draw.");
            }
            Assert.AreEqual((nint)0, first.AtlasStagingForTests, "The cold Atlas uploads must retire.");
            Assert.AreEqual(0UL, first.SkySolarTableDrawsForTests, "Pending Atlas uploads use the exact fallback.");
            expectedAtlas = Read(first, (ulong)first.AtlasResourcesForTests.Length + 2, supported);
            Assert.AreEqual(1UL, first.SkySolarTableDrawsForTests);
            Assert.AreEqual(prefilter, first.AtlasSolarPipelineForTests == 0);
        }

        pipelineHits.Clear();
        draws = 0;
        using var next = CreateOwner();
        Compare(expectedAtlas, Read(next, 1, supported));
        Assert.AreEqual(1UL, next.SkySolarTableDrawsForTests);
        Assert.AreEqual(prefilter, next.AtlasSolarPipelineForTests == 0);
        Assert.AreEqual(prefilter ? 1UL : 0UL, next.SkyPrefilterDispatchesForTests,
            "The ready Atlas draw must execute the requested prefilter path.");
        Assert.AreEqual(1, draws);
        Assert.AreEqual(((nint)0, (nint)0, (nint)0), next.SkyLookupPipelineHandlesForTests);
        Assert.IsEmpty(pipelineHits, "A ready standalone Atlas never acquires the retained Direct pair.");

        Compare(expectedDirect, Read(next, 2, fallback));
        Assert.AreEqual(1UL, next.SkySolarTableDrawsForTests);
        Assert.AreEqual(2, draws);
        Assert.AreEqual(directHandles, next.SkyLookupPipelineHandlesForTests);
        Assert.HasCount(1, pipelineHits);
        Assert.IsTrue(pipelineHits[0]);

        session.Dispose();
        Compare(expectedDirect, Read(next, 3, fallback));
        Compare(expectedAtlas, Read(next, 4, supported));
        Assert.AreEqual(2UL, next.SkySolarTableDrawsForTests);
        Assert.AreEqual(4, draws);
        Assert.HasCount(1, pipelineHits);
        Assert.IsNull(next.CaptureDred());
        Assert.AreEqual(debugLayerEnabled, next.DebugLayerEnabled);
        next.Dispose();
        if (debugLayerEnabled)
        {
            Assert.IsNotNull(next.FinalDebugSummary);
            Assert.AreEqual(0UL, next.FinalDebugSummary.Errors);
            Assert.AreEqual(0UL, next.FinalDebugSummary.Corruption);
            Assert.AreEqual(0, next.FinalDebugSummary.RetainedSessionPreviewObjects);
        }
        else
            Assert.IsNull(next.FinalDebugSummary);

        GpuDevice CreateOwner() => new(warp: true, enableDebugLayer: true, enableDred: true,
            session: session, retirementHooks: hooks, twilightPreview: true, skyLookupPrototype: false,
            skySolarTable: true, replaceSkyColorClear: false, fuseTerrainSky: false,
            skyAtlasPrefilter: prefilter, skyFallbackAtlas: false, parallelSkyChart: false);

        static OffscreenFrame Read(GpuDevice gpu, ulong sequence, RenderSky sky) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new RenderFrame(sequence, Vector4.Zero) { Sky = sky });

        static void Compare(OffscreenFrame expected, OffscreenFrame actual)
        {
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)),
                    $"Sky pixel ({x}, {y}) changed.");
                Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
            }
        }
    }

    [TestMethod]
    public unsafe void ImmutablePipelineSetKeepsOneReferenceAcrossExclusiveOwners()
    {
        using var session = new D3D12DeviceSession();
        void** table = stackalloc void*[3];
        table[1] = (delegate* unmanaged[Stdcall]<ReferenceProbe*, uint>)&AddRef;
        table[2] = (delegate* unmanaged[Stdcall]<ReferenceProbe*, uint>)&Release;
        var device = new ReferenceProbe { Table = table, References = 1 };
        var root = new ReferenceProbe { Table = table, References = 1 };
        var pipeline = new ReferenceProbe { Table = table, References = 1 };
        var other = new ReferenceProbe { Table = table, References = 1 };
        var nativeDevice = (ID3D12Device*)&device;
        var nativeRoot = (ID3D12Object*)&root;
        var nativePipeline = (ID3D12Object*)&pipeline;
        const D3D12DeviceSession.AtlasPipelineSet set = D3D12DeviceSession.AtlasPipelineSet.Solar;
        Span<nint> acquired = stackalloc nint[2];

        Assert.AreEqual((nint)0, (nint)session.Attach(out _, out _));
        session.Retain(nativeDevice, null, new("Reference probe", 0, 0, true, null));
        Assert.IsFalse(session.TryAcquireAtlasPipelines(nativeDevice, set, acquired));
        session.RetainAtlasPipelines(nativeDevice, set, [(nint)nativeRoot, (nint)nativePipeline]);
        session.RetainAtlasPipelines(nativeDevice, set, [(nint)(&other), (nint)(&other)]);
        Assert.AreEqual(1U, other.References);

        Assert.AreEqual(1U, nativeRoot->Release());
        Assert.AreEqual(1U, nativePipeline->Release());
        session.Detach();
        Assert.IsFalse(session.TryAcquireAtlasPipelines(nativeDevice, set, acquired));

        var nextDevice = session.Attach(out _, out _);
        Assert.AreEqual((nint)nativeDevice, (nint)nextDevice);
        Assert.IsFalse(session.TryAcquireAtlasPipelines((ID3D12Device*)&other, set, acquired));
        Assert.IsFalse(session.TryAcquireAtlasPipelines(nativeDevice, D3D12DeviceSession.AtlasPipelineSet.Rates, acquired));
        Assert.IsTrue(session.TryAcquireAtlasPipelines(nativeDevice, set, acquired));
        Assert.AreEqual((nint)nativeRoot, acquired[0]);
        Assert.AreEqual((nint)nativePipeline, acquired[1]);
        Assert.AreEqual(2U, root.References);
        Assert.AreEqual(2U, pipeline.References);

        nextDevice->Release();
        session.Dispose();
        Assert.AreEqual(1U, device.References);
        Assert.AreEqual(0U, nativeRoot->Release());
        Assert.AreEqual(0U, nativePipeline->Release());
    }

    [TestMethod]
    public unsafe void AdaptiveRateModesKeepSeparatePipelineSetsAcrossOwners()
    {
        using var session = new D3D12DeviceSession();
        void** table = stackalloc void*[3];
        table[1] = (delegate* unmanaged[Stdcall]<ReferenceProbe*, uint>)&AddRef;
        table[2] = (delegate* unmanaged[Stdcall]<ReferenceProbe*, uint>)&Release;
        var device = new ReferenceProbe { Table = table, References = 1 };
        var split = new ReferenceProbe { Table = table, References = 1 };
        var single = new ReferenceProbe { Table = table, References = 1 };
        var nativeDevice = (ID3D12Device*)&device;
        const D3D12DeviceSession.AtlasPipelineSet splitSet = D3D12DeviceSession.AtlasPipelineSet.Rates;
        const D3D12DeviceSession.AtlasPipelineSet singleSet = D3D12DeviceSession.AtlasPipelineSet.SingleDrawRates;
        Span<nint> splitObjects = stackalloc nint[5];
        Span<nint> singleObjects = stackalloc nint[2];

        Assert.AreEqual((nint)0, (nint)session.Attach(out _, out _));
        session.Retain(nativeDevice, null, new("Reference probe", 0, 0, true, null));
        splitObjects.Fill((nint)(&split));
        session.RetainAtlasPipelines(nativeDevice, splitSet, splitObjects);
        Assert.IsFalse(session.TryAcquireAtlasPipelines(nativeDevice, singleSet, singleObjects));
        singleObjects.Fill((nint)(&single));
        session.RetainAtlasPipelines(nativeDevice, singleSet, singleObjects);
        session.Detach();

        var nextDevice = session.Attach(out _, out _);
        Assert.AreEqual((nint)nativeDevice, (nint)nextDevice);
        splitObjects.Clear();
        singleObjects.Clear();
        Assert.IsTrue(session.TryAcquireAtlasPipelines(nativeDevice, singleSet, singleObjects));
        Assert.IsTrue(session.TryAcquireAtlasPipelines(nativeDevice, splitSet, splitObjects));
        foreach (var item in splitObjects)
        {
            Assert.AreEqual((nint)(&split), item);
            ((ID3D12Object*)item)->Release();
        }
        foreach (var item in singleObjects)
        {
            Assert.AreEqual((nint)(&single), item);
            ((ID3D12Object*)item)->Release();
        }

        nextDevice->Release();
        session.Dispose();
        Assert.AreEqual(1U, device.References);
        Assert.AreEqual(1U, split.References);
        Assert.AreEqual(1U, single.References);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public unsafe void WarpCompleteFusedSetsSurviveThreeOwnersAndSessionDisposal(bool exteriorFirst)
    {
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        byte* storage = stackalloc byte[4096];
        (nint Root, nint Interior, nint Exterior) color = default, appearance = default, pbr = default;
        for (int owner = 0; owner < 3; owner++)
        {
            // Disable automatic startup prewarming to exercise either requested
            // mode first. Direct preparation still uses the production cache.
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
                session: session, twilightPreview: true, skySolarTable: true, fuseTerrainSky: false);
            Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(exteriorFirst));
            var nextColor = gpu.FusedColorPipelineHandlesForTests;
            Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(exteriorFirst, GpuDevice.FusedTerrainStyle.AppearanceShadow));
            var nextAppearance = gpu.FusedLitPipelineHandlesForTests(GpuDevice.FusedTerrainStyle.AppearanceShadow);
            Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(!exteriorFirst, GpuDevice.FusedTerrainStyle.Pbr));
            var nextPbr = gpu.FusedLitPipelineHandlesForTests(GpuDevice.FusedTerrainStyle.Pbr);
            foreach (var handles in new[] { nextColor, nextAppearance, nextPbr })
            {
                Assert.AreNotEqual((nint)0, handles.Root);
                Assert.AreNotEqual((nint)0, handles.Interior);
                Assert.AreNotEqual((nint)0, handles.Exterior);
                Assert.AreNotEqual(handles.Interior, handles.Exterior);
            }
            Assert.AreEqual(nextAppearance.Root, nextPbr.Root, "Lit styles share their one fixed root signature.");
            foreach (var unused in new[] { GpuDevice.FusedTerrainStyle.Shadow, GpuDevice.FusedTerrainStyle.Appearance,
                         GpuDevice.FusedTerrainStyle.PbrShadow })
            {
                var handles = gpu.FusedLitPipelineHandlesForTests(unused);
                Assert.AreEqual((nint)0, handles.Interior);
                Assert.AreEqual((nint)0, handles.Exterior);
            }
            Assert.AreEqual(owner == 0 ? 8UL : 0UL, gpu.FusedPipelineCreationsForTests,
                "Cold owner creates 3 Color + 1 lit root + 2 PSOs per used style; warm owners create none.");
            if (owner == 0) { color = nextColor; appearance = nextAppearance; pbr = nextPbr; }
            else
            {
                Assert.AreEqual(color, nextColor);
                Assert.AreEqual(appearance, nextAppearance);
                Assert.AreEqual(pbr, nextPbr);
            }
            if (owner == 2)
            {
                session.Dispose();
                Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(!exteriorFirst));
                Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(!exteriorFirst, GpuDevice.FusedTerrainStyle.AppearanceShadow));
                Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(exteriorFirst, GpuDevice.FusedTerrainStyle.Pbr));
                Assert.AreEqual(0UL, gpu.FusedPipelineCreationsForTests);
            }
            ulong priorReportWarnings = 0;
            ID3D12InfoQueue* queue = null;
            if (gpu.Device->QueryInterface(TerraFX.Interop.Windows.Windows.__uuidof<ID3D12InfoQueue>(), (void**)&queue).Value >= 0)
            {
                try
                {
                    for (ulong messageIndex = 0; messageIndex < queue->GetNumStoredMessagesAllowedByRetrievalFilter(); messageIndex++)
                    {
                        nuint size = 4096;
                        var message = (D3D12_MESSAGE*)storage;
                        if (queue->GetMessage(messageIndex, message, &size).Value >= 0 && message->Severity == D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING)
                        {
                            // Earlier owners' explicit live-object reports remain in
                            // this shared device's queue. No pipeline warning is allowed.
                            Assert.IsTrue(owner > 0 && message->ID is
                                D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_OBJECT_SUMMARY or
                                D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_DEVICE or
                                D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_ROOTSIGNATURE or
                                D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE,
                                $"Unexpected native warning {message->ID}: {Marshal.PtrToStringUTF8((nint)message->pDescription)}");
                            priorReportWarnings++;
                        }
                    }
                }
                finally { queue->Release(); }
            }
            gpu.Dispose();
            var summary = gpu.FinalDebugSummary!;
            Assert.AreEqual(0UL, summary.Errors);
            Assert.AreEqual(0UL, summary.Corruption);
            Assert.AreEqual(priorReportWarnings, summary.Warnings, "Disposal must not introduce new warnings.");
            Assert.AreEqual(0UL, summary.Discarded);
            Assert.AreEqual(0, summary.LiveObjectReportResult);
            Assert.AreEqual(owner < 2 ? 8 : 0, summary.RetainedSessionPreviewObjects);
            Assert.AreEqual(owner < 2 ? 8 : 0, summary.LiveChildObjects);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe uint AddRef(ReferenceProbe* probe) => ++probe->References;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe uint Release(ReferenceProbe* probe) => --probe->References;

    private unsafe struct ReferenceProbe
    {
        internal void** Table;
        internal uint References;
    }
}

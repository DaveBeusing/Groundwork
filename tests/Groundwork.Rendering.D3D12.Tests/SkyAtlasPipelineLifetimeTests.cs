using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SkyAtlasPipelineLifetimeTests
{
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
        Span<nint> splitObjects = stackalloc nint[7];
        Span<nint> singleObjects = stackalloc nint[4];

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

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

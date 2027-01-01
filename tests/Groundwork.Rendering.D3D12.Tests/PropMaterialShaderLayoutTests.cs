#pragma warning disable MSTEST0032 // Intentional fixed ABI constant assertions guard changes to the shader/vertex contract.
using System.Runtime.InteropServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropMaterialShaderLayoutTests
{
    [TestMethod]
    public void PropMaterialFrameMatchesShaderAbiAndRootBudget()
    {
        Assert.AreEqual(176, Marshal.SizeOf<GpuDevice.PropMaterialDrawConstants>());
        Assert.AreEqual((nint)160, Marshal.OffsetOf<GpuDevice.PropMaterialDrawConstants>(nameof(GpuDevice.PropMaterialDrawConstants.HalfEye)));
        Assert.AreEqual((nint)172, Marshal.OffsetOf<GpuDevice.PropMaterialDrawConstants>(nameof(GpuDevice.PropMaterialDrawConstants.MaterialRow)));
        Assert.AreEqual(52u, GpuDevice.PropMaterialRootDwords);
        Assert.IsLessThanOrEqualTo(64u, GpuDevice.PropMaterialRootDwords);
        Assert.IsLessThanOrEqualTo(64u, GpuDevice.PropMaterialFadeRootDwords);
    }
}

#pragma warning restore MSTEST0032

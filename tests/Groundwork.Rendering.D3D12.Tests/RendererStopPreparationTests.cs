using System.Runtime;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class RendererStopPreparationTests
{
    public required TestContext TestContext { get; init; }

    [TestMethod]
    public void TheWalkReachesTheNativeReleases()
    {
        var methods = RendererStopPreparation.FindMethods();
        Assert.IsTrue(methods.Any(static method => method.DeclaringType == typeof(GpuDevice) && method.Name == "ReleaseResources"));
        Assert.IsTrue(methods.Any(static method => method.DeclaringType == typeof(WindowsSwapChain) && method.Name == "Dispose"));
        Assert.IsTrue(methods.Any(static method => method.DeclaringType == typeof(IUnknown) && method.Name == "Release"));
        Assert.IsTrue(methods.Any(static method => method.Name == "Release" && method.IsGenericMethod &&
            method.GetGenericArguments()[0] == typeof(ID3D12Resource)));
        Assert.IsTrue(methods.Any(static method => method.Name == "MoveNext" &&
            method.DeclaringType!.DeclaringType == typeof(D3D12Renderer)));
        // The walk must stay a short background task instead of compiling the renderer.
        Assert.IsLessThan(1500, methods.Count, $"The stop reaches {methods.Count} methods.");
    }

    [TestMethod]
    public void PreparedMethodsDoNotCompileAgain()
    {
        var methods = RendererStopPreparation.FindMethods();
        RendererStopPreparation.Prepare(methods);
        var before = JitInfo.GetCompiledMethodCount(currentThread: true);
        RendererStopPreparation.Prepare(methods);
        // Leaves room for the reflection code that the second pass itself compiles.
        Assert.IsLessThan(10, JitInfo.GetCompiledMethodCount(currentThread: true) - before);
    }

    [TestMethod]
    public void AFailingMethodDoesNotStopThePreparation()
    {
        // The generic definition cannot be prepared without its arguments.
        var open = typeof(List<>).GetMethod("Clear")!;
        RendererStopPreparation.Prepare([open, .. RendererStopPreparation.FindMethods().Take(1)]);
    }

    [TestMethod]
    public void APreparedWarpDeviceReleasesWithLittleCompilation()
    {
        RendererStopPreparation.Prepare(RendererStopPreparation.FindMethods());
        var device = new GpuDevice(warp: true);
        var before = JitInfo.GetCompiledMethodCount(currentThread: true);
        device.Dispose();
        var compiled = JitInfo.GetCompiledMethodCount(currentThread: true) - before;
        TestContext.WriteLine($"Methods compiled during the release: {compiled}");
        Assert.IsLessThanOrEqualTo(5, compiled, $"{compiled} methods compiled during the release.");
    }
}

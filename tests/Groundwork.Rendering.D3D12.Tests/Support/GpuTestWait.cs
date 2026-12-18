using System.Diagnostics;

namespace Groundwork.Rendering.D3D12.Tests;

internal static class GpuTestWait
{
    internal static GpuTextureIdentity AwaitTexture(GpuDevice gpu)
    {
        var started = Stopwatch.GetTimestamp();
        GpuTextureIdentity identity;
        while (!gpu.TryRetireTextureCopy(out identity))
        {
            Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started));
            Thread.Sleep(1);
        }
        return identity;
    }
}

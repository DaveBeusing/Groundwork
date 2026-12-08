using System.Numerics;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void OpticalMaterialRangeAdmitsFp32RadianceAndRejectsUnsafeBounds()
    {
        Assert.IsTrue(GpuDevice.OpticalMaterialIsSupported(OpticalRangeMaterial(new(1e20f), 1)),
            "Scene radiance above FP16 must remain representable before foreground extinction.");
        Assert.IsTrue(GpuDevice.OpticalMaterialIsSupported(
            OpticalRangeMaterial(new(GpuDevice.OpticalMaximumOpaqueEmission), 1_000_000)));
        Assert.IsFalse(GpuDevice.OpticalMaterialIsSupported(OpticalRangeMaterial(
            new(MathF.BitIncrement(GpuDevice.OpticalMaximumOpaqueEmission), 0, 0), 1)));
        Assert.IsFalse(GpuDevice.OpticalMaterialIsSupported(OpticalRangeMaterial(
            new(0, GpuDevice.OpticalMaximumOpaqueEmission, 0), MathF.BitIncrement(1_000_000))));
        Assert.IsFalse(GpuDevice.OpticalMaterialIsSupported(OpticalRangeMaterial(new(float.MaxValue), 1)));
        Assert.IsTrue(GpuDevice.OpticalMaterialIsSupported(OpticalRangeMaterial(Vector3.Zero, 0)));
    }

    [TestMethod]
    public void WarpOpticalFp32OpaqueRadianceSurvivesDenseForegroundExtinction()
    {
        var diagnostics = new ResourceDiagnostics();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            opticalPreview: true, twilightPreview: true, resourceDiagnostics: diagnostics,
            region: OpticalRangePlane());
        Assert.IsTrue(gpu.DebugLayerEnabled);
        var sky = OpticalRangeSky();
        var scene = OpticalRangeScene(1e20f);
        var image = GpuDevice.RenderOffscreen(gpu, 65, 65,
            new RenderFrame(1, Vector4.Zero, scene) { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.Ready, gpu.OpticalStatusForTests);
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(1UL, submitted.FrameSequence);
        Assert.AreEqual(D3D12OpticalStatus.Ready, submitted.OpticalStatus);
        Assert.IsTrue(submitted.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        for (var y = 31; y <= 33; y++)
        for (var x = 31; x <= 33; x++)
        {
            Assert.IsLessThan(1f, image.DepthAt(x, y));
            var colour = image.ColorAt(x, y);
            Assert.IsGreaterThanOrEqualTo((byte)250, colour[0]);
            Assert.IsGreaterThanOrEqualTo((byte)250, colour[1]);
            Assert.IsGreaterThanOrEqualTo((byte)250, colour[2]);
            Assert.AreEqual((byte)255, colour[3]);
        }
        // This fixture differentiates correct FP32 pre-extinction storage from a 65504 clamp:
        // the analytic vertical optical depth is about27.7, making clamped background black.
        var tau = .03125 * 4096 * (1 - Math.Exp(-1000.0 / 4096));
        var transmission = Math.Exp(-tau);
        Assert.IsLessThan(1e-6, 65504 * transmission);
        Assert.IsGreaterThan(1e6, 1e20 * transmission);
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);
    }

    [TestMethod]
    public void WarpOpticalUnsupportedScalarRadianceUsesOriginalLegacyFrame()
    {
        var diagnostics = new ResourceDiagnostics();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            opticalPreview: true, twilightPreview: true, resourceDiagnostics: diagnostics,
            region: OpticalRangePlane());
        Assert.IsTrue(gpu.DebugLayerEnabled);
        var sky = OpticalRangeSky();
        var scene = OpticalRangeScene(float.MaxValue);
        var fallback = GpuDevice.RenderOffscreen(gpu, 65, 65,
            new RenderFrame(1, Vector4.Zero, scene) { Sky = sky });
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, gpu.OpticalStatusForTests);
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(1UL, submitted.FrameSequence);
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, submitted.OpticalStatus);
        Assert.IsFalse(submitted.TryGetPass(GpuPassPlan.OpticalComposite, out _));
        var legacy = GpuDevice.RenderOffscreen(gpu, 65, 65,
            new RenderFrame(2, Vector4.Zero, scene) { Sky = sky with { Optical = null } });
        for (var y = 0; y < 65; y++)
        for (var x = 0; x < 65; x++)
        {
            Assert.IsTrue(fallback.ColorAt(x, y).SequenceEqual(legacy.ColorAt(x, y)),
                "Unsupported radiance must preserve the exact legacy fallback rather than silently clamp HDR.");
            Assert.AreEqual(legacy.DepthAt(x, y), fallback.DepthAt(x, y));
        }
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);
    }

    private static RenderSky OpticalRangeSky() => new(new(0, 0, 5096), -Vector3.UnitZ, Vector3.UnitY,
        1, 4096, 8192, 4096, 32, Vector3.Zero, Vector3.Zero, new(.03125f), Vector3.Zero,
        Vector3.UnitX, 0, .01f, 7)
    {
        Celestial = new(Quaternion.Identity, 0, 0),
        Optical = new(1) { ReferenceBody = true },
    };

    private static RenderScene OpticalRangeScene(float emission) =>
        new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20000)
        {
            PropOrigin = new(0, 0, 5096), PropEye = new(0, 0, 5096),
            TerrainMaterial = OpticalRangeMaterial(new(emission), 1),
        };

    private static RenderMeshRegion OpticalRangePlane()
    {
        var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
        var mesh = RenderMesh.CreateWithTerrainNormals(
            [new(-2000, -2000, -1000), new(2000, -2000, -1000), new(2000, 2000, -1000), new(-2000, 2000, -1000)],
            [0, 1, 2, 0, 2, 3], [], [normal, normal, normal, normal]);
        return new([new(mesh, Vector3.Zero)]);
    }

    private static PbrMaterialDescriptor OpticalRangeMaterial(Vector3 emission, float normalStrength) =>
        new(Vector3.Zero, 0, 1, 1, emission, normalStrength);
}

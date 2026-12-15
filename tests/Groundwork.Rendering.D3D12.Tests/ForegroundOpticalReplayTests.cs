using System.Collections.Immutable;
using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class ForegroundOpticalPassPlanTests
{
    private static GpuPassShape Shape() => new(163, 97, 4096, true, true, false, false,
        ShadowPassKind.Disabled, ShadowPassKind.Disabled, true, true,
        SkyAfterOpaque: true, Optical: true, ForegroundReplay: true);

    [TestMethod]
    public void ForegroundOpticalReplayInitializesLegacyThenRebuildsHdrAndLoadsPresentation()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape(), out var plan));
        Assert.IsNotNull(plan);
        CollectionAssert.AreEqual(new[] { GpuPassPlan.ForegroundLegacyClear, GpuPassPlan.ForegroundLegacyTerrain,
            GpuPassPlan.ForegroundLegacySky, GpuPassPlan.Clear, GpuPassPlan.Terrain,
            GpuPassPlan.OpticalComposite, GpuPassPlan.Copy, GpuPassPlan.Present, GpuPassPlan.Readback },
            plan.Passes.Select(p => p.Id).ToArray());
        var color = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba8Unorm);
        var hdr = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba32Float);
        var depth = plan.Resources.Single(r => r.Format == RenderResourceFormat.Depth32Float);
        Assert.AreEqual(3, plan.Resources.Count(r => r.Extent.Class == RenderExtentClass.FrameTexture));
        var clear = plan.Passes.Single(p => p.Id == GpuPassPlan.Clear);
        Assert.IsTrue(clear.Outputs.Any(o => o.Resource == hdr.Id && o.Load == RenderLoadAction.Clear));
        Assert.IsTrue(clear.Outputs.Any(o => o.Resource == depth.Id && o.Load == RenderLoadAction.Clear));
        var composite = plan.Passes.Single(p => p.Id == GpuPassPlan.OpticalComposite);
        Assert.AreEqual(color.Id, composite.Outputs.Single().Resource);
        Assert.AreEqual(RenderLoadAction.Load, composite.Outputs.Single().Load);
        Assert.AreEqual(RenderWriteCoverage.Partial, composite.Outputs.Single().Coverage);
        Assert.IsFalse(composite.Inputs.Any(i => i.Resource == color.Id), "No sampling the output attachment.");
    }

    [TestMethod]
    public void ForegroundOpticalReplayDeclaresSharedLegacyInputsAndHdrPropDepthWrites()
    {
        var shape = Shape() with { Props = true, MaterialConstants = true, PropMaterialConstants = true,
            MaterialMaps = ImmutableArray.Create(new GpuFrameTextureImport(RenderResourceFormat.Rgba8UnormSrgb, 8, 8)) };
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        var legacy = plan.Passes.Single(p => p.Id == GpuPassPlan.ForegroundLegacyTerrain);
        var terrain = plan.Passes.Single(p => p.Id == GpuPassPlan.Terrain);
        var props = plan.Passes.Single(p => p.Id == GpuPassPlan.Props);
        foreach (var input in props.Inputs) Assert.Contains(input, legacy.Inputs);
        Assert.AreEqual(legacy.Inputs.Length, legacy.Inputs.Distinct().Count());
        var ids = plan.Passes.Select(p => p.Id).ToArray();
        Assert.IsLessThan(Array.IndexOf(ids, GpuPassPlan.Terrain), Array.IndexOf(ids, GpuPassPlan.Clear));
        Assert.IsLessThan(Array.IndexOf(ids, GpuPassPlan.Props), Array.IndexOf(ids, GpuPassPlan.Terrain));
        Assert.IsLessThan(Array.IndexOf(ids, GpuPassPlan.OpticalComposite), Array.IndexOf(ids, GpuPassPlan.Props));
        Assert.IsTrue(plan.Passes.All(p => p.Id.Value <= 18), "Prepared props reuse the existing pass IDs.");
        Assert.AreEqual(3, plan.Resources.Count(r => r.Extent.Class == RenderExtentClass.FrameTexture));
        var color = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba8Unorm);
        var hdr = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba32Float);
        var depth = plan.Resources.Single(r => r.Format == RenderResourceFormat.Depth32Float);
        Assert.IsTrue(legacy.Outputs.Any(o => o.Resource == color.Id && o.State == RenderResourceState.ColorAttachment && o.Load == RenderLoadAction.Load));
        Assert.IsTrue(legacy.Outputs.Any(o => o.Resource == depth.Id && o.State == RenderResourceState.DepthWrite && o.Load == RenderLoadAction.Load));
        foreach (var pass in new[] { terrain, props })
        {
            Assert.HasCount(2, pass.Outputs);
            Assert.IsTrue(pass.Outputs.Any(o => o.Resource == hdr.Id && o.State == RenderResourceState.ColorAttachment &&
                o.Load == RenderLoadAction.Load && o.Store == RenderStoreAction.Store && o.Range == new RenderSubresourceRange(0, 1)));
            Assert.IsTrue(pass.Outputs.Any(o => o.Resource == depth.Id && o.State == RenderResourceState.DepthWrite &&
                o.Load == RenderLoadAction.Load && o.Store == RenderStoreAction.Store && o.Range == new RenderSubresourceRange(0, 1)));
        }
        CollectionAssert.AreEqual(terrain.Outputs.ToArray(), props.Outputs.ToArray());
    }

    [TestMethod]
    public void ForegroundOpticalReplayRejectsFollowOnAndShadowVariants()
    {
        foreach (var shape in new[] { Shape() with { FollowOn = true },
            Shape() with { Near = ShadowPassKind.Cached }, Shape() with { Far = ShadowPassKind.Draw },
            Shape() with { Scene = false, GeometryBytes = 0 }, Shape() with { Optical = false },
            Shape() with { VolumeOptical = true } })
            Assert.IsFalse(GpuPassPlan.TryCreate(shape, out _));
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraForegroundReplayPreservesExactRgbaFallbackAndOpaqueDepth()
    {
        var sky = AuroraOpticalSky();
        var forward = sky.Forward;
        var up = sky.Up;
        var right = Vector3.Normalize(Vector3.Cross(forward, up));
        var centre = forward * 200;
        var mesh = RenderMesh.Create(new[] { centre - right * 70 - up * 70, centre + right * 70 - up * 70,
                centre + right * 70 + up * 70, centre - right * 70 + up * 70 },
            new uint[] { 0, 1, 2, 0, 2, 3 }, new uint[] { 0xff080c10, 0xff080c10, 0xff080c10, 0xff080c10 });
        using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, opticalPreview: true, skySolarTable: false, fuseTerrainSky: false,
            region: new RenderMeshRegion([new(mesh, Vector3.Zero)]));
        var scene = new RenderScene(Matrix4x4.Identity, new(.7f, .8f, .9f, .37f),
            Matrix4x4.CreateLookAt(Vector3.Zero, forward, up), sky.VerticalFieldOfView, .1f, 20000)
        {
            PropOrigin = new(sky.EyeMeters.X, sky.EyeMeters.Y, sky.EyeMeters.Z),
            PropEye = new(sky.EyeMeters.X, sky.EyeMeters.Y, sky.EyeMeters.Z),
            Fog = new(new(.3f, .4f, .5f), 0, 400, .75f)
        };
        const int width = 163, height = 97;
        var legacy = GpuDevice.RenderOffscreen(gpu, width, height,
            new RenderFrame(1, Vector4.UnitW, scene) { Sky = sky with { Optical = null, Aurora = null } });
        gpu.ForegroundOpticalReplayForTests = true;
        var frame = new RenderFrame(2, Vector4.UnitW, scene) { Sky = sky };
        var actual = GpuDevice.RenderOffscreen(gpu, width, height, frame);
        Assert.AreEqual(D3D12OpticalStatus.Ready, gpu.OpticalStatusForTests);
        int opaqueFallback = 0, backgroundFallback = 0, nonOpaqueAlpha = 0, changedOpaque = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            Assert.AreEqual(legacy.DepthAt(x, y), actual.DepthAt(x, y), "LESS replay must rebuild identical depth.");
            bool opaque = legacy.DepthAt(x, y) != 1;
            if (x < width / 2)
            {
                Assert.IsTrue(legacy.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)),
                    $"Unsupported pixel lost original RGBA at({x},{y}).");
                if (opaque) opaqueFallback++; else backgroundFallback++;
                if (legacy.ColorAt(x, y)[3] != 255) nonOpaqueAlpha++;
            }
            else if (opaque && !legacy.ColorAt(x, y).Slice(0, 3).SequenceEqual(actual.ColorAt(x, y).Slice(0, 3))) changedOpaque++;
        }
        Assert.IsGreaterThan(0, opaqueFallback);
        Assert.IsGreaterThan(0, backgroundFallback);
        Assert.IsGreaterThan(0, nonOpaqueAlpha, "RGBA preservation must exercise alpha other than one.");
        Assert.IsGreaterThan(0, changedOpaque, "Exercise optical composition of foreground HDR, not only discarded sky.");
        var paused = GpuDevice.RenderOffscreen(gpu, width, height, frame with { Sequence = 3 });
        AssertVolumeAuroraSame(actual, paused);
        gpu.ForegroundOpticalReplayForTests = false;
        var restored = GpuDevice.RenderOffscreen(gpu, width, height,
            new RenderFrame(4, Vector4.UnitW, scene) { Sky = sky with { Optical = null, Aurora = null } });
        AssertVolumeAuroraSame(legacy, restored);
        ulong sequence = 4;
        foreach (var rgba in new[] { new byte[] { 0, 0, 0, 0 }, new byte[] { 17, 93, 201, 37 },
            new byte[] { 255, 255, 255, 255 } })
        {
            var clear = new Vector4(rgba[0], rgba[1], rgba[2], rgba[3]) / 255;
            var cleared = GpuDevice.RenderOffscreen(gpu, width, height, new RenderFrame(++sequence, clear));
            Assert.IsTrue(cleared.ColorAt(width / 2, height / 2).SequenceEqual(rgba),
                "The helper must preserve all RGBA clear bytes with matching optimized metadata.");
        }
        var removal = gpu.CaptureDred();
        gpu.Dispose();
        // The helper asserts no removal using the actual pre-disposal DRED observation.
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, removal), true);
    }
}

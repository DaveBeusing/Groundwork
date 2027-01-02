using Groundwork.Rendering.Passes;
using Groundwork.Rendering.Optics;
using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeForegroundPassPlanTests
{
    private static GpuPassShape Shape() => new(163, 97, 4096, true, true, true, false,
        ShadowPassKind.Draw, ShadowPassKind.Cached, true, true,
        SkyAfterOpaque: true, Optical: true, ForegroundReplay: true, ForegroundWorld: true);

    [TestMethod]
    public void ForegroundAndGroundFogRequireExplicitCurrentWorldProfile()
    {
        var foreground = new RenderOpticalProfile { VolumeSky = true, VolumeForeground = true };
        Assert.IsTrue(foreground.IsValid);
        Assert.IsFalse((foreground with { VolumeSky = false }).IsValid);
        Assert.IsFalse((foreground with { ReferenceBody = true }).IsValid);
        var fog = new GroundFogProfile(GroundFogShape.ValleyMist, -1, 100, 50, .5f,
            new Vector3(.001f), new Vector3(.002f));
        var sky = new RenderSky(new(0, 4096, 0), -Vector3.UnitZ, Vector3.UnitY,
            1f, 4096, 4352, 72, 24, new(.0012f, .0026f, .005f), new(.002f),
            new(.0014f, .003f, .006f), new(.0024f), Vector3.UnitY, 16, .009f, 42)
            { Optical = foreground, GroundFog = fog };
        Assert.IsTrue(sky.IsValid);
        Assert.IsFalse((sky with { Optical = foreground with { VolumeForeground = false } }).IsValid);
        Assert.IsFalse((sky with { GroundFog = fog with { Density = float.NaN } }).IsValid);
        Assert.IsFalse((sky with { Optical = null }).IsValid);
        Assert.IsFalse(new D3D12DiagnosticsOptions().VolumeForegroundOpticalPreview);
    }

    [TestMethod]
    public void WorldForegroundSharesOneShadowCutAndPreservesLegacyOutputAttachment()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape(), out var plan));
        Assert.IsNotNull(plan);
        Assert.AreEqual(1, plan.Passes.Count(p => p.Id == GpuPassPlan.NearShadow));
        Assert.IsFalse(plan.Passes.Any(p => p.Id == GpuPassPlan.FarShadow));
        var shadowIds = plan.Resources.Where(r => r.Format == RenderResourceFormat.Depth32Float &&
            r.Extent.Class != RenderExtentClass.FrameTexture).Select(r => r.Id).ToArray();
        Assert.HasCount(2, shadowIds);
        foreach (var id in new[] { GpuPassPlan.ForegroundLegacyTerrain, GpuPassPlan.Terrain, GpuPassPlan.Props })
        {
            var pass = plan.Passes.Single(p => p.Id == id);
            foreach (var shadow in shadowIds)
                Assert.IsTrue(pass.Inputs.Any(i => i.Resource == shadow && i.State == RenderResourceState.ShaderRead));
        }
        Assert.AreEqual(3, plan.Resources.Count(r => r.Extent.Class == RenderExtentClass.FrameTexture));
        var legacy = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba8Unorm);
        Assert.AreEqual(1, plan.Resources.Count(r => r.Format == RenderResourceFormat.Rgba32Float));
        var output = plan.Passes.Single(p => p.Id == GpuPassPlan.OpticalComposite).Outputs.Single();
        Assert.AreEqual(legacy.Id, output.Resource);
        Assert.AreEqual(RenderLoadAction.Load, output.Load);
        Assert.AreEqual(RenderWriteCoverage.Partial, output.Coverage);
    }

    [TestMethod]
    public void SceneOutputKeepsTheForegroundPairLinearUntilTheSingleEncode()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape() with { SceneColor = true }, out var plan));
        Assert.IsNotNull(plan);
        var linear = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba16Float);
        var opaque = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba32Float);
        var display = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba8Unorm);
        foreach (var id in new[] { GpuPassPlan.ForegroundLegacyClear, GpuPassPlan.ForegroundLegacyTerrain, GpuPassPlan.ForegroundLegacySky })
            Assert.IsTrue(plan.Passes.Single(p => p.Id == id).Outputs.Any(o => o.Resource == linear.Id));
        var composite = plan.Passes.Single(p => p.Id == GpuPassPlan.OpticalComposite);
        Assert.IsTrue(composite.Inputs.Any(i => i.Resource == opaque.Id && i.State == RenderResourceState.ShaderRead));
        Assert.AreEqual(linear.Id, composite.Outputs.Single().Resource);
        Assert.AreEqual(RenderLoadAction.Load, composite.Outputs.Single().Load);
        var encode = plan.Passes.Single(p => p.Outputs.Any(o => o.Resource == display.Id));
        Assert.AreEqual(GpuPassPlan.SceneOutput, encode.Id);
        Assert.AreEqual(plan.Passes.IndexOf(composite) + 1, plan.Passes.IndexOf(encode));
        Assert.IsFalse(GpuPassPlan.TryCreate(Shape() with { SceneColor = true, ForegroundWorld = false,
            Near = ShadowPassKind.Disabled, Far = ShadowPassKind.Disabled }, out _));
    }

    // The sky still shows through the composite, so it stays and ends at the finished depth of ground, props and water.
    [TestMethod]
    public void CoveredWorldIsDrawnOnceBehindItsOwnSky()
    {
        var shape = Shape() with { SceneColor = true, Water = true, CompositeOwnsOpaque = true };
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        CollectionAssert.AreEqual(new[] { GpuPassPlan.ForegroundLegacyClear, GpuPassPlan.NearShadow, GpuPassPlan.Clear, GpuPassPlan.Terrain,
            GpuPassPlan.Props, GpuPassPlan.Water, GpuPassPlan.WaterDepth, GpuPassPlan.ForegroundLegacySky, GpuPassPlan.OpticalComposite,
            GpuPassPlan.SceneOutput, GpuPassPlan.Copy, GpuPassPlan.Present, GpuPassPlan.Readback },
            plan.Passes.Select(p => p.Id).ToArray());
        var world = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba16Float).Id;
        var depth = plan.Resources.Single(r => r.Format == RenderResourceFormat.Depth32Float && r.Extent.Class == RenderExtentClass.FrameTexture).Id;
        Assert.AreEqual(world, plan.Passes[0].Outputs.Single().Resource, "One clear of the depth is enough.");
        var sky = plan.Passes.Single(p => p.Id == GpuPassPlan.ForegroundLegacySky);
        Assert.AreEqual(depth, sky.Inputs.Single().Resource);
        Assert.AreEqual(world, sky.Outputs.Single().Resource);
        foreach (var other in new[] { shape with { SceneColor = false, Water = false },
            shape with { ForegroundWorld = false, Near = ShadowPassKind.Disabled, Far = ShadowPassKind.Disabled } })
            Assert.IsFalse(GpuPassPlan.TryCreate(other, out _), other.ToString());
    }

    [TestMethod]
    public void WorldForegroundDoesNotRelaxReferenceReplayOrAllowMixedColorModes()
    {
        foreach (var shape in new[] { Shape() with { ForegroundWorld = false },
            Shape() with { ForegroundReplay = false }, Shape() with { VolumeOptical = true },
            Shape() with { Optical = false }, Shape() with { FollowOn = true },
            Shape() with { TransparentPropsAfterSky = true } })
            Assert.IsFalse(GpuPassPlan.TryCreate(shape, out _), shape.ToString());
    }
}

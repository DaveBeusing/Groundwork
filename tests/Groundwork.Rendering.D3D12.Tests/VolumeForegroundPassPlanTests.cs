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

    [TestMethod]
    public void TransparentPropsFollowTheCompositeAndOnlyReadDepth()
    {
        foreach (var sceneColor in new[] { false, true })
        {
            Assert.IsTrue(GpuPassPlan.TryCreate(Shape() with { TransparentPropsAfterSky = true, SceneColor = sceneColor,
                Rain = sceneColor, TemporalAntialiasing = sceneColor }, out var plan));
            var composite = plan!.Passes.Single(p => p.Id == GpuPassPlan.OpticalComposite);
            var props = plan.Passes.Single(p => p.Id == GpuPassPlan.TransparentProps);
            Assert.AreEqual(plan.Passes.IndexOf(composite) + 1, plan.Passes.IndexOf(props));
            Assert.AreEqual(RenderResourceState.DepthRead, props.Inputs.Single().State);
            Assert.AreEqual(composite.Outputs.Single().Resource, props.Outputs.Single().Resource);
            Assert.AreEqual(RenderLoadAction.Load, props.Outputs.Single().Load);
        }
    }

    [TestMethod]
    public void WorldForegroundDoesNotRelaxReferenceReplayOrAllowMixedColorModes()
    {
        foreach (var shape in new[] { Shape() with { ForegroundWorld = false },
            Shape() with { ForegroundReplay = false }, Shape() with { VolumeOptical = true },
            Shape() with { Optical = false }, Shape() with { FollowOn = true },
            Shape() with { TransparentPropsAfterSky = true, Props = false },
            Shape() with { TransparentPropsAfterSky = true, ForegroundWorld = false,
                Near = ShadowPassKind.Disabled, Far = ShadowPassKind.Disabled } })
            Assert.IsFalse(GpuPassPlan.TryCreate(shape, out _), shape.ToString());
    }
}

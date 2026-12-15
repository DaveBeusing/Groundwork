using System.Collections.Immutable;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class OpticalPassPlanTests
{
    private static GpuPassShape OpticalShape() => new(163, 97, 4096,
        Scene: true, Sky: true, Props: true, FollowOn: false,
        ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true,
        SkyAfterOpaque: true, Optical: true);

    [TestMethod]
    public void OpticalFrameWritesHdrThenComposesOnceIntoDistinctPresentationColor()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(OpticalShape(), out var plan));
        Assert.IsNotNull(plan);
        CollectionAssert.AreEqual(new[] { GpuPassPlan.Clear, GpuPassPlan.FarShadow,
            GpuPassPlan.Terrain, GpuPassPlan.Props, GpuPassPlan.OpticalComposite,
            GpuPassPlan.Copy, GpuPassPlan.Present, GpuPassPlan.Readback },
            plan.Passes.Select(pass => pass.Id).ToArray());
        var hdr = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba32Float);
        var final = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba8Unorm);
        var depth = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Depth32Float &&
            resource.Extent.Class == RenderExtentClass.FrameTexture);
        Assert.AreNotEqual(final.Id, hdr.Id);
        Assert.AreNotEqual(final.Allocation, hdr.Allocation);
        Assert.AreEqual(new RenderResourceId(1, 1), final.Id);
        Assert.AreEqual(new RenderResourceId(2, 1), depth.Id);
        Assert.AreEqual(RenderResourceState.ShaderRead, hdr.ImportedRanges.Single().State);
        Assert.IsFalse(hdr.ImportedRanges.Single().Initialized);
        Assert.AreEqual(RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead, hdr.Usage);
        Assert.AreNotEqual(RenderResourceUsage.None, depth.Usage & RenderResourceUsage.ShaderRead);
        var clear = plan.Passes.Single(pass => pass.Id == GpuPassPlan.Clear);
        Assert.IsTrue(clear.Outputs.Any(output => output.Resource == hdr.Id && output.Load == RenderLoadAction.Clear));
        Assert.IsTrue(clear.Outputs.Any(output => output.Resource == depth.Id && output.Load == RenderLoadAction.Clear));
        foreach (var opaque in plan.Passes.Where(pass => pass.Id == GpuPassPlan.Terrain || pass.Id == GpuPassPlan.Props))
        {
            Assert.IsTrue(opaque.Outputs.Any(output => output.Resource == hdr.Id));
            Assert.IsFalse(opaque.Outputs.Any(output => output.Resource == final.Id));
        }
        var composite = plan.Passes.Single(pass => pass.Id == GpuPassPlan.OpticalComposite);
        CollectionAssert.AreEquivalent(new[] { new RenderPassInput(hdr.Id, new(0, 1), RenderResourceState.ShaderRead),
            new RenderPassInput(depth.Id, new(0, 1), RenderResourceState.ShaderRead) }, composite.Inputs.ToArray());
        var result = composite.Outputs.Single();
        Assert.AreEqual(final.Id, result.Resource);
        Assert.AreEqual(RenderLoadAction.Discard, result.Load);
        Assert.AreEqual(RenderWriteCoverage.Complete, result.Coverage);
        Assert.AreEqual(RenderStoreAction.Store, result.Store);
        Assert.IsTrue(plan.Passes.Single(pass => pass.Id == GpuPassPlan.Copy).Inputs
            .Any(input => input.Resource == final.Id));
        Assert.IsFalse(plan.Passes.Any(pass => pass.Id == GpuPassPlan.Sky));
        Assert.AreEqual(3, plan.Resources.Count(resource => resource.Extent.Class == RenderExtentClass.FrameTexture));
        Assert.IsTrue(plan.Resources.Where(resource => resource.Extent.Class == RenderExtentClass.FrameTexture)
            .All(resource => resource.Extent == hdr.Extent));
        Assert.AreEqual(GpuPassPlan.OpticalComposite.Value, plan.Passes.Max(pass => pass.Id.Value));
        Assert.AreEqual(new RenderPassId(11), GpuPassPlan.TransparentProps);
    }

    [TestMethod]
    public void OpticalSkyOnlyStillInitializesFiniteHdrAndCanonicalDepth()
    {
        var shape = OpticalShape() with { Scene = false, Props = false, GeometryBytes = 0,
            Near = ShadowPassKind.Disabled, Far = ShadowPassKind.Disabled, Readback = false };
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        CollectionAssert.AreEqual(new[] { GpuPassPlan.Clear, GpuPassPlan.OpticalComposite, GpuPassPlan.Present },
            plan.Passes.Select(pass => pass.Id).ToArray());
        Assert.HasCount(3, plan.Resources);
        Assert.HasCount(2, plan.Passes[0].Outputs);
        Assert.HasCount(2, plan.Passes[1].Inputs);
    }

    [TestMethod]
    public void LegacyShapeRetainsItsSkyRouteAndTwoFrameAttachments()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(OpticalShape() with { Optical = false }, out var plan));
        Assert.IsNotNull(plan);
        Assert.IsFalse(plan.Passes.Any(pass => pass.Id == GpuPassPlan.OpticalComposite));
        Assert.IsTrue(plan.Passes.Any(pass => pass.Id == GpuPassPlan.Sky));
        Assert.IsFalse(plan.Resources.Any(resource => resource.Format == RenderResourceFormat.Rgba32Float));
        Assert.AreEqual(2, plan.Resources.Count(resource => resource.Extent.Class == RenderExtentClass.FrameTexture));
        var depth = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Depth32Float &&
            resource.Extent.Class == RenderExtentClass.FrameTexture);
        Assert.AreEqual(RenderResourceUsage.None, depth.Usage & RenderResourceUsage.ShaderRead);
    }

    [TestMethod]
    public void OpticalRejectsLegacyReuseFusionAndIncompleteCompositionBranches()
    {
        var shape = OpticalShape();
        foreach (var invalid in new[] { shape with { Sky = false }, shape with { SkyAfterOpaque = false },
            shape with { SkyReplacesColorClear = true }, shape with { SkyInitializesColor = true },
            shape with { PreserveColor = true }, shape with { FollowOn = true },
            shape with { TransparentPropsAfterSky = true }, shape with { Readback = false, Present = false } })
            Assert.IsFalse(GpuPassPlan.TryCreate(invalid, out _), invalid.ToString());
    }

    [TestMethod]
    public void OpticalExtentCapIsCheckedBeforeAllocatingDeclarations()
    {
        var shape = OpticalShape() with { Width = 1920, Height = 1080 };
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out _));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Width = 1080, Height = 1920 }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Width = 1921 }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Width = 0 }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Width = RenderPlanLimits.TextureDimension + 1, Height = 1 }, out _));
    }

    [TestMethod]
    public void OpticalReadsRequireCurrentInitializedMatchingFrameResources()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(OpticalShape(), out var plan));
        Assert.IsNotNull(plan);
        var hdr = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba32Float);
        var hdrIndex = plan.Resources.IndexOf(hdr);
        var mismatch = plan.Resources.SetItem(hdrIndex, hdr with { Extent = hdr.Extent with { Width = hdr.Extent.Width + 1 } });
        Assert.IsFalse(RenderPlanValidator.TryValidate(new(mismatch, plan.Passes), out _, out _));
        var clearIndex = Array.FindIndex(plan.Passes.ToArray(), pass => pass.Id == GpuPassPlan.Clear);
        var clear = plan.Passes[clearIndex];
        var missingInitialization = plan.Passes.SetItem(clearIndex,
            clear with { Outputs = clear.Outputs.Where(output => output.Resource != hdr.Id).ToImmutableArray() });
        Assert.IsFalse(RenderPlanValidator.TryValidate(new(plan.Resources, missingInitialization), out _, out _));
    }
}

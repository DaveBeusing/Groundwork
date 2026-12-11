using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeOpticalPassPlanTests
{
    private static GpuPassShape Shape() => new(163, 97, 4096,
        Scene: true, Sky: true, Props: true, FollowOn: false,
        ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true,
        SkyAfterOpaque: true, Optical: true, VolumeOptical: true);

    [TestMethod]
    public void VolumeDrawsOriginalOpaqueAndSkyIntoDistinctUnormFallbackBeforeComposite()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape(), out var plan));
        Assert.IsNotNull(plan);
        CollectionAssert.AreEqual(new[] { GpuPassPlan.Clear, GpuPassPlan.FarShadow,
            GpuPassPlan.Terrain, GpuPassPlan.Props, GpuPassPlan.Sky, GpuPassPlan.OpticalComposite,
            GpuPassPlan.Copy, GpuPassPlan.Present, GpuPassPlan.Readback },
            plan.Passes.Select(pass => pass.Id).ToArray());
        Assert.IsFalse(plan.Resources.Any(resource => resource.Format == RenderResourceFormat.Rgba32Float));
        var final = plan.Resources.Single(resource => resource.Id == new RenderResourceId(1, 1));
        var fallback = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba8Unorm && resource.Id != final.Id);
        Assert.AreNotEqual(final.Allocation, fallback.Allocation);
        Assert.AreEqual(RenderResourceState.ShaderRead, fallback.ImportedRanges.Single().State);
        Assert.AreEqual(RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead, fallback.Usage);
        foreach (var id in new[] { GpuPassPlan.Clear, GpuPassPlan.Terrain, GpuPassPlan.Props, GpuPassPlan.Sky })
        {
            var pass = plan.Passes.Single(pass => pass.Id == id);
            Assert.IsTrue(pass.Outputs.Any(output => output.Resource == fallback.Id));
            Assert.IsFalse(pass.Outputs.Any(output => output.Resource == final.Id));
        }
        var depth = plan.Resources.Single(resource => resource.Id == new RenderResourceId(2, 1));
        var composite = plan.Passes.Single(pass => pass.Id == GpuPassPlan.OpticalComposite);
        CollectionAssert.AreEquivalent(new[] { new RenderPassInput(fallback.Id, new(0, 1), RenderResourceState.ShaderRead),
            new RenderPassInput(depth.Id, new(0, 1), RenderResourceState.ShaderRead) }, composite.Inputs.ToArray());
        Assert.AreEqual(final.Id, composite.Outputs.Single().Resource);
        Assert.AreEqual(RenderWriteCoverage.Complete, composite.Outputs.Single().Coverage);
    }

    [TestMethod]
    public void VolumeRequiresCompleteOpaqueProfileAndRejectsLegacyReuseOrPartialBranches()
    {
        var shape = Shape();
        foreach (var invalid in new[] { shape with { Optical = false }, shape with { Scene = false, Props = false, GeometryBytes = 0,
                Near = ShadowPassKind.Disabled, Far = ShadowPassKind.Disabled },
            shape with { Sky = false }, shape with { SkyAfterOpaque = false }, shape with { PreserveColor = true },
            shape with { SkyInitializesColor = true }, shape with { SkyReplacesColorClear = true },
            shape with { FollowOn = true }, shape with { TransparentPropsAfterSky = true } })
            Assert.IsFalse(GpuPassPlan.TryCreate(invalid, out _), invalid.ToString());
    }

    [TestMethod]
    public void ReferenceHdrProfileKeepsItsSeparateFormatAndNoLegacySkyPass()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape() with { VolumeOptical = false }, out var plan));
        Assert.IsNotNull(plan);
        Assert.IsTrue(plan.Resources.Any(resource => resource.Format == RenderResourceFormat.Rgba32Float));
        Assert.IsFalse(plan.Passes.Any(pass => pass.Id == GpuPassPlan.Sky));
    }
}

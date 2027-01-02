using System.Collections.Immutable;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed partial class PropMaterialPlanTests
{
    [TestMethod]
    public void PropOnlyMaterialsDeclareTheirConstantsAndMapsOnThePropPass()
    {
        var shape = Shape(terrain: false, fused: false);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        var terrain = plan.Passes.Single(pass => pass.Id == GpuPassPlan.Terrain);
        var props = plan.Passes.Single(pass => pass.Id == GpuPassPlan.Props);
        Assert.IsTrue(terrain.Inputs.IsEmpty);
        Assert.HasCount(2, props.Inputs);
        var constants = plan.Resources.Single(resource => resource.Extent.Class == RenderExtentClass.Buffer);
        Assert.AreEqual(GpuPropMaterialSet.PayloadBytes, constants.Extent.Width);
        Assert.IsTrue(props.Inputs.Any(input => input.Resource == constants.Id));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Props = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Scene = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { PropMaterialConstants = false }, out _));
    }

    [TestMethod]
    public void SharedMaterialTexturesAreImportedOnceAndDeclaredForBothConsumers()
    {
        var shape = Shape(terrain: true, fused: false);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        var map = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba8UnormSrgb);
        var terrain = plan.Passes.Single(pass => pass.Id == GpuPassPlan.Terrain);
        var props = plan.Passes.Single(pass => pass.Id == GpuPassPlan.Props);
        Assert.HasCount(2, terrain.Inputs);
        Assert.HasCount(2, props.Inputs);
        Assert.IsTrue(terrain.Inputs.Any(input => input.Resource == map.Id));
        Assert.IsTrue(props.Inputs.Any(input => input.Resource == map.Id));
        Assert.AreEqual(2, plan.Resources.Count(resource => resource.Extent.Class == RenderExtentClass.Buffer));
    }

    [TestMethod]
    public void FusedOpaquePassRetainsBothMaterialReadsAndDeduplicatesMaps()
    {
        Assert.IsTrue(GpuPassPlan.TryCreate(Shape(terrain: true, fused: true), out var plan));
        Assert.IsNotNull(plan);
        var opaque = plan.Passes.Single(pass => pass.Id == GpuPassPlan.OpaquePropsWithSky);
        Assert.HasCount(3, opaque.Inputs);
        Assert.AreEqual(opaque.Inputs.Length, opaque.Inputs.Distinct().Count());
    }

    [TestMethod]
    public void PropsThatReceiveShadowsDeclareBothMaps()
    {
        var shape = new GpuPassShape(64, 64, 64, true, false, true, false, ShadowPassKind.Draw, ShadowPassKind.Cached, true, false);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plain));
        Assert.IsEmpty(plain!.Passes.Single(static pass => pass.Id == GpuPassPlan.Props).Inputs);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { PropsReceiveShadows = true }, out var plan));
        Assert.HasCount(2, plan!.Passes.Single(static pass => pass.Id == GpuPassPlan.Props).Inputs);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { PropsReceiveShadows = true, Props = false }, out _));
    }

    [TestMethod]
    public void PropShadowsDeclareTheMaterialMapsOnlyOnDrawnShadowPasses()
    {
        var shape = Shape(terrain: false, fused: false) with { Near = ShadowPassKind.Draw, Far = ShadowPassKind.Cached };
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var terrainOnly));
        Assert.IsTrue(terrainOnly!.Passes.Single(pass => pass.Id == GpuPassPlan.NearShadow).Inputs.IsEmpty);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { PropShadows = true }, out var plan));
        var map = plan!.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba8UnormSrgb);
        Assert.AreEqual(map.Id, plan.Passes.Single(pass => pass.Id == GpuPassPlan.NearShadow).Inputs.Single().Resource);
        Assert.IsFalse(plan.Passes.Any(pass => pass.Id == GpuPassPlan.FarShadow));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with
        {
            PropShadows = true, Props = false, PropMaterialConstants = false, MaterialMaps = default,
        }, out _));
    }

    private static GpuPassShape Shape(bool terrain, bool fused) => new(64, 64, 0,
        Scene: true, Sky: fused, Props: true, FollowOn: false,
        ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: false, Present: true,
        MaterialConstants: terrain,
        MaterialMaps: ImmutableArray.Create(new GpuFrameTextureImport(RenderResourceFormat.Rgba8UnormSrgb, 2, 2)),
        SkyAfterOpaque: fused, SkyReplacesColorClear: fused, PropMaterialConstants: true);
}

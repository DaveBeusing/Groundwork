using System.Collections.Immutable;
using System.Reflection;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class GpuPassPlanCacheTests
{
    private delegate ValidatedRenderPlan? LookupPlan(GpuDevice owner, in GpuPassShape shape);
    private static readonly LookupPlan Lookup = typeof(GpuDevice)
        .GetMethod("GetPassPlan", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<LookupPlan>();

    [TestMethod]
    public void WarpPassPlanCacheKeepsStableAndAlternatingFullKeys()
    {
        using var gpu = Create();
        var shapes = Enumerable.Range(0, 8).Select(index => Shape(64 + index)).ToArray();
        var plans = shapes.Select(shape => RequirePlan(gpu, shape)).ToArray();
        foreach (var slot in new[] { 0, 1, 7 })
        for (var repeat = 0; repeat < 32; repeat++)
            Assert.AreSame(plans[slot], Lookup(gpu, shapes[slot]));

        for (var repeat = 0; repeat < 32; repeat++)
        foreach (var slot in new[] { 7, 0, 1, 7, 1, 0 })
            Assert.AreSame(plans[slot], Lookup(gpu, shapes[slot]));
        AssertIdle(gpu);
    }

    [TestMethod]
    public void WarpPassPlanCacheRejectsInvalidKeysAndPreservesRingReplacement()
    {
        using var gpu = Create();
        var shapes = Enumerable.Range(0, 9).Select(index => Shape(64 + index)).ToArray();
        var plans = shapes.Take(8).Select(shape => RequirePlan(gpu, shape)).ToArray();
        GpuPassShape[] invalid =
        [
            shapes[7] with { Width = 0 },
            shapes[7] with { Height = 0 },
            shapes[7] with { GeometryBytes = -1 },
            shapes[7] with { Near = (ShadowPassKind)255 },
            shapes[7] with { Readback = false, Present = false },
            shapes[7] with { Scene = false, Props = true },
            shapes[7] with { MaterialMaps = [new(RenderResourceFormat.Rgba8Unorm, 4, 4)] },
        ];
        foreach (var shape in invalid)
        {
            Assert.IsNull(Lookup(gpu, shape));
            Assert.IsNull(Lookup(gpu, shape));
            Assert.AreSame(plans[7], Lookup(gpu, shapes[7]));
            Assert.AreSame(plans[0], Lookup(gpu, shapes[0]));
        }

        // Hits and rejected keys must not advance the eight-entry insertion ring.
        var ninth = RequirePlan(gpu, shapes[8]);
        Assert.AreSame(plans[1], Lookup(gpu, shapes[1]));
        Assert.AreSame(plans[7], Lookup(gpu, shapes[7]));
        var replacedZero = RequirePlan(gpu, shapes[0]);
        Assert.AreNotSame(plans[0], replacedZero);
        Assert.AreSame(replacedZero, Lookup(gpu, shapes[0]));
        Assert.AreSame(ninth, Lookup(gpu, shapes[8]));
        Assert.AreNotSame(plans[1], RequirePlan(gpu, shapes[1]));
        AssertIdle(gpu);
    }

    [TestMethod]
    public void WarpPassPlanCacheChecksEveryPortableShapeField()
    {
        using var gpu = Create();
        var pairIndex = 0;
        foreach (var (first, second) in KeyPairs())
        {
            // Unique extents make both entries new in this pair. They are inserted
            // consecutively, so the existing ring cannot evict either during hits.
            var width = 64 + pairIndex++ * 2;
            var left = first with { Width = width };
            var right = second with { Width = second.Width == first.Width ? width : width + 1 };
            var leftPlan = RequirePlan(gpu, left);
            var rightPlan = RequirePlan(gpu, right);
            Assert.AreNotSame(leftPlan, rightPlan);
            for (var repeat = 0; repeat < 8; repeat++)
            {
                Assert.AreSame(leftPlan, Lookup(gpu, left));
                Assert.AreSame(rightPlan, Lookup(gpu, right));
            }
        }
        AssertIdle(gpu);
    }

    [TestMethod]
    public void WarpPassPlanCachePreservesMaterialArrayIdentityInTheFullKey()
    {
        using var gpu = Create();
        ImmutableArray<GpuFrameTextureImport> maps = [new(RenderResourceFormat.Rgba8Unorm, 4, 4)];
        ImmutableArray<GpuFrameTextureImport> sameContents = [new(RenderResourceFormat.Rgba8Unorm, 4, 4)];
        var shape = Shape(64) with { MaterialConstants = true, MaterialMaps = maps };
        var original = RequirePlan(gpu, shape);
        Assert.AreSame(original, Lookup(gpu, shape with { MaterialMaps = maps }));
        var distinctArray = shape with { MaterialMaps = sameContents };
        var distinctPlan = RequirePlan(gpu, distinctArray);
        Assert.AreNotSame(original, distinctPlan);
        Assert.AreSame(original, Lookup(gpu, shape));
        Assert.AreSame(distinctPlan, Lookup(gpu, distinctArray));

        var noMaps = shape with { MaterialMaps = default };
        var emptyMaps = shape with { MaterialMaps = ImmutableArray<GpuFrameTextureImport>.Empty };
        var defaultPlan = RequirePlan(gpu, noMaps);
        var emptyPlan = RequirePlan(gpu, emptyMaps);
        Assert.AreNotSame(defaultPlan, emptyPlan);
        Assert.AreSame(defaultPlan, Lookup(gpu, noMaps));
        Assert.AreSame(emptyPlan, Lookup(gpu, emptyMaps));
        AssertIdle(gpu);
    }

    private static IEnumerable<(GpuPassShape First, GpuPassShape Second)> KeyPairs()
    {
        var shape = Shape(64);
        yield return (shape, shape with { Width = 65 });
        yield return (shape, shape with { Height = 49 });
        yield return (shape, shape with { GeometryBytes = 128 });
        yield return (shape, shape with { Scene = false });
        yield return (shape, shape with { Sky = false });
        yield return (shape, shape with { Props = true });
        yield return (shape, shape with { FollowOn = true });
        yield return (shape, shape with { Near = ShadowPassKind.Cached });
        yield return (shape, shape with { Far = ShadowPassKind.Draw });
        yield return (shape, shape with { Readback = false });
        yield return (shape, shape with { Present = false });
        var texture = new GpuFrameTextureImport(RenderResourceFormat.Rgba8Unorm, 4, 4);
        yield return (shape, shape with { Texture = texture });
        yield return (shape with { Texture = texture }, shape with { Texture = texture with { Width = 8 } });
        yield return (shape with { Texture = texture }, shape with { Texture = texture with { Height = 8 } });
        yield return (shape with { Texture = texture }, shape with
            { Texture = texture with { Format = RenderResourceFormat.Rgba8UnormSrgb } });
        yield return (shape, shape with { UserInterface = true });
        yield return (shape, shape with { MaterialConstants = true });
        var material = shape with { MaterialConstants = true };
        yield return (material, material with { MaterialMaps = [texture] });
        yield return (shape, shape with { SkyAfterOpaque = true });
        var props = shape with { SkyAfterOpaque = true, Props = true };
        yield return (props, props with { TransparentPropsAfterSky = true });
        var opaque = shape with { SkyAfterOpaque = true };
        yield return (opaque, opaque with { SkyReplacesColorClear = true });
        var preserved = opaque with { SkyReplacesColorClear = true };
        yield return (preserved, preserved with { PreserveColor = true });
        var skyOnly = opaque with { Scene = false };
        yield return (skyOnly, skyOnly with { SkyInitializesColor = true });
        var mask = shape with { Scene = false, Sky = false, SceneColor = true };
        yield return (mask, mask with { PresentedScene = true });
        var image = mask with { ImageExposure = true, ImageGlow = true };
        yield return (image, image with { PresentedScene = true });
    }

    private static GpuPassShape Shape(int width) => new(width, 48, 0,
        Scene: true, Sky: true, Props: false, FollowOn: false,
        ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: true, Present: true);

    private static ValidatedRenderPlan RequirePlan(GpuDevice gpu, in GpuPassShape shape)
    {
        var plan = Lookup(gpu, shape);
        Assert.IsNotNull(plan);
        return plan;
    }

    private static GpuDevice Create() => new(warp: true, enableDebugLayer: true,
        enableDred: true, deferVolumeTerrainPipeline: true);

    private static void AssertIdle(GpuDevice gpu)
    {
        Assert.IsTrue(gpu.IsIdle, "Plan lookup must not submit native work.");
        Assert.IsNull(gpu.CaptureDred());
    }
}

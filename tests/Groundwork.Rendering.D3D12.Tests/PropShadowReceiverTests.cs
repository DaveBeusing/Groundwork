using System.Diagnostics;
using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpPropSunlightReceivesTerrainShadows(bool far)
    {
        using var f = ShadowReceiver(default);
        var off = f.DrawLit(null, camera => View(camera, far));
        Assert.AreEqual(2UL, f.Gpu.RecordedShadowPasses);
        var on = f.DrawLit(null, camera => View(camera, far) with { PropReceiveShadows = true });
        Assert.AreEqual(1, f.Props.ReadStatistics().Draws);

        // The strip stands between the prop and the sun. Its shadow covers 0.4 m on both sides of the middle.
        var lit = off.ColorAt(32, 32)[0];
        Assert.AreEqual(255 * (.15 + .8 * .8944), lit, 2);
        foreach (var x in far ? new[] { 31, 32 } : new[] { 28, 32, 35 })
        for (var y = 30; y < 35; y++)
            Assert.AreEqual(255 * .15, on.ColorAt(x, y)[0], 2, $"Shadow at {x},{y}.");
        // The prop casts into the same map, but not on itself.
        foreach (var x in far ? new[] { 28 } : new[] { 19, 21, 23 })
        for (var y = 30; y < 35; y++)
            Assert.AreEqual(lit, on.ColorAt(x, y)[0], 1, $"Light at {x},{y}.");
        // Terrain keeps its pixels, though the maps now reach higher.
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
        {
            Assert.AreEqual(off.DepthAt(x, y), on.DepthAt(x, y));
            if (off.DepthAt(x, y) == 1)
                Assert.IsTrue(off.ColorAt(x, y).SequenceEqual(on.ColorAt(x, y)));
        }

        var passes = f.Gpu.RecordedShadowPasses;
        AssertPropUvSamePixels(on, f.DrawLit(null, camera => View(camera, far) with { PropReceiveShadows = true }));
        Assert.AreEqual(passes, f.Gpu.RecordedShadowPasses, "Unchanged maps are reused.");
        // The option needs both the sunlight on props and the maps.
        AssertPropUvSamePixels(off, f.DrawLit(null, camera => View(camera, far)));
        var plain = f.DrawLit(null, camera => View(camera, far) with { TerrainShadows = false });
        AssertPropUvSamePixels(plain, f.DrawLit(null, camera => View(camera, far) with { TerrainShadows = false, PropReceiveShadows = true }));
    }

    [TestMethod]
    public void WarpPropSunlightReceivesShadowsWhileItFades()
    {
        using var f = ShadowReceiver(TimeFade);
        f.Gpu.PropFadeClockForTests = () => 0;
        Draw();
        f.Gpu.PropFadeClockForTests = () => Stopwatch.Frequency / 2;
        var half = Draw();
        f.Gpu.PropFadeClockForTests = () => 2 * Stopwatch.Frequency;
        var full = Draw();
        int shown = 0, hidden = 0;
        for (var y = 20; y < 44; y++)
        for (var x = 19; x < 36; x++)
        {
            if (half.DepthAt(x, y) == 1) { hidden++; continue; }
            shown++;
            // The prop casts its dissolving shadow into the map as well, one frame behind, but not on itself.
            Assert.AreEqual(full.ColorAt(x, y)[0], half.ColorAt(x, y)[0], 1, $"Pixel {x},{y}.");
        }
        Assert.IsGreaterThan(100, shown);
        Assert.IsGreaterThan(100, hidden);

        OffscreenFrame Draw() => f.DrawLit(null, static camera => View(camera, false) with { PropReceiveShadows = true });
    }

    private static VolumeCamera View(VolumeCamera camera, bool far) => camera with
    {
        PropSunlight = true, PropShadows = true,
        Position = far ? new(0, 0, 22) : default,
        FieldOfView = far ? .4f : .8f,
    };

    // A square of 2 m stands 5 m in front of the origin. A terrain strip beside the line of sight keeps the sun off its middle.
    private static PropUvFixture ShadowReceiver(D3D12PropFade fade) => new(true, debug: false,
        terrain: new([new(PropShadowQuad(new(1, 0, -3), new(.4f, 0, 0), new(0, 3, 0)), Vector3.Zero)]),
        cells: world =>
        {
            var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
            var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
                [new(new(1, 1, 2, 40, 20, 24), mesh, mesh) { CastsShadow = true }], fade);
            props.Publish(new(world, 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
                [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
            return props;
        });
}

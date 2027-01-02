using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanPreparesTheSceneBeforeItsWaterReflectsIt(bool foreground)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            Optical: foreground, ForegroundReplay: foreground, ForegroundWorld: foreground, Water: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plain));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Mirror = true }, out var mirrored));
        Assert.HasCount(plain!.Resources.Length + 2, mirrored!.Resources);
        var order = mirrored.Passes.Select(pass => pass.Id).ToArray();
        CollectionAssert.AreEqual(plain.Passes.Select(pass => pass.Id).ToArray(), order.Where(id => id != GpuPassPlan.Mirror).ToArray());
        var index = Array.IndexOf(order, GpuPassPlan.Mirror);
        Assert.AreEqual(GpuPassPlan.Water, order[index + 1]);
        var (mirror, water) = (mirrored.Passes[index], mirrored.Passes[index + 1]);
        // It reads the target that the water blends into, and the water reads every level that it wrote.
        Assert.AreEqual(water.Outputs.Single().Resource, mirror.Inputs[0].Resource);
        foreach (var output in mirror.Outputs)
        {
            Assert.AreEqual(RenderResourceState.UnorderedAccess, output.State);
            Assert.AreEqual(output.Range, water.Inputs.Single(input => input.Resource == output.Resource).Range);
        }
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Water = false, Mirror = true }, out _));
    }

    [TestMethod]
    [DataRow(0f, 320, 192)]
    [DataRow(.4f, 320, 192)]
    [DataRow(.4f, 323, 189)]
    public void WarpSceneOutputWaterReflectsTheSceneLikeTheReference(float wind, int width, int height)
    {
        var diagnostics = new ResourceDiagnostics();
        // The tint keeps the wall below the shoulder of the display curve, so its linear color can be read back.
        var scene = SceneOutputScene() with { Sunlight = null, Tint = new(.5f, .3f, .2f, 1), Fog = null };
        var water = SceneWater(.4) with { Wind = wind };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var bare = Render(null);
        var sky = Render(water);
        AssertPass(false);
        var mirrored = Render(water with { Reflections = true });
        AssertPass(true);
        AssertSameImage(mirrored, Render(water with { Reflections = true }));
        AssertSameImage(sky, Render(water));
        AssertPass(false);
        // A simple sea pays for no reflection.
        var simple = Render(water with { Simple = true });
        AssertSameImage(simple, Render(water with { Simple = true, Reflections = true }));
        AssertPass(false);

        var depth = new float[width * height];
        var color = new Vector3[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            depth[y * width + x] = bare.DepthAt(x, y);
            var behind = bare.ColorAt(x, y);
            color[y * width + x] = new(Linear(behind[0]), Linear(behind[1]), Linear(behind[2]));
        }
        var image = new SceneReflectionImage(SceneReflection.Prepare(scene.VerticalFieldOfView, width, height, scene.NearPlane, scene.FarPlane), depth, color);
        var sea = WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, width, height, scene.NearPlane, scene.FarPlane, null, null);
        int covered = 0, reflecting = 0, apart = 0;
        var worst = 0f;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            Assert.AreEqual(sky.DepthAt(x, y), mirrored.DepthAt(x, y));
            if (WaterSurface.Above(sea, 2 * (x + .5f) / width - 1, 1 - 2 * (y + .5f) / height, depth[y * width + x], image) is not { } pixel)
            {
                Assert.IsFalse(Changed(bare, mirrored, x, y));
                continue;
            }
            covered++;
            var expected = 255 * GpuDevice.EncodeSceneColor(pixel.Color + pixel.Keep * color[y * width + x], 1);
            var drawn = mirrored.ColorAt(x, y);
            var error = 0f;
            for (var channel = 0; channel < 3; channel++) error = MathF.Max(error, MathF.Abs(expected[channel] - drawn[channel]));
            worst = MathF.Max(worst, error);
            if (error > 4) apart++;
            if (Math.Abs(drawn[2] - sky.ColorAt(x, y)[2]) > 10) reflecting++;
        }
        Console.WriteLine($"MIRROR wind={wind} {width}x{height}: covered={covered}; reflecting={reflecting}; apart={apart}; worst={worst:0.0}");
        Assert.IsGreaterThan(5000, covered);
        Assert.IsGreaterThan(1000, reflecting);
        // Rounding may take a ray past the edge of a thing that the reference meets.
        Assert.IsLessThanOrEqualTo(covered / 1000, apart);

        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }

        OffscreenFrame Render(RenderWater? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Water = value }));

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.Mirror, out _));
        }
    }

    [TestMethod]
    public void WarpSceneOutputWaterKeepsTheComputedSkyAfterAFailedReflection()
    {
        const int failed = unchecked((int)0x8007000E);
        var scene = SceneOutputScene();
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false));
        var plain = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene with { Water = SceneWater(.4) }));
        var attempts = 0;
        gpu.MirrorFailureForTests = () =>
        {
            attempts++;
            return failed;
        };
        for (ulong frame = 2; frame < 4; frame++)
            AssertSameImage(plain, GpuDevice.RenderOffscreen(gpu, 96, 64, new(frame, Vector4.UnitW, scene with { Water = SceneWater(.4) with { Reflections = true } })));
        Assert.AreEqual(1, attempts);
        CloseFilteringDevice(gpu);
    }

    [TestMethod]
    public void WarpSceneOutputSessionReflectionsTakeThePipelinesOfTheLastRenderer()
    {
        var frame = WithGlobeWater(WithGlobeClouds(SessionGlobeFrame(125, -.3f)), .3);
        frame = frame with { Scene = frame.Scene!.Value with { Water = frame.Scene.Value.Water!.Value with { Reflections = true } } };
        VerifySessionPipelines((session, trace, last) =>
        {
            using var gpu = SessionGlobeDevice(deviceSession: session, trace: trace);
            var pixels = RenderSessionGlobe(gpu, frame, D3D12OpticalStatus.ReadyRasterForeground);
            if (last)
            {
                session.Dispose();
                CloseFilteringDevice(gpu);
            }
            return pixels;
        }, ("WaterMirror.ps.dxil", 2), ("MirrorDepth.cs.dxil", 1), ("MirrorColor.cs.dxil", 1));
    }
}

using System.Collections.Immutable;
using System.Numerics;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    /// <summary>Waves reflect the lamps, and foam and ice scatter their light. Each pixel must match the sum over all lamps on the CPU.</summary>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    public void WarpLampsOnWaterFollowTheSumOverAllLamps(bool lake, bool ice, bool simple)
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        // The camera stands beside the origin, so lamps and water count from different places.
        var eye = new Vector3(0.3f, 0.2f, 0.1f);
        var scene = SceneOutputScene() with { View = Matrix4x4.CreateTranslation(-eye), Sunlight = LampNight, Fog = null };
        var water = (lake ? SceneLake(.4, 30) : SceneWater(.4)) with { Simple = simple };
        if (ice)
            water = water with { Ice = SceneIce(), Lakes = lake ? new([water.Lakes![0] with { Ice = .9f }]) : null };
        ImmutableArray<RenderLamp> lamps =
        [
            new(new(-1.2f, 0.3f, -2.5f), new(0.5f, 0.3f, 0.1f), 3),
            new(new(0.4f, 0, -1.5f), new(0.05f, 0.1f, 0.2f), 2),
            new(new(1.5f, 0.6f, -3.5f), new(0.3f, 0.6f, 0.3f), 4) { Direction = -Vector3.UnitY, ConeDegrees = 120, InnerConeDegrees = 60 },
            // This one shines below the water and must not light the surface.
            new(new(-0.3f, -0.8f, -2), new(0.3f), 2),
        ];
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var dark = Render(water, []);
        var behind = Render(null, lamps);
        var lit = Render(water, lamps);
        AssertSameImage(lit, Render(water, lamps));
        // The end of all lamps gives back the first picture, and so does a lamp that the image cannot show.
        AssertSameImage(dark, Render(water, []));
        AssertSameImage(dark, Render(water, [new(new(0, 0, 50), new(100), 20)]));

        var grid = new RenderLampGrid();
        grid.Build(lamps.AsSpan(), LampProjection(scene, lit), eye, width, height);
        Assert.AreEqual(lamps.Length, grid.Count);
        var sea = WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, width, height, scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog);
        WaterConstants[] surfaces = lake ? [sea, WaterSurface.PrepareLake(water, 0, scene.View, scene.VerticalFieldOfView, width, height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog)] : [sea];
        int covered = 0, brighter = 0, worst = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var depth = behind.DepthAt(x, y);
            WaterPixel? expected = null;
            foreach (var surface in surfaces)
                if (WaterSurface.Above(surface, 2 * (x + .5f) / width - 1, 1 - 2 * (y + .5f) / height, depth, grid) is { } next)
                    expected = expected is { } under ? new(next.Color + next.Keep * under.Color, next.Keep * under.Keep, MathF.Min(next.Depth, under.Depth)) : next;
            if (expected is not { } pixel)
                continue;
            covered++;
            var ground = behind.ColorAt(x, y);
            var color = GpuDevice.EncodeSceneColor(pixel.Color + pixel.Keep * new Vector3(Linear(ground[0]), Linear(ground[1]), Linear(ground[2])), 1);
            for (var channel = 0; channel < 3; channel++)
            {
                var error = (int)MathF.Ceiling(MathF.Abs(255 * color[channel] - lit.ColorAt(x, y)[channel]));
                worst = Math.Max(worst, error);
                Assert.IsLessThanOrEqualTo(5, error, $"Color at {x},{y}: {color * 255}.");
            }
            if (lit.ColorAt(x, y)[1] > dark.ColorAt(x, y)[1] + 5) brighter++;
        }
        Console.WriteLine($"LAMPS ON WATER lake={lake}; ice={ice}; simple={simple}: covered={covered}; brighter={brighter}; worst={worst}");
        Assert.IsGreaterThan(5000, covered);
        Assert.IsGreaterThan(200, brighter);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderWater? value, ImmutableArray<RenderLamp> shining) => GpuDevice.RenderOffscreen(gpu, width, height,
            new(++sequence, Vector4.UnitW, scene with { Water = value, Lamps = shining }));

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }
    }

    /// <summary>A lamp behind a wall lights the ice beside the wall, and not the ice that the wall hides from it.</summary>
    [TestMethod]
    public void WarpLampShadowsOnWaterFollowTheRays()
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Sunlight = LampNight, Fog = null };
        var edges = new float[RenderIce.Longitudes];
        // Between the floes nothing of the wall may show, because the lamp lights its other side.
        var water = SceneWater(.4) with { Extinction = new(100), Ice = new(new(0, 1, 0), edges, edges, .1f) };
        // The wall stands four metres away, 3.2 m wide and one metre high on both sides of the eye.
        var lamp = new RenderLamp(new(1.2f, .3f, -5), new(2, 1.5f, 1), 12);
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        // The first frame with a shadow comes after water without one, as in a game that lights its first lamp.
        var dark = Render([]);
        var open = Render([lamp]);
        var shaded = Render([lamp with { CastsShadow = true }]);
        Assert.AreEqual(1ul, gpu.RecordedLampShadows);

        var inverse = Matrix4x4.Invert(LampProjection(scene, open), out var found) ? found : default;
        int lit = 0, shade = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (!Changed(dark, open, x, y))
                continue;
            var place = LampPlace(open, inverse, x, y);
            if (place.Y > -.3f || place.Z < -3.9f)
                continue;
            var (passes, near) = LampRay(lamp.Position, place, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, new(1.6f, 1), -4);
            if (near)
                continue;
            var expected = passes ? open : dark;
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(expected.ColorAt(x, y)[channel], shaded.ColorAt(x, y)[channel], 1, $"Pixel {x}, {y} at {place}, open {passes}");
            if (passes) lit++;
            else shade++;
        }
        Console.WriteLine($"LAMP SHADOWS ON WATER: lit={lit}; dark={shade}");
        Assert.IsGreaterThan(100, lit);
        Assert.IsGreaterThan(2000, shade);
        // Without the shadow the frame after it reads the empty atlas again.
        AssertSameImage(open, Render([lamp]));
        AssertSameImage(dark, Render([]));
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(ImmutableArray<RenderLamp> shining) => GpuDevice.RenderOffscreen(gpu, width, height,
            new(++sequence, Vector4.UnitW, scene with { Water = water, Lamps = shining }));
    }
}

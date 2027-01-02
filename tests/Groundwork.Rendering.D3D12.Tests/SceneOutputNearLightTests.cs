using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly RenderNearLight FullNearLight = new(4, .5f, 1);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SceneOutputPlanReadsColorAndShadowsForNearLight(bool foreground)
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true,
            Optical: foreground, ForegroundReplay: foreground, ForegroundWorld: foreground, Water: true, AmbientOcclusion: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var occlusion));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { NearLight = true }, out var plan));
        Assert.IsTrue(occlusion!.Passes.Select(pass => pass.Id).SequenceEqual(plan!.Passes.Select(pass => pass.Id)));
        Assert.HasCount(1, occlusion.Passes.Single(pass => pass.Id == GpuPassPlan.AmbientOcclusion).Inputs);
        Assert.HasCount(4, plan.Passes.Single(pass => pass.Id == GpuPassPlan.AmbientOcclusion).Inputs);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { NearLight = true, CompositeOwnsOpaque = foreground }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { NearLight = true, AmbientOcclusion = false }, out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSceneOutputNearLightMatchesTheReference(bool shadows)
    {
        const int width = 320, height = 192;
        var diagnostics = new ResourceDiagnostics();
        using var gpu = NearLightCornerDevice(diagnostics);
        var toSun = Vector3.Normalize(new(0, 1, 1));
        var scene = SceneOutputScene() with
        {
            Tint = new(.5f, .5f, .5f, 1), Sunlight = new(toSun, new(.8f), new(.15f)), ShadowOrigin = shadows ? new(0, 0, 0) : null,
        };
        ulong sequence = 0;
        var plain = Render(null);
        var drawn = Render(FullNearLight);
        AssertSameImage(drawn, Render(FullNearLight));
        AssertSameImage(plain, Render(FullNearLight with { Strength = 0 }));
        var occluded = Render(null, FullOcclusion);
        // It takes the place of ambient occlusion, and both passes return to it.
        AssertSameImage(drawn, Render(FullNearLight, FullOcclusion));
        AssertSameImage(occluded, Render(null, FullOcclusion));

        var constants = NearLightPass.Prepare(FullNearLight, scene.View, scene.VerticalFieldOfView, width, height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog);
        var (places, rows) = AmbientOcclusion.Reduced(width, height);
        var factors = new Vector3[places * rows];
        var edge = new bool[places * rows];
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < places; x++)
        {
            NearLightPass.Gather(constants, plain.DepthAt, Color, x, y, out var middle, out _);
            edge[y * places + x] = shadows && MathF.Abs(Shade(middle)) < .15f;
            factors[y * places + x] = NearLightPass.Factor(constants, plain.DepthAt, Color, x, y,
                shadows ? (place, _) => Shade(place) > 0 ? 0 : 1 : null);
        }
        int brighter = 0, darker = 0, different = 0, compared = 0;
        for (var y = 4; y < height - 4; y++)
        for (var x = 4; x < width - 4; x++)
        {
            Assert.AreEqual(plain.DepthAt(x, y), drawn.DepthAt(x, y));
            var factor = NearLightPass.Filter(constants, plain.DepthAt, (px, py) => factors[py * places + px], x, y);
            if (factor.X > 1.05f) brighter++;
            if (factor.X < .95f) darker++;
            // The map decides at the edge of a shadow.
            if (Enumerable.Range(0, 25).Any(near => edge[Math.Clamp(y / 2 - 2 + near / 5, 0, rows - 1) * places + Math.Clamp(x / 2 - 2 + near % 5, 0, places - 1)])) continue;
            compared++;
            Assert.AreEqual(plain.ColorAt(x, y)[3], drawn.ColorAt(x, y)[3]);
            var color = 255 * GpuDevice.EncodeSceneColor(factor * Color(x, y), 1);
            // One step of the display value before the effect and one after it, and the same in the light that arrives.
            for (var channel = 0; channel < 3; channel++)
                if (MathF.Abs(color[channel] - drawn.ColorAt(x, y)[channel]) > 3)
                {
                    different++;
                    break;
                }
        }
        Assert.IsGreaterThan(width * height * 3 / 4, compared);
        // A step on the border between two pixels can round to either of them.
        Assert.IsLessThan(compared / 200, different);
        Assert.IsGreaterThan(200, brighter);

        // An odd extent rounds the reduced one up.
        var odd = GpuDevice.RenderOffscreen(gpu, 97, 65, new(++sequence, Vector4.UnitW, scene with { NearLight = FullNearLight }));
        Assert.AreEqual((97, 65), (odd.Width, odd.Height));
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        // How deep a place lies in the shadow of the roof. The camera looks along -Z.
        float Shade(Vector3 place)
        {
            var way = (3 - place.Y) / toSun.Y;
            var hit = new Vector2(place.X, -place.Z + way * toSun.Z);
            return MathF.Min(2 - MathF.Abs(hit.X), 1 - MathF.Abs(hit.Y + .5f));
        }

        Vector3 Color(int x, int y)
        {
            var pixel = plain.ColorAt(x, y);
            return new(Linear(pixel[0]), Linear(pixel[1]), Linear(pixel[2]));
        }

        static float Linear(byte value)
        {
            var display = value / 255f;
            return display <= .04045f ? display / 12.92f : MathF.Pow((display + .055f) / 1.055f, 2.4f);
        }

        OffscreenFrame Render(RenderNearLight? value, RenderAmbientOcclusion? occlusion = null) => GpuDevice.RenderOffscreen(gpu, width, height,
            new(++sequence, Vector4.UnitW, scene with { NearLight = value, AmbientOcclusion = occlusion }));
    }

    [TestMethod]
    public void WarpSceneOutputNearLightFallsBackToAmbientOcclusion()
    {
        using var gpu = NearLightCornerDevice(null);
        var scene = SceneOutputScene();
        var occluded = Render(1, scene with { AmbientOcclusion = FullOcclusion });
        gpu.NearLightFailureForTests = () => unchecked((int)0x8007000E);
        AssertSameImage(occluded, Render(2, scene with { AmbientOcclusion = FullOcclusion, NearLight = FullNearLight }));
        gpu.NearLightFailureForTests = null;
        // The device does not try again.
        AssertSameImage(occluded, Render(3, scene with { AmbientOcclusion = FullOcclusion, NearLight = FullNearLight }));
        CloseFilteringDevice(gpu);

        OffscreenFrame Render(ulong sequence, RenderScene drawn) => GpuDevice.RenderOffscreen(gpu, 96, 64, new(sequence, Vector4.UnitW, drawn));
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputNearLightKeepsTheSky()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: -.15f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: -.15f)) };
        var open = await run.Draw(camera);
        var drawn = await run.Draw(camera with { NearLight = new(8, 1, 1) });
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus);
        Assert.IsTrue(drawn.Snapshot.TryGetPass(GpuPassPlan.ForegroundLegacyAmbientOcclusionApply, out _));
        for (var y = 0; y < open.Pixels.Height; y++)
        for (var x = 0; x < open.Pixels.Width; x++)
        {
            Assert.AreEqual(open.Pixels.DepthAt(x, y), drawn.Pixels.DepthAt(x, y));
            if (open.Pixels.DepthAt(x, y) == 1)
                Assert.IsFalse(Changed(open.Pixels, drawn.Pixels, x, y), $"Sky at {x},{y}.");
        }

        // The sky route releases the color of the foreground. The next foreground gets a new one, maybe at the same address.
        for (var turn = 0; turn < 2; turn++)
        {
            var sky = camera.Sky!.Value;
            var without = await run.Draw(camera with
            {
                NearLight = new(8, 1, 1),
                Sky = sky with { GroundFog = null, Optical = sky.Optical!.Value with { VolumeForeground = false } },
            });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, without.Snapshot.OpticalStatus, $"Refused: {without.Snapshot.VolumeOpticalReason}.");
            var again = await run.Draw(camera with { NearLight = new(8, 1, 1) });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, again.Snapshot.OpticalStatus);
            AssertVolumeAuroraSame(drawn.Pixels, again.Pixels);
        }
    }

    // Gray ground one metre below the camera that ends at a red wall. A roof above the view shades the ground before the wall.
    private static GpuDevice NearLightCornerDevice(ResourceDiagnostics? diagnostics)
    {
        uint up = PackedTerrainNormal.Encode(Vector3.UnitY), facing = PackedTerrainNormal.Encode(Vector3.UnitZ), down = PackedTerrainNormal.Encode(-Vector3.UnitY);
        const uint gray = 0xffc0c0c0, red = 0xff2020ff;
        Vector3[] positions = [new(-8, -1, -1), new(8, -1, -1), new(-8, -1, -6), new(8, -1, -6),
            new(-8, -1, -6), new(8, -1, -6), new(-8, 8, -6), new(8, 8, -6),
            new(-2, 3, .5f), new(2, 3, .5f), new(-2, 3, -1.5f), new(2, 3, -1.5f)];
        var mesh = RenderMesh.CreateWithTerrainNormals(positions, [0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7, 8, 9, 10, 10, 9, 11, 8, 10, 9, 10, 11, 9],
            [gray, gray, gray, gray, red, red, red, red, gray, gray, gray, gray],
            [up, up, up, up, facing, facing, facing, facing, down, down, down, down]);
        var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(mesh, Vector3.Zero)]), resourceDiagnostics: diagnostics,
            skyLookupPrototype: false, skySolarTable: false, sceneColorOutput: new(1, SmoothEdges: false));
        AssertPlanetAdapter(gpu.Adapter, true);
        return gpu;
    }
}

using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly D3D12PropFade TimeFade = new(TimeSpan.FromSeconds(1), 0);

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void WarpPropMaterialFadeDissolvesOverTimeAndEndsOnTheExactOrdinaryImage(bool material, bool mipTail)
    {
        // The clock advances between the steps, not while drawing. The first drawn frame starts the fade.
        double[] seconds = [0, .25, .5, .75, 1, 5];
        var ordinary = Render(default);
        var faded = Render(TimeFade);
        var background = faded[0].Image;
        var previous = 0;
        for (var step = 0; step < seconds.Length; step++)
        {
            Assert.AreEqual(ordinary[step].Statistics, faded[step].Statistics, "A fade changes no upload, draw or instance.");
            var visible = 0;
            var covered = 0;
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    var expected = ordinary[step].Image;
                    var actual = faded[step].Image;
                    if (expected.DepthAt(x, y) == 1f)
                    {
                        Assert.AreEqual(1f, actual.DepthAt(x, y));
                        continue;
                    }
                    covered++;
                    // Every pixel is either the exact prop or the exact background. Nothing is blended.
                    var shown = actual.DepthAt(x, y) != 1f;
                    var source = shown ? expected : background;
                    Assert.AreEqual(source.DepthAt(x, y), actual.DepthAt(x, y));
                    Assert.IsTrue(source.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)), $"Pixel {x},{y} at step {step}.");
                    if (shown) visible++;
                    if (step > 0 && faded[step - 1].Image.DepthAt(x, y) != 1f) Assert.IsTrue(shown, "A shown pixel must stay.");
                }
            Assert.IsGreaterThan(500, covered);
            Assert.AreEqual(Math.Min(1, seconds[step]), visible / (double)covered, .05);
            Assert.IsTrue(visible > previous || step is 0 or 5);
            previous = visible;
            if (seconds[step] >= 1) AssertPropUvSamePixels(ordinary[step].Image, faded[step].Image);
            SavePropUvArtifact(faded[step].Image, $"warp-fade-{(material ? mipTail ? "mip-tail" : "material" : "ordinary")}-{step}");
        }

        (OffscreenFrame Image, D3D12PropStatistics Statistics)[] Render(D3D12PropFade fade)
        {
            using var f = new PropUvFixture(true, propMipTailPreview: mipTail, fade: fade);
            GpuTerrainMaterialSet? cut = null;
            if (material)
            {
                var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [0, 255, 0, 255], [255, 0, 0, 255]);
                f.Upload(f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
                    new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))))[0], texture);
                cut = f.Capture();
            }
            return seconds.Select(second =>
            {
                f.Gpu.PropFadeClockForTests = () => 1000 + (long)(second * Stopwatch.Frequency);
                return (f.Draw(cut), f.Props.ReadStatistics());
            }).ToArray();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpPropMaterialFadeDissolvesOverDistanceBeforeTheRangeEnds(bool material)
    {
        // Model range 40 and radius 2: the fade runs from 18 to 38 m. The prop stands 5 m in front of the start.
        (double Eye, double Share)[] route = [(12, 1), (18, .75), (23, .5), (33.5, 0), (12, 1)];
        var ordinary = Render(default);
        var faded = Render(new(default, .5f));
        for (var step = 0; step < route.Length; step++)
        {
            var (eye, share) = route[step];
            var expected = ordinary[step];
            var actual = faded[step];
            var visible = 0;
            var covered = 0;
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    if (expected.DepthAt(x, y) == 1f) continue;
                    covered++;
                    if (actual.DepthAt(x, y) == 1f) continue;
                    visible++;
                    Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
                    Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)));
                }
            Assert.IsGreaterThan(200, covered);
            Assert.AreEqual(share, visible / (double)covered, .06, $"Eye {eye}");
            if (share == 1) AssertPropUvSamePixels(expected, actual);
        }

        // One device at a time: the live-object report covers the whole process.
        OffscreenFrame[] Render(D3D12PropFade fade)
        {
            using var f = new PropUvFixture(true, fade: fade);
            if (material) f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1));
            // A narrow view keeps enough pixels at every distance.
            return route.Select(point => f.Draw(material ? f.Capture() : null, eyeZ: point.Eye, fieldOfView: .1f)).ToArray();
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void WarpPropMaterialFadeChangesOnlyNewCellsAndContinuesOverReplacement(bool packed)
    {
        var mesh = RenderMesh.Create([new(-.5f, -.5f, 0), new(.5f, -.5f, 0), new(.5f, .5f, 0), new(-.5f, .5f, 0)], [0, 1, 2, 0, 2, 3]);
        PropCellKey left = default, right = new(1, 0, 0);
        var clock = 0L;
        using var gpu = new GpuDevice(true, enableDebugLayer: true, region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
        var props = new D3D12PropCells(new(2, 2, 2, 2, 2), 1, 42, 1, [new(new(1, 1, 1, 40, 20, 24), mesh, mesh)], packed, TimeFade);
        Assert.AreEqual(packed, props.Admission.PackedSelectionEnabled);
        props.Publish(new(Guid.Parse("11111111-3333-5555-7777-999999999999"), 1, 1, 1), [left, right]);
        gpu.PropStream = props;
        gpu.PropFadeClockForTests = () => clock;
        var sequence = 0UL;

        Stage(left, uint.MaxValue);
        Assert.AreEqual((0, 0), Draw(0, draws: 1));
        var (settled, _) = Draw(1, draws: 1);
        Assert.IsGreaterThan(50, settled);

        // The settled cell and the new one share a model, so the group needs one more draw while the new cell fades.
        Stage(right, uint.MaxValue);
        Assert.AreEqual((settled, 0), Draw(2, draws: 2));
        var middle = Draw(2.5, draws: 2);
        Assert.AreEqual(settled, middle.Left);
        Assert.AreEqual(.5, middle.Right / (double)settled, .1);

        // Replacing both cells neither hides the settled one nor restarts the running fade.
        Stage(left, 0xff0000ff);
        Stage(right, 0xff0000ff);
        Assert.AreEqual(middle, Draw(2.5, draws: 2));
        Assert.AreEqual((settled, settled), Draw(3, draws: 1));

        // A cell that left and came back is new again.
        Assert.IsTrue(props.TryEvict(right));
        Assert.AreEqual((settled, 0), Draw(4, draws: 1));
        Stage(right, uint.MaxValue);
        Assert.AreEqual((settled, 0), Draw(4, draws: 2));
        Assert.AreEqual((settled, settled), Draw(6, draws: 1));

        // A cell staged without a fade is complete in its first frame and stays complete.
        Assert.IsTrue(props.TryEvict(right));
        Assert.AreEqual((settled, 0), Draw(7, draws: 1));
        Stage(right, uint.MaxValue, fadeIn: false);
        Assert.AreEqual((settled, settled), Draw(7, draws: 1));
        Assert.AreEqual((settled, settled), Draw(7.1, draws: 1));

        // A replacement without a fade does not end a running fade.
        Assert.IsTrue(props.TryEvict(right));
        Stage(right, uint.MaxValue);
        Assert.AreEqual((settled, 0), Draw(8, draws: 2));
        Stage(right, 0xff0000ff, fadeIn: false);
        Assert.AreEqual(middle, Draw(8.5, draws: 2));

        void Stage(PropCellKey key, uint tint, bool fadeIn = true)
        {
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(key.X * 2 - 1, 0, -5),
                [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, tint)], fadeIn));
        }

        (int Left, int Right) Draw(double seconds, int draws)
        {
            clock = (long)(seconds * Stopwatch.Frequency);
            var view = new VolumeViewIdentity(1, ++sequence, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 4, .1f, 100, Vector4.One, Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
            var image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            Assert.AreEqual(draws, props.ReadStatistics().Draws, $"At {seconds} s.");
            int first = 0, second = 0;
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    if (image.DepthAt(x, y) == 1f) continue;
                    if (x < 32) first++; else second++;
                }
            return (first, second);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpPropMaterialBlendGivesEveryPixelToOneMeshAndCastsOneShadow(bool material)
    {
        // The near mesh is red and the far mesh is green, at the same place. Between 10 and 20 m they share the pixels.
        (double Distance, double Near)[] route = [(8, 1), (12, .8), (15, .5), (18, .2), (22, 0), (15, .5)];
        var blended = Render(true);
        var sharp = Render(false);
        var previous = (Distance: 0.0, Image: blended[0].Image);
        for (var step = 0; step < route.Length; step++)
        {
            var (distance, share) = route[step];
            var (image, statistics) = blended[step];
            var (expected, single) = sharp[step];
            int near = 0, covered = 0;
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    // Depth is the same for both meshes, so a missing pixel or a pixel of the background would show here.
                    Assert.AreEqual(expected.DepthAt(x, y), image.DepthAt(x, y), $"Pixel {x},{y} at {distance} m.");
                    if (!IsProp(expected, x, y))
                    {
                        // The wall behind it, with the shadow. Both meshes together cast the shadow of one.
                        Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(image.ColorAt(x, y)), $"Wall {x},{y} at {distance} m.");
                        continue;
                    }
                    Assert.IsTrue(IsProp(image, x, y));
                    covered++;
                    if (image.ColorAt(x, y)[0] > image.ColorAt(x, y)[1]) near++;
                }
            Assert.IsGreaterThan(image.ColorAt(6, 32)[0] + 40, (int)image.ColorAt(57, 32)[0], "The shadow lies left of the prop.");
            Assert.IsGreaterThan(300, covered);
            Assert.AreEqual(share, near / (double)covered, .06, $"{distance} m");
            var both = share is not 0 and not 1;
            Assert.AreEqual((both ? 2 : 1, both ? 2 : 1), (statistics.Draws, statistics.Instances));
            Assert.AreEqual((1, 1), (single.Draws, single.Instances));
            SavePropUvArtifact(image, $"warp-blend-{(material ? "material" : "ordinary")}-{step}");
            if (distance == previous.Distance) AssertPropUvSamePixels(previous.Image, image);
            if (step == 2) previous = (distance, image);
        }
        Assert.IsGreaterThan(blended[0].Statistics.ShadowInstances, blended[2].Statistics.ShadowInstances);

        static bool IsProp(OffscreenFrame image, int x, int y) => Math.Abs(image.ColorAt(x, y)[0] - image.ColorAt(x, y)[1]) > 20;

        (OffscreenFrame Image, D3D12PropStatistics Statistics)[] Render(bool blend)
        {
            var wall = PropShadowQuad(new(0, 0, -7), new(6, 0, 0), new(0, 6, 0));
            using var f = new PropUvFixture(true, terrain: new([new(wall, Vector3.Zero)]), cells: world =>
            {
                var cells = new D3D12PropCells(new(1, 1, 1, 2, 2), 1, 42, 1, [new(new(1, 65_537, 2, 60, 10, 20), Quad(0xff0000ff), Quad(0xff00ff00))
                {
                    CastsShadow = true,
                    BlendsMeshes = blend,
                    NearAttributes = PropUvAttributes(.25f, 1),
                    FarAttributes = PropUvAttributes(.75f, 1),
                }], new D3D12PropFade(default, .1f));
                cells.Publish(new(world, 1, 1, 1), [default]);
                Assert.AreEqual(PropCellResult.Accepted, cells.TryRequest(default, 1, out var request));
                Assert.AreEqual(PropCellResult.Accepted, cells.TryStage(request, new(0, 0, -5), [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
                return cells;
            });
            if (material) f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1));
            Draw(8); // The first frame prepares the pipelines.
            return route.Select(step => (Draw(step.Distance), f.Props.ReadStatistics())).ToArray();

            OffscreenFrame Draw(double distance) => f.DrawLit(material ? f.Capture() : null, camera => camera with
            {
                Position = new(0, 0, distance - 5),
                FieldOfView = 2 * MathF.Atan(1.6f / (float)distance), // The prop keeps its size.
                PropShadows = true,
            });
        }

        static RenderMesh Quad(uint color) => RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3],
            [color, color, color, color]);
    }

    [TestMethod]
    public void WarpVolumeAuroraForegroundFadingPropsDiscardTheSamePixelsInBothPasses()
    {
        using var f = new PropUvFixture(true, varyingMaskUvs: true, foregroundReference: true, fade: TimeFade);
        f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1));
        f.Gpu.SelectTerrainMaterials(f.Capture(), f.Stream);
        var sky = ForegroundPropSky();
        var legacy = sky with { Optical = null, Aurora = null };
        f.Gpu.PropFadeClockForTests = () => 0;
        GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(legacy));
        f.Gpu.PropFadeClockForTests = () => Stopwatch.Frequency / 2;
        var baseline = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(legacy));
        f.Gpu.ForegroundOpticalReplayForTests = true;
        // The clock moves on between the two passes of one frame only if the recording reads it twice.
        var reads = 0;
        f.Gpu.PropFadeClockForTests = () => reads++ == 0 ? Stopwatch.Frequency / 2 : Stopwatch.Frequency;
        var replay = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(sky));
        Assert.AreEqual(D3D12OpticalStatus.Ready, f.Gpu.OpticalStatusForTests);
        Assert.AreEqual(2, f.Props.ReadStatistics().Draws);
        Assert.AreEqual(1, reads);
        int shown = 0, hidden = 0;
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
            {
                Assert.AreEqual(baseline.DepthAt(x, y), replay.DepthAt(x, y));
                if (x is > 24 and < 40 && y is > 24 and < 40)
                {
                    if (baseline.DepthAt(x, y) < 1) shown++; else hidden++;
                }
            }
        Assert.IsGreaterThan(0, shown);
        Assert.IsGreaterThan(0, hidden);
    }

    /// <summary>Opt-in GPU comparison of settled, dissolving and distance-faded props. See docs/wp16-d3d12-props.md.</summary>
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void OptInPropFadeGpuScreenEmitsPairedSamples()
    {
        var adapter = Environment.GetEnvironmentVariable("GROUNDWORK_WP16_FADE_SCREEN");
        if (string.IsNullOrEmpty(adapter)) Assert.Inconclusive("An explicit GPU measurement window and opt-in are required.");
        Assert.IsTrue(adapter is "Hardware" or "Warp", "The opt-in must be exactly Hardware or Warp.");
        var warp = adapter == "Warp";
        var frames = warp ? 8 : 2000;
        var (width, height) = warp ? (320, 180) : (1920, 1080);
        for (var pair = 0; pair < (warp ? 1 : 5); pair++)
            foreach (var arm in pair % 2 == 0 ? new[] { "off", "settled", "time", "distance" } : ["distance", "time", "settled", "off"])
            {
                var props = FadeScreenProps(arm switch { "off" => default, "distance" => new(default, .9f), _ => TimeFade });
                using var gpu = new GpuDevice(warp, region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
                gpu.PropStream = props;
                // A half finished fade stays half finished, so every sample has the same work.
                var clock = 0L;
                gpu.PropFadeClockForTests = () => clock;
                gpu.EnablePropMeasurements(1);
                List<double> propGpu = [], frameGpu = [], recording = [];
                for (var i = 0; i < frames + 64; i++)
                {
                    if (i == 1) clock = arm == "time" ? Stopwatch.Frequency / 2 : 2 * Stopwatch.Frequency;
                    var sequence = (ulong)i + 1;
                    var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(default));
                    gpu.PropTerrain = new(1, 1, view, default, 1, "props");
                    var camera = new VolumeCamera(view, new(0, 2, 0), -Vector3.UnitZ, Vector3.UnitY, 1.2f, .1f, 200, Vector4.One, Vector4.Zero);
                    Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
                    GpuDevice.RenderOffscreen(gpu, width, height, frame);
                    while (gpu.TryCollectPropMeasurement(out var sample))
                    {
                        if (sample.Sequence <= 64 || sample.PropGpuMicroseconds is not { } prop || sample.FrameGpuMicroseconds is not { } whole) continue;
                        propGpu.Add(prop);
                        frameGpu.Add(whole);
                        recording.Add(sample.DrawRecordingCpuMicroseconds);
                    }
                }
                Assert.IsGreaterThan(frames / 2, propGpu.Count);
                var statistics = props.ReadStatistics();
                Console.WriteLine("PROP FADE SCREEN " + JsonSerializer.Serialize(new
                {
                    pair, arm, adapter = gpu.Adapter.Description, width, height, samples = propGpu.Count, statistics.Draws, statistics.Instances,
                    statistics.UploadBytes, propGpuUs = Percentiles(propGpu), frameGpuUs = Percentiles(frameGpu), drawRecordingCpuUs = Percentiles(recording),
                }));
            }

        static double[] Percentiles(List<double> values)
        {
            values.Sort();
            return [At(.5), At(.95), At(.99)];
            double At(double quantile) => values[(int)Math.Ceiling(quantile * values.Count) - 1];
        }
    }

    // 128 cells with eight overlapping upright quads each, as many cells and instances as the game uses near the ground.
    private static D3D12PropCells FadeScreenProps(D3D12PropFade fade)
    {
        var mesh = RenderMesh.Create([new(-1, 0, 0), new(1, 0, 0), new(1, 4, 0), new(-1, 4, 0)], [0, 1, 2, 0, 2, 3]);
        var props = new D3D12PropCells(new(128, 128, 1024, 1024, 8), 8, 42, 1, Enumerable.Range(1, 4).Select(model =>
            new D3D12PropAsset(new((uint)model, 1, 4.2f, 120, 20, 24), mesh, mesh)).ToArray(), fade);
        var keys = Enumerable.Range(0, 128).Select(i => new PropCellKey(i % 16, i / 16, 0)).ToArray();
        props.Publish(new(Guid.Parse("11111111-3333-5555-7777-999999999999"), 1, 1, 1), keys);
        foreach (var key in keys)
        {
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new((key.X - 8) * 6, 0, -4 - key.Y * 8), Enumerable.Range(0, 8).Select(i =>
                new PropPlacement((uint)i, i % 4, new(i % 4 * 1.5f, 0, i / 4 * 4), Quaternion.Identity, 1, 0xff397b57)).ToArray()));
        }
        return props;
    }
}

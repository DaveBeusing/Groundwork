using System.Numerics;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

// Far props as volumes (#618) on a device.
public sealed partial class PresentationSmokeTests
{
    private static readonly Lazy<(RenderMesh Near, RenderMesh Far, RenderPropVolume Volume)> VolumeTree = new(() => CreateVolumeTree(255));
    private static readonly Lazy<(RenderMesh Near, RenderMesh Far, RenderPropVolume Volume)> LeafyVolumeTree = new(() => CreateVolumeTree(51));

    private static (RenderMesh Near, RenderMesh Far, RenderPropVolume Volume) CreateVolumeTree(byte opacity)
    {
        var near = PropVolumeTests.Crown(opacity);
        // Easy to tell from the near mesh and from the volume.
        var far = RenderMesh.Create(near.Positions, near.Indices, Enumerable.Repeat(0xffff00ffu, near.Positions.Length).ToArray());
        return (near, far, RenderPropVolume.Create(near));
    }

    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(true, 0)]
    [DataRow(false, 25)]
    [DataRow(true, 25)]
    public void WarpPropVolumeShowsThePixelsOfTheReference(bool sky, int lamp)
    {
        var tree = sky ? LeafyVolumeTree.Value : VolumeTree.Value;
        var placement = new PropPlacement(0, 0, new(.3f, -.2f, .1f), Quaternion.CreateFromYawPitchRoll(.7f, .2f, -.1f), .9f, 0xffc0e0ff);
        var sun = Vector3.Normalize(new(.6f, .5f, .5f));
        var tint = new Vector3(255, 224, 192) / 255;
        var origin = new Vector3(0, -2, -5);
        using var f = VolumeFixture(blend: false, enter: 10, exit: 10, placement, tree: tree);
        f.Props.SetFarVolume(1, 65_537, tree.Volume);

        // The far mesh stays until all three textures are on the device.
        for (var frame = 0; frame < 3; frame++)
        {
            var (image, statistics) = Draw(20);
            Assert.AreEqual(0, statistics.FarVolumes);
            Assert.IsGreaterThan(100, Count(image, static (x, y, picture) => picture.ColorAt(x, y)[2] > picture.ColorAt(x, y)[1] + 40));
        }

        var packed = PropInstanceData.Pack(placement, 0);
        static float Part(ulong bits, int shift) => (short)(ushort)(bits >> shift);
        var rotation = Quaternion.Normalize(new(Part(packed.Rotation, 0), Part(packed.Rotation, 16), Part(packed.Rotation, 32), Part(packed.Rotation, 48)));
        var back = Quaternion.Conjugate(rotation);
        foreach (var distance in new double[] { 14, 30, 55 })
        {
            var (image, statistics) = Draw(distance);
            Assert.AreEqual((1, 1, 1), (statistics.FarVolumes, statistics.Draws, statistics.Instances));
            SavePropUvArtifact(image, $"warp-volume-{distance}");
            var eye = new Vector3(0, 0, (float)distance - 5);
            var field = 2 * MathF.Atan(4 / (float)distance);
            var pixel = 2 * MathF.Tan(field / 2) / 64;
            var modelEye = Vector3.Transform(eye - origin - placement.Translation, back) / placement.Scale;
            // The eye of the fixture stands on the axis of the planet.
            var up = Vector3.UnitZ;
            var place = eye + new Vector3(RenderSunlight.EyeOffset, 0);
            var middle = origin + placement.Translation + Vector3.Transform((tree.Volume.Minimum + tree.Volume.Maximum) / 2, rotation) * placement.Scale;
            var light = new RenderSunlight(lamp > 0 ? Vector3.Normalize(place - middle) : sun, new(.8f), new(.2f)) { EyeRangeMeters = lamp };
            var ground = PropSkyLight.GroundLight(up, GroundReflectance, light);
            int covered = 0, outline = 0, wrong = 0;
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    var direction = Vector3.Normalize(new((x + .5f - 32) * pixel, (32 - y - .5f) * pixel, -1));
                    var hit = tree.Volume.Trace(modelEye, Vector3.Transform(direction, back), pixel, RenderPropVolume.PlantOf(packed),
                        Vector3.Transform(light.Direction, back), Vector3.Transform(up, back));
                    var shown = image.DepthAt(x, y) != 1f;
                    if (shown != hit.HasValue)
                    {
                        outline++;
                        continue;
                    }
                    if (hit is not { } expected) continue;
                    covered++;
                    var direct = 1f;
                    if (lamp > 0)
                        direct = lamp * lamp / (lamp * lamp + Vector3.DistanceSquared(place, eye + direction * expected.Distance * placement.Scale));
                    var color = expected.Color * tint * 255 * (sky
                        ? PropSkyLight.Evaluate(expected.Height, Math.Clamp(expected.Light, 0, 1), Math.Clamp(expected.Back, 0, 1),
                            expected.Leaf, up, ground, light, direct)
                        : new(.2f + .8f * direct * Math.Clamp(expected.Light, 0, 1)));
                    var actual = image.ColorAt(x, y);
                    var depth = -direction.Z * expected.Distance * placement.Scale;
                    // The projection of D3D12Renderer: near plane 0.1, far plane 100.
                    var clip = 100 / (100 - .1f) * (1 - .1f / depth);
                    if (Math.Abs(actual[0] - color.X) > 4 || Math.Abs(actual[1] - color.Y) > 4 || Math.Abs(actual[2] - color.Z) > 4 ||
                        Math.Abs(image.DepthAt(x, y) - clip) > 2e-5f) wrong++;
                }
            Assert.IsGreaterThan(300, covered);
            // Texture units filter with fewer digits than the reference, which shows at the threshold.
            Assert.IsLessThanOrEqualTo(covered * .03, outline, $"Outline at {distance} m: {outline} of {covered}.");
            Assert.IsLessThanOrEqualTo(covered * .03, wrong, $"Pixels at {distance} m: {wrong} of {covered}.");
        }

        (OffscreenFrame Image, D3D12PropStatistics Statistics) Draw(double distance) => (f.DrawLit(null, camera => camera with
        {
            Position = new(0, 0, distance - 5),
            FieldOfView = 2 * MathF.Atan(4 / (float)distance), // The tree keeps its size.
            Sunlight = new(sun, new(.8f), new(.2f)) { EyeRangeMeters = lamp },
            PropSunlight = true,
            PropGroundReflectance = sky ? GroundReflectance : null,
            TerrainShadows = false,
        }), f.Props.ReadStatistics());
    }

    [TestMethod]
    [DataRow(12)]
    [DataRow(25)]
    public void WarpPropVolumeReceivesTheShadowsOfTheNearMesh(int distance)
    {
        var sun = Vector3.Normalize(new(.4f, .6f, .7f));
        var middle = new Vector3(0, .6f, -5);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, sun));
        // Terrain far up in the sunlight shades the right half of the tree and stays out of the image.
        var terrain = PropShadowQuad(middle + 14 * sun + 2 * right, 2 * right, 4 * Vector3.Cross(sun, right));
        var placement = new PropPlacement(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue);
        using var far = VolumeFixture(false, 10, 10, placement, tree: LeafyVolumeTree.Value, terrain: terrain);
        using var near = VolumeFixture(false, 60, 60, placement, tree: LeafyVolumeTree.Value, terrain: terrain);
        far.Props.SetFarVolume(1, 65_537, LeafyVolumeTree.Value.Volume);
        for (var frame = 0; frame < 3; frame++)
        {
            Draw(far, true, true);
            Draw(near, true, true);
        }

        var lit = Draw(far, false, false);
        Assert.AreEqual((1, 1), (far.Props.ReadStatistics().FarVolumes, far.Props.ReadStatistics().Draws));
        AssertPropUvSamePixels(Draw(far, false, false, maps: false), Draw(far, true, false, maps: false));
        var shaded = Draw(far, true, false);
        var ambient = Draw(far, false, false, direct: 0);
        int dark = 0, bright = 0, between = 0;
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
            {
                Assert.AreEqual(lit.DepthAt(x, y), shaded.DepthAt(x, y));
                if (lit.DepthAt(x, y) == 1f) continue;
                // Green shows the most.
                var (least, color, most) = (ambient.ColorAt(x, y)[1], shaded.ColorAt(x, y)[1], lit.ColorAt(x, y)[1]);
                Assert.IsTrue(color >= least - 1 && color <= most + 1, $"Pixel {x},{y}: {least} {color} {most}");
                if (most < least + 8) continue;
                // Half a meter on both sides of the edge is not counted.
                var ahead = .1f / (1 - lit.DepthAt(x, y) * .999f);
                var along = Vector3.Dot(new Vector3((x + .5f - 32) / 8 / distance * ahead, 0, distance - 5 - ahead) - middle, right);
                if (along > .5f) { dark++; Assert.AreEqual(least, color, 1, $"Shadow at {x},{y}"); }
                else if (along < -.5f && color > least + 2) bright++;
                if (color > least + 2 && color < most - 2) between++;
            }
        Assert.IsGreaterThan(50, dark);
        Assert.IsGreaterThan(50, bright);
        Assert.IsGreaterThan(5, between);

        // With all options the mean light stays the same where the volume replaces the near mesh.
        var (volume, mesh) = (Mean(Draw(far, true, true)), Mean(Draw(near, true, true)));
        Assert.AreEqual(0, near.Props.ReadStatistics().FarVolumes);
        for (var channel = 0; channel < 3; channel++)
            Assert.AreEqual(1, volume[channel] / mesh[channel], .1, $"Channel {channel}: {volume} instead of {mesh}");

        OffscreenFrame Draw(PropUvFixture f, bool receive, bool sky, bool maps = true, float direct = .8f)
        {
            var image = f.DrawLit(null, camera => camera with
            {
                Position = new(0, 0, distance - 5),
                FieldOfView = 2 * MathF.Atan(4f / distance),
                Sunlight = new(sun, new(direct), new(.2f)),
                PropSunlight = true, PropShadows = true, TerrainShadows = maps, PropReceiveShadows = receive,
                PropGroundReflectance = sky ? GroundReflectance : null,
            });
            SavePropUvArtifact(image, $"warp-volume-shadow-{distance}-{(f == far ? "volume" : "mesh")}-{receive}-{sky}");
            return image;
        }

        static Vector3 Mean(OffscreenFrame image)
        {
            Vector3 sum = default;
            var count = 0;
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    if (image.DepthAt(x, y) == 1f) continue;
                    var color = image.ColorAt(x, y);
                    sum += new Vector3(color[0], color[1], color[2]);
                    count++;
                }
            Assert.IsGreaterThan(200, count);
            return sum / count;
        }
    }

    [TestMethod]
    public void WarpPropVolumeBlendsWithTheNearMesh()
    {
        // Between 10 and 20 m both are drawn. Every pixel then belongs to exactly one of them.
        var blended = Render(blend: true, 10, 20, volume: true);
        var near = Render(blend: false, 40, 40, volume: true);
        var far = Render(blend: false, 10, 10, volume: true);
        int both = 0, fromNear = 0, neither = 0;
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
            {
                var isNear = Same(blended.Image, near.Image, x, y);
                var isFar = Same(blended.Image, far.Image, x, y);
                Assert.IsTrue(isNear || isFar, $"Pixel {x},{y}");
                if (near.Image.DepthAt(x, y) == 1f || far.Image.DepthAt(x, y) == 1f || isNear && isFar) continue;
                both++;
                if (isNear) fromNear++;
                if (blended.Image.DepthAt(x, y) == 1f) neither++;
            }
        Assert.IsGreaterThan(300, both);
        Assert.AreEqual(0, neither);
        Assert.AreEqual(.5, fromNear / (double)both, .08);
        Assert.AreEqual((2, 2, 1), (blended.Statistics.Draws, blended.Statistics.Instances, blended.Statistics.FarVolumes));
        // Shadows keep the meshes.
        var mesh = Render(blend: true, 10, 20, volume: false);
        Assert.AreEqual(mesh.Statistics.ShadowInstances, blended.Statistics.ShadowInstances);
        Assert.AreEqual(mesh.Statistics.ShadowDraws, blended.Statistics.ShadowDraws);

        static bool Same(OffscreenFrame first, OffscreenFrame second, int x, int y) =>
            first.DepthAt(x, y) == second.DepthAt(x, y) && first.ColorAt(x, y).SequenceEqual(second.ColorAt(x, y));

        static (OffscreenFrame Image, D3D12PropStatistics Statistics) Render(bool blend, float enter, float exit, bool volume)
        {
            using var f = VolumeFixture(blend, enter, exit, new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue));
            if (volume) f.Props.SetFarVolume(1, 65_537, VolumeTree.Value.Volume);
            for (var frame = 0; frame < 3; frame++) Draw();
            return (Draw(), f.Props.ReadStatistics());

            OffscreenFrame Draw() => f.DrawLit(null, camera => camera with
            {
                Position = new(0, 0, 10), FieldOfView = .5f, PropSunlight = true, PropShadows = true,
            });
        }
    }

    [TestMethod]
    public void WarpPropVolumeKeepsTheFarMeshOfPlantsThatCouldEncloseTheEye()
    {
        // The change stays ten meters away, and the bounds of this tree reach farther.
        using var f = VolumeFixture(blend: false, 10, 10, new(0, 0, Vector3.Zero, Quaternion.Identity, 3, uint.MaxValue));
        f.Props.SetFarVolume(1, 65_537, VolumeTree.Value.Volume);
        OffscreenFrame image = null!;
        for (var frame = 0; frame < 4; frame++) image = f.DrawLit(null, static camera => camera with { Position = new(0, 4, 7), FieldOfView = 1 });
        Assert.AreEqual((1, 1), (f.Props.ReadStatistics().FarVolumes, f.Props.ReadStatistics().Draws));
        Assert.IsGreaterThan(100, Count(image, static (x, y, picture) => picture.ColorAt(x, y)[2] > picture.ColorAt(x, y)[1] + 40));
    }

    [TestMethod]
    public void WarpPropVolumeWithoutMemoryKeepsTheFarMesh()
    {
        var ordinary = Render(f => { });
        var failed = Render(f =>
        {
            f.Gpu.PropVolumeCreationFailureForTests = () => unchecked((int)0x8007000E);
            f.Props.SetFarVolume(1, 65_537, VolumeTree.Value.Volume);
        });
        AssertPropUvSamePixels(ordinary.Image, failed.Image);
        Assert.AreEqual(0, failed.Statistics.FarVolumes);
        Assert.AreEqual(ordinary.Statistics.Draws, failed.Statistics.Draws);

        static (OffscreenFrame Image, D3D12PropStatistics Statistics) Render(Action<PropUvFixture> prepare)
        {
            using var f = VolumeFixture(blend: false, 10, 10, new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue));
            prepare(f);
            OffscreenFrame image = null!;
            for (var frame = 0; frame < 5; frame++) image = f.DrawLit(null, static camera => camera with { Position = new(0, 0, 15), FieldOfView = .5f });
            return (image, f.Props.ReadStatistics());
        }
    }

    [TestMethod]
    public void WarpVolumeAuroraForegroundPropVolumeKeepsItsDepthInBothPasses()
    {
        using var f = VolumeFixture(blend: false, 10, 10, new(0, 0, new(0, 0, -15), Quaternion.Identity, 1, uint.MaxValue), foreground: true);
        f.Props.SetFarVolume(1, 65_537, VolumeTree.Value.Volume);
        var sky = ForegroundPropSky();
        var legacy = sky with { Optical = null, Aurora = null };
        for (var frame = 0; frame < 3; frame++) GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(legacy));
        var baseline = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(legacy));
        Assert.AreEqual(1, f.Props.ReadStatistics().FarVolumes);
        f.Gpu.ForegroundOpticalReplayForTests = true;
        var replay = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, f.CreateForegroundReferenceFrame(sky));
        Assert.AreEqual(D3D12OpticalStatus.Ready, f.Gpu.OpticalStatusForTests);
        Assert.AreEqual(2, f.Props.ReadStatistics().Draws);
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
                Assert.AreEqual(baseline.DepthAt(x, y), replay.DepthAt(x, y), $"Pixel {x},{y}");
        Assert.IsGreaterThan(20, Count(baseline, static (x, y, picture) => picture.DepthAt(x, y) < 1));
    }

    /// <summary>Opt-in GPU comparison of far meshes and volumes. See docs/architecture/prop-far-volume.md.</summary>
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void OptInPropVolumeGpuScreenEmitsPairedSamples()
    {
        var adapter = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_VOLUME_SCREEN");
        if (string.IsNullOrEmpty(adapter)) Assert.Inconclusive("An explicit GPU measurement window and opt-in are required.");
        Assert.IsTrue(adapter is "Hardware" or "Warp", "The opt-in must be exactly Hardware or Warp.");
        var warp = adapter == "Warp";
        var frames = warp ? 8 : 2000;
        var (width, height) = warp ? (320, 180) : (1920, 1080);
        var tree = VolumeTree.Value;
        for (var pair = 0; pair < (warp ? 1 : 5); pair++)
            foreach (var volume in pair % 2 == 0 ? new[] { false, true } : [true, false])
            {
                // 128 cells with eight trees each, from 12 to 250 m. They fill the width of the image.
                var props = new D3D12PropCells(new(128, 128, 1024, 1024, 8), 8, 42, 1, [new(new(1, 1, 5, 400, 10, 10), tree.Near, tree.Near)]);
                var keys = Enumerable.Range(0, 128).Select(i => new PropCellKey(i % 8, i / 8, 0)).ToArray();
                props.Publish(new(Guid.Parse("11111111-3333-5555-7777-999999999999"), 1, 1, 1), keys);
                foreach (var key in keys)
                {
                    Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
                    Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -12 - key.Y * 15), Enumerable.Range(0, 8).Select(i =>
                        new PropPlacement((uint)i, 0, new((key.X - 3.5f + (i - 3.5f) / 8) * (2.4f + key.Y * 2.4f), -1.7f, i * -1.8f),
                            Quaternion.CreateFromAxisAngle(Vector3.UnitY, i + key.X), 1, uint.MaxValue)).ToArray()));
                }
                if (volume) props.SetFarVolume(1, 1, tree.Volume);
                using var gpu = new GpuDevice(warp, region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
                gpu.PropStream = props;
                gpu.EnablePropMeasurements(1);
                List<double> propGpu = [], frameGpu = [];
                for (var i = 0; i < frames + 64; i++)
                {
                    var sequence = (ulong)i + 1;
                    var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(default));
                    gpu.PropTerrain = new(1, 1, view, default, 1, "props");
                    var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY, 1.2f, .1f, 500, Vector4.One, Vector4.Zero)
                    {
                        Sunlight = new(Vector3.Normalize(new(.6f, .5f, .5f)), new(.8f), new(.2f)), PropSunlight = true,
                    };
                    Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
                    GpuDevice.RenderOffscreen(gpu, width, height, frame);
                    while (gpu.TryCollectPropMeasurement(out var sample))
                    {
                        if (sample.Sequence <= 64 || sample.PropGpuMicroseconds is not { } prop || sample.FrameGpuMicroseconds is not { } whole) continue;
                        propGpu.Add(prop);
                        frameGpu.Add(whole);
                    }
                }
                Assert.IsGreaterThan(frames / 2, propGpu.Count);
                var statistics = props.ReadStatistics();
                Assert.AreEqual(volume ? 1 : 0, statistics.FarVolumes);
                Console.WriteLine("PROP VOLUME SCREEN " + JsonSerializer.Serialize(new
                {
                    pair, volume, adapter = gpu.Adapter.Description, width, height, samples = propGpu.Count, statistics.Draws,
                    statistics.Instances, statistics.NativeBytes, propGpuUs = Percentiles(propGpu), frameGpuUs = Percentiles(frameGpu),
                }));
            }

        static double[] Percentiles(List<double> values)
        {
            values.Sort();
            return [At(.5), At(.95), At(.99)];
            double At(double quantile) => values[(int)Math.Ceiling(quantile * values.Count) - 1];
        }
    }

    // One tree whose foot stands two meters below the eye, five meters behind the origin.
    private static PropUvFixture VolumeFixture(bool blend, float enter, float exit, PropPlacement placement, bool foreground = false,
        (RenderMesh Near, RenderMesh Far, RenderPropVolume Volume)? tree = null, RenderMesh? terrain = null)
    {
        var (near, other, _) = tree ?? VolumeTree.Value;
        return new(true, foregroundReference: foreground, terrain: new([new(terrain ?? RenderMesh.Create([], []), Vector3.Zero)]), cells: world =>
        {
            var cells = new D3D12PropCells(new(1, 1, 1, 2, 2), 1, 42, 1, [new(new(1, 65_537, 5, 90, enter, exit), near, other)
            {
                CastsShadow = true,
                BlendsMeshes = blend,
            }], new D3D12PropFade(default, .1f));
            cells.Publish(new(world, 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, cells.TryRequest(default, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, cells.TryStage(request, new(0, foreground ? 4394 : -2, -5), [placement]));
            return cells;
        });
    }

    private static int Count(OffscreenFrame image, Func<int, int, OffscreenFrame, bool> matches)
    {
        var count = 0;
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
                if (matches(x, y, image)) count++;
        return count;
    }
}

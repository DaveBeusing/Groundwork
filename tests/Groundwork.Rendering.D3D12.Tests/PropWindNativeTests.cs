using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Groundwork.Rendering.Assets;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

// Wind in plants (#617) on a device.
public sealed partial class PresentationSmokeTests
{
    private static readonly PropWindPlant.Plant WindPlant = PropWindPlant.Create(), WindTexturedPlant = PropWindPlant.Create(0x00287838);
    private static readonly PropModel WindModel = new(1, 1, 5, 90, 20, 24);
    private static readonly PropPoint WindCell = new(0, -2, -5);

    private static VolumeCamera WindCamera(VolumeCamera camera) => camera with
    {
        Position = new(-1.5, 0, 4), FieldOfView = 1, PropShadows = true, PropSunlight = true, PropWind = PropWindPlant.Storm,
    };

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void WarpPropMaterialWindMovesThePlantAndItsShadowLikeTheReference(bool receives, bool textured)
    {
        var tree = textured ? WindTexturedPlant : WindPlant;
        var attributes = textured ? tree.Attributes() : null;
        const int size = 256;
        var placement = new PropPlacement(0, 0, new(.3f, .1f, -.2f), Quaternion.CreateFromYawPitchRoll(.9f, .1f, -.15f), 1.1f, uint.MaxValue);
        // The reference uses the rotation that the shader unpacks.
        var packed = PropInstanceData.Pack(placement, 0);
        static float Part(ulong bits, int shift) => (short)(ushort)(bits >> shift);
        var rotation = Quaternion.Normalize(new(Part(packed.Rotation, 0), Part(packed.Rotation, 16), Part(packed.Rotation, 32), Part(packed.Rotation, 48)));
        var half = PropWindPlant.Storm with { Direction = Vector3.Normalize(new(-.3f, .2f, .9f)), Strength = .5f, Seconds = 40.1 };
        var winds = new[] { PropWindPlant.Storm, PropWindPlant.Storm with { Seconds = 13 }, half };
        // One device at a time, because each of them has to end without live objects.
        var calm = Draw(tree.Mesh, null, PropWindPlant.Storm)[0];
        var images = Draw(tree.Mesh, tree.Weights, winds);
        if (receives)
        {
            receives = false;
            var lit = Draw(tree.Mesh, tree.Weights, winds[0])[0];
            receives = true;
            // Leaves with outlines cast and take less shadow. The bound stays above the rounding that the reference allows below.
            Assert.IsGreaterThan(textured ? 20 : 50, Differences(lit, images[0]).Plant, "The moving plant shades itself.");
        }
        if (textured)
        {
            textured = false;
            var plain = Draw(tree.Mesh, tree.Weights, winds[0])[0];
            textured = true;
            Assert.IsGreaterThan(50, Differences(plain, images[0]).Plant, "The moving plant shows its textures.");
        }
        var model = WindModel with { Radius = MathF.Max(WindModel.Radius, tree.Weights.Radius) };
        for (var index = 0; index < winds.Length; index++)
        {
            var (wind, image) = (winds[index], images[index]);
            // A plant that stands still in the shape of the reference.
            var bent = RenderMesh.Create(PropWindPlant.Moved(tree, wind, model, new(-1.5, 0, 4), default, WindCell,
                placement.Translation, rotation), tree.Mesh.Indices, tree.Mesh.Colors);
            var reference = Draw(bent, null, wind)[0];
            var (_, _, covered) = Differences(reference, reference);
            Assert.IsGreaterThan(textured ? 600 : 1000, covered); // Outlines cut a quarter of the leaves.
            var (plant, wall, _) = Differences(reference, image);
            // Rounding moves an edge over a few centers of pixels at most.
            Assert.IsLessThanOrEqualTo(covered * .02, plant, $"Plant at {wind.Seconds}: {plant} of {covered}.");
            Assert.IsLessThanOrEqualTo(covered * .02, wall, $"Shadow at {wind.Seconds}: {wall}.");
            var (movedPlant, movedShadow, _) = Differences(calm, image);
            Assert.IsGreaterThan(covered * .2, movedPlant);
            Assert.IsGreaterThan(30, movedShadow);
        }

        OffscreenFrame[] Draw(RenderMesh near, PropWindWeights? weights, params RenderWind[] winds)
        {
            using var f = WindFixture(near, weights, placement, attributes: attributes);
            return winds.Select(wind =>
            {
                f.DrawLit(null, Camera, size, size);
                return f.DrawLit(null, Camera, size, size); // The shadow follows the last drawn state of the prop.

                VolumeCamera Camera(VolumeCamera camera) => WindCamera(camera) with { PropWind = wind, PropReceiveShadows = receives, PropSurfaces = textured };
            }).ToArray();
        }

        // Other pixels of the plant, other light on the wall behind it, and all pixels of the plant.
        static (int Plant, int Wall, int Covered) Differences(OffscreenFrame first, OffscreenFrame second)
        {
            int plant = 0, wall = 0, covered = 0;
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var near = Math.Min(first.DepthAt(x, y), second.DepthAt(x, y)) < .9938f;
                    var depth = MathF.Abs(first.DepthAt(x, y) - second.DepthAt(x, y)) > 2e-5f;
                    var light = false;
                    for (var channel = 0; channel < 3; channel++) light |= Math.Abs(first.ColorAt(x, y)[channel] - second.ColorAt(x, y)[channel]) > 24;
                    if (near) covered++;
                    if (near && (depth || light)) plant++;
                    if (!near && light) wall++;
                }
            return (plant, wall, covered);
        }
    }

    [TestMethod]
    public void WarpPropMaterialWindChangesNothingWithoutStrengthOrWeights()
    {
        var placement = new PropPlacement(0, 0, default, Quaternion.Identity, 1, uint.MaxValue);
        OffscreenFrame expected;
        int draws;
        using (var plain = WindFixture(WindPlant.Mesh, null, placement))
        {
            expected = Draw(plain, null);
            AssertPropUvSamePixels(expected, Draw(plain, PropWindPlant.Storm));
            draws = plain.Props.ReadStatistics().Draws;
        }
        using (var weighted = WindFixture(WindPlant.Mesh, WindPlant.Weights, placement))
        {
            AssertPropUvSamePixels(expected, Draw(weighted, null));
            AssertPropUvSamePixels(expected, Draw(weighted, PropWindPlant.Storm with { Strength = 0 }));
            Assert.AreEqual(draws, weighted.Props.ReadStatistics().Draws);
        }

        // A device that cannot make the shaders of the wind shows the plants at rest.
        using var failed = WindFixture(WindPlant.Mesh, WindPlant.Weights, placement);
        failed.Gpu.PropWindCreationFailureForTests = () => unchecked((int)0x8007000E);
        AssertPropUvSamePixels(expected, Draw(failed, PropWindPlant.Storm));

        static OffscreenFrame Draw(PropUvFixture f, RenderWind? wind)
        {
            f.DrawLit(null, Camera);
            return f.DrawLit(null, Camera);

            VolumeCamera Camera(VolumeCamera camera) => WindCamera(camera) with { PropWind = wind };
        }
    }

    [TestMethod]
    public void WarpPropMaterialWindKeepsImageAndShadowMapsWhileTimeStandsStill()
    {
        using var f = WindFixture(WindPlant.Mesh, WindPlant.Weights, new(0, 0, default, Quaternion.Identity, 1, uint.MaxValue));
        var seconds = 5.0;
        PlanetVector position = new(-1.5, 0, 4);
        Draw();
        var first = Draw();
        var passes = f.Gpu.RecordedShadowPasses;
        AssertPropUvSamePixels(first, Draw());
        Assert.AreEqual(passes, f.Gpu.RecordedShadowPasses, "A pause keeps both maps.");
        seconds += 1 / 60.0;
        Draw();
        Assert.AreEqual(passes + 2, f.Gpu.RecordedShadowPasses);
        Assert.AreEqual(2, f.Props.ReadStatistics().ShadowDraws);
        seconds -= 1 / 60.0;
        AssertPropUvSamePixels(first, Draw());

        // Beyond NearEnter the plant stands still, so its maps stay as well.
        position = new(0, 0, 18);
        for (var frame = 0; frame < 2; frame++) Draw();
        passes = f.Gpu.RecordedShadowPasses;
        for (var frame = 0; frame < 3; frame++)
        {
            seconds += .1;
            Draw();
        }
        Assert.AreEqual(passes, f.Gpu.RecordedShadowPasses, "Only a plant that moves costs new maps.");

        OffscreenFrame Draw() => f.DrawLit(null, camera => WindCamera(camera) with
        {
            Position = position, PropWind = PropWindPlant.Storm with { Seconds = seconds },
        });
    }

    [TestMethod]
    public void WarpPropMaterialWindFadesInLikeAPlantAtRest()
    {
        var placement = new PropPlacement(0, 0, default, Quaternion.Identity, 1, uint.MaxValue);
        using var moving = WindFixture(WindPlant.Mesh, WindPlant.Weights, placement, TimeFade);
        var full = Draw(moving, 1);
        var half = Draw(moving, .5);
        int shown = 0, all = 0;
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
            {
                if (full.DepthAt(x, y) > .9938f) continue;
                all++;
                if (half.DepthAt(x, y) == full.DepthAt(x, y)) shown++;
            }
        Assert.IsGreaterThan(60, all);
        Assert.IsGreaterThan(all / 4, shown);
        Assert.IsLessThan(all * 3 / 4, shown);

        static OffscreenFrame Draw(PropUvFixture f, double seconds)
        {
            if (f.Sequence == 0)
            {
                f.Gpu.PropFadeClockForTests = () => 0;
                f.DrawLit(null, WindCamera);
            }
            f.Gpu.PropFadeClockForTests = () => (long)(seconds * Stopwatch.Frequency);
            return f.DrawLit(null, WindCamera);
        }
    }

    /// <summary>Opt-in GPU comparison of plants at rest and in the wind. See docs/architecture/prop-wind.md.</summary>
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void OptInPropWindGpuScreenEmitsPairedSamples()
    {
        var adapter = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_WIND_SCREEN");
        if (string.IsNullOrEmpty(adapter)) Assert.Inconclusive("An explicit GPU measurement window and opt-in are required.");
        Assert.IsTrue(adapter is "Hardware" or "Warp", "The opt-in must be exactly Hardware or Warp.");
        var warp = adapter == "Warp";
        var frames = warp ? 8 : 2000;
        var (width, height) = warp ? (320, 180) : (1920, 1080);
        for (var pair = 0; pair < (warp ? 1 : 5); pair++)
            foreach (var windy in pair % 2 == 0 ? new[] { false, true } : [true, false])
            {
                // 64 cells with eight plants each, from 5 to 60 m. Both runs record the shadow maps in every frame.
                var props = new D3D12PropCells(new(64, 64, 512, 512, 2), 8, 42, 1,
                    [new(new(1, 1, 5, 400, 80, 90), WindPlant.Mesh, WindPlant.Mesh) { CastsShadow = true, NearWind = WindPlant.Weights }]);
                var keys = Enumerable.Range(0, 64).Select(static i => new PropCellKey(i % 8, i / 8, 0)).ToArray();
                props.Publish(new(Guid.Parse("11111111-3333-5555-7777-999999999999"), 1, 1, 1), keys);
                foreach (var key in keys)
                {
                    Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
                    Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5 - key.Y * 7), Enumerable.Range(0, 8).Select(i =>
                        new PropPlacement((uint)i, 0, new((key.X - 3.5f + (i - 3.5f) / 8) * (1.4f + key.Y * 1.2f), -1.7f, i * -.8f),
                            Quaternion.CreateFromAxisAngle(Vector3.UnitY, i + key.X), 1, uint.MaxValue)).ToArray()));
                }
                var normal = PackedTerrainNormal.Encode(Vector3.UnitY);
                using var gpu = new GpuDevice(warp, region: new([new(RenderMesh.CreateWithTerrainNormals(
                    [new(-80, -1.7f, 10), new(80, -1.7f, 10), new(80, -1.7f, -90), new(-80, -1.7f, -90)], [0, 1, 2, 0, 2, 3], [],
                    [normal, normal, normal, normal]), Vector3.Zero)]));
                gpu.PropStream = props;
                if (!warp) HoldStableClock(gpu);
                gpu.EnablePropMeasurements(1);
                List<double> propGpu = [], frameGpu = [];
                for (var i = 0; i < frames + 64; i++)
                {
                    var sequence = (ulong)i + 1;
                    var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(default));
                    gpu.PropTerrain = new(1, 1, view, default, 1, "props");
                    var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY, 1.2f, .1f, 500, Vector4.One, Vector4.Zero)
                    {
                        // The sun moves a little in both runs, so that the maps of plants at rest are drawn as well.
                        Sunlight = new(Vector3.Normalize(new(.6f, .5f + (i & 1) * .001f, .5f)), new(.8f), new(.2f)),
                        PropSunlight = true, TerrainShadows = true, PropShadows = true,
                        PropWind = windy ? PropWindPlant.Storm with { Seconds = i / 60.0 } : null,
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
                Console.WriteLine("PROP WIND SCREEN " + JsonSerializer.Serialize(new
                {
                    pair, windy, adapter = gpu.Adapter.Description, width, height, samples = propGpu.Count, statistics.Draws,
                    statistics.Instances, statistics.ShadowDraws, statistics.ShadowInstances, propGpuUs = WindPercentiles(propGpu),
                    frameGpuUs = WindPercentiles(frameGpu),
                }));
            }

        static double[] WindPercentiles(List<double> values)
        {
            values.Sort();
            return [At(.5), At(.95), At(.99)];
            double At(double quantile) => values[(int)Math.Ceiling(quantile * values.Count) - 1];
        }
    }

    // One plant five meters behind the origin, in front of the wall of the shadow tests.
    private static PropUvFixture WindFixture(RenderMesh near, PropWindWeights? weights, PropPlacement placement, D3D12PropFade fade = default,
        CookedVertexAttributes? attributes = null) =>
        new(true, terrain: PropShadowWall(), groundTextures: attributes is null ? null : SurfaceTextures(true), cells: world =>
        {
            var cells = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
                [new(WindModel, near, WindPlant.Mesh)
                {
                    CastsShadow = true, NearWind = weights, NearAttributes = attributes, FarAttributes = attributes,
                    Surface = attributes is null ? null : SurfaceForTests, LeafSurface = attributes is null ? null : LeavesForTests,
                }], fade);
            cells.Publish(new(world, 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, cells.TryRequest(default, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, cells.TryStage(request, WindCell, [placement]));
            return cells;
        });
}

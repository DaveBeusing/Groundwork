using System.Numerics;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void TerrainGrainOffsetFollowsTheOriginWithinOnePeriod()
    {
        Assert.IsTrue(PlanetLocalFrame.Create(default).TryRebase(new PlanetVector(-32, 4100, 256), out var frame));
        var offset = Offset(GrainCamera(frame, 0, true))!.Value;
        foreach (var (canonical, wrapped) in new[]
            { (frame.Origin.X, offset.X), (frame.Origin.Y, offset.Y), (frame.Origin.Z, offset.Z) })
        {
            Assert.IsTrue(wrapped is >= 0 and < 256);
            Assert.AreEqual(0, (canonical - wrapped) % 256, "The offset must differ by whole periods.");
        }
        Assert.IsLessThan(0, frame.Origin.X, "The case must cover a negative origin.");
        Assert.IsNull(Offset(GrainCamera(frame, 0, false)));
        Assert.IsNull(Offset(GrainCamera(frame, 0, true) with { Sunlight = null }), "Grain needs sunlight.");
        Assert.IsNull(Offset(GrainCamera(frame, 0, true) with
        {
            TerrainMaterial = new(Vector3.One, 0, 1, 1, Vector3.Zero, 1),
        }), "A material owns the lanes that carry the offset.");

        static Vector3? Offset(VolumeCamera camera)
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            return frame.Scene!.Value.TerrainGrainOffset;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpTerrainGrainAddsFixedStructureThatFadesWithDistance(bool shadows)
    {
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: Wall(origin));
        var plain = Read(origin, 0, false);
        var grain = Read(origin, 0, true);
        var (plainMean, plainSpread) = Statistics(plain);
        var (grainMean, grainSpread) = Statistics(grain);
        Assert.IsLessThan(1, plainSpread, "The wall without grain is flat.");
        Assert.IsGreaterThan(3, grainSpread, "Grain must be visible at arm's length.");
        Assert.AreEqual(plainMean, grainMean, 0.12 * plainMean, "Grain must keep the brightness of the terrain.");

        // The opacity of the vertex color scales the structure and stays out of the picture.
        Replace(Wall(origin, 0x40ffffffu));
        var weak = Read(origin, 0, true);
        var (weakMean, weakSpread) = Statistics(weak);
        Assert.IsTrue(weakSpread > 1 && weakSpread < 0.4 * grainSpread, $"A quarter of the strength gave {weakSpread} of {grainSpread}.");
        Assert.AreEqual(plainMean, weakMean, 0.04 * plainMean, "Weak grain must keep the brightness of the terrain.");
        Assert.AreEqual(255, (int)weak.ColorAt(80, 48)[3], "The strength reached the opacity of the scene.");
        Replace(Wall(origin, 0x00ffffffu));
        Assert.IsLessThan(1, Statistics(Read(origin, 0, true)).Spread, "Strength 0 must leave the wall flat.");

        // The pattern belongs to the planet, not to the local origin or the period.
        foreach (var target in new[] { new PlanetVector(32, -16, 8), new PlanetVector(-300, 500, 40) })
        {
            Assert.IsTrue(origin.TryRebase(target, out var shifted));
            Replace(Wall(shifted));
            var moved = Read(shifted, 0, true);
            double difference = 0;
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 160; x++)
                    difference += Math.Abs(grain.ColorAt(x, y)[0] - moved.ColorAt(x, y)[0]);
            Assert.IsLessThan(1.0, difference / (96 * 160), $"Grain moved with the origin {target}.");
        }

        // From 900 m a pixel covers every layer, so the picture must not flicker between flat and rough.
        Replace(Wall(origin));
        Assert.IsLessThan(1, Statistics(Read(origin, 900, true)).Spread, "Grain must fade out before it aliases.");
        Assert.IsNull(gpu.CaptureDred());

        void Replace(RenderMeshRegion region)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(region);
            old?.Dispose();
        }

        OffscreenFrame Read(PlanetLocalFrame local, double distance, bool enabled)
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(
                GrainCamera(local, distance, enabled) with { TerrainShadows = shadows }, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }

        static RenderMeshRegion Wall(PlanetLocalFrame local, uint color = uint.MaxValue) => FlatWall(local, color);

        static (double Mean, double Spread) Statistics(OffscreenFrame frame)
        {
            double sum = 0, squares = 0;
            for (var y = 8; y < 88; y++)
                for (var x = 8; x < 152; x++)
                {
                    double value = frame.ColorAt(x, y)[0];
                    sum += value;
                    squares += value * value;
                }
            var mean = sum / (80 * 144);
            return (mean, Math.Sqrt(Math.Max(0, squares / (80 * 144) - mean * mean)));
        }
    }

    [TestMethod]
    public void TerrainGrainCameraAcceptsALightAtTheEyeWithoutShadows()
    {
        var origin = PlanetLocalFrame.Create(default);
        var camera = GrainCamera(origin, 0, true) with { TerrainShadows = true, PropShadows = true, TerrainRock = true, CloudShadows = new(1) };
        var scene = Scene(camera)!.Value;
        Assert.IsNotNull(scene.ShadowOrigin);
        Assert.IsTrue(scene.PropShadows && scene.TerrainRock);
        var lit = Scene(Lamp(camera, 12))!.Value;
        Assert.IsNull(lit.ShadowOrigin, "A light at the eye shows no shadows.");
        Assert.IsFalse(lit.PropShadows);
        Assert.IsNotNull(scene.CloudShadows);
        Assert.IsNull(lit.CloudShadows, "No cloud stands between the eye and its light.");
        foreach (var range in new[] { -1, 0.5f, 1001, float.NaN, float.PositiveInfinity })
            Assert.IsNull(Scene(Lamp(camera, range)), $"A range of {range} m must be rejected.");

        static RenderScene? Scene(VolumeCamera camera) =>
            D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame) ? frame.Scene : null;
    }

    [TestMethod]
    public void WarpTerrainGrainLampFadesWithDistance()
    {
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: RockWall(origin));
        foreach (var grain in new[] { false, true })
            foreach (var meters in new[] { 1.5, 7.5, 31.5 })
            {
                // The lamp sits 25 cm to the right and 30 cm above the eye, and its range is 4 m.
                var squared = meters * meters + 0.25 * 0.25 + 0.3 * 0.3;
                var expected = 0.5 * 255 * (0.2 + 0.8 * meters / Math.Sqrt(squared) * 16 / (16 + squared));
                var camera = Lamp(GrainCamera(origin, meters - 1.5, grain), 4);
                // Strength zero keeps the wall flat on the route of the grain.
                Assert.AreEqual(expected, Read(camera).ColorAt(80, 48)[0], 2.0, $"Wrong light at {meters} m, grain {grain}.");
            }
        // The lamp belongs to the eye, so a new origin of the local frame changes nothing.
        Assert.IsTrue(origin.TryRebase(new PlanetVector(32, -16, 8), out var shifted));
        var before = Read(Lamp(GrainCamera(origin, 0, true), 4));
        var old = gpu.ActiveMeshGeometry;
        gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(RockWall(shifted));
        old?.Dispose();
        var after = Read(Lamp(GrainCamera(shifted, 0, true), 4));
        for (var x = 0; x < 160; x += 20)
            Assert.AreEqual(before.ColorAt(x, 30)[0], (double)after.ColorAt(x, 30)[0], 1.0, "The lamp moved with the origin.");
        Assert.IsNull(gpu.CaptureDred());

        OffscreenFrame Read(VolumeCamera camera)
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }

        static RenderMeshRegion RockWall(PlanetLocalFrame local) => FlatWall(local, 0x00ffffffu);
    }

    [TestMethod]
    public void WarpTerrainGrainRockAddsBedsAndVeins()
    {
        // ABGR. Orange stands for ore, and gray holds no mineral.
        const uint gray = 0xff808080, orange = 0xff205090;
        var origin = PlanetLocalFrame.Create(default);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: FlatWall(origin, gray));
        var plain = Warmth(Read(false));
        var rock = Warmth(Read(true));
        Assert.IsGreaterThan(1.1 * plain.Light, rock.Light, "Beds and cracks must add to the grain.");
        Assert.AreEqual(plain.Mean, rock.Mean, 0.15 * plain.Mean, "Rock must keep the brightness of the terrain.");
        Assert.IsLessThan(0.02, rock.Spread, "Gray rock has no veins.");

        Replace(orange);
        plain = Warmth(Read(false));
        rock = Warmth(Read(true));
        Assert.IsLessThan(0.02, plain.Spread, "Grain alone keeps the color.");
        Assert.IsGreaterThan(0.05, rock.Spread, "Strong colors must break up into veins.");
        Assert.IsLessThan(0.2, rock.Spread, "Veins must stay soft and not become patches of two colors.");

        // Strength zero switches everything off.
        Replace(orange & 0xffffff);
        rock = Warmth(Read(true));
        Assert.IsTrue(rock.Light < 1 && rock.Spread < 0.01, "Strength 0 must leave the wall flat.");
        Assert.IsNull(gpu.CaptureDred());

        void Replace(uint color)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(FlatWall(origin, color));
            old?.Dispose();
        }

        OffscreenFrame Read(bool enabled)
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(
                GrainCamera(origin, 3, true) with { TerrainRock = enabled, Tint = Vector4.One }, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }

        // Mean and spread of the light, and the spread of red against blue.
        static (double Mean, double Light, double Spread) Warmth(OffscreenFrame frame)
        {
            var light = new List<double>();
            var warmth = new List<double>();
            for (var y = 8; y < 88; y++)
                for (var x = 8; x < 152; x++)
                {
                    var color = frame.ColorAt(x, y);
                    light.Add(color[1]);
                    warmth.Add((color[0] - color[2]) / Math.Max(1.0, color[0] + color[2]));
                }
            return (light.Average(), Deviation(light), Deviation(warmth));
        }

        static double Deviation(List<double> values)
        {
            var mean = values.Average();
            return Math.Sqrt(values.Average(value => (value - mean) * (value - mean)));
        }
    }

    private static VolumeCamera Lamp(VolumeCamera camera, float range) =>
        camera with { Sunlight = new(-camera.Forward, new(0.8f), new(0.2f)) { EyeRangeMeters = range } };

    private static RenderMeshRegion FlatWall(PlanetLocalFrame local, uint color)
    {
        var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
        var mesh = RenderMesh.CreateWithTerrainNormals(
            [new(-900, -900, 0), new(900, -900, 0), new(900, 900, 0), new(-900, 900, 0)],
            [0, 1, 2, 0, 2, 3], [color, color, color, color], [normal, normal, normal, normal]);
        return new([new(mesh, local.ToLocal(default))]);
    }

    private static VolumeCamera GrainCamera(PlanetLocalFrame local, double distance, bool grain) =>
        new(new(1, 1, local), new(0.3, 0.2, 1.5 + distance), -Vector3.UnitZ, Vector3.UnitY, 0.65f, .1f, 1000,
            new(.5f, .5f, .5f, 1), Vector4.Zero)
        {
            Sunlight = new(Vector3.Normalize(new(1, 0.4f, 1)), new(0.8f), new(0.2f)),
            TerrainGrain = grain,
        };
}

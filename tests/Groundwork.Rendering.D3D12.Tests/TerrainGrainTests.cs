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

        static RenderMeshRegion Wall(PlanetLocalFrame local, uint color = uint.MaxValue)
        {
            var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
            var mesh = RenderMesh.CreateWithTerrainNormals(
                [new(-900, -900, 0), new(900, -900, 0), new(900, 900, 0), new(-900, 900, 0)],
                [0, 1, 2, 0, 2, 3], [color, color, color, color], [normal, normal, normal, normal]);
            return new([new(mesh, local.ToLocal(default))]);
        }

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

    private static VolumeCamera GrainCamera(PlanetLocalFrame local, double distance, bool grain) =>
        new(new(1, 1, local), new(0.3, 0.2, 1.5 + distance), -Vector3.UnitZ, Vector3.UnitY, 0.65f, .1f, 1000,
            new(.5f, .5f, .5f, 1), Vector4.Zero)
        {
            Sunlight = new(Vector3.Normalize(new(1, 0.4f, 1)), new(0.8f), new(0.2f)),
            TerrainGrain = grain,
        };
}

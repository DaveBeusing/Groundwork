using System.Numerics;
using Groundwork.Core;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const float CliffRadius = 4000;

    [TestMethod]
    public void TerrainCliffsNeedGrainDaylightAndASmallPlanet()
    {
        Assert.IsTrue(PlanetLocalFrame.Create(default).TryRebase(new PlanetVector(-3000, 2500, 900), out var frame));
        var camera = CliffCamera(frame, new(-3000, 2500, 900), true);
        Assert.AreEqual(new Vector4((float)frame.Origin.X, (float)frame.Origin.Y, (float)frame.Origin.Z, CliffRadius),
            Scene(camera)!.Value.TerrainCliffs, "The shader needs the whole origin and not its remainder.");
        Assert.IsNull(Scene(camera with { TerrainCliffRadiusMeters = 0 })!.Value.TerrainCliffs);
        Assert.IsNull(Scene(camera with { TerrainGrain = false })!.Value.TerrainCliffs);
        Assert.IsNull(Scene(camera with { Sunlight = null })!.Value.TerrainCliffs);
        Assert.IsNull(Scene(Lamp(camera, 12))!.Value.TerrainCliffs, "Walls in a cave keep their own structure.");
        Assert.IsNull(Scene(camera with { TerrainMaterial = new(Vector3.One, 0, 1, 1, Vector3.Zero, 1) })!.Value.TerrainCliffs);
        foreach (var radius in new[] { -1, 0.5f, VolumeCamera.MaximumCliffRadiusMeters + 1, float.NaN, float.PositiveInfinity })
            Assert.IsNull(Scene(camera with { TerrainCliffRadiusMeters = radius }), $"A radius of {radius} m must be rejected.");

        static RenderScene? Scene(VolumeCamera camera) =>
            D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame) ? frame.Scene : null;
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void WarpTerrainCliffsGiveDistantWallsStructureThatStaysInPlace(bool shadows, bool textures)
    {
        // With ground textures the opacity names the kind instead of the strength. The third kind is rock, the first one is not.
        var rock = textures ? (uint)GroundTextureSet.Blend(2, 2, 0) << 24 | 0xffffff : uint.MaxValue;
        var other = textures ? (uint)GroundTextureSet.Blend(0, 0, 0) << 24 | 0xffffff : 0xffffff;
        // The wall faces Z. At the first place its plane holds the vertical, at the second one it is level ground.
        PlanetVector wall = new(CliffRadius + 200, 0, 0), ground = new(0, 0, CliffRadius);
        var origin = At(wall);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: Plane(origin, wall, rock),
            groundTextures: textures ? new([.. Enumerable.Repeat(GroundSquares().Textures[1], GroundTextureSet.Count)]) : null);
        var plain = Read(origin, wall, 300, false);
        var cliffs = Read(origin, wall, 300, true);
        var (plainMean, plainSpread) = Light(plain);
        var (mean, spread) = Light(cliffs);
        Assert.IsLessThan(1, plainSpread, "The grain alone leaves a wall at 300 m smooth.");
        Assert.IsGreaterThan(8, spread, "A wall at 300 m must show its ribs and ledges.");
        Assert.AreEqual(plainMean, mean, 0.15 * plainMean, "Cliffs must keep the brightness of the terrain.");
        Assert.AreEqual(255, (int)cliffs.ColorAt(80, 48)[3], "The radius reached the opacity of the scene.");

        // From 4.4 km a pixel covers 30 m, so nearly every structure is smaller than two pixels.
        Assert.IsLessThan(0.3 * spread, Light(Read(origin, wall, 4400, true)).Spread, "Cliffs must fade out before they alias.");

        // The pattern belongs to the planet, not to the local origin.
        var moved = At(new(wall.X - 180, 300, 70));
        Assert.AreNotEqual(origin.Origin, moved.Origin);
        Replace(Plane(moved, wall, rock));
        Assert.IsLessThan(1.0, Difference(cliffs, Read(moved, wall, 300, true)), "Cliffs moved with the origin.");

        Replace(Plane(origin, wall, other));
        Assert.AreEqual(0.0, Difference(Read(origin, wall, 300, false), Read(origin, wall, 300, true)),
            "Ground without rock must leave the wall as it is.");
        var level = At(ground);
        Replace(Plane(level, ground, rock));
        Assert.AreEqual(0.0, Difference(Read(level, ground, 300, false), Read(level, ground, 300, true)),
            "Level ground must stay as it is.");
        Assert.IsNull(gpu.CaptureDred());

        void Replace(RenderMeshRegion region)
        {
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(region);
            old?.Dispose();
        }

        OffscreenFrame Read(PlanetLocalFrame local, PlanetVector place, double distance, bool enabled)
        {
            var camera = CliffCamera(local, new(place.X, place.Y, place.Z + distance), enabled) with { TerrainShadows = shadows, GroundTextures = textures };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 160, 96, frame);
        }

        static PlanetLocalFrame At(PlanetVector place)
        {
            Assert.IsTrue(PlanetLocalFrame.Create(default).TryRebase(place, out var frame));
            return frame;
        }

        static RenderMeshRegion Plane(PlanetLocalFrame local, PlanetVector place, uint color)
        {
            var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
            return new([new(RenderMesh.CreateWithTerrainNormals(
                [new(-3000, -3000, 0), new(3000, -3000, 0), new(3000, 3000, 0), new(-3000, 3000, 0)],
                [0, 1, 2, 0, 2, 3], [color, color, color, color], [normal, normal, normal, normal]), local.ToLocal(place))]);
        }

        static double Difference(OffscreenFrame first, OffscreenFrame second)
        {
            double sum = 0;
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 160; x++)
                    sum += Math.Abs(first.ColorAt(x, y)[0] - second.ColorAt(x, y)[0]);
            return sum / (96 * 160);
        }

        static (double Mean, double Spread) Light(OffscreenFrame frame)
        {
            double sum = 0, squares = 0;
            for (var y = 0; y < 96; y++)
                for (var x = 0; x < 160; x++)
                {
                    double value = frame.ColorAt(x, y)[0];
                    sum += value;
                    squares += value * value;
                }
            var mean = sum / (96 * 160);
            return (mean, Math.Sqrt(Math.Max(0, squares / (96 * 160) - mean * mean)));
        }
    }

    private static VolumeCamera CliffCamera(PlanetLocalFrame local, PlanetVector eye, bool cliffs) =>
        new(new(1, 1, local), eye, -Vector3.UnitZ, Vector3.UnitX, 0.65f, 1, 24_000, new(.5f, .5f, .5f, 1), Vector4.Zero)
        {
            Sunlight = new(Vector3.Normalize(new(1, 0.4f, 1)), new(0.8f), new(0.2f)),
            TerrainGrain = true,
            TerrainCliffRadiusMeters = cliffs ? CliffRadius : 0,
        };
}

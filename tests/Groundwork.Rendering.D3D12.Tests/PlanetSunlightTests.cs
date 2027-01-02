using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void ThePlanetHidesTheSunFromTheValleysFirst()
    {
        var sun = new RenderSunlight(Vector3.UnitX, Vector3.One, default) { PlanetRadiusMeters = 8192 };
        Assert.AreEqual(1f, (sun with { PlanetRadiusMeters = 0 }).PassPlanet(-Vector3.UnitX));
        Assert.AreEqual(1f, sun.PassPlanet(new(8192, 0, 0)));
        Assert.AreEqual(0f, sun.PassPlanet(new(-8192, 0, 0)));
        Assert.AreEqual(0f, sun.PassPlanet(new(0, 8192, 0)));
        // A summit of 800 m still has the full light where the sun sets in the valley.
        Assert.AreEqual(1f, sun.PassPlanet(new(0, 8992, 0)));
        Assert.AreEqual(0f, sun.PassPlanet(Place(-30, 8992)));
        for (var height = 0; height <= 800; height += 200)
        {
            var last = 0f;
            for (var angle = -90; angle <= 90; angle++)
            {
                var part = sun.PassPlanet(Place(angle, 8192 + height));
                Assert.IsTrue(part >= last && part >= sun.PassPlanet(Place(angle, 8192)), $"{angle} degrees, {height} m");
                last = part;
            }
        }

        static Vector3 Place(float angle, float radius) => radius * new Vector3(MathF.Sin(angle * MathF.PI / 180), MathF.Cos(angle * MathF.PI / 180), 0);
    }

    [TestMethod]
    public void APlanetNeedsItsOwnScene()
    {
        var planet = new RenderSunlight(Vector3.UnitZ, Vector3.One, default) { PlanetRadiusMeters = 100 };
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, 0.1f, 100) { Sunlight = planet };
        Assert.IsTrue(scene.IsValid);
        Assert.IsFalse((scene with { World = Matrix4x4.CreateTranslation(1, 0, 0) }).IsValid);
        Assert.IsFalse((scene with { ShadowOrigin = new(0, 0, 0) }).IsValid);
        foreach (var bad in new[] { -1, .5f, float.NaN, float.PositiveInfinity })
            Assert.IsFalse((planet with { PlanetRadiusMeters = bad }).IsValid);
        Assert.IsFalse((planet with { EyeRangeMeters = 10 }).IsValid);
        var camera = new VolumeCamera(new(1, 1, PlanetLocalFrame.Create(default)), default, -Vector3.UnitZ, Vector3.UnitY, 1, 0.1f, 100,
            Vector4.One, Vector4.Zero) { Sunlight = planet };
        Assert.IsFalse(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out _));
        Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera with { Sunlight = planet with { PlanetRadiusMeters = 0 } }, 1, out _));
    }

    [TestMethod]
    public void WarpPlanetShowsLitAndShadedSlopes()
    {
        const int width = 240, height = 160;
        const float radius = 100;
        // Level ground and slopes of 40 degrees towards the sun and away from it, around the edge of the lit side, and one summit.
        (float Angle, float Height, float Tilt, float Row)[] places =
        [
            (30, 0, 0, 20), (30, 0, 40, 0), (30, 0, -40, -20),
            (3, 0, 0, 20), (3, 0, 40, 0), (3, 0, -40, -20),
            (-15, 0, 0, 20), (-15, 0, 40, 0), (-15, 30, 40, -25),
        ];
        var sun = new RenderSunlight(Vector3.UnitX, new(.7f), new(.2f));
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var indices = new List<uint>();
        foreach (var place in places)
        {
            var (center, normal) = (Center(place), Around(place.Angle + place.Tilt));
            var first = (uint)positions.Count;
            foreach (var (x, y) in new[] { (-3, -3), (3, -3), (3, 3), (-3, 3) })
            {
                positions.Add(center + new Vector3(x, y, 0));
                normals.Add(normal);
            }
            indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }
        uint[] triangles = [.. indices];
        Vector3[] vertices = [.. positions];
        var view = Matrix4x4.CreateLookTo(new(0, 0, 300), -Vector3.UnitZ, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(.5f, width / (float)height, 1, 1000);

        Check(sun with { PlanetRadiusMeters = radius });
        // Without the radius nothing hides the sun from the slopes at night.
        Check(sun);

        void Check(RenderSunlight light)
        {
            var mesh = RenderMesh.Create(vertices, triangles, [], [.. normals]);
            using var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true, region: new([new(mesh, Vector3.Zero)]));
            var frame = new RenderFrame(1, new(0, 0, 0, 1), new RenderScene(Matrix4x4.Identity, Vector4.One, view, .5f, 1, 1000) { Sunlight = light });
            Assert.IsTrue(frame.IsValid);
            var image = GpuDevice.RenderOffscreen(gpu, width, height, frame);
            foreach (var place in places)
            {
                var center = Center(place);
                var clip = Vector4.Transform(new Vector4(center, 1), view * projection);
                var (x, y) = ((int)((clip.X / clip.W + 1) * width / 2), (int)((1 - clip.Y / clip.W) * height / 2));
                // At the edge of the lit side half a pixel changes the light, so the place of the pixel counts, not of the slope.
                var drawn = new Vector3(((x + .5f) * 2 / width - 1) * clip.W / projection.M11, (1 - (y + .5f) * 2 / height) * clip.W / projection.M22, center.Z);
                var expected = 255 * (light.Ambient.X + light.Direct.X * light.PassPlanet(drawn) *
                    Math.Max(0, Vector3.Dot(Around(place.Angle + place.Tilt), light.Direction)));
                Assert.AreEqual(expected, image.ColorAt(x, y)[0], 3f, $"{place}, planet {light.PlanetRadiusMeters} m");
            }
            Assert.IsNull(gpu.CaptureDred());
        }

        static Vector3 Around(float angle) => new(MathF.Sin(angle * MathF.PI / 180), 0, MathF.Cos(angle * MathF.PI / 180));
        static Vector3 Center((float Angle, float Height, float Tilt, float Row) place) =>
            (radius + place.Height) * Around(place.Angle) + new Vector3(0, place.Row, 0);
    }
}

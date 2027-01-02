using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly RenderSunlight LampNight = new(Vector3.UnitZ, default, new(0.05f));

    /// <summary>A wall behind a smaller one, turned to each side of the lamp. Each pixel must hold the light that a ray from the lamp
    /// brings, without light behind the small wall and without false shade beside it.</summary>
    [TestMethod]
    [DataRow(1, 0, 0)]
    [DataRow(-1, 0, 0)]
    [DataRow(0, 1, 0)]
    [DataRow(0, -1, 0)]
    [DataRow(0, 0, 1)]
    [DataRow(0, 0, -1)]
    public void WarpLampShadowsOnTerrainFollowTheRays(int x, int y, int z)
    {
        var normal = new Vector3(x, y, z);
        var right = new Vector3(normal.Z, normal.X, normal.Y);
        var up = Vector3.Cross(normal, right);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: Walls());
        // The eye looks past the small wall from the side.
        var eye = 2.4f * right + 0.3f * up + 4 * normal;
        var scene = new RenderScene(Matrix4x4.Identity, new(0.5f, 0.5f, 0.5f, 1),
            Matrix4x4.CreateLookTo(eye, Vector3.Normalize(-0.45f * right - normal), up), 0.9f, 0.1f, 100) { Sunlight = LampNight };
        var lamp = new RenderLamp(0.2f * right + 0.1f * up + 2.5f * normal, new(4, 3, 2), 12) { CastsShadow = true, Id = 7 };
        ulong sequence = 0;

        var picture = Draw(lamp);
        AssertLampRays(picture, scene, lamp, normal, 0, right, up, new(0.5f), 1);
        Assert.AreEqual(1ul, gpu.RecordedLampShadows);

        // A still lamp keeps its map, also while its color changes. A lamp that moves and new ground need a new one.
        AssertPropUvSamePixels(picture, Draw(lamp));
        var dim = lamp with { Color = lamp.Color / 2 };
        AssertLampRays(Draw(dim), scene, dim, normal, 0, right, up, new(0.5f), 1);
        Assert.AreEqual(1ul, gpu.RecordedLampShadows);
        var moved = lamp with { Position = lamp.Position + 0.3f * up };
        AssertLampRays(Draw(moved), scene, moved, normal, 0, right, up, new(0.5f), 1);
        Assert.AreEqual(2ul, gpu.RecordedLampShadows);
        var old = gpu.ActiveMeshGeometry;
        gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(Walls());
        old?.Dispose();
        AssertLampRays(Draw(moved), scene, moved, normal, 0, right, up, new(0.5f), 1);
        Assert.AreEqual(3ul, gpu.RecordedLampShadows);

        // Without the option the light passes through, and the map stays out of the way.
        AssertLampRays(Draw(lamp with { CastsShadow = false }), scene, lamp, normal, 0, right, up, default, 1);
        Assert.AreEqual(3ul, gpu.RecordedLampShadows);
        CloseFilteringDevice(gpu);

        OffscreenFrame Draw(RenderLamp shining) => GpuDevice.RenderOffscreen(gpu, 160, 120,
            new(++sequence, Vector4.Zero, scene with { Lamps = [shining] }));

        RenderMeshRegion Walls() => new([new(LampWall(default, right, up, normal, 20), Vector3.Zero),
            new(LampWall(normal, right, up, normal, 0.5f), Vector3.Zero)]);
    }

    /// <summary>A prop stops the light too, and the body of the lamp does not.</summary>
    [TestMethod]
    public void WarpLampShadowsOfPropsFollowTheRays()
    {
        var wall = new RenderMeshRegion([new(LampWall(new(0, 0, -6), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 20), Vector3.Zero)]);
        using var fixture = new PropUvFixture(warp: true, castsShadow: true, terrain: wall);
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 0.8f, 0.1f, 100);
        // The prop is a square of 2 m, 5 m before the eye.
        var lamp = new RenderLamp(new(0.2f, 0.1f, -3), new(6, 5, 4), 12) { CastsShadow = true };
        _ = Draw(lamp); // The first frame uploads the prop, so its map holds the terrain alone.
        AssertLampRays(Draw(lamp), scene, lamp, Vector3.UnitZ, -6, Vector3.UnitX, Vector3.UnitY, Vector2.One, -5);
        Assert.AreEqual(2ul, fixture.Gpu.RecordedLampShadows, "A prop that arrives draws the map again.");
        _ = Draw(lamp);
        Assert.AreEqual(2ul, fixture.Gpu.RecordedLampShadows, "Still props keep the map.");

        // Here the prop is the body of the lamp, 10 cm behind it.
        var body = lamp with { Position = new(0.2f, 0.1f, -4.9f), Color = new(1), ShadowStartMeters = 0.3f };
        AssertLampRays(Draw(body), scene, body, Vector3.UnitZ, -6, Vector3.UnitX, Vector3.UnitY, default, -5);

        OffscreenFrame Draw(RenderLamp shining) => fixture.DrawLit(null, camera => camera with
        {
            Tint = new(0.5f, 0.5f, 0.5f, 1), TerrainShadows = false, Sunlight = LampNight, Lamps = [shining],
        }, 96, 96);
    }

    /// <summary>The distance to the eye decides which props exist. A still lamp must follow it, and else keep its map.</summary>
    [TestMethod]
    [DataRow(0f)]
    [DataRow(0.15f)]
    public void WarpLampShadowsFollowPropsThatTheEyeReaches(float fade)
    {
        var wall = new RenderMeshRegion([new(LampWall(new(0, 0, -6), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 20), Vector3.Zero)]);
        // The prop stands at -5 and shows up to 40 m away.
        using var fixture = new PropUvFixture(warp: true, castsShadow: true, terrain: wall, fade: new(default, fade));
        var lamp = new RenderLamp(new(0.2f, 0.1f, -3), new(6, 5, 4), 12) { CastsShadow = true };
        _ = Draw(0); // The first frame uploads the prop.
        AssertShadow(Draw(0), 0, Vector2.One);
        Assert.AreEqual(2ul, fixture.Gpu.RecordedLampShadows);
        AssertShadow(Draw(3), 3, Vector2.One);
        Assert.AreEqual(2ul, fixture.Gpu.RecordedLampShadows, "All props stay, so the map does too.");
        AssertShadow(Draw(45), 45, default);
        _ = Draw(45); // The prop took its far mesh at the end of the last frame.
        var far = fixture.Gpu.RecordedLampShadows;
        _ = Draw(46);
        Assert.AreEqual(far, fixture.Gpu.RecordedLampShadows, "No prop comes into reach.");
        AssertShadow(Draw(3), 3, Vector2.One);
        Assert.AreEqual(far + 1, fixture.Gpu.RecordedLampShadows);

        float Field(float z) => 2 * MathF.Atan(2.5f / (z + 6));

        OffscreenFrame Draw(float z) => fixture.DrawLit(null, camera => camera with
        {
            Position = new(0, 0, z), FieldOfView = Field(z), NearPlane = 1,
            Tint = new(0.5f, 0.5f, 0.5f, 1), TerrainShadows = false, Sunlight = LampNight, Lamps = [lamp],
        }, 96, 96);

        void AssertShadow(OffscreenFrame picture, float z, Vector2 half) => AssertLampRays(picture,
            new(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateTranslation(0, 0, -z), Field(z), 1, 100), lamp,
            Vector3.UnitZ, -6, Vector3.UnitX, Vector3.UnitY, half, -5);
    }

    [TestMethod]
    public void WarpLampShadowsServeFourLampsAtOnce()
    {
        var (right, up, normal) = (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: new([
            new(LampWall(default, right, up, normal, 20), Vector3.Zero), new(LampWall(normal, right, up, normal, 0.5f), Vector3.Zero)]));
        var scene = new RenderScene(Matrix4x4.Identity, new(0.5f, 0.5f, 0.5f, 1),
            Matrix4x4.CreateLookTo(new(2.4f, 0.3f, 4), Vector3.Normalize(new(-0.45f, 0, -1)), up), 0.9f, 0.1f, 100) { Sunlight = LampNight };
        // Five lamps in a row. The weakest one gets no shadow.
        RenderLamp[] lamps = [.. Enumerable.Range(0, 5).Select(index => new RenderLamp(new(index * 0.3f - 0.6f, 0, 2.5f),
            new(index == 1 ? 0.2f : 1 + 0.1f * index), 12) { CastsShadow = true, Id = (uint)index + 1 })];
        var picture = GpuDevice.RenderOffscreen(gpu, 160, 120, new(1, Vector4.Zero, scene with { Lamps = [.. lamps] }));
        Assert.AreEqual(4ul, gpu.RecordedLampShadows);
        Assert.IsTrue(Matrix4x4.Invert(LampProjection(scene, picture), out var inverse));
        var grids = lamps.Select(lamp => LampAlone(scene, picture, lamp)).ToArray();
        var compared = 0;
        for (var y = 0; y < picture.Height; y++)
        for (var x = 0; x < picture.Width; x++)
        {
            var place = LampPlace(picture, inverse, x, y);
            if (MathF.Abs(place.Z) > 0.01f)
                continue;
            var expected = 0.05f;
            var edge = false;
            for (var index = 0; index < lamps.Length; index++)
            {
                var (open, near) = LampRay(lamps[index].Position, place, Vector3.UnitZ, right, up, new(0.5f), 1);
                edge |= near && index != 1;
                expected += open || index == 1 ? grids[index].LightOfAll(place, normal).X : 0;
            }
            if (edge)
                continue;
            compared++;
            Assert.AreEqual(Math.Min(255, 127.5 * expected), picture.ColorAt(x, y)[0], 2.0, $"Pixel {x}, {y}");
        }
        Assert.IsGreaterThan(8000, compared);
        CloseFilteringDevice(gpu);
    }

    /// <param name="height">Place of the receiver along its normal.</param>
    /// <param name="half">Half size of the occluder, which stands at <paramref name="stands"/> along the normal. Zero for none.</param>
    private static void AssertLampRays(OffscreenFrame picture, RenderScene scene, RenderLamp lamp, Vector3 normal, float height,
        Vector3 right, Vector3 up, Vector2 half, float stands)
    {
        Assert.IsTrue(Matrix4x4.Invert(LampProjection(scene, picture), out var inverse));
        var grid = LampAlone(scene, picture, lamp);
        int lit = 0, dark = 0, edges = 0;
        for (var y = 0; y < picture.Height; y++)
        for (var x = 0; x < picture.Width; x++)
        {
            var place = LampPlace(picture, inverse, x, y);
            if (MathF.Abs(Vector3.Dot(place, normal) - height) > 0.01f)
                continue;
            var (open, near) = half == default ? (true, false) : LampRay(lamp.Position, place, normal, right, up, half, stands);
            if (near)
            {
                edges++;
                continue;
            }
            var light = open ? grid.LightOfAll(place, normal) : default;
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(Math.Min(255, 127.5 * (0.05 + light[channel])), picture.ColorAt(x, y)[channel], 2.0,
                    $"Pixel {x}, {y} at {place}, open {open}");
            lit += open ? 1 : 0;
            dark += open ? 0 : 1;
        }
        Console.WriteLine($"LAMP RAYS {normal}: lit={lit}; dark={dark}; edges={edges}");
        Assert.IsGreaterThan(1000, lit);
        if (half != default)
            Assert.IsGreaterThan(200, dark);
    }

    // Near means that the ray passes the edge of the occluder within the reach of the filter.
    private static (bool Open, bool Near) LampRay(Vector3 lamp, Vector3 place, Vector3 normal, Vector3 right, Vector3 up, Vector2 half, float stands)
    {
        const float border = 0.03f;
        var along = (Vector3.Dot(lamp, normal) - stands) / Vector3.Dot(lamp - place, normal);
        var hit = Vector3.Lerp(lamp, place, along);
        var outside = MathF.Max(MathF.Abs(Vector3.Dot(hit, right)) - half.X, MathF.Abs(Vector3.Dot(hit, up)) - half.Y);
        return (outside > 0, MathF.Abs(outside) < border);
    }

    private static Matrix4x4 LampProjection(in RenderScene scene, OffscreenFrame picture) => scene.View *
        Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, (float)picture.Width / picture.Height, scene.NearPlane, scene.FarPlane);

    private static RenderLampGrid LampAlone(in RenderScene scene, OffscreenFrame picture, RenderLamp lamp)
    {
        var grid = new RenderLampGrid();
        grid.Build([lamp], LampProjection(scene, picture), default, picture.Width, picture.Height);
        Assert.AreEqual(1, grid.Count);
        return grid;
    }

    private static Vector3 LampPlace(OffscreenFrame picture, in Matrix4x4 inverse, int x, int y)
    {
        var clip = Vector4.Transform(new Vector4((x + 0.5f) * 2 / picture.Width - 1, 1 - (y + 0.5f) * 2 / picture.Height, picture.DepthAt(x, y), 1), inverse);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }

    private static RenderMesh LampWall(Vector3 middle, Vector3 right, Vector3 up, Vector3 normal, float half)
    {
        var packed = PackedTerrainNormal.Encode(normal);
        return RenderMesh.CreateWithTerrainNormals([middle - half * right - half * up, middle + half * right - half * up,
            middle + half * right + half * up, middle - half * right + half * up], [0, 1, 2, 0, 2, 3],
            [uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue], [packed, packed, packed, packed]);
    }
}

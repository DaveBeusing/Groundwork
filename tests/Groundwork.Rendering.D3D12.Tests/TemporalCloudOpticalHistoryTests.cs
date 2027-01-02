using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class TemporalCloudOpticalHistoryTests
{
    private const float Radius = 4096;
    private static readonly Vector3 Wind = Vector3.Normalize(new(1, 0, .35f));
    private static readonly CloudLayer Heaps = new(82, 24, .4f, 20, 45, 1, 0, 0) { AdvectionOffsetCells = new(255.99f, 2, 3) };
    private static readonly CloudLayer Fibres = new(138, 8, .5f, .7f, 60, 0, 1, 0);

    private static OpticalRasterRays Rays(Vector3 eye, float yaw, float pitch)
    {
        var turn = Matrix4x4.CreateFromYawPitchRoll(yaw, pitch, 0);
        return new(eye, Vector3.TransformNormal(-Vector3.UnitZ, turn), .9f * Vector3.TransformNormal(Vector3.UnitX, turn),
            .5f * Vector3.TransformNormal(Vector3.UnitY, turn), new(2f / 640, -2f / 360), new(-1, 1));
    }

    private static TemporalCloudView View(Vector3 eye = default, float yaw = .3f, float pitch = .2f) =>
        new(new(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11), false, 640, 360, Radius,
            Rays(new Vector3(0, Radius + 26, 0) + eye, yaw, pitch), new(7, Wind, Heaps, default, Fibres),
            new(Vector3.UnitY, new(16), new(.3f), .95f, 40, 4));

    [TestMethod]
    public void FourFramesMarchEveryPixelOfABlock()
    {
        Assert.AreEqual(TemporalCloudConstants.Dwords * sizeof(uint), Unsafe.SizeOf<TemporalCloudConstants>());
        foreach (var first in new uint[] { 0, 5, uint.MaxValue - 1 })
            Assert.HasCount(4, Enumerable.Range(0, 4).Select(step => TemporalCloudView.Place(unchecked(first + (uint)step))).Distinct());
    }

    [TestMethod]
    public void HistoryFindsTheCloudInTheLastImage()
    {
        // The cloud moves with the wind while the camera moves and turns.
        var last = View();
        var drift = new Vector3(.02f, .01f, -.015f);
        var view = View(new(.4f, -.1f, .7f), .304f, .197f);
        view = view with { Layers = view.Layers with { Low = Heaps with { AdvectionOffsetCells = new(.01f, 2.01f, 2.985f) } } };
        Assert.IsTrue(view.TryContinue(last, 5, out var constants));
        Assert.AreEqual(1f, constants.EyeMotion.W);
        Assert.AreEqual((1u, 1u), (constants.PlaceX, constants.PlaceY));
        foreach (var distance in new[] { 60f, 900f })
        foreach (var pixel in new[] { new Vector2(12.5f, 20.5f), new(320.5f, 180.5f), new(600.5f, 340.5f) })
        {
            // The steps of TemporalCloudResolvePS.
            var screen = pixel * view.Rays.ScreenScale + view.Rays.ScreenBias;
            var ray = Vector3.Normalize(view.Rays.Forward + screen.X * view.Rays.Right + screen.Y * view.Rays.Up);
            var place = ray * distance / Radius + Xyz(constants.EyeMotion) - Xyz(constants.LowMotion);
            var forward = Vector3.Dot(Xyz(constants.Forward), place);
            var found = new Vector2(Vector3.Dot(Xyz(constants.Right), place), Vector3.Dot(Xyz(constants.Up), place)) / forward;

            // The same piece of cloud, seen by the last camera.
            var cloud = view.Rays.Eye + ray * distance - drift * Heaps.CellSizeMeters - last.Rays.Eye;
            var depth = Vector3.Dot(cloud, last.Rays.Forward);
            var expected = new Vector2(Vector3.Dot(cloud, last.Rays.Right) / last.Rays.Right.LengthSquared(),
                Vector3.Dot(cloud, last.Rays.Up) / last.Rays.Up.LengthSquared()) / depth;
            Assert.IsLessThan(.02f, Vector2.Distance(expected, found) / view.Rays.ScreenScale.X, $"{pixel} at {distance} m");
        }

        static Vector3 Xyz(Vector4 value) => new(value.X, value.Y, value.Z);
    }

    [TestMethod]
    public void WindOnFibresFollowsTheStretchedChart()
    {
        // CloudLayers.hlsli: chart = cells - axis * dot(cells, axis) * 0.875 * streaks - offset.
        var after = Fibres with { AdvectionOffsetCells = new(.02f, 0, .01f) };
        var way = TemporalCloudView.WindMeters(after, Fibres, Wind) / Fibres.CellSizeMeters;
        var chart = way - Wind * (Vector3.Dot(way, Wind) * .875f * Fibres.Streaks);
        Assert.IsLessThan(1e-6f, Vector3.Distance(after.AdvectionOffsetCells, chart));
    }

    [TestMethod]
    public void AStillViewKeepsItsPixels()
    {
        Assert.IsTrue(View().TryContinue(View(), 0, out var constants));
        Assert.AreEqual(new Vector4(0, 0, 0, 1), constants.EyeMotion);
        Assert.AreEqual(Vector4.Zero, constants.LowMotion);
        Assert.AreEqual(Vector4.Zero, constants.HighMotion);
    }

    [TestMethod]
    public void AFlashMarksItsFramesAndTheFirstOneAfterIt()
    {
        var dark = View();
        var lit = dark with { Flash = true };
        foreach (var (now, last, mark) in new[] { (lit, dark, 2f), (lit, lit, 2f), (dark, lit, 2f), (dark, dark, 1f) })
        {
            Assert.IsTrue(now.TryContinue(last, 0, out var constants));
            Assert.AreEqual(new Vector4(0, 0, 0, mark), constants.EyeMotion);
        }
    }

    [TestMethod]
    public void EveryDiscontinuityEndsTheHistory()
    {
        var last = View();
        var layers = last.Layers;
        var light = last.Lighting;
        (string Name, TemporalCloudView View)[] breaks =
        [
            ("world", last with { World = Guid.Empty }),
            ("globe", last with { SessionGlobe = true }),
            ("width", last with { Width = 641 }),
            ("height", last with { Height = 361 }),
            ("radius", last with { PlanetRadiusMeters = 4097 }),
            ("lens", last with { Rays = last.Rays with { Right = last.Rays.Right * 1.01f } }),
            ("raster", last with { Rays = last.Rays with { ScreenBias = new(-.99f, 1) } }),
            ("turn", View(yaw: 1)),
            ("travel", View(new(61, 0, 0))),
            ("seed", last with { Layers = layers with { Seed = 8 } }),
            ("detail", last with { Layers = layers with { Detail = 1 } }),
            ("wind axis", last with { Layers = layers with { WindAxis = Vector3.UnitX } }),
            ("wind", last with { Layers = layers with { Low = Heaps with { AdvectionOffsetCells = new(4, 2, 3) } } }),
            ("cells", last with { Layers = layers with { Low = Heaps with { CellSizeMeters = 46 } } }),
            ("coverage", last with { Layers = layers with { Low = Heaps with { Coverage = .5f } } }),
            ("altitude", last with { Layers = layers with { High = Fibres with { BaseAltitudeMeters = 140 } } }),
            ("new layer", last with { Layers = layers with { Middle = Heaps } }),
            ("lost layer", last with { Layers = layers with { High = default } }),
            ("sun", last with { Lighting = light with { SunDirection = Vector3.Normalize(new(.05f, 1, 0)) } }),
            ("sunlight", last with { Lighting = light with { SunRadiance = new(12) } }),
            ("sky light", last with { Lighting = light with { SkyRadiance = new(.4f) } }),
            ("not finite", last with { Rays = last.Rays with { Eye = new(float.NaN) } }),
        ];
        foreach (var (name, view) in breaks)
        {
            Assert.IsFalse(view.TryContinue(last, 6, out var constants), name);
            Assert.AreEqual(TemporalCloudView.WithoutHistory(6), constants, name);
        }
    }

    [TestMethod]
    public void SlowWeatherAndASlowSunKeepTheHistory()
    {
        var last = View();
        var view = last with
        {
            Layers = last.Layers with { Low = Heaps with { Coverage = .401f, BaseAltitudeMeters = 82.1f, OpticalDepth = 20.1f } },
            Lighting = last.Lighting with { SunDirection = Vector3.Normalize(new(.001f, 1, 0)), SunRadiance = new(15.9f) },
        };
        Assert.IsTrue(view.TryContinue(last, 0, out _));
    }
}

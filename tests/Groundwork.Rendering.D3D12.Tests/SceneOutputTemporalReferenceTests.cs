using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputTemporalReferenceTests
{
    private const int Width = 192, Height = 108;

    private static TemporalCamera Camera(Vector3 eye, Vector3 forward, PropPoint origin = default) =>
        new(origin, Matrix4x4.CreateLookTo(eye, forward, Vector3.UnitY), 1, .08f, 2400, Width, Height);

    private static Vector3 Project(in TemporalCamera camera, Vector3 position)
    {
        var view = Vector3.Transform(position, camera.View);
        var clip = Vector4.Transform(new Vector4(view, 1), Matrix4x4.CreatePerspectiveFieldOfView(camera.VerticalFieldOfView,
            (float)Width / Height, camera.NearPlane, camera.FarPlane));
        return new((clip.X / clip.W + 1) * Width / 2, (1 - clip.Y / clip.W) * Height / 2, clip.Z / clip.W);
    }

    private static Vector2 Place(in TemporalResolveConstants constants, Vector3 pixel)
    {
        var value = new Vector4(pixel.X, pixel.Y, 1, pixel.Z < 1 ? (constants.DepthScale - pixel.Z) * constants.InverseDepthOffset : 0);
        return new Vector2(Vector4.Dot(constants.AcrossRow, value), Vector4.Dot(constants.DownRow, value)) / Vector4.Dot(constants.DepthRow, value);
    }

    [TestMethod]
    public void SceneOutputTemporalOffsetsStayInsideThePixelAndCancelOut()
    {
        var sum = Vector2.Zero;
        var offsets = Enumerable.Range(0, TemporalAntialiasing.Phases).Select(frame => TemporalAntialiasing.Offset((uint)frame)).ToArray();
        foreach (var offset in offsets)
        {
            Assert.IsLessThan(.5f, MathF.Max(MathF.Abs(offset.X), MathF.Abs(offset.Y)));
            sum += offset;
        }
        Assert.IsLessThan(1e-5f, sum.Length());
        Assert.AreEqual(offsets.Length, offsets.Distinct().Count());
        Assert.AreEqual(offsets[0], TemporalAntialiasing.Offset(TemporalAntialiasing.Phases));
    }

    [TestMethod]
    public void SceneOutputTemporalResolveFindsSurfacesInTheLastImage()
    {
        var last = Camera(new(1, 2, 3), new(.1f, -.1f, -1), new(6_000_000, 20, -30));
        // The camera moves, turns, and its local origin follows by 64 m.
        var shift = new Vector3(64, 0, -128);
        var now = Camera(new Vector3(1.4f, 2.1f, 2.2f) - shift, new(.16f, -.06f, -1), new(6_000_064, 20, -158));
        Assert.IsTrue(now.TryContinue(last, 1, out var constants));
        Assert.AreEqual(1u, constants.UsesHistory);
        foreach (var point in new Vector3[] { new(1, 1, 0), new(3, 4, -20), new(-40, 10, -150), new(90, -20, -900) })
        {
            var place = Place(constants, Project(now, point - shift));
            var expected = Project(last, point);
            Assert.IsLessThan(.05f, Vector2.Distance(place, new(expected.X, expected.Y)), $"{point}: {place}, {expected}.");
        }
        // The sky follows the turn alone.
        var direction = Vector3.Normalize(new(.3f, .2f, -1));
        var sky = Project(now, now.EyeForTests + direction * 100);
        var before = Project(last, last.EyeForTests + direction * 100);
        Assert.IsLessThan(.01f, Vector2.Distance(Place(constants, sky with { Z = 1 }), new(before.X, before.Y)));
    }

    [TestMethod]
    public void SceneOutputTemporalHistoryEndsWithTheCameraItBelongsTo()
    {
        var last = Camera(new(1, 2, 3), -Vector3.UnitZ);
        Assert.IsTrue(last.TryContinue(last, 1, out _));
        foreach (var other in new[]
        {
            last with { Width = Width + 1 }, last with { Height = Height + 1 }, last with { VerticalFieldOfView = 1.1f },
            Camera(new(1, 2, 3), Vector3.UnitX), last with { Origin = new(double.NaN, 0, 0) },
        })
        {
            Assert.IsFalse(other.TryContinue(last, 1, out var constants));
            Assert.AreEqual(0u, constants.UsesHistory);
        }
    }

    [TestMethod]
    public void SceneOutputTemporalResolveReachesTheMeanOfManySamplesAndDropsOldPlaces()
    {
        // The edge between white and black covers 30 percent of column 80.
        var camera = Camera(Vector3.Zero, -Vector3.UnitZ);
        Assert.IsTrue(camera.TryContinue(camera, 1, out var constants));
        var history = new float[Width * Height];
        Vector4 pixel = default;
        float low = 1, high = 0;
        for (uint frame = 0; frame < 96; frame++)
        {
            var offset = TemporalAntialiasing.Offset(frame);
            var current = frame == 0 ? constants with { UsesHistory = 0 } : constants;
            var old = history;
            var next = new float[history.Length];
            for (var y = 50; y < 55; y++)
            for (var x = 70; x < 90; x++)
            {
                var value = TemporalAntialiasing.Resolve(current, Edge, (_, _) => .99f, (px, py) => new(new Vector3(old[py * Width + px]), 1), x, y);
                next[y * Width + x] = value.X;
                if ((x, y) == (80, 52)) pixel = value;
            }
            history = next;
            if (frame >= 64) (low, high) = (MathF.Min(low, pixel.X), MathF.Max(high, pixel.X));
            Vector4 Edge(int x, int y) => new(new Vector3(x + .5f - offset.X < 80.3f ? .5f : 0), 1);
        }
        // One sample alternates between 0 and 0.5.
        Assert.IsGreaterThan(.06f, low);
        Assert.IsLessThan(.25f, high);
        Assert.IsLessThan(.12f, high - low);

        // White from the last image cannot stay in front of a flat black surface, and a point source keeps its value.
        var flat = TemporalAntialiasing.Resolve(constants, (_, _) => new(0, 0, 0, 1), (_, _) => .99f, (_, _) => Vector4.One, 20, 20);
        Assert.AreEqual(new Vector4(0, 0, 0, 1), flat);
        var star = new Vector4(3, 2, 1, 2);
        Assert.AreEqual(star, TemporalAntialiasing.Resolve(constants, (_, _) => star, (_, _) => 1, (_, _) => default, 20, 20));
    }
}

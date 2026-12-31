using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputRainStreaksTests
{
    private static readonly RenderRainGround OpenGround = Ground(float.NegativeInfinity);

    private static RenderRainGround Ground(float top, int minimumX = -12, int minimumY = -12) =>
        new(minimumX, minimumY, Enumerable.Repeat(top, RenderRainGround.Columns).ToArray());

    private static RenderRain Rain(Vector3 eye, double seconds = 0, float strength = 1, RenderRainGround? ground = null) =>
        new(strength, Vector3.UnitX, Vector3.UnitY, eye, seconds, new(.2f), ground ?? OpenGround);

    private static RainConstants Prepare(in RenderRain rain, Matrix4x4? view = null) =>
        RainStreaks.Prepare(rain, view ?? Matrix4x4.Identity, Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, .1f, 100), 1, 720);

    private static Dictionary<(int Volume, int Index), RainStreak> Place(in RenderRain rain)
    {
        var constants = Prepare(rain);
        var count = RainStreaks.Count(rain.Strength);
        var placed = new Dictionary<(int, int), RainStreak>();
        for (var volume = 0; volume < RainStreaks.Volumes; volume++)
        for (var index = 0; index < RainStreaks.VertexCount(rain.Strength) / 6; index++)
            if (RainStreaks.TryPlace(constants, rain.Ground, volume, index, count, out var streak))
                placed.Add((volume, index), streak);
        return placed;
    }

    [TestMethod]
    public void TheNumberOfStreaksIsBoundedAndFollowsTheStrength()
    {
        Assert.AreEqual(0, RainStreaks.VertexCount(0));
        Assert.AreEqual(6 * 4_096, RainStreaks.VertexCount(.5f));
        Assert.AreEqual(6 * 16_384, RainStreaks.VertexCount(1));
        Assert.IsLessThanOrEqualTo(1536, Unsafe.SizeOf<RainConstants>() + RainStreaks.GroundBytes);
        Assert.AreEqual(176, Unsafe.SizeOf<RainConstants>());
        Assert.IsGreaterThan(1000, Place(Rain(Vector3.Zero, strength: .5f)).Count);
    }

    [TestMethod]
    public void StreaksAppearFaintWhileTheRainGetsStronger()
    {
        var before = Place(Rain(Vector3.Zero, strength: .5f));
        var after = Place(Rain(Vector3.Zero, strength: .501f));
        foreach (var (key, streak) in after)
            Assert.AreEqual(before.GetValueOrDefault(key).Opacity, streak.Opacity, .02f);
    }

    [TestMethod]
    public void StreaksStayInPlaceWhileTheCameraMoves()
    {
        Vector3 from = new(3.2f, -7.4f, 1.7f), to = from + new Vector3(.12f, -.06f, .04f);
        var before = Place(Rain(from, 12.5));
        var after = Place(Rain(to, 12.5));
        int same = 0, visible = 0;
        foreach (var (key, streak) in before)
        {
            // Only a faint streak may change its side of the volume.
            if (streak.Opacity < .1f) continue;
            visible++;
            if (after.TryGetValue(key, out var moved) &&
                Vector3.Distance(from + streak.Bottom, to + moved.Bottom) < 1e-3f) same++;
        }
        Assert.IsGreaterThan(1000, visible);
        Assert.IsGreaterThanOrEqualTo(visible * .99, same);
    }

    [TestMethod]
    public void StreaksFallInTheWorldAndStandStillWithTheTime()
    {
        var paused = Place(Rain(Vector3.Zero, 1e8));
        CollectionAssert.AreEqual(paused, Place(Rain(Vector3.Zero, 1e8)));
        var later = Place(Rain(Vector3.Zero, 1e8 + .01));
        var compared = 0;
        foreach (var (key, streak) in paused)
        {
            if (streak.Opacity < .1f || !later.TryGetValue(key, out var fallen)) continue;
            compared++;
            Assert.AreEqual(streak.Bottom.X, fallen.Bottom.X);
            // 7 to 10 m/s.
            Assert.IsTrue(streak.Bottom.Z - fallen.Bottom.Z is > .069f and < .101f, $"{streak.Bottom.Z - fallen.Bottom.Z}");
        }
        Assert.IsGreaterThan(1000, compared);
    }

    [TestMethod]
    public void NoStreakReachesBelowTheGroundOrIntoACoveredOrUnknownColumn()
    {
        // The camera stands two metres above the anchor below a roof of four by four metres. One column is unknown.
        var eye = new Vector3(.4f, .7f, 2);
        var tops = Enumerable.Repeat(.25f, RenderRainGround.Columns).ToArray();
        for (var y = 10; y < 14; y++)
        for (var x = 10; x < 14; x++)
            tops[y * RenderRainGround.Width + x] = 5;
        tops[12 * RenderRainGround.Width + 16] = float.NaN;
        var placed = Place(Rain(eye, 3, ground: new(-12, -12, tops)));
        var onRoof = 0;
        foreach (var streak in placed.Values)
        {
            var place = eye + streak.Bottom;
            var roof = place.X is >= -2 and < 2 && place.Y is >= -2 and < 2;
            if (roof) onRoof++;
            Assert.IsGreaterThanOrEqualTo(roof ? 4.99f : .24f, place.Z);
            Assert.IsFalse(place.X is >= 4 and < 5 && place.Y is >= 0 and < 1);
        }
        Assert.IsGreaterThan(20, onRoof);
        Assert.IsGreaterThan(1000, placed.Count);

        Assert.IsEmpty(Place(Rain(eye, 3, ground: Ground(float.NaN))));
        Assert.IsEmpty(Place(Rain(eye, 3, ground: Ground(float.PositiveInfinity))));
        Assert.IsEmpty(Place(Rain(eye, 3, ground: Ground(float.NegativeInfinity, minimumX: 40))));
        Assert.HasCount(Place(Rain(eye, 3)).Count, Place(Rain(eye, 3, ground: Ground(-300))));
    }

    [TestMethod]
    public void OnlyTheRotationOfTheCameraMovesTheImage()
    {
        var view = Matrix4x4.CreateLookTo(Vector3.Zero, Vector3.Normalize(new(1, -.2f, .5f)), Vector3.UnitY);
        var far = Matrix4x4.CreateLookTo(new(1000, 50, -300), Vector3.Normalize(new(1, -.2f, .5f)), Vector3.UnitY);
        Assert.AreEqual(Prepare(Rain(Vector3.One), view), Prepare(Rain(Vector3.One), far));
        // East, north and up of the rain are +X, -Z and +Y of this scene.
        var clip = Vector4.Transform(new Vector4(0, 10, 0, 1), Prepare(Rain(Vector3.Zero)).ToClip);
        Assert.AreEqual(10, clip.W, 1e-5f);
        Assert.AreEqual(0, clip.X, 1e-5f);
        Assert.IsGreaterThan(0f, Vector4.Transform(new Vector4(0, 10, 1, 1), Prepare(Rain(Vector3.Zero)).ToClip).Y);
    }

    [TestMethod]
    public void InvalidRainRejectsTheFrame()
    {
        var valid = Rain(new(1, 2, 3), 5);
        Assert.IsTrue(Frame(valid).IsValid);
        Assert.IsTrue(Frame(valid with { Strength = 0 }).IsValid);
        Assert.IsTrue(Frame(valid with { Snow = 1 }).IsValid);
        foreach (var invalid in new[]
        {
            default, valid with { Strength = 1.1f }, valid with { Strength = float.NaN }, valid with { Up = new(0, 2, 0) },
            valid with { East = Vector3.UnitY }, valid with { East = new(float.NaN) }, valid with { EyeMeters = new(5000, 0, 0) },
            valid with { EyeMeters = new(float.NaN) }, valid with { Seconds = -1 }, valid with { Seconds = double.PositiveInfinity },
            valid with { Light = new(-1) }, valid with { Light = new(2000) }, valid with { Ground = null! },
            valid with { Snow = -.1f }, valid with { Snow = 1.1f }, valid with { Snow = float.NaN },
        })
            Assert.IsFalse(Frame(invalid).IsValid, invalid.ToString());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderRainGround(0, 0, new float[10]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Ground(0, minimumX: int.MinValue));

        static RenderFrame Frame(RenderRain rain) => new(1, Vector4.Zero,
            new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 100) { Rain = rain });
    }
}

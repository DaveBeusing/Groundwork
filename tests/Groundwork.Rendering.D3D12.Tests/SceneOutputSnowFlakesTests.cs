using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputSnowFlakesTests
{
    private static readonly RenderRainGround OpenGround = Ground(float.NegativeInfinity);

    private static RenderRainGround Ground(float top) =>
        new(-12, -12, Enumerable.Repeat(top, RenderRainGround.Columns).ToArray());

    private static RenderRain Snowfall(Vector3 eye, double seconds = 0, float strength = 1, float snow = 1,
        RenderRainGround? ground = null) =>
        new(strength, Vector3.UnitX, Vector3.UnitY, eye, seconds, new(.2f), ground ?? OpenGround) { Snow = snow };

    private static Dictionary<(int Volume, int Index), SnowFlake> Place(in RenderRain rain)
    {
        var constants = RainStreaks.Prepare(rain, Matrix4x4.Identity, Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, .1f, 100), 1, 720);
        var snow = SnowFlakes.Prepare(rain);
        var count = SnowFlakes.Count(rain);
        var placed = new Dictionary<(int, int), SnowFlake>();
        for (var volume = 0; volume < RainStreaks.Volumes; volume++)
        for (var index = 0; index < count; index++)
            if (SnowFlakes.TryPlace(constants, snow, rain.Ground, volume, index, count, out var flake))
                placed.Add((volume, index), flake);
        return placed;
    }

    [TestMethod]
    public void SleetSharesTheNumberBetweenStreaksAndFlakes()
    {
        foreach (var strength in new[] { 0, .3f, .5f, 1 })
        {
            // Rain keeps the exact number that it had before snow existed.
            Assert.AreEqual(RainStreaks.Count(strength), RainStreaks.Count(Snowfall(default, strength: strength, snow: 0)));
            Assert.AreEqual(0, SnowFlakes.Count(Snowfall(default, strength: strength, snow: 0)));
            Assert.AreEqual(0, RainStreaks.Count(Snowfall(default, strength: strength)));
            var sleet = Snowfall(default, strength: strength, snow: .3f);
            Assert.AreEqual(RainStreaks.Count(strength), RainStreaks.Count(sleet) + SnowFlakes.Count(sleet) / SnowFlakes.PerStreak, .01f);
        }
        Assert.IsLessThanOrEqualTo(6, SnowFlakes.PerStreak * SnowFlakes.VerticesPerFlake);
        // The frame data fits into the upload stride of the pass.
        Assert.AreEqual(80, Unsafe.SizeOf<SnowConstants>());
        Assert.IsLessThanOrEqualTo(1536, Unsafe.SizeOf<RainConstants>() + RainStreaks.GroundBytes + Unsafe.SizeOf<SnowConstants>());
        Assert.IsGreaterThan(500, Place(Snowfall(default, strength: .5f)).Count);
    }

    [TestMethod]
    public void FlakesAppearFaintWhileRainTurnsToSnow()
    {
        var before = Place(Snowfall(default, snow: .5f));
        var after = Place(Snowfall(default, snow: .501f));
        foreach (var (key, flake) in after)
            Assert.AreEqual(before.GetValueOrDefault(key).Opacity, flake.Opacity, .04f);
    }

    [TestMethod]
    public void FlakesStayInPlaceWhileTheCameraMoves()
    {
        Vector3 from = new(3.2f, -7.4f, 1.7f), to = from + new Vector3(.12f, -.06f, .04f);
        var before = Place(Snowfall(from, 12.5));
        var after = Place(Snowfall(to, 12.5));
        int same = 0, visible = 0;
        foreach (var (key, flake) in before)
        {
            if (flake.Opacity < .1f) continue;
            visible++;
            if (after.TryGetValue(key, out var moved) &&
                Vector3.Distance(from + flake.Center, to + moved.Center) < 1e-3f) same++;
        }
        Assert.IsGreaterThan(1000, visible);
        Assert.IsGreaterThanOrEqualTo(visible * .99, same);
    }

    [TestMethod]
    public void FlakesSinkSlowlySwayAndStandStillWithTheTime()
    {
        const double step = .05;
        var paused = Place(Snowfall(default, 1e8));
        CollectionAssert.AreEqual(paused, Place(Snowfall(default, 1e8)));
        var later = Place(Snowfall(default, 1e8 + step));
        int compared = 0, east = 0;
        foreach (var (key, flake) in paused)
        {
            if (flake.Opacity < .1f || !later.TryGetValue(key, out var moved)) continue;
            compared++;
            var path = moved.Center - flake.Center;
            Assert.IsTrue(-path.Z / step is > .79 and < 1.61, $"{-path.Z / step} m/s");
            var sideways = new Vector2(path.X, path.Y).Length() / step;
            Assert.IsTrue(sideways is > .05 and < .6, $"{sideways} m/s");
            if (path.X > 0) east++;
        }
        Assert.IsGreaterThan(1000, compared);
        // They do not drift together, which would look like wind.
        Assert.AreEqual(.5, (double)east / compared, .05);
    }

    [TestMethod]
    public void NoFlakeIsBelowTheGroundOrInACoveredOrUnknownColumn()
    {
        var eye = new Vector3(.4f, .7f, 2);
        var tops = Enumerable.Repeat(.25f, RenderRainGround.Columns).ToArray();
        for (var y = 10; y < 14; y++)
        for (var x = 10; x < 14; x++)
            tops[y * RenderRainGround.Width + x] = 5;
        tops[12 * RenderRainGround.Width + 16] = float.NaN;
        var placed = Place(Snowfall(eye, 3, ground: new(-12, -12, tops)));
        var onRoof = 0;
        foreach (var flake in placed.Values)
        {
            var place = eye + flake.Center;
            var roof = place.X is >= -2 and < 2 && place.Y is >= -2 and < 2;
            if (roof) onRoof++;
            Assert.IsGreaterThanOrEqualTo(roof ? 4.99f : .24f, place.Z);
            Assert.IsFalse(place.X is >= 4 and < 5 && place.Y is >= 0 and < 1);
        }
        Assert.IsGreaterThan(20, onRoof);
        Assert.IsGreaterThan(1000, placed.Count);
        Assert.IsEmpty(Place(Snowfall(eye, 3, ground: Ground(float.NaN))));
        Assert.IsEmpty(Place(Snowfall(eye, 3, ground: Ground(float.PositiveInfinity))));
    }

    [TestMethod]
    public void VisibleFlakesNeverReachTheSideOfTheirVolume()
    {
        // A flake that wraps must be invisible on both sides, also at the widest point of its circle.
        foreach (var shape in new[] { SnowFlakes.Near, SnowFlakes.Far })
            Assert.IsLessThanOrEqualTo(shape.SizeMeters / 2, shape.FadeOutEnd + shape.SwayMeters);
    }
}

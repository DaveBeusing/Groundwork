using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputWaterSprayTests
{
    private const double Radius = 8192;
    private static readonly RenderSunlight Day = new(Vector3.Normalize(new(.6f, .7f, .2f)), new(.9f), new(.3f));

    private static RenderWater Water(double seconds, float wind = .8f, double altitude = 2, double east = 0) =>
        SceneOutputWaterSurfaceTests.Water(altitude, Radius, seconds, wind) with
        {
            Eye = new(east, Math.Sqrt((Radius + altitude) * (Radius + altitude) - east * east), 0),
        };

    // Ground of one depth around the camera.
    private static RenderShore Shore(float height) =>
        new(new(0, Radius, 0), Vector3.UnitX, 64, 2, Enumerable.Repeat(height, 64 * 64).ToArray());

    private static SprayPuff[] Fill(in RenderWater water, RenderSunlight? sun = null)
    {
        var sea = WaterSurface.Prepare(water, Matrix4x4.Identity, 1, 1920, 1080, .1f, 1000, sun ?? Day, null);
        var puffs = new SprayPuff[WaterSpray.Maximum];
        return puffs[..WaterSpray.Fill(water, sea, puffs)];
    }

    private static int Count(Func<double, RenderWater> water) => Enumerable.Range(0, 30).Sum(second => Fill(water(1.7 * second)).Length);

    [TestMethod]
    public void SprayGrowsWithTheWindAndWhereWavesBreakOnACoast()
    {
        var sea = Count(seconds => Water(seconds));
        var breeze = Count(seconds => Water(seconds, .4f));
        var coast = Count(seconds => Water(seconds) with { Shore = Shore(-.4f) });
        Console.WriteLine($"storm {sea}, breeze {breeze}, coast {coast} clouds in 30 images");
        Assert.IsGreaterThan(0, sea);
        Assert.IsLessThan(sea, breeze);
        Assert.IsGreaterThan(2 * sea, coast);
        Assert.AreEqual(Count(seconds => Water(seconds)), Count(seconds => Water(seconds) with { Shore = Shore(-40) }));
    }

    [TestMethod]
    public void NoSprayWithoutWavesThatBreak()
    {
        Assert.AreEqual(0, Count(seconds => Water(seconds, .15f)));
        Assert.AreEqual(0, Count(seconds => Water(seconds) with { Simple = true }));
        Assert.AreEqual(0, Count(seconds => Water(seconds, altitude: WaterSpray.MaximumAltitude + 1)));
        Assert.AreEqual(0, Count(seconds => Water(seconds, altitude: -1)));
        // Dry land, closed ice and a lake.
        Assert.AreEqual(0, Count(seconds => Water(seconds) with { Shore = Shore(1) }));
        Assert.AreEqual(0, Count(seconds => Water(seconds) with
        {
            Ice = new(new(0, .6, .8), Enumerable.Repeat(.4f, 16).ToArray(), Enumerable.Repeat(.4f, 16).ToArray(), .1f),
        }));
        Assert.AreEqual(0, Count(seconds => Water(seconds) with { Lakes = new([new(new(0, 1, 0), 1, 200)]) }));
        // Foam is white by sunlight only, and so is spray.
        var water = Water(12) with { Shore = Shore(-.4f) };
        Assert.AreEqual(0, WaterSpray.Fill(water, WaterSurface.Prepare(water, Matrix4x4.Identity, 1, 1920, 1080, .1f, 1000, null, null),
            new SprayPuff[WaterSpray.Maximum]));
    }

    [TestMethod]
    public void EveryCloudIsValidAndTheFarthestComesFirst()
    {
        for (var second = 0; second < 30; second++)
        {
            var puffs = Fill(Water(1.7 * second, 1) with { Shore = Shore(-.3f) });
            Assert.IsLessThanOrEqualTo(WaterSpray.Maximum, puffs.Length);
            for (var index = 0; index < puffs.Length; index++)
            {
                var puff = puffs[index];
                Assert.IsTrue(puff.Radius is > .05f and < 3 && puff.Opacity is >= 0 and <= 1 && puff.Age is >= 0 and <= 1 && puff.Seed is >= 0 and < 1);
                Assert.IsTrue(puff.Position.Y is > -5 and < 4 && puff.Position.Length() < 70, $"{puff.Position}");
                if (index > 0)
                    Assert.IsLessThanOrEqualTo(puffs[index - 1].Position.LengthSquared(), puff.Position.LengthSquared());
            }
        }
    }

    [TestMethod]
    public void TooManyCloudsLoseTheFarthest()
    {
        var all = new SprayPuff[WaterSpray.Maximum];
        var few = new SprayPuff[40];
        var checkedImages = 0;
        for (var second = 0; second < 30; second++)
        {
            var water = Water(1.7 * second, 1) with { Shore = Shore(-.4f) };
            var sea = WaterSurface.Prepare(water, Matrix4x4.Identity, 1, 1920, 1080, .1f, 1000, Day, null);
            var count = WaterSpray.Fill(water, sea, all);
            if (count is < 100 or WaterSpray.Maximum)
                continue;
            checkedImages++;
            Assert.AreEqual(few.Length, WaterSpray.Fill(water, sea, few));
            // The wind carries the clouds of a burst some metres away, so the order of the bursts is not quite theirs.
            Assert.IsLessThan(.75f * all[..count].Average(puff => puff.Position.Length()), few.Average(puff => puff.Position.Length()));
            foreach (var puff in few)
                CollectionAssert.Contains(all, puff);
        }
        Assert.IsGreaterThan(5, checkedImages);
    }

    [TestMethod]
    public void CloudsStayInTheWorldWhileTheCameraMovesAndFlyWithTime()
    {
        const double step = .35;
        int same = 0, all = 0;
        for (var second = 0; second < 30; second++)
        {
            var water = Water(1.7 * second) with { Shore = Shore(-.4f) };
            CollectionAssert.AreEqual(Fill(water), Fill(water));
            var moved = Fill(Water(1.7 * second, east: step) with { Shore = Shore(-.4f) }).ToDictionary(puff => puff.Seed);
            foreach (var puff in Fill(water))
            {
                // Clouds at the edge of the image come and go, and the last one of a burst fades with the distance.
                if (puff.Opacity < .05f || puff.Position.Length() is < 4 or > 35 || MathF.Abs(puff.Position.X) > -.6f * puff.Position.Z)
                    continue;
                all++;
                if (moved.TryGetValue(puff.Seed, out var other) && Vector3.Distance(puff.Position, other.Position + new Vector3((float)step, 0, 0)) < .01f)
                    same++;
            }
            var later = Fill(water with { Seconds = water.Seconds + 1 / 60d });
            if (later.Length > 0)
                CollectionAssert.AreNotEqual(Fill(water), later);
        }
        Console.WriteLine($"{same} of {all} clouds stayed");
        Assert.IsGreaterThan(50, all);
        Assert.AreEqual(all, same);
    }

    [TestMethod]
    public void TheShoreHoldsItsHeightsAndRefusesBadOnes()
    {
        var center = new PropPoint(3000, 5000, -4000);
        var east = Vector3.Normalize(Vector3.Cross(new(.2f, 1, .1f), new(3000, 5000, -4000)));
        const int width = 9;
        var heights = Enumerable.Range(0, width * width).Select(index => index % width * .5f - index / width).ToArray();
        var shore = new RenderShore(center, east, width, 3, heights);
        foreach (var (column, row) in new[] { (0, 0), (7, 0), (3, 5), (0, 7) })
            Assert.AreEqual(heights[row * width + column], Height(column, row)!.Value, .01f);
        Assert.AreEqual(1.5f - 2, Height(3, 2)!.Value, .01f);
        Assert.IsNull(shore.Height(east * 13));
        Assert.IsNull(shore.Height(shore.North * -13));

        foreach (var bad in new Action[]
        {
            () => _ = new RenderShore(center, east * 2, width, 3, heights), () => _ = new RenderShore(default, east, width, 3, heights),
            () => _ = new RenderShore(center, east, 1, 3, [0]), () => _ = new RenderShore(center, east, width, 0, heights),
            () => _ = new RenderShore(center, east, width, float.NaN, heights), () => _ = new RenderShore(center, east, width, 3, heights.AsSpan(1)),
            () => _ = new RenderShore(center, east, 2, 3, [0, 0, 0, float.NaN]),
        })
            Assert.Throws<ArgumentException>(bad);

        float? Height(int column, int row)
        {
            var place = RenderShore.Place(center, east, width, 3, column, row);
            return shore.Height(new Vector3((float)(place.X - center.X), (float)(place.Y - center.Y), (float)(place.Z - center.Z)) + 1e-3f * (east + shore.North));
        }
    }
}

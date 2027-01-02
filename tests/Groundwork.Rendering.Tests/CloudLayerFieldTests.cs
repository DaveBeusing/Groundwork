using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class CloudLayerFieldTests
{
    private const float Radius = 4096;
    private static readonly Vector3 Wind = Vector3.Normalize(new(1, 0, .35f));
    private static readonly CloudLayer Heaps = new(82, 24, .4f, 20, 45, 1, 0, 0);
    private static readonly CloudLayer Rolls = new(82, 12, .8f, 10, 40, .5f, 0, 0);
    private static readonly CloudLayer Deck = new(82, 12, 1, 8, 70, 0, 0, 0);
    private static readonly CloudLayer Fibres = new(138, 8, .5f, .7f, 60, 0, 1, 0);
    private static readonly CloudIllumination Light = new(Vector3.UnitY, new(16), new(.265f), .98f, Radius, 4);

    private static CloudLayers Stack(CloudLayer low, CloudLayer middle = default, CloudLayer high = default) =>
        new(7, Wind, low, middle, high);

    // An even spread of directions over the whole planet, independent of the noise lattice.
    private static Vector3 Direction(int index, int count)
    {
        var y = 1 - 2 * (index + .5f) / count;
        var (sin, cos) = MathF.SinCos(index * 2.3999632f);
        return new Vector3(cos * MathF.Sqrt(1 - y * y), y, sin * MathF.Sqrt(1 - y * y));
    }

    private static float VerticalDepth(CloudLayers layers, CloudLayer layer, Vector3 direction)
    {
        const int steps = 16;
        var depth = 0f;
        for (var step = 0; step < steps; step++)
        {
            Assert.IsTrue(CloudLayerField.TryExtinction(layers, Radius,
                direction * (Radius + layer.BaseAltitudeMeters + layer.ThicknessMeters * (step + .5f) / steps), out var extinction));
            depth += extinction * layer.ThicknessMeters / steps;
        }
        return depth;
    }

    [TestMethod]
    [DataRow(0f, 0f)]
    [DataRow(.5f, 0f)]
    [DataRow(1f, 0f)]
    [DataRow(0f, 1f)]
    public void CoverageIsTheCoveredShareOfTheArea(float convection, float streaks)
    {
        const int count = 1200;
        foreach (var coverage in new[] { .15f, .4f, .7f })
        {
            var layer = Heaps with { Coverage = coverage, Convection = convection, Streaks = streaks };
            var layers = Stack(layer);
            var covered = 0;
            for (var index = 0; index < count; index++)
                if (VerticalDepth(layers, layer, Direction(index, count)) > .005f * layer.OpticalDepth) covered++;
            Assert.AreEqual(coverage, covered / (float)count, .1f);
        }
    }

    [TestMethod]
    [DataRow(0f)]
    [DataRow(.5f)]
    [DataRow(1f)]
    public void FullCoverageIsAClosedDeck(float convection)
    {
        const int count = 1200;
        var layer = Deck with { Convection = convection };
        var layers = Stack(layer);
        for (var index = 0; index < count; index++)
            Assert.IsGreaterThan(.1f * layer.OpticalDepth, VerticalDepth(layers, layer, Direction(index, count)));
    }

    [TestMethod]
    public void HeapsStandApartWithDifferentTops()
    {
        const int count = 1200;
        var layers = Stack(Heaps);
        int low = 0, high = 0;
        for (var index = 0; index < count; index++)
        {
            var direction = Direction(index, count);
            Assert.IsTrue(CloudLayerField.TryExtinction(layers, Radius, direction * (Radius + 82 + 6), out var below));
            Assert.IsTrue(CloudLayerField.TryExtinction(layers, Radius, direction * (Radius + 82 + 18), out var above));
            if (below > 0) low++;
            if (above > 0) high++;
        }
        Assert.IsGreaterThan(0, high);
        Assert.IsLessThan(low / 2, high);
    }

    [TestMethod]
    public void LayersAddUpAndLeaveTheAirBetweenThemClear()
    {
        var both = Stack(Rolls, default, Fibres);
        for (var index = 0; index < 64; index++)
        {
            var direction = Direction(index, 64);
            foreach (var altitude in new[] { 81.9f, 88f, 94.1f, 120f, 137.9f, 142f, 146.1f })
            {
                Assert.IsTrue(CloudLayerField.TryExtinction(both, Radius, direction * (Radius + altitude), out var sum));
                Assert.IsTrue(CloudLayerField.TryExtinction(both with { High = default }, Radius, direction * (Radius + altitude), out var low));
                Assert.IsTrue(CloudLayerField.TryExtinction(both with { Low = default }, Radius, direction * (Radius + altitude), out var high));
                Assert.AreEqual(low + high, sum);
                if (altitude is not (88f or 142f)) Assert.AreEqual(0f, sum);
            }
        }
    }

    [TestMethod]
    public void AdvectionRepeatsAfterOnePeriodAndSeedsDiffer()
    {
        var offset = new Vector3(3.25f, 0, 7.5f);
        int cloudy = 0, changed = 0;
        for (var index = 0; index < 200; index++)
        {
            var point = Direction(index, 200) * (Radius + 90);
            Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Rolls), Radius, point, out var start));
            Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Rolls with { AdvectionOffsetCells = new(256, 0, 256) }), Radius, point, out var repeated));
            Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Rolls with { AdvectionOffsetCells = offset }), Radius, point, out var moved));
            Assert.AreEqual(start, repeated, 1e-3f);
            if (start > 0) cloudy++;
            if (start != moved) changed++;
        }
        Assert.IsGreaterThan(50, cloudy);
        Assert.IsGreaterThan(50, changed);
    }

    [TestMethod]
    public void DeckIsBrightAboveGreyBelowAndDarkerWhenThick()
    {
        float Brightness(float opticalDepth, float altitude)
        {
            // Look across the sun, where direct scattering is weak and the diffuse part decides.
            Assert.IsTrue(CloudLayerField.TrySample(Stack(Deck with { OpticalDepth = opticalDepth }), Radius,
                new(0, Radius + altitude, 0), Vector3.UnitX, Light, out var medium));
            Assert.IsTrue(medium.IsValid);
            return medium.SourceRadiancePerMeter.X / medium.ExtinctionPerMeter.X;
        }

        var top = Brightness(8, 88.5f);
        var below = Brightness(8, 83);
        var storm = Brightness(200, 83);
        Assert.IsGreaterThan(1.3f * below, top);
        Assert.IsGreaterThan(3 * storm, below);
        Assert.IsGreaterThan(0f, storm);
    }

    [TestMethod]
    public void HeapsHaveSoftMarginsAndGrowDenserUpwards()
    {
        var layers = Stack(Heaps);
        var full = Heaps.OpticalDepth / Heaps.ThicknessMeters;
        int cloudy = 0, thin = 0;
        float low = 0, high = 0;
        for (var index = 0; index < 6000; index++)
        {
            var direction = Direction(index, 6000);
            Assert.IsTrue(CloudLayerField.TryExtinction(layers, Radius, direction * (Radius + 82 + 3), out var bottom));
            Assert.IsTrue(CloudLayerField.TryExtinction(layers, Radius, direction * (Radius + 82 + 10), out var middle));
            (low, high) = (MathF.Max(low, bottom), MathF.Max(high, middle));
            if (middle > 0) cloudy++;
            if (middle > 0 && middle < .4f * full) thin++;
        }
        // Hard shells look like pebbles. The first version of the field reached a share of 0.09, this one 0.33.
        Assert.IsGreaterThan(.25f, thin / (float)cloudy);
        Assert.IsGreaterThan(1.2f * low, high);
    }

    [TestMethod]
    public void FineStructureFollowsNoGrid()
    {
        // On a grid, points one spacing apart are more alike than points a little closer or farther apart.
        var stack = Stack(Heaps with { Coverage = 1 });
        var spacing = Heaps.CellSizeMeters / 3;
        double whole = 0, beside = 0;
        const int count = 60000;
        for (var i = 0; i < count; i++)
        {
            var direction = Direction(i, count);
            // Along an axis that is nearly level here, so that all points have about the same height.
            var axis = Math.Abs(direction.X) < .05f ? Vector3.UnitX : Math.Abs(direction.Y) < .05f ? Vector3.UnitY : Vector3.UnitZ;
            if (Math.Abs(Vector3.Dot(direction, axis)) >= .05f) continue;
            var point = direction * (Radius + Heaps.BaseAltitudeMeters + .8f * Heaps.ThicknessMeters);
            float Density(float shift)
            {
                Assert.IsTrue(CloudLayerField.TryExtinction(stack, Radius, point + axis * (shift * spacing), out var extinction));
                return extinction;
            }
            float here = Density(0), before = Density(.75f), next = Density(1), after = Density(1.25f);
            if (here == 0 || before == 0 || next == 0 || after == 0) continue;
            whole += (here - next) * (here - next);
            beside += .5 * ((here - before) * (here - before) + (here - after) * (here - after));
        }
        // The grid of the first version gave 0.95 times beside, bent and turned cells give 1.03.
        Assert.IsGreaterThan(beside, whole);
    }

    [TestMethod]
    public void StormClustersHaveNoWallsAlongTheAxes()
    {
        // Slopes of the covered share over 30 m, which leaves the clusters and drops single heaps. Weighted by the cosine
        // of four times their direction: one when every edge follows an axis, zero without a preferred direction.
        const int size = 40, side = 4;
        var storm = new CloudLayer(90, 40, .6f, 40, 30, 1, 0, 1);
        double along = 0, all = 0;
        for (var seed = 700u; seed < 708; seed++)
        {
            var stack = new CloudLayers(seed, Vector3.UnitX, storm, default, default);
            var share = new float[size, size];
            for (var index = 0; index < size * size * side * side; index++)
            {
                int column = index % (size * side), row = index / (size * side);
                var direction = Vector3.Normalize(new(((float)column / side - size / 2) * 30, Radius, ((float)row / side - size / 2) * 30));
                Assert.IsTrue(CloudLayerField.TryExtinction(stack, Radius, direction * (Radius + 110), out var extinction));
                if (extinction > 0) share[row / side, column / side] += 1f / (side * side);
            }
            for (var row = 1; row < size - 1; row++)
                for (var column = 1; column < size - 1; column++)
                {
                    double x = share[row, column + 1] - share[row, column - 1], z = share[row + 1, column] - share[row - 1, column];
                    var square = x * x + z * z;
                    if (square == 0) continue;
                    along += (x * x * x * x - 6 * x * x * z * z + z * z * z * z) / square;
                    all += square;
                }
        }
        Assert.IsGreaterThan(0, all);
        // Unturned noise gave 0.11 over 16 seeds, turned and bent noise gives -0.06.
        Assert.IsLessThan(.03, along / all);
    }

    [TestMethod]
    public void LastGapsOfADeckWidenUpwardsAndHaveSoftMargins()
    {
        // Straight walls cover the same area at every height and go from clear to dense at once.
        var layer = new CloudLayer(82, 43, .92f, 30, 55, .05f, 0, 0);
        var stack = Stack(layer);
        int low = 0, high = 0, thin = 0;
        const int count = 40000;
        for (var i = 0; i < count; i++)
        {
            var direction = Direction(i, count);
            float Share(float height)
            {
                Assert.IsTrue(CloudLayerField.TryExtinction(stack, Radius, direction * (Radius + layer.BaseAltitudeMeters + height * layer.ThicknessMeters), out var extinction));
                return extinction * layer.ThicknessMeters / layer.OpticalDepth;
            }
            if (Share(.1f) == 0) low++;
            var above = Share(.6f);
            if (above == 0) high++;
            else if (above < .5f) thin++;
        }
        Assert.IsGreaterThan(0, low);
        // Straight walls gave 6.75 percent gaps at both heights and no thin margin, tapered ones 11 and 17 percent and 2.7 percent.
        Assert.IsGreaterThan(1.3 * low, high);
        Assert.IsGreaterThan(.01 * count, thin);
    }

    [TestMethod]
    public void GapsOfADeckCastNoBandsOnTheCloudBesideThem()
    {
        // Few light samples with sharp margins print each gap several times. Every copy ends in a step of brightness.
        var layer = new CloudLayer(87, 52, .8f, 58, 55, .4f, 0, .4f);
        var layers = Stack(layer);
        var sun = Vector3.Normalize(new Vector3(0, .34f, -.94f));
        var light = Light with { SunDirection = sun, LightSampleCount = 4 };
        int inside = 0, steps = 0;
        for (var i = 0; i < 20000; i++)
        {
            // Near the subsolar line of the test the sun stands 20 degrees high.
            var direction = Vector3.Normalize(new Vector3(i % 200 * 15 - 1500, Radius, i / 200 * 30 - 1500));
            var point = direction * (Radius + layer.BaseAltitudeMeters + 8);
            Assert.IsTrue(CloudLayerField.TryExtinction(layers, Radius, point, out var extinction));
            if (extinction == 0) continue;
            inside++;
            float Diffuse(Vector3 position)
            {
                Assert.IsTrue(CloudLayerField.TryOpticalDepthToSun(layers, Radius, position, light, out var depth));
                return CloudLayerField.DiffuseShare / (1 + .75f * (1 - CloudLayerField.DropletAsymmetry) * depth);
            }
            if (MathF.Abs(Diffuse(point) - Diffuse(point + Vector3.UnitZ * .5f)) > .02f) steps++;
        }
        Assert.IsGreaterThan(10000, inside);
        // Sharp margins gave 44 steps among 14,550 points.
        Assert.IsLessThan(.001 * inside, steps);
    }

    [TestMethod]
    [DataRow(.1f)]
    [DataRow(.15f)]
    [DataRow(.2f)]
    public void SmallCellsDoNotThinOutFairWeatherSheets(float coverage)
    {
        // A tenth is too wide for sheets as thin as these. Without its own area each of them lost a third or more.
        const int count = 6000;
        foreach (var convection in new[] { 0, .3f })
        {
            var layer = new CloudLayer(122, 9.8f, coverage, 9, 80, convection, 0, 0);
            Assert.AreEqual(coverage, Covered(layer), coverage == .2f ? .06f : .03f);
        }

        float Covered(CloudLayer layer)
        {
            var layers = Stack(layer);
            return Enumerable.Range(0, count).Count(index => VerticalDepth(layers, layer, Direction(index, count)) > 0) / (float)count;
        }
    }

    [TestMethod]
    public void SmallCellsFadeOutTowardsHeaps()
    {
        const int count = 3000;
        Assert.AreEqual(Depth(1), Depth(.999f), .01f * Depth(1));

        float Depth(float convection)
        {
            var layer = new CloudLayer(122, 9.8f, .8f, 9, 80, convection, 0, 0);
            var layers = Stack(layer);
            return Enumerable.Range(0, count).Sum(index => VerticalDepth(layers, layer, Direction(index, count))) / count;
        }
    }

    [TestMethod]
    public void BrokenSheetsHaveNoEvenlyLitBase()
    {
        // The middle layer of the storm view. Its pieces were smooth discs, whose base had one brightness up to a hard rim.
        var layer = new CloudLayer(122, 9.8f, .45f, 9, 80, .05f, 0, 0);
        var layers = Stack(layer);
        const int count = 20000;
        const float apart = 8;
        int inside = 0, even = 0;
        for (var i = 0; i < count; i++)
        {
            var direction = Direction(i, count);
            var along = Vector3.Normalize(Vector3.Cross(direction, new Vector3(.3f, .5f, .8f)));
            if (Diffuse(direction) is not { } here ||
                Diffuse(Vector3.Normalize(direction * Radius + along * apart)) is not { } beside) continue;
            inside++;
            // Thin margins are evenly white. Only a grey base looks like a disc.
            if (here < .7f * CloudLayerField.DiffuseShare && MathF.Abs(here - beside) < .02f * here) even++;
        }
        Assert.IsGreaterThan(count / 5, inside);
        // Without the small cells 31 percent were even, with them 3 percent.
        Assert.IsLessThan(.1 * inside, even, $"{even} of {inside}");

        float? Diffuse(Vector3 direction)
        {
            var point = direction * (Radius + layer.BaseAltitudeMeters + .1f * layer.ThicknessMeters);
            Assert.IsTrue(CloudLayerField.TryExtinction(layers, Radius, point, out var extinction));
            if (extinction == 0) return null;
            Assert.IsTrue(CloudLayerField.TryOpticalDepthToSun(layers, Radius, point, Light with { SunDirection = direction }, out var depth));
            return CloudLayerField.DiffuseShare / (1 + .75f * (1 - CloudLayerField.DropletAsymmetry) * depth);
        }
    }

    [TestMethod]
    public void SunlitSideShadesGraduallyIntoTheShadow()
    {
        // Light per unit of extinction, sorted by the depth towards the sun. No step from white to grey.
        var layers = Stack(Heaps);
        var samples = new List<(float Depth, float Light)>();
        for (var index = 0; index < 6000; index++)
        {
            var point = Direction(index, 6000) * (Radius + 82 + 9);
            if (!CloudLayerField.TryExtinction(layers, Radius, point, out var extinction) || extinction == 0) continue;
            Assert.IsTrue(CloudLayerField.TryOpticalDepthToSun(layers, Radius, point, Light, out var depth));
            // The view across the sun keeps the phase function constant.
            var across = Vector3.Normalize(Vector3.Cross(Light.SunDirection, new Vector3(1, 0, .3f)));
            Assert.IsTrue(CloudLayerField.TrySample(layers, Radius, point, across, Light, out var medium));
            samples.Add((depth, medium.SourceRadiancePerMeter.X / extinction));
        }
        samples.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        Assert.IsGreaterThan(200, samples.Count);
        for (var index = 1; index < samples.Count; index++)
            Assert.IsLessThanOrEqualTo(samples[index - 1].Light + .02f, samples[index].Light);
        var thin = samples.First(sample => sample.Depth > 1).Light;
        Assert.IsGreaterThan(.35f * samples[0].Light, thin);
        Assert.IsGreaterThan(thin * 1.0001f, samples[0].Light);
    }

    // Fair heaps, broken heaps, a rain deck with last gaps and a thunderstorm, as a game sets them.
    [TestMethod]
    [DataRow(22f, .25f, 15.5f, 55f, .9f, 0f)]
    [DataRow(24f, .56f, 17.6f, 55f, .77f, 0f)]
    [DataRow(38f, .97f, 24f, 55f, .35f, .1f)]
    [DataRow(64f, .55f, 80f, 150f, 1f, 1f)]
    public void DetailKeepsTheCoveredShareAndMostOfTheDepth(float thickness, float coverage, float depth, float cell, float convection, float anvil)
    {
        const int count = 6000;
        var layer = new CloudLayer(88, thickness, coverage, depth, cell, convection, 0, anvil);
        var (smooth, detailed) = (Measure(0), Measure(1));
        Console.WriteLine($"CLOUD DETAIL {coverage}: covered {smooth.Covered:0.000} to {detailed.Covered:0.000}; depth {smooth.Depth:0.00} to {detailed.Depth:0.00}");
        Assert.AreEqual(smooth.Covered, detailed.Covered, .03f);
        Assert.AreEqual(smooth.Depth, detailed.Depth, .25f * smooth.Depth);

        (float Covered, float Depth) Measure(float detail)
        {
            var layers = Stack(layer) with { Detail = detail };
            var depths = Enumerable.Range(0, count).Select(index => VerticalDepth(layers, layer, Direction(index, count))).ToArray();
            return (depths.Count(value => value > .005f * depth) / (float)count, depths.Average());
        }
    }

    [TestMethod]
    public void DetailShapesTheBaseOfHeaps()
    {
        // Columns that are full at the base. Without detail their density there is the same everywhere.
        var heaps = Heaps with { Coverage = 1 };
        var (smooth, detailed) = (Spread(0), Spread(1));
        Console.WriteLine($"CLOUD DETAIL BASE spread {smooth:0.000} to {detailed:0.000}");
        Assert.IsGreaterThan(2 * smooth, detailed);

        float Spread(float detail)
        {
            var values = new List<float>();
            for (var index = 0; index < 4000; index++)
            {
                Assert.IsTrue(CloudLayerField.TryExtinction(Stack(heaps) with { Detail = detail }, Radius,
                    Direction(index, 4000) * (Radius + heaps.BaseAltitudeMeters + .07f * heaps.ThicknessMeters), out var extinction));
                values.Add(extinction);
            }
            var mean = values.Average();
            return MathF.Sqrt(values.Average(value => (value - mean) * (value - mean))) / mean;
        }
    }

    [TestMethod]
    public void DetailRepeatsWithTheAdvectionAndLeavesFibresAlone()
    {
        var cloudy = 0;
        for (var index = 0; index < 400; index++)
        {
            var point = Direction(index, 400) * (Radius + 90);
            Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Heaps) with { Detail = 1 }, Radius, point, out var start));
            Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Heaps with { AdvectionOffsetCells = new(256, 0, 256) }) with { Detail = 1 }, Radius, point, out var repeated));
            Assert.AreEqual(start, repeated, 2e-3f);
            if (start > 0) cloudy++;
            point = Direction(index, 400) * (Radius + 142);
            Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Fibres), Radius, point, out var fibre));
            Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Fibres) with { Detail = 1 }, Radius, point, out var same));
            Assert.AreEqual(fibre, same);
        }
        Assert.IsGreaterThan(50, cloudy);
    }

    [TestMethod]
    public void DetailTakesSkyLightFromBelowItsOwnCloudOnly()
    {
        var sky = new CloudIllumination(Vector3.UnitY, Vector3.Zero, Vector3.One, .98f, Radius, 4);
        var deck = Stack(Deck with { OpticalDepth = 40 });
        var (smooth, detailed) = (Brightness(deck, 83, sky), Brightness(deck with { Detail = 1 }, 83, sky));
        Console.WriteLine($"SKY LIGHT at the base: {smooth:0.0000}; with detail {detailed:0.0000}");
        Assert.IsLessThan(.8f * smooth, detailed);
        // At night nothing tells how much cloud lies above, so the light stays as it was.
        var night = sky with { SunDirection = -Vector3.UnitY };
        Assert.AreEqual(Brightness(deck, 83, night), Brightness(deck with { Detail = 1 }, 83, night), 1e-5f);

        static float Brightness(CloudLayers layers, float altitude, CloudIllumination light)
        {
            // The mean of many places. A single one shows the folds above it.
            var sum = 0f;
            for (var place = 0; place < 100; place++)
            {
                var direction = Vector3.Normalize(new(.004f * (place % 10), 1, .004f * (place / 10)));
                Assert.IsTrue(CloudLayerField.TrySample(layers, Radius, direction * (Radius + altitude), Vector3.UnitX, light, out var medium));
                sum += medium.SourceRadiancePerMeter.X / medium.ExtinctionPerMeter.X;
            }
            return sum / 100;
        }
    }

    [TestMethod]
    public void InvalidInputIsRejectedAndAbsentLayersAreNot()
    {
        var point = new Vector3(0, Radius + 90, 0);
        Assert.IsTrue(CloudLayerField.TryExtinction(Stack(Rolls with { Coverage = 0 }), Radius, point, out var none));
        Assert.AreEqual(0f, none);
        foreach (var layer in new[]
        {
            Rolls with { Coverage = 1.01f }, Rolls with { Coverage = float.NaN }, Rolls with { OpticalDepth = 513 },
            Rolls with { OpticalDepth = -1 }, Rolls with { ThicknessMeters = -1 }, Rolls with { ThicknessMeters = float.NaN },
            Rolls with { BaseAltitudeMeters = -1 }, Rolls with { BaseAltitudeMeters = Radius }, Rolls with { CellSizeMeters = 0 },
            Rolls with { Convection = 2 }, Rolls with { Streaks = -1 }, Rolls with { Anvil = float.NaN },
            Rolls with { AdvectionOffsetCells = new(257, 0, 0) },
        })
            Assert.IsFalse(CloudLayerField.TryExtinction(Stack(layer), Radius, point, out _));
        Assert.IsFalse(CloudLayerField.TryExtinction(default, Radius, point, out _));
        Assert.IsFalse(CloudLayerField.TryExtinction(Stack(Rolls) with { WindAxis = Vector3.Zero }, Radius, point, out _));
        foreach (var detail in new[] { -.01f, 1.01f, float.NaN })
            Assert.IsFalse(CloudLayerField.TryExtinction(Stack(Rolls) with { Detail = detail }, Radius, point, out _));
        Assert.IsFalse(CloudLayerField.TryExtinction(Stack(Rolls), Radius, point with { X = float.NaN }, out _));
        Assert.IsFalse(CloudLayerField.TrySample(Stack(Rolls), Radius, point, Vector3.Zero, Light, out _));
        Assert.IsFalse(CloudLayerField.TrySample(Stack(Rolls), Radius, point, Vector3.UnitX, Light with { LightSampleCount = 9 }, out _));
    }
}

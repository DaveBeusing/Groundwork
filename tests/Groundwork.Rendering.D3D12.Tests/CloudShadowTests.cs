using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class CloudShadowTests
{
    private const float Radius = 8192, Scale = Radius / 4096;
    private static readonly CloudLayers Fair = new(7, Vector3.UnitX, new(90 * Scale, 20 * Scale, .3f, 15, 55 * Scale, 1, 0, 0),
        new(122 * Scale, 4.5f * Scale, .1f, 3, 80 * Scale, .6f, 0, 0), new(140 * Scale, 4 * Scale, .3f, .4f, 60 * Scale, 0, 1, 0));
    private static readonly CloudLayers Broken = new(7, Vector3.UnitX, new(86 * Scale, 28 * Scale, .7f, 20, 55 * Scale, .5f, 0, 0),
        new(122 * Scale, 6 * Scale, .5f, 5, 80 * Scale, .3f, 0, 0), default);
    private static readonly CloudLayers Deck = new(7, Vector3.UnitX, new(82 * Scale, 40 * Scale, 1, 30, 55 * Scale, 0, 0, 0), default,
        new(140 * Scale, 4 * Scale, .8f, 1.2f, 60 * Scale, 0, 1, 0));
    private static readonly CloudLayers Storm = new(7, Vector3.UnitX, new(90 * Scale, 57 * Scale, .6f, 100, 55 * Scale, 1, 0, 1),
        new(122 * Scale, 8 * Scale, .4f, 9, 80 * Scale, .05f, 0, 0), default);
    // Layers far apart, for mountains of 800 m that reach over the lowest one.
    private static readonly CloudLayers Alpine = new(7, Vector3.UnitX, new(400, 150, .6f, 20, 300, .6f, 0, 0),
        new(800, 40, .4f, 5, 400, .3f, 0, 0), new(950, 50, .5f, .8f, 350, 0, 1, 0));

    [TestMethod]
    [DataRow("fair")]
    [DataRow("broken")]
    [DataRow("deck")]
    [DataRow("storm")]
    public void FewSamplesFollowManyInEveryWeather(string weather)
    {
        var layers = Weather(weather);
        var random = new Random(1);
        foreach (var elevation in new[] { 60f, 25, 8 })
        {
            var errors = new float[1500];
            for (var index = 0; index < errors.Length; index++)
            {
                var ground = Vector3.Normalize(new(.15f * (random.NextSingle() - .5f), 1, .15f * (random.NextSingle() - .5f)));
                errors[index] = MathF.Abs(CloudLayerField.SunlightThroughLayers(layers, Radius, ground, Sun(elevation)) -
                    CloudLayerField.SunlightThroughLayers(layers, Radius, ground, Sun(elevation), 64));
            }
            Array.Sort(errors);
            Console.WriteLine($"CLOUD SHADOW {weather} {elevation}: mean={errors.Average():0.0000}; p99={errors[errors.Length * 99 / 100]:0.000}");
            Assert.IsLessThan(.02f, errors.Average());
            Assert.IsLessThan(.1f, errors[errors.Length * 99 / 100]);
        }
    }

    [TestMethod]
    public void LightFollowsTheCoverOfTheSky()
    {
        float Mean(CloudLayers layers)
        {
            var sum = 0f;
            for (var index = 0; index < 400; index++)
                sum += CloudLayerField.SunlightThroughLayers(layers, Radius, Vector3.Normalize(new(.004f * (index % 20), 1, .004f * (index / 20))), Sun(70));
            return sum / 400;
        }

        Assert.IsGreaterThan(.55f, Mean(Fair));
        Assert.IsGreaterThan(Mean(Broken) + .1f, Mean(Fair));
        Assert.IsLessThan(.01f, Mean(Deck));
        // The detail of the clouds leaves the shade alone.
        Assert.AreEqual(Mean(Broken), Mean(Broken with { Detail = 1 }));
        // The estimate for light from all ground around leaves the shapes of the clouds out.
        foreach (var layers in new[] { Fair, Broken, Deck, Storm })
        {
            Console.WriteLine($"CLOUD SHADOW mean={Mean(layers):0.000}; estimate={new RenderCloudShadows(1).MeanSunlight(layers):0.000}");
            Assert.AreEqual(Mean(layers), new RenderCloudShadows(1).MeanSunlight(layers), .15f);
        }
        Assert.AreEqual(1f, new RenderCloudShadows(0).MeanSunlight(Deck));
        // Above all clouds nothing is left in the way.
        Assert.AreEqual(1f, CloudLayerField.SunlightThroughLayers(Deck, Radius, new(0, 1.1f, 0), Sun(70)));
    }

    [TestMethod]
    public void ConstantsLeadFromAnyLocalOriginToThePlanet()
    {
        Assert.AreEqual(144, Unsafe.SizeOf<CloudShadowConstants>());
        var up = Vector3.Normalize(new(.2f, 1, .3f));
        var forward = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ) - .4f * up);
        var skyUp = Vector3.Normalize(up - forward * Vector3.Dot(forward, up));
        var eye = up * (Radius + 20);
        var origin = new Vector3(1500, 7900, 2300);
        var sky = Sky(Fair, eye, forward, skyUp, Sun(40));
        foreach (var world in new[] { Matrix4x4.Identity, Matrix4x4.CreateRotationY(.3f) * Matrix4x4.CreateTranslation(4, -3, 9) })
        {
            var scene = new RenderScene(world, Vector4.One, Matrix4x4.CreateLookTo(eye - origin, forward, up), 1, 1, 5000);
            var constants = CloudShadowConstants.Create(scene, sky, new(.5f) { SunlightInColor = new(.1f, .2f, .3f) });
            foreach (var local in new[] { Vector3.Zero, new(30, -12, 80), new(-400, 250, 90) })
                Assert.IsLessThan(.01f, Vector3.Distance(origin + Vector3.Transform(local, world), Radius * Position(constants, local)));
            Assert.AreEqual(new Vector4(.1f, .2f, .3f, .5f), constants.Light);
            Assert.AreEqual(1 + Fair.BaseAltitudeMeters / Radius, constants.Sun.W);
        }
    }

    // Ground under a walking and a flying camera. The map follows the camera, the shade must not show that.
    [TestMethod]
    [DataRow(2f, 1.5f, 0f, 40f)]
    [DataRow(60f, 40f, 0f, 40f)]
    [DataRow(60f, 40f, 0f, 12f)]
    [DataRow(60f, 40f, 10f, 40f)]
    [DataRow(2f, 1.5f, 10f, 12f)]
    public void ShadeRestsOnTheGroundWhileTheCameraMoves(float altitude, float metersPerSecond, float wind, float elevation)
    {
        var jumps = new List<float>();
        var errors = new List<float>();
        var sun = Sun(elevation);
        var places = Enumerable.Range(0, 240).Select(index => Vector3.Normalize(new(
            (10 + 1.5f * index) * MathF.Cos(index * 2.4f) / Radius, 1, (10 + 1.5f * index) * MathF.Sin(index * 2.4f) / Radius))).ToArray();
        var last = new float[places.Length];
        var exact = new float[places.Length];
        for (var frame = 0; frame < 90; frame++)
        {
            // Ten frames lie between two looks for the slow camera, so that the map moves at all.
            var way = metersPerSecond * frame * (altitude < 10 ? 10 : 1) / 60;
            var eye = Vector3.Normalize(new(way / Radius, 1, .3f * way / Radius)) * (Radius + altitude);
            var layers = Fair with { Low = Fair.Low with { AdvectionOffsetCells = new(wind * frame / 60 / Fair.Low.CellSizeMeters, 0, 0) } };
            var constants = CloudShadowConstants.Create(new(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateLookTo(eye, Vector3.UnitX, Vector3.UnitY), 1, 1, 5000),
                Sky(layers, eye, Vector3.UnitX, Vector3.UnitY, sun), new(1));
            for (var index = 0; index < places.Length; index++)
            {
                var value = Shade(constants, layers, places[index]);
                // A cloud that moves changes the light. Only what goes beyond that is a fault.
                var truth = wind == 0 && frame > 0 ? exact[index] : CloudLayerField.SunlightThroughLayers(layers, Radius, places[index], sun, 64);
                if (frame == 0) errors.Add(MathF.Abs(value - truth));
                else jumps.Add(MathF.Max(0, MathF.Abs(value - last[index]) - MathF.Abs(truth - exact[index])));
                (last[index], exact[index]) = (value, truth);
            }
        }
        jumps.Sort();
        errors.Sort();
        Console.WriteLine($"CLOUD SHADOW STEPS {altitude} m, {metersPerSecond} m/s, wind {wind}, sun {elevation}: p99.9={jumps[jumps.Count * 999 / 1000] * 255:0.00}/255; max={jumps[^1] * 255:0.00}/255; " +
            $"map error mean={errors.Average():0.0000}; max={errors[^1]:0.000}");
        Assert.IsLessThan(2f / 255, jumps[jumps.Count * 999 / 1000]);
        Assert.IsLessThan(.02f, errors.Average());
    }

    // Mountains that stand in the clouds and above them.
    [TestMethod]
    [DataRow("fair")]
    [DataRow("broken")]
    [DataRow("deck")]
    [DataRow("storm")]
    [DataRow("alpine")]
    public void PeaksKeepOnlyTheShadeOfTheCloudsAboveThem(string weather)
    {
        var layers = Weather(weather);
        var random = new Random(11);
        foreach (var elevation in new[] { 60f, 20 })
        {
            var sun = Sun(elevation);
            var eye = new Vector3(0, Radius + 200, 0);
            var constants = CloudShadowConstants.Create(new(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateLookTo(eye, Vector3.UnitX, Vector3.UnitY), 1, 1, 5000),
                Sky(layers, eye, Vector3.UnitX, Vector3.UnitY, sun), new(1));
            var (errors, even, free) = (new List<float>(), new List<float>(), new List<float>());
            var (low, top) = (layers.BaseAltitudeMeters, layers.TopAltitudeMeters);
            for (var index = 0; index < 1200; index++)
            {
                var altitude = low + (top - low) * random.NextSingle();
                var place = Vector3.Normalize(new(.08f * (random.NextSingle() - .5f), 1, .08f * (random.NextSingle() - .5f))) * (1 + altitude / Radius);
                var truth = CloudLayerField.SunlightThroughLayers(layers, Radius, place, sun, 64);
                errors.Add(MathF.Abs(Shade(constants, layers, place) - truth));
                // One fade over the height of all layers.
                var under = place * (1 + low / Radius) / place.Length();
                if (altitude > layers.Low.BaseAltitudeMeters + layers.Low.ThicknessMeters) free.Add(errors[^1]);
                even.Add(MathF.Abs(1 - (top - altitude) / (top - low) * (1 - Shade(constants, layers, under)) - truth));
            }
            errors.Sort();
            Console.WriteLine($"CLOUD SHADOW PEAKS {weather} {elevation}: mean={errors.Average():0.000}; p95={errors[errors.Count * 95 / 100]:0.00}; above the lowest layer: mean={free.DefaultIfEmpty().Average():0.000}; one fade: mean={even.Average():0.000}");
            Assert.IsLessThan(.06f, free.DefaultIfEmpty().Average());
            Assert.IsLessThan(even.Average(), errors.Average());
            Assert.AreEqual(1f, Shade(constants, layers, new(0, 1 + (top + 1) / Radius, 0)));
        }
    }

    // Ground in the image must never read a texel that the pass leaves out.
    [TestMethod]
    [DataRow("fair", .05f, 1f)]
    [DataRow("storm", .05f, 1f)]
    [DataRow("alpine", .05f, 1f)]
    // Peaks around sunrise get their light from below.
    [DataRow("fair", -.2f, 0f)]
    [DataRow("broken", -.2f, 0f)]
    [DataRow("storm", -.2f, 0f)]
    [DataRow("alpine", -.2f, 0f)]
    public void EveryTexelThatTheImageReadsIsWritten(string weather, float sunFrom, float sunTo)
    {
        var layers = Weather(weather);
        var random = new Random(5);
        int read = 0, high = 0, deep = 0, border = 0, night = 0;
        var kept = new List<float>();
        for (var view = 0; view < 400; view++)
        {
            var altitude = (view % 5) switch { 0 => -60f, 1 => 2, 2 => 60, 3 => 250, _ => 3000 };
            var up = Direction();
            var eye = up * (Radius + altitude);
            var forward = Vector3.Normalize(Vector3.Normalize(Vector3.Cross(up, Direction())) - up * (altitude > 1000 ? 2 : random.NextSingle() * 1.4f - .3f));
            var skyUp = Vector3.Normalize(up - forward * Vector3.Dot(forward, up));
            var right = Vector3.Cross(forward, skyUp);
            var rising = sunFrom + (sunTo - sunFrom) * random.NextSingle();
            var sun = up * rising + Vector3.Normalize(Vector3.Cross(up, Direction())) * MathF.Sqrt(1 - rising * rising);
            var sky = Sky(layers, eye, forward, skyUp, sun);
            const float aspect = 16f / 9;
            var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateLookTo(eye, forward, skyUp), 1, 1, 5000);
            var constants = CloudShadowConstants.Create(scene, sky, new(1));
            var image = CloudShadowView.Create(scene, sky, aspect);
            var chart = constants.Chart;
            kept.Add(Share(chart, image, constants.Sun.W, sun));
            for (var pixel = 0; pixel < 60; pixel++)
            {
                var ray = Vector3.Normalize(forward + MathF.Tan(.5f) * ((2 * random.NextSingle() - 1) * aspect * right + (2 * random.NextSingle() - 1) * skyUp));
                // Ground from the sea floor up to the layers, at the distance where this ray meets it.
                var ground = Radius + random.Next(3) switch { 0 => -100f * random.NextSingle(), 1 => 0, _ => layers.TopAltitudeMeters * random.NextSingle() };
                var middle = Vector3.Dot(eye, ray);
                var root = middle * middle - eye.LengthSquared() + ground * ground;
                if (root < 0) continue;
                var distance = -middle - MathF.Sqrt(root) is > 0 and var front ? front : MathF.Sqrt(root) - middle;
                // The planet hides what lies behind its lowest valleys.
                var lowest = middle < -distance ? distance : MathF.Max(0, -middle);
                if (distance <= 0 || distance > 5000 || (eye + ray * lowest).Length() < Radius - 101) continue;
                var place = (eye + ray * distance) / Radius;
                // The planet hides the sun where its light would pass below the lowest valleys.
                var rise = Vector3.Dot(place, sun);
                if (rise < 0 && place.LengthSquared() - rise * rise < (Radius - 101) * (Radius - 101) / (Radius * Radius))
                {
                    night++;
                    continue;
                }
                if (ground > Radius * constants.Sun.W) high++;
                if (ground < Radius - 60) deep++;
                foreach (var (column, row, size) in TexelsOf(chart, constants.Sun.W, sun, place))
                {
                    read++;
                    // The pass always writes the border of the last square, which also serves all ground behind it.
                    var inside = new Vector2(column, row) - First(new(chart.Centre.X, chart.Centre.Y), size);
                    if (size == chart.Centre.Z * 16 && (MathF.Min(inside.X, inside.Y) < 2 || MathF.Max(inside.X, inside.Y) >= CloudShadowChart.Texels - 2))
                    {
                        border++;
                        continue;
                    }
                    Assert.IsTrue(image.Sees(chart.Direction(new Vector2(column, row) * size) * constants.Sun.W, sun, size),
                        $"View {view} at {altitude} m reads a texel of {size * Radius:0.0} m at {distance:0} m that is not written.");
                }
            }
        }
        Console.WriteLine($"CLOUD SHADOW TEXELS {weather} {sunFrom} to {sunTo}: read={read}; border={border}; night={night}; high={high}; deep={deep}; written mean={kept.Average():0.00}; max={kept.Max():0.00}");
        Assert.IsGreaterThan(20000, read - border);
        Assert.IsGreaterThan(500, high);
        Assert.IsGreaterThan(500, deep);

        Vector3 Direction() => Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
    }

    // A walk and a flight that look at the horizon in the middle of the day, the views that the time limit counts.
    [TestMethod]
    [DataRow(2f, 0f)]
    [DataRow(2f, -.3f)]
    [DataRow(60f, -.3f)]
    public void ALookOverTheGroundNeedsASmallPartOfTheMap(float altitude, float slope)
    {
        var (eye, sun) = (new Vector3(0, Radius + altitude, 0), Sun(45));
        var shares = Enumerable.Range(0, 12).Select(turn =>
        {
            var (sine, cosine) = MathF.SinCos(turn * MathF.PI / 6);
            var forward = Vector3.Normalize(new(cosine, slope, sine));
            var up = Vector3.Normalize(Vector3.UnitY - forward * forward.Y);
            var sky = Sky(Fair, eye, forward, up, sun);
            var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateLookTo(eye, forward, up), 1, 1, 5000);
            var constants = CloudShadowConstants.Create(scene, sky, new(1));
            return Share(constants.Chart, CloudShadowView.Create(scene, sky, 16f / 9), constants.Sun.W, sun);
        }).ToArray();
        Console.WriteLine($"CLOUD SHADOW WRITTEN {altitude} m, slope {slope}: mean={shares.Average():0.00}; max={shares.Max():0.00}");
        Assert.IsLessThan(.6f, shares.Max());
    }

    // Part of the texels that were written before, without the middles that a finer square serves.
    private static float Share(in CloudShadowChart chart, in CloudShadowView image, float low, Vector3 sun)
    {
        int all = 0, seen = 0;
        for (var square = 0; square < CloudShadowChart.Levels; square++)
        {
            var size = chart.Centre.Z * (1 << square);
            var centre = new Vector2(chart.Centre.X, chart.Centre.Y);
            var first = First(centre, size);
            for (var y = 0; y < CloudShadowChart.Texels; y += 4)
            for (var x = 0; x < CloudShadowChart.Texels; x += 4)
            {
                var place = (first + new Vector2(x, y)) * size;
                var away = Vector2.Abs(place - centre);
                if (Level(chart, MathF.Max(away.X, away.Y) + 2 * size) < square - .25f) continue;
                all++;
                if (image.Sees(chart.Direction(place) * low, sun, size)) seen++;
            }
        }
        return (float)seen / all;
    }

    private static Vector2 First(Vector2 centre, float size) =>
        new Vector2(MathF.Floor(centre.X / size + .5f), MathF.Floor(centre.Y / size + .5f)) - new Vector2(CloudShadowChart.Texels / 2);

    private static float Level(in CloudShadowChart chart, float distance) =>
        MathF.Max(MathF.Log2(MathF.Max(distance, 1e-9f) / (chart.Centre.Z * 63)), chart.Centre.W);

    // The texels that CloudSunlight reads for a place in radii.
    private static IEnumerable<(float Column, float Row, float Size)> TexelsOf(CloudShadowChart chart, float low, Vector3 sun, Vector3 position)
    {
        var b = Vector3.Dot(position, sun);
        var way = MathF.Sqrt(MathF.Max(0, b * b - position.LengthSquared() + low * low)) - b;
        var place = chart.Place(Vector3.Normalize(position + sun * way));
        var centre = new Vector2(chart.Centre.X, chart.Centre.Y);
        var away = Vector2.Abs(place - centre);
        var level = MathF.Min(Level(chart, MathF.Max(away.X, away.Y)), CloudShadowChart.Levels - 1);
        for (var square = (int)level; square <= (level - MathF.Floor(level) > .75f ? (int)level + 1 : (int)level); square++)
        {
            var size = chart.Centre.Z * (1 << square);
            var first = First(centre, size);
            var texel = Vector2.Clamp(place / size - first, Vector2.Zero, new(CloudShadowChart.Texels - 1.001f));
            for (var corner = 0; corner < 4; corner++)
                yield return (first.X + MathF.Floor(texel.X) + (corner & 1), first.Y + MathF.Floor(texel.Y) + (corner >> 1), size);
        }
    }

    [TestMethod]
    public void EveryDirectionHasOnePlaceOnItsChart()
    {
        var random = new Random(3);
        for (var index = 0; index < 500; index++)
        {
            var up = Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
            foreach (var altitude in new[] { -40f, 2, 300, 4000, 400000 })
            {
                var chart = CloudShadowChart.Create(Fair, Radius, up * (Radius + altitude), Sun(30), 200);
                var direction = Vector3.Normalize(up + .3f * new Vector3(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
                Assert.IsLessThan(1e-5f, Vector3.Distance(direction, chart.Direction(chart.Place(direction))));
                // The visible ground ends inside the last square, and its texels stay smaller than the clouds near the camera.
                Assert.IsLessThan(altitude <= 300 ? .0007f : .02f, chart.Centre.Z);
                Assert.IsTrue(chart.Centre.W is >= 0 and < 1);
            }
        }
    }

    [TestMethod]
    public void OnlySharesAreValid()
    {
        Assert.IsTrue(new RenderCloudShadows(1) { SunlightInColor = new(.5f) }.IsValid);
        foreach (var refused in new[] { new RenderCloudShadows(1.1f), new(-.1f), new(float.NaN), new(1) { SunlightInColor = new(0, 2, 0) } })
            Assert.IsFalse(refused.IsValid);
    }

    // CloudShadow.hlsli in numbers, with a map that holds only the texels in use.
    private static float Shade(in CloudShadowConstants constants, in CloudLayers layers, Vector3 local)
    {
        var sun = new Vector3(constants.Sun.X, constants.Sun.Y, constants.Sun.Z);
        var position = Position(constants, local * Radius);
        var radius = position.Length();
        var b = Vector3.Dot(position, sun);
        var way = MathF.Sqrt(MathF.Max(0, b * b - position.LengthSquared() + constants.Sun.W * constants.Sun.W)) - b;
        var chart = constants.Chart;
        var place = chart.Place(Vector3.Normalize(position + sun * way));
        var centre = new Vector2(chart.Centre.X, chart.Centre.Y);
        var away = Vector2.Abs(place - centre);
        var level = MathF.Max(MathF.Log2(MathF.Max(MathF.Max(away.X, away.Y), 1e-9f) / (chart.Centre.Z * 63)), chart.Centre.W);
        Assert.IsLessThan(CloudShadowChart.Levels, level, "The ground near the camera lies inside the map.");
        level = MathF.Min(level, CloudShadowChart.Levels - 1);
        var next = Math.Clamp(4 * (level - MathF.Floor(level)) - 3, 0, 1);
        var all = Light(constants, layers);
        if (radius <= constants.Sun.W) return all;
        var upper = layers.Middle.IsPresent || layers.High.IsPresent ? Light(constants, layers with { Low = default }) : 1;
        var lowest = MathF.Min(all / MathF.Max(upper, 1f / 65535), 1);
        var above = Vector4.Clamp((constants.Tops - new Vector4(radius)) * constants.Thin, Vector4.Zero, Vector4.One);
        return (1 - above.X * (1 - lowest)) * (1 - (above.Z + (above.Y - above.Z) * chart.Axis.Z) * (1 - upper));

        float Light(in CloudShadowConstants from, in CloudLayers clouds)
        {
            var light = Square(from, clouds, (int)level);
            return next > 0 ? light + next * (Square(from, clouds, (int)level + 1) - light) : light;
        }

        float Square(in CloudShadowConstants from, in CloudLayers clouds, int index)
        {
            var size = from.Chart.Centre.Z * (1 << index);
            var (x, y) = (MathF.Floor(place.X / size), MathF.Floor(place.Y / size));
            var (u, v) = (place.X / size - x, place.Y / size - y);
            // Only texels that the square holds.
            var first = new Vector2(MathF.Floor(centre.X / size + .5f), MathF.Floor(centre.Y / size + .5f)) - new Vector2(CloudShadowChart.Texels / 2);
            Assert.IsTrue(x >= first.X && y >= first.Y && x + 1 < first.X + CloudShadowChart.Texels && y + 1 < first.Y + CloudShadowChart.Texels);
            return (Texel(from, clouds, x, y, size) * (1 - u) + Texel(from, clouds, x + 1, y, size) * u) * (1 - v) +
                (Texel(from, clouds, x, y + 1, size) * (1 - u) + Texel(from, clouds, x + 1, y + 1, size) * u) * v;
        }

        float Texel(in CloudShadowConstants from, in CloudLayers clouds, float column, float row, float size) =>
            CloudLayerField.SunlightThroughLayers(clouds, Radius, from.Chart.Direction(new Vector2(column, row) * size) * from.Sun.W, sun);
    }

    private static Vector3 Position(in CloudShadowConstants constants, Vector3 local)
    {
        var place = new Vector4(local, 1);
        return new(Vector4.Dot(place, constants.X), Vector4.Dot(place, constants.Y), Vector4.Dot(place, constants.Z));
    }

    private static CloudLayers Weather(string name) => name switch { "fair" => Fair, "broken" => Broken, "deck" => Deck, "alpine" => Alpine, _ => Storm };

    private static Vector3 Sun(float degrees)
    {
        var (sine, cosine) = MathF.SinCos(degrees * MathF.PI / 180);
        return Vector3.Normalize(new(cosine, sine, .1f));
    }

    private static RenderSky Sky(in CloudLayers layers, Vector3 eye, Vector3 forward, Vector3 up, Vector3 sun) =>
        new(eye, forward, up, 1, Radius, Radius + 300, 80, 28, new(.0012f), new(.002f), new(.0014f), new(.0024f), sun, 16, .009f, 7)
        { CloudLayers = layers, CloudLighting = new(sun, new(16), new(.265f), .95f, 200, 4) };
}

public sealed partial class PresentationSmokeTests
{
    // Large enough that the drops in the distance cover many pixels.
    private const int SprayWidth = 384, SprayHeight = 216;

    private static RenderFrame SprayBelowADeck(out int count)
    {
        var frame = WithGlobeWater(WithGlobeLayers(SessionGlobeFrame(12, -.25f), ClosedDeck), 1);
        var eye = frame.Sky!.Value.EyeMeters;
        var up = Vector3.Normalize(new((float)eye.X, (float)eye.Y, (float)eye.Z));
        var ground = up * (GlobeRadius + 1);
        var scene = frame.Scene!.Value;
        // The light in deep water has no dark twin to compare with.
        var water = scene.Water!.Value with
        {
            Wind = .9f, Deep = default, Sunlight = new(frame.Sky!.Value.SunDirection, new(.5f), new(.1f)),
            Shore = new(new(ground.X, ground.Y, ground.Z), Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ)), 64, 2,
                Enumerable.Repeat(-.4f, 64 * 64).ToArray()),
        };
        var puffs = new SprayPuff[WaterSpray.Maximum];
        count = 0;
        for (var second = 0; second < 60 && count < 150; second++)
        {
            water = water with { Seconds = 1.7 * second };
            count = WaterSpray.Fill(water, WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, SprayWidth, SprayHeight,
                scene.NearPlane, scene.FarPlane, water.Sunlight, null), puffs);
        }
        foreach (var puff in puffs.AsSpan(0, count))
            Assert.IsLessThan(.01f, CloudLayerField.SunlightThroughLayers(ClosedDeck, GlobeRadius,
                (puff.Position + new Vector3((float)eye.X, (float)eye.Y, (float)eye.Z)) / GlobeRadius, frame.Sky!.Value.SunDirection));
        return frame with { Scene = scene with { Water = water } };
    }

    [TestMethod]
    public void TheSprayOfTheShadeCheckFliesBelowAClosedDeck()
    {
        _ = SprayBelowADeck(out var count);
        Assert.IsGreaterThan(149, count);
    }

    /// <summary>Below a closed deck, water and spray look as without direct sunlight.</summary>
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraSceneOutputCloudShadowsReachTheSpray()
    {
        var diagnostics = new ResourceDiagnostics();
        using var gpu = SessionGlobeDevice(resources: diagnostics);
        var frame = SprayBelowADeck(out _);
        var calm = Render(1, null, spray: false);
        var bright = Render(1, null);
        var shaded = Render(1, new(1));
        var dark = Render(0, null);
        int drops = 0, dimmed = 0, worst = 0;
        for (var y = 0; y < bright.Height; y++)
        for (var x = 0; x < bright.Width; x++)
        {
            for (var channel = 0; channel < 3; channel++)
                worst = Math.Max(worst, Math.Abs(shaded.ColorAt(x, y)[channel] - dark.ColorAt(x, y)[channel]));
            if (bright.ColorAt(x, y)[1] - calm.ColorAt(x, y)[1] < 8) continue;
            drops++;
            if (bright.ColorAt(x, y)[1] - shaded.ColorAt(x, y)[1] > 4) dimmed++;
        }
        Console.WriteLine($"SPRAY SHADE drops={drops}; dimmed={dimmed}; worst difference to no sunlight={worst}");
        Assert.IsGreaterThan(50, drops);
        Assert.IsGreaterThan(drops * 9 / 10, dimmed);
        Assert.IsLessThanOrEqualTo(3, worst);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(float direct, RenderCloudShadows? shadows, bool spray = true)
        {
            var scene = frame.Scene!.Value;
            var water = scene.Water!.Value;
            var image = RenderSessionGlobe(gpu, frame with
            {
                Scene = scene with
                {
                    CloudShadows = shadows,
                    Water = water with { Shore = spray ? water.Shore : null, Sunlight = water.Sunlight!.Value with { Direct = new(.5f * direct) } },
                },
            }, D3D12OpticalStatus.ReadyRasterForeground, SprayWidth, SprayHeight);
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            if (spray) Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.Spray, out _));
            return image;
        }
    }

    /// <summary>The shaders against the CPU reference, for a color that holds its light, for terrain with sunlight, for a
    /// frozen sea, whose ice has no glint, and for a color between a closed deck and the clouds above.</summary>
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow("color")]
    [DataRow("sunlit")]
    [DataRow("ice")]
    [DataRow("peak")]
    public void WarpVolumeAuroraSceneOutputCloudShadowsFollowTheReference(string ground)
    {
        var (sunlit, ice, peak) = (ground == "sunlit", ground == "ice", ground == "peak");
        var color = !sunlit && !ice;
        using var gpu = SessionGlobeDevice(normals: sunlit);
        // The broken weather of CloudShadowTests: full sunlight, half shade and dark ground in one picture.
        var layers = new CloudLayers(7, Vector3.UnitX, new(86, 28, .7f, 20, 55, .5f, 0, 0), new(122, 6, .5f, 5, 80, .3f, 0, 0), default);
        // A smaller planet lifts the ground over the deck.
        var radius = peak ? GlobeRadius - 30 : GlobeRadius;
        if (peak) layers = layers with { Low = new(4, 8, 1, 20, 55, 0, 0, 0), Middle = layers.Low with { BaseAltitudeMeters = 116 } };
        var frame = WithGlobeLayers(SessionGlobeFrame(40, -.45f), layers);
        frame = frame with { Sky = frame.Sky!.Value with { PlanetRadiusMeters = radius } };
        var sun = frame.Sky!.Value.SunDirection;
        if (ice)
        {
            var eye = new PropPoint(frame.Sky!.Value.EyeMeters.X, frame.Sky!.Value.EyeMeters.Y, frame.Sky!.Value.EyeMeters.Z);
            var length = Math.Sqrt(eye.LengthSquared);
            var edges = new float[RenderIce.Longitudes];
            frame = WithGlobeWater(frame, 1);
            frame = frame with { Scene = frame.Scene!.Value with { Water = frame.Scene!.Value.Water!.Value with
            {
                // The light in deep water has no dark twin to compare with.
                Wind = 0, Deep = default, Ice = new(new(eye.X / length, eye.Y / length, eye.Z / length), edges, edges, .1f),
            } } };
        }
        // Without direct light, with all of it, and with the share that the clouds let through.
        var dark = Render(0, null);
        var bright = Render(1, null);
        AssertVolumeAuroraSame(bright, Render(1, new(0)));
        var shaded = Render(1, new(1) { SunlightInColor = color ? Vector3.One : default });
        AssertVolumeAuroraSame(shaded, Render(1, new(1) { SunlightInColor = color ? Vector3.One : default }));

        var detailed = Render(1, new(1) { SunlightInColor = color ? Vector3.One : default }, detail: 1);
        for (var y = 0; y < shaded.Height; y++)
        for (var x = 0; x < shaded.Width; x++)
            if (shaded.DepthAt(x, y) < 1)
                Assert.IsTrue(shaded.ColorAt(x, y).SequenceEqual(detailed.ColorAt(x, y)), $"Cloud detail changed the shade at {x},{y}.");

        var scene = frame.Scene!.Value;
        var projection = scene.View * Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)shaded.Width / shaded.Height, scene.NearPlane, scene.FarPlane);
        Assert.IsTrue(Matrix4x4.Invert(projection, out var inverse));
        var errors = new List<float>();
        int lit = 0, covered = 0;
        for (var y = 0; y < shaded.Height; y++)
        for (var x = 0; x < shaded.Width; x++)
        {
            Assert.AreEqual(bright.DepthAt(x, y), shaded.DepthAt(x, y));
            var light = Green(bright, x, y) - Green(dark, x, y);
            if (shaded.DepthAt(x, y) == 1 || light < .1f) continue;
            var clip = Vector4.Transform(new Vector4((x + .5f) * 2 / shaded.Width - 1, 1 - (y + .5f) * 2 / shaded.Height, shaded.DepthAt(x, y), 1), inverse);
            var position = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
            var expected = CloudLayerField.SunlightThroughLayers(layers, radius, position / radius, sun);
            if (expected > .95f) lit++;
            if (expected < .05f) covered++;
            errors.Add(MathF.Abs((Green(shaded, x, y) - Green(dark, x, y)) / light - expected));
        }
        errors.Sort();
        Console.WriteLine($"CLOUD SHADOW {ground}: ground={errors.Count}; lit={lit}; covered={covered}; " +
            $"error mean={errors.Average():0.0000}; p99={errors[errors.Count * 99 / 100]:0.000}; max={errors[^1]:0.000}");
        Assert.IsGreaterThan(5000, errors.Count);
        Assert.IsGreaterThan(200, lit);
        Assert.IsGreaterThan(200, covered);
        Assert.IsLessThan(.02f, errors.Average());
        Assert.IsLessThan(.1f, errors[errors.Count * 99 / 100]);
        CloseFilteringDevice(gpu);

        OffscreenFrame Render(float direct, RenderCloudShadows? shadows, float detail = 0) => RenderSessionGlobe(gpu, frame with
        {
            Sky = frame.Sky!.Value with { CloudLayers = layers with { Detail = detail } },
            Scene = frame.Scene!.Value with
            {
                // Ground that shows through the gaps of the ice must not change with the light of the water.
                Tint = new(new Vector3(color ? direct : 1), 1), CloudShadows = shadows,
                Sunlight = sunlit ? new RenderSunlight(sun, new(.8f * direct), new(.2f)) : null,
                Water = ice ? frame.Scene!.Value.Water!.Value with { Sunlight = new(sun, new(.5f * direct), new(.1f)) } : null,
            },
        }, D3D12OpticalStatus.ReadyRasterForeground);

        // Dark enough for the straight part of the tone curve.
        static float Green(OffscreenFrame image, int x, int y)
        {
            var value = image.ColorAt(x, y)[1] / 255f;
            return value <= .04045f ? value / 12.92f : MathF.Pow((value + .055f) / 1.055f, 2.4f);
        }
    }
}

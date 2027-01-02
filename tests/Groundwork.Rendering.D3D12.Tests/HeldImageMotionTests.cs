using System.Globalization;
using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>The held image of a made-up landscape against the same landscape drawn for the new camera.</summary>
[TestClass]
public sealed class HeldImageMotionTests
{
    private const int Width = 480, Height = 270, Steps = 1024;
    private const float FieldOfView = .95f, Nearest = .5f;
    public TestContext TestContext { get; set; } = null!;

    public enum Place { Valley, Forest, Flight }

    private sealed record Landscape(float Eye, float Tilt, float Relief, (Vector2 Foot, float Radius)[] Trunks)
    {
        internal static Landscape Create(Place place)
        {
            var random = new Random(637);
            // A trunk for each 36 square metres, and none within three metres of both cameras.
            var trunks = place != Place.Forest ? [] : Enumerable.Range(0, 700)
                .Select(_ => (Foot: new Vector2(random.NextSingle() * 160 - 80, random.NextSingle() * -160 + 10), Radius: .15f + .2f * random.NextSingle()))
                .Where(static trunk => Vector2.Distance(trunk.Foot, new(0, Math.Clamp(trunk.Foot.Y, -5, 0))) > 3 &&
                    Vector2.Distance(trunk.Foot, new(Math.Clamp(trunk.Foot.X, 0, 5), 0)) > 3).ToArray();
            return place switch
            {
                Place.Flight => new(74, -.59f, 6, trunks),
                Place.Forest => new(1.65f, 0, .5f, trunks),
                _ => new(1.65f, 0, 6, trunks),
            };
        }

        internal float Ground(float x, float z) => Relief * (MathF.Sin(x * .021f) * MathF.Cos(z * .017f) + .3f * MathF.Sin(x * .083f + 1) * MathF.Sin(z * .071f));

        internal HeldImageCamera Camera(Vector3 step, float turn)
        {
            var eye = new Vector3(step.X, Ground(0, 0) + Eye + step.Y, -step.Z);
            var (sine, cosine) = MathF.SinCos(turn);
            return new(Matrix4x4.CreateLookTo(eye, new(sine, Tilt, -cosine), Vector3.UnitY), FieldOfView, Width, Height);
        }

        /// <summary>Distance along the view direction and the color of the nearest surface. Infinity is the sky.</summary>
        internal (float Distance, float Color) Trace(in HeldImageCamera camera, Matrix4x4 world, int x, int y)
        {
            var slope = camera.Slope;
            var ray = Vector3.TransformNormal(new(((x + .5f) / Width * 2 - 1) * slope.X, (1 - (y + .5f) / Height * 2) * slope.Y, -1), world);
            var eye = world.Translation;
            var (nearest, color) = (float.PositiveInfinity, 0f);
            var previous = 0f;
            for (var distance = .5f; distance < 3000; distance += MathF.Max(.05f, distance * .01f))
            {
                if (Above(distance) > 0)
                {
                    previous = distance;
                    continue;
                }
                var (low, high) = (previous, distance);
                for (var turn = 0; turn < 16; turn++)
                    if (Above((low + high) / 2) > 0) low = (low + high) / 2; else high = (low + high) / 2;
                nearest = high;
                var point = eye + ray * high;
                color = .5f + .25f * MathF.Sin(point.X * .9f) * MathF.Sin(point.Z * .9f) + .2f * MathF.Sin(point.X * .05f);
                break;
            }
            foreach (var (foot, radius) in Trunks)
            {
                var toward = new Vector2(ray.X, ray.Z);
                var offset = new Vector2(eye.X, eye.Z) - foot;
                var (a, b, c) = (Vector2.Dot(toward, toward), Vector2.Dot(toward, offset), Vector2.Dot(offset, offset) - radius * radius);
                if (b * b - a * c is not (> 0 and var root) || (-b - MathF.Sqrt(root)) / a is not (> 0 and var hit) || hit >= nearest ||
                    eye.Y + ray.Y * hit > Ground(foot.X, foot.Y) + 14)
                    continue;
                (nearest, color) = (hit, .1f);
            }
            return (nearest, color);

            float Above(float distance)
            {
                var point = eye + ray * distance;
                return point.Y - Ground(point.X, point.Z);
            }
        }

        internal (float[] Distance, float[] Color) Draw(in HeldImageCamera camera)
        {
            Assert.IsTrue(Matrix4x4.Invert(camera.View, out var world));
            var (distances, colors, view) = (new float[Width * Height], new float[Width * Height], camera);
            Parallel.For(0, Width * Height, index => (distances[index], colors[index]) = Trace(view, world, index % Width, index / Width));
            return (distances, colors);
        }
    }

    private static (HeldImageCoverage Coverage, float Wrong, HeldImageCoverage Truth) Compare(Landscape landscape, Vector3 step, float turn, int steps = Steps)
    {
        var (held, now) = (landscape.Camera(default, 0), landscape.Camera(step, turn));
        var (before, expected) = (landscape.Draw(held), landscape.Draw(now));
        var motion = new HeldImageMotion(held, now, Nearest);
        var sources = new HeldImageSource[Width * Height];
        var wrong = 0;
        var hidden = new HeldImageSource[sources.Length];
        Assert.IsTrue(Matrix4x4.Invert(now.View, out var world));
        Parallel.For(0, sources.Length, index =>
        {
            var sample = motion.Sample((x, y) => before.Distance[y * Width + x], index % Width, index / Width, steps);
            sources[index] = sample.Source;
            hidden[index] = Truth(before.Distance, held, world, expected.Distance[index], index % Width, index / Width);
            var color = before.Color[(int)(sample.Pixel.Y + .5f) * Width + (int)(sample.Pixel.X + .5f)];
            // A surface in the place of sky, sky in the place of a surface, or another surface.
            if (sample.Source == HeldImageSource.Sky != float.IsPositiveInfinity(expected.Distance[index]) && sample.Source is HeldImageSource.Sky or HeldImageSource.Surface ||
                sample.Source == HeldImageSource.Surface && MathF.Abs(color - expected.Color[index]) > .25f)
                Interlocked.Increment(ref wrong);
        });
        return (HeldImageCoverage.Measure(sources, Width), (float)wrong / sources.Length, HeldImageCoverage.Measure(hidden, Width));
    }

    /// <summary>What the held image knows about the surface that is really there.</summary>
    private static HeldImageSource Truth(float[] before, in HeldImageCamera held, Matrix4x4 world, float distance, int x, int y)
    {
        var sky = float.IsPositiveInfinity(distance);
        if (sky)
            distance = 1e7f;
        var slope = held.Slope;
        var place = Vector3.Transform(Vector3.Transform(new Vector3(((x + .5f) / Width * 2 - 1) * slope.X, (1 - (y + .5f) / Height * 2) * slope.Y, -1) * distance, world), held.View);
        if (place.Z >= 0)
            return HeldImageSource.Outside;
        var (px, py) = ((place.X / -place.Z / slope.X + 1) * Width / 2 - .5f, (1 - place.Y / -place.Z / slope.Y) * Height / 2 - .5f);
        if (px < 0 || py < 0 || px > Width - 1 || py > Height - 1)
            return HeldImageSource.Outside;
        // Visible if one of the four pixels around the place lies as far away or farther.
        var farthest = 0f;
        for (var dy = 0; dy < 2; dy++)
        for (var dx = 0; dx < 2; dx++)
            farthest = MathF.Max(farthest, before[Math.Min(Height - 1, (int)py + dy) * Width + Math.Min(Width - 1, (int)px + dx)]);
        return farthest < -place.Z * .97f ? HeldImageSource.Uncovered : sky ? HeldImageSource.Sky : HeldImageSource.Surface;
    }

    [TestMethod]
    public void HeldImageOfTheSameCameraIsExact()
    {
        foreach (var place in Enum.GetValues<Place>())
        {
            var landscape = Landscape.Create(place);
            var camera = landscape.Camera(default, 0);
            var image = landscape.Draw(camera);
            var motion = new HeldImageMotion(camera, camera, Nearest);
            for (var y = 0; y < Height; y += 3)
            for (var x = 0; x < Width; x += 3)
            {
                var sample = motion.Sample((px, py) => image.Distance[py * Width + px], x, y, 64);
                Assert.AreEqual(float.IsPositiveInfinity(image.Distance[y * Width + x]) ? HeldImageSource.Sky : HeldImageSource.Surface, sample.Source, $"{place} {x},{y}");
                Assert.IsLessThan(.1f, Vector2.Distance(sample.Pixel, new(x, y)));
            }
        }
    }

    /// <param name="largest">Limit for the largest connected area without data, in percent of the image.</param>
    /// <param name="deviation">Limit for the difference to the area that the held image really misses, in percent.</param>
    [TestMethod]
    // The change between orbit and ground, 74 m above the ground and looking ahead and down. A craft sinks by up to 1.5 m in 77 ms.
    [DataRow(Place.Flight, 0f, -1.5f, 0f, 0f, 2f, 1f)]
    [DataRow(Place.Flight, 0f, 0f, 5f, 0f, 2f, 1f)]
    // Open land and forest while walking.
    [DataRow(Place.Valley, 0f, 0f, 5f, 0f, 2f, 1f)]
    [DataRow(Place.Forest, 0f, 0f, .2f, 0f, 2f, 2f)]
    // These miss the 2 % of the issue, because the held image does not contain the place.
    [DataRow(Place.Flight, 0f, -5f, 0f, 0f, 5f, 1f)]
    [DataRow(Place.Forest, 0f, 0f, 5f, 0f, 6f, 4f)]
    [DataRow(Place.Valley, 5f, 0f, 0f, 0f, 24f, 1f)]
    [DataRow(Place.Valley, 0f, 0f, 0f, 3f, 7f, 1f)]
    [DataRow(Place.Valley, 0f, 0f, 0f, 30f, 42f, 1f)]
    public void HeldImageMissesOnlyWhatItNeverShowed(Place place, float side, float up, float ahead, float degrees, float largest, float deviation)
    {
        var (coverage, wrong, truth) = Compare(Landscape.Create(place), new(side, up, ahead), degrees * MathF.PI / 180);
        var text = string.Create(CultureInfo.InvariantCulture, $"{place}, {side}/{up}/{ahead} m, {degrees} degrees: {coverage}, missing {truth}, wrong {wrong:P2}.");
        TestContext.WriteLine(text);
        Assert.IsLessThanOrEqualTo(largest / 100, coverage.LargestHole, text);
        Assert.IsLessThanOrEqualTo(deviation / 100, MathF.Abs(coverage.Uncovered + coverage.Outside - truth.Uncovered - truth.Outside), text);
        Assert.IsLessThanOrEqualTo(.05f, wrong, text);
    }

    [TestMethod]
    public void HeldImageCoverageMeasuresConnectedAreas()
    {
        const HeldImageSource a = HeldImageSource.Surface, u = HeldImageSource.Uncovered, o = HeldImageSource.Outside;
        // The end of one row does not touch the start of the next.
        var coverage = HeldImageCoverage.Measure([u, a, a, o, o, a, u, u, o, a, a, o], 4);
        Assert.AreEqual(new HeldImageCoverage(3 / 12f, 4 / 12f, 4 / 12f, 2 / 12f), coverage);
        Assert.ThrowsExactly<ArgumentException>(() => HeldImageCoverage.Measure([a, a, a], 2));
    }

    [TestMethod]
    public void HeldImageRefusesCamerasWithoutAnExtent()
    {
        var camera = Landscape.Create(Place.Valley).Camera(default, 0);
        Assert.ThrowsExactly<ArgumentException>(() => new HeldImageMotion(camera, camera with { Width = 0 }, Nearest));
        Assert.ThrowsExactly<ArgumentException>(() => new HeldImageMotion(camera, camera with { View = default }, Nearest));
        Assert.ThrowsExactly<ArgumentException>(() => new HeldImageMotion(camera, camera, float.NaN));
    }
}

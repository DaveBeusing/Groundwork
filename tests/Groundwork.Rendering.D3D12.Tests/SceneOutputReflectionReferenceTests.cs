using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputReflectionReferenceTests
{
    private const float FieldOfView = 1, Near = .08f, Far = 12_000;

    private readonly record struct Box(Vector3 Minimum, Vector3 Maximum);

    // In meters around the camera: y is up, and the view looks along z before it turns.
    private static readonly Box[] Boxes =
    [
        new(new(-9, -2, 12), new(-5, 2, 15)), new(new(-1, -2, 18), new(2, 5, 21)), new(new(5, -2, 14), new(9, 1, 16)),
        new(new(3, 1, 24), new(6, 3, 26)), new(new(-40, -2, 90), new(40, 14, 95)),
        // A post before the others.
        new(new(.6f, -2, 7), new(.75f, 1, 7.15f)),
    ];

    [TestMethod]
    [DataRow(1)]
    [DataRow(97)]
    [DataRow(163)]
    [DataRow(1920)]
    public void EveryCellHoldsTheNearestDepthOfItsPixels(int width)
    {
        var height = Math.Max(width * 9 / 16, 1);
        var constants = SceneReflection.Prepare(FieldOfView, width, height, Near, Far);
        var random = new Random(7);
        var depth = new float[width * height];
        for (var index = 0; index < depth.Length; index++) depth[index] = random.NextSingle();
        var pyramid = SceneReflection.BuildPyramid(constants, depth);
        Assert.HasCount(constants.Levels, pyramid);
        for (var level = 0; level < pyramid.Length; level++)
        {
            var extent = SceneReflection.Extent(constants, level);
            var expected = new float[extent.Width * extent.Height];
            Array.Fill(expected, 2);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                ref var cell = ref expected[(y >> level) * extent.Width + (x >> level)];
                cell = Math.Min(cell, depth[y * width + x]);
            }
            CollectionAssert.AreEqual(expected, pyramid[level], $"Level {level}.");
        }
    }

    /// <summary>A plane mirror before colored boxes, against an exact ray tracer.</summary>
    [TestMethod]
    [DataRow(320, -.1f, 0f, false)]
    [DataRow(320, -.1f, 0f, true)]
    [DataRow(320, -.35f, 0f, false)]
    [DataRow(320, -.2f, .5f, false)]
    [DataRow(320, -.2f, .5f, true)]
    [DataRow(1920, -.1f, 0f, false)]
    [DataRow(1920, -.1f, 0f, true)]
    public void PlaneMirrorShowsTheBoxesOfAnExactRayTracer(int width, float pitch, float roll, bool mirrorInPyramid)
    {
        var view = new View(width, pitch, roll);
        var height = view.Height;
        var spacing = width / 320;
        var up = view.ToCamera(Vector3.UnitY);
        int visible = 0, missed = 0, sky = 0, invented = 0, hidden = 0, wrong = 0, steps = 0, rays = 0, capped = 0;
        var worst = 0f;
        var pyramid = SceneReflection.BuildPyramid(view.Constants, mirrorInPyramid ? view.Depth
            : [.. view.Depth.Select((depth, index) => view.Hits[index] == Mirror ? 1 : depth)]);
        for (var y = 0; y < height; y += spacing)
        for (var x = 0; x < width; x += spacing)
        {
            if (view.Hits[y * width + x] != Mirror) continue;
            var hit = SceneReflection.Trace(view.Constants, pyramid, x, y, view.Depth[y * width + x], up, up);
            rays++;
            steps += hit.Steps;
            if (hit.Steps == SceneReflection.MaximumSteps) capped++;
            var origin = view.Position(x, y);
            var direction = Vector3.Reflect(Vector3.Normalize(origin), Vector3.UnitY);
            var (box, distance) = Intersect(origin, direction);
            if (box < 0)
            {
                sky++;
                if (hit.Found && !view.NearBoundary(x, y)) invented++;
                continue;
            }
            var target = origin + distance * direction;
            if (!view.Shows(target, box, out var place))
            {
                hidden++;
                if (hit.Found && !view.NearBoundary(x, y)) wrong++;
                continue;
            }
            visible++;
            if (!hit.Found)
            {
                if (!view.NearBoundary(x, y) && view.ShowsAround(place, box)) missed++;
                continue;
            }
            // Close to the lower edge of the image a reflection fades out. At the upper edge it does where that edge shows only ground.
            var edge = view.ShowsSkyAt(hit.X) ? 1 - hit.Y / height : MathF.Min(hit.Y, height - hit.Y) / height;
            // Just inside the margin the weight rounds to one.
            if (MathF.Abs(edge - SceneReflection.EdgeShare) > 1e-3f)
                Assert.AreEqual(edge > SceneReflection.EdgeShare, hit.Weight == 1, $"Weight {hit.Weight} at {edge} of the image.");
            var error = Vector2.Distance(place, new(hit.X, hit.Y));
            if (error > 2 && view.NearBoundary(x, y)) continue;
            if (view.Hits[(int)hit.Y * width + (int)hit.X] != box)
            {
                wrong++;
                continue;
            }
            worst = Math.Max(worst, error);
        }
        Console.WriteLine($"PLANE MIRROR {width}x{height} pitch={pitch}; roll={roll}; in pyramid={mirrorInPyramid}: rays={rays}; visible={visible}; missed={missed}; " +
            $"worst={worst:0.00} px; sky={sky}; invented={invented}; hidden={hidden}, wrong={wrong}; steps={(double)steps / rays:0.0}; capped={capped}");
        Assert.IsGreaterThan(2000, visible);
        Assert.IsGreaterThan(500, sky);
        Assert.AreEqual(0, missed);
        Assert.AreEqual(0, invented);
        Assert.IsLessThanOrEqualTo(2, worst);
        // A ray that passes closely behind a surface takes it for the thing it meets, because the image shows no thickness.
        Assert.IsLessThanOrEqualTo(rays / 1000, wrong);
        // A ray along the edge of a thing walks pixel by pixel and may give up. That must stay rare.
        Assert.IsLessThanOrEqualTo(rays / 500, capped);
        Assert.IsLessThan(40, (double)steps / rays);
    }

    /// <summary>Waves can turn a ray below the surface, where the planet itself would stand before every picture.</summary>
    [TestMethod]
    public void RayBelowTheSurfaceShowsNothing()
    {
        var view = new View(320, -.1f, 0);
        var pyramid = SceneReflection.BuildPyramid(view.Constants, view.Depth);
        var up = view.ToCamera(Vector3.UnitY);
        // This pixel mirrors the middle box.
        const int x = 160, y = 110;
        var depth = view.Depth[y * view.Width + x];
        Assert.AreEqual(Mirror, view.Hits[y * view.Width + x]);
        Assert.IsGreaterThan(0, SceneReflection.Trace(view.Constants, pyramid, x, y, depth, up, up).Weight);
        var away = view.ToCamera(Vector3.Normalize(new(0, 1, .3f)));
        Assert.AreEqual(default, SceneReflection.Trace(view.Constants, pyramid, x, y, depth, away, up));
    }

    /// <summary>A camera that looks down cuts the forest at the far shore. The water must not show the sky from there on.</summary>
    [TestMethod]
    public void RayAboveTheImageFollowsItsFirstRowAndSlowlyEnds()
    {
        // The upper edge of the image lies 9 degrees over the horizon, and a wall fills the distance.
        const int width = 320, height = 180;
        const float pitch = -.35f;
        var constants = SceneReflection.Prepare(FieldOfView, width, height, Near, Far);
        var turn = Matrix4x4.CreateRotationX(pitch);
        var up = new Vector3(0, turn.M22, -turn.M32);
        var depth = Enumerable.Repeat(constants.DepthScale - constants.DepthOffset / 60, width * height).ToArray();
        var pyramid = SceneReflection.BuildPyramid(constants, depth);
        var origin = new Vector3(0, -.3f, 1) * 8;
        var start = new Vector2(width / 2f, (1 + .3f / constants.RayY) * height / 2);
        var weights = new List<float>();
        for (var degrees = 1; degrees < 60; degrees++)
        {
            var (sine, cosine) = MathF.SinCos(degrees * MathF.PI / 180);
            var ahead = Vector3.Normalize(Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, up) * up);
            var hit = SceneReflection.Trace(constants, pyramid, start, origin, cosine * ahead + sine * up, up, up);
            if (hit.Above > 0) Assert.AreEqual(.5f, hit.Y);
            weights.Add(hit.Weight);
        }
        Assert.AreEqual(1, weights[0]);
        Assert.AreEqual(0, weights[^1]);
        for (var index = 1; index < weights.Count; index++)
            Assert.IsTrue(weights[index] <= weights[index - 1] && weights[index - 1] - weights[index] < .08f, $"The weight jumps at {index} degrees.");
    }

    /// <summary>While the camera turns, the reflection must change as an image with 16 samples for each pixel does. A change that
    /// differs by more than 0.05 is a false one, which the eye sees as crawling or flashing (#582).</summary>
    [TestMethod]
    [DataRow(.1f)]
    [DataRow(.4f)]
    public void TurningCameraSeesNoCrawlingReflection(float wind)
    {
        const int width = 240, height = 135, samples = 4;
        // 30 degrees a second at 60 images a second.
        var (first, second) = (Draw(1, 0), Draw(1, 1));
        var (fineFirst, fineSecond) = (Draw(samples, 0), Draw(samples, 1));
        int water = 0, changed = 0, mirrored = 0;
        for (var index = 0; index < first.Length; index++)
        {
            if (float.IsNaN(first[index].Value) || float.IsNaN(second[index].Value) || float.IsNaN(fineFirst[index].Value) || float.IsNaN(fineSecond[index].Value)) continue;
            water++;
            if (first[index].Mirrored) mirrored++;
            if (MathF.Abs(second[index].Value - first[index].Value - (fineSecond[index].Value - fineFirst[index].Value)) > .05f) changed++;
        }
        Console.WriteLine($"TURNING wind={wind}: water={water}; mirrored={mirrored}; false change={100.0 * changed / water:0.00} %");
        Assert.IsGreaterThan(10_000, water);
        Assert.IsGreaterThan(1000, mirrored);
        Assert.IsLessThan(water / 40, changed);

        // Encoded brightness of each pixel of water, and no number where anything else is in view.
        (float Value, bool Mirrored)[] Draw(int scale, int frame)
        {
            const double radius = 65536;
            int columns = width * scale, rows = height * scale;
            var turn = .0087f * frame;
            var view = Matrix4x4.CreateLookTo(Vector3.Zero, new(MathF.Sin(turn), -.1f, -MathF.Cos(turn)), Vector3.UnitY);
            var sea = WaterSurface.Prepare(new(radius, new(0, radius + 1.6, 0), 12 + frame / 60.0, wind, new(.35f, .09f, .06f), new(.01f, .05f, .07f),
                new(.1f, .24f, .6f), new(.55f, .7f, .88f)), view, FieldOfView, columns, rows, Near, Far, null, null);
            var depth = new float[columns * rows];
            var color = new Vector3[columns * rows];
            for (var index = 0; index < depth.Length; index++)
            {
                var ray = sea.Forward + X(index) * sea.Right + Y(index) * sea.Top;
                // The boxes stand along z, and this view looks along -z.
                var (box, distance) = Intersect(Vector3.Zero, ray * new Vector3(1, 1, -1));
                depth[index] = box < 0 ? 1 : sea.DepthScale - sea.DepthOffset / distance;
                color[index] = box < 0 ? Vector3.Zero : new Vector3(.02f + .03f * box, .05f, .03f);
            }
            var image = new SceneReflectionImage(SceneReflection.Prepare(FieldOfView, columns, rows, Near, Far), depth, color);
            var result = new (float Value, bool Mirrored)[width * height];
            Parallel.For(0, depth.Length, index =>
            {
                var place = index / columns / scale * width + index % columns / scale;
                var pixel = depth[index] < 1 ? null : WaterSurface.Above(sea, X(index), Y(index), 1, mirror: image);
                var plain = depth[index] < 1 ? null : WaterSurface.Above(sea, X(index), Y(index), 1);
                lock (result)
                {
                    result[place].Value += pixel is { } seen ? Vector3.Dot(seen.Color, new(.2126f, .7152f, .0722f)) / (scale * scale) : float.NaN;
                    result[place].Mirrored |= pixel != plain;
                }
            });
            for (var index = 0; index < result.Length; index++) result[index].Value = MathF.Pow(result[index].Value, 1 / 2.2f);
            return result;

            float X(int index) => 2 * (index % columns + .5f) / columns - 1;
            float Y(int index) => 1 - 2 * (index / columns + .5f) / rows;
        }
    }

    private const int Mirror = 100;

    private static (int Box, float Distance) Intersect(Vector3 origin, Vector3 direction)
    {
        var (best, distance) = (-1, float.PositiveInfinity);
        for (var index = 0; index < Boxes.Length; index++)
        {
            var first = (Boxes[index].Minimum - origin) / direction;
            var second = (Boxes[index].Maximum - origin) / direction;
            var (low, high) = (Vector3.Min(first, second), Vector3.Max(first, second));
            var enter = MathF.Max(low.X, MathF.Max(low.Y, low.Z));
            if (enter > 1e-3f && enter <= MathF.Min(high.X, MathF.Min(high.Y, high.Z)) && enter < distance) (best, distance) = (index, enter);
        }
        return (best, distance);
    }

    /// <summary>The exact image: what every pixel shows, and its depth.</summary>
    private sealed class View
    {
        private const float MirrorHeight = -1.6f;
        private readonly Quaternion _turn;
        internal readonly int Width, Height;
        internal readonly SceneReflectionConstants Constants;
        internal readonly int[] Hits;
        internal readonly float[] Depth;
        private readonly Vector3[] _positions;
        private readonly int[] _reflected;

        internal View(int width, float pitch, float roll)
        {
            (Width, Height) = (width, width * 9 / 16);
            Constants = SceneReflection.Prepare(FieldOfView, Width, Height, Near, Far);
            Hits = new int[Width * Height];
            Depth = new float[Width * Height];
            _positions = new Vector3[Width * Height];
            _reflected = new int[Width * Height];
            _turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitch) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, roll);
            for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var ray = Vector3.Transform(new Vector3((2 * (x + .5f) / Width - 1) * Constants.RayX,
                    (1 - 2 * (y + .5f) / Height) * Constants.RayY, 1), _turn);
                var (box, distance) = Intersect(Vector3.Zero, ray);
                if (ray.Y < 0 && MirrorHeight / ray.Y < distance) (box, distance) = (Mirror, MirrorHeight / ray.Y);
                var index = y * Width + x;
                Hits[index] = box;
                Depth[index] = box < 0 || distance >= Far ? 1 : (float)(Far / (Far - Near) - Near * (double)Far / (Far - Near) / distance);
                _positions[index] = ray * distance;
                _reflected[index] = box == Mirror ? Intersect(_positions[index], Vector3.Reflect(ray, Vector3.UnitY)).Box : -2;
            }
        }

        internal bool ShowsSkyAt(float column) => Vector3.Transform(new Vector3((2 * column / Width - 1) * Constants.RayX, Constants.RayY, 1), _turn).Y >= 0;

        internal Vector3 Position(int x, int y) => _positions[y * Width + x];

        internal Vector3 ToCamera(Vector3 direction) => Vector3.Transform(direction, Quaternion.Inverse(_turn));

        /// <summary>Whether the image shows this place of a box, and where.</summary>
        internal bool Shows(Vector3 target, int box, out Vector2 place)
        {
            var position = ToCamera(target);
            place = new((position.X / (position.Z * Constants.RayX) + 1) * Width / 2, (1 - position.Y / (position.Z * Constants.RayY)) * Height / 2);
            if (position.Z < Near || place.X < 0 || place.Y < 0 || place.X >= Width || place.Y >= Height) return false;
            var (first, distance) = Intersect(Vector3.Zero, target);
            return first == box && MathF.Abs(distance - 1) < 1e-3f;
        }

        /// <summary>Whether the image shows the same box two pixels around this place.</summary>
        internal bool ShowsAround(Vector2 place, int box)
        {
            for (var y = (int)place.Y - 2; y <= (int)place.Y + 2; y++)
            for (var x = (int)place.X - 2; x <= (int)place.X + 2; x++)
                if (x < 0 || y < 0 || x >= Width || y >= Height || Hits[y * Width + x] != box) return false;
            return true;
        }

        /// <summary>Whether another thing is reflected within two pixels, or the image shows the edge of the mirror there.</summary>
        internal bool NearBoundary(int x, int y)
        {
            for (var row = Math.Max(y - 2, 0); row <= Math.Min(y + 2, Height - 1); row++)
            for (var column = Math.Max(x - 2, 0); column <= Math.Min(x + 2, Width - 1); column++)
                if (_reflected[row * Width + column] != _reflected[y * Width + x]) return true;
            return false;
        }
    }
}

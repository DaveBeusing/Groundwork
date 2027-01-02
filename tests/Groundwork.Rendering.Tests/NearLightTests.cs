using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class NearLightTests
{
    private const int Width = 320, Height = 180;
    private const float Near = 0.1f, Far = 1000;
    private const float Radius = 0.5f;
    private static readonly Vector3 Middle = new(0, Radius, 0);

    /// <summary>Ground and a glowing ball on it. In front of the ball, light and cover match the exact share of the sky that
    /// the ball takes. Beside it the camera does not see all of the ball, so the thickness is a guess for the rest.</summary>
    [TestMethod]
    [DataRow(0.5f)]
    [DataRow(1f)]
    public void ABallLightsTheGroundByItsShareOfTheSky(float thickness)
    {
        var camera = new Camera(new(0, 1.5f, 4), new(0, -0.3f, -1));
        var view = new NearLightView(Width, Height, 1, Near, Far, 4, thickness);
        var (depth, surfaces) = camera.Draw(Ball);
        foreach (var place in new Vector3[] { new(0, 0, 0.7f), new(0, 0, 1), new(0.15f, 0, 1.2f), new(-0.3f, 0, 1.6f), new(0, 0, 2) })
        {
            var (x, y) = camera.Find(place);
            Assert.AreEqual(0, surfaces[y * Width + x]);
            var way = Middle - (camera.Eye + camera.Ray(x, y) * view.ViewDepth(depth(x, y)));
            var exact = Radius * Radius * way.Y / MathF.Pow(way.Length(), 3);
            var sample = NearLight.Gather(view, depth, (i, j) => surfaces[j * Width + i] == 1 ? Vector3.One : default, x, y, 4096, 128, Chance);
            Assert.AreEqual(1, sample.Light.X / exact, 0.05f, $"Light at {place}");
            Assert.AreEqual(1, (1 - sample.Open) / exact, 0.05f, $"Cover at {place}");
        }

        (float, int) Ball(Vector3 ray)
        {
            var ground = ray.Y < 0 ? -camera.Eye.Y / ray.Y : float.PositiveInfinity;
            var away = camera.Eye - Middle;
            float square = ray.LengthSquared(), half = Vector3.Dot(ray, away), root = half * half - square * (away.LengthSquared() - Radius * Radius);
            var ball = root > 0 ? (-half - MathF.Sqrt(root)) / square : float.PositiveInfinity;
            return ball < ground ? (ball, 1) : (ground, 0);
        }
    }

    /// <summary>A flat ground neither covers nor lights itself, up to the edges of the image, and the sky receives nothing.</summary>
    [TestMethod]
    [DataRow(-0.3f)]
    [DataRow(-3f)]
    public void AFlatGroundStaysOpen(float down)
    {
        var camera = new Camera(new(0, 1.5f, 4), new(0.2f, down, -1));
        var view = new NearLightView(Width, Height, 1, Near, Far, 4, 0.5f);
        var (depth, surfaces) = camera.Draw(ray => (ray.Y < 0 ? -camera.Eye.Y / ray.Y : float.PositiveInfinity, 0));
        foreach (var (x, y) in new[] { (0, Height - 1), (Width - 1, Height - 1), (Width / 2, Height / 2), (Width / 3, Height * 3 / 4), (0, 0) })
        {
            var sample = NearLight.Gather(view, depth, (_, _) => Vector3.One, x, y, 256, 32, Chance);
            Assert.AreEqual(1, sample.Open, surfaces[y * Width + x] < 0 ? 0 : 0.01f, $"Cover at {x}, {y}");
            Assert.AreEqual(0, sample.Light.X, surfaces[y * Width + x] < 0 ? 0 : 0.01f, $"Light at {x}, {y}");
        }
    }

    /// <summary>The sectors of a slice share the light of a matte surface evenly, for each lean of its normal.</summary>
    [TestMethod]
    public void SharesFollowTheCosine()
    {
        foreach (var lean in new[] { -MathF.PI / 2, -1f, 0, 0.4f, 1.5f })
        {
            const int count = 20000;
            double sum = 0, all = Math.Cos(lean) + lean * Math.Sin(lean);
            for (var i = 0; i < count; i++)
            {
                var angle = lean + Math.PI * ((i + 0.5) / count - 0.5);
                sum += Math.Cos(angle - lean) * Math.Abs(Math.Sin(angle)) * Math.PI / count;
                if (i % 1000 == 999)
                    Assert.AreEqual(sum / all, NearLight.Share((float)(angle + Math.PI / count / 2), lean), 1e-3, $"Lean {lean}, angle {angle}");
            }
        }
    }

    /// <summary>In a closed white room no single slice gives back more than it read. Weights that only add up to one on average fail here.</summary>
    [TestMethod]
    public void ASliceNeverWeighsMoreThanOne()
    {
        var (view, depth) = Room();
        for (var index = 0; index < RoomWidth * RoomHeight; index++)
        for (var steps = 4; steps <= 64; steps *= 4)
        {
            var sample = NearLight.Gather(view, depth, (_, _) => Vector3.One, index % RoomWidth, index / RoomWidth, 1, steps, _ => Chance(index * 7919));
            Assert.IsLessThanOrEqualTo(1.00001f, sample.Light.X + sample.Open, $"Pixel {index} with {steps} steps");
        }
    }

    /// <summary>The light of a closed white room goes from frame to frame as it will on the GPU, with few samples. Its brightest
    /// pixel can never grow. The sum has no such bound, as one bright pixel can light many, but it does not grow in this room.</summary>
    [TestMethod]
    [DataRow(1, 4)]
    [DataRow(2, 8)]
    [DataRow(8, 16)]
    public void AWhiteRoomNeverGetsBrighter(int slices, int steps)
    {
        var (view, depth) = Room();
        var random = new Random(622);
        var light = Enumerable.Range(0, RoomWidth * RoomHeight).Select(_ => new Vector3(random.NextSingle(), 1, random.NextSingle() < 0.02f ? 50 : 0)).ToArray();
        for (var frame = 0; frame < 12; frame++)
        {
            var next = new Vector3[light.Length];
            Parallel.For(0, light.Length, index => next[index] = NearLight.Gather(view, depth, (x, y) => light[y * RoomWidth + x],
                index % RoomWidth, index / RoomWidth, slices, steps, slice => Chance(index * 7919 + frame * 104729 + slice)).Light);
            foreach (var channel in new Func<Vector3, float>[] { color => color.X, color => color.Y, color => color.Z })
            {
                Assert.IsLessThanOrEqualTo(light.Max(channel), next.Max(channel), $"Brightest pixel in frame {frame}");
                Assert.IsLessThanOrEqualTo(light.Sum(channel), next.Sum(channel), $"Sum in frame {frame}");
                Assert.IsGreaterThan(0, next.Sum(channel), $"Light in frame {frame}");
            }
            light = next;
        }
    }

    private const int RoomWidth = 64, RoomHeight = 36;

    // Walls at -2 and 2, ground at 0 and ceiling at 3.
    private static (NearLightView View, Func<int, int, float> Depth) Room()
    {
        var camera = new Camera(new(0.3f, 1.2f, 1.8f), new(-0.1f, -0.15f, -1), RoomWidth, RoomHeight);
        var (depth, _) = camera.Draw(ray => (MathF.Min(MathF.Min(Way(ray.X, camera.Eye.X, -2, 2), Way(ray.Y, camera.Eye.Y, 0, 3)), Way(ray.Z, camera.Eye.Z, -2, 2)), 0));
        return (new(RoomWidth, RoomHeight, 1, Near, Far, 10, 0.5f), depth);

        static float Way(float ray, float from, float low, float high) => ray == 0 ? float.PositiveInfinity : ((ray < 0 ? low : high) - from) / ray;
    }

    // An even spread of points in three dimensions.
    private static Vector3 Chance(int index) => new((0.5f + index * 0.8191725134f) % 1, (0.5f + index * 0.6710436067f) % 1, (0.5f + index * 0.5497004779f) % 1);

    private sealed class Camera
    {
        private readonly Vector3 _ahead, _right, _up;
        private readonly float _top = MathF.Tan(0.5f);
        internal readonly Vector3 Eye;
        private readonly int Width, Height;
        internal Camera(Vector3 eye, Vector3 look, int width = NearLightTests.Width, int height = NearLightTests.Height)
        {
            (Eye, Width, Height) = (eye, width, height);
            _ahead = Vector3.Normalize(look);
            _right = Vector3.Normalize(Vector3.Cross(_ahead, Vector3.UnitY));
            _up = Vector3.Cross(_right, _ahead);
        }
        // A view depth of one.
        internal Vector3 Ray(int x, int y) => _ahead + (2 * (x + 0.5f) / Width - 1) * _top * Width / Height * _right + (1 - 2 * (y + 0.5f) / Height) * _top * _up;
        internal (int X, int Y) Find(Vector3 place)
        {
            var way = place - Eye;
            var z = Vector3.Dot(way, _ahead);
            return ((int)((Vector3.Dot(way, _right) / (z * _top * Width / Height) + 1) / 2 * Width), (int)((1 - Vector3.Dot(way, _up) / (z * _top)) / 2 * Height));
        }
        internal (Func<int, int, float> Depth, int[] Surfaces) Draw(Func<Vector3, (float Distance, int Surface)> trace)
        {
            var depth = new float[Width * Height];
            var surfaces = new int[Width * Height];
            for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var (distance, surface) = trace(Ray(x, y));
                surfaces[y * Width + x] = distance < Far ? surface : -1;
                depth[y * Width + x] = distance < Far ? (float)(Far / (Far - (double)Near) * (1 - Near / (double)distance)) : 1;
            }
            return ((x, y) => depth[y * Width + x], surfaces);
        }
    }
}

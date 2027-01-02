using System.Numerics;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const float ReliefSpread = GroundTexture.MaximumReliefMeters;

    [TestMethod]
    [DataRow(128, .001f)]
    [DataRow(512, .002f)]
    public void GroundTexturesDeepMeetTheReliefThatAFineMarchFinds(int repeats, float most)
    {
        // Stones of about 20 cm and 5 cm with a spread of 15 mm.
        var relief = ReliefOfStones(GroundStones(128, .5f), repeats);
        var random = new Random(5);
        foreach (var facing in new[] { 1, .8f, .5f, .25f })
        {
            var errors = new List<float>();
            var view = new Vector3(MathF.Sqrt(1 - facing * facing), 0, -facing);
            for (var index = 0; index < 4000; index++)
            {
                var place = new Vector3(4 * random.NextSingle(), 4 * random.NextSingle(), 0);
                var (seen, height) = relief.Meet(place, Vector3.UnitZ, view, 1, GroundReliefReference.Steps(facing));
                var (fine, _) = relief.Meet(place, Vector3.UnitZ, view, 1, 4000);
                Assert.IsLessThanOrEqualTo(.0301f, MathF.Abs(height));
                errors.Add((seen - fine).Length());
            }
            errors.Sort();
            Console.WriteLine($"GROUND relief at cosine {facing}: error median {1000 * errors[2000]:F2} mm, p95 {1000 * errors[3800]:F2} mm, most {1000 * errors[^1]:F1} mm");
            Assert.IsLessThan(most, errors[2000]);
            // At a flat angle a few steps miss a narrow stone now and then.
            Assert.IsLessThan(8 * most, errors[facing < .5f ? 3600 : 3800]);
        }
    }

    [TestMethod]
    public void GroundTexturesDeepWithAFlatHeightAreFlat()
    {
        var relief = new GroundReliefReference(_ => 0, .03f);
        for (var facing = .11f; facing <= 1; facing += .0371f)
        {
            var place = new Vector3(3, 2, 0);
            var view = new Vector3(MathF.Sqrt(1 - facing * facing), 0, -facing);
            var (seen, height, sunlight) = relief.See(place, Vector3.UnitZ, place - 2 * view, Vector3.Normalize(new(1, 0, .1f)));
            Assert.IsLessThan(1e-6f, (seen - place).Length());
            Assert.AreEqual(0, height, 1e-7f);
            Assert.AreEqual(1, sunlight, 1e-6f);
        }
    }

    [TestMethod]
    public void GroundTexturesDeepFindTheDeepestGroundAndHaveNoRings()
    {
        var random = new Random(9);
        var deepest = new GroundReliefReference(_ => -.03f, .03f);
        for (var index = 0; index < 10_000; index++)
        {
            var facing = .1f + .9f * random.NextSingle();
            var strength = random.NextSingle();
            var (_, height) = deepest.Meet(default, Vector3.UnitZ, View(facing), strength, GroundReliefReference.Steps(facing));
            Assert.AreEqual(-.03f * strength, height, 1e-5f, $"Cosine {facing}, strength {strength}.");
        }

        // On both sides of each angle with a whole number of steps the eye sees the same place.
        var relief = ReliefOfStones(GroundStones(128, .5f), 512);
        for (var steps = 5; steps <= 11; steps++)
        {
            var facing = 1 - (steps - 4) / 8f;
            var jumps = 0;
            for (var index = 0; index < 2000; index++)
            {
                var place = new Vector3(4 * random.NextSingle(), 4 * random.NextSingle(), 0);
                var (one, _) = Look(place, facing - 1e-5f);
                var (other, _) = Look(place, facing + 1e-5f);
                if ((one - other).Length() > .001f) jumps++;
            }
            Assert.IsLessThan(10, jumps, $"{steps} steps.");
        }

        (Vector3, float) Look(Vector3 place, float facing) => relief.Meet(place, Vector3.UnitZ, View(facing), 1, GroundReliefReference.Steps(facing));
        static Vector3 View(float facing) => new(MathF.Sqrt(1 - facing * facing), 0, -facing);
    }

    [TestMethod]
    public void GroundTexturesDeepFadeWithoutAnEdgeAndStayBelowThreeCentimetres()
    {
        var relief = ReliefOfStones(GroundStones(64, .5f), 128);
        var toLight = Vector3.Normalize(new(1, .3f, .5f));
        // An eye at 1.7 m, and ground from the feet to where the relief has ended. One step is 2 mm.
        var eye = new Vector3(0, 0, 1.7f);
        var last = relief.See(new(.5f, .4f, 0), Vector3.UnitZ, eye, toLight);
        int jumps = 0, places = 0;
        for (var x = .502f; x < 9; x += .002f, places++)
        {
            var place = new Vector3(x, .4f, 0);
            var next = relief.See(place, Vector3.UnitZ, eye, toLight);
            Assert.IsLessThanOrEqualTo(.0301f, MathF.Abs(next.Height));
            // A stone may hide what lies behind it, but a fade must not.
            if ((next.Place - last.Place).Length() > .03f) jumps++;
            if (x > 7.9f) Assert.AreEqual(place, next.Place);
            last = next;
        }
        Assert.IsLessThan(places / 50, jumps);
        Assert.AreEqual(0, GroundReliefReference.Strength(8, 1));
        Assert.AreEqual(0, GroundReliefReference.Strength(1, .1f));
        Assert.AreEqual(1, GroundReliefReference.Strength(5, .25f));
    }

    [TestMethod]
    public void GroundTexturesDeepDoNotJumpBetweenScatteredPieces()
    {
        // One step is a tenth of a millimetre, and a piece is 25 cm wide.
        var stones = GroundStones(64, .5f);
        var eye = new Vector3(.4f, .3f, 1);
        int pieces = 0, jumps = 0;
        double depth = 0;
        const int places = 20_000;
        var last = See(0, out var before);
        for (var index = 1; index < places; index++)
        {
            var next = See(index, out var share);
            // The piece changes only where no depth is left. A stone may still hide what lies behind it.
            if ((next - last).Length() > .005f) jumps++;
            if (Math.Min(share, before) < .01f) pieces++;
            depth += share;
            (last, before) = (next, share);
        }
        Console.WriteLine($"GROUND relief between pieces: {jumps} jumps, {pieces} places without depth, mean depth {depth / places:P0}");
        Assert.IsGreaterThan(5, pieces);
        Assert.IsLessThan(places / 100, jumps);
        Assert.IsGreaterThan(.75, depth / places);

        Vector3 See(int index, out float share)
        {
            var place = new Vector3(-.6f + 1e-4f * index, .17f + .37e-4f * index, 0);
            var relief = ReliefOfStones(stones, 512, place);
            share = relief.Share;
            return relief.See(place, Vector3.UnitZ, eye, Vector3.UnitZ).Place;
        }
    }

    [TestMethod]
    public void GroundTexturesDeepThrowShadowsAwayFromTheSun()
    {
        // A wall of 2 cm at x from 0 to 10 cm on ground that lies 1 cm deep.
        var relief = new GroundReliefReference(place => place.X is > 0 and < .1f ? .01f : -.01f, .02f);
        var low = Vector3.Normalize(new(1, 0, .5f));
        Assert.AreEqual(0, relief.Shade(new(-.01f, 0, 0), -.01f, Vector3.UnitZ, low, 1), 1e-6f, "Right behind the wall.");
        Assert.AreEqual(1, relief.Shade(new(-.08f, 0, 0), -.01f, Vector3.UnitZ, low, 1), 1e-6f, "Farther than the shadow.");
        Assert.AreEqual(1, relief.Shade(new(.11f, 0, 0), -.01f, Vector3.UnitZ, low, 1), 1e-6f, "On the side of the sun.");
        Assert.AreEqual(1, relief.Shade(new(-.01f, 0, 0), -.01f, Vector3.UnitZ, Vector3.UnitZ, 1), 1e-6f, "A sun straight above.");

        // Stones keep most of the sunlight, and a low sun loses more than a high one.
        var stones = ReliefOfStones(GroundStones(128, .5f), 256);
        float high = Mean(.8f), middle = Mean(.5f), flat = Mean(.2f);
        Console.WriteLine($"GROUND relief sunlight: {high:P1}, {middle:P1}, {flat:P1}");
        Assert.IsGreaterThan(.97f, high);
        Assert.IsGreaterThan(flat, middle);
        Assert.IsGreaterThan(.5f, flat);

        float Mean(float rise)
        {
            var random = new Random(3);
            var toLight = new Vector3(MathF.Sqrt(1 - rise * rise), 0, rise);
            var sum = 0f;
            for (var index = 0; index < 4000; index++)
            {
                var place = new Vector3(4 * random.NextSingle(), 4 * random.NextSingle(), 0);
                sum += stones.Shade(place, stones.Height(place), Vector3.UnitZ, toLight, 1);
            }
            return sum / 4000;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpGroundTexturesDeepMatchTheReference(bool scattered)
    {
        const int repeats = 512, width = 160, height = 96;
        const float tone = 1, rise = .3f;
        var stones = GroundStones(32, .5f);
        GroundTexture ground = new(stones, new(tone), rise, 0, repeats, Scattered: scattered, ReliefMeters: ReliefSpread);
        var flat = ground with { ReliefMeters = 0 };
        var set = new GroundTextureSet([flat, flat, ground, flat, flat, flat]);
        var origin = PlanetLocalFrame.Create(default);
        // The eye looks at the wall at an angle, from half a metre in front of it. A texel then stays larger than a pixel.
        var camera = GrainCamera(origin, -1, true) with { Forward = Vector3.Normalize(new(.6f, .2f, -1)), GroundTextures = true, Tint = Vector4.One };
        var eye = new Vector3((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z);
        var up = Vector3.Normalize(camera.Up - camera.Forward * Vector3.Dot(camera.Up, camera.Forward));
        camera = camera with { Up = up };
        var right = Vector3.Cross(camera.Forward, up);
        var expected = new float[width * height];
        var moved = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var reach = MathF.Tan(camera.FieldOfView / 2);
            var ray = camera.Forward + right * ((2 * (x + .5f) / width - 1) * reach * width / height) + up * ((1 - 2 * (y + .5f) / height) * reach);
            var place = eye - ray * (eye.Z / ray.Z);
            var (seen, _, sunlight) = ReliefOfStones(stones, repeats, scattered ? place : null).See(place, Vector3.UnitZ, eye, camera.Sunlight!.Value.Direction);
            expected[y * width + x] = Expected(seen, sunlight);
            if (Math.Abs(Expected(place, 1) - expected[y * width + x]) > 3) moved++;
        }
        Assert.IsGreaterThan(width * height / 4, moved, "The relief must show.");

        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: GroundWall(origin, GroundTextureSet.Blend(2, 3, 0)), groundTextures: set);
        var deep = Show();
        var wrong = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (Math.Abs(expected[y * width + x] - deep.ColorAt(x, y)[0]) > 3) wrong++;
        Console.WriteLine($"GROUND relief on WARP, scattered {scattered}: {wrong} pixels differ from the reference, {moved} from flat ground.");
        // The ray may pass the top of a stone on one side and meet it on the other.
        Assert.IsLessThan(width * height / 25, wrong);

        // Without relief the ground has the pixels of a kind that never had one.
        gpu.ScatterGroundForTests(scattered, reliefMeters: 0);
        var without = Show();
        var old = gpu.ActiveMeshGeometry;
        gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(GroundWall(origin, GroundTextureSet.Blend(3, 2, 0)));
        old?.Dispose();
        if (!scattered) AssertSameImage(without, Show());
        Assert.IsNull(gpu.CaptureDred());

        OffscreenFrame Show()
        {
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            return GpuDevice.RenderOffscreen(gpu, width, height, frame);
        }

        float Expected(Vector3 place, float sunlight)
        {
            double u = place.X * repeats / (double)GroundTextureSet.PeriodMeters, v = place.Y * repeats / (double)GroundTextureSet.PeriodMeters;
            var value = scattered ? ScatteredGroundReference.Scattered(stones, 2, 2, u, v, repeats) : ScatteredGroundReference.Plain(stones, u, v);
            var normal = Vector3.Normalize(new(-rise * value.X, -rise * value.Y, 1));
            var light = camera.Sunlight!.Value;
            return 255 * camera.Tint.X * 128 / 255 * MathF.Max(.1f, 1 + tone * value.Z) *
                (light.Ambient.X + light.Direct.X * sunlight * Math.Clamp(Vector3.Dot(normal, light.Direction), 0, 1));
        }
    }

    // Ground in the plane of x and y. Scattered ground has the depth of the strongest piece at a pixel.
    private static GroundReliefReference ReliefOfStones(CookedTexture texture, int repeats, Vector3? pixel = null)
    {
        const double period = GroundTextureSet.PeriodMeters;
        Func<double, double, float> height = (u, v) => ScatteredGroundReference.Plain(texture, u, v).W;
        var share = 1f;
        if (pixel is { } at) (height, share) = ScatteredGroundReference.Strongest(texture, 2, 2, at.X * repeats / period, at.Y * repeats / period, repeats);
        return new(place => ReliefSpread * GroundTexture.ReadHeight(255 * height(place.X * repeats / period, place.Y * repeats / period)), 2 * ReliefSpread, share);
    }
}

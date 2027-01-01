using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputWaterSurfaceTests
{
    private const float Near = .1f, Far = 4000, FieldOfView = 1;
    private const int Width = 320, Height = 180;

    internal static RenderWater Water(double altitude, double radius = 8192, double seconds = 12, float wind = .5f) =>
        new(radius, new(0, radius + altitude, 0), seconds, wind, new(.35f, .09f, .06f), new(.012f, .075f, .11f),
            new(.1f, .24f, .6f), new(.62f, .76f, .92f));

    // The camera looks to -Z, tilted by an angle against the horizontal.
    private static WaterConstants Prepare(in RenderWater water, float tilt = 0, RenderFog? fog = null, RenderSunlight? sun = null) =>
        WaterSurface.Prepare(water, Matrix4x4.CreateLookTo(Vector3.Zero, new(0, MathF.Sin(tilt), -MathF.Cos(tilt)), Vector3.UnitY),
            FieldOfView, Width, Height, Near, Far, sun, fog);

    private static float DepthAt(float viewDepth) => Far / (Far - Near) - Near * (Far / (Far - Near)) / viewDepth;

    private static float ViewDepth(float depth) => Near * (Far / (Far - Near)) / (Far / (Far - Near) - depth);

    [TestMethod]
    [DataRow(0f)]
    [DataRow(1f)]
    public void TwilightHalfVectorRoundoffDoesNotCreateGlint(float wind)
    {
        const float tilt = -.01f;
        var constants = Prepare(Water(.05, wind: wind), tilt);
        constants.Sun = constants.Forward / constants.Forward.Length();
        constants.SunLight = Vector3.One;
        var withoutGlint = constants with { SunLight = Vector3.Zero };
        foreach (var offset in new[] { -3e-6f, -1e-7f, -1e-8f, 0, 1e-8f, 1e-7f, 3e-6f })
        {
            var actual = WaterSurface.Above(constants, 0, offset, 1);
            var unlit = WaterSurface.Above(withoutGlint, 0, offset, 1);
            Assert.IsNotNull(actual);
            Assert.IsNotNull(unlit);
            Assert.AreEqual(unlit.Value, actual.Value, $"Screen offset {offset}.");
        }
        // Just beyond the degeneracy envelope the ordinary glint must still contribute.
        var resolved = WaterSurface.Above(constants, 0, -4e-6f, 1)!.Value;
        var resolvedUnlit = WaterSurface.Above(withoutGlint, 0, -4e-6f, 1)!.Value;
        Assert.IsGreaterThan(resolvedUnlit.Color.X, resolved.Color.X);
    }

    [TestMethod]
    [DataRow(0f)]
    [DataRow(1f)]
    public void LookingTowardTwilightSunKeepsWaterFinite(float wind)
    {
        const float tilt = -.01f;
        var water = Water(.05, wind: wind);
        var constants = Prepare(water, tilt);
        var direction = constants.Forward / constants.Forward.Length();
        var sunlight = new RenderSunlight(direction, Vector3.One, Vector3.Zero);
        var view = Matrix4x4.CreateLookTo(Vector3.Zero, new(0, MathF.Sin(tilt), -MathF.Cos(tilt)), Vector3.UnitY);
        var frame = new RenderFrame(1, Vector4.Zero,
            new RenderScene(Matrix4x4.Identity, Vector4.One, view, FieldOfView, Near, Far)
            { Water = water with { Sunlight = sunlight } });
        Assert.IsTrue(frame.IsValid);
        constants = Prepare(water, tilt, sun: sunlight);
        var pixel = WaterSurface.Above(constants, 0, 0, 1);
        Assert.IsNotNull(pixel);
        Assert.IsTrue(float.IsFinite(pixel.Value.Color.X) && float.IsFinite(pixel.Value.Color.Y) &&
            float.IsFinite(pixel.Value.Color.Z), $"{pixel.Value}");
        Assert.IsTrue(float.IsFinite(pixel.Value.Keep.X) && float.IsFinite(pixel.Value.Keep.Y) &&
            float.IsFinite(pixel.Value.Keep.Z) && float.IsFinite(pixel.Value.Depth));
    }

    [TestMethod]
    [DataRow(2, 8192)]
    [DataRow(1.7, 6_371_000)]
    [DataRow(.2, 8192)]
    [DataRow(300, 4096)]
    public void CalmSurfaceLiesOnTheSphereUpToTheHorizon(double altitude, double radius)
    {
        var straight = Prepare(Water(altitude, radius, wind: 0), -1.5f);
        var down = WaterSurface.Above(straight, 0, 0, 1);
        Assert.IsNotNull(down);
        Assert.AreEqual(altitude / Math.Sin(1.5), ViewDepth(down.Value.Depth), altitude * .001 + 1e-6);

        // The line to the horizon falls by this angle below the horizontal.
        var dip = (float)Math.Acos(radius / (radius + altitude));
        Assert.IsNull(WaterSurface.Above(Prepare(Water(altitude, radius, wind: 0), -dip * .98f), 0, 0, 1));
        Assert.IsNotNull(WaterSurface.Above(Prepare(Water(altitude, radius, wind: 0), -dip * 1.02f), 0, 0, 1));
        Assert.IsNull(WaterSurface.Above(Prepare(Water(altitude, radius, wind: 0), .3f), 0, 0, 1));
    }

    [TestMethod]
    public void GroundInFrontHidesTheWaterAndShallowGroundShowsThrough()
    {
        var water = Prepare(Water(2, wind: 0), -.5f);
        var surface = ViewDepth(WaterSurface.Above(water, 0, 0, 1)!.Value.Depth);
        Assert.IsNull(WaterSurface.Above(water, 0, 0, DepthAt(surface * .99f)));

        var last = Vector3.One;
        foreach (var way in new[] { .001f, .1f, .5f, 2, 8, 40 })
        {
            var pixel = WaterSurface.Above(water, 0, 0, DepthAt(surface + way))!.Value;
            // Red fades first, blue last. Nothing gets brighter with the depth.
            Assert.IsTrue(pixel.Keep.X < pixel.Keep.Y && pixel.Keep.Y < pixel.Keep.Z, $"{way} m keeps {pixel.Keep}.");
            Assert.IsTrue(pixel.Keep.X <= last.X && pixel.Keep.Y <= last.Y && pixel.Keep.Z <= last.Z && pixel.Keep.X >= 0);
            last = pixel.Keep;
            if (way < .01f)
                Assert.IsTrue(pixel.Keep.X > .99f && pixel.Color.Length() < .01f, "The shore has a hard edge.");
        }
        Assert.IsLessThan(.1f, last.Z);
    }

    [TestMethod]
    [DataRow(.1f, .9f)]
    [DataRow(1f, .99f)]
    public void ShallowWaterKeepsItsSurfaceFromOrbit(float near, float least)
    {
        // Straight down on ground five metres below the sea. A larger near plane stores distant depth more exactly.
        const float altitude = 6000, far = 40_000;
        var water = WaterSurface.Prepare(Water(altitude), Matrix4x4.CreateLookTo(Vector3.Zero, -Vector3.UnitY, Vector3.UnitZ),
            FieldOfView, Width, Height, near, far, null, null);
        float scale = far / (far - near), depth = scale - near * scale / (altitude + 5);
        var pixel = WaterSurface.Above(water, 0, 0, depth)!.Value;
        var deep = WaterSurface.Above(water, 0, 0, 1)!.Value;
        // Even the shallow place shows most of the light that the surface reflects.
        Assert.IsGreaterThan(least * .5f * deep.Color.Z, pixel.Color.Z, $"{pixel.Color} of {deep.Color}");
    }

    [TestMethod]
    public void WavesStayInTheWorldWhileTheCameraMoves()
    {
        // The same place of the sea, seen from two cameras 40 m apart and 600 days after the start.
        var place = new Vector3(30, 0, -20);
        var first = Prepare(Water(2, seconds: 5e7));
        var second = Prepare(Water(2, seconds: 5e7) with { Eye = new(40, 8194, -10) });
        var kept = 0;
        for (var wave = 0; wave < WaterSurface.WaveCount; wave++)
        {
            if (first.Waves[wave].X != second.Waves[wave].X)
            {
                // A wave that changes its direction between both places is hardly there.
                var mean = MathF.Sqrt(2 * first.SlopeVariance / WaterSurface.WaveCount);
                Assert.IsLessThan(.3f * mean, first.Slopes[wave / 4][wave % 4]);
                Assert.IsLessThan(.3f * mean, second.Slopes[wave / 4][wave % 4]);
                continue;
            }
            kept++;
            double a = Phase(first.Waves[wave], place), b = Phase(second.Waves[wave], place - new Vector3(40, 0, -10));
            Assert.AreEqual(0, Math.IEEERemainder(a - b, Math.Tau), .001, $"Wave {wave} moved with the camera.");
        }
        Assert.IsGreaterThan(WaterSurface.WaveCount * 3 / 4, kept);

        static double Phase(Vector4 wave, Vector3 at) => wave.W + Vector3.Dot(new(wave.X, wave.Y, wave.Z), at);
    }

    [TestMethod]
    public void ThreeHeightsFindTheCrossingOfACurvedWave()
    {
        // The ray falls faster and faster towards the wave and crosses it at 7 m.
        static float Gap(float at) => 49 - at * at;
        foreach (var between in new[] { 6.2f, 7.9f })
        {
            var found = WaterSurface.FindCrossing(5, Gap(5), between, Gap(between), 9, Gap(9));
            // A line alone is 0.1 m off.
            Assert.AreEqual(7, found, .05f, $"Third point at {between} m.");
        }
        // A sharp bend throws the curve to 9. The line stays in the part with the crossing.
        Assert.AreEqual(1 + .9f / 10.9f, WaterSurface.FindCrossing(0, 1, 1, .9f, 2, -10), 1e-4f);
        // A third point above the first or below the last leaves the line between the two closest sides.
        Assert.IsInRange(6f, 9f, WaterSurface.FindCrossing(5, 1, 6, 2, 9, -1));
        Assert.IsInRange(5f, 6f, WaterSurface.FindCrossing(5, 1, 6, -2, 9, -1));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FoamLooksBackAsFarAsTheWavesMove(bool lake)
    {
        // The short waves of a lake turn faster than those of the sea.
        WaterConstants At(double seconds)
        {
            var water = Water(80, seconds: seconds) with { Lakes = new([new(new(0, 1, 0), 40, 300)]) };
            return lake ? WaterSurface.PrepareLake(water, 0, Matrix4x4.Identity, FieldOfView, Width, Height, Near, Far, null, null) : Prepare(water);
        }
        var (now, before) = (At(20), At(20 - .35));
        for (var breaking = 0; breaking < WaterSurface.TallWaves - WaterSurface.FirstBreaking; breaking++)
        {
            var wave = WaterSurface.WaveCount - WaterSurface.TallWaves + WaterSurface.FirstBreaking + breaking;
            var (sine, cosine) = MathF.SinCos(before.Waves[wave].W - now.Waves[wave].W);
            var pair = now.Turns[breaking / 2];
            Assert.AreEqual(cosine, breaking % 2 == 0 ? pair.X : pair.Z, 1e-3f, $"Wave {wave}");
            Assert.AreEqual(sine, breaking % 2 == 0 ? pair.Y : pair.W, 1e-3f, $"Wave {wave}");
        }
    }

    [TestMethod]
    public void LongWavesAreFasterAndTheSeaStandsStillWithoutTime()
    {
        double last = 0;
        for (var wave = 0; wave < WaterSurface.WaveCount; wave++)
        {
            var (number, speed) = WaterSurface.Wave(wave);
            Assert.IsGreaterThan(last, speed / number);
            last = speed / number;
        }
        Assert.AreEqual(WaterSurface.Above(Prepare(Water(2), -.3f), .2f, 0, 1), WaterSurface.Above(Prepare(Water(2), -.3f), .2f, 0, 1));
        Assert.AreNotEqual(WaterSurface.Above(Prepare(Water(2), -.3f), .2f, 0, 1),
            WaterSurface.Above(Prepare(Water(2, seconds: 12.1), -.3f), .2f, 0, 1));
    }

    [TestMethod]
    [DataRow(.2f)]
    [DataRow(.5f)]
    [DataRow(1f)]
    public void WavesRiseAndFallAroundTheSphereByTheirSpread(float wind)
    {
        // Straight down from 40 m, many places and times.
        double sum = 0, square = 0, skew = 0;
        const int count = 4000;
        var random = new Random(5);
        for (var index = 0; index < count; index++)
        {
            double x = 4000 * random.NextDouble() - 2000, z = 4000 * random.NextDouble() - 2000;
            var y = Math.Sqrt(8232.0 * 8232 - x * x - z * z);
            var water = WaterSurface.Prepare(Water(0, seconds: 9000 * random.NextDouble(), wind: wind) with { Eye = new(x, y, z) },
                Matrix4x4.CreateLookTo(Vector3.Zero, Vector3.Normalize(-new Vector3((float)x, (float)y, (float)z)), Vector3.UnitZ),
                FieldOfView, 1920, 1080, 1, 100, null, null);
            Assert.IsLessThanOrEqualTo(3.01f * water.WaveSpread, water.WaveReach);
            var depth = WaterSurface.Above(water, 0, 0, 1)!.Value.Depth;
            var height = (40 - 100 / (100 - depth * 99.0)) / water.WaveSpread;
            Assert.IsLessThanOrEqualTo(3.05, Math.Abs(height));
            (sum, square, skew) = (sum + height, square + height * height, skew + height * height * height);
        }
        Console.WriteLine($"mean {sum / count:F3}, spread {Math.Sqrt(square / count):F3}, skew {skew / count:F3}");
        Assert.AreEqual(0, sum / count, .1);
        // Two short waves are left out of the shape.
        Assert.AreEqual(1, Math.Sqrt(square / count), .15);
        // Crests stand higher than troughs lie deep.
        Assert.IsGreaterThan(.1, skew / count);
    }

    [TestMethod]
    public void SimpleWavesKeepTheirSlopeOnTheSphere()
    {
        var simple = Prepare(Water(2, wind: .6f) with { Simple = true }, -1.5f, sun: Day);
        var calm = Prepare(Water(2, wind: 0), -1.5f, sun: Day);
        for (var x = -.9f; x < 1; x += .1f)
        {
            var pixel = WaterSurface.Above(simple, x, 0, 1)!.Value;
            Assert.AreEqual(WaterSurface.Above(calm, x, 0, 1)!.Value.Depth, pixel.Depth);
            Assert.AreNotEqual(WaterSurface.Above(calm, x, 0, 1)!.Value.Color, pixel.Color);
        }
        // No foam covers the sea, not even where it is shallow.
        Assert.AreEqual(0, simple.FoamShare);
        Assert.AreEqual(0, simple.WaveSpread);
    }

    [TestMethod]
    public void ClosedIceLiesStill()
    {
        // The camera stands at a sine of 0.6 from the pole. Ice closes from the edge over a tenth.
        foreach (var (edge, calm) in new[] { (.4f, 1f), (.57f, .3f), (.7f, 0f) })
        {
            float still = 0, moving = 0;
            for (var second = 0; second < 20; second++)
            {
                var open = Water(3, seconds: 3.7 * second, wind: .8f);
                var ice = Prepare(open with { Ice = Ice(edge) }, -.4f, sun: Day);
                var (wave, sea) = (Prepare(open, -.4f, sun: Day), Prepare(open with { Simple = true }, -.4f, sun: Day));
                for (var x = -.9f; x < 1; x += .2f)
                {
                    var flat = ViewDepth(WaterSurface.Above(sea, x, 0, 1)!.Value.Depth);
                    still += MathF.Abs(ViewDepth(WaterSurface.Above(ice, x, 0, 1)!.Value.Depth) - flat);
                    moving += MathF.Abs(ViewDepth(WaterSurface.Above(wave, x, 0, 1)!.Value.Depth) - flat);
                }
            }
            Console.WriteLine($"edge {edge}: {still / moving:F2} of the open waves");
            if (calm == 1)
                Assert.AreEqual(0, still);
            else if (calm == 0)
                Assert.AreEqual(moving, still);
            else
                Assert.IsTrue(still > 0 && still < (1 - calm) * moving);
        }
        // A frozen lake, too.
        var frozen = WaterSurface.PrepareLake(Water(103, wind: 1) with { Lakes = new([new(new(0, 1, 0), 100, 1000) { Ice = 1 }]) }, 0,
            Matrix4x4.CreateRotationX(.4f), FieldOfView, Width, Height, Near, Far, Day, null);
        Assert.AreEqual(WaterSurface.Above(frozen with { WaveReach = 0 }, .3f, 0, 1)!.Value.Depth, WaterSurface.Above(frozen, .3f, 0, 1)!.Value.Depth);
    }

    [TestMethod]
    public void WavesNeverRiseAboveTheCamera()
    {
        foreach (var altitude in new[] { 0, .05, .25, .8, 1.7 })
        for (var second = 0; second < 40; second++)
        {
            var water = Prepare(Water(altitude, seconds: 3.7 * second, wind: 1));
            for (var turn = 0; turn < 24; turn++)
            {
                // The steepest waves cannot reach a view that rises by more than three and a half degrees.
                var (sin, cos) = MathF.SinCos(turn * MathF.Tau / 24);
                var up = Prepare(Water(altitude, seconds: 3.7 * second, wind: 1)) with { Forward = new(cos, .065f, sin), Right = default, Top = default };
                Assert.IsNull(WaterSurface.Above(up, 0, 0, 1));
                var down = water with { Forward = new(cos, -.4f, sin), Right = default, Top = default };
                if (altitude > 0)
                    Assert.IsTrue(WaterSurface.Above(down, 0, 0, 1) is { } pixel && ViewDepth(pixel.Depth) > .3 * altitude);
            }
        }
    }

    [TestMethod]
    public void WavesRunWithTheWindAndKeepTheirSlope()
    {
        Span<Vector3> directions = stackalloc Vector3[WaterSurface.WaveCount];
        Span<float> shares = stackalloc float[WaterSurface.WaveCount];
        Span<float> next = stackalloc float[WaterSurface.WaveCount];
        var random = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var up = Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
            var wind = Vector3.Normalize(Vector3.Cross(up, new(random.NextSingle(), 1, -random.NextSingle())));
            WaterSurface.ChooseDirections(up, wind, directions, shares);
            float slope = 0, along = 0;
            for (var wave = 0; wave < WaterSurface.WaveCount; wave++)
            {
                Assert.AreEqual(1, directions[wave].Length(), 1e-5);
                var rise = Vector3.Dot(directions[wave], up);
                slope += shares[wave] * (1 - rise * rise);
                along += shares[wave] * Vector3.Dot(directions[wave], wind);
            }
            Assert.AreEqual(1, slope, 1e-4);
            Assert.IsGreaterThan(.55f, along);
            // Half a metre farther no wave gains or loses much.
            WaterSurface.ChooseDirections(Vector3.Normalize(up + wind * (.5f / 8192)), wind, directions, next);
            for (var wave = 0; wave < WaterSurface.WaveCount; wave++)
                Assert.IsLessThan(.004f, MathF.Abs(next[wave] - shares[wave]));
        }
        // Without a wind, and where the steady one has its pole, there is still a direction.
        foreach (var up in new[] { Vector3.UnitY, Vector3.Normalize(new(.36f, .48f, .8f)) })
        {
            WaterSurface.ChooseDirections(up, default, directions, shares);
            Assert.IsTrue(float.IsFinite(shares[0]) && shares.ContainsAnyExceptInRange(0, 0));
        }
    }

    [TestMethod]
    public void FoamNeedsWindAndGathersAtTheShore()
    {
        var sun = new RenderSunlight(Vector3.UnitY, new(.5f), new(.3f));
        float Foam(float wind, float depth, RenderSunlight? light)
        {
            // Dark water without a sky. Only foam is bright.
            float sum = 0;
            for (var second = 0; second < 60; second++)
            {
                var water = Prepare(Water(6, seconds: 7.3 * second, wind: wind) with { Deep = default, Zenith = default, Horizon = default },
                    -1.2f, sun: light) with { Sun = -Vector3.UnitY };
                for (var x = -.9f; x < 1; x += .2f)
                {
                    var deep = WaterSurface.Above(water, x, 0, 1)!.Value;
                    var pixel = depth == 0 ? deep : WaterSurface.Above(water, x, 0, DepthAt(6 / MathF.Sin(1.2f) * (1 + depth / 6)));
                    sum += pixel?.Color.X ?? 0;
                }
            }
            return sum / 600;
        }
        Assert.AreEqual(0, Foam(0, 0, sun));
        Assert.AreEqual(0, Foam(1, 0, null));
        float calm = Foam(.25f, 0, sun), fresh = Foam(.6f, 0, sun), storm = Foam(1, 0, sun), shore = Foam(.6f, .3f, sun);
        Console.WriteLine($"{calm} {fresh} {storm} {shore}");
        Assert.IsTrue(calm <= fresh && fresh < storm && fresh > 0, $"{calm}, {fresh}, {storm}");
        Assert.IsGreaterThan(3 * fresh, shore);
    }

    [TestMethod]
    public void FoamLeavesTheGroundOfAShoalInView()
    {
        var sun = new RenderSunlight(Vector3.UnitY, new(.5f), new(.3f));
        // Part of the surface that foam hides, for a camera 20 metres above it that looks down on ground at one depth.
        float Foam(float depth)
        {
            float sum = 0;
            for (var second = 0; second < 60; second++)
            {
                var water = Prepare(Water(20, seconds: 7.3 * second, wind: .6f) with { Deep = default, Zenith = default, Horizon = default },
                    -1.2f, sun: sun) with { Sun = -Vector3.UnitY };
                for (var x = -.9f; x < 1; x += .2f)
                    sum += WaterSurface.Above(water, x, 0, DepthAt((20 + depth) / MathF.Sin(1.2f)))?.Color.X ?? 0;
            }
            return sum / (600 * .72f * .3f);
        }
        float open = Foam(20), breaking = Foam(.35f), shoal = Foam(.15f);
        Console.WriteLine($"{open} {breaking} {shoal}");
        Assert.IsGreaterThan(4 * open, breaking);
        Assert.IsGreaterThan(breaking, shoal);
        // Most of the ground stays in view.
        Assert.IsLessThan(.4f, shoal);
    }

    [TestMethod]
    public void WavesGatherSunlightOnShallowGroundAndKeepItsMean()
    {
        var sun = new RenderSunlight(Vector3.Normalize(new(.3f, 1, .2f)), new(.9f), new(.1f));
        // The ground with the pattern against the same ground without it: mean and spread of the light.
        (double Mean, double Spread) Light(float depth, float wind, RenderSunlight? light, bool simple = false, bool lake = false, float altitude = 3)
        {
            double sum = 0, square = 0;
            var count = 0;
            for (var second = 0; second < 60; second++)
            {
                var water = Water(altitude, seconds: 7.3 * second, wind: wind) with { Simple = simple };
                var (plain, lit) = (Surface(water), Surface(water with { SeabedLight = true }));
                // A lake with its level one meter above the sea, seen from the same height above its water.
                WaterConstants Surface(RenderWater water) => !lake ? Prepare(water, -1.2f, sun: light) :
                    WaterSurface.PrepareLake(water with { Eye = new(0, water.RadiusMeters + altitude + 1, 0), Lakes = new([new(new(0, 1, 0), 1, 1000)]) }, 0,
                        Matrix4x4.CreateLookTo(Vector3.Zero, new(0, MathF.Sin(-1.2f), -MathF.Cos(-1.2f)), Vector3.UnitY),
                        FieldOfView, Width, Height, Near, Far, light, null);
                for (var x = -.95f; x < 1; x += .1f)
                for (var y = -.9f; y < 1; y += .2f)
                {
                    var ground = DepthAt((altitude + depth) / MathF.Sin(1.2f));
                    if (WaterSurface.Above(plain, x, y, ground) is not { Keep.X: > 0 } before)
                        continue;
                    var ratio = WaterSurface.Above(lit, x, y, ground)!.Value.Keep.X / before.Keep.X;
                    sum += ratio;
                    square += ratio * ratio;
                    count++;
                }
            }
            var mean = sum / count;
            return (mean, Math.Sqrt(Math.Max(square / count - mean * mean, 0)));
        }
        foreach (var (lake, depth, wind, least) in new[] { (false, .3f, .02f, 0f), (false, .5f, .6f, .1f), (false, 1f, .2f, .1f), (false, 1f, .6f, .1f),
            (false, 1f, 1f, .1f), (false, 2f, .6f, .1f), (false, 4f, .6f, .1f), (true, .3f, .2f, 0f), (true, 1f, .2f, .1f), (true, 2f, .6f, .1f),
            (true, 4f, .6f, .1f), (true, 4f, 1f, .1f) })
        {
            var (mean, spread) = Light(depth, wind, sun, lake: lake);
            Console.WriteLine($"{(lake ? "Lake" : "Sea")} {depth} m, wind {wind}: {mean:F2} +- {spread:F2}");
            Assert.AreEqual(1, mean, .03);
            Assert.IsGreaterThan(least, spread);
        }
        // The mean also holds where pixels are too large for the shorter lenses, until the pattern ends.
        foreach (var altitude in new[] { 6f, 10f, 14f, 20f, 80f })
        foreach (var wind in new[] { .3f, 1f })
        {
            var (mean, spread) = Light(3, wind, sun, altitude: altitude);
            Console.WriteLine($"From {altitude} m, wind {wind}: {mean:F2} +- {spread:F2}");
            Assert.AreEqual(1, mean, .03);
        }
        // No pattern far below, without the sun, on a simple sea and on calm water.
        foreach (var (mean, spread) in new[] { Light(15, .6f, sun), Light(1, .6f, null), Light(1, .6f, sun with { Direction = -sun.Direction }),
            Light(1, .6f, sun, simple: true), Light(1, 0, sun) })
        {
            Assert.AreEqual(1, mean, 1e-5);
            Assert.AreEqual(0, spread, 1e-3);
        }
    }

    [TestMethod]
    public void GroundJustAboveTheWaterIsWet()
    {
        var water = Prepare(Water(2), -1.5f);
        float Keep(float height) => WaterSurface.Above(water, 0, 0, DepthAt((2 - height) / MathF.Sin(1.5f))) is { } pixel ? pixel.Keep.X : 1;
        Assert.IsLessThan(.7f, Keep(.05f));
        Assert.AreEqual(1, Keep(.6f));
        water = Prepare(Water(2, wind: 0), -1.5f);
        Assert.AreEqual(1, Keep(.1f));
    }

    [TestMethod]
    public void EveryPixelIsFiniteAndNoBrighterThanItsLight()
    {
        var checkedPixels = 0;
        foreach (var altitude in new[] { -40, -2, -.001, 0, .001, .05, 2, 150, 4000 })
        foreach (var tilt in new[] { -1.4f, -.4f, 0, .4f })
        foreach (var wind in new[] { 0, 1f })
        {
            // Ice covers about half of the sea.
            var water = Prepare(Water(altitude, wind: wind) with { Ice = Ice(.4f, .4f) }, tilt);
            for (var y = 0; y < Height; y += 15)
            for (var x = 0; x < Width; x += 16)
            foreach (var depth in new[] { DepthAt(.11f), DepthAt(3), DepthAt(900), 1 })
            {
                float screenX = 2 * (x + .5f) / Width - 1, screenY = 1 - 2 * (y + .5f) / Height;
                if ((altitude < 0 ? WaterSurface.Below(water, screenX, screenY, depth)
                    : WaterSurface.Above(water, screenX, screenY, depth)) is not { } pixel)
                    continue;
                checkedPixels++;
                Assert.IsTrue(InRange(pixel.Keep, 1) && InRange(pixel.Color, 1), $"{altitude} m, {x},{y}: {pixel}.");
                Assert.IsTrue(pixel.Depth is >= 0 and <= 1);
            }
        }
        Assert.IsGreaterThan(5000, checkedPixels);

        static bool InRange(Vector3 value, float high) => value.X >= 0 && value.X <= high && value.Y >= 0 && value.Y <= high &&
            value.Z >= 0 && value.Z <= high;
    }

    [TestMethod]
    public void DistantWaterIsSmoothFromPixelToPixel()
    {
        // Without a limit for the footprint, waves of half a metre flicker 60 m away.
        var water = Prepare(Water(4, wind: 1));
        float largest = 0;
        var same = 0;
        for (var x = 1; x < Width; x++)
        {
            var left = WaterSurface.Above(water, 2 * (x - .5f) / Width - 1, -.09f, 1)!.Value;
            var right = WaterSurface.Above(water, 2 * (x + .5f) / Width - 1, -.09f, 1)!.Value;
            Assert.IsGreaterThan(50, ViewDepth(left.Depth));
            // The crest of a wave hides what lies behind it. That edge is no flicker.
            if (MathF.Abs(ViewDepth(left.Depth) - ViewDepth(right.Depth)) > 3)
                continue;
            same++;
            largest = MathF.Max(largest, Vector3.Distance(left.Color, right.Color));
        }
        Assert.IsGreaterThan(Width * 9 / 10, same);
        Assert.IsLessThan(.06f, largest);
    }

    [TestMethod]
    [DataRow(1.7)]
    [DataRow(40d)]
    [DataRow(400d)]
    public void OpenWaterHasNoHolesWhereItsWavesFlatten(double altitude)
    {
        // From the first distance with waves to the last without, in steps of a tenth of a percent.
        var water = Prepare(Water(altitude, wind: 1));
        for (var distance = Math.Max(2 * altitude, 20); distance < 1500; distance *= 1.001)
        {
            var sine = -(altitude * (2 * 8192 + altitude) + distance * distance) / (2 * distance * (8192 + altitude));
            var ray = water with { Forward = new(0, (float)sine, -(float)Math.Sqrt(1 - sine * sine)), Right = default, Top = default };
            if (sine < -1.2 * Math.Sqrt(2 * altitude / 8192))
            {
                Assert.IsNotNull(WaterSurface.Above(ray, 0, 0, 1), $"Hole at {distance:F1} m.");
                // Over ground 5 cm below the surface the waves are flatter still. From high up, the stored depth cannot tell them apart.
                if (altitude > 100)
                    continue;
                var ground = (float)(water.DepthScale - water.DepthOffset / (distance + .05 * distance / altitude));
                Assert.AreNotEqual(0, WaterSurface.Above(ray, 0, 0, ground)?.Color.Z ?? 0, $"Hole over shallow ground at {distance:F1} m.");
            }
        }
    }

    [TestMethod]
    public void FoamLeavesNoDarkBandBeforeItBecomesItsMean()
    {
        // Seen from 10 m. Far away all foam is the mean. Closer, its waves fade and take their foam with them.
        float Foam(double distance)
        {
            const double altitude = 10;
            var random = new Random(3);
            var light = 0f;
            for (var index = 0; index < 4000; index++)
            {
                var at = distance * (.93 + .14 * random.NextDouble());
                var sine = -(altitude * (2 * 8192 + altitude) + at * at) / (2 * at * (8192 + altitude));
                var (side, ahead) = Math.SinCos(Math.Tau * random.NextDouble());
                var level = Math.Sqrt(1 - sine * sine);
                var water = WaterSurface.Prepare(Water(altitude, seconds: 9000 * random.NextDouble(), wind: 1), Matrix4x4.Identity, FieldOfView,
                    1920, 1080, 1, 2400, Day, null) with { Forward = new((float)(level * side), (float)sine, (float)(level * ahead)), Right = default, Top = default };
                light += WaterSurface.Above(water, 0, 0, 1)!.Value.Color.X - WaterSurface.Above(water with { FoamShare = 0 }, 0, 0, 1)!.Value.Color.X;
            }
            return light / 4000;
        }
        var far = Foam(320);
        Assert.IsGreaterThan(.01f, far);
        foreach (var distance in new[] { 160, 200, 250 })
            Assert.IsGreaterThan(.75f * far, Foam(distance), $"Foam at {distance} m, {far} far away.");
    }

    [TestMethod]
    [DataRow(60, true)]
    [DataRow(600, false)]
    public void WavesReachADryBeachOnlyWhereAPixelResolvesThem(double distance, bool reaches)
    {
        // A beach 0.1 m above the sea, seen from 40 m in a storm. Far away the crests are two pixels high, but at this low angle
        // each of them used to cover metres of the beach for a moment.
        const double radius = 8192, altitude = 40, beach = radius + .1;
        var sine = (beach * beach - (radius + altitude) * (radius + altitude) - distance * distance) / (2 * distance * (radius + altitude));
        var forward = new Vector3(0, (float)sine, -(float)Math.Sqrt(1 - sine * sine));
        var view = Matrix4x4.CreateLookTo(Vector3.Zero, forward, Vector3.UnitY);
        var covered = 0;
        for (var step = 0; step < 600; step++)
        {
            var water = WaterSurface.Prepare(Water(altitude, radius, step * .1, .7f), view, FieldOfView, 1920, 1080, 1, 2400, Day, null);
            if (WaterSurface.Above(water, 0, 0, (float)(water.DepthScale - water.DepthOffset / distance)) is { } pixel && pixel.Color != Vector3.Zero)
                covered++;
        }
        Assert.AreEqual(reaches, covered > 0, $"{covered} of 600 moments.");
    }

    [TestMethod]
    public void SurfaceFromBelowIsAMirrorOutsideOfTheWindow()
    {
        var calm = Water(-3, wind: 0);
        var up = WaterSurface.Below(Prepare(calm, 1.5f), 0, 0, 1)!.Value;
        var flat = WaterSurface.Below(Prepare(calm, .3f), 0, 0, 1)!.Value;
        Assert.IsTrue(up.Keep.Z > .7f && flat.Keep == Vector3.Zero, $"{up.Keep} and {flat.Keep}");
        // Ground in front of the surface shows through the water between.
        Assert.IsGreaterThan(.8f, WaterSurface.Below(Prepare(calm, .3f), 0, 0, DepthAt(1))!.Value.Keep.Z);
        Assert.IsNull(WaterSurface.Below(Prepare(Water(1)), 0, 0, 1));
        Assert.IsNull(WaterSurface.Above(Prepare(calm), 0, 0, 1));
    }

    [TestMethod]
    public void FogCoversDistantWaterLikeTerrain()
    {
        var fog = new RenderFog(new(.5f, .6f, .7f), 10, 150, 1);
        var far = WaterSurface.Above(Prepare(Water(4), 0, fog), 0, -.06f, 1)!.Value;
        Assert.IsGreaterThan(150, ViewDepth(far.Depth));
        Assert.AreEqual(0, Vector3.Distance(fog.Color, far.Color), 1e-5);
        var near = WaterSurface.Above(Prepare(Water(4), -1, fog), 0, 0, 1)!.Value;
        Assert.AreEqual(WaterSurface.Above(Prepare(Water(4), -1), 0, 0, 1), near);
    }

    [TestMethod]
    public void ALakeEndsAtItsRadiusAndItsPixelsHoldAllOfIt()
    {
        var random = new Random(3);
        int seen = 0, hidden = 0;
        double drawn = 0, needed = 0;
        for (var round = 0; round < 300; round++)
        {
            // A lake of 20 to 70 metres, 100 m above the sea, and a camera around and over it.
            double level = 100, reach = 20 + 50 * random.NextDouble(), away = 400 * random.NextDouble(), turn = random.NextDouble() * Math.Tau;
            var altitude = .3 + Math.Pow(random.NextDouble(), 3) * 300;
            const double radius = 8192;
            double x = Math.Sin(away / radius) * Math.Cos(turn), z = Math.Sin(away / radius) * Math.Sin(turn);
            var water = Water(level + altitude) with { Lakes = new([new(new(x, Math.Sqrt(1 - x * x - z * z), z), level, reach)]) };
            var tilt = (float)(random.NextDouble() * 1.8 - 1.4);
            var lake = WaterSurface.PrepareLake(water, 0, Matrix4x4.CreateLookTo(Vector3.Zero, new(0, MathF.Sin(tilt), -MathF.Cos(tilt)), Vector3.UnitY),
                FieldOfView, Width, Height, Near, Far, null, null);
            var visible = WaterSurface.TryCover(lake, Width, Height, out var pixels);
            var count = 0;
            for (var py = 1; py < Height; py += 3)
            for (var px = 1; px < Width; px += 3)
            {
                if (WaterSurface.Above(lake, 2 * (px + .5f) / Width - 1, 1 - 2 * (py + .5f) / Height, 1) is null)
                    continue;
                count++;
                Assert.IsTrue(visible && px >= pixels.Left && px < pixels.Right && py >= pixels.Top && py < pixels.Bottom,
                    $"Round {round}: pixel {px},{py} lies outside of {pixels}.");
            }
            (seen, hidden) = count > 0 ? (seen + 1, hidden) : (seen, hidden + (visible ? 0 : 1));
            if (count == 0 || !visible) continue;
            needed += 9 * count;
            drawn += (pixels.Right - pixels.Left) * (double)(pixels.Bottom - pixels.Top);
        }
        Console.WriteLine($"{seen} seen, {hidden} skipped, {drawn / needed:F2} pixels drawn for each one covered");
        Assert.IsGreaterThan(40, seen);
        Assert.IsGreaterThan(40, hidden);
        Assert.IsLessThan(3, drawn / needed);
    }

    [TestMethod]
    public void OnlyACameraInTheWaterOfALakeIsBelowIt()
    {
        var lakes = new RenderLakes([new(new(1, 0, 0), 50, 30), new(new(0, 1, 0), 100, 30)]);
        int Find(double x, double altitude) => WaterSurface.FindFlooded(Water(altitude) with { Eye = new(x, 8192 + altitude, 0), Lakes = lakes });
        Assert.AreEqual(1, Find(0, 99.9));
        Assert.AreEqual(1, Find(-29, 95));
        Assert.AreEqual(-1, Find(0, 100.1));
        Assert.AreEqual(-1, Find(31, 95));
        Assert.AreEqual(-1, WaterSurface.FindFlooded(Water(1)));
        // From the valley next to it, the surface of a lake is not in view.
        var beside = WaterSurface.PrepareLake(Water(80) with { Lakes = lakes }, 1, Matrix4x4.Identity, FieldOfView, Width, Height, Near, Far, null, null);
        Assert.IsFalse(WaterSurface.TryCover(beside, Width, Height, out _));

        foreach (var invalid in new RenderLake[] { default, new(new(0, 2, 0), 1, 1), new(new(0, 1, 0), 0, 1), new(new(0, 1, 0), 1, double.NaN) })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderLakes([invalid]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderLakes(new RenderLake[RenderLakes.Maximum + 1]));
    }

    private static readonly PropPoint Pole = new(0, .6, .8);
    private static readonly RenderSunlight Day = new(Vector3.Normalize(new(.6f, .7f, .2f)), new(.9f), new(.3f));

    private static RenderIce Ice(float edge, float width = .1f) =>
        new(Pole, Enumerable.Repeat(edge, 16).ToArray(), Enumerable.Repeat(edge, 16).ToArray(), width);

    // Mean part of the sea below ice in a square around a place, straight down from a height of 60 m.
    private static float Cover(RenderIce ice, PropPoint up, float reach = 700)
    {
        const double radius = 8192, altitude = 60;
        var eye = new PropPoint(up.X * (radius + altitude), up.Y * (radius + altitude), up.Z * (radius + altitude));
        var water = Prepare(Water(altitude) with { Eye = eye, Ice = ice }, sun: Day);
        var middle = new Vector3((float)up.X, (float)up.Y, (float)up.Z);
        var side = Vector3.Normalize(Vector3.Cross(middle, new(.3f, -.5f, .8f)));
        var other = Vector3.Cross(middle, side);
        var random = new Random(5);
        float sum = 0;
        const int places = 4000;
        for (var place = 0; place < places; place++)
        {
            var way = side * (reach * (random.NextSingle() - .5f)) + other * (reach * (random.NextSingle() - .5f)) - middle * (float)altitude;
            var normal = Vector3.Normalize(middle * (float)(radius + altitude) + way);
            sum += WaterSurface.Ice(water, Vector3.Normalize(way), way.Length(), normal, 1).Cover;
        }
        return sum / places;
    }

    [TestMethod]
    public void IceStartsAtItsEdgeAndClosesTowardsBothPoles()
    {
        foreach (var side in new[] { 1, -1 })
        {
            var last = -1f;
            foreach (var (sine, low, high) in new[] { (.70, 0f, 0f), (.82, .05f, .8f), (.97, .88f, .92f) })
            {
                var covers = Enumerable.Range(0, 8).Select(longitude => Cover(Ice(.8f), RenderIce.Direction(Pole, 2 * longitude, side * sine))).ToArray();
                var mean = covers.Average();
                Console.WriteLine($"sine {side * sine:F2}: {mean:F3}, from {covers.Min():F3} to {covers.Max():F3}");
                Assert.IsTrue(mean >= low && mean <= high && mean > last, $"{mean} at {side * sine}");
                last = mean;
            }
        }
    }

    [TestMethod]
    public void EveryLongitudeHasAnEdgeOfItsOwn()
    {
        for (var longitude = 0; longitude < RenderIce.Longitudes; longitude += 5)
        foreach (var side in new[] { 1, -1 })
        {
            var open = Enumerable.Repeat(1f, 16).ToArray();
            var frozen = open.ToArray();
            frozen[longitude] = .3f;
            var ice = side > 0 ? new RenderIce(Pole, frozen, open, .1f) : new RenderIce(Pole, open, frozen, .1f);
            Assert.IsGreaterThan(.8f, Cover(ice, RenderIce.Direction(Pole, longitude, side * .7)));
            Assert.AreEqual(0, Cover(ice, RenderIce.Direction(Pole, longitude + 2, side * .7)));
            Assert.AreEqual(0, Cover(ice, RenderIce.Direction(Pole, longitude, side * -.7)));
        }
    }

    [TestMethod]
    public void FloesStayInTheWorldAndKeepAHoleAroundTheCamera()
    {
        // The same places of the sea from two cameras 90 m apart, so that the whole cells differ.
        var up = RenderIce.Direction(Pole, 3, .84);
        var first = Water(2) with { Eye = new(up.X * 8194, up.Y * 8194, up.Z * 8194), Ice = Ice(.8f) };
        var move = new Vector3(70, -40, 40);
        var second = first with { Eye = new(first.Eye.X + move.X, first.Eye.Y + move.Y, first.Eye.Z + move.Z) };
        var random = new Random(8);
        int ice = 0, open = 0;
        for (var round = 0; round < 2000; round++)
        {
            var way = 120 * new Vector3(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f);
            float a = At(first, way), b = At(second, way - move);
            if (way.Length() < 3 || (way - move).Length() < 3)
                continue;
            Assert.AreEqual(a, b, .02f, $"Ice moved with the camera at {way}.");
            (ice, open) = (ice + (a > .9f ? 1 : 0), open + (a < .1f ? 1 : 0));
        }
        Assert.IsTrue(ice > 200 && open > 200, $"{ice} on ice and {open} between the floes");
        for (var reach = .1f; reach < 1; reach += .1f)
            Assert.AreEqual(0, At(first, Vector3.UnitX * reach));

        static float At(in RenderWater water, Vector3 way)
        {
            // No footprint, which depends on the distance.
            var constants = Prepare(water, sun: Day) with { PixelAngle = 0 };
            var normal = Vector3.Normalize(new((float)(water.Eye.X + way.X), (float)(water.Eye.Y + way.Y), (float)(water.Eye.Z + way.Z)));
            return WaterSurface.Ice(constants, Vector3.Normalize(way), way.Length(), normal, 1).Cover;
        }
    }

    [TestMethod]
    public void DistantIceShowsTheMeanOfItsFloes()
    {
        var up = new PropPoint(0, 1, 0);
        foreach (var share in new[] { .1f, .3f, .5f, .7f, .9f, 1 })
        {
            var water = Water(150) with { Lakes = new([new(up, 100, 1000) { Ice = share }]) };
            var lake = WaterSurface.PrepareLake(water, 0, Matrix4x4.Identity, FieldOfView, Width, Height, Near, Far, Day, null);
            var random = new Random(1);
            float near = 0;
            for (var place = 0; place < 20_000; place++)
            {
                // The floes are cut at another height at every place of a large sea.
                var way = new Vector3(600 * random.NextSingle() - 300, -50 - 70 * random.NextSingle(), 600 * random.NextSingle() - 300);
                near += WaterSurface.Ice(lake with { PixelAngle = 0 }, Vector3.Normalize(way), way.Length(), Vector3.UnitY, 1).Cover / 20_000;
            }
            var far = WaterSurface.Ice(lake with { PixelAngle = 1 }, -Vector3.UnitY, 50, Vector3.UnitY, 1).Cover;
            Console.WriteLine($"share {share:F1}: {near:F3} near, {far:F3} far");
            Assert.AreEqual(near, far, .04f);
        }
    }

    [TestMethod]
    public void WaterCanBringItsOwnLight()
    {
        // The globe of a flight has a tint and no sunlight.
        var up = RenderIce.Direction(Pole, 3, .99);
        var lake = new RenderLakes([new(up, 100, 1000) { Ice = 1 }]);
        var water = Water(150) with { Eye = new(up.X * 8342, up.Y * 8342, up.Z * 8342), Ice = Ice(.8f), Lakes = lake };
        var lit = water with { Sunlight = Day };
        Assert.AreEqual(Vector3.Zero, Color(water, null, false));
        foreach (var frozen in new[] { false, true })
        {
            Assert.AreEqual(Color(water, Day, frozen), Color(lit, null, frozen));
            Assert.AreEqual(Color(water, Day, frozen), Color(lit, new(Vector3.UnitX, Vector3.One, Vector3.One), frozen));
            Assert.IsGreaterThan(.2f, Color(lit, null, frozen).X);
        }

        Vector3 Color(RenderWater from, RenderSunlight? scene, bool frozen)
        {
            var constants = frozen
                ? WaterSurface.PrepareLake(from, 0, Matrix4x4.Identity, FieldOfView, Width, Height, Near, Far, scene, null)
                : Prepare(from, sun: scene);
            var down = -new Vector3((float)up.X, (float)up.Y, (float)up.Z);
            return WaterSurface.Ice(constants with { PixelAngle = 1 }, down, frozen ? 50 : 150, -down, 1).Color;
        }
    }

    [TestMethod]
    public void OpenWaterHasNoTraceOfIceAndBadIceIsRefused()
    {
        var scene = Water(2) with { Eye = new(0, 8194, 0) };
        // The ice lies on the other side of the planet.
        var far = scene with { Ice = new(new(1, 0, 0), Enumerable.Repeat(.9f, 16).ToArray(), Enumerable.Repeat(1f, 16).ToArray(), .1f) };
        for (var x = -.9f; x < 1; x += .2f)
            Assert.AreEqual(WaterSurface.Above(Prepare(scene, -.3f, sun: Day), x, 0, 1), WaterSurface.Above(Prepare(far, -.3f, sun: Day), x, 0, 1));

        // An edge at the pole is no ice, also at the pole itself.
        foreach (var width in new[] { .1f, 1 })
        foreach (var sine in new[] { 1, .995, -1 })
            Assert.AreEqual(0, Cover(Ice(1, width), RenderIce.Direction(Pole, 0, sine)));

        var edges = new float[16];
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderIce(new(0, 2, 0), edges, edges, .1f));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderIce(Pole, edges, edges, 0));
        Assert.ThrowsExactly<ArgumentException>(() => new RenderIce(Pole, edges, edges.AsSpan(1), .1f));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderIce(Pole, edges, [.. edges[1..], float.NaN], .1f));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderLakes([new(new(0, 1, 0), 10, 10) { Ice = 1.1f }]));
    }

    [TestMethod]
    public void InvalidValuesRejectTheScene()
    {
        Assert.AreEqual(1072, Unsafe.SizeOf<WaterConstants>());
        var valid = Water(2);
        Assert.IsTrue(Scene(valid));
        foreach (var water in new[]
        {
            valid with { RadiusMeters = double.NaN }, valid with { RadiusMeters = 10 }, valid with { Eye = default },
            valid with { Eye = new(double.NaN, 0, 0) }, valid with { Seconds = -1 }, valid with { Seconds = double.PositiveInfinity },
            valid with { Wind = 1.01f }, valid with { Wind = float.NaN }, valid with { Extinction = Vector3.Zero },
            valid with { Deep = new(-1, 0, 0) }, valid with { Zenith = new(float.NaN) }, valid with { Horizon = new(2000) },
        })
            Assert.IsFalse(Scene(water), water.ToString());

        static bool Scene(RenderWater water) =>
            new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 100) { Water = water }.IsValid;
    }
}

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
    [DataRow(2, 8192)]
    [DataRow(1.7, 6_371_000)]
    [DataRow(.2, 8192)]
    [DataRow(300, 4096)]
    public void SurfaceLiesOnTheSphereUpToTheHorizon(double altitude, double radius)
    {
        var straight = Prepare(Water(altitude, radius), -1.5f);
        var down = WaterSurface.Above(straight, 0, 0, 1);
        Assert.IsNotNull(down);
        Assert.AreEqual(altitude / Math.Sin(1.5), ViewDepth(down.Value.Depth), altitude * .001 + 1e-6);

        // The line to the horizon falls by this angle below the horizontal.
        var dip = (float)Math.Acos(radius / (radius + altitude));
        Assert.IsNull(WaterSurface.Above(Prepare(Water(altitude, radius), -dip * .98f), 0, 0, 1));
        Assert.IsNotNull(WaterSurface.Above(Prepare(Water(altitude, radius), -dip * 1.02f), 0, 0, 1));
        Assert.IsNull(WaterSurface.Above(Prepare(Water(altitude, radius), .3f), 0, 0, 1));
    }

    [TestMethod]
    public void GroundInFrontHidesTheWaterAndShallowGroundShowsThrough()
    {
        var water = Prepare(Water(2), -.5f);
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
        for (var wave = 0; wave < WaterSurface.WaveCount; wave++)
        {
            double a = Phase(first.Waves[wave], place), b = Phase(second.Waves[wave], place - new Vector3(40, 0, -10));
            Assert.AreEqual(0, Math.IEEERemainder(a - b, Math.Tau), .001, $"Wave {wave} moved with the camera.");
        }

        static double Phase(Vector4 wave, Vector3 at) => wave.W + Vector3.Dot(new(wave.X, wave.Y, wave.Z), at);
    }

    [TestMethod]
    public void LongWavesAreFasterAndTheSeaStandsStillWithoutTime()
    {
        double last = 0;
        for (var wave = 0; wave < WaterSurface.WaveCount; wave++)
        {
            var (direction, number, speed) = WaterSurface.Wave(wave);
            Assert.AreEqual(1, direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z, 1e-12);
            Assert.IsGreaterThan(last, speed / number);
            last = speed / number;
        }
        Assert.AreEqual(WaterSurface.Above(Prepare(Water(2), -.3f), .2f, 0, 1), WaterSurface.Above(Prepare(Water(2), -.3f), .2f, 0, 1));
        Assert.AreNotEqual(WaterSurface.Above(Prepare(Water(2), -.3f), .2f, 0, 1),
            WaterSurface.Above(Prepare(Water(2, seconds: 12.1), -.3f), .2f, 0, 1));
    }

    [TestMethod]
    public void EveryPixelIsFiniteAndNoBrighterThanItsLight()
    {
        var checkedPixels = 0;
        foreach (var altitude in new[] { -40, -2, -.001, 0, .001, .05, 2, 150, 4000 })
        foreach (var tilt in new[] { -1.4f, -.4f, 0, .4f })
        foreach (var wind in new[] { 0, 1f })
        {
            var water = Prepare(Water(altitude, wind: wind), tilt);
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
        for (var x = 1; x < Width; x++)
        {
            var left = WaterSurface.Above(water, 2 * (x - .5f) / Width - 1, -.09f, 1)!.Value;
            var right = WaterSurface.Above(water, 2 * (x + .5f) / Width - 1, -.09f, 1)!.Value;
            Assert.IsGreaterThan(50, ViewDepth(left.Depth));
            largest = MathF.Max(largest, Vector3.Distance(left.Color, right.Color));
        }
        Assert.IsLessThan(.06f, largest);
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

    [TestMethod]
    public void InvalidValuesRejectTheScene()
    {
        Assert.AreEqual(512, Unsafe.SizeOf<WaterConstants>());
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

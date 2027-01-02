using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering.Optics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropSunlightPlanetTests
{
    private static readonly Vector3 s_ground = new(0.30f, 0.26f, 0.2f);

    // A small planet, one half as wide as the Earth with the same air, and a small planet with thin air and much haze.
    // The last one is the first with haze above the clear air.
    internal static RenderSky Air(int kind) => kind == 3 ? Air(0) with { AerosolHeightMeters = 120 } : kind == 2
        ? new(new(0, 0, 4_100), -Vector3.UnitZ, Vector3.UnitY, 1, 4_096, 4_208, 40, 14, new(0.0012f, 0.0026f, 0.005f), new(0.00292f),
            new(0.0014f, 0.003f, 0.006f), new(0.00324f), Vector3.UnitY, 16, 0.009f, 1)
        : kind == 1
        ? new(new(0, 0, 3_400_000), -Vector3.UnitZ, Vector3.UnitY, 1, 3_390_000, 3_490_000, 8_000, 1_200, new(5.8e-6f, 13.5e-6f, 33.1e-6f),
            new(4e-6f), new(6.5e-6f, 15.4e-6f, 33.2e-6f), new(4.4e-6f), Vector3.UnitY, 16, 0.0047f, 1)
        : new(new(0, 0, 4_100), -Vector3.UnitZ, Vector3.UnitY, 1, 4_096, 4_416, 40, 12, new(0.0012f, 0.0026f, 0.005f), new(0.002f),
            new(0.0014f, 0.003f, 0.006f), new(0.0022f), Vector3.UnitY, 16, 0.009f, 1);

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void PlanetSunlightMatchesAFineIntegrationOfTheDisc(int kind)
    {
        var sky = Air(kind);
        var lighting = new PlanetLighting(sky, new(s_ground));
        double worst = 0, radius = sky.PlanetRadiusMeters, thick = sky.AtmosphereRadiusMeters - radius;
        var (full, half, dark) = (0, 0, 0);
        foreach (var height in new[] { 0, 0.02, 0.1, 0.5, 0.99, 1.01, 3, 0.1 * radius / thick, radius / thick, 5 * radius / thick, 60 * radius / thick })
        {
            var distance = radius + height * thick;
            // From where the edge of the planet stands to above the air, and up to the zenith.
            var horizon = Math.Asin(radius / distance);
            var air = distance > radius + thick ? Math.Asin((radius + thick) / distance) : Math.PI / 2;
            for (var step = -4; step <= 24; step++)
            {
                var angle = step < 0 ? horizon + step * 0.6 * sky.SunAngularRadius :
                    step <= 18 ? horizon + step / 18d * (air - horizon + 2 * sky.SunAngularRadius) : Math.PI * (0.6 + 0.4 * (step - 18) / 6);
                var sun = new Vector3((float)Math.Sin(angle), 0, -(float)Math.Cos(angle));
                var light = lighting.At(new(0, 0, (float)distance), sun, Vector3.One).Sunlight;
                var exact = Disc(sky, (float)distance, Math.PI - Math.Atan2(sun.X, sun.Z));
                worst = Math.Max(worst, (light - exact).Length());
                if (light.X > 0.99f) full++;
                else if (light.X < 0.001f) dark++;
                else half++;
            }
        }
        Console.WriteLine($"PLANETLIGHT sunlight: worst {worst:P3}, {full} full, {half} half, {dark} dark");
        Assert.IsLessThan(0.01, worst);
        Assert.IsTrue(full > 20 && half > 20 && dark > 20);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void PlanetLightMatchesAFineIntegrationOfTheGlobe(int kind)
    {
        var sky = Air(kind);
        var colors = Map();
        var lighting = new PlanetLighting(sky, colors);
        double radius = sky.PlanetRadiusMeters, worst = 0;
        foreach (var height in new[] { 1e-6, 0.003, 0.01, 0.05, 0.3, 1, 5 })
            foreach (var degrees in new[] { 0, 50, 80, 86, 90, 92, 94, 97, 110, 180 })
            {
                var (sine, cosine) = Math.SinCos(degrees * Math.PI / 180);
                var up = Vector3.Normalize(new(0.3f, 0.5f, 0.81f));
                var aside = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitY));
                var sun = Vector3.Normalize(up * (float)cosine + aside * (float)sine);
                var eye = up * (float)(radius * (1 + height));
                var light = lighting.At(eye, sun, Vector3.One).Planet;
                var directions = Directions().ToArray();
                var exact = Exact(sky, colors, eye, sun, directions);
                var most = exact.Max(static value => value.Length());
                var error = 0d;
                for (var at = 0; at < directions.Length; at++)
                    error = Math.Max(error, (light.On(directions[at]) - exact[at]).Length());
                // Over the evening side the light is so weak that its share says little. There it may miss 1/1000 of the sunlight.
                Assert.IsLessThan(Math.Max(0.05 * most, 0.001), error, $"Height {height}, sun at {degrees} degrees, brightest {most}");
                if (most > 0.02f)
                    worst = Math.Max(worst, error / most);
            }
        Console.WriteLine($"PLANETLIGHT globe: worst {worst:P2}");
        Assert.IsGreaterThan(0, worst);
    }

    private static IEnumerable<Vector3> Directions()
    {
        for (var index = 0; index < 40; index++)
        {
            var z = 1 - (2 * index + 1) / 40f;
            var (sine, cosine) = MathF.SinCos(index * 2.3999632f);
            yield return new(MathF.Sqrt(1 - z * z) * cosine, MathF.Sqrt(1 - z * z) * sine, z);
        }
    }

    private static PlanetColors NoisyMap()
    {
        var random = new Random(636);
        var colors = new Vector3[64 * 32];
        foreach (ref var color in colors.AsSpan())
            color = new(random.NextSingle());
        return new(64, 32, colors);
    }

    private static PlanetColors Map()
    {
        var colors = new Vector3[16 * 8];
        for (var at = 0; at < colors.Length; at++)
            colors[at] = at / 16 is 0 or 7 ? new(0.8f) : (at % 16 / 3 + at / 32) % 2 == 0 ? new(0.04f, 0.07f, 0.12f) : s_ground;
        return new(16, 8, colors);
    }

    // Thin strips of the disc, and small steps through the air.
    private static Vector3 Disc(in RenderSky sky, double distance, double middle)
    {
        const int strips = 200;
        double size = sky.SunAngularRadius, whole = 0;
        var (red, green, blue) = (0d, 0d, 0d);
        var ground = Math.Asin(Math.Min(sky.PlanetRadiusMeters / distance, 1));
        for (var strip = 0; strip < strips; strip++)
        {
            var place = middle + size * (2 * (strip + 0.5) / strips - 1);
            // Around the sun instead of around the planet: points across the strip have their own angle.
            var wide = Math.Sqrt(size * size - (place - middle) * (place - middle));
            for (var point = 0; point < 24; point++)
            {
                var side = wide * ((point + 0.5) / 12 - 1);
                whole += wide;
                var away = Math.Acos(Math.Clamp(Math.Cos(place) * Math.Cos(side), -1, 1));
                if (away < ground)
                    continue;
                var light = Passes(sky, distance, away, double.PositiveInfinity, 120);
                (red, green, blue) = (red + wide * light.X, green + wide * light.Y, blue + wide * light.Z);
            }
        }
        return new((float)(red / whole), (float)(green / whole), (float)(blue / whole));
    }

    // The angle counts from straight down.
    private static Vector3 Passes(in RenderSky sky, double distance, double away, double length, int steps)
    {
        double along = -distance * Math.Cos(away), nearest = distance * Math.Sin(away), top = sky.AtmosphereRadiusMeters;
        if (nearest >= top || along >= 0 && distance >= top)
            return Vector3.One;
        var end = Math.Sqrt(top * top - nearest * nearest);
        double from = Math.Max(along, -end), to = Math.Min(along + length, end), rayleigh = 0, aerosol = 0;
        var step = (to - from) / steps;
        for (var at = 0; at < steps; at++)
        {
            var place = from + (at + 0.5) * step;
            var height = Math.Sqrt(nearest * nearest + place * place) - sky.PlanetRadiusMeters;
            rayleigh += Math.Exp(-height / sky.RayleighHeightMeters) * step;
            aerosol += Math.Exp(-height / sky.AerosolHeightMeters) * step;
        }
        var loss = sky.RayleighExtinction * (float)rayleigh + sky.AerosolExtinction * (float)aerosol;
        return new(MathF.Exp(-loss.X), MathF.Exp(-loss.Y), MathF.Exp(-loss.Z));
    }

    // Every ray to the ground with its own steps through the air, and at each step the true way to the sun.
    private static Vector3[] Exact(RenderSky sky, PlanetColors colors, Vector3 eye, Vector3 sun, Vector3[] directions)
    {
        const int rings = 64, spokes = 64, steps = 24;
        double radius = sky.PlanetRadiusMeters, top = sky.AtmosphereRadiusMeters, distance = Math.Max(eye.Length(), radius);
        var up = Vector3.Normalize(eye);
        var aside = Vector3.Normalize(Vector3.Cross(up, new(0.1f, -0.7f, 0.4f)));
        var across = Vector3.Cross(up, aside);
        var edge = Math.Sqrt(Math.Max(1 - radius / distance * (radius / distance), 0));
        var result = new Vector3[directions.Length];
        // Half of what the air takes away by scattering reaches the ground.
        var lost = sky.RayleighExtinction * (float)sky.RayleighHeightMeters + sky.AerosolExtinction * (float)sky.AerosolHeightMeters;
        var turned = sky.RayleighScattering * (float)sky.RayleighHeightMeters + sky.AerosolScattering * (float)sky.AerosolHeightMeters;
        var bounce = (turned.X + turned.Y + turned.Z) / (lost.X + lost.Y + lost.Z) / 2;
        var gate = new Lock();
        Parallel.For(0, rings, ring =>
        {
            var sums = new Vector3[directions.Length];
            // Finer rings toward the edge of the globe.
            var place = (ring + 0.5) / rings;
            var down = edge + (1 - edge) * place * place;
            var solid = (1 - edge) * 2 * place / rings * Math.Tau / spokes;
            var flat = Math.Sqrt(1 - down * down);
            var way = Math.Max(distance * down - Math.Sqrt(Math.Max(radius * radius - distance * distance * flat * flat, 0)), 0);
            var nearest = distance * flat;
            var enter = distance > top && nearest < top ? distance * down - Math.Sqrt(top * top - nearest * nearest) : 0;
            for (var spoke = 0; spoke < spokes; spoke++)
            {
                var (sine, cosine) = Math.SinCos((spoke + 0.5) * Math.Tau / spokes);
                var toward = (aside * (float)cosine + across * (float)sine) * (float)flat - up * (float)down;
                var ground = Vector3.Normalize(up * (float)distance + toward * (float)way);
                var turn = Vector3.Dot(toward, sun);
                Vector3 light = default, passes = Vector3.One;
                for (var at = 0; at < steps; at++)
                {
                    // Small steps near the ground, where the air is dense.
                    double near = 1 - (double)(at + 1) / steps, far = 1 - (double)at / steps;
                    var (first, second) = (way - (way - enter) * far * far, way - (way - enter) * near * near);
                    var middle = (first + second) / 2;
                    var point = up * (float)distance + toward * (float)middle;
                    double high = Math.Sqrt(Math.Max(distance * distance + middle * middle - 2 * distance * middle * down, radius * radius));
                    var density = new Vector2((float)Math.Exp(-(high - radius) / sky.RayleighHeightMeters),
                        (float)Math.Exp(-(high - radius) / sky.AerosolHeightMeters)) * (float)(second - first);
                    var loss = sky.RayleighExtinction * density.X + sky.AerosolExtinction * density.Y;
                    var half = new Vector3(MathF.Exp(-loss.X / 2), MathF.Exp(-loss.Y / 2), MathF.Exp(-loss.Z / 2));
                    var away = Math.PI - Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(point), sun), -1, 1));
                    if (away > Math.PI / 2 || high * Math.Sin(away) > radius)
                        light += passes * half * Passes(sky, high, away, double.PositiveInfinity, 24) *
                            (sky.RayleighScattering * density.X * (3 / 16f * (1 + turn * turn)) +
                             sky.AerosolScattering * density.Y * (MathF.PI * PlanetLighting.AerosolPhase(turn)));
                    passes *= half * half;
                }
                var sunHigh = Vector3.Dot(ground, sun);
                if (sunHigh > 0)
                {
                    var day = Passes(sky, radius, Math.PI - Math.Acos(Math.Min(sunHigh, 1)), double.PositiveInfinity, 48);
                    light += passes * colors.Read(ground) * (float)sunHigh * (day + bounce * (Vector3.One - day));
                }
                light *= (float)(solid / Math.PI);
                for (var direction = 0; direction < directions.Length; direction++)
                    sums[direction] += light * MathF.Max(Vector3.Dot(directions[direction], toward), 0);
            }
            lock (gate)
                for (var direction = 0; direction < directions.Length; direction++)
                    result[direction] += sums[direction];
        });
        return result;
    }

    // Half of the step must give about half of the change. A jump would stay as large.
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void PlanetLightChangesWithoutAJumpFromTheGroundToSpace(int kind)
    {
        var sky = Air(kind);
        var lighting = new PlanetLighting(sky, NoisyMap());
        foreach (var degrees in new[] { 0, 30, 80, 91, 100, 130, 180 })
        {
            var (sine, cosine) = MathF.SinCos(degrees * MathF.PI / 180);
            Check($"Climb with the sun at {degrees} degrees", part => lighting.At(
                new(0, 0, sky.PlanetRadiusMeters * (1 + 3 * part * part * part)), new(sine, 0, cosine), Vector3.One));
        }
        foreach (var height in new[] { 1f, 1.01f, 1.2f, 3 })
            Check($"A day at {height} radii", part =>
            {
                var (sine, cosine) = MathF.SinCos(part * MathF.Tau);
                return lighting.At(new(0, 0, sky.PlanetRadiusMeters * height), Vector3.Normalize(new(sine, 0.01f, cosine)), Vector3.One);
            });

        static void Check(string name, Func<float, PlanetIllumination> at)
        {
            var (coarse, fine) = (Largest(at, 6000), Largest(at, 24_000));
            Console.WriteLine($"PLANETLIGHT {name}: {coarse:F5} {fine:F5}");
            Assert.IsLessThan(0.45f * coarse + 2e-4f, fine, name);
        }

        static float Largest(Func<float, PlanetIllumination> at, int steps)
        {
            var (largest, before) = (0f, at(0));
            for (var step = 1; step <= steps; step++)
            {
                var now = at((float)step / steps);
                largest = MathF.Max(largest, (now.Sunlight - before.Sunlight).Length());
                foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
                    largest = MathF.Max(largest, (now.Planet.On(side) - before.Planet.On(side)).Length());
                before = now;
            }
            return largest;
        }
    }

    [TestMethod]
    public void PlanetLightingChecksItsInput()
    {
        var sky = Air(0);
        var lighting = new PlanetLighting(sky, new(s_ground));
        Assert.ThrowsExactly<ArgumentException>(() => new PlanetLighting(sky with { PlanetRadiusMeters = 0 }, new(s_ground)));
        Assert.ThrowsExactly<ArgumentException>(() => new PlanetColors(2, 1, [Vector3.One]));
        Assert.ThrowsExactly<ArgumentException>(() => new PlanetColors(new Vector3(float.NaN)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetColors(PlanetColors.MaximumColumns + 1, 1, []));
        foreach (var (eye, sun, light) in new[] { (Vector3.Zero, Vector3.UnitX, 1f), (new(float.NaN), Vector3.UnitX, 1), (new(5000), Vector3.One, 1), (new(5000), Vector3.UnitX, 5) })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => lighting.At(eye, sun, new(light)));
        var clouds = Unsafe.SizeOf<CloudShadowConstants>();
        Assert.AreEqual(GpuDevice.PlanetLightOffset, clouds, "The light follows the constants of the cloud shadow.");
        Assert.AreEqual(112, Unsafe.SizeOf<RenderPlanetLight>(), "Seven rows in PlanetLight.hlsli.");
        Assert.IsTrue(default(RenderPlanetLight).IsValid && default(RenderPlanetLight).IsDark);
        var dark = lighting.At(new(0, 0, 5000), -Vector3.UnitZ, Vector3.One);
        Assert.AreEqual((Vector3.Zero, true), (dark.Sunlight, dark.Planet.IsDark), "Behind the planet there is no light at all.");
        var day = lighting.At(new(0, 0, 5000), Vector3.UnitZ, new(4)).Planet;
        Assert.IsTrue(day.IsValid && !day.IsDark);
        // The map wraps around and keeps its poles.
        var map = new PlanetColors(4, 2, [new(0), new(0.2f), new(0.4f), new(0.6f), new(1), new(1), new(1), new(1)]);
        Assert.AreEqual(0.3f, map.Read(Vector3.Normalize(new(1, 10, 0.00001f))).X, 0.02f);
        Assert.AreEqual(1, map.Read(-Vector3.UnitY).X);
        // A fine map keeps the mean of its parts, also if they do not fit.
        var stripes = new Vector3[50 * 25];
        for (var at = 0; at < stripes.Length; at++)
            stripes[at] = new(at % 2, at / 50 / 24f, 0.3f);
        map = new PlanetColors(50, 25, stripes);
        Assert.AreEqual(0.5f, map.Read(Vector3.UnitX).X, 0.17f);
        Assert.AreEqual(0.5f, map.Read(Vector3.UnitX).Y, 0.01f);
        Assert.AreEqual(0.3f, map.Read(Vector3.Normalize(new(1, 2, 3))).Z, 1e-6f);
    }

    [TestMethod]
    public void PlanetLightingIsFastEnoughForEveryFrame()
    {
        var start = Stopwatch.GetTimestamp();
        var lighting = new PlanetLighting(Air(0), Map());
        var created = Stopwatch.GetElapsedTime(start);
        Vector3 sum = default;
        // The runtime still compiles during the first round.
        for (var round = 0; round < 3; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            for (var at = 0; at < 20_000; at++)
                sum += lighting.At(new(0, 0, 4096 + at % 4096), Vector3.Normalize(new(1, 0, at % 7 * 0.3f - 1)), Vector3.One).Sunlight;
            var (allocated, took) = (GC.GetAllocatedBytesForCurrentThread() - before, Stopwatch.GetElapsedTime(start));
            Console.WriteLine($"PLANETLIGHT created in {created.TotalMilliseconds:F1} ms, {took.TotalMicroseconds / 20_000:F1} us for each place {sum.X > 0}");
            Assert.IsTrue(round == 0 || allocated == 0, $"{allocated} bytes in round {round}.");
        }
    }
}

public sealed partial class PresentationSmokeTests
{
    // The eye looks along negative z. The planet lies behind it, so its light falls on the side of a prop that the eye sees.
    private static RenderPlanetLight LightFromBehindTheEye()
    {
        var sky = PropSunlightPlanetTests.Air(0);
        return new PlanetLighting(sky, new(new Vector3(0.9f, 0.6f, 0.3f)))
            .At(new(0, 0, -1.02f * sky.PlanetRadiusMeters), Vector3.Normalize(new(0.5f, 0.2f, -1)), new(0.9f)).Planet;
    }

    [TestMethod]
    public void WarpPropSunlightAddsTheLightOfAPlanet()
    {
        var light = LightFromBehindTheEye();
        Assert.IsTrue(light.On(Vector3.UnitZ).X is > 0.3f and < 0.75f && light.On(Vector3.UnitZ).Z > 0.05f);
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        foreach (var normal in new[] { Vector3.UnitZ, Vector3.Normalize(new(0.8f, 0, 1)), Vector3.Normalize(new(-0.3f, -0.9f, 1)) })
        {
            var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
            var key = default(PropCellKey);
            props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
            var axis = Vector3.Cross(Vector3.UnitZ, normal);
            var turn = axis.Length() < 1e-4f ? Quaternion.Identity :
                Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Vector3.Dot(Vector3.UnitZ, normal)));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5), [new(0, 0, Vector3.Zero, turn, 1, uint.MaxValue)]));
            var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true, region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
            using (gpu)
            {
                gpu.PropStream = props;
                var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
                gpu.PropTerrain = new(1, 1, view, default, 1, "props");
                var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 4, 0.1f, 100, Vector4.One, Vector4.Zero)
                {
                    Sunlight = new(-Vector3.UnitZ, new(0.8f), new(0.2f)), PropSunlight = true,
                };
                ulong sequence = 0;
                var dark = Draw(camera);
                AreClose(new(0.2f), dark);
                // More frames than the device keeps in flight, so every part of the buffer is used.
                for (var frame = 0; frame < 5; frame++)
                    AreClose(new Vector3(0.2f) + light.On(normal), Draw(camera with { PlanetLight = light }));
                AreClose(Vector3.One, Draw(camera with { PlanetLight = light, PropSunlight = false }));
                AreClose(Vector3.One, Draw(camera with { PlanetLight = light, Sunlight = null }));
                var later = Draw(camera);
                AssertPropUvSamePixels(dark, later);
                Assert.IsNull(gpu.CaptureDred());

                OffscreenFrame Draw(VolumeCamera sample)
                {
                    Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(sample, ++sequence, out var frame));
                    return GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
                }
            }
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }

        static void AreClose(Vector3 expected, OffscreenFrame image)
        {
            var color = image.ColorAt(32, 32);
            Assert.AreEqual(Math.Min(expected.X, 1) * 255, color[0], 2.0);
            Assert.AreEqual(Math.Min(expected.Y, 1) * 255, color[1], 2.0);
            Assert.AreEqual(Math.Min(expected.Z, 1) * 255, color[2], 2.0);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpPropMaterialTakesTheLightOfAPlanet(bool mipTail)
    {
        var light = LightFromBehindTheEye();
        OffscreenFrame dark;
        // One device at a time, because its end counts everything that is still alive.
        using (var f = new PropUvFixture(true, propMipTailPreview: mipTail))
        {
            f.Publish(new(Vector3.One, 0.5f, .8f, 1, Vector3.Zero, 1));
            var cut = f.Capture();
            dark = f.DrawLit(cut, camera => Lit(camera, null));
            var lit = f.DrawLit(cut, camera => Lit(camera, light));
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(0.5 * 128 * light.On(Vector3.UnitZ)[channel], lit.ColorAt(32, 32)[channel] - dark.ColorAt(32, 32)[channel], 2.0);
            AssertPropUvSamePixels(dark, f.DrawLit(cut, camera => Lit(camera, null)));
        }

        // Without memory for it a frame looks as if there were no planet.
        using var failed = new PropUvFixture(true, propMipTailPreview: mipTail);
        failed.Gpu.PlanetLightCreationFailureForTests = () => unchecked((int)0x8007000E);
        failed.Publish(new(Vector3.One, 0.5f, .8f, 1, Vector3.Zero, 1));
        AssertPropUvSamePixels(dark, failed.DrawLit(failed.Capture(), camera => Lit(camera, light)));

        static VolumeCamera Lit(VolumeCamera camera, RenderPlanetLight? planet) =>
            camera with { Sunlight = new(-Vector3.UnitZ, new(.8f), new(.15f)), PlanetLight = planet };
    }

    [TestMethod]
    public void WarpPlanetLightGpuScreenComparesBothKindsOfProps() => MeasurePlanetLight(true);

    /// <summary>Opt-in GPU comparison of props with and without the light of a planet. See docs/architecture/planet-light.md.</summary>
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void OptInPlanetLightGpuScreenEmitsPairedSamples()
    {
        var enabled = Environment.GetEnvironmentVariable("GROUNDWORK_PLANET_LIGHT_SCREEN");
        if (string.IsNullOrEmpty(enabled)) Assert.Inconclusive("An explicit GPU measurement window and opt-in are required.");
        Assert.AreEqual("1", enabled, "The diagnostic opt-in must be exactly 1.");
        MeasurePlanetLight(false);
    }

    private static void MeasurePlanetLight(bool warp)
    {
        var light = LightFromBehindTheEye();
        var (width, height) = warp ? (160, 90) : (1920, 1080);
        const int warmup = 8;
        var frames = warp ? 16 : 1000;
        foreach (var material in new[] { false, true })
        {
            using var f = material ? new PropUvFixture(warp, debug: warp) : new PropUvFixture(warp, debug: warp, terrain: new([new(RenderMesh.Create([], []), Vector3.Zero)]), cells: PlainProp);
            if (!warp) HoldStableClock(f.Gpu);
            if (material) f.Publish(new(Vector3.One, 0.5f, .8f, 1, Vector3.Zero, 1));
            var cut = material ? f.Capture() : null;
            f.Gpu.EnablePropMeasurements(1);
            List<double> without = [], with = [];
            OffscreenFrame? dark = null, lit = null;
            // Each second frame has the light, so that a slow drift hits both alike.
            for (var i = 1; i <= warmup + frames; i++)
            {
                var image = f.DrawLit(cut, camera => camera with
                {
                    // The square prop fills the image.
                    FieldOfView = .2f, TerrainShadows = false, PropSunlight = true, PlanetLight = i % 2 == 0 ? light : null,
                }, width, height);
                if (i % 2 == 0) lit = image;
                else dark = image;
                while (f.Gpu.TryCollectPropMeasurement(out var sample))
                    if (sample.Sequence > warmup && sample.PropGpuMicroseconds is { } microseconds)
                        (sample.Sequence % 2 == 0 ? with : without).Add(microseconds);
            }
            // Otherwise the numbers would show something else.
            for (var y = 0; y < height; y += height / 9)
                for (var x = 0; x < width; x += width / 16)
                {
                    Assert.IsLessThan(1f, dark!.DepthAt(x, y));
                    Assert.IsGreaterThan(dark.ColorAt(x, y)[0], lit!.ColorAt(x, y)[0]);
                }
            Assert.IsGreaterThan(frames / 4, Math.Min(without.Count, with.Count));
            var (before, after) = (PlanetPercentiles(without), PlanetPercentiles(with));
            Console.WriteLine($"PLANET LIGHT SCREEN {(material ? "material" : "plain")}: {f.Gpu.Adapter.Description}, {width}x{height}, samples {without.Count}/{with.Count}, " +
                FormattableString.Invariant($"without p50 {before.Middle:F1} us, p95 {before.High:F1} us, with p50 {after.Middle:F1} us, p95 {after.High:F1} us, more {after.Middle - before.Middle:F1} us"));
        }

        static D3D12PropCells PlainProp(Guid world)
        {
            var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3],
                [0xff808080, 0xff808080, 0xff808080, 0xff808080]);
            var cells = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
            cells.Publish(new(world, 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, cells.TryRequest(default, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, cells.TryStage(request, new(0, 0, -5), [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
            return cells;
        }

        static (double Middle, double High) PlanetPercentiles(List<double> values)
        {
            values.Sort();
            return (values[values.Count / 2], values[values.Count * 95 / 100]);
        }
    }
}

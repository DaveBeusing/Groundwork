using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputEnginePlumeTests
{
    private static readonly RenderPlume s_ground = new(new(0, 30, 10), -Vector3.UnitZ, 1, 1, 1) { Brightness = 0.25f };

    // Integrated apart from the engine with the color functions of the eye at every nanometre.
    [TestMethod]
    [DataRow(800f, 4.70206f, 0.00000f, 0.00000f, 0.0080895f)]
    [DataRow(1000f, 4.56975f, 0.03934f, 0.00000f, 2.687f)]
    [DataRow(1500f, 3.24897f, 0.43212f, 0.00000f, 7740.3f)]
    [DataRow(2000f, 2.51987f, 0.64688f, 0.02043f, 4.6376e+05f)]
    [DataRow(2700f, 1.93479f, 0.80357f, 0.19184f, 1.1852e+07f)]
    [DataRow(4000f, 1.41377f, 0.92403f, 0.53355f, 2.5281e+08f)]
    [DataRow(6500f, 1.04322f, 0.98359f, 1.03522f, 3.0725e+09f)]
    [DataRow(12000f, 0.82643f, 0.99440f, 1.56697f, 2.1444e+10f)]
    public void SceneOutputHeatColorMatchesTheRadiationOfABlackBody(float kelvin, float red, float green, float blue, float luminance)
    {
        var color = BlackBody.Color(kelvin);
        Assert.AreEqual(red, color.X, 0.01f);
        Assert.AreEqual(green, color.Y, 0.01f);
        Assert.AreEqual(blue, color.Z, 0.01f);
        Assert.AreEqual(1, BlackBody.Luminance(kelvin) / luminance, 0.01f);
    }

    [TestMethod]
    public void SceneOutputHeatTableIsExactBetweenItsEntries()
    {
        var (previous, color, light) = (0f, 0f, 0f);
        for (var kelvin = BlackBody.MinimumKelvin; kelvin <= BlackBody.MaximumKelvin; kelvin *= 1.003f)
        {
            Vector4 exact = BlackBody.Integrate(kelvin), read = BlackBody.Read(kelvin);
            color = MathF.Max(color, new Vector3(exact.X - read.X, exact.Y - read.Y, exact.Z - read.Z).Length() / new Vector3(exact.X, exact.Y, exact.Z).Length());
            light = MathF.Max(light, MathF.Abs(exact.W - read.W));
            Assert.IsGreaterThan(previous, BlackBody.Luminance(kelvin));
            previous = BlackBody.Luminance(kelvin);
        }
        Console.WriteLine($"PLUME heat table: color {color:P2}, luminance {light:P2}");
        Assert.IsLessThan(0.01f, color);
        Assert.IsLessThan(0.01f, light);
        Assert.AreEqual(3 * BlackBody.Glow(1700, 1), BlackBody.Glow(1700, 3));
        Assert.AreEqual(BlackBody.Color(BlackBody.MaximumKelvin), BlackBody.Color(1e9f));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => BlackBody.Color(float.NaN));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => BlackBody.Glow(1000, float.PositiveInfinity));
    }

    [TestMethod]
    public void SceneOutputPlumeFollowsTheOutsidePressure()
    {
        var before = EnginePlume.Prepare(s_ground, 0);
        foreach (var pressure in new[] { 0.5f, 0.2f, 0.05f, 0.01f, 0 })
        {
            var plume = EnginePlume.Prepare(s_ground with { OutsidePressure = pressure }, 0);
            Assert.IsGreaterThan(before.HullRadius(before.Length), plume.HullRadius(plume.Length), "Thin air widens the jet.");
            Assert.IsGreaterThan(before.Length, plume.Length);
            Assert.IsGreaterThan(before.KnotSpacing, plume.KnotSpacing, "Thin air moves the knots apart.");
            Assert.IsLessThan(before.Knots, plume.Knots);
            before = plume;
        }
        Assert.AreEqual((0f, 0f), (before.Knots, before.Air), "Space has no knots and no turbulence.");
        var brake = EnginePlume.Prepare(s_ground with { Throttle = 0.3f }, 0);
        Assert.IsLessThan(EnginePlume.Prepare(s_ground, 0).Length, brake.Length);

        // Near the ground the axis is brighter at a knot than between two of them. In space it only fades.
        var ground = EnginePlume.Prepare(s_ground, 0);
        Assert.IsGreaterThan(1.5f * Density(ground, ground.KnotSpacing), Density(ground, 1.5f * ground.KnotSpacing));
        for (var along = 1f; along < before.Length; along++)
            Assert.IsLessThanOrEqualTo(Density(before, along - 1), Density(before, along));

        static float Density(in PlumeConstants plume, float along) => EnginePlume.Sample(plume, new(0, 0, along)).Density;
    }

    [TestMethod]
    public void SceneOutputPlumeStaysInsideItsConeAndRaysFindAllOfIt()
    {
        var random = new Random(632);
        foreach (var plume in Variants())
        {
            var inside = 0;
            for (var ray = 0; ray < 4000; ray++)
            {
                var direction = Aim(random, plume);
                var (from, to) = EnginePlume.Cross(plume, direction, 1e30f);
                for (var step = 0; step < 40; step++)
                {
                    var distance = plume.Radius * plume.Length * 4 * random.NextSingle();
                    var offset = (direction * distance - plume.Nozzle) / plume.Radius;
                    var place = new Vector3(Vector3.Dot(offset, plume.Side), Vector3.Dot(offset, plume.Rise), Vector3.Dot(offset, plume.Axis));
                    if (place.Z < 0 || place.Z > plume.Length || EnginePlume.Sample(plume, place).Density <= 1e-4f)
                        continue;
                    inside++;
                    Assert.IsTrue(distance >= from - 0.01f && distance <= to + 0.01f, $"{distance} lies outside {from}..{to}");
                }
            }
            Assert.IsGreaterThan(100, inside);
        }
    }

    [TestMethod]
    public void SceneOutputPlumeStepsMatchAFineIntegration()
    {
        var random = new Random(7);
        foreach (var plume in Variants())
        {
            var (sum, worst, count) = (0d, 0f, 0);
            for (var ray = 0; ray < 3000; ray++)
            {
                var direction = Aim(random, plume);
                var (light, passes) = EnginePlume.Integrate(plume, direction, 1e30f);
                var (exact, exactPasses) = EnginePlume.Integrate(plume, direction, 1e30f, 1000);
                if (exactPasses == 1)
                    continue;
                var error = 255 * (GpuDevice.EncodeSceneColor(light + new Vector3(0.1f * passes), 1) -
                    GpuDevice.EncodeSceneColor(exact + new Vector3(0.1f * exactPasses), 1)).Length();
                (sum, worst, count) = (sum + error, MathF.Max(worst, error), count + 1);
            }
            Console.WriteLine($"PLUME steps: {count} rays, mean {sum / count:F2}, worst {worst:F1} of 255");
            Assert.IsLessThanOrEqualTo(EnginePlume.FewestSteps + 2, EnginePlume.Steps(plume, 0, 1, plume.Length / 2), "A ray straight across the jet stays cheap.");
            Assert.IsGreaterThan(300, count);
            Assert.IsLessThan(1, sum / count);
            Assert.IsLessThan(10f, worst);
        }
    }

    // In thin air the cone is several times as wide as the gas here, and few rays at random hit it.
    [TestMethod]
    public void SceneOutputPlumeStepsFindTheNarrowCoreAtTheNozzle()
    {
        foreach (var pressure in new[] { 1f, 0.3f, 0.1f, 0.01f, 0 })
        foreach (var brightness in new[] { 0.02f, 0.25f })
        foreach (var thickness in new[] { 0.2f, 1, 4 })
        foreach (var tilt in new[] { 0f, 0.5f, -0.5f })
        {
            var plume = EnginePlume.Prepare(new RenderPlume(new(0, 30, 0), Vector3.Normalize(new(1, tilt, 0)), 1, 1, pressure)
                { Brightness = brightness, Thickness = thickness }, 5);
            var worst = 0f;
            for (var along = 0.05f; along < 4; along += 0.1f)
            for (var across = -1.5f; across <= 1.5f; across += 0.1f)
            {
                var direction = Vector3.Normalize(plume.Nozzle + along * plume.Axis + across * Vector3.UnitZ);
                var (light, passes) = EnginePlume.Integrate(plume, direction, 1e30f);
                var (exact, exactPasses) = EnginePlume.Integrate(plume, direction, 1e30f, 500);
                worst = MathF.Max(worst, 255 * (GpuDevice.EncodeSceneColor(light + new Vector3(0.1f * passes), 1) -
                    GpuDevice.EncodeSceneColor(exact + new Vector3(0.1f * exactPasses), 1)).Length());
            }
            Console.WriteLine($"PLUME nozzle: pressure {pressure}, brightness {brightness}, thickness {thickness}, tilt {tilt}: worst {worst:F1} of 255");
            Assert.IsLessThan(4f, worst, $"{pressure} {brightness} {thickness} {tilt}");
        }
    }

    // From inside, from the side, along the axis, and where the ray is parallel to the side of the cone.
    [TestMethod]
    public void SceneOutputPlumeHasNoSeam()
    {
        foreach (var pressure in new[] { 1f, 0.1f, 0 })
        foreach (var (nozzle, axis) in new (Vector3, Vector3)[]
        {
            (new(0, 30, 10), -Vector3.UnitZ), (new(0, -6, 0), Vector3.UnitY), (new(0.2f, 6, 0), -Vector3.UnitY),
            (new(0, 12, 0), Vector3.UnitY), (new(0, 3, 0), Vector3.UnitX), (new(0, -6, 0.5f), Vector3.UnitY),
        })
        {
            var plume = EnginePlume.Prepare(new RenderPlume(nozzle, axis, 1, 1, pressure) { Brightness = 0.02f }, 3);
            var previous = Look(0);
            const int steps = 40_000;
            for (var step = 1; step <= steps; step++)
            {
                var light = Look(step * MathF.Tau / steps);
                // Only the ends of the jet have an edge. There the gas starts with the full density of the nozzle.
                var (start, sine, cosine) = (step * MathF.Tau / steps, 0f, 0f);
                (sine, cosine) = MathF.SinCos(start);
                if (MathF.Abs(Vector3.Dot(new Vector3(sine, cosine, 0), axis)) > 1e-3f)
                    Assert.IsLessThan(12f, 255 * (light - previous).Length(), $"Seam at {start} with pressure {pressure} from {nozzle}.");
                previous = light;
            }

            Vector3 Look(float turn)
            {
                var (sine, cosine) = MathF.SinCos(turn);
                var (light, passes) = EnginePlume.Integrate(plume, Vector3.Normalize(new(sine, cosine, nozzle.Z == 10 ? 0.2f : 0.01f)), 1e30f);
                Assert.IsTrue(passes is >= 0 and <= 1 && light.X >= 0 && light.X <= EnginePlume.MaximumRadiance);
                return GpuDevice.EncodeSceneColor(light + new Vector3(0.1f * passes), 1);
            }
        }
    }

    [TestMethod]
    public void SceneOutputPlumesKeepTheirPlaceFarAwayAndEndAtTheScene()
    {
        // The same picture from a hundred times as far with a hundred times the size.
        var near = EnginePlume.Prepare(s_ground with { OutsidePressure = 0 }, 0);
        var far = EnginePlume.Prepare(s_ground with { OutsidePressure = 0, Nozzle = 100 * s_ground.Nozzle, RadiusMeters = 100 }, 0);
        var direction = Vector3.Normalize(new(0.02f, 1, 0.1f));
        Assert.AreEqual(EnginePlume.Integrate(near, direction, 1e30f).Radiance.X, EnginePlume.Integrate(far, direction, 1e30f).Radiance.X, 1e-3f);

        var (from, to) = EnginePlume.Cross(near, direction, 1e30f);
        var (open, passes) = EnginePlume.Integrate(near, direction, 1e30f);
        var (half, halfPasses) = EnginePlume.Integrate(near, direction, (from + to) / 2);
        Assert.IsGreaterThan(half.X, open.X);
        Assert.IsGreaterThan(passes, halfPasses);
        Assert.AreEqual((Vector3.Zero, 1f), EnginePlume.Integrate(near, direction, from));

        var haze = new RenderFog(new(0.5f), 0, 60, 1);
        var hidden = EnginePlume.Prepare(s_ground, 0, Vector3.UnitY, haze);
        Assert.AreEqual(0.5f, hidden.Visibility, 1e-6f);
    }

    [TestMethod]
    public void SceneOutputPlumesAreCheckedSortedAndLeftOutWithoutThrust()
    {
        Assert.AreEqual(128, Unsafe.SizeOf<PlumeConstants>());
        Assert.AreEqual(96, Unsafe.SizeOf<PlumeView>());
        Span<PlumeConstants> result = stackalloc PlumeConstants[RenderPlumes.Maximum];
        var plumes = new RenderPlumes([s_ground, s_ground with { Nozzle = new(0, 80, 0) }, s_ground with { Throttle = 0 },
            s_ground with { Nozzle = new(0, 50, 0) }], 1);
        Assert.AreEqual(3, plumes.Visible);
        Assert.AreEqual(3, EnginePlume.Prepare(plumes, Vector3.UnitY, null, result));
        Assert.AreEqual((80f, 50f, 30f), (result[0].Nozzle.Y, result[1].Nozzle.Y, result[2].Nozzle.Y));
        Assert.AreEqual(0, new RenderPlumes([s_ground with { Throttle = 0 }, s_ground with { Brightness = 0 }], 0).Visible);

        foreach (var wrong in new[]
        {
            s_ground with { Nozzle = new(float.NaN) }, s_ground with { Direction = new(0, 0, 2) }, s_ground with { RadiusMeters = 0 },
            s_ground with { Throttle = 1.1f }, s_ground with { OutsidePressure = -1 }, s_ground with { TemperatureKelvin = 100 },
            s_ground with { Brightness = float.PositiveInfinity }, s_ground with { Thickness = -1 }, s_ground with { Tint = new(2) }, default,
        })
            Assert.ThrowsExactly<ArgumentException>(() => new RenderPlumes([wrong], 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderPlumes([s_ground], double.NaN));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderPlumes(new RenderPlume[RenderPlumes.Maximum + 1], 0));
    }

    [TestMethod]
    public void SceneOutputPlanAddsOnePlumePassOnlyOnRequest()
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true, Rain: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var without));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Plumes = true }, out var with));
        Assert.IsFalse(without!.Passes.Any(pass => pass.Id == GpuPassPlan.Plumes));
        Assert.HasCount(without.Passes.Length + 1, with!.Passes);
        var rain = with.Passes.Single(pass => pass.Id == GpuPassPlan.Rain);
        var plumes = with.Passes[with.Passes.IndexOf(rain) - 1];
        Assert.AreEqual(GpuPassPlan.Plumes, plumes.Id);
        Assert.AreEqual(RenderResourceState.ShaderRead, plumes.Inputs.Single().State);
        Assert.AreEqual(RenderLoadAction.Load, plumes.Outputs.Single().Load);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Plumes = true, Rain = false, SceneColor = false }, out _));
    }

    [TestMethod]
    public void SceneOutputPlumeTurbulenceNeverSeemsToRunBack()
    {
        foreach (var radius in new[] { RenderPlume.MinimumRadiusMeters, 0.0955f, 0.16f, 0.6f, 1, 5, RenderPlume.MaximumRadiusMeters })
        {
            Vector2 first = Phase(radius, 100), next = Phase(radius, 100 + 1 / 60d);
            var (x, y) = (Math.IEEERemainder(next.X - first.X, Math.Tau), Math.IEEERemainder(next.Y - first.Y, Math.Tau));
            Assert.IsTrue(x > 0 && x < 1 && y > 0 && y < 1, $"At {radius} m the waves move by {x} and {y} in an image of 60 in a second.");
        }

        static Vector2 Phase(float radius, double seconds) => EnginePlume.Prepare(s_ground with { RadiusMeters = radius }, seconds).Phase;
    }

    private static IEnumerable<PlumeConstants> Variants()
    {
        foreach (var pressure in new[] { RenderPlume.MaximumOutsidePressure, 10, 3, 1, 0.2f, 0.03f, 0 })
        foreach (var (nozzle, axis) in new (Vector3, Vector3)[]
        {
            (new(0, 30, 10), -Vector3.UnitZ), (new(1, 20, 2), Vector3.Normalize(new(0.2f, -1, 0.1f))), (new(0, 8, 0), Vector3.Normalize(new(0.1f, 1, 0.1f))),
        })
            yield return EnginePlume.Prepare(new RenderPlume(nozzle, axis, 1, 1, pressure) { Brightness = 0.05f }, 5);
    }

    private static Vector3 Aim(Random random, in PlumeConstants plume)
    {
        var along = plume.Length * random.NextSingle();
        var spread = plume.HullRadius(along) * 1.2f;
        var target = plume.Nozzle + plume.Radius * (plume.Axis * along + plume.Side * (spread * (2 * random.NextSingle() - 1)) +
            plume.Rise * (spread * (2 * random.NextSingle() - 1)));
        return Vector3.Normalize(target);
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpSceneOutputPlumesMatchTheReference()
    {
        const int width = 192, height = 128;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene();
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var plain = Render(null);
        AssertPass(false);
        RenderPlume side = new(new(-0.9f, 0.9f, -3), Vector3.Normalize(new(0.5f, -0.6f, -0.1f)), 0.1f, 1, 0.5f) { Brightness = 0.02f };
        AssertSameImage(plain, Render(new([side with { Throttle = 0 }], 1)));
        AssertPass(false);

        // In front of the wall, through it, around the camera, beyond the far plane, and two that cover each other.
        Compare("side", side);
        Compare("through the wall", new RenderPlume(new(0, 0.2f, -2), Vector3.Normalize(new(0.3f, 0.1f, -1)), 0.15f, 1, 0.1f) { Brightness = 0.02f });
        Compare("around the camera", new RenderPlume(new(0.1f, 0.1f, -2), Vector3.UnitZ, 0.3f, 1, 0.3f) { Brightness = 0.01f });
        Compare("around the camera along the axis", new RenderPlume(new(0, 0, 3), -Vector3.UnitZ, 0.3f, 1, 0) { Brightness = 0.05f });
        Compare("behind the far plane", new RenderPlume(new(-180, 130, -300), -Vector3.UnitY, 12, 1, 1) { Brightness = 0.02f });
        Compare("two", side, side with { Nozzle = new(0.9f, 0.9f, -2.5f), Direction = Vector3.Normalize(new(-0.5f, -0.6f, 0)), TemperatureKelvin = 2000, Brightness = 0.3f });
        AssertPass(true);
        AssertSameImage(plain, Render(null));
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(2, submitted.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderPlumes? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Plumes = value }));

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.Plumes, out _));
        }

        void Compare(string name, params RenderPlume[] list)
        {
            var plumes = new RenderPlumes(list, 12.5);
            var image = Render(plumes);
            Span<PlumeConstants> constants = stackalloc PlumeConstants[RenderPlumes.Maximum];
            var count = EnginePlume.Prepare(plumes, -Vector3.UnitZ, null, constants);
            var (covered, worst, sum) = (0, 0f, 0d);
            var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var depth = plain.DepthAt(x, y);
                Assert.AreEqual(depth, image.DepthAt(x, y));
                Assert.AreEqual(plain.ColorAt(x, y)[3], image.ColorAt(x, y)[3]);
                var direction = Vector3.Normalize(new(((x + 0.5f) / width * 2 - 1) * tangent * width / height, (1 - (y + 0.5f) / height * 2) * tangent, -1));
                var limit = depth < 1 ? scene.NearPlane * scene.FarPlane / (scene.FarPlane - depth * (scene.FarPlane - scene.NearPlane)) / -direction.Z : 1e30f;
                // The wall is 0.8 on its lit half and 0.2 on the other, before a black background.
                var light = new Vector3(depth == 1 ? 0 : plain.ColorAt(x, y)[0] > 180 ? 0.8f : 0.2f);
                var changed = false;
                for (var index = 0; index < count; index++)
                {
                    var (radiance, passes) = EnginePlume.Integrate(constants[index], direction, limit);
                    light = radiance + light * passes;
                    changed |= passes < 1;
                }
                if (!changed)
                {
                    Assert.IsFalse(Changed(plain, image, x, y), $"{name}: {x},{y} lies beside the plume.");
                    continue;
                }
                covered++;
                var expected = 255 * GpuDevice.EncodeSceneColor(light, 1);
                var actual = image.ColorAt(x, y);
                var error = MathF.Max(MathF.Abs(expected.X - actual[0]), MathF.Max(MathF.Abs(expected.Y - actual[1]), MathF.Abs(expected.Z - actual[2])));
                worst = MathF.Max(worst, error);
                sum += error;
            }
            Console.WriteLine($"PLUME {name}: {covered} pixels, mean {sum / Math.Max(covered, 1):F2}, worst {worst:F1} of 255");
            Assert.IsGreaterThan(200, covered, name);
            Assert.IsLessThan(3f, worst, name);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputPlumeBurnsInFrontOfTheClouds()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: .1f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: .1f)) };
        var without = await run.Draw(camera);
        var plume = new RenderPlume(3 * camera.Forward + 0.8f * camera.Up, -camera.Up, 0.1f, 1, 1) { Brightness = 0.1f };
        var with = await run.Draw(camera with { Plumes = new([plume], 2) });
        SaveVolumeSeamEvidence(without.Pixels, with.Pixels, "plume");
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, with.Snapshot.OpticalStatus);
        var changed = 0;
        for (var y = 0; y < without.Pixels.Height; y++)
        for (var x = 0; x < without.Pixels.Width; x++)
        {
            Assert.AreEqual(without.Pixels.DepthAt(x, y), with.Pixels.DepthAt(x, y));
            if (Changed(without.Pixels, with.Pixels, x, y)) changed++;
        }
        Assert.IsGreaterThan(without.Pixels.Width * without.Pixels.Height / 200, changed);
    }
}

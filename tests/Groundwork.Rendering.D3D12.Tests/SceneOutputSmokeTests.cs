using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputSmokeTests
{
    private static readonly RenderSmoke s_puff = new(new(0, 12, 0), 3, 2, 10, 7) { Up = Vector3.UnitZ, RiseMeters = 3 };
    private static readonly RenderSmoke s_column = new(new(0, 14, -4), 2, 30, 8, 3)
    {
        Shape = SmokeShape.Column, Up = Vector3.UnitZ, RiseMeters = 9, Wind = new(0.3f, 0, 0),
    };
    private static readonly SmokeLight s_light = new(Vector3.Normalize(new(-0.6f, -0.4f, 0.7f)), new(0.95f, 0.9f, 0.8f), new(0.25f, 0.3f, 0.38f));

    [TestMethod]
    public void SceneOutputSmokeBallMatchesTheExactSolution()
    {
        foreach (var depth in new[] { 0.5f, 3, 12 })
        {
            var ball = Ball(new(0, 10, 0), 2, depth / 4);
            var clouds = new[] { ball };
            var shades = Shades(clouds, s_light.Direction);
            var (light, passed, brightest, count) = (0f, 0f, 0f, 0);
            for (var aside = -2.1f; aside <= 2.1f; aside += 0.07f)
            for (var above = -2.1f; above <= 2.1f; above += 0.07f)
            {
                var direction = Vector3.Normalize(new(aside, 10, above));
                var (radiance, through) = SmokeVolume.Integrate(clouds, shades, s_light, direction, 1e30f);
                var chord = Chord(ball, Vector3.Zero, direction);
                var exactThrough = MathF.Exp(-ball.Extinction * (chord.To - chord.From));
                passed = MathF.Max(passed, MathF.Abs(through - exactThrough));
                var exact = ExactLight(ball, chord, direction).X;
                (light, brightest) = (MathF.Max(light, MathF.Abs(radiance.X - exact)), MathF.Max(brightest, exact));
                count++;
            }
            Console.WriteLine($"SMOKE ball of depth {depth}: {count} rays, light {light / brightest:P2} of the brightest, passed {passed:P2}");
            Assert.IsGreaterThan(1000, count);
            Assert.IsLessThan(0.02f, passed);
            // The light grid rounds the sharp side of a very thick ball. Smoke has no such side.
            Assert.IsLessThan(depth > 3 ? 0.08f : 0.02f, light / brightest);
        }

        static Vector3 ExactLight(in SmokeConstants ball, (float From, float To) chord, Vector3 direction)
        {
            const int steps = 2000;
            var (sum, length, phases) = (Vector3.Zero, (chord.To - chord.From) / steps, SmokeVolume.Phases(Vector3.Dot(direction, s_light.Direction)));
            for (var step = 0; step < steps; step++)
            {
                var distance = (step + 0.5f) * length;
                var place = direction * (chord.From + distance);
                SmokeShade shade = new(ball.Extinction * Chord(ball, place, s_light.Direction).To, ball.Extinction * Chord(ball, place, ball.Up).To, 1);
                var through = MathF.Exp(-ball.Extinction * distance);
                sum += SmokeVolume.Source(ball, shade, 1, s_light, phases, through, distance) * (ball.Extinction * length * through);
            }
            return sum;
        }

        static (float From, float To) Chord(in SmokeConstants ball, Vector3 start, Vector3 direction)
        {
            var offset = ball.Middle - start;
            var along = Vector3.Dot(offset, direction);
            var half = MathF.Sqrt(MathF.Max(ball.Radius * ball.Radius - (offset - direction * along).LengthSquared(), 0));
            return (MathF.Max(along - half, 0), MathF.Max(along + half, 0));
        }
    }

    [TestMethod]
    public void SceneOutputSmokeGivesTheSameLightInAnyOrder()
    {
        RenderSmoke[] list = [s_puff, s_column, s_puff with { Seed = 9, Position = new(1, 13, 1) }, s_puff with { Albedo = new(0.1f), Position = new(-1, 11, 0) }];
        RenderSmoke[] other = [list[2], list[0], list[3], list[1]];
        var (first, second) = (Clouds(list), Clouds(other));
        Assert.HasCount(4, first);
        Assert.IsTrue(first.Select(Bits).SequenceEqual(second.Select(Bits)));

        // Even without the fixed order only the last bits differ.
        SmokeConstants[] turned = [first[3], first[1], first[0], first[2]];
        var (shades, turnedShades) = (Shades(first, s_light.Direction), Shades(turned, s_light.Direction));
        var covered = 0;
        for (var x = -0.4f; x <= 0.4f; x += 0.02f)
        for (var z = -0.4f; z <= 0.4f; z += 0.02f)
        {
            var direction = Vector3.Normalize(new(x, 1, z));
            var (radiance, through) = SmokeVolume.Integrate(first, shades, s_light, direction, 1e30f);
            var (sameRadiance, sameThrough) = SmokeVolume.Integrate(turned, turnedShades, s_light, direction, 1e30f);
            Assert.IsLessThan(1e-4f, (radiance - sameRadiance).Length() + MathF.Abs(through - sameThrough));
            covered += through < 0.9f ? 1 : 0;
        }
        Assert.IsGreaterThan(200, covered);
    }

    [TestMethod]
    public void SceneOutputSmokeIsEnteredAndLeftWithoutAJump()
    {
        foreach (var smoke in new[] { s_puff, s_column })
        {
            var direction = Vector3.Normalize(new(0.05f, 1, 0.1f));
            // The grid does not depend on the camera.
            var shades = Shades([SmokeVolume.Prepare(smoke)], s_light.Direction);
            var (previous, worst, thick) = (Look(0), 0f, 0);
            for (var way = 0.005f; way < 24; way += 0.005f)
            {
                var now = Look(way);
                worst = MathF.Max(worst, 255 * MathF.Max((now.Light - previous.Light).Length(), MathF.Abs(now.Through - previous.Through)));
                thick += now.Through < 0.9f ? 1 : 0;
                previous = now;
            }
            Console.WriteLine($"SMOKE way through a {smoke.Shape}: worst change {worst:F1} of 255 in 5 mm, {thick} places inside");
            Assert.IsGreaterThan(400, thick);
            // The densest gas takes 1.4 % of the light in this way, which is 4 of 255.
            Assert.IsLessThan(8f, worst);

            (Vector3 Light, float Through) Look(float way)
            {
                var clouds = new[] { SmokeVolume.Prepare(smoke with { Position = smoke.Position - Vector3.UnitY * way }) };
                var (radiance, through) = Mean(clouds, shades, direction);
                return (GpuDevice.EncodeSceneColor(radiance, 1), through);
            }
        }
    }

    [TestMethod]
    public void SceneOutputSmokeDependsOnSeedAndAgeAlone()
    {
        Assert.AreEqual(Bits(SmokeVolume.Prepare(s_puff)), Bits(SmokeVolume.Prepare(s_puff)));
        Assert.AreNotEqual(Bits(SmokeVolume.Prepare(s_puff)), Bits(SmokeVolume.Prepare(s_puff with { Seed = 8 })));
        Assert.AreNotEqual(Bits(SmokeVolume.Prepare(s_column)), Bits(SmokeVolume.Prepare(s_column with { Seed = 8 })));
        Assert.AreNotEqual(Bits(SmokeVolume.Prepare(s_puff)), Bits(SmokeVolume.Prepare(s_puff with { AgeSeconds = 2.1f })));

        // Nothing appears, vanishes or jumps from one image to the next, also while pieces of a column start again.
        foreach (var smoke in new[] { s_puff, s_column with { EmitSeconds = 12 } })
        {
            var (worst, largest) = (0f, 0f);
            Vector3[] places = [.. Enumerable.Range(0, 300).Select(index => smoke.Position + 4 * (SmokeVolume.Chance((uint)index, 1, 2) - new Vector3(0.5f, 0.5f, 0)))];
            var previous = new float[places.Length];
            for (var frame = 0; frame <= 240 * 20; frame++)
            {
                var now = smoke with { AgeSeconds = frame / 240f };
                var clouds = now.IsVisible ? SmokeVolume.Prepare(now) : default;
                for (var index = 0; index < places.Length; index++)
                {
                    var density = now.IsVisible && clouds.Extinction > 0 ? clouds.Extinction * SmokeVolume.Sample(clouds, places[index]).Density : 0;
                    // The burst of a puff is fast by intention.
                    if (frame > (smoke.Shape == SmokeShape.Puff ? 360 : 1))
                        worst = MathF.Max(worst, MathF.Abs(density - previous[index]));
                    (previous[index], largest) = (density, MathF.Max(largest, density));
                }
            }
            Console.WriteLine($"SMOKE {smoke.Shape}: change in 1/240 s {worst:F3} of {largest:F3} per metre");
            Assert.IsGreaterThan(0.5f, largest);
            Assert.IsLessThan(0.15f * largest, worst);
            Assert.IsTrue(previous.All(density => density == 0), "Nothing is left at the end.");
        }
    }

    [TestMethod]
    public void SceneOutputSmokeRaysAndAreaFindAllOfIt()
    {
        var random = new Random(629);
        foreach (var smoke in new[]
        {
            s_puff, s_column, s_puff with { AgeSeconds = 0.05f }, s_puff with { Position = new(0, 1, 0) }, s_puff with { Position = new(7, 3, 1) },
            s_column with { AgeSeconds = 2 }, s_column with { AgeSeconds = 33, EmitSeconds = 27 }, s_puff with { Roughness = 0 },
        })
        {
            var cloud = SmokeVolume.Prepare(smoke);
            Vector3 right = 0.9f * Vector3.UnitX, up = 0.5f * Vector3.UnitZ;
            var (low, high) = SmokeVolume.Area([cloud], Vector3.UnitY, right, up);
            var inside = 0;
            for (var index = 0; index < 20_000; index++)
            {
                var place = cloud.BoxStart + cloud.BoxSize * (1.2f * new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) - new Vector3(0.1f));
                if (SmokeVolume.Sample(cloud, place).Density <= 0)
                    continue;
                inside++;
                Assert.IsLessThanOrEqualTo(cloud.Radius * 1.0001f, (place - cloud.Middle).Length());
                var distance = place.Length();
                var (from, to) = SmokeVolume.Cross(cloud, Vector3.Zero, place / distance, 1e30f);
                Assert.IsTrue(distance >= from - 1e-3f && distance <= to + 1e-3f, $"{distance} lies outside {from}..{to}");
                var image = new Vector2(place.X / place.Y / 0.9f, place.Z / place.Y / 0.5f);
                if (place.Y > 0 && MathF.Abs(image.X) <= 1 && MathF.Abs(image.Y) <= 1)
                    Assert.IsTrue(image.X >= low.X - 1e-3f && image.Y >= low.Y - 1e-3f && image.X <= high.X + 1e-3f && image.Y <= high.Y + 1e-3f);
            }
            Assert.IsGreaterThan(200, inside);
        }
        var far = SmokeVolume.Area([SmokeVolume.Prepare(s_puff with { Position = new(0, 100, 0) })], Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ);
        Assert.IsLessThan(0.1f, far.High.X - far.Low.X);
    }

    [TestMethod]
    public void SceneOutputSmokeStepsAndLightGridMatchAFineIntegration()
    {
        foreach (var smoke in new[] { s_puff, s_column, s_puff with { Albedo = new(0.9f), Thickness = 4 }, s_column with { Albedo = new(0.1f), Thickness = 30 } })
        {
            var clouds = Clouds([smoke]);
            var shades = Shades(clouds, s_light.Direction);
            SmokeShade[][] exactShades = [SmokeVolume.Shade(clouds, 0, s_light.Direction, 72, 4)];
            var (sum, worst, count) = (0d, 0f, 0);
            for (var x = -0.4f; x <= 0.4f; x += 0.0123f)
            for (var z = -0.5f; z <= 0.5f; z += 0.0123f)
            {
                var direction = Vector3.Normalize(new(x, 1, z));
                var (exact, exactThrough) = SmokeVolume.Integrate(clouds, exactShades, s_light, direction, 1e30f, fine: 16);
                if (exactThrough > 0.99f)
                    continue;
                var (radiance, through) = Mean(clouds, shades, direction);
                var error = 255 * (GpuDevice.EncodeSceneColor(radiance + new Vector3(0.3f * through), 1) -
                    GpuDevice.EncodeSceneColor(exact + new Vector3(0.3f * exactThrough), 1)).Length();
                (sum, worst, count) = (sum + error, MathF.Max(worst, error), count + 1);
            }
            Console.WriteLine($"SMOKE steps of a {smoke.Shape}: {count} rays, mean {sum / count:F2}, worst {worst:F1} of 255");
            Assert.IsGreaterThan(200, count);
            Assert.IsLessThan(2, sum / count);
            Assert.IsLessThan(20f, worst);
        }
    }

    [TestMethod]
    public void SceneOutputSmokeKeepsTheLargestInTheImage()
    {
        Assert.AreEqual(272, Unsafe.SizeOf<SmokeConstants>());
        var many = Enumerable.Range(0, 100).Select(index => s_puff with { Position = new(0, 20 + index * 7 % 100, 0), Seed = (uint)index }).ToArray();
        var clouds = Clouds(many);
        Assert.HasCount(RenderSmokes.Maximum, clouds);
        var kept = clouds.Select(cloud => cloud.NoiseOffset).ToHashSet();
        Assert.IsTrue(many.OrderBy(smoke => smoke.Position.Y).Take(20).All(smoke => kept.Contains(SmokeVolume.Prepare(smoke).NoiseOffset)), "The smallest ones go first.");
        Assert.AreEqual((24f, 16f, 8f), (Clouds([s_puff])[0].Cells, Clouds([s_puff with { Position = new(0, 60, 0) }])[0].Cells, Clouds([s_puff with { Position = new(0, 200, 0) }])[0].Cells));

        Assert.HasCount(0, Clouds([s_puff with { Position = new(0, -12, 0) }, s_puff with { Position = new(40, 5, 0) }]));
        Assert.HasCount(1, Clouds([s_puff with { Position = new(0, -1, 0) }]));
        Assert.AreEqual(0, new RenderSmokes([s_puff with { AgeSeconds = 0 }, s_puff with { AgeSeconds = 10 }, s_puff with { Thickness = 0 },
            s_column with { EmitSeconds = 20 }]).Visible);

        foreach (var wrong in new[]
        {
            s_puff with { Position = new(float.NaN) }, s_puff with { RadiusMeters = 0 }, s_puff with { AgeSeconds = -1 }, s_puff with { LifeSeconds = 0 },
            s_puff with { Shape = (SmokeShape)2 }, s_puff with { Up = new(0, 0, 2) }, s_puff with { RiseMeters = 19 }, s_puff with { Wind = new(300) },
            s_puff with { Albedo = new(1.1f) }, s_puff with { Thickness = float.PositiveInfinity }, s_puff with { Roughness = -1 },
            s_puff with { EmitSeconds = float.NaN }, default,
        })
            Assert.ThrowsExactly<ArgumentException>(() => new RenderSmokes([wrong]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RenderSmokes(new RenderSmoke[RenderSmokes.Capacity + 1]));
    }

    [TestMethod]
    public void SceneOutputSmokeNoiseRepeatsAndUsesItsRange()
    {
        var (low, high, sum) = (1f, 0f, 0d);
        for (uint index = 0; index < 4000; index++)
        {
            var place = SmokeVolume.Chance(index, 5, 6);
            var noise = SmokeVolume.Noise(place);
            Assert.AreEqual(noise, SmokeVolume.Noise(place + new Vector3(1, -2, 3)), 2e-3f);
            (low, high, sum) = (MathF.Min(low, noise), MathF.Max(high, noise), sum + noise / 4000);
        }
        Console.WriteLine($"SMOKE noise from {low:F2} to {high:F2}, mean {sum:F2}");
        Assert.IsLessThan(0.1f, low);
        Assert.IsGreaterThan(0.9f, high);
        Assert.IsTrue(sum is > 0.4 and < 0.7);
    }

    [TestMethod]
    public void SceneOutputPlanAddsOneSmokePassOnlyOnRequest()
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true, Rain: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var without));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Smoke = true }, out var with));
        Assert.IsFalse(without!.Passes.Any(pass => pass.Id == GpuPassPlan.Smoke));
        Assert.HasCount(without.Passes.Length + 1, with!.Passes);
        var rain = with.Passes.Single(pass => pass.Id == GpuPassPlan.Rain);
        var smoke = with.Passes[with.Passes.IndexOf(rain) - 1];
        Assert.AreEqual(GpuPassPlan.Smoke, smoke.Id);
        Assert.HasCount(3, smoke.Inputs);
        Assert.IsTrue(smoke.Inputs.All(input => input.State == RenderResourceState.ShaderRead));
        Assert.AreEqual(RenderLoadAction.Load, smoke.Outputs.Single().Load);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Smoke = true, Rain = false, SceneColor = false }, out _));
    }

    // Four neighbours share out the places in a step, and the image shows their mean.
    private static (Vector3 Radiance, float Through) Mean(SmokeConstants[] clouds, SmokeShade[][] shades, Vector3 direction)
    {
        var (radiance, through) = (Vector3.Zero, 0f);
        for (var shift = 0.125f; shift < 1; shift += 0.25f)
        {
            var (part, passed) = SmokeVolume.Integrate(clouds, shades, s_light, direction, 1e30f, shift);
            (radiance, through) = (radiance + part / 4, through + passed / 4);
        }
        return (radiance, through);
    }

    [TestMethod]
    public void SceneOutputSmokeOfFewRaysLooksLikeOneRayForEachPixel()
    {
        // In front of a bright wall and partly through it.
        const int width = 1080, height = 720, stride = 3;
        var light = s_light;
        foreach (var distance in new[] { 3f, 4 })
        {
            SmokeConstants[] clouds = [SmokeVolume.Prepare(new RenderSmoke(new(-0.4f, 0.1f, -distance), 0.8f, 3, 10, 5))];
            var shades = Shades(clouds, light.Direction);
            var image = Image(clouds, light, width, height, Ray, Wall);
            var errors = new List<float>();
            for (var y = 0; y < height; y += stride)
            for (var x = 0; x < width; x += stride)
            {
                var direction = Ray(x + 0.5f, y + 0.5f);
                var (radiance, through) = SmokeVolume.Integrate(clouds, shades, light, direction, Wall(x, y, direction), fine: 2);
                if (through == 1)
                    continue;
                var (fewer, passed) = image[y * width + x];
                var behind = new Vector3(Wall(x, y, direction) < 100 ? 0.75f : 0);
                var error = Vector3.Abs(255 * (GpuDevice.EncodeSceneColor(radiance + through * behind, 1) - GpuDevice.EncodeSceneColor(fewer + passed * behind, 1)));
                errors.Add(MathF.Max(error.X, MathF.Max(error.Y, error.Z)));
            }
            errors.Sort();
            Console.WriteLine($"SMOKE few rays at {distance} m: {errors.Count} pixels, mean {errors.Average():F2}, 99 % below {errors[errors.Count * 99 / 100]:F1}, worst {errors[^1]:F1} of 255");
            Assert.IsGreaterThan(1000, errors.Count);
            Assert.IsLessThan(2f, errors.Average());
            Assert.IsLessThan(12f, errors[errors.Count * 99 / 100]);
        }

        static Vector3 Ray(float x, float y) =>
            Vector3.Normalize(new((x / width * 2 - 1) * 0.5463f * width / height, (1 - y / height * 2) * 0.5463f, -1));

        static float Wall(int x, int y, Vector3 direction) => Ray(x + 0.5f, y + 0.5f) is var own && MathF.Abs(own.X / own.Z) < 0.4f && MathF.Abs(own.Y / own.Z) < 0.25f
            ? 4 / -direction.Z : 1e30f;
    }

    /// <summary>The image of Smoke.hlsl: one ray for each block of four pixels, and an own ray where the blocks around end somewhere else.</summary>
    /// <param name="ray">Direction through a place in pixels.</param>
    /// <param name="limit">Distance to the scene at a pixel along a direction.</param>
    internal static (Vector3 Radiance, float Through)[] Image(SmokeConstants[] clouds, SmokeLight light, int width, int height,
        Func<float, float, Vector3> ray, Func<int, int, Vector3, float> limit)
    {
        ReadOnlySpan<float> order = [0.125f, 0.625f, 0.875f, 0.375f];
        var shades = Shades(clouds, light.Direction);
        var (columns, rows) = ((width + 1) / 2, (height + 1) / 2);
        var traced = new (Vector4 Light, float First, float Whole, float Before)[columns * rows];
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < columns; x++)
        {
            var direction = ray(2 * x + 1, 2 * y + 1);
            var (near, far) = (float.MaxValue, 0f);
            for (var corner = 0; corner < 4; corner++)
            {
                var end = limit(Math.Min(2 * x + (corner & 1), width - 1), Math.Min(2 * y + (corner >> 1), height - 1), direction);
                (near, far) = (MathF.Min(near, end), MathF.Max(far, end));
            }
            var chosen = ((x + y) & 1) != 0 ? far : near;
            var (first, last) = (float.MaxValue, 0f);
            foreach (ref readonly var cloud in clouds.AsSpan())
                if (SmokeVolume.Cross(cloud, Vector3.Zero, direction, float.MaxValue) is var (from, to) && to > from)
                    (first, last) = (MathF.Min(first, from), MathF.Max(last, to));
            if (last <= first)
            {
                traced[y * columns + x].Light = Vector4.UnitW;
                continue;
            }
            var (radiance, through) = SmokeVolume.Integrate(clouds, shades, light, direction, chosen, order[(x & 1) + 2 * (y & 1)]);
            traced[y * columns + x] = (new(radiance, through), first, last - first, Math.Clamp(chosen - first, 0, last - first));
        }
        var result = new (Vector3, float)[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var direction = ray(x + 0.5f, y + 0.5f);
            var end = limit(x, y, direction);
            var (left, top) = ((int)MathF.Floor(x / 2f - 0.25f), (int)MathF.Floor(y / 2f - 0.25f));
            var (right, down) = (x / 2f - 0.25f - left, y / 2f - 0.25f - top);
            var (sum, weights, covered) = (Vector4.Zero, 0f, 0f);
            for (var side = 0; side < 4; side++)
            {
                var block = traced[Math.Clamp(top + (side >> 1), 0, rows - 1) * columns + Math.Clamp(left + (side & 1), 0, columns - 1)];
                covered += block.Whole;
                if (MathF.Abs(Math.Clamp(end - block.First, 0, block.Whole) - block.Before) > 0.05f * block.Whole)
                    continue;
                var weight = ((side & 1) == 0 ? 1 - right : right) * ((side >> 1) == 0 ? 1 - down : down);
                (sum, weights) = (sum + weight * block.Light, weights + weight);
            }
            result[y * width + x] = covered == 0 ? (Vector3.Zero, 1)
                : weights < 0.3f ? SmokeVolume.Integrate(clouds, shades, light, direction, end, order[(x & 1) + 2 * (y & 1)])
                : (new Vector3(sum.X, sum.Y, sum.Z) / weights, sum.W / weights);
        }
        return result;
    }

    internal static SmokeShade[][] Shades(SmokeConstants[] clouds, Vector3 sun) =>
        [.. Enumerable.Range(0, clouds.Length).Select(index => SmokeVolume.Shade(clouds, index, sun))];

    private static string Bits(SmokeConstants cloud) =>
        Convert.ToHexString(MemoryMarshal.AsBytes(new ReadOnlySpan<SmokeConstants>(in cloud)));

    private static SmokeConstants[] Clouds(RenderSmoke[] smokes)
    {
        var result = new SmokeConstants[RenderSmokes.Maximum];
        return result[..SmokeVolume.Prepare(new(smokes), Vector3.UnitY, 1, result)];
    }

    // The same extinction everywhere inside, and nothing outside.
    private static SmokeConstants Ball(Vector3 middle, float radius, float extinction)
    {
        var ball = new SmokeConstants { Cells = SmokeVolume.LightCells, Extinction = extinction, Albedo = new(0.8f), Up = Vector3.UnitZ, InverseSoftness = 1e9f, NoiseScale = 1 / (2 * radius) };
        ball.Balls[0] = new(middle, radius);
        ball.Strengths[0] = 1;
        for (var index = 1; index < SmokeVolume.Balls; index++)
            ball.Balls[index] = new(middle, 1);
        SmokeVolume.Enclose(ref ball);
        return ball;
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpSceneOutputSmokeMatchesTheReference()
    {
        const int width = 192, height = 128;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene() with { Sunlight = new(Vector3.Normalize(new(-0.5f, 0.7f, 0.5f)), new(0.9f), new(0.3f)) };
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        var plain = Render(null);
        AssertPass(false);
        RenderSmoke puff = new(new(-0.4f, 0.1f, -3), 0.8f, 3, 10, 5);
        AssertSameImage(plain, Render(new([puff with { AgeSeconds = 0 }, puff with { Position = new(0, 0, 9) }])));
        AssertPass(false);

        // In front of the wall, through it, around the camera, beyond the far plane, and two that share their space.
        var puffImage = Compare("puff", puff);
        AssertSameImage(puffImage, Render(new([puff])));
        Compare("column", new RenderSmoke(new(0.3f, -0.9f, -3), 0.4f, 20, 5, 2) { Shape = SmokeShape.Column, RiseMeters = 1.8f, Albedo = new(0.9f, 0.5f, 0.3f) });
        Compare("through the wall", puff with { Position = new(-0.4f, 0.1f, -4), RadiusMeters = 1.5f });
        Compare("around the camera", puff with { Position = new(0.1f, -0.1f, -0.2f), RadiusMeters = 3, Thickness = 5 });
        Compare("behind the far plane", puff with { Position = new(60, 40, -400), RadiusMeters = 120 });
        RenderSmoke dark = puff with { Position = new(0.1f, 0.2f, -3.3f), Seed = 11, Albedo = new(0.15f) };
        AssertSameImage(Compare("two", puff, dark), Render(new([dark, puff])));
        Compare("far away", puff with { Position = new(-8, 4, -60), RadiusMeters = 4 });
        var open = scene;
        scene = open with { Fog = new(new(0.5f, 0.6f, 0.7f), 1, 5, 0.8f) };
        var clear = plain;
        plain = Render(null);
        Compare("fog", puff);
        scene = open with { Sunlight = new(Vector3.UnitZ, new(0.9f), new(0.1f)) { EyeRangeMeters = 4 } };
        plain = Render(null);
        Compare("head lamp", puff);
        (scene, plain) = (open, clear);
        AssertPass(true);
        AssertSameImage(plain, Render(null));
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(6, submitted.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderSmokes? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Smokes = value }));

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.Smoke, out _));
        }

        OffscreenFrame Compare(string name, params RenderSmoke[] list)
        {
            var image = Render(new(list));
            var clouds = new SmokeConstants[RenderSmokes.Maximum];
            clouds = clouds[..SmokeVolume.Prepare(new(list), -Vector3.UnitZ, 2, clouds)];
            Assert.HasCount(list.Length, clouds);
            var sun = scene.Sunlight!.Value;
            var light = new SmokeLight(sun.Direction, sun.Direct, sun.Ambient, sun.EyeRangeMeters, -Vector3.UnitZ, scene.Fog);
            var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
            var reference = SceneOutputSmokeTests.Image(clouds, light, width, height,
                (x, y) => Vector3.Normalize(new((x / width * 2 - 1) * tangent * width / height, (1 - y / height * 2) * tangent, -1)),
                (x, y, direction) => plain.DepthAt(x, y) is var depth && depth < 1
                    ? scene.NearPlane * scene.FarPlane / (scene.FarPlane - depth * (scene.FarPlane - scene.NearPlane)) / -direction.Z : 1e30f);
            var errors = new List<float>();
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.AreEqual(plain.DepthAt(x, y), image.DepthAt(x, y));
                Assert.AreEqual(plain.ColorAt(x, y)[3], image.ColorAt(x, y)[3]);
                var (radiance, through) = reference[y * width + x];
                if (through == 1)
                    continue;
                var behind = plain.ColorAt(x, y);
                var expected = 255 * GpuDevice.EncodeSceneColor(radiance + through * new Vector3(Linear(behind[0]), Linear(behind[1]), Linear(behind[2])), 1);
                var actual = image.ColorAt(x, y);
                errors.Add(MathF.Max(MathF.Abs(expected.X - actual[0]), MathF.Max(MathF.Abs(expected.Y - actual[1]), MathF.Abs(expected.Z - actual[2]))));
            }
            errors.Sort();
            Console.WriteLine($"SMOKE {name}: {errors.Count} pixels, mean {errors.Average():F2}, 99 % below {errors[errors.Count * 99 / 100]:F1}, worst {errors[^1]:F1} of 255");
            Assert.IsGreaterThan(200, errors.Count, name);
            // The reference has one ray for four pixels too. SceneOutputSmokeOfFewRaysLooksLikeOneRayForEachPixel checks that step.
            Assert.IsLessThan(1f, errors.Average(), name);
            Assert.IsLessThan(4f, errors[errors.Count * 99 / 100], name);
            return image;
        }

        static float Linear(byte value)
        {
            var encoded = value / 255f;
            var color = encoded <= 0.04045f ? encoded / 12.92f : MathF.Pow((encoded + 0.055f) / 1.055f, 2.4f);
            // The curve of the output starts at 0.8, and gray stays gray.
            return color <= 0.8f ? color : 0.8f - 0.2f + 0.04f / MathF.Max(1 - color, 1e-3f);
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputSmokeRisesInFrontOfTheClouds()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: .1f) with { Sky = LayeredForegroundSky(run.NaturalSky(rise: .1f)) };
        var without = await run.Draw(camera);
        var smoke = new RenderSmoke(6 * camera.Forward - camera.Up, 1, 20, 6, 3) { Shape = SmokeShape.Column, Up = camera.Up, RiseMeters = 4 };
        var with = await run.Draw(camera with { Smokes = new([smoke]) });
        // A new size needs new targets, and the noise stays.
        await run.Resize(500, 300);
        var small = await run.Draw(camera with { Smokes = new([smoke]) });
        await run.Resize(640, 360);
        var again = await run.Draw(camera with { Smokes = new([smoke]) });
        // Shadow maps of the ground change their state for the light grid and back.
        var above = Vector3.Normalize(new((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z));
        var sun = Vector3.Normalize(.45f * above + Vector3.Normalize(camera.Forward - above * Vector3.Dot(camera.Forward, above)));
        var shaded = camera with
        {
            TerrainShadows = true, Sunlight = new(sun, new(1.5f), new(.1f)), Smokes = new([smoke]),
            Sky = LayeredForegroundSky(run.NaturalSky(rise: .1f) with { SunDirection = sun }),
        };
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, (await run.Draw(shaded)).Snapshot.OpticalStatus);
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, (await run.Draw(shaded)).Snapshot.OpticalStatus);
        SaveVolumeSeamEvidence(without.Pixels, with.Pixels, "smoke");
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, with.Snapshot.OpticalStatus);
        Assert.AreNotEqual(with.Pixels.Width, small.Pixels.Width);
        AssertSameImage(with.Pixels, again.Pixels);
        var changed = 0;
        for (var y = 0; y < without.Pixels.Height; y++)
        for (var x = 0; x < without.Pixels.Width; x++)
        {
            Assert.AreEqual(without.Pixels.DepthAt(x, y), with.Pixels.DepthAt(x, y));
            if (Changed(without.Pixels, with.Pixels, x, y)) changed++;
        }
        Assert.IsGreaterThan(without.Pixels.Width * without.Pixels.Height / 50, changed);
    }
}

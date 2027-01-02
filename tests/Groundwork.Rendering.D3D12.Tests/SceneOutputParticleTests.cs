using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputParticleTests
{
    private static readonly RenderParticleBurst s_chips = new(RenderParticleKind.Chip, 1000, new(0, 0, 5), Vector3.UnitZ, 7)
    {
        SpreadCosine = 0, Speed = new(1, 6), LifeSeconds = new(.5f, 2), EmissionSeconds = .5f, Gravity = new(0, 0, -9.81f), SizeMeters = new(.05f), Bounce = .4f, Friction = .3f,
    };

    [TestMethod]
    public void SceneOutputParticlePoolRefusesTheLastPartsAndReusesPlaces()
    {
        var pool = new RenderParticlePool();
        Assert.IsNull(pool.Capture(default));
        Assert.AreEqual(1000, pool.Emit(s_chips));
        Assert.AreEqual(RenderParticlePool.Capacity - 1024, pool.FreeParts);
        Assert.AreEqual(60_000, pool.Emit(s_chips with { Count = 60_000, LifeSeconds = new(10) }));
        // 65,536 places without 16 and 938 blocks of 64.
        Assert.AreEqual(4480, pool.Emit(s_chips with { Count = 5000 }));
        Assert.AreEqual(0, pool.Emit(s_chips));
        Assert.AreEqual(3, pool.BurstCount);
        var full = pool.Capture(default)!;
        Assert.HasCount(RenderParticlePool.Blocks, full.Live.Blocks);
        Assert.HasCount(RenderParticlePool.Blocks, full.Live.Blocks.Select(block => block.PlaceBurst & 0xffff).Distinct());
        Assert.AreEqual(4480, full.Live.Bursts[2].Burst.Count);

        // The first and the third burst end, and a new one takes their places. The captured frame stays as it was.
        Pass(pool, 3);
        Assert.AreEqual(1, pool.BurstCount);
        Assert.AreEqual(1024 + 4480, pool.FreeParts);
        Assert.AreEqual(10, pool.Emit(s_chips with { Count = 10 }));
        var later = pool.Capture(default)!;
        Assert.AreEqual(0u, later.Live.Blocks[^1].PlaceBurst & 0xffff);
        Assert.IsGreaterThan(full.Live.Bursts[2].Serial, later.Live.Bursts[1].Serial);
        Assert.HasCount(RenderParticlePool.Blocks, full.Live.Blocks);
        pool.Clear();
        Assert.AreEqual(RenderParticlePool.Capacity, pool.FreeParts);

        for (var burst = 0; burst < RenderParticlePool.MaximumBursts; burst++)
            Assert.AreEqual(1, pool.Emit(s_chips with { Count = 1 }));
        Assert.AreEqual((0, 0), (pool.FreeParts, pool.Emit(s_chips)));
    }

    [TestMethod]
    public void SceneOutputParticlesAreCheckedAndKeepTheirLayout()
    {
        Assert.AreEqual((8, 32, 144), (Unsafe.SizeOf<ParticleBlock>(), Unsafe.SizeOf<ParticleState>(), Unsafe.SizeOf<ParticleBurstConstants>()));
        var pool = new RenderParticlePool();
        foreach (var wrong in new[]
        {
            s_chips with { Count = 0 }, s_chips with { Count = RenderParticlePool.Capacity + 1 }, s_chips with { Direction = new(0, 0, 2) },
            s_chips with { Position = new(double.NaN, 0, 0) }, s_chips with { Speed = new(2, 1) }, s_chips with { LifeSeconds = new(0, 1) },
            s_chips with { SpreadCosine = 2 }, s_chips with { Drag = -1 }, s_chips with { Wind = new(float.PositiveInfinity) },
            s_chips with { SizeMeters = new(0) }, s_chips with { Color = new(2) }, s_chips with { Opacity = float.NaN }, s_chips with { Kind = (RenderParticleKind)3 }, default,
        })
            Assert.ThrowsExactly<ArgumentException>(() => pool.Emit(wrong));
        Assert.AreEqual(1, pool.Emit(s_chips with { Kind = RenderParticleKind.Spark, Color = new(500), Count = 1 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pool.Advance(double.NaN));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pool.Capture(new(double.PositiveInfinity, 0, 0)));
    }

    [TestMethod]
    public void SceneOutputParticlesMoveTheSameAtEveryFrameRateAndEndInTime()
    {
        ParticleState[] smooth = Run(1), coarse = Run(4), caughtUp = Run(RenderParticlePool.StepsPerFrame);
        CollectionAssert.AreEqual(smooth, coarse);
        CollectionAssert.AreEqual(smooth, caughtUp);

        // Every part lives exactly its own time, and the pool keeps the burst until the last one ends.
        var pool = new RenderParticlePool();
        pool.Emit(s_chips);
        var (born, ended, lifetimes) = (0, 0, 0L);
        for (var step = 0; pool.BurstCount == 1; step++, pool.Advance(RenderParticlePool.StepSeconds))
        {
            var burst = ParticleMotion.Prepare(pool.Capture(default)!.Live.Bursts[0], step, default);
            for (uint index = 0; index < s_chips.Count; index++)
            {
                var (age, life) = ParticleMotion.Time(burst, index);
                Assert.IsTrue(life is >= 30 and <= 120);
                if (age == 1) born++;
                if (age == life) ended++;
                if (ParticleMotion.Lives(age, life, burst.Serial, burst.Serial)) lifetimes++;
            }
        }
        Assert.AreEqual((s_chips.Count, s_chips.Count), (born, ended));
        Assert.AreEqual(s_chips.Count * 74f, lifetimes, s_chips.Count * 2f);

        static ParticleState[] Run(int stepsPerFrame)
        {
            var burst = s_chips with { Turbulence = 2, Drag = 1, Wind = new(3, 0, 0) };
            var constants = ParticleMotion.Prepare(new(burst, 1, 0, 1000, []), 0, default);
            var parts = new ParticleState[200];
            for (var step = stepsPerFrame; step <= 40; step += stepsPerFrame)
                for (uint index = 0; index < parts.Length; index++)
                    parts[index] = ParticleMotion.Advance(parts[index], constants with { Age = step }, index, stepsPerFrame, Floor);
            return parts;
        }
    }

    [TestMethod]
    public void SceneOutputParticlesFallBounceAndRest()
    {
        var thrown = ParticleMotion.Prepare(new(s_chips with { SpreadCosine = 1, Speed = new(4, 4), EmissionSeconds = 0, LifeSeconds = new(20) }, 1, 0, 2000, []), 0, default);
        var part = default(ParticleState);
        var (highest, contacts, falling) = (0f, 0, false);
        for (var step = 1; step < 1000; step++)
        {
            part = ParticleMotion.Advance(part, thrown with { Age = step }, 3, 1, Floor);
            highest = MathF.Max(highest, part.Position.Z);
            if (falling && part.Velocity.Z > 0) contacts++;
            falling = part.Velocity.Z < 0;
            Assert.IsGreaterThanOrEqualTo(0f, part.Position.Z);
        }
        // 5 m and v^2 / 2g.
        Assert.AreEqual(5 + 16 / 19.62f, highest, .05f);
        Assert.IsGreaterThan(2, contacts);
        Assert.AreEqual((1f, Vector3.Zero), (part.Resting, part.Velocity));
        Assert.AreEqual(0, part.Position.Z, 1e-4f);

        // Dust without weight follows the wind and slides along the ground instead of resting on it.
        var dust = ParticleMotion.Prepare(new(new(RenderParticleKind.Dust, 1, new(0, 0, 1), -Vector3.UnitZ, 1)
            { Speed = new(8), Drag = 2, Wind = new(3, 0, 0), LifeSeconds = new(20) }, 1, 0, 2000, []), 0, default);
        part = default;
        for (var step = 1; step < 600; step++)
            part = ParticleMotion.Advance(part, dust with { Age = step }, 0, 1, Floor);
        Assert.AreEqual(0, part.Position.Z, 1e-3f);
        Assert.AreEqual(3, part.Velocity.X, 1e-2f);

        // A part that the card did not see start never appears, also in a place that another burst has used.
        part = new(new(1), 5, Vector3.One, 0);
        Assert.AreEqual(part, ParticleMotion.Advance(part, thrown with { Age = 50 }, 3, 8, Floor));
        Assert.IsFalse(ParticleMotion.Lives(50, 100, part.Owner, thrown.Serial));
    }

    [TestMethod]
    public void SceneOutputParticleEddiesHaveNoSources()
    {
        var random = new Random(631);
        var (worst, sum, fastest) = (0f, 0d, 0f);
        const float step = .01f;
        for (var sample = 0; sample < 20_000; sample++)
        {
            var at = 40 * new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
            var speed = At(at);
            var divergence = (At(at + step * Vector3.UnitX).X - At(at - step * Vector3.UnitX).X + At(at + step * Vector3.UnitY).Y - At(at - step * Vector3.UnitY).Y +
                At(at + step * Vector3.UnitZ).Z - At(at - step * Vector3.UnitZ).Z) / (2 * step);
            worst = MathF.Max(worst, MathF.Abs(divergence));
            fastest = MathF.Max(fastest, speed.Length());
            sum += speed.LengthSquared();
        }
        Console.WriteLine($"PARTICLE eddies: divergence {worst:F4}, mean speed {Math.Sqrt(sum / 20_000):F2}, fastest {fastest:F2}");
        Assert.IsLessThan(.002f, worst);
        Assert.AreEqual(.7, Math.Sqrt(sum / 20_000), .1);
        Assert.IsLessThan(2f, fastest);

        static Vector3 At(Vector3 place) => ParticleMotion.Eddies(place, 3, 9);
    }

    [TestMethod]
    public void SceneOutputParticleGroupsGrowWithTheDistance()
    {
        var before = ParticleMotion.Group(.01f);
        Assert.AreEqual(15u, before);
        for (var depth = .02f; depth < 2000; depth *= 1.01f)
        {
            var group = ParticleMotion.Group(depth);
            Assert.IsTrue(group == before || group == before - 1, $"{depth}");
            before = group;
        }
        Assert.AreEqual(0u, before);
        Assert.AreEqual((14u, 13u, 13u, 12u), (ParticleMotion.Group(.75f), ParticleMotion.Group(1), ParticleMotion.Group(1.49f), ParticleMotion.Group(1.5f)));
    }

    [TestMethod]
    public void SceneOutputPlanAddsOneParticlePassOnlyOnRequest()
    {
        var shape = new GpuPassShape(163, 97, 4096, Scene: true, Sky: true, Props: true, FollowOn: false,
            ShadowPassKind.Cached, ShadowPassKind.Draw, Readback: true, Present: true, SkyAfterOpaque: true, SceneColor: true, Rain: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var without));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape with { Particles = true }, out var with));
        Assert.IsFalse(without!.Passes.Any(pass => pass.Id == GpuPassPlan.Particles));
        Assert.HasCount(without.Passes.Length + 1, with!.Passes);
        var particles = with.Passes[with.Passes.IndexOf(with.Passes.Single(pass => pass.Id == GpuPassPlan.Rain)) - 1];
        Assert.AreEqual(GpuPassPlan.Particles, particles.Id);
        Assert.AreEqual(RenderResourceState.ShaderRead, particles.Inputs.Single().State);
        Assert.AreEqual(RenderLoadAction.Load, particles.Outputs.Single().Load);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Particles = true, Rain = false, SceneColor = false }, out _));
    }

    [TestMethod]
    public void SceneOutputParticleHostWorkIsSmall()
    {
        // As many bursts as the pool holds, and time moves on by one step in every frame.
        var pool = new RenderParticlePool();
        for (var burst = 0; burst < RenderParticlePool.MaximumBursts; burst++)
            pool.Emit(s_chips with { Count = 256, LifeSeconds = new(60) });
        var constants = new ParticleBurstConstants[RenderParticlePool.MaximumBursts];
        pool.Capture(default);
        var best = double.PositiveInfinity;
        for (var round = 0; round < 50; round++)
        {
            var started = Stopwatch.GetTimestamp();
            pool.Advance(RenderParticlePool.StepSeconds);
            var frame = pool.Capture(new(1, 2, 3))!;
            for (var index = 0; index < constants.Length; index++)
                constants[index] = ParticleMotion.Prepare(frame.Live.Bursts[index], frame.Step, default);
            best = Math.Min(best, Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        }
        Console.WriteLine($"PARTICLE host work for a full pool: {best:F1} us");
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var round = 0; round < 100; round++)
            pool.Capture(default);
        Assert.IsLessThanOrEqualTo(100 * 96, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void SceneOutputParticlesStartAfterALongWait()
    {
        var pool = new RenderParticlePool();
        pool.Emit(s_chips with { EmissionSeconds = 0 });
        pool.Advance(.7);
        pool.Advance(.7);
        var frame = pool.Capture(default)!;
        Assert.AreEqual((RenderParticlePool.StepsPerFrame, 0f), (frame.Step, frame.AheadSeconds));
        var burst = ParticleMotion.Prepare(frame.Live.Bursts[0], frame.Step, default);
        for (uint index = 0; index < s_chips.Count; index++)
            Assert.AreEqual(burst.Serial, ParticleMotion.Advance(default, burst, index, ParticleMotion.MostSteps, Floor).Owner);
        // One captured frame that is never drawn loses nothing either.
        pool.Advance(.7);
        frame = pool.Capture(default)!;
        burst = ParticleMotion.Prepare(frame.Live.Bursts[0], frame.Step, default);
        Assert.AreEqual(burst.Serial, ParticleMotion.Advance(default, burst, 0, ParticleMotion.MostSteps, Floor).Owner);
    }

    [TestMethod]
    public void SceneOutputParticlesEndInOpenWater()
    {
        var chip = ParticleMotion.Prepare(new(s_chips with { Direction = -Vector3.UnitZ, SpreadCosine = 1, EmissionSeconds = 0, LifeSeconds = new(20) }, 1, 0, 2000, []), 0, default);
        foreach (var (kind, ends) in new[] { (RenderParticleKind.Chip, true), (RenderParticleKind.Spark, true), (RenderParticleKind.Dust, false) })
        {
            var burst = chip with { KindCount = (uint)kind | 1 << 8 };
            var part = default(ParticleState);
            for (var step = 1; step < 200; step++)
                part = ParticleMotion.Advance(part, burst with { Age = step }, 0, 1, place => new(new(place.X, place.Y, 0), Vector3.UnitZ, Water: true));
            Assert.AreEqual(ends ? 0u : 1u, part.Owner);
        }

        // 100 m north of the middle of a lake, 5 m above it and 25 m above the sea.
        var sea = new RenderWater(8000, new(100, 0, Math.Sqrt(8025d * 8025 - 100 * 100)), 0, 0, new(1), default, default, default);
        Assert.AreEqual(25, ParticleMotion.OpenWater(sea).Altitude, 1e-3f);
        RenderLake lake = new(new(0, 0, 1), 20, 90);
        Assert.AreEqual(5, ParticleMotion.OpenWater(sea with { Lakes = new([lake]) }).Altitude, 1e-3f);
        Assert.AreEqual(25, ParticleMotion.OpenWater(sea with { Lakes = new([lake with { RadiusMeters = 20 }]) }).Altitude, 1e-3f);
        Assert.AreEqual(0, ParticleMotion.OpenWater(sea with { Lakes = new([lake with { Ice = .5f }]) }).InverseDiameter);
        Assert.AreEqual(0, ParticleMotion.OpenWater(null).InverseDiameter);
    }

    /// <summary>Time with an image for every step.</summary>
    internal static void Pass(RenderParticlePool pool, int seconds)
    {
        for (var step = 0; step < seconds * RenderParticlePool.StepsPerSecond; step++)
        {
            pool.Advance(RenderParticlePool.StepSeconds);
            pool.Capture(default);
        }
    }

    private static ParticleSurface? Floor(Vector3 place) => new(new(place.X, place.Y, 0), Vector3.UnitZ);
}

public sealed partial class PresentationSmokeTests
{
    private static readonly RenderParticleBurst s_dust = new(RenderParticleKind.Dust, 300, new(1000.25, -2000.5, 297), Vector3.UnitX, 11)
    {
        RadiusMeters = .4f, SpreadCosine = -1, Speed = new(0, .5f), LifeSeconds = new(2, 4), SizeMeters = new(.1f, .4f), Color = new(.6f, .5f, .4f), Opacity = .4f, Drag = 2, Turbulence = .3f,
    };

    [TestMethod]
    public void WarpSceneOutputParticlesMatchTheReference()
    {
        const int width = 192, height = 128;
        var diagnostics = new ResourceDiagnostics();
        var scene = SceneOutputScene();
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false), diagnostics);
        ulong sequence = 0;
        // The camera looks along -Z from far away in the frame of the pool, and the wall is 4 m ahead.
        var eye = new PropPoint(1000, -2000, 300);
        var plain = Render(null);
        AssertPass(false);

        var pool = new RenderParticlePool();
        // Chips hit the wall and bounce, sparks cross the image, and dust starts little by little.
        pool.Emit(new(RenderParticleKind.Chip, 400, new(1000, -2000, 299), -Vector3.UnitZ, 5)
        {
            SpreadCosine = .9f, Speed = new(3, 8), LifeSeconds = new(1, 2), Gravity = new(0, -9.81f, 0), SizeMeters = new(.04f), Bounce = .5f, Friction = .2f, EmissionSeconds = .1f,
        });
        pool.Emit(new(RenderParticleKind.Spark, 100, new(999, -2000, 298), Vector3.UnitX, 6)
            { SpreadCosine = .8f, Speed = new(2, 9), LifeSeconds = new(.3f, 1), SizeMeters = new(.02f), Color = new(20, 8, 2), Drag = .5f });
        pool.Emit(s_dust with { EmissionSeconds = .3f });
        var expected = new ParticleState[RenderParticlePool.Capacity];
        var anchor = eye;
        gpu.PrepareParticlesForTests();
        var last = 0L;
        var bounced = 0;
        for (var frame = 1; frame <= 45; frame++)
        {
            pool.Advance(frame % 3 == 0 ? 0 : RenderParticlePool.StepSeconds * (1 + frame % 2));
            // The image stays while eye and scene move together, also across a new anchor.
            var particles = pool.Capture(eye)!;
            var image = Render(particles);
            var steps = (int)(particles.Step - last);
            last = particles.Step;
            var (parts, drawn, used) = gpu.ReadParticlesForTests();
            Assert.AreEqual(anchor, used);
            // The blocks without a burst keep what the first frame cleared.
            if (frame == 1) Assert.AreEqual(default, parts[^1]);
            var order = new List<(uint Group, Vector3 Place)>();
            foreach (var block in particles.Live.Blocks)
            {
                var burst = ParticleMotion.Prepare(particles.Live.Bursts[block.PlaceBurst >> 16], particles.Step, anchor);
                for (var index = block.First; index < Math.Min(block.First + 64, burst.KindCount >> 8); index++)
                {
                    var place = (block.PlaceBurst & 0xffff) * 64 + index - block.First;
                    var before = expected[place];
                    var next = ParticleMotion.Advance(before, burst, index, steps, Look);
                    if (before.Velocity.Z < 0 && next.Velocity.Z > 0) bounced++;
                    var (age, life) = ParticleMotion.Time(burst, index);
                    var found = parts[place];
                    Assert.AreEqual(next.Owner, found.Owner, $"Frame {frame}, part {place}");
                    if (ParticleMotion.Lives(age, life, next.Owner, burst.Serial))
                    {
                        Assert.AreEqual(next.Resting, found.Resting);
                        Assert.IsLessThan(2e-3f, (next.Position - found.Position).Length(), $"Frame {frame}, part {place}: {next} and {found}");
                        var seen = found.Position + found.Velocity * particles.AheadSeconds;
                        if (Inside(seen, MathF.Max(burst.Size.X, burst.Size.Y) + .02f * found.Velocity.Length()))
                            order.Add((ParticleMotion.Group(-seen.Z), seen));
                    }
                    // Errors of a few bits must not grow over the run.
                    expected[place] = found;
                }
            }
            var sorted = order.Select((part, index) => (part, index)).OrderBy(item => item.part.Group).ThenBy(item => item.index).Select(item => item.part.Place).ToArray();
            Assert.HasCount(sorted.Length, drawn, $"Frame {frame}");
            for (var index = 0; index < sorted.Length; index++)
                Assert.IsLessThan(1e-4f, (sorted[index] - drawn[index]).Length(), $"Frame {frame}, place {index}");
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.AreEqual(plain.DepthAt(x, y), image.DepthAt(x, y));
                Assert.AreEqual(plain.ColorAt(x, y)[3], image.ColorAt(x, y)[3]);
            }
            if (frame == 20) Assert.IsGreaterThan(width * height / 50, ParticlePixels(plain, image));
        }
        Assert.IsGreaterThan(50, bounced, "Chips must reach the wall.");
        AssertPass(true);

        // Without time nothing moves. Without a part the frame is the plain one again.
        AssertSameImage(Render(pool.Capture(eye)), Render(pool.Capture(eye)));
        pool.Clear();
        AssertSameImage(plain, Render(pool.Capture(eye)));
        AssertPass(false);
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(3, submitted.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        CloseFilteringDevice(gpu);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.SceneColor).Live);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        OffscreenFrame Render(RenderParticles? value) =>
            GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, scene with { Particles = value }));

        void AssertPass(bool present)
        {
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.AreEqual(present, snapshot.TryGetPass(GpuPassPlan.Particles, out _));
        }

        bool Inside(Vector3 place, float margin)
        {
            var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
            return -place.Z > .05f && MathF.Abs(place.X / tangent * height / width) < -place.Z + margin / (tangent * width / height) &&
                MathF.Abs(place.Y / tangent) < -place.Z + margin / tangent;
        }

        // FindSurface for a wall that faces the camera and an image that ends beside it.
        ParticleSurface? Look(Vector3 place)
        {
            var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
            var (x, y) = (place.X / -place.Z / tangent * height / width, place.Y / -place.Z / tangent);
            if (!(-place.Z > .05f) || MathF.Abs(x) >= 1 || MathF.Abs(y) >= 1)
                return null;
            var depth = plain.DepthAt(Math.Clamp((int)((x * .5f + .5f) * width), 1, width - 2), Math.Clamp((int)((.5f - y * .5f) * height), 1, height - 2));
            return depth == 1 ? null : new(new(place.X, place.Y, -4), Vector3.UnitZ);
        }
    }

    [TestMethod]
    public void WarpSceneOutputParticlesKeepTheirPlaceAndTakeTheLight()
    {
        const int width = 192, height = 128;
        using var gpu = SceneOutputDevice(new(1, SmoothEdges: false));
        ulong sequence = 0;
        var scene = SceneOutputScene();
        var pool = new RenderParticlePool();
        pool.Emit(s_dust);
        var near = new PropPoint(1000, -2000, 300);
        gpu.PrepareParticlesForTests();
        var dark = Render(scene with { Sunlight = null });
        pool.Advance(.1);
        var first = Render(scene with { Particles = pool.Capture(near) });
        // The camera leaves and comes back. Both ways take a new anchor, and the dust is where it was up to the rounding of a position.
        Render(scene with { Particles = pool.Capture(near with { X = 1200.5 }) });
        Assert.AreEqual(new(1200, -2000, 300), gpu.ReadParticlesForTests().Anchor);
        var back = Render(scene with { Particles = pool.Capture(near) });
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        for (var channel = 0; channel < 4; channel++)
            Assert.IsLessThanOrEqualTo(2, Math.Abs(first.ColorAt(x, y)[channel] - back.ColorAt(x, y)[channel]), $"Pixel {x},{y}, channel {channel}");

        // Light follows the sun, the sky and the head lamp.
        var plain = Render(scene);
        var bright = Light(scene with { Sunlight = new(Vector3.UnitY, new(2), new(.2f)) });
        var sky = Light(scene with { Sunlight = new(Vector3.UnitY, Vector3.Zero, new(.2f)) });
        var lamp = Light(scene with { Sunlight = new(Vector3.UnitZ, new(2), new(.2f)) { EyeRangeMeters = 30 } });
        Console.WriteLine($"PARTICLE light: sun {bright}, sky {sky}, lamp {lamp}");
        Assert.IsGreaterThan(0, sky);
        // The output is encoded, so the sums grow less than the light.
        Assert.IsGreaterThan(sky * 3 / 2, bright);
        Assert.IsGreaterThan(sky * 3 / 2, lamp);
        Assert.IsGreaterThan(0, ParticlePixels(plain, first));
        Assert.IsNotNull(dark);
        CloseFilteringDevice(gpu);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary!.Warnings);

        // A new device does not know the dust. It shows nothing of it, and a new burst as always.
        // WARP shares one device per process, so the first one must be closed for the check of live objects.
        using (var other = SceneOutputDevice(new(1, SmoothEdges: false)))
        {
            SceneOutputParticleTests.Pass(pool, 1);
            other.PrepareParticlesForTests();
            GpuDevice.RenderOffscreen(other, width, height, new(1, Vector4.UnitW, scene with { Particles = pool.Capture(near) }));
            Assert.IsEmpty(other.ReadParticlesForTests().Drawn);
            pool.Emit(s_dust);
            pool.Advance(.05);
            GpuDevice.RenderOffscreen(other, width, height, new(2, Vector4.UnitW, scene with { Particles = pool.Capture(near) }));
            Assert.HasCount(s_dust.Count, other.ReadParticlesForTests().Drawn);
            CloseFilteringDevice(other);
        }

        OffscreenFrame Render(RenderScene value) => GpuDevice.RenderOffscreen(gpu, width, height, new(++sequence, Vector4.UnitW, value));

        // Dust alone in front of the black background beside the wall.
        long Light(RenderScene value)
        {
            var image = Render(value with { Particles = pool.Capture(near with { X = near.X + 2 }) });
            var sum = 0L;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (image.DepthAt(x, y) == 1) sum += image.ColorAt(x, y)[1];
            return sum;
        }
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputParticlesRestOnTheGroundInShade()
    {
        await using var run = await StartGroundFogRun(PlainSceneOutput);
        await run.Resize(640, 360);
        var camera = run.NaturalCamera(rise: -.5f) with { TerrainShadows = true };
        var eye = new PropPoint(camera.Position.X, camera.Position.Y, camera.Position.Z);
        var above = Vector3.Normalize(new((float)eye.X, (float)eye.Y, (float)eye.Z));
        // Clouds need the sun of the scene, and a high sun takes the separate sunlit sky instead of this route.
        var level = Vector3.Normalize(camera.Forward - above * Vector3.Dot(camera.Forward, above));
        var sun = Vector3.Normalize(.45f * above + level);
        camera = camera with { Sunlight = new(sun, new(1.5f), new(.1f)), Sky = LayeredForegroundSky(run.NaturalSky(rise: -.5f) with { SunDirection = sun }) };
        var ahead = 3 * camera.Forward;
        var pool = new RenderParticlePool();
        pool.Emit(new(RenderParticleKind.Chip, 2000, new(eye.X + ahead.X, eye.Y + ahead.Y, eye.Z + ahead.Z), above, 3)
            { RadiusMeters = 1, SpreadCosine = 0, Speed = new(0, 1), LifeSeconds = new(30), Gravity = -9.81f * above, SizeMeters = new(.1f), Friction = .5f, Bounce = .2f });
        await run.AwaitIdle();
        run.Gpu.PrepareParticlesForTests();
        var without = await run.Draw(camera);
        var with = without;
        for (var frame = 0; frame < 40; frame++)
        {
            pool.Advance(4 * RenderParticlePool.StepSeconds);
            with = await run.Draw(camera with { Particles = pool.Capture(eye) });
        }
        await run.AwaitIdle();
        SaveVolumeSeamEvidence(without.Pixels, with.Pixels, "particles");
        foreach (var frame in new[] { without, with })
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, frame.Snapshot.OpticalStatus, $"Refused: {frame.Snapshot.VolumeOpticalReason}.");
        var resting = run.Gpu.ReadParticlesForTests().Parts.Count(part => part.Resting == 1);
        Console.WriteLine($"PARTICLE chips at rest: {resting} of 2000");
        Assert.IsGreaterThan(1000, resting);
        Assert.IsGreaterThan(640 * 360 / 200, ParticlePixels(without.Pixels, with.Pixels));
    }

    private static int ParticlePixels(OffscreenFrame without, OffscreenFrame with)
    {
        var count = 0;
        for (var y = 0; y < without.Height; y++)
        for (var x = 0; x < without.Width; x++)
            if (Changed(without, with, x, y)) count++;
        return count;
    }
}

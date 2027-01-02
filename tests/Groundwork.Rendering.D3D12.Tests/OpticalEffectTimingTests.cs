using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using Groundwork.Rendering.Optics;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly JsonSerializerOptions OpticalTimingJson = new() { WriteIndented = true };

    private sealed record OpticalEffect(string Name, RenderSky Sky, bool KeepsHistory = false, float Rain = 0, float Snow = 0, bool Water = false,
        bool SimpleWater = false, bool SunnyWater = false, bool SeabedLight = false, bool Spray = false, bool Ground = false, bool Grain = false, bool Rock = false, bool Occlusion = false, bool Temporal = false, bool Shadow = false, Vector2? Smoke = null, int Smokes = 1, bool Textures = false, bool Lightning = false, bool Scattered = false, bool Small = false, bool Deep = false, bool Wet = false, bool NearLight = false, RenderImage? Image = null, bool Particles = false, bool Large = false, bool Engines = false,
        bool Lamps = false, bool LampShadows = false, bool Reflections = false);

    private sealed record OpticalEffectTiming(string View, string Effect, int Width, int Height, double MedianMicroseconds,
        double P95Microseconds, double MedianAboveAirMicroseconds, double[] Microseconds, SkyGpuCloudPasses MedianCloudPasses,
        double MedianRainMicroseconds, double MedianWaterMicroseconds, double MedianTerrainMicroseconds,
        double MedianOcclusionMicroseconds, double MedianTemporalMicroseconds, double MedianCloudShadowMicroseconds,
        double MedianLightningMicroseconds,
        double MedianSmokeMicroseconds, double MedianImageMicroseconds,
        double MedianParticlesMicroseconds,
        double MedianPlumesMicroseconds,
        double MedianLampShadowMicroseconds,
        double MedianHazeMicroseconds);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task OpticalEffectGpuTimings()
    {
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_OPTICAL_TIMING_OUTPUT");
        if (string.IsNullOrEmpty(output))
        {
            Assert.Inconclusive("Run benchmarks/Measure-OpticalEffects.ps1 to collect an observation.");
            return;
        }
        Assert.IsTrue(int.TryParse(Environment.GetEnvironmentVariable("GROUNDWORK_OPTICAL_TIMING_FRAMES"), out var frames) &&
            frames is >= 2 and <= 48);
        await MeasureOpticalEffects(output, frames, 1920, 1080, warp: false,
            stableClock: Environment.GetEnvironmentVariable("GROUNDWORK_OPTICAL_TIMING_STABLE_CLOCK") == "1");
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraSceneOutputEffectTimingSeparatesEveryEffect()
    {
        var directory = Directory.CreateTempSubdirectory("groundwork-optical-timing-");
        try
        {
            var output = Path.Combine(directory.FullName, "timing.json");
            await MeasureOpticalEffects(output, 1, 192, 108, warp: true);
            using var report = JsonDocument.Parse(await File.ReadAllBytesAsync(output));
            Assert.AreEqual("warp", report.RootElement.GetProperty("adapterKind").GetString());
            var timings = report.RootElement.GetProperty("timings").EnumerateArray().ToArray();
            // Five globe views include temporal layers; closed ice, lake, grain and cliffs add four rows.
            Assert.HasCount(57 + 5 * 4 + 4, timings);
            foreach (var timing in timings)
            {
                var effect = timing.GetProperty("Effect").GetString()!;
                var passes = timing.GetProperty("MedianCloudPasses").Deserialize<SkyGpuCloudPasses>();
                var layered = effect == "deck" || effect.StartsWith("layers", StringComparison.Ordinal) || effect.EndsWith("-shadow", StringComparison.Ordinal);
                var shadow = effect.EndsWith("-shadow", StringComparison.Ordinal);
                Assert.AreEqual(layered, passes.CompositeMicroseconds > 0, effect);
                // The shadow pass brings the noise forward, and the composite finds it ready.
                if (!shadow) Assert.AreEqual(layered, passes.NoiseMicroseconds > 0, effect);
                Assert.AreEqual(shadow, timing.GetProperty("MedianCloudShadowMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect.StartsWith("layers-temporal", StringComparison.Ordinal),
                    passes.TraceMicroseconds > 0 && passes.ResolveMicroseconds > 0, effect);
                Assert.AreEqual(effect.Contains("-rain", StringComparison.Ordinal) || effect.Contains("snow", StringComparison.Ordinal) ||
                    effect.EndsWith("-spray", StringComparison.Ordinal),
                    timing.GetProperty("MedianRainMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect == "layers-lightning", timing.GetProperty("MedianLightningMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect.Contains("smoke", StringComparison.Ordinal), timing.GetProperty("MedianSmokeMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect.Contains("water", StringComparison.Ordinal) || effect == "layers-wet-mirror",
                    timing.GetProperty("MedianWaterMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect.EndsWith("-haze", StringComparison.Ordinal), timing.GetProperty("MedianHazeMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect.StartsWith("layers-particles", StringComparison.Ordinal), timing.GetProperty("MedianParticlesMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect is "ground-occlusion" or "ground-near-light", timing.GetProperty("MedianOcclusionMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect == "ground-temporal", timing.GetProperty("MedianTemporalMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect == "layers-engines", timing.GetProperty("MedianPlumesMicroseconds").GetDouble() > 0, effect);
                Assert.AreEqual(effect == "ground-lamp-shadows", timing.GetProperty("MedianLampShadowMicroseconds").GetDouble() > 0, effect);
                Assert.IsGreaterThan(0, timing.GetProperty("MedianTerrainMicroseconds").GetDouble(), effect);
                Assert.IsGreaterThan(0, timing.GetProperty("MedianImageMicroseconds").GetDouble(), effect);
                if (layered) Assert.AreEqual(timing.GetProperty("MedianMicroseconds").GetDouble(), passes.NoiseMicroseconds +
                    passes.TraceMicroseconds + passes.ResolveMicroseconds + passes.CompositeMicroseconds, .01, effect);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>GPU time of the optical composite, and of the rain, water, ambient occlusion, temporal anti-aliasing and terrain passes on their own. World views use the installed terrain; globe views the orbital session.</summary>
    private static async Task MeasureOpticalEffects(string output, int frames, int width, int height, bool warp,
        bool stableClock = false)
    {
        var timings = new List<OpticalEffectTiming>();
        D3D12AdapterInfo? adapter = null;
        // Each device compiles every pipeline again, which takes most of the time on WARP. One world view covers the code.
        // The routes with history compile as long as all others together, so they get their own run and deadline there.
        foreach (var (night, history) in warp ? new (bool, bool?)[] { (true, false), (true, true) } : [(false, null), (true, null)])
        {
            await using var run = await StartGroundFogRun(PlainSceneOutput, warp, measured: !warp, GroundOfStones(warp ? 32 : 512));
            if (!warp) await run.ResizeClient(width, height);
            if (stableClock) HoldStableClock(run.Gpu);
            var camera = run.NaturalCamera(rise: .1f);
            // Straight ahead and down, so that near ground fills the image.
            var down = run.NaturalCamera(rise: -1) with { Sunlight = new(Vector3.Normalize(camera.Up + camera.Forward), new(.8f), new(.2f)) };
            var effects = OpticalEffects(run.NaturalSky(rise: .1f), night)
                .Where(effect => history is null || effect.KeepsHistory == history).ToArray();
            RenderParticlePool[] pools = [new(), new()];
            var samples = effects.Select(_ => new List<SkyGpuTiming>()).ToArray();
            adapter = run.Renderer.ReadDiagnostics().Adapter;
            ImmutableArray<RenderLamp> lamps = [], waterLamps = [];
            var moved = 0;
            if (history == true) await CompileTemporalCloudPasses(run, View(effects[0]));
            // The first pass over all effects creates pipelines and targets.
            var first = new Dictionary<string, OffscreenFrame>();
            foreach (var effect in effects)
            {
                run.Gpu.TemporalAntialiasingEnabledForTests = effect.Temporal;
                await run.AwaitIdle();
                run.Gpu.ScatterGroundForTests(effect.Scattered, effect.Small ? SmallRepeats(first["ground"]) : 0, Relief(effect));
                var drawn = await run.Draw(View(effect));
                Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus, effect.Name);
                if (effect.Ground || effect.SunnyWater) first.Add(effect.Name, drawn.Pixels);
                // The same sea without a drop: waves do not spray over dry land.
                if (effect.Spray) first.Add("no-spray", (await run.Draw(View(effect) with { Water = SprayingWater(camera, 1) })).Pixels);
                if (effect.Name == "ground") lamps = LampsAboveGround(down, drawn.Pixels);
                if (effect.Name == "ground-water") waterLamps = LampsAboveGround(down, drawn.Pixels);
                if (effect.Lamps) Assert.AreEqual((effect.LampShadows ? 4 : 64, 0), (drawn.Snapshot.Lamps, drawn.Snapshot.DroppedLamps), "The image must show all lamps.");
            }
            if (first.Count > 0)
            {
                AssertGrainCoversTheImage(first["ground"], first["ground-grain"]);
                AssertGrainCoversTheImage(first["ground"], first["ground-textures"]);
                AssertGrainCoversTheImage(first["ground-grain"], first["ground-textures"]);
                AssertGrainCoversTheImage(first["ground-textures"], first["ground-textures-rock"]);
                AssertGrainCoversTheImage(first["ground-textures"], first["ground-textures-scattered"]);
                AssertGrainCoversTheImage(first["ground-textures"], first["ground-textures-deep"]);
                // No depth is left at the lines between pieces, so fewer pixels change than without pieces.
                AssertGrainCoversTheImage(first["ground-textures-scattered"], first["ground-textures-deep-scattered"], .4);
                AssertGrainCoversTheImage(first["ground-textures-small"], first["ground-textures-small-scattered"]);
                AssertGrainCoversTheImage(first["ground-grain"], first["ground-wet"]);
                AssertGrainCoversTheImage(first["ground-textures"], first["ground-textures-wet"]);
                AssertChanges(first["clouds-reduced-water-sun"], first["clouds-reduced-water-seabed"], "seabed light");
                AssertChanges(first["no-spray"], first["clouds-reduced-water-spray"], "spray");
                AssertGrainCoversTheImage(first["ground"], first["ground-lamps"]);
                AssertGrainCoversTheImage(first["ground"], first["ground-lamp-shadows"]);
                AssertWaterCoversTheImage(first["ground"], first["ground-water"]);
                AssertChanges(first["ground-water"], first["ground-water-lamps"], "lamps on water");
            }
            run.Gpu.EnableSkyTimingForTests();
            var size = (0, 0);
            for (var frame = 0; frame < frames; frame++)
            for (var step = 0; step < effects.Length; step++)
            {
                // Reverse every second pass, so slow drift does not favour one effect.
                var index = frame % 2 == 0 ? step : effects.Length - 1 - step;
                // Another effect ends the history. One frame more shows the cost of a running view.
                run.Gpu.TemporalAntialiasingEnabledForTests = effects[index].Temporal;
                await run.AwaitIdle();
                run.Gpu.ScatterGroundForTests(effects[index].Scattered, effects[index].Small ? SmallRepeats(first["ground"]) : 0, Relief(effects[index]));
                if (effects[index].KeepsHistory || effects[index].Temporal) await run.Draw(View(effects[index]));
                var maps = run.Gpu.RecordedLampShadows;
                var drawn = await run.Draw(View(effects[index]));
                Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, drawn.Snapshot.OpticalStatus, effects[index].Name);
                size = (drawn.Pixels.Width, drawn.Pixels.Height);
                await run.AwaitIdle();
                // Each presented frame leaves an event. A full journal refuses all further frames.
                while (run.Terrain.TryReadEvent(out _)) { }
                Assert.AreEqual(effects[index].LampShadows ? 4ul : 0, run.Gpu.RecordedLampShadows - maps, effects[index].Name);
                samples[index].Add(run.Gpu.ReadSkyTimingForTests(drawn.Sequence, includePrepass: true));
            }
            if (!warp) Assert.AreEqual((width, height), size, "The measurement needs the full client area.");
            AddTimings(night ? "world-night" : "world-day", effects.Select(effect => effect.Name).ToArray(), samples, size);

            // 20,000 small puffs in front of the camera, or 400 that cover the whole image many times. Every image moves them by one step.
            RenderParticles NextParticles(bool large)
            {
                var pool = pools[large ? 1 : 0];
                if (pool.BurstCount == 0)
                {
                    var middle = 7 * camera.Forward;
                    pool.Emit(new(RenderParticleKind.Dust, large ? 400 : 20_000, new(camera.Position.X + middle.X, camera.Position.Y + middle.Y, camera.Position.Z + middle.Z), camera.Up, 1)
                        { RadiusMeters = 3, LifeSeconds = new(RenderParticleBurst.MaximumLifeSeconds), SizeMeters = new(large ? 3 : .1f), Color = new(.6f, .5f, .4f), Opacity = .5f, Turbulence = .1f, Drag = 1 });
                }
                pool.Advance(RenderParticlePool.StepSeconds);
                return pool.Capture(new(camera.Position.X, camera.Position.Y, camera.Position.Z))!;
            }

            // In the middle of the image a repeat covers 64 pixels. There the larger copy takes over, and both are read.
            static float Relief(OpticalEffect effect) => effect.Deep ? GroundTexture.MaximumReliefMeters : 0;

            int SmallRepeats(OffscreenFrame ground)
            {
                var depth = ground.DepthAt(ground.Width / 2, ground.Height / 2);
                var distance = down.NearPlane * down.FarPlane / (down.FarPlane - depth * (down.FarPlane - down.NearPlane));
                var pixel = 2 * MathF.Tan(down.FieldOfView / 2) * distance / ground.Height;
                return Math.Max(16, 16 * (int)MathF.Round(RenderScene.TerrainGrainPeriod / (64 * pixel) / 16));
            }

            VolumeCamera View(OpticalEffect effect) => Scene(effect) with { Image = effect.Image };

            VolumeCamera Scene(OpticalEffect effect) => effect.Ground
                ? down with { TerrainGrain = effect.Grain, TerrainRock = effect.Rock, GroundTextures = effect.Textures, AmbientOcclusion = effect.Occlusion ? FullOcclusion : null,
                    NearLight = effect.NearLight ? FullNearLight : null, CloudShadows = effect.Shadow ? new(1) : null,
                    Lamps = effect.LampShadows ? ShadowLamps(down, moved++) : effect.Lamps ? effect.Water ? waterLamps : lamps : [], Rain = effect.Wet ? NaturalRain(down, 0) with { GroundWet = 1 } : null,
                    // Clouds are drawn only when the sun of the sky lights the scene too.
                    Sunlight = effect.Shadow ? down.Sunlight!.Value with { Direction = effect.Sky.SunDirection } : down.Sunlight,
                    Water = effect.Water ? NaturalWater(down, .5) : null,
                    Sky = effect.Sky with { Forward = down.Forward, Up = down.Up } }
                : camera with
                { Sky = effect.Sky, Particles = effect.Particles ? NextParticles(effect.Large) : null, Rain = effect.Rain > 0 ? NaturalRain(camera, effect.Rain) with { Snow = effect.Snow } :
                        effect.Wet ? NaturalRain(camera, 0) with { GroundWet = 1, GroundReflections = effect.Reflections } : null,
                    TerrainGrain = effect.Grain || camera.TerrainGrain,
                    Sunlight = effect.Wet ? down.Sunlight!.Value with { Direction = effect.Sky.SunDirection } : camera.Sunlight,
                    Water = effect.Spray ? SprayingWater(camera, -.4f) : effect.Water ? NaturalWater(camera, .5) with
                        { Simple = effect.SimpleWater, SeabedLight = effect.SeabedLight, Reflections = effect.Reflections, Sunlight = effect.SunnyWater ? WaterSunlight(camera) : null } : null,
                    CloudShadows = effect.Shadow ? new(1) : null,
                    Lightning = effect.Lightning ? Strike(camera) : null,
                    Smokes = effect.Smoke is { } radii ? Smokes(camera, radii, effect.Smokes) : null,
                    Plumes = effect.Engines ? FourEngines(camera) : null };
        }

        using (var gpu = SessionGlobeDevice(warp: warp, diagnostics: warp, normals: true))
        {
            Assert.AreEqual(adapter, gpu.Adapter, "World and globe views need the same adapter.");
            if (stableClock) HoldStableClock(gpu);
            gpu.EnableSkyTimingForTests();
            foreach (var (altitude, slope, name) in new[] { (26f, .15f, "globe-below"), (88f, -.2f, "globe-inside"),
                (125f, -.3f, "globe-above"), (300f, -.7f, "globe-orbit"),
                // Nothing but ground in view: the full screen case of the water.
                (60f, -1.5f, "globe-down") })
            {
                var request = SessionGlobeFrame(altitude, slope);
                var layered = WithGlobeLayers(request, GlobeLayers);
                (string Name, RenderFrame Frame)[] layers =
                    [("layers", layered), ("layers-water", WithGlobeWater(layered, 1)), ("deck", WithGlobeLayers(request, GlobeDeck))];
                if (name == "globe-down")
                    layers = [.. layers, ("layers-water-ice", WithClosedIce(WithGlobeWater(layered, 1))),
                        ("layers-water-lake", WithWideLake(WithGlobeWater(layered, -5))),
                        ("layers-grain", WithGrain(layered, cliffs: false)), ("layers-cliffs", WithGrain(layered, cliffs: true))];
                var first = new Dictionary<string, OffscreenFrame>();
                var samples = layers.Select(_ => new List<SkyGpuTiming>()).ToArray();
                for (var frame = -1; frame < frames; frame++)
                for (var step = 0; step < layers.Length; step++)
                {
                    var index = (frame & 1) == 0 ? step : layers.Length - 1 - step;
                    var pixels = RenderSessionGlobe(gpu, layers[index].Frame, D3D12OpticalStatus.ReadyRasterForeground, width, height);
                    var time = gpu.ReadSkyTimingForTests(request.Sequence, includePrepass: true);
                    if (frame >= 0) samples[index].Add(time);
                    else first.Add(layers[index].Name, pixels);
                }
                if (name == "globe-down")
                {
                    // The sea of the lake lies below the ground, so only the lake can cover it. It looks like the sea at its level.
                    AssertWaterCoversTheImage(first["layers"], first["layers-water-lake"]);
                    AssertWaterCoversTheImage(first["layers"], first["layers-water-ice"], first["layers-water"]);
                    AssertGrainCoversTheImage(first["layers-grain"], first["layers-cliffs"]);
                }
                // This level needs its own history, so it cannot alternate with the others.
                var kept = new List<SkyGpuTiming>();
                var temporal = layered with { Sky = WithTemporalClouds(layered.Sky!.Value) };
                for (var frame = -4; frame < frames; frame++)
                {
                    RenderSessionGlobe(gpu, temporal, D3D12OpticalStatus.ReadyRasterForeground, width, height);
                    Assert.AreEqual(frame > -4, gpu.TemporalCloudHistoryUsedForTests);
                    var time = gpu.ReadSkyTimingForTests(temporal.Sequence, includePrepass: true);
                    if (frame >= 0) kept.Add(time);
                }
                AddTimings(name, [.. layers.Select(item => item.Name), "layers-temporal"], [.. samples, kept], (width, height));
            }
            CloseFilteringDevice(gpu);
        }

        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new
        {
            schema = 1,
            adapterKind = warp ? "warp" : "hardware",
            adapter,
            frames,
            debugLayerAndDred = warp,
            stableClock,
            scope = "OpticalComposite pass, Rain pass, Lightning pass, Smoke pass, Particles pass, Plumes pass, SkyHaze pass, water passes, ambient occlusion passes, temporal anti-aliasing passes, output pass with its image steps and last terrain pass, GPU timestamps",
            timings,
        }, OpticalTimingJson));

        void AddTimings(string view, string[] names, List<SkyGpuTiming>[] samples, (int Width, int Height) size)
        {
            var air = names[0] == "air" ? Percentile(samples[0], .5, Total) : double.NaN;
            for (var index = 0; index < names.Length; index++)
            {
                Assert.IsTrue(samples[index].TrueForAll(value => double.IsFinite(Total(value)) && Total(value) > 0), names[index]);
                var median = Percentile(samples[index], .5, Total);
                var p95 = Percentile(samples[index], .95, Total);
                var above = double.IsNaN(air) ? 0 : median - air;
                timings.Add(new(view, names[index], size.Width, size.Height, median, p95, above,
                    [.. samples[index].Select(Total)], new(Percentile(samples[index], .5, value => value.CloudPasses.NoiseMicroseconds),
                        Percentile(samples[index], .5, value => value.CloudPasses.TraceMicroseconds),
                        Percentile(samples[index], .5, value => value.CloudPasses.ResolveMicroseconds),
                        Percentile(samples[index], .5, value => value.CloudPasses.CompositeMicroseconds)),
                    Percentile(samples[index], .5, value => value.RainMicroseconds),
                    Percentile(samples[index], .5, value => value.WaterMicroseconds),
                    Percentile(samples[index], .5, value => value.TerrainMicroseconds),
                    Percentile(samples[index], .5, value => value.OcclusionMicroseconds),
                    Percentile(samples[index], .5, value => value.TemporalMicroseconds),
                    Percentile(samples[index], .5, value => value.CloudShadowMicroseconds),
                    Percentile(samples[index], .5, value => value.LightningMicroseconds),
                    Percentile(samples[index], .5, value => value.SmokeMicroseconds),
                    Percentile(samples[index], .5, value => value.ImageMicroseconds),
                    Percentile(samples[index], .5, value => value.ParticlesMicroseconds),
                    Percentile(samples[index], .5, value => value.PlumesMicroseconds),
                    Percentile(samples[index], .5, value => value.LampShadowMicroseconds),
                    Percentile(samples[index], .5, value => value.HazeMicroseconds)));
                Console.WriteLine($"OPTICAL EFFECT {view} {names[index]}: {size.Width}x{size.Height}; median={median:0.0} us; " +
                    $"p95={p95:0.0} us; aboveAir={above:0.0} us; frames={samples[index].Count}");
            }
        }

        static GroundTextureSet GroundOfStones(int size)
        {
            // In the small image of the check the larger copy would take over at the feet, where no depth is left.
            GroundTexture stones = new(GroundStones(size, .5f), new(.6f), .5f, 0, 512, Larger: size > 32 ? 16 : 1);
            return new([stones, stones, stones, stones, stones, stones with { Structure = 1 }]);
        }

        // Otherwise the row would show the time of plain ground.
        static void AssertGrainCoversTheImage(OffscreenFrame plain, OffscreenFrame grain, double share = .5)
        {
            int ground = 0, changed = 0;
            for (var y = 0; y < plain.Height; y++)
            for (var x = 0; x < plain.Width; x++)
            {
                if (plain.DepthAt(x, y) < 1) ground++;
                if (!plain.ColorAt(x, y).SequenceEqual(grain.ColorAt(x, y))) changed++;
            }
            Assert.IsGreaterThan(plain.Width * plain.Height * 9 / 10, ground);
            Assert.IsGreaterThan((int)(share * ground), changed);
        }

        // An effect without its light or wind would show the time of the plain sea.
        static void AssertChanges(OffscreenFrame without, OffscreenFrame with, string effect)
        {
            var changed = 0;
            for (var y = 0; y < without.Height; y++)
            for (var x = 0; x < without.Width; x++)
                if (!without.ColorAt(x, y).SequenceEqual(with.ColorAt(x, y))) changed++;
            Console.WriteLine($"OPTICAL EFFECT {effect} changes {changed} of {without.Width * without.Height} pixels");
            Assert.IsGreaterThan(without.Width * without.Height / 200, changed, effect);
        }

        // 64 lamps spread over the image, each a little above the ground that it covers. Their light overlaps.
        static ImmutableArray<RenderLamp> LampsAboveGround(VolumeCamera camera, OffscreenFrame ground)
        {
            const int edge = 8;
            var eye = camera.View.Frame.ToLocal(camera.Position);
            var vertical = MathF.Tan(camera.FieldOfView / 2);
            var right = Vector3.Cross(camera.Forward, camera.Up) * (vertical * ground.Width / ground.Height);
            var radial = Vector3.Normalize(new((float)camera.Position.X, (float)camera.Position.Y, (float)camera.Position.Z));
            var places = new Vector3[edge * edge];
            var lamps = ImmutableArray.CreateBuilder<RenderLamp>(edge * edge);
            for (var index = 0; index < edge * edge; index++)
            {
                var (x, y) = ((index % edge + .5f) / edge, (index / edge + .5f) / edge);
                var depth = ground.DepthAt((int)(x * ground.Width), (int)(y * ground.Height));
                Assert.IsLessThan(1f, depth, "A lamp has no ground below it.");
                var distance = camera.NearPlane * camera.FarPlane / (camera.FarPlane - depth * (camera.FarPlane - camera.NearPlane));
                places[index] = eye + (camera.Forward + right * (2 * x - 1) + camera.Up * (vertical * (1 - 2 * y))) * distance;
                var color = new Vector3(1 + index % 3, 1 + index / 3 % 3, 1 + index / 9 % 3) * (.01f * distance * distance);
                lamps.Add(new(places[index] + radial * (.1f * distance), color, .35f * distance));
            }
            var reached = places.Average(place => lamps.Count(lamp => Vector3.Distance(lamp.Position, place) < lamp.RangeMeters));
            Console.WriteLine($"OPTICAL EFFECT LAMPS: {lamps.Count}; each place on the ground lies in the range of {reached:0.0}");
            Assert.IsGreaterThan(4d, reached);
            return lamps.MoveToImmutable();
        }

        // Four lamps around the eye that shine to all sides. They move a little in each frame, so that all 24 sides are drawn again.
        static ImmutableArray<RenderLamp> ShadowLamps(VolumeCamera camera, int frame)
        {
            var eye = camera.View.Frame.ToLocal(camera.Position);
            var right = Vector3.Cross(camera.Forward, camera.Up);
            return [.. Enumerable.Range(0, 4).Select(index => new RenderLamp(
                eye + right * (index - 1.5f + .01f * (frame & 1)) + camera.Forward * .3f, new(4), 20) { CastsShadow = true, Id = (uint)index + 1 })];
        }

        // Ground before the surface, or open sea in place of ice, would show the time of something else.
        static void AssertWaterCoversTheImage(OffscreenFrame dry, OffscreenFrame wet, OffscreenFrame? sea = null)
        {
            int covered = 0, changed = 0;
            for (var y = 0; y < dry.Height; y++)
            for (var x = 0; x < dry.Width; x++)
            {
                if (wet.DepthAt(x, y) < dry.DepthAt(x, y)) covered++;
                if (sea is null || !wet.ColorAt(x, y).SequenceEqual(sea.ColorAt(x, y))) changed++;
            }
            Assert.IsGreaterThan(dry.Width * dry.Height * 9 / 10, covered);
            Assert.IsGreaterThan(dry.Width * dry.Height / 2, changed);
        }

        static double Total(SkyGpuTiming timing) => timing.SkyMicroseconds;

        static double Percentile(List<SkyGpuTiming> values, double share, Func<SkyGpuTiming, double> select)
        {
            var sorted = values.Select(select).Order().ToArray();
            return sorted[(int)Math.Ceiling(share * sorted.Length) - 1];
        }
    }

    // The driver otherwise changes the clock with load and heat, by up to a factor of two between two runs. The fixed clock
    // is below the boost clock, so these times compare builds and do not show the speed in use. It ends with the device.
    // Windows removes the device when developer mode is off.
    private static unsafe void HoldStableClock(GpuDevice gpu)
    {
        var result = gpu.Device->SetStablePowerState(true);
        if (result >= 0) result = gpu.Device->GetDeviceRemovedReason();
        Assert.IsTrue(result >= 0, $"The stable clock needs the developer mode of Windows: 0x{(int)result:X8}.");
    }

    // Foam, glint, spray and the light on the ground need sunlight. It stays at night, so that both views draw them.
    private static RenderSunlight WaterSunlight(in VolumeCamera camera) =>
        new(Vector3.Normalize(camera.Up + .5f * Vector3.Cross(camera.Up, camera.Forward)), new(.8f), new(.2f));

    // A storm over ground of one height. At this time more than 300 clouds of drops fly and cover about a quarter of the view.
    private static RenderWater SprayingWater(in VolumeCamera camera, float groundMeters)
    {
        var water = NaturalWater(camera, .5);
        var scale = water.RadiusMeters / Math.Sqrt(water.Eye.LengthSquared);
        var up = Vector3.Normalize(new((float)water.Eye.X, (float)water.Eye.Y, (float)water.Eye.Z));
        return water with
        {
            Wind = .9f, Seconds = 68, Sunlight = WaterSunlight(camera),
            Shore = new(new(water.Eye.X * scale, water.Eye.Y * scale, water.Eye.Z * scale),
                Vector3.Normalize(Vector3.UnitX - up * up.X), 64, 2, Enumerable.Repeat(groundMeters, 64 * 64).ToArray()),
        };
    }

    // The camera looks down at the pole, where the ice of the sea has closed.
    private static RenderFrame WithClosedIce(RenderFrame frame)
    {
        Span<float> edges = stackalloc float[RenderIce.Longitudes];
        edges.Fill(.5f);
        var sun = new RenderSunlight(frame.Sky!.Value.SunDirection, new(.8f), new(.2f));
        return WithWater(frame, frame.Scene!.Value.Water!.Value with { Ice = new(BelowTheCamera(frame), edges, edges, .1f), Sunlight = sun });
    }

    // Cliffs need a wall. The planet of the pattern lies to the side of the globe, so the ground below the camera is steep for it.
    private static RenderFrame WithGrain(RenderFrame frame, bool cliffs)
    {
        const float radius = 4000;
        var side = radius * Vector3.Normalize(Vector3.Cross(frame.Sky!.Value.EyeMeters, Vector3.UnitZ));
        return frame with
        {
            Scene = frame.Scene!.Value with
            {
                Sunlight = new(frame.Sky!.Value.SunDirection, new(.8f), new(.2f)),
                TerrainGrainOffset = Vector3.Zero,
                TerrainCliffs = cliffs ? new(side, radius) : null,
            },
        };
    }

    // The ground hides the sea below it, so the row shows a lake and the rejected pixels of the sea.
    private static RenderFrame WithWideLake(RenderFrame frame) =>
        WithWater(frame, frame.Scene!.Value.Water!.Value with { Lakes = new([new(BelowTheCamera(frame), 6, 500)]) });

    private static RenderFrame WithWater(RenderFrame frame, RenderWater water) =>
        frame with { Scene = frame.Scene!.Value with { Water = water } };

    private static PropPoint BelowTheCamera(RenderFrame frame)
    {
        var eye = frame.Scene!.Value.Water!.Value.Eye;
        var length = Math.Sqrt(eye.LengthSquared);
        return new(eye.X / length, eye.Y / length, eye.Z / length);
    }

    // One bolt ahead at the height of its first stroke.
    private static RenderLightning Strike(VolumeCamera camera) =>
        new([new(300 * camera.Forward + 400 * camera.Up, 300 * camera.Forward - 20 * camera.Up, 0, 640)]) { Up = camera.Up };

    // Side by side across the view, and each next one further away.
    private static RenderSmokes Smokes(VolumeCamera camera, Vector2 radii, int count)
    {
        var right = Vector3.Normalize(Vector3.Cross(camera.Forward, camera.Up));
        return new([.. Enumerable.Range(0, count).Select(index => new RenderSmoke((radii.X + index) * camera.Forward +
            (count == 1 ? 0 : index * 5 % 16 - 7.5f) * right, radii.Y, .3f, 6, 629 + (uint)index) { Up = camera.Up })]);
    }

    // Side by side over about a quarter of the image.
    private static RenderPlumes FourEngines(VolumeCamera camera)
    {
        var right = Vector3.Normalize(Vector3.Cross(camera.Forward, camera.Up));
        var down = Vector3.Cross(camera.Forward, right);
        return new([.. Enumerable.Range(0, 4).Select(index => new RenderPlume(4 * camera.Forward + (1.4f * index - 2.1f) * right - 2 * down,
            down, .16f, 1, .5f) { Brightness = .1f })], 1);
    }

    // One effect at a time over the same air. An empty fog requests the route without a medium of its own.
    private static OpticalEffect[] OpticalEffects(RenderSky natural, bool night)
    {
        var radial = Vector3.Normalize(natural.EyeMeters);
        var side = Vector3.Normalize(Vector3.Cross(radial, natural.Forward));
        var sun = night ? -radial : Vector3.Normalize(radial + .5f * side);
        var emptyFog = VisibleGroundFog with { Density = 0 };
        var lighting = new CloudIllumination(sun, new(night ? 0 : 16), new(night ? .02f : .265f), .95f, 40, 4);
        var air = natural with
        {
            SunDirection = sun, Aurora = null, GroundFog = emptyFog,
            Optical = new(1, RenderOpticalQuality.FullResolution128) { VolumeSky = true, VolumeForeground = true },
        };
        var clouds = air with { Clouds = VolumeCloudSky().Clouds, CloudLighting = lighting };
        var layers = air with { CloudLayers = GlobeLayers, CloudLighting = lighting };
        var temporal = WithTemporalClouds(layers);
        // The other effects keep the first catalogue without light. This one has the full night sky, which is dark by day.
        var stars = temporal with
        {
            Celestial = new(Quaternion.Identity, night ? 1 : 0, night ? 1 : 0, RenderCelestialCatalogue.BrightStarsJ2000V3),
        };
        return
        [
            new("air", air),
            // The image time of these rows minus that of the first one is the cost of each step.
            new("image-exposure", air, Image: new() { AutoExposure = new(0) }),
            new("image-glow", air, Image: new() { Glow = .05f }),
            new("image", air, Image: new() { AutoExposure = new(0), Glow = .05f, Dither = true }),
            new("air-haze", air with { Haze = new(0) }),
            new("clouds", clouds),
            new("clouds-reduced", WithReducedClouds(clouds)),
            new("clouds-reduced-water", WithReducedClouds(clouds), Water: true),
            new("clouds-reduced-water-sun", WithReducedClouds(clouds), Water: true, SunnyWater: true),
            new("clouds-reduced-water-seabed", WithReducedClouds(clouds), Water: true, SunnyWater: true, SeabedLight: true),
            // Minus the row with the sun: the cost of the reflection, with the levels of the scene.
            new("clouds-reduced-water-mirror", WithReducedClouds(clouds), Water: true, SunnyWater: true, Reflections: true),
            new("clouds-reduced-water-spray", WithReducedClouds(clouds), Water: true, SunnyWater: true, Spray: true),
            new("clouds-reduced-water-simple", WithReducedClouds(clouds), Water: true, SimpleWater: true),
            new("layers", layers),
            new("layers-water", layers, Water: true),
            new("layers-shadow", layers, Shadow: true),
            new("layers-rain", layers, Rain: .5f),
            new("layers-rain-heavy", layers, Rain: 1),
            new("layers-snow-heavy", layers, Rain: 1, Snow: 1),
            // Soaked open ground with puddles reflects the scene. The difference to zero is the whole cost beyond the terrain.
            new("layers-wet-mirror", layers, Wet: true, Grain: true, Reflections: true),
            new("layers-lightning", layers, Lightning: true),
            // Distance and radius: one cloud over half of the image, and the burst of an explosion 30 m away.
            new("layers-smoke", layers, Smoke: new(12, 13)),
            new("layers-smoke-burst", layers, Smoke: new(30, 8)),
            new("layers-smoke-many", layers, Smoke: new(12, 3), Smokes: RenderSmokes.Maximum),
            new("layers-particles", layers, Particles: true),
            new("layers-particles-large", layers, Particles: true, Large: true),
            new("layers-engines", layers, Engines: true),
            new("layers-temporal", temporal, KeepsHistory: true),
            new("layers-temporal-stars", stars, KeepsHistory: true),
            new("deck", layers with { CloudLayers = GlobeDeck }),
            new("aurora", air with { Aurora = natural.Aurora }),
            new("fog", air with { GroundFog = VisibleGroundFog }),
            new("ground", air, Ground: true),
            new("ground-haze", air with { Haze = new(0) }, Ground: true),
            new("ground-grain", air, Ground: true, Grain: true),
            new("ground-rock", air, Ground: true, Grain: true, Rock: true),
            new("ground-textures", air, Ground: true, Grain: true, Textures: true),
            new("ground-textures-rock", air, Ground: true, Grain: true, Rock: true, Textures: true),
            new("ground-textures-scattered", air, Ground: true, Grain: true, Textures: true, Scattered: true),
            new("ground-textures-deep", air, Ground: true, Grain: true, Textures: true, Deep: true),
            new("ground-textures-deep-scattered", air, Ground: true, Grain: true, Textures: true, Scattered: true, Deep: true),
            new("ground-textures-small", air, Ground: true, Grain: true, Textures: true, Small: true),
            new("ground-textures-small-scattered", air, Ground: true, Grain: true, Textures: true, Scattered: true, Small: true),
            new("ground-occlusion", air, Ground: true, Occlusion: true),
            new("ground-near-light", air, Ground: true, NearLight: true),
            new("ground-temporal", air with { Optical = air.Optical!.Value with { ClearDepthIsSky = true } }, Ground: true, Temporal: true),
            new("ground-grain-shadow", layers, Ground: true, Grain: true, Shadow: true),
            new("ground-wet", air, Ground: true, Grain: true, Wet: true),
            new("ground-textures-wet", air, Ground: true, Grain: true, Textures: true, Wet: true),
            new("ground-lamps", air, Ground: true, Lamps: true),
            new("ground-lamp-shadows", air, Ground: true, Lamps: true, LampShadows: true),
            new("ground-water", air, Ground: true, Water: true),
            // The water time of this row minus that of the one before is the cost of the lamps.
            new("ground-water-lamps", air, Ground: true, Water: true, Lamps: true),
            new("layers-aurora-fog", layers with { Aurora = natural.Aurora, GroundFog = VisibleGroundFog }),
            new("layers-temporal-aurora", WithTemporalClouds(layers with { Aurora = natural.Aurora }), KeepsHistory: true),
            new("layers-temporal-fog", WithTemporalClouds(layers with { GroundFog = VisibleGroundFog }), KeepsHistory: true),
            new("layers-temporal-aurora-fog", WithTemporalClouds(layers with { Aurora = natural.Aurora, GroundFog = VisibleGroundFog }),
                KeepsHistory: true),
        ];
    }
}

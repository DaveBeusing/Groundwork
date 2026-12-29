using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Groundwork.Voxels;

/// <summary>
/// Paired cost of complete V2 and V3 bricks: density, caves, materials and publication through the
/// production store. Every run is a fresh process. The second V2 arm measures the noise of the comparison.
/// </summary>
internal static class BrickComparison
{
    private const double Radius = 4148;
    // A percentile over a few bricks only describes the heaviest of them.
    private const int KeysPerSeed = 24;
    private const int Warmup = 32;
    private const string Header =
        "run,mode,phase,scenario,seed,brick_x,brick_y,brick_z,variant,generation_ms,queue_ms,thread_cycles,allocated_bytes";
    private static readonly ulong[] Seeds = [42, 20261111, ulong.MaxValue];
    private static readonly string[] Variants = ["v2", "v3", "v2-control"];
    private static readonly Guid World = new("00112233-4455-6677-8899-aabbccddeeff");
    private static readonly Guid Planet = new("a15674a1-cc47-49fc-8c0a-abd0ae90e036");

    // The recipes of the WYU cave world (V2) and its connected-relief world (V3).
    private static readonly PlanetGeologyRecipe Geology = new(
        new PlanetLandformRecipe(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19),
        4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);
    private static readonly PlanetConnectedRecipe Connected = new(Geology, 2, 512, 384, 256, 128);

    private sealed record Fixture(string Scenario, ulong Seed, LatticeBrick Key, PlanetGeologyField V2, PlanetGeologyField V3);

    private readonly record struct Row(string Mode, string Phase, string Scenario, string Variant, int Run,
        double GenerationMs, double QueueMs, long Allocated);

    internal static int Run(string[] args)
    {
        int runs = 5, samples = 2000, workers = Math.Max(1, Environment.ProcessorCount - 1), processor = -1, child = 0;
        var output = "landform-brick-results";
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length)
                throw new ArgumentException("Every option requires a value.");
            switch (args[i])
            {
                case "--runs": runs = Number(args[i + 1]); break;
                case "--samples": samples = Number(args[i + 1]); break;
                case "--workers": workers = Number(args[i + 1]); break;
                case "--processor": processor = Number(args[i + 1]); break;
                case "--output": output = args[i + 1]; break;
                case "--child": child = Number(args[i + 1]); break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(runs, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(samples, Seeds.Length * KeysPerSeed);
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        output = Path.GetFullPath(output);
        if (child > 0)
        {
            Measure(child, samples, workers, processor, Path.Combine(output, $"run-{child}.csv"));
            return 0;
        }
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("Use a fresh output directory.");
        Directory.CreateDirectory(output);
        for (var run = 1; run <= runs; run++)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(BrickComparison).Assembly.Location);
            foreach (var argument in new[] { "bricks", "--child", $"{run}", "--samples", $"{samples}",
                "--workers", $"{workers}", "--processor", $"{processor}", "--output", output })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Run {run} failed with exit code {process.ExitCode}.");
        }
        return Summarize(output, runs, workers) ? 0 : 1;

        static int Number(string value) => int.Parse(value, CultureInfo.InvariantCulture);
    }

    private static void Measure(int run, int samples, int workers, int processor, string path)
    {
        var fixtures = Fixtures();
        if (run == 1)
            Console.WriteLine($"{RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; " +
                $"{Environment.ProcessorCount} logical processors; server GC {GCSettings.IsServerGC}; {workers} workers; " +
                $"{samples} serial bricks per run, scenario and variant; {KeysPerSeed} bricks for each of {Seeds.Length} seeds");
        VerifyQueriesDoNotAllocate(fixtures);
        using var csv = new StreamWriter(path);
        csv.WriteLine(Header);
        for (var i = 0; i < 2 * Warmup; i++)
            for (var variant = 0; variant < 3; variant++)
                Generate(fixtures[i * 7 % fixtures.Length], variant, DensityIntervalMode.ConservativeProof);
        foreach (var group in fixtures.GroupBy(f => f.Scenario))
            Concurrent(csv, run, group.Key, [.. group], samples, workers);
        LiveMemory(run, [.. fixtures], workers);
        // Pinning ends the use of other processors, so the concurrent phase runs first.
        if (processor >= 0)
            ThreadCycles.Pin(processor);
        // generate: only sub-blocks without an analytic proof, as streaming does. complete: every value.
        foreach (var mode in new[] { DensityIntervalMode.ConservativeProof, DensityIntervalMode.FullSignScan })
        foreach (var group in fixtures.GroupBy(f => f.Scenario))
            Serial(csv, run, mode, [.. group], mode == DensityIntervalMode.ConservativeProof ? samples : Math.Max(Seeds.Length * KeysPerSeed, samples / 4));
    }

    private static void Serial(StreamWriter csv, int run, DensityIntervalMode mode, Fixture[] keys, int samples)
    {
        for (var i = 0; i < Warmup; i++)
            for (var variant = 0; variant < 3; variant++)
                Generate(keys[i % keys.Length], variant, mode);
        GC.Collect();
        var results = new (double Ms, ulong Cycles, long Allocated)[samples * 3];
        for (var i = 0; i < samples; i++)
        {
            var key = keys[i % keys.Length];
            // Rotate the order across keys and repetitions, so no arm always runs on warm caches.
            for (var turn = 0; turn < 3; turn++)
            {
                var variant = (i / keys.Length + i + turn) % 3;
                results[i * 3 + variant] = Generate(key, variant, mode);
            }
        }
        for (var i = 0; i < results.Length; i++)
        {
            var key = keys[i / 3 % keys.Length];
            Write(csv, run, Name(mode), "serial", key, i % 3, results[i].Ms, 0, results[i].Cycles, results[i].Allocated);
        }
    }

    // Each wave queues one brick per key at once, like a new streaming window of one variant.
    private static void Concurrent(StreamWriter csv, int run, string scenario, Fixture[] keys, int samples, int workers)
    {
        // A multiple of three puts every arm equally often in each position.
        var waves = 3 * Math.Max(1, samples / 12 / keys.Length);
        var results = new (double Ms, double Queue, ulong Cycles, long Allocated)[keys.Length];
        for (var wave = -1; wave < waves; wave++)
        for (var turn = 0; turn < 3; turn++)
        {
            var variant = (Math.Max(wave, 0) + turn) % 3;
            var next = -1;
            using var ready = new Barrier(workers + 1);
            var threads = new Thread[workers];
            long queued = 0;
            for (var w = 0; w < workers; w++)
            {
                threads[w] = new Thread(() =>
                {
                    ready.SignalAndWait();
                    for (int index; (index = Interlocked.Increment(ref next)) < keys.Length;)
                    {
                        var waited = Stopwatch.GetElapsedTime(Volatile.Read(ref queued)).TotalMilliseconds;
                        var (ms, cycles, allocated) = Generate(keys[index], variant, DensityIntervalMode.ConservativeProof);
                        results[index] = (ms, waited, cycles, allocated);
                    }
                });
                threads[w].Start();
            }
            Volatile.Write(ref queued, Stopwatch.GetTimestamp());
            ready.SignalAndWait();
            foreach (var thread in threads)
                thread.Join();
            if (wave < 0)
                continue;
            for (var i = 0; i < keys.Length; i++)
                Write(csv, run, "generate", "concurrent", keys[i], variant, results[i].Ms, results[i].Queue,
                    results[i].Cycles, results[i].Allocated);
        }
    }

    // Managed bytes alive while every worker holds a finished brick: field and payload.
    private static void LiveMemory(int run, Fixture[] keys, int workers)
    {
        LiveBytes(keys, workers, connected: true);
        long v2 = LiveBytes(keys, workers, connected: false), v3 = LiveBytes(keys, workers, connected: true);
        Console.WriteLine($"run {run}: live bytes with {workers} finished bricks v2={v2} v3={v3} delta={v3 - v2}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long LiveBytes(Fixture[] keys, int workers, bool connected)
    {
        var held = new PlanetBrickStore[workers];
        var before = GC.GetTotalMemory(forceFullCollection: true);
        Parallel.For(0, workers, w =>
        {
            var key = keys[w % keys.Length];
            // A field per worker overstates the V3 state, which production shares.
            held[w] = new(connected ? Open3(key.Seed) : Open2(key.Seed), PlanetBrickStore.BrickPayloadBytes, 1,
                DensityIntervalMode.FullSignScan);
            if (!held[w].TryGenerate(key.Key))
                throw new InvalidOperationException("Generation was refused.");
        });
        var live = GC.GetTotalMemory(forceFullCollection: true) - before;
        GC.KeepAlive(held);
        return live;
    }

    private static (double Ms, ulong Cycles, long Allocated) Generate(Fixture fixture, int variant, DensityIntervalMode mode)
    {
        var store = new PlanetBrickStore(variant == 1 ? fixture.V3 : fixture.V2, PlanetBrickStore.BrickPayloadBytes, 1, mode);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var cycles = ThreadCycles.Read();
        var start = Stopwatch.GetTimestamp();
        var generated = store.TryGenerate(fixture.Key);
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        cycles = ThreadCycles.Read() - cycles;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (!generated)
            throw new InvalidOperationException("Generation was refused.");
        return (elapsed, cycles, allocated);
    }

    private static void VerifyQueriesDoNotAllocate(Fixture[] fixtures)
    {
        long checksum = 0;
        foreach (var fixture in fixtures)
        {
            Query(fixture);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Query(fixture);
            if (GC.GetAllocatedBytesForCurrentThread() != before)
                throw new InvalidOperationException("A landform query allocated managed memory.");
        }
        GC.KeepAlive(checksum);

        void Query(Fixture fixture)
        {
            for (var i = 0; i < 64; i++)
            {
                var vertex = fixture.Key.Vertex(i & 31, i * 7 & 31, i * 13 & 31);
                checksum += fixture.V3.SampleConnectedRelief(vertex).Elevation + fixture.V3.SampleLandform(vertex).Elevation +
                    fixture.V3.SampleUncarvedDensity(vertex) + fixture.V3.SampleDensity(vertex) + fixture.V3.SampleMaterial(vertex);
            }
        }
    }

    private static void Write(StreamWriter csv, int run, string mode, string phase, Fixture key, int variant,
        double ms, double queue, ulong cycles, long allocated) =>
        csv.WriteLine($"{run},{mode},{phase},{key.Scenario},{key.Seed},{key.Key.X},{key.Key.Y},{key.Key.Z},{Variants[variant]},{ms:F6},{queue:F6},{cycles},{allocated}");

    private static string Name(DensityIntervalMode mode) => mode == DensityIntervalMode.ConservativeProof ? "generate" : "complete";

    private static bool Summarize(string output, int runs, int workers)
    {
        var rows = new List<Row>();
        for (var run = 1; run <= runs; run++)
            foreach (var line in File.ReadLines(Path.Combine(output, $"run-{run}.csv")).Skip(1))
            {
                var f = line.Split(',');
                rows.Add(new(f[1], f[2], f[3], f[8], run, double.Parse(f[9], CultureInfo.InvariantCulture),
                    double.Parse(f[10], CultureInfo.InvariantCulture), long.Parse(f[12], CultureInfo.InvariantCulture)));
            }

        using var summary = new StreamWriter(Path.Combine(output, "summary.csv"));
        var title = "mode,phase,scenario,n,v2_p50_ms,v2_p95_ms,v2_p99_ms,v3_p50_ms,v3_p95_ms,v3_p99_ms," +
            "p95_delta_pct,p99_delta_pct,control_p95_delta_pct,control_p99_delta_pct,runs_over_p95,runs_over_p99," +
            "v2_queue_p95_ms,v3_queue_p95_ms,v2_allocated_bytes,v3_allocated_bytes,within_limits";
        summary.WriteLine(title);
        Console.WriteLine(title);
        var passed = true;
        foreach (var group in rows.GroupBy(r => (r.Mode, r.Phase, r.Scenario)))
        {
            var arms = Variants.Select(v => group.Where(r => r.Variant == v).ToArray()).ToArray();
            double Q(int arm, double p) => Quantile(arms[arm].Select(r => r.GenerationMs), p);
            double Delta(int arm, double p) => 100 * (Q(arm, p) / Q(0, p) - 1);
            // The limits of issue 115: +10 % p95 and +15 % p99 per brick.
            int Over(double p, double limit) => Enumerable.Range(1, runs).Count(run =>
                Quantile(arms[1].Where(r => r.Run == run).Select(r => r.GenerationMs), p) >
                limit * Quantile(arms[0].Where(r => r.Run == run).Select(r => r.GenerationMs), p));
            var within = Delta(1, .95) <= 10 && Delta(1, .99) <= 15;
            passed &= within;
            var line = string.Create(CultureInfo.InvariantCulture,
                $"{group.Key.Mode},{group.Key.Phase},{group.Key.Scenario},{arms[0].Length},{Q(0, .5):F3},{Q(0, .95):F3},{Q(0, .99):F3},{Q(1, .5):F3},{Q(1, .95):F3},{Q(1, .99):F3},{Delta(1, .95):F1},{Delta(1, .99):F1},{Delta(2, .95):F1},{Delta(2, .99):F1},{Over(.95, 1.10)},{Over(.99, 1.15)},{Quantile(arms[0].Select(r => r.QueueMs), .95):F3},{Quantile(arms[1].Select(r => r.QueueMs), .95):F3},{arms[0].Average(r => r.Allocated):F0},{arms[1].Average(r => r.Allocated):F0},{within}");
            summary.WriteLine(line);
            Console.WriteLine(line);
        }
        Console.WriteLine(passed ? $"PASSED: all scenarios are within +10 % p95 and +15 % p99 ({workers} workers)."
            : "FAILED: at least one scenario exceeds +10 % p95 or +15 % p99.");
        return passed;
    }

    private static double Quantile(IEnumerable<double> values, double p)
    {
        var sorted = values.Order().ToArray();
        return sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
    }

    private static PlanetGeologyField Open2(ulong seed) => new(new(World, Planet, seed, PlanetGeologyField.GeneratorVersion,
        PlanetDensityField.TerrainSchemaVersion, 2, Geology.ParameterSha256, Radius), Geology);

    private static PlanetGeologyField Open3(ulong seed) => PlanetTerrainGenerator.CreateConnected(new(World, Planet, seed,
        PlanetGeologyField.ConnectedGeneratorVersion, PlanetDensityField.TerrainSchemaVersion, 2,
        Connected.ParameterSha256, Radius), Connected);

    // Bricks come from the relief and the carved fields themselves, not from fixed coordinates.
    private static Fixture[] Fixtures()
    {
        var result = new List<Fixture>();
        foreach (var seed in Seeds)
        {
            PlanetGeologyField v2 = Open2(seed), v3 = Open3(seed);
            var columns = new List<(LatticeBrick Key, long Ridge, long Main, long Tributary, long Total)>();
            for (var bz = -12; bz < 12; bz++)
            for (var bx = -8; bx < 8; bx++)
            {
                long ridge = 0, main = 0, tributary = 0, total = 0;
                for (var z = 0; z <= 32; z += 4)
                for (var x = 0; x <= 32; x += 4)
                {
                    var relief = v3.SampleConnectedRelief(new(bx * 32 + x, (long)Radius, bz * 32 + z));
                    ridge += relief.Ridge;
                    main += relief.MainValley;
                    if (relief.Ridge == 0 && relief.Tributary > relief.MainValley)
                        tributary += relief.Tributary;
                    total += relief.Ridge + relief.MainValley + relief.Tributary + relief.Cut;
                }
                long cx = bx * 32 + 16, cz = bz * 32 + 16;
                var elevation = v3.SampleConnectedRelief(new(cx, (long)Radius, cz)).Elevation / PlanetDensityField.UnitsPerCell;
                var y = (long)Math.Floor(Math.Sqrt(Radius * Radius - cx * cx - cz * cz)) + elevation;
                columns.Add((new LatticeCoordinate(cx, y, cz).Locate().Brick, ridge, main, tributary, total));
            }
            Take("ridge", columns.Where(c => c.Ridge > 0).OrderByDescending(c => c.Ridge).Select(c => c.Key));
            Take("main-valley", columns.Where(c => c.Main > 0).OrderByDescending(c => c.Main).Select(c => c.Key));
            Take("tributary", columns.Where(c => c.Tributary > 0).OrderByDescending(c => c.Tributary).Select(c => c.Key));
            Take("open", columns.Where(c => c.Total == 0).Select(c => c.Key));

            // The entrances of the WYU cave route lie on the +X side.
            var side = new List<(LatticeBrick Key, int Mouth)>();
            for (var bz = -4; bz < 4; bz++)
            for (var by = -4; by < 4; by++)
            {
                long cy = by * 32 + 16, cz = bz * 32 + 16;
                var key = new LatticeCoordinate((long)Math.Floor(Math.Sqrt(Radius * Radius - cy * cy - cz * cz)), cy, cz).Locate().Brick;
                side.Add((key, Math.Min(Mouth(v2, key), Mouth(v3, key))));
            }
            Take("cave-entrance", side.Where(s => s.Mouth > 0).OrderByDescending(s => s.Mouth).Select(s => s.Key));
            Take("cave-interior", side.Select(s => s.Key with { X = s.Key.X - 2 }));

            void Take(string scenario, IEnumerable<LatticeBrick> keys)
            {
                var selected = keys.Where(k => HasSurface(v2, k) && HasSurface(v3, k)).Take(KeysPerSeed).ToArray();
                if (selected.Length != KeysPerSeed)
                    throw new InvalidOperationException($"Seed {seed} has only {selected.Length} bricks for {scenario}.");
                result.AddRange(selected.Select(k => new Fixture(scenario, seed, k, v2, v3)));
            }
        }
        return [.. result];
    }

    // Carved openings within four cells below the natural surface.
    private static int Mouth(PlanetGeologyField field, LatticeBrick key)
    {
        var count = 0;
        for (var z = 0; z <= 32; z += 2)
        for (var y = 0; y <= 32; y += 2)
        for (var x = 0; x <= 32; x += 2)
        {
            var vertex = key.Vertex(x, y, z);
            if (field.SampleUncarvedDensity(vertex) is < 0 and > -4 * PlanetDensityField.UnitsPerCell && field.SampleDensity(vertex) >= 0)
                count++;
        }
        return count;
    }

    private static bool HasSurface(PlanetGeologyField field, LatticeBrick key)
    {
        bool solid = false, empty = false;
        for (var z = 0; z <= 32; z += 4)
        for (var y = 0; y <= 32; y += 4)
        for (var x = 0; x <= 32; x += 4)
        {
            if (field.SampleDensity(key.Vertex(x, y, z)) < 0)
                solid = true;
            else
                empty = true;
        }
        return solid && empty;
    }
}

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Groundwork.Physics.Bepu.Tests;

bool verify = args.Contains("--verify-only", StringComparer.Ordinal);
string? output = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--verify-only") continue;
    if (args[i] == "--output" && i + 1 < args.Length) { output = args[++i]; continue; }
    throw new ArgumentException("Usage: Groundwork.SolverPrototype [--verify-only] [--output path]");
}
var replays = new List<object>(); var measurements = new List<object>();
foreach (string scenario in SolverReplayHarness.Scenarios)
{
    using var first = new SolverReplayHarness(scenario);
    using var second = new SolverReplayHarness(scenario, reverse: true, renderRebase: false);
    string hash = first.ReplayHash(), repeat = second.ReplayHash();
    if (hash != repeat) throw new InvalidOperationException($"Replay mismatch: {scenario}");
    replays.Add(new { scenario, bodies = first.Bodies.Length, children = first.Bodies.Sum(b => b.Definition.Elements.Length), ticks = SolverReplayHarness.TickCount,
        hash, repeatedHash = repeat, first.Accepted, first.Paused, first.Held, first.RenderRebases, first.PhysicsOriginChanges,
        first.ScannedTriangles, first.TerrainSweeps, first.MaximumContacts, first.MaximumPoolBytes,
        finalCoreTick = first.Host.GlobalTick, finalBodyTick = first.Host.States[0].Tick });
    if (!verify)
    {
        var samples = new double[50000]; var allocations = new long[5]; var managedSamples = new long[5]; var pool = new long[5];
        var accepted = new int[5]; var held = new int[5]; var paused = new int[5];
        var outcomes = new int[50000]; var poolBefore = new long[5]; var poolAfter = new long[5];
        var tailPoolMinimum = Enumerable.Repeat(long.MaxValue, 5).ToArray(); var tailPoolMaximum = new long[5];
        for (int repetition = 0; repetition < 5; repetition++)
        {
            using var fixture = new SolverReplayHarness(scenario);
            for (int tick = 0; tick < 256; tick++) fixture.Advance(tick);
            poolBefore[repetition] = fixture.Host.Adapter.PoolCapacityBytes;
            _ = GC.GetAllocatedBytesForCurrentThread(); _ = Stopwatch.GetTimestamp();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 10000; tick++)
            {
                long start = Stopwatch.GetTimestamp(); var outcome = fixture.Advance(tick + 256); long end = Stopwatch.GetTimestamp();
                outcomes[repetition * 10000 + tick] = (int)outcome;
                samples[repetition * 10000 + tick] = (end - start) * 1_000_000_000d / Stopwatch.Frequency;
                if (tick >= 10000 - 1024)
                {
                    long capacity = fixture.Host.Adapter.PoolCapacityBytes;
                    tailPoolMinimum[repetition] = Math.Min(tailPoolMinimum[repetition], capacity);
                    tailPoolMaximum[repetition] = Math.Max(tailPoolMaximum[repetition], capacity);
                }
            }
            allocations[repetition] = GC.GetAllocatedBytesForCurrentThread() - before;
            managedSamples[repetition] = GC.GetTotalMemory(forceFullCollection: false); pool[repetition] = fixture.MaximumPoolBytes;
            poolAfter[repetition] = fixture.Host.Adapter.PoolCapacityBytes;
            accepted[repetition] = fixture.Accepted - 256; held[repetition] = fixture.Held; paused[repetition] = fixture.Paused;
        }
        string rawDirectory = Path.GetDirectoryName(Path.GetFullPath(output ?? "artifacts/solver-prototype/measurement.json"))!;
        Directory.CreateDirectory(rawDirectory);
        string rawName = scenario + "-samples.csv.gz";
        string rawPath = Path.Combine(rawDirectory, rawName);
        using (var file = File.Create(rawPath))
        using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
        using (var writer = new StreamWriter(gzip))
        {
            writer.WriteLine("repetition,inputTick,nanoseconds,status");
            for (int i = 0; i < samples.Length; i++)
                writer.WriteLine($"{i / 10000 + 1},{i % 10000 + 256},{samples[i].ToString("R", CultureInfo.InvariantCulture)},{outcomes[i]}");
        }
        string rawSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(rawPath)));
        Array.Sort(samples);
        measurements.Add(new { scenario, repetitions = 5, warmupTicks = 256, measuredTicksPerRepetition = 10000,
            unit = "nanoseconds per complete serialized fleet step", p50 = Percentile(samples, .50), p95 = Percentile(samples, .95),
            p99 = Percentile(samples, .99), max = samples[^1], callingThreadAllocatedBytes = allocations,
            sampledManagedProcessBytes = managedSamples, poolHighWaterBytes = pool, poolAfterWarmupBytes = poolBefore,
            poolAfterMeasuredRunBytes = poolAfter, final1024TickPoolMinimumBytes = tailPoolMinimum,
            final1024TickPoolMaximumBytes = tailPoolMaximum, rawSamples = new { file = rawName, sha256 = rawSha256, encoding = "gzip UTF-8 CSV", chronologicalSamples = samples.Length },
            accepted, held, paused });
    }
}
using var process = Process.GetCurrentProcess(); process.Refresh();
var report = new { schema = "groundwork.solver-prototype.v1", verifyOnly = verify,
    build = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
    configuration = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
    runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
    architecture = RuntimeInformation.ProcessArchitecture.ToString(), stopwatchFrequency = Stopwatch.Frequency,
    scope = "Single-owner opt-in local solver; full borrowed terrain geometry and centroid queries, cold solver reset, solve, late check, Core commit/observer/next BeginTick. No rendering, GPU, lifecycle changes or gameplay controller.",
    quantization = new { positionMeters = 1e-4, orientation = 1e-6, linearMomentumKgMetersPerSecond = 1e-4,
        angularMomentumKgMetersSquaredPerSecond = 1e-4, contactDepthMeters = 1e-4, contactNormal = 1e-6,
        rounding = "ties-to-even", encoding = "little-endian signed int64", digest = "SHA-256 of status, Core tick, terrain revision, ordered contacts and every committed body state" },
    notes = "Diagnostic observations, not approved time budgets. Allocations cover the complete serialized host including immutable Core publication states, not only the solver kernel. Timings include the occasional edit/republication and rejected/paused calls. The last 1024 pool capacity samples are taken after each stopwatch region. Shared process memory samples are not live incremental solver peaks. OS peaks include all fixtures, JIT, runtime and measurement arrays. Source commit/snapshot must accompany a development build whose assembly informational version identifies its base.",
    processHighWater = new { workingSetBytes = process.PeakWorkingSet64, pagedMemoryBytes = process.PeakPagedMemorySize64 },
    replays, measurements };
string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
if (output is not null)
{
    string path = Path.GetFullPath(output); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, json + Environment.NewLine);
}
Console.WriteLine(json);
static double Percentile(double[] sorted, double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];

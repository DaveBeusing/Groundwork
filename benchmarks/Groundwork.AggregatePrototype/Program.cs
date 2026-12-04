using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Groundwork.Voxels;
using Groundwork.Voxels.Tests;

bool verifyOnly = args.Contains("--verify-only", StringComparer.Ordinal);
string? outputPath = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--verify-only") continue;
    if (args[i] == "--output" && i + 1 < args.Length) { outputPath = args[++i]; continue; }
    throw new ArgumentException("Usage: Groundwork.AggregatePrototype [--verify-only] [--output path]");
}

var replays = new List<object>();
foreach (var scenario in AggregateReplayHarness.Scenarios)
{
    var first = new AggregateReplayHarness(scenario);
    var second = new AggregateReplayHarness(scenario, reverse: true, rebase: false);
    string hash = first.ReplayHash();
    string repeatedHash = second.ReplayHash();
    if (hash != repeatedHash) throw new InvalidOperationException($"Replay mismatch: {scenario}");
    if (first.MaximumQuaternionError > 1e-9) throw new InvalidOperationException($"Quaternion normalization: {scenario}");
    replays.Add(new { scenario, bodies = first.States.Length, elementsPerBody = first.Definitions[0].Elements.Length, ticks = AggregateReplayHarness.TickCount,
        hash, repeatedHash, maximumQuaternionError = first.MaximumQuaternionError,
        initialRotationalEnergyJoules = first.InitialEnergy, finalRotationalEnergyJoules = first.Energy(),
        relativeRotationalEnergyChange = (first.Energy() - first.InitialEnergy) / first.InitialEnergy, rebases = first.Rebases,
        finalSimulationTick = first.States[0].Tick, ownedPayloadEstimateBytes = first.OwnedPayloadBytes });
}

var timings = new List<object>();
var rebuilds = new List<object>();
if (!verifyOnly)
{
    foreach (var scenario in AggregateReplayHarness.Scenarios)
    {
        var samples = new double[50_000];
        var allocations = new long[5];
        var totalMemorySamples = new long[5];
        long ownedBytes = 0;
        for (int repetition = 0; repetition < 5; repetition++)
        {
            var fixture = new AggregateReplayHarness(scenario);
            for (int tick = 0; tick < 256; tick++) fixture.Advance(tick);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 10_000; tick++)
            {
                long start = Stopwatch.GetTimestamp();
                fixture.Advance(tick + 256);
                long end = Stopwatch.GetTimestamp();
                samples[repetition * 10_000 + tick] = (end - start) * 1_000_000_000d / Stopwatch.Frequency;
            }
            allocations[repetition] = GC.GetAllocatedBytesForCurrentThread() - before;
            totalMemorySamples[repetition] = GC.GetTotalMemory(forceFullCollection: false);
            ownedBytes = fixture.OwnedPayloadBytes;
            GC.KeepAlive(fixture);
        }
        Array.Sort(samples);
        timings.Add(new { scenario, warmupTicksPerRepetition = 256, repetitions = 5, ticksPerRepetition = 10_000,
            unit = "nanoseconds per fleet step", p50 = Percentile(samples, 0.50), p95 = Percentile(samples, 0.95), p99 = Percentile(samples, 0.99), max = samples[^1],
            warmedThreadAllocatedBytesPerRepetition = allocations, sampledGcTotalMemoryBytes = totalMemorySamples, ownedPayloadEstimateBytes = ownedBytes });
    }
    foreach (int parts in new[] { 1, 2, 64 })
    {
        var elements = Enumerable.Range(1, parts).Select(i => new AggregateElement((ulong)i, 2, new(i * 0.5, 0, 0), new(1, 2, 3), PlanetFlightOrientation.Identity)).ToArray();
        var connections = Enumerable.Range(1, parts - 1).Select(i => new AggregateConnection((ulong)i, (ulong)i + 1)).ToArray();
        for (int i = 0; i < 256; i++) Rebuild(elements, connections);
        var samples = new double[5_000];
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            Rebuild(elements, connections);
            samples[i] = (Stopwatch.GetTimestamp() - start) * 1_000_000_000d / Stopwatch.Frequency;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Array.Sort(samples);
        rebuilds.Add(new { elements = parts, iterations = samples.Length, unit = "nanoseconds per complete mass-property/topology rebuild",
            p50 = Percentile(samples, 0.50), p95 = Percentile(samples, 0.95), p99 = Percentile(samples, 0.99), max = samples[^1], warmedThreadAllocatedBytes = allocated });
    }
}
var memory = new List<object>();
foreach (var scenario in AggregateReplayHarness.Scenarios)
{
    long before = GC.GetAllocatedBytesForCurrentThread();
    var fixture = new AggregateReplayHarness(scenario);
    for (int tick = 0; tick < 256; tick++) fixture.Advance(tick);
    long constructorAndWarmupAllocated = GC.GetAllocatedBytesForCurrentThread() - before;
    memory.Add(new { scenario, fixtureOwnedPayloadEstimateBytes = fixture.OwnedPayloadBytes,
        constructorAnd256StepThreadAllocationUpperBoundBytes = constructorAndWarmupAllocated,
        interpretation = "Cumulative allocations during construction plus warmup bound incremental managed allocations of this measured prefix; includes temporary construction scratch. This is not a full replay live-memory peak or an approved budget." });
    GC.KeepAlive(fixture);
}
using var process = Process.GetCurrentProcess();
process.Refresh();
var processPeak = new { workingSetBytes = process.PeakWorkingSet64, pagedMemoryBytes = process.PeakPagedMemorySize64,
    interpretation = "Observed OS high-water marks for the entire executable lifetime up to report construction, including all fixtures, JIT, measurement arrays and runtime. Not fixture-incremental, not managed-only, not an approved budget." };
var report = new
{
    schema = "groundwork.aggregate-prototype.v1", verifyOnly,
    runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
    architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    build = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
    buildProvenance = "Assembly informational version identifies the Git base during uncommitted development; acceptance evidence must also record the final source commit or source snapshot digest.",
    configuration = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
    stopwatchFrequency = Stopwatch.Frequency,
    scope = "Fixed-step free rigid bodies; no contacts, terrain, fuel, adapter or gameplay controller.",
    quantization = new { positionMeters = 1e-6, quaternionComponents = 1e-10, momentum = 1e-9, rounding = "ties-to-even", byteOrder = "little-endian signed int64", digest = "SHA-256 of every authoritative tick", reproducibility = "same build/runtime/architecture only" },
    measurementNotes = "Diagnostic observations, not approved performance gates. Fleet-step timings include harness status/normalization checks; edit scenario includes one allocating rebuild. Payload estimate excludes object/array headers, references and shared infrastructure. GC.GetTotalMemory samples cover the managed process and are not process peak memory. Rebuild timings include validation, connectivity and publication allocations.",
    replays, timings, rebuilds, memory, processPeak
};
string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
if (outputPath is not null)
{
    string fullPath = Path.GetFullPath(outputPath);
    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
    File.WriteAllText(fullPath, json + Environment.NewLine);
}
Console.WriteLine(json);

static double Percentile(double[] sorted, double fraction) => sorted[(int)Math.Ceiling(fraction * sorted.Length) - 1];
static void Rebuild(AggregateElement[] elements, AggregateConnection[] connections)
{
    if (!AggregateConstruction.TryBuild(elements, connections, out var definitions, out var status)) throw new InvalidOperationException(status.ToString());
    GC.KeepAlive(definitions);
}

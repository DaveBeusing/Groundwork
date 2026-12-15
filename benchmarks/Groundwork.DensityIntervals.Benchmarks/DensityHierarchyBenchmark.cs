using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

internal static class DensityHierarchyBenchmark
{
    internal readonly record struct Bound(long Min, long Max)
    {
        internal bool Uniform => Max < 0 || Min >= 0;
    }
    // Derived bounds only: no retained density/material payload and no world authority.
    internal sealed class Bounds
    {
        internal readonly Bound[] Nodes;
        internal readonly string Identity;
        internal readonly uint Revision;
        private readonly Func<int, int, int, long> _source;
        internal bool Matches(Func<int, int, int, long> read) => ReferenceEquals(_source.Target, read.Target) && _source.Method == read.Method;
        internal long Loads;
        internal Bounds(Func<int, int, int, long> read, int level, string identity, uint revision)
        {
            _source = read; Identity = identity; Revision = revision; Nodes = new Bound[level == 8 ? 73 : level == 16 ? 9 : 1];
            if (level == 32) Nodes[0] = Build(read, 0, 0, 0, 32);
            if (level == 16) for (var z = 0; z < 2; z++) for (var y = 0; y < 2; y++) for (var x = 0; x < 2; x++)
                Nodes[1 + x + y * 2 + z * 4] = Build(read, x * 16, y * 16, z * 16, 16);
            if (level == 8) for (var z = 0; z < 4; z++) for (var y = 0; y < 4; y++) for (var x = 0; x < 4; x++)
                Nodes[9 + x + y * 4 + z * 16] = Build(read, x * 8, y * 8, z * 8, 8);
            if (level == 8) for (var z = 0; z < 2; z++) for (var y = 0; y < 2; y++) for (var x = 0; x < 2; x++)
            {
                var combined = new Bound(long.MaxValue, long.MinValue);
                for (var dz = 0; dz < 2; dz++) for (var dy = 0; dy < 2; dy++) for (var dx = 0; dx < 2; dx++)
                    combined = Union(combined, Nodes[9 + x * 2 + dx + (y * 2 + dy) * 4 + (z * 2 + dz) * 16]);
                Nodes[1 + x + y * 2 + z * 4] = combined;
            }
            if (level <= 16)
            {
                var combined = new Bound(long.MaxValue, long.MinValue);
                for (var i = 1; i < 9; i++) combined = Union(combined, Nodes[i]);
                Nodes[0] = combined;
            }
        }
        private static Bound Union(Bound a, Bound b) => new(Math.Min(a.Min, b.Min), Math.Max(a.Max, b.Max));
        private Bound Build(Func<int, int, int, long> read, int ox, int oy, int oz, int size)
        {
            long min = long.MaxValue, max = long.MinValue;
            for (var z = oz; z <= oz + size; z++) for (var y = oy; y <= oy + size; y++) for (var x = ox; x <= ox + size; x++)
            { var value = read(x, y, z); Loads++; min = Math.Min(min, value); max = Math.Max(max, value); }
            return new(min, max);
        }
        internal int Skip(int x, int y, int z, string identity, uint revision)
        {
            if (string.IsNullOrEmpty(identity) || revision == 0 || Identity != identity || Revision != revision || x is < 0 or >= 32 || y is < 0 or >= 32 || z is < 0 or >= 32) return 0;
            if (Nodes[0].Uniform) return 32 - x;
            if (Nodes.Length >= 9 && Nodes[1 + x / 16 + y / 16 * 2 + z / 16 * 4].Uniform) return 16 - x % 16;
            return Nodes.Length == 73 && Nodes[9 + x / 8 + y / 8 * 4 + z / 8 * 16].Uniform ? 8 - x % 8 : 0;
        }
    }
    private sealed record Walk(long Visits, long Loads, ulong[] Cells);
    private static Walk Traverse(Func<int, int, int, long> read, Func<int, int, int, ushort> material,
        Bounds? bounds, string identity, uint revision)
    {
        if (bounds is not null && !bounds.Matches(read)) bounds = null;
        var cells = new List<ulong>(); long visits = 0, loads = 0;
        Span<long> left = stackalloc long[4]; Span<long> right = stackalloc long[4];
        for (var z = 0; z < 32; z++) for (var y = 0; y < 32; y++)
        {
            var cached = false;
            for (var x = 0; x < 32;)
            {
                var skip = bounds?.Skip(x, y, z, identity, revision) ?? 0;
                if (skip > 0) { x += skip; cached = false; continue; }
                if (!cached) for (var face = 0; face < 4; face++) { left[face] = read(x, y + (face & 1), z + (face >> 1)); loads++; }
                byte code = 0;
                for (var face = 0; face < 4; face++)
                {
                    right[face] = read(x + 1, y + (face & 1), z + (face >> 1)); loads++;
                    if (left[face] < 0) code |= (byte)(1 << (face * 2));
                    if (right[face] < 0) code |= (byte)(1 << (face * 2 + 1));
                }
                visits++;
                if (code is not (0 or 255)) cells.Add((uint)(x + y * 32 + z * 1024) | ((ulong)code << 16) | ((ulong)material(x, y, z) << 24));
                right.CopyTo(left); cached = true; x++;
            }
        }
        return new(visits, loads, cells.ToArray());
    }
    private static void Equal(Walk a, Walk b)
    { if (!a.Cells.AsSpan().SequenceEqual(b.Cells)) throw new InvalidOperationException("Ordered regular-cell codes/materials differ."); }
    private static string Hash(ulong[] cells) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(cells.AsSpan())));
    internal static int Run(string[] args)
    {
        Verify();
        if (args is ["--hierarchy-verify"]) { VerifyCanonical(); Console.WriteLine("PASSED: hierarchy synthetic and canonical/mixed-LOD input parity controls; no performance qualification."); return 0; }
        if (args.Length != 3 || args[0] != "--hierarchy-benchmark" || args[1] != "--output")
            throw new ArgumentException("Use --hierarchy-verify or --hierarchy-benchmark --output <fresh-directory>.");
        var output = Path.GetFullPath(args[2]); if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Fresh output directory required.");
        Directory.CreateDirectory(output); var clock = Stopwatch.StartNew();
        var fixtures = Fixtures().ToArray();
        File.WriteAllText(Path.Combine(output, "environment.json"), JsonSerializer.Serialize(new { Stopwatch.Frequency,
            StartedUtc = DateTimeOffset.UtcNow, Runtime = RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription, Environment.ProcessorCount,
            BenchmarkSource = typeof(DensityHierarchyBenchmark).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            BenchmarkSha256 = FileHash(typeof(DensityHierarchyBenchmark).Assembly.Location), EngineSha256 = FileHash(typeof(PlanetBrickStore).Assembly.Location),
            Fixtures = fixtures.Select(f => new { f.Name, f.Source.Descriptor, f.Minimum }),
            Protocol = "8 paired alternating cold observations per level; separate warm pair alternates opposite cold order; each warm arm receives one immediately preceding untimed prime; common existing root proof untimed; cold=node build+walk+common generation; p95=p99=max at n8; 3-minute admission",
            RevisionSemantics = "Derived snapshot publication token only; edited immutable fixture uses token2, original token1; not a world-authoritative revision API",
            Scope = "Derived sampled bounds and regular cells only; no accelerated mesher/transition/collision/adaptive/GPU qualification", Gate = "20% fewer visits AND paired net cold/warm/update benefit; not established" }));
        using var rows = new StreamWriter(Path.Combine(output, "hierarchy.jsonl"));
        using var decisions = new StreamWriter(Path.Combine(output, "decisions.jsonl"));
        foreach (var fixture in fixtures)
        {
            if (clock.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("Hierarchy work admission stopped at three minutes.");
            var generation = Stopwatch.GetTimestamp();
            var store = new PlanetBrickStore(fixture.Source, PlanetBrickStore.BrickPayloadBytes, 1);
            if (!store.TryGenerate(fixture.Minimum)) throw new InvalidOperationException("Brick generation denied.");
            var generated = Stopwatch.GetTimestamp();
            using (var lease = store.TryAcquire(fixture.Minimum) ?? throw new InvalidOperationException("Missing canonical lease."))
            {
                var identity = JsonSerializer.Serialize(new { lease.Descriptor, lease.Key, fixture.Name });
                var revision = fixture.Name.Contains("edited", StringComparison.Ordinal) ? 2u : 1u;
                // Public benchmark API does not expose the store's existing uniform flag.
                // Derive the exact root once as common untimed verification; baseline gets the same existing whole-brick skip.
                var root = new Bounds(lease.ReadDensity, 32, identity, revision);
                var oracle = Traverse(lease.ReadDensity, lease.ReadMaterial, null, identity, revision);
                foreach (var level in new[] { 32, 16, 8 })
                {
                var coldPassed = 0; var warmPassed = 0;
                var buildTimes = new long[8]; var coldTimes = new long[8]; var warmTimes = new long[8];
                for (var iteration = 0; iteration < 8; iteration++)
                {
                    if (clock.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("Hierarchy work admission stopped at three minutes.");
                    Walk? baseline = null; long baselineTicks = 0;
                    void Baseline()
                    {
                        var begin = Stopwatch.GetTimestamp(); baseline = Traverse(lease.ReadDensity, lease.ReadMaterial, root, identity, revision);
                        baselineTicks = Stopwatch.GetTimestamp() - begin;
                    }
                    if (iteration % 2 == 0) Baseline();
                    var allocated = GC.GetAllocatedBytesForCurrentThread(); var start = Stopwatch.GetTimestamp();
                    var bounds = level == 32 ? root : new Bounds(lease.ReadDensity, level, identity, revision); var built = Stopwatch.GetTimestamp();
                    var buildAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    var cold = Traverse(lease.ReadDensity, lease.ReadMaterial, bounds, identity, revision); var traversed = Stopwatch.GetTimestamp();
                    var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated; Equal(oracle, cold);
                    if (iteration % 2 != 0) Baseline();
                    if (baseline is null) throw new InvalidOperationException("Missing paired baseline."); Equal(oracle, baseline);
                    // Finish the cold pair before either warm arm is primed. Warm order is
                    // independent of cold order, with exactly one immediate prime per arm.
                    var warmBaselineFirst = iteration % 2 != 0;
                    (Walk Result, long Ticks, long PrimeTicks, long Allocated) Warm(Bounds selected)
                    {
                        var primeBegin = Stopwatch.GetTimestamp();
                        var prime = Traverse(lease.ReadDensity, lease.ReadMaterial, selected, identity, revision);
                        var primeEnd = Stopwatch.GetTimestamp();
                        var before = GC.GetAllocatedBytesForCurrentThread(); var begin = Stopwatch.GetTimestamp();
                        var result = Traverse(lease.ReadDensity, lease.ReadMaterial, selected, identity, revision);
                        var ticks = Stopwatch.GetTimestamp() - begin; var allocation = GC.GetAllocatedBytesForCurrentThread() - before;
                        Equal(oracle, prime); Equal(oracle, result);
                        return (result, ticks, primeEnd - primeBegin, allocation);
                    }
                    var warmBaseline = default((Walk Result, long Ticks, long PrimeTicks, long Allocated));
                    if (warmBaselineFirst) warmBaseline = Warm(root);
                    var warm = Warm(bounds);
                    if (!warmBaselineFirst) warmBaseline = Warm(root);
                    bytes += warm.Allocated;
                    buildTimes[iteration] = built - start; coldTimes[iteration] = generated - generation + traversed - start; warmTimes[iteration] = warm.Ticks;
                    var reduction = baseline.Visits == 0 ? 0 : 1 - (double)cold.Visits / baseline.Visits;
                    if (reduction >= .2 && traversed - start < baselineTicks) coldPassed++;
                    if (reduction >= .2 && warm.Ticks < warmBaseline.Ticks) warmPassed++;
                    rows.WriteLine(JsonSerializer.Serialize(new { fixture.Name, level, iteration, BaselineFirst = iteration % 2 == 0, IdentitySha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity))),
                        Revision = revision, GenerationTicks = generated - generation, BuildTicks = built - start, ColdTraversalTicks = traversed - built,
                        ColdTotalTicks = generated - generation + traversed - start, WarmTraversalTicks = warm.Ticks,
                        WarmBaselineTicks = warmBaseline.Ticks, WarmBaselineFirst = warmBaselineFirst,
                        WarmCandidatePrimeTicks = warm.PrimeTicks, WarmBaselinePrimeTicks = warmBaseline.PrimeTicks,
                        cold.Visits, cold.Loads, BuildLoads = level == 32 ? 0 : bounds.Loads, BaselineVisits = baseline.Visits,
                        VisitReduction = reduction, BaselineTraversalTicks = baselineTicks, BaselineColdTotalTicks = generated - generation + baselineTicks,
                        MetadataPayloadBytes = bounds.Nodes.Length * 16, BuildAllocatedBytes = buildAllocated, AllocatedBytes = bytes,
                        CanonicalChargedBytes = store.ChargedPayloadBytes, OldPlusNewMetadataPayloadBytes = bounds.Nodes.Length * 32,
                        OutputSha256 = Hash(cold.Cells), RowColdGate = reduction >= .2 && traversed - start < baselineTicks,
                        RowWarmGate = reduction >= .2 && warm.Ticks < warmBaseline.Ticks,
                        UpdateScope = fixture.Name.Contains("edited", StringComparison.Ordinal) ? "full derived rebuild plus traversal of newly generated canonical edited payload; no incremental claim" : "not an update fixture",
                        Disposition = "DIAGNOSTIC ONLY: require consistent paired visit AND net cold/warm/update benefit; no production activation" }));
                    rows.Flush();
                }
                decisions.WriteLine(JsonSerializer.Serialize(new { fixture.Name, level, Samples = 8, ColdPassed = coldPassed, WarmPassed = warmPassed,
                    BuildTicks = Quantiles(buildTimes), ColdTotalTicks = Quantiles(coldTimes), WarmTraversalTicks = Quantiles(warmTimes),
                    UpdateRebuildTotalTicks = fixture.Name.Contains("edited", StringComparison.Ordinal) ? Quantiles(coldTimes) : null,
                    QuantileMethod = "nearest-rank n8: p95 and p99 equal maximum; not qualification",
                    Disposition = coldPassed == 8 && warmPassed == 8 ? "SCOPED_CANDIDATE_ONLY: independent controlled reproduction required" : "NO-GO",
                    Scope = "Declared fixture only; no percentile or production qualification; edited fixtures charge full rebuild" })); decisions.Flush();
                }
            }
            store.Evict(fixture.Minimum); if (store.ChargedPayloadBytes != 0) throw new InvalidOperationException("Lease/payload did not settle.");
        }
        return 0;
    }
    private static string FileHash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
    private static long[] Quantiles(long[] times)
    {
        var sorted = times.Order().ToArray(); return [sorted[(int)Math.Ceiling(sorted.Length * .5) - 1], sorted[(int)Math.Ceiling(sorted.Length * .95) - 1], sorted[(int)Math.Ceiling(sorted.Length * .99) - 1]];
    }
    private static IEnumerable<DensityIntervalBenchmark.Fixture> Fixtures()
    {
        foreach (var fixture in DensityIntervalBenchmark.Fixtures()) yield return fixture;
        var landform = new PlanetLandformRecipe(83, -777, 1253, new(61, 901), new(53, 503), new(23, 149), 19, 7, 19);
        var geology = new PlanetGeologyRecipe(landform, 4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);
        var relief = new PlanetConnectedRecipe(geology, 59, 5632, 4096, 2560, 1024);
        var descriptor = new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"), new("10213243-5465-7687-98a9-bacbdcedfe0f"),
            42, PlanetGeologyField.ConnectedGeneratorVersion, 1, 1, relief.ParameterSha256, 128);
        var field = PlanetTerrainGenerator.CreateConnected(descriptor, relief);
        yield return new("v3-connected", field, new(2, 0, 0));
        var type = typeof(PlanetBrickStore).Assembly.GetType("Groundwork.Voxels.VolumeEditOverlay", throwOnError: true)!;
        var overlay = (IPlanetBrickSource)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null, [field], null)!;
        var apply = type.GetMethod("Apply", BindingFlags.Instance | BindingFlags.NonPublic)!;
        overlay = (IPlanetBrickSource)apply.Invoke(overlay, [new VolumeBrushIntent(1, 1, 0, new LatticeCoordinate(95, -1, -1),
            new LatticeCoordinate(97, 1, 1), VolumeBrushOperation.Add, 21), 4096, (Action)(() => { }), null])!;
        overlay = (IPlanetBrickSource)apply.Invoke(overlay, [new VolumeBrushIntent(2, 2, 1, new LatticeCoordinate(97, 0, 0),
            new LatticeCoordinate(98, 1, 1), VolumeBrushOperation.Remove), 4096, (Action)(() => { }), null])!;
        // Existing overlay owns the complete ±4 refinement closure. Rebuild derived nodes
        // for every neighboring closed brick touched by this predeclared boundary fixture.
        for (var z = -1; z <= 0; z++) for (var y = -1; y <= 0; y++) for (var x = 2; x <= 3; x++)
            yield return new($"v3-edited-halo-{x}-{y}-{z}", overlay, new(x, y, z));
    }
    private static void VerifyCanonical()
    {
        var clock = Stopwatch.StartNew();
        foreach (var fixture in Fixtures().Where(f => f.Name is "v1-surface-42" or "v2-caves-42" or "v3-connected" or "v3-edited-halo-2-0-0"))
        {
            var revision = fixture.Name.Contains("edited", StringComparison.Ordinal) ? 2u : 1u;
            var store = new PlanetBrickStore(fixture.Source, 8L * PlanetBrickStore.BrickPayloadBytes, 16);
            var requests = new VolumeMeshRequest[8];
            for (var i = 0; i < requests.Length; i++)
            {
                if (clock.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("Canonical verification admission stopped at three minutes.");
                requests[i] = new(new(fixture.Minimum.X + (i & 1), fixture.Minimum.Y + (i >> 1 & 1), fixture.Minimum.Z + (i >> 2)), i == 0 ? 1 : 2);
                if (!store.TryGenerate(requests[i].Brick)) throw new InvalidOperationException("Verification generation rejected.");
                using var lease = store.TryAcquire(requests[i].Brick) ?? throw new InvalidOperationException("Verification lease missing.");
                var oracle = Traverse(lease.ReadDensity, lease.ReadMaterial, null, fixture.Name, revision);
                foreach (var level in new[] { 32, 16, 8 })
                    Equal(oracle, Traverse(lease.ReadDensity, lease.ReadMaterial, new Bounds(lease.ReadDensity, level, fixture.Name, revision), fixture.Name, revision));
            }
            // Exercise the existing unchanged mixed-LOD/seam implementation with the same canonical store.
            // This establishes valid extraction inputs, not an accelerated mesher or mesh timing result.
            using (var plan = VolumeMeshPlan.TryCreate(store, requests, 1, 1_000_000) ?? throw new InvalidOperationException("Mixed-LOD verification plan rejected."))
                _ = PlanetVolumeMesher.Build(plan, fixture.Minimum, 128L * 1024 * 1024) ?? throw new InvalidOperationException("Mixed-LOD verification mesh rejected.");
            foreach (var request in requests) store.Evict(request.Brick);
            if (store.ChargedPayloadBytes != 0) throw new InvalidOperationException("Canonical verification leases did not settle.");
        }
    }
    private static void Verify()
    {
        var oldRead = new SyntheticField(false); var replacement = new SyntheticField(true);
        var oldBounds = new Bounds(oldRead.Read, 8, "same-key", 1);
        Equal(Traverse(replacement.Read, SyntheticField.Material, null, "same-key", 1),
            Traverse(replacement.Read, SyntheticField.Material, oldBounds, "same-key", 1));
        foreach (var name in new[] { "positive", "zero", "negative", "interior", "boundary", "cave", "overhang" })
        {
            long Read(int x, int y, int z) => name switch { "positive" => 1, "zero" => 0, "negative" => -1,
                "interior" => x == 7 && y == 7 && z == 7 ? -1 : 1,
                "boundary" => x == 8 && y == 16 && z == 32 ? -1 : 1,
                "cave" => (x - 16) * (x - 16) + (y - 16) * (y - 16) + (z - 16) * (z - 16) < 49 ? 1 : -1,
                _ => y > 16 && x < 20 ? -1 : 1 };
            static ushort Material(int x, int y, int z) => (ushort)(1 + (x + y + z) % 7);
            var oracle = Traverse(Read, Material, null, "fixture", 1);
            foreach (var level in new[] { 32, 16, 8 })
            {
                var bounds = new Bounds(Read, level, "fixture", 1); Equal(oracle, Traverse(Read, Material, bounds, "fixture", 1));
                if (bounds.Loads != (level == 8 ? 46656 : level == 16 ? 39304 : 35937)) throw new InvalidOperationException("Unexpected bound construction sample count.");
                if (bounds.Nodes[0] != new Bounds(Read, 32, "fixture", 1).Nodes[0]) throw new InvalidOperationException("Child reduction changed exact closed root extrema.");
                if (bounds.Skip(0, 0, 0, "foreign", 1) != 0 || bounds.Skip(0, 0, 0, "fixture", 2) != 0 || bounds.Skip(-1, 0, 0, "fixture", 1) != 0)
                    throw new InvalidOperationException("Unknown identity/revision/range must fail open.");
                Equal(oracle, Traverse(Read, Material, bounds, "fixture", 2));
                if (new Bounds(Read, level, "fixture", 0).Skip(0, 0, 0, "fixture", 0) != 0) throw new InvalidOperationException("Unknown revision cannot admit a skip.");
                if (name == "boundary" && level == 8)
                    foreach (var x in new[] { 0, 1 }) foreach (var y in new[] { 1, 2 })
                        if (bounds.Nodes[9 + x + y * 4 + 3 * 16].Min != -1) throw new InvalidOperationException("Shared closed face sample was omitted.");
            }
        }
    }
    private sealed class SyntheticField(bool interior)
    {
        internal long Read(int x, int y, int z) => interior && x == 7 && y == 7 && z == 7 ? -1 : 1;
        internal static ushort Material(int x, int y, int z) => (ushort)(1 + (x + y + z) % 7);
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

return DensityIntervalBenchmark.Run(args);

internal static class DensityIntervalBenchmark
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly Guid World = new("00112233-4455-6677-8899-aabbccddeeff");
    private static readonly Guid Planet = new("10213243-5465-7687-98a9-bacbdcedfe0f");

    internal static int Run(string[] args)
    {
        if (args is ["--ray-verify"]) return DensityRayOracleProof.Verify();
        if (args is ["--ray-mesh-verify"]) return DensityRayMeshComparison.Run();
        if (args.Length > 0 && args[0] is "--hierarchy-verify" or "--hierarchy-benchmark")
            return DensityHierarchyBenchmark.Run(args);
        if (args is ["--help"])
        {
            Console.WriteLine("Usage: [--iterations N] [--warmup N] [--label TEXT] [--output DIRECTORY]");
            return 0;
        }
        var iterations = 12;
        var warmup = 1;
        var label = "unlabelled";
        var output = "density-interval-results";
        for (var index = 0; index < args.Length; index += 2)
        {
            if (index + 1 == args.Length)
                throw new ArgumentException("Every option requires a value.");
            switch (args[index])
            {
                case "--iterations": iterations = int.Parse(args[index + 1], CultureInfo.InvariantCulture); break;
                case "--warmup": warmup = int.Parse(args[index + 1], CultureInfo.InvariantCulture); break;
                case "--label": label = args[index + 1]; break;
                case "--output": output = args[index + 1]; break;
                default: throw new ArgumentException($"Unknown option {args[index]}.");
            }
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(iterations, 1000);
        ArgumentOutOfRangeException.ThrowIfNegative(warmup);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(warmup, 100);
        Directory.CreateDirectory(output);
        var fixtures = Fixtures();
        File.WriteAllText(Path.Combine(output, "environment.json"), JsonSerializer.Serialize(new
        {
            Schema = 1, Label = label, StartedUtc = DateTimeOffset.UtcNow, iterations, warmup,
            Runtime = RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), Environment.ProcessorCount,
            Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"), GCSettings.IsServerGC,
            Stopwatch.Frequency, EngineAssembly = typeof(PlanetDensityField).Assembly.FullName,
            Method = "One synchronous serial worker; no scheduler or queue. Queue wait is zero by construction. " +
                "CPU workload timings are Stopwatch elapsed wall times; process CPU time is also reported. " +
                "Cold means a new empty store per fixture, not a cold OS/JIT. Full sign scans and output hashes are outside the timed interval.",
            Fixtures = fixtures.Select(f => new { f.Name, f.Source.Descriptor.Seed, f.Source.Descriptor.GeneratorVersion,
                f.Source.Descriptor.ParameterSha256, f.Source.Descriptor.RadiusMeters, f.Minimum }).ToArray()
        }, Json));
        var samples = new List<Sample>();
        using var csv = new StreamWriter(Path.Combine(output, "samples.csv"));
        csv.WriteLine("label,iteration,warmup,fixture,seed,generator,total_ms,process_cpu_ms,brick_ms,plan_ms,mesh_ms,queue_wait_ms,skipped_mesh_bricks,brick_count,charged_brick_bytes,plan_bytes,returned_mesh_bytes,allocated_bytes,working_set_bytes,private_bytes,output_sha256");
        for (var iteration = -warmup; iteration < iterations; iteration++)
        {
            foreach (var fixture in fixtures)
            {
                var sample = Measure(fixture, iteration, label);
                samples.Add(sample);
                csv.WriteLine(sample.Csv());
                csv.Flush();
            }
            Console.WriteLine($"{label}: {(iteration < 0 ? "warmup" : "measured")} {iteration + 1}/{iterations}");
        }
        foreach (var iteration in samples.Where(s => s.Iteration >= 0).GroupBy(s => s.Iteration).ToArray())
        {
            var measured = iteration.ToArray();
            samples.Add(new(label, iteration.Key, "all-cold-cohort", 0, 0,
                measured.Sum(s => s.TotalMs), measured.Sum(s => s.ProcessCpuMs), measured.Sum(s => s.BrickMs),
                measured.Sum(s => s.PlanMs), measured.Sum(s => s.MeshMs), measured.Sum(s => s.Skipped),
                measured.Sum(s => s.Charged), measured.Sum(s => s.PlanBytes), measured.Sum(s => s.MeshBytes),
                measured.Sum(s => s.Allocated), measured.Max(s => s.WorkingSet), measured.Max(s => s.PrivateBytes),
                string.Join(':', measured.Select(s => s.Hash))));
        }
        using var summary = new StreamWriter(Path.Combine(output, "summary.csv"));
        summary.WriteLine("fixture,n,total_p50_ms,total_p95_ms,total_p99_ms,process_cpu_p50_ms,process_cpu_p95_ms,process_cpu_p99_ms,brick_p50_ms,brick_p95_ms,brick_p99_ms,plan_p50_ms,plan_p95_ms,plan_p99_ms,mesh_p50_ms,mesh_p95_ms,mesh_p99_ms,queue_wait_ms,skipped_mesh_bricks,charged_brick_bytes,returned_mesh_bytes,allocated_p95_bytes,working_set_max_bytes,private_max_bytes");
        foreach (var group in samples.Where(s => s.Iteration >= 0).GroupBy(s => s.Fixture))
        {
            var measured = group.ToArray();
            var timings = new[] { Quantiles(measured.Select(s => s.TotalMs)), Quantiles(measured.Select(s => s.ProcessCpuMs)), Quantiles(measured.Select(s => s.BrickMs)),
                Quantiles(measured.Select(s => s.PlanMs)), Quantiles(measured.Select(s => s.MeshMs)) };
            summary.WriteLine(string.Join(',', new[] { group.Key, measured.Length.ToString(CultureInfo.InvariantCulture) }
                .Concat(timings.SelectMany(q => q.Select(Number)))
                .Concat(new[] { "0", Number(measured[0].Skipped), Number(measured[0].Charged), Number(measured[0].MeshBytes),
                    Number(Quantiles(measured.Select(s => (double)s.Allocated))[1]), Number(measured.Max(s => s.WorkingSet)),
                    Number(measured.Max(s => s.PrivateBytes)) })));
            if (measured.Select(s => s.Hash).Distinct().Count() != 1)
                throw new InvalidOperationException($"Non-deterministic output for {group.Key}.");
        }
        return 0;
    }

    private static Sample Measure(Fixture fixture, int iteration, string label)
    {
        var requests = new VolumeMeshRequest[8];
        for (var i = 0; i < requests.Length; i++)
            requests[i] = new(new(fixture.Minimum.X + (i & 1), fixture.Minimum.Y + ((i >> 1) & 1),
                fixture.Minimum.Z + (i >> 2)), i == 0 ? 1 : 2);
        using var process = Process.GetCurrentProcess();
        var cpuStart = process.TotalProcessorTime;
        var allocatedStart = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        var store = new PlanetBrickStore(fixture.Source, 8L * PlanetBrickStore.BrickPayloadBytes, 16);
        foreach (var request in requests)
            if (!store.TryGenerate(request.Brick))
                throw new InvalidOperationException("Cold brick admission failed.");
        var generated = Stopwatch.GetTimestamp();
        using var plan = VolumeMeshPlan.TryCreate(store, requests, 1, 1_000_000) ??
            throw new InvalidOperationException("Plan admission failed.");
        var planned = Stopwatch.GetTimestamp();
        var mesh = PlanetVolumeMesher.Build(plan, fixture.Minimum, 128L * 1024 * 1024) ??
            throw new InvalidOperationException("Mesh admission failed.");
        var finished = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedStart;
        var cpuMs = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
        process.Refresh();
        var workingSet = process.WorkingSet64;
        var privateBytes = process.PrivateMemorySize64;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> encoded = stackalloc byte[sizeof(long)];
        var skipped = 0;
        foreach (var request in requests)
        {
            using var brick = store.TryAcquire(request.Brick) ?? throw new InvalidOperationException("Missing brick.");
            var solid = brick.ReadDensity(0, 0, 0) < 0;
            var uniform = true;
            for (var z = 0; z < PlanetBrickStore.VertexEdge; z++)
            for (var y = 0; y < PlanetBrickStore.VertexEdge; y++)
            for (var x = 0; x < PlanetBrickStore.VertexEdge; x++)
            {
                var density = brick.ReadDensity(x, y, z);
                uniform &= (density < 0) == solid;
                BinaryPrimitives.WriteInt64LittleEndian(encoded, density);
                hash.AppendData(encoded);
                if (x < 32 && y < 32 && z < 32)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(encoded, brick.ReadMaterial(x, y, z));
                    hash.AppendData(encoded[..sizeof(ushort)]);
                }
            }
            if (uniform)
                skipped++;
        }
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(plan.Identity));
        foreach (var triangle in mesh.Triangles)
        {
            HashVertex(hash, triangle.A);
            HashVertex(hash, triangle.B);
            HashVertex(hash, triangle.C);
            hash.AppendData([triangle.IsTransition ? (byte)1 : (byte)0]);
        }
        var result = new Sample(label, iteration, fixture.Name, fixture.Source.Descriptor.Seed,
            fixture.Source.Descriptor.GeneratorVersion, Milliseconds(finished - started), cpuMs,
            Milliseconds(generated - started), Milliseconds(planned - generated), Milliseconds(finished - planned),
            skipped, store.ChargedPayloadBytes, plan.MetadataPayloadBytes,
            (long)mesh.Triangles.Length * PlanetVolumeMesher.TrianglePayloadBytes, allocated, workingSet, privateBytes,
            Convert.ToHexStringLower(hash.GetHashAndReset()));
        plan.Dispose();
        foreach (var request in requests)
            store.Evict(request.Brick);
        if (store.ChargedPayloadBytes != 0)
            throw new InvalidOperationException("Brick payload did not settle.");
        return result;
    }

    private static void HashVertex(IncrementalHash hash, VolumeVertex vertex)
    {
        Span<byte> bytes = stackalloc byte[26];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, vertex.Position.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[4..], vertex.Position.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..], vertex.Position.Z);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[12..], vertex.Normal.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[16..], vertex.Normal.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[20..], vertex.Normal.Z);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[24..], vertex.Material);
        hash.AppendData(bytes);
    }

    internal static Fixture[] Fixtures()
    {
        var result = new List<Fixture>();
        foreach (var seed in new ulong[] { 0, 42, ulong.MaxValue })
        {
            var landform = new PlanetLandformRecipe(1024, -513, 1281,
                new(192, 1537), new(96, 1025), new(24, 193), 48, 7, 19);
            var descriptor = new PlanetDescriptor(World, Planet, seed, 1, 1, 1, landform.ParameterSha256, 128);
            var field = new PlanetDensityField(descriptor, landform);
            result.Add(new($"v1-surface-{seed}", field, new(3, -1, -1)));
            result.Add(new($"v1-inside-{seed}", field, new(-1, -1, -1)));
            result.Add(new($"v1-outside-{seed}", field, new(6, -1, -1)));
            result.Add(new($"v1-edge-{seed}", field, new(2, 2, -1)));
            result.Add(new($"v1-corner-{seed}", field, new(1, 1, 1)));
            var geology = new PlanetGeologyRecipe(landform, 4, 92, 19, 1, 7, 0,
                8, 104, 65536, 65536, 21, 22, 24, 26);
            var geologyDescriptor = new PlanetDescriptor(World, Planet, seed, 2, 1, 1, geology.ParameterSha256, 128);
            result.Add(new($"v2-caves-{seed}", new PlanetGeologyField(geologyDescriptor, geology), new(2, -1, -1)));
        }
        return [.. result];
    }

    private static double[] Quantiles(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return [sorted[(int)Math.Ceiling(sorted.Length * 0.50) - 1],
            sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1], sorted[(int)Math.Ceiling(sorted.Length * 0.99) - 1]];
    }
    private static double Milliseconds(long ticks) => ticks * 1000d / Stopwatch.Frequency;
    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    internal sealed record Fixture(string Name, IPlanetBrickSource Source, LatticeBrick Minimum);
    private sealed record Sample(string Label, int Iteration, string Fixture, ulong Seed, uint Generator,
        double TotalMs, double ProcessCpuMs, double BrickMs, double PlanMs, double MeshMs,
        int Skipped, long Charged, long PlanBytes, long MeshBytes, long Allocated, long WorkingSet, long PrivateBytes, string Hash)
    {
        internal string Csv() => string.Join(',', new[] { Label.Replace(',', '_'), Number(Iteration), Iteration < 0 ? "1" : "0",
            Fixture, Seed.ToString(CultureInfo.InvariantCulture), Number(Generator), Number(TotalMs), Number(ProcessCpuMs),
            Number(BrickMs), Number(PlanMs), Number(MeshMs), "0", Number(Skipped), "8", Number(Charged), Number(PlanBytes),
            Number(MeshBytes), Number(Allocated), Number(WorkingSet), Number(PrivateBytes), Hash });
    }
}

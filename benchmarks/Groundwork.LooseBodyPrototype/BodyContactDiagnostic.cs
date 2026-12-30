using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

/// <summary>Times a real heap: 1,024 rocks that came to rest on each other and 128 smooth rocks that fall on them.
/// A comparison on the running machine, not a qualification.</summary>
internal static class BodyContactDiagnostic
{
    private const int Repetitions = 3, MeasuredTicks = 2000, BootstrapLimit = 20_000;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal static int Run(string output)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        var runs = new List<object>(); var hashes = new HashSet<string>();
        bool passed = true;
        for (int repetition = 1; repetition <= Repetitions; repetition++)
        {
            using var host = new FleetHost("mixed-lod-plane", bodyContacts: true);
            int bootstrap = 0;
            while (host.Fleet.Statistics.Sleeping < LooseBodyFleet.MaximumSleeping)
            {
                int free = Math.Min(LooseBodyFleet.MaximumActive, LooseBodyFleet.MaximumSleeping - host.Fleet.Statistics.Bodies);
                if (host.Fleet.Statistics.Active == 0 && free > 0) Drop(host, free, new(.25, .8, .2));
                host.Advance(enforceWorkload: false);
                if (++bootstrap > BootstrapLimit) break;
            }
            int resting = host.Fleet.Statistics.Sleeping;
            Drop(host, LooseBodyFleet.MaximumActive, new(.25, 0, .2));
            var prepare = new double[MeasuredTicks]; int held = 0, dropped = 0, contacts = 0, mostContacts = 0, leastActive = int.MaxValue, sweeps = 0;
            long allocated = 0; double overlap = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            FleetVerificationHash.Begin(hash);
            for (int tick = 0; tick < MeasuredTicks; tick++)
            {
                var stats = host.Advance(enforceWorkload: false);
                prepare[tick] = host.PrepareNanoseconds / 1e6;
                if (tick >= 60) allocated += host.PrepareAllocatedBytes;
                held += stats.HeldBodies; dropped += stats.DroppedBodyContacts; contacts += stats.BodyContacts;
                mostContacts = Math.Max(mostContacts, stats.BodyContacts); leastActive = Math.Min(leastActive, stats.Active);
                sweeps = Math.Max(sweeps, stats.Sweeps);
                if (tick % 100 == 0) overlap = Math.Max(overlap, Overlap(host.Snapshot.AsSpan(0, stats.Bodies)));
                FleetVerificationHash.AppendTick(hash, tick, stats, host.Snapshot);
            }
            hashes.Add(Convert.ToHexStringLower(hash.GetHashAndReset()));
            Array.Sort(prepare);
            double P(double share) => prepare[(int)Math.Ceiling(share * prepare.Length) - 1];
            bool valid = resting == LooseBodyFleet.MaximumSleeping && allocated == 0;
            passed &= valid;
            var run = new { repetition, bootstrapTicks = bootstrap, resting, leastActive, meanContacts = contacts / (double)MeasuredTicks, mostContacts,
                droppedContacts = dropped, heldBodyTicks = held, mostSweeps = sweeps, deepestOverlapShare = overlap, allocatedBytes = allocated,
                prepareMilliseconds = new { p50 = P(.5), p95 = P(.95), p99 = P(.99), max = prepare[^1] },
                endActive = host.Fleet.Statistics.Active, endSleeping = host.Fleet.Statistics.Sleeping };
            runs.Add(run);
            Console.Error.WriteLine(JsonSerializer.Serialize(run));
        }
        passed &= hashes.Count == 1;
        File.WriteAllText(output, JsonSerializer.Serialize(new { schema = "wp18-body-contacts-v1", measuredTicks = MeasuredTicks,
            storageBytes = LooseBodyFleet.BodyContactStorageBytes, processors = Environment.ProcessorCount, deterministic = hashes.Count == 1, hashes, runs,
            limitation = "Diagnostic comparison on this machine. Not a WP18 qualification." },
            Indented));
        return passed ? 0 : 1;
    }

    private static void Drop(FleetHost host, int count, LooseSphereSettings settings)
    {
        // Eight by eight rocks in each layer, high enough to clear the heap.
        for (int i = 0; i < count; i++)
        {
            double x = (i % 8 - 3.5) * .55 + i * .0007, y = (i / 8 % 8 - 3.5) * .55 - i * .0005;
            FleetHost.Check(host.Fleet.TryQueueAdd(new(new(x, y, 38 + i / 64 * .6), Quaternion.Identity, default, new(0, 0, 1)), settings, out _), "Heap rock");
        }
    }

    private static double Overlap(ReadOnlySpan<LooseBodySnapshot> bodies)
    {
        double deepest = 0;
        for (int i = 0; i < bodies.Length; i++)
            for (int j = 0; j < i; j++)
            {
                PlanetVector a = bodies[i].State.Position, b = bodies[j].State.Position;
                double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
                deepest = Math.Max(deepest, 1 - Math.Sqrt(x * x + y * y + z * z) / (bodies[i].Settings.Radius + bodies[j].Settings.Radius));
            }
        return deepest;
    }
}

using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

/// <summary>Isolated normal-GC full-writer controls; never substitutes a WP18 qualification gate.</summary>
internal static class WriterAllocationControls
{
    private const int WarmupTicks = 256, Pairs = 64, RowsPerScenario = Pairs * 2;
    private static readonly string[] Scenarios = ["mixed-lod-plane", "mixed-lod-slope-wall"];
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IncludeFields = true };
    private static bool Expired(long started) => Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(80);

    internal struct Row
    {
        public int Pair;
        public bool PositiveControl, Started, Completed;
        public long FullBefore, FullAfter, FullWriterAllocatedBytes, OriginalPrepareAllocatedBytes;
        public int ManagedThreadBefore, ManagedThreadAfter;
        public uint OsThreadBefore, OsThreadAfter;
        public int Gc0Before, Gc1Before, Gc2Before, Gc0After, Gc1After, Gc2After;
        public LooseBodyFleetStatistics Statistics;
        public int SuccessfulActiveStateChanges, SuccessfulActiveUnchanged, NewActiveAdoptions;
    }

    internal sealed class ScenarioResult
    {
        public string Scenario { get; init; } = "";
        public string PublicationProfile { get; set; } = "";
        public int WarmedTicks { get; set; }
        public int StartedRows { get; set; }
        public int CompletedRows { get; set; }
        public int NormalZeroRows { get; set; }
        public int PositiveDetectedRows { get; set; }
        public bool TimedOut { get; set; }
        public string? Failure { get; set; }
        public bool Complete { get; set; }
        public bool Passed { get; set; }
        public Row[] Rows { get; } = new Row[RowsPerScenario];
        internal byte[]?[] Retained { get; } = new byte[]?[Pairs];
    }

    // The returned object escapes into the preallocated root array and remains alive through all measurements.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] RetainedPositive() => new byte[40];

    internal static int Run(string output)
    {
        string full = Path.GetFullPath(output);
        if (File.Exists(full)) throw new IOException("Fresh writer control output required.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        long started = Stopwatch.GetTimestamp();
        var results = new ScenarioResult[Scenarios.Length];
        // Preallocate every observation row and retention slot before any measured writer call.
        for (int i = 0; i < Scenarios.Length; i++)
        {
            results[i] = new ScenarioResult { Scenario = Scenarios[i] };
        }
        var warmPositive = RetainedPositive();
        for (int scenarioIndex = 0; scenarioIndex < results.Length; scenarioIndex++)
        {
            var result = results[scenarioIndex];
            if (Expired(started)) { result.TimedOut = true; break; }
            try
            {
                using var host = new FleetHost(result.Scenario);
                result.PublicationProfile = host.PublicationProfile;
                for (; result.WarmedTicks < WarmupTicks && !Expired(started); result.WarmedTicks++) host.Advance();
                for (int pair = 0; pair < Pairs && !Expired(started); pair++)
                    for (int arm = 0; arm < 2 && !Expired(started); arm++)
                    {
                        ref var row = ref result.Rows[result.StartedRows++];
                        row.Pair = pair; row.PositiveControl = arm == 1; row.Started = true;
                        row.ManagedThreadBefore = Environment.CurrentManagedThreadId;
                        row.OsThreadBefore = AllocationDiagnostic.OsThreadId();
                        row.Gc0Before = GC.CollectionCount(0); row.Gc1Before = GC.CollectionCount(1); row.Gc2Before = GC.CollectionCount(2);
                        row.FullBefore = GC.GetAllocatedBytesForCurrentThread();
                        try
                        {
                            row.Statistics = host.Advance();
                            if (row.PositiveControl) result.Retained[pair] = RetainedPositive();
                            row.Completed = true;
                        }
                        finally
                        {
                            row.FullAfter = GC.GetAllocatedBytesForCurrentThread();
                            row.FullWriterAllocatedBytes = row.FullAfter - row.FullBefore;
                            row.OriginalPrepareAllocatedBytes = host.PrepareAllocatedBytes;
                            row.ManagedThreadAfter = Environment.CurrentManagedThreadId;
                            row.OsThreadAfter = AllocationDiagnostic.OsThreadId();
                            row.Gc0After = GC.CollectionCount(0); row.Gc1After = GC.CollectionCount(1); row.Gc2After = GC.CollectionCount(2);
                            row.SuccessfulActiveStateChanges = host.SuccessfulActiveStateChanges;
                            row.SuccessfulActiveUnchanged = host.SuccessfulActiveUnchanged;
                            row.NewActiveAdoptions = host.NewActiveAdoptions;
                        }
                        if (row.Completed) result.CompletedRows++;
                    }
                result.TimedOut = Expired(started);
            }
            catch (Exception exception)
            {
                result.Failure = exception.GetType().FullName + ": " + exception.Message;
                result.TimedOut = Expired(started);
            }
            // The using-scoped host has now completed cleanup (or reported its failure).
            result.TimedOut |= Expired(started);
            bool allRowsValid = true;
            foreach (ref readonly var row in result.Rows.AsSpan(0, result.StartedRows))
            {
                bool writerValid = row.Completed && row.OriginalPrepareAllocatedBytes == 0 &&
                    row.ManagedThreadBefore == row.ManagedThreadAfter && row.OsThreadBefore == row.OsThreadAfter &&
                    row.Statistics.Active == 128 && row.Statistics.Sleeping == 1024 && row.Statistics.Sweeps is >= 128 and <= 256 &&
                    row.Statistics.HeldBodies == 0 && row.Statistics.CachedHolds == 0 &&
                    row.SuccessfulActiveStateChanges == 128 && row.SuccessfulActiveUnchanged == 0 && row.NewActiveAdoptions == 0;
                if (!row.PositiveControl && row.FullWriterAllocatedBytes == 0) result.NormalZeroRows++;
                if (row.PositiveControl && row.FullWriterAllocatedBytes >= 64) result.PositiveDetectedRows++;
                allRowsValid &= writerValid && (row.PositiveControl ? row.FullWriterAllocatedBytes >= 64 : row.FullWriterAllocatedBytes == 0);
            }
            result.TimedOut |= Expired(started);
            result.Complete = result.WarmedTicks == WarmupTicks && result.CompletedRows == RowsPerScenario &&
                !result.TimedOut && result.Failure is null;
            result.Passed = result.Complete && allRowsValid && result.NormalZeroRows == Pairs && result.PositiveDetectedRows == Pairs;
            if (result.TimedOut || result.Failure is not null) break;
        }
        var environment = new
            {
                runtime = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                serverGc = System.Runtime.GCSettings.IsServerGC,
                binarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location))),
                voxelsBinarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(VolumePhysicsRead).Assembly.Location)))
            };
        bool timedOut = Expired(started) || Array.Exists(results, static result => result.TimedOut);
        bool passed = !timedOut && Array.TrueForAll(results, static result => result.Passed);
        var report = new
        {
            schema = "wp18-full-writer-allocation-controls-v1", diagnostic = true, normalGc = true,
            status = passed ? "PASSED" : "CHANGES REQUIRED", timedOut,
            complete = !timedOut && Array.TrueForAll(results, static result => result.Complete),
            cooperativeDeadlineSeconds = 80, warmupTicks = WarmupTicks, pairsPerScenario = Pairs,
            environment,
            results,
            measurement = "FullBefore immediately precedes ordinary FleetHost.Advance; FullAfter follows that complete writer including publication, adoption, observer, snapshot and next BeginTick. The positive arm additionally creates one retained byte[40] after Advance inside this same bracket. OriginalPrepareAllocatedBytes is copied unchanged from Advance. No row, positive or negative delta is removed, clamped or subtracted. GC/thread metadata is outside the full bracket.",
            positiveControl = "One no-inline new byte[40] escapes into preallocated roots per positive row and stays retained through every scenario measurement. At least64 raw bytes are required; all actual values are retained. The normal arm requires exactly0 full-writer bytes and both arms exactly0 original Prepare bytes.",
            ordering = "Each pair runs normal then positive on the same host's consecutive ordinary ticks. This verifies counter sensitivity and writer observations; the arms are not a same-state timing or causality comparison.",
            fullWp18Qualification = "BLOCKED",
            limitations = "Only64 control pairs after256 normal warmup ticks per scenario. No EventPipe, forced collection, NoGC or counter adjustment. This is not a five-by10000 timing/sequence, memory-peak, edit/coverage, live/playback, package or runtime gate approval. Cooperative checks cannot preempt synchronous constructor/Advance; parent must enforce an absolute hard timeout. Unstarted default rows remain in the report with Started=false; partial rows remain with Completed=false."
        };
        // Every measured positive remains live through all measurements and report serialization.
        using (var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write)) JsonSerializer.Serialize(stream, report, Options);
        GC.KeepAlive(results); GC.KeepAlive(warmPositive);
        Console.WriteLine($"Writer allocation controls: {(passed ? "PASSED" : "CHANGES REQUIRED")}; {full}");
        return passed ? 0 : 2;
    }
}

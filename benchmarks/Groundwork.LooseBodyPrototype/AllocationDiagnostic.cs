using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

/// <summary>Preallocated observation storage. All metadata probes and formatting are outside A0..A5.</summary>
internal struct AllocationSample
{
    public ulong Tick;
    public long A0, A1, A2, A3, A4, A5;
    public long QpcBefore, QpcAfter;
    public int Gc0Before, Gc1Before, Gc2Before, Gc0After, Gc1After, Gc2After;
    public int ManagedThreadBefore, ManagedThreadAfter;
    public uint OsThreadBefore, OsThreadAfter;
    public double PrepareNanoseconds;
    public long FullStepAllocatedBytes;
    public LooseBodyFleetStatistics Statistics;
    public bool BoundaryComplete, StepCompleted, NativeContextEnabled;
    public RuntimeAllocationContext.NativeSnapshot NativeBefore, NativeAfter;
    public readonly long LegacyDelta => A5 - A0;
}

internal static class AllocationDiagnostic
{
    private const int WarmupTicks = 256, MeasuredTicks = 10000;
    private static readonly JsonSerializerOptions ReportOptions = new() { WriteIndented = true, IncludeFields = true };
    private static readonly string[] Scenarios = ["mixed-lod-plane", "mixed-lod-slope-wall"];
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(90);
    internal static bool Expired(long started) => Stopwatch.GetElapsedTime(started) >= Deadline;

    internal static void Run(string output, bool captureRuntimeContext = false)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        Directory.CreateDirectory(directory);
        var observations = new List<object>(Scenarios.Length);
        long processStarted = Stopwatch.GetTimestamp();
        bool timedOut = false, allComplete = true;
        foreach (string scenario in Scenarios)
        {
            if (Expired(processStarted)) { timedOut = true; break; }
            // Fixed capacity is allocated before fixture creation, warmup and the measured loop.
            var samples = new AllocationSample[MeasuredTicks];
            int count = 0, warmed = 0;
            string? error = null;
            using var fixture = new FleetHost(scenario);
            string? locator=null;
            if(captureRuntimeContext)
            {
                if(!RuntimeAllocationContext.TryCreate(out var probe,out var reason))
                {
                    observations.Add(new { scenario, complete=false, contextLocatorFailure=reason });
                    allComplete=false;
                    break;
                }
                fixture.AllocationContextProbe=probe;
                locator=probe!.LocatorReport;
            }
            for (; warmed < WarmupTicks; warmed++)
            {
                if (Expired(processStarted)) { timedOut = true; break; }
                var warmup = default(AllocationSample);
                fixture.AdvanceAllocationDiagnostic(ref warmup);
            }
            if (!timedOut)
            {
                for (; count < samples.Length; count++)
                {
                    if (Expired(processStarted)) { timedOut = true; break; }
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    try { fixture.AdvanceAllocationDiagnostic(ref samples[count]); }
                    catch (Exception exception)
                    {
                        samples[count].FullStepAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
                        error = exception.GetType().FullName + ": " + exception.Message;
                        count++;
                        break;
                    }
                    samples[count].FullStepAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
                }
            }
            string name = scenario + "-allocation-stages.csv.gz";
            string path = Path.Combine(directory, name);
            WriteRows(path, samples.AsSpan(0, count));
            long legacy = 0, full = 0, a01 = 0, a12 = 0, a23 = 0, a34 = 0, a45 = 0;
            int nonzero = 0, positive = 0, negative = 0, gcOverlaps = 0, threadChanges = 0, incomplete = 0;
            long held = 0, cached = 0, logical = 0, executed = 0;
            foreach (ref readonly var row in samples.AsSpan(0, count))
            {
                if (!row.BoundaryComplete) { incomplete++; continue; }
                legacy += row.LegacyDelta; full += row.FullStepAllocatedBytes;
                a01 += row.A1 - row.A0; a12 += row.A2 - row.A1; a23 += row.A3 - row.A2;
                a34 += row.A4 - row.A3; a45 += row.A5 - row.A4;
                if (row.LegacyDelta != 0) nonzero++;
                if (row.LegacyDelta > 0) positive++;
                if (row.LegacyDelta < 0) negative++;
                if (row.LegacyDelta != 0 && (row.Gc0Before != row.Gc0After || row.Gc1Before != row.Gc1After ||
                    row.Gc2Before != row.Gc2After)) gcOverlaps++;
                if (row.ManagedThreadBefore != row.ManagedThreadAfter || row.OsThreadBefore != row.OsThreadAfter) threadChanges++;
                held += row.Statistics.HeldBodies; cached += row.Statistics.CachedHolds;
                logical += row.Statistics.Sweeps; executed += row.Statistics.ExecutedSweeps;
            }
            observations.Add(new
            {
                scenario, captureRuntimeContext, locator, repetitions = 1, warmupTicks = warmed, measuredTicksPerRepetition = count,
                complete = warmed == WarmupTicks && count == MeasuredTicks && error is null && incomplete == 0,
                error, diagnostic = true, physicsPrepareAllocatedBytes = new[] { legacy }, callingThreadAllocatedBytes = new[] { full },
                allocationStageBytes = new { beforeRead = a01, readAdmission = a12, fleetPrepare = a23, readCompletion = a34, elapsedConversion = a45 },
                nonzeroAllocationTicks = nonzero, positiveAllocationTicks = positive, negativeAllocationTicks = negative,
                nonzeroTicksOverlappingCollectionCounters = gcOverlaps, threadChanges, incompleteBoundaries = incomplete,
                heldBodyTicks = held, totalCachedHolds = cached, totalLogicalSweeps = logical, totalExecutedSweeps = executed,
                fixture.BootstrapTicks, fixture.QuietSleepersVerified,
                raw = new { file = name, sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), chronologicalSamples = count },
                interpretation = "Diagnostic observations only. Correlation with collection counters does not establish allocation or bookkeeping causation; unchanged counters do not exclude an already-running background collection. No subtraction, clamping or filtering of nonzero/negative deltas."
            });
            allComplete &= warmed == WarmupTicks && count == MeasuredTicks && error is null && incomplete == 0;
            if (timedOut || error is not null) break;
        }
        var report = new
        {
            schema = "wp18-loose-body-allocation-diagnostic-v1", allocationDiagnostic = true, diagnostic = true, verifyOnly = false,
            environment = new { os = RuntimeInformation.OSDescription, runtime = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(), serverGc = System.Runtime.GCSettings.IsServerGC,
                processors = Environment.ProcessorCount, stopwatchFrequency = Stopwatch.Frequency,
                binarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location))),
                voxelsBinarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(VolumePhysicsRead).Assembly.Location))),
                queryLimits = VolumeQueryLimits.Default, osThreadIdsAvailable = OperatingSystem.IsWindows() },
            requestedWarmupTicks = WarmupTicks, requestedMeasuredTicks = MeasuredTicks,
            cooperativeDeadlineSeconds = Deadline.TotalSeconds, timedOut, complete = allComplete && observations.Count == Scenarios.Length && !timedOut, observations,
            measurement = "A0 before Stopwatch start; A1 after committed-stamp read immediately before ReadPhysicsTick; A2 callback entry; A3 after Fleet.Prepare; A4 after ReadPhysicsTick; A5 after elapsed conversion. Legacy physicsPrepareAllocatedBytes is exactly A5-A0. GC collection counters, thread IDs and external QPC samples are outside A0..A5. All chronological rows are retained.",
            runtimeContextObservation = captureRuntimeContext,
            runtimeContextLimits = "Snapshots precede A0 and follow A5. Raw counters are unchanged. Valid/stable/formula/thread/QPC agreement plus external GC-suspension exclusion are required for attribution. A before-unused/after-zero pattern alone does NOT prove no objects consumed that context before invalidation.",
            performanceQualification = "NOT APPLICABLE: additional probes perturb execution; this mode cannot establish timing acceptance or replace the original allocation gate.",
            limitations = "The 90-second deadline is cooperative between ticks and fixture constructors, not a preemptive process limit. Use an external process deadline. Cached failure outcomes remain held failures, including BudgetExceeded; no successful active-physics qualification is inferred."
        };
        string json = JsonSerializer.Serialize(report, ReportOptions);
        File.WriteAllText(output, json);
        Console.WriteLine(json);
        if (!allComplete || observations.Count != Scenarios.Length || timedOut) Environment.ExitCode = 2;
    }

    private static void WriteRows(string path, ReadOnlySpan<AllocationSample> rows)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        using var writer = new StreamWriter(gzip);
        writer.WriteLine("tick,A0,A1,A2,A3,A4,A5,legacyPrepareAllocatedBytes,beforeReadBytes,readAdmissionBytes,fleetPrepareBytes,readCompletionBytes,elapsedConversionBytes,fullStepAllocatedBytes,physicsPrepareNanoseconds,qpcBefore,qpcAfter,gc0Before,gc1Before,gc2Before,gc0After,gc1After,gc2After,managedThreadBefore,managedThreadAfter,osThreadBefore,osThreadAfter,logicalSweeps,executedSweeps,cachedHolds,held,boundaryComplete,stepCompleted," + RuntimeAllocationContext.CsvHeader);
        foreach (ref readonly var r in rows)
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.Tick},{r.A0},{r.A1},{r.A2},{r.A3},{r.A4},{r.A5},{r.LegacyDelta},{r.A1-r.A0},{r.A2-r.A1},{r.A3-r.A2},{r.A4-r.A3},{r.A5-r.A4},{r.FullStepAllocatedBytes},{r.PrepareNanoseconds:R},{r.QpcBefore},{r.QpcAfter},{r.Gc0Before},{r.Gc1Before},{r.Gc2Before},{r.Gc0After},{r.Gc1After},{r.Gc2After},{r.ManagedThreadBefore},{r.ManagedThreadAfter},{r.OsThreadBefore},{r.OsThreadAfter},{r.Statistics.Sweeps},{r.Statistics.ExecutedSweeps},{r.Statistics.CachedHolds},{r.Statistics.HeldBodies},{r.BoundaryComplete},{r.StepCompleted},") + RuntimeAllocationContext.CsvValues(r.NativeContextEnabled,r.NativeBefore,r.NativeAfter));
    }

    internal static uint OsThreadId() => OperatingSystem.IsWindows() ? GetCurrentThreadId() : 0;

    [SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "Diagnostic-only thread ID query without enabling unsafe generated code in the benchmark project.")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
}

internal sealed partial class FleetHost
{
    /// <summary>Separate instrumented route; Advance and its normal measurement boundary remain unchanged.</summary>
    internal void AdvanceAllocationDiagnostic(ref AllocationSample row,VolumeQueryLimits? queryLimits=null)
    {
        Array.Copy(Snapshot, previous, Snapshot.Length);
        row.Tick = tick;
        row.ManagedThreadBefore = Environment.CurrentManagedThreadId;
        row.OsThreadBefore = AllocationDiagnostic.OsThreadId();
        // Avoid GetGCMemoryInfo here: it constructs managed GCMemoryInfoData and would change GC pressure.
        row.Gc0Before = GC.CollectionCount(0); row.Gc1Before = GC.CollectionCount(1); row.Gc2Before = GC.CollectionCount(2);
        row.QpcBefore = Stopwatch.GetTimestamp();
        var scratch = (Fleet, Proposal: default(LooseBodyFleetProposal), A2: 0L, A3: 0L, Limits:queryLimits);
        row.NativeContextEnabled=AllocationContextProbe is not null;
        if(AllocationContextProbe is { } beforeProbe) row.NativeBefore=beforeProbe.Read();
        row.A0 = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var stamp = World.Publication.Committed.Read().Stamp;
        row.A1 = GC.GetAllocatedBytesForCurrentThread();
        var read = Terrain.ReadPhysicsTick(stamp, ref scratch,
            static (scoped VolumePhysicsRead terrain, ref (LooseBodyFleet Fleet, LooseBodyFleetProposal Proposal, long A2, long A3,VolumeQueryLimits? Limits) state) =>
            {
                state.A2 = GC.GetAllocatedBytesForCurrentThread();
                bool prepared = state.Fleet.Prepare(terrain, out state.Proposal,state.Limits);
                state.A3 = GC.GetAllocatedBytesForCurrentThread();
                Check(prepared, "Fleet prepare");
            });
        row.A4 = GC.GetAllocatedBytesForCurrentThread();
        PrepareNanoseconds = Stopwatch.GetElapsedTime(start).TotalNanoseconds;
        row.A5 = GC.GetAllocatedBytesForCurrentThread();
        if(AllocationContextProbe is { } afterProbe) row.NativeAfter=afterProbe.Read();
        // Metadata and record storage are outside the original A5-A0 counter interval.
        row.A2 = scratch.A2; row.A3 = scratch.A3;
        row.BoundaryComplete = true;
        row.QpcAfter = Stopwatch.GetTimestamp();
        row.Gc0After = GC.CollectionCount(0); row.Gc1After = GC.CollectionCount(1); row.Gc2After = GC.CollectionCount(2);
        row.ManagedThreadAfter = Environment.CurrentManagedThreadId;
        row.OsThreadAfter = AllocationDiagnostic.OsThreadId();
        PrepareAllocatedBytes = row.LegacyDelta;
        row.PrepareNanoseconds = PrepareNanoseconds;
        Check(read == VolumePhysicsReadStatus.Completed, "Terrain read");
        var current = (VolumeWorldRoot)World.Publication.Committed.Read().Root;
        var next = current.WithState(new ActorRoot(current.World, scratch.Proposal));
        var cut = Seal(tick, BarrierKind.CommitResults);
        var permit = World.Publication.RootChanges.TryReserve(cut, next) ?? throw new InvalidOperationException("Root permit");
        var prep = World.Publication.Preparation.TryPrepare(new(cut, next, World.State.Read().PendingFaultGeneration, [], permit)).Publication;
        Check(prep is not null, "Prepare publication");
        var outcome = World.Publication.Finalization.TryFinalize(prep!);
        Check(outcome.Status == BarrierStatus.Committed, "Fleet commit");
        Check(Fleet.TryAdopt(scratch.Proposal, Terrain, outcome), "Fleet adopt");
        Observer(outcome.Stamp!.Value); Drain(); Begin();
        Check(Fleet.CopySnapshot(Fleet.Publication, Snapshot, out int count), "Snapshot");
        var stats = Fleet.Statistics;
        Check(count == 1152 && stats.Active == 128 && stats.Sleeping == 1024 && stats.Sweeps is >= 128 and <= 256, "Sustained active/query workload");
        Array.Clear(StatusCounts); Array.Clear(ActiveStatusCounts);
        for (int i = 0; i < count; i++)
        {
            var body = Snapshot[i]; StatusCounts[(int)body.LastStatus]++;
            if (!body.State.Sleeping) ActiveStatusCounts[(int)body.LastStatus]++;
            if (body.LastStatus is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact) && previous[i].Id == body.Id)
                Check(body.State == previous[i].State, "Failed query must retain exact body state");
        }
        row.Statistics = stats;
        row.StepCompleted = true;
    }
}

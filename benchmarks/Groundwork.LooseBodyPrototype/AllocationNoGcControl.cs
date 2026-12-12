using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.LooseBodyPrototype;

/// <summary>Allocation-only control. Never substitutes for normal-GC or performance acceptance.</summary>
internal static class AllocationNoGcControl
{
    private const int Warmup = 256, Samples = 1024;
    private const long RegionBudgetBytes = 256L * 1024 * 1024;
    private static readonly string[] Scenarios = ["mixed-lod-plane", "mixed-lod-slope-wall"];
    private static readonly string[] Modes = ["WarmSteady", "FirstPrepareAfterCompletedFullGC"];
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static bool Expired(long start) => Stopwatch.GetElapsedTime(start) >= TimeSpan.FromSeconds(80);

    private readonly record struct GcObservation(int Gen0, int Gen1, int Gen2, GCLatencyMode LatencyMode)
    {
        internal static GcObservation Read() => new(GC.CollectionCount(0), GC.CollectionCount(1),
            GC.CollectionCount(2), GCSettings.LatencyMode);
    }

    internal static void Run(string output)
    {
        string full = Path.GetFullPath(output), directory = Path.GetDirectoryName(full)!;
        if (File.Exists(full)) throw new IOException("Fresh no-GC control output required.");
        Directory.CreateDirectory(directory);
        foreach (string scenario in Scenarios)
            foreach (string mode in Modes)
                if (File.Exists(Path.Combine(directory, scenario + "-" + mode + "-nogc-allocation-stages.csv.gz")))
                    throw new IOException("Fresh no-GC control CSV required.");
        var reports = new List<object>(Scenarios.Length * Modes.Length);
        long start = Stopwatch.GetTimestamp();
        bool timedOut = false, allValid = true;
        foreach (string scenario in Scenarios)
        {
            foreach (string mode in Modes)
            {
                if (Expired(start)) { timedOut = true; break; }
                // Every row, positive-control slot and retained reference is reserved before any region.
                var rows = new AllocationSample[Samples];
                var positives = new AllocationControlRow[2];
                var positiveReferences = new byte[]?[2];
                using var host = new FleetHost(scenario);
                int warmed = 0, count = 0, positiveCount = 0;
                bool fullGcCompleted = false, regionStarted = false, regionEnded = false;
                bool exactDiagnosticWarmed = false, positiveRouteWarmed = false;
                bool regionStayedActive = true, countStable = true;
                Exception? failure = null, endFailure = null;
                GcObservation beforeRequest = default, afterStart = default, beforeEnd = default, afterEnd = default;
                long regionCallingThreadBytes = 0, regionCounterBefore = 0;
                try
                {
                    for (; warmed < Warmup && !Expired(start); warmed++) host.Advance();
                    // Warm the exact diagnostic callback/closed generic route too, BEFORE any full-GC pair.
                    var warmDiagnostic = default(AllocationSample);
                    host.AdvanceAllocationDiagnostic(ref warmDiagnostic);
                    exactDiagnosticWarmed = true;
                    // This exact positive-control route is warmed BEFORE the completed full-GC pair.
                    var warmPositive = default(AllocationControlRow);
                    host.ObserveAllocationControl(AllocationControlArm.RetainedByteArray, ref warmPositive, out var warmReference);
                    positiveRouteWarmed = true;
                    GC.KeepAlive(warmReference);
                    if (!Expired(start) && warmed == Warmup)
                    {
                        if (mode == "FirstPrepareAfterCompletedFullGC")
                        {
                            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
                            GC.WaitForPendingFinalizers();
                            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
                            fullGcCompleted = true;
                        }
                        // No Prepare or positive probe intervenes between the completed pair and row0.
                        beforeRequest = GcObservation.Read();
                        regionStarted = GC.TryStartNoGCRegion(RegionBudgetBytes, disallowFullBlockingGC: true);
                        if (regionStarted)
                        {
                            afterStart = GcObservation.Read();
                            regionStayedActive = afterStart.LatencyMode == GCLatencyMode.NoGCRegion;
                            regionCounterBefore = GC.GetAllocatedBytesForCurrentThread();
                            for (; count < rows.Length && !Expired(start);)
                            {
                                int at = count++;
                                long fullBefore = GC.GetAllocatedBytesForCurrentThread();
                                try { host.AdvanceAllocationDiagnostic(ref rows[at]); }
                                finally { rows[at].FullStepAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - fullBefore; }
                                var current = GcObservation.Read(); // Outside original A0..A5.
                                regionStayedActive &= current.LatencyMode == GCLatencyMode.NoGCRegion;
                                countStable &= current.Gen0 == afterStart.Gen0 && current.Gen1 == afterStart.Gen1 && current.Gen2 == afterStart.Gen2;
                                if (at == 0 || at == rows.Length - 1)
                                {
                                    // The first measured Prepare always precedes either positive probe.
                                    int probe = positiveCount++;
                                    long probeBefore = GC.GetAllocatedBytesForCurrentThread();
                                    try { host.ObserveAllocationControl(AllocationControlArm.RetainedByteArray,
                                        ref positives[probe], out positiveReferences[probe]); }
                                    finally { positives[probe].Sample.FullStepAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - probeBefore; }
                                }
                            }
                        }
                    }
                }
                catch (Exception exception) { failure = exception; }
                finally
                {
                    if (regionStarted)
                    {
                        // End is always attempted, including callback/budget/deadline failure paths.
                        regionCallingThreadBytes = GC.GetAllocatedBytesForCurrentThread() - regionCounterBefore;
                        beforeEnd = GcObservation.Read();
                        try { GC.EndNoGCRegion(); regionEnded = true; }
                        catch (Exception exception) { endFailure = exception; }
                    }
                    afterEnd = GcObservation.Read();
                }
                timedOut |= Expired(start);
                bool noGc = regionStarted && regionEnded && regionStayedActive && countStable &&
                    beforeEnd.LatencyMode == GCLatencyMode.NoGCRegion && beforeEnd.Gen0 == afterStart.Gen0 &&
                    beforeEnd.Gen1 == afterStart.Gen1 && beforeEnd.Gen2 == afterStart.Gen2;
                int incomplete = 0, nonzero = 0, negative = 0, threadChanges = 0, invalidQpc = 0;
                long raw = 0, admission = 0, callback = 0, fullHost = 0;
                foreach (ref readonly var row in rows.AsSpan(0, count))
                {
                    fullHost += row.FullStepAllocatedBytes;
                    if(row.ManagedThreadBefore!=row.ManagedThreadAfter || row.OsThreadBefore!=row.OsThreadAfter) threadChanges++;
                    if(row.QpcBefore>=row.QpcAfter) invalidQpc++;
                    if (!row.BoundaryComplete || !row.StepCompleted) { incomplete++; continue; }
                    raw += row.LegacyDelta; admission += row.A2 - row.A1; callback += row.A3 - row.A2;
                    if (row.LegacyDelta != 0) nonzero++;
                    if (row.LegacyDelta < 0) negative++;
                }
                bool positivesValid = RuntimeInformation.ProcessArchitecture == Architecture.X64 && positiveCount == 2;
                foreach (ref readonly var probe in positives.AsSpan(0, positiveCount))
                    positivesValid &= probe.Sample.BoundaryComplete && probe.Sample.StepCompleted &&
                        probe.Sample.LegacyDelta == 64 && probe.Sample.A3 - probe.Sample.A2 == 64 &&
                    probe.Sample.ManagedThreadBefore == probe.Sample.ManagedThreadAfter &&
                    probe.Sample.OsThreadBefore == probe.Sample.OsThreadAfter && probe.Sample.QpcBefore < probe.Sample.QpcAfter;
                bool valid = noGc && positivesValid && exactDiagnosticWarmed && positiveRouteWarmed &&
                    count == Samples && warmed == Warmup && incomplete == 0 && threadChanges == 0 && invalidQpc == 0 &&
                    failure is null && endFailure is null && !timedOut &&
                    (mode != "FirstPrepareAfterCompletedFullGC" || fullGcCompleted);
                allValid &= valid;
                string name = scenario + "-" + mode + "-nogc-allocation-stages.csv.gz";
                string path = Path.Combine(directory, name);
                WriteRows(path, rows.AsSpan(0, count), positives.AsSpan(0, positiveCount));
                reports.Add(new { scenario, mode, controlValid = valid, warmupTicks = warmed,
                    exactDiagnosticWarmed, positiveRouteWarmed, measuredSamples = count,
                    fullGcCompleted, regionStarted, regionEnded, regionStayedActive, collectionCountsStable = countStable,
                    beforeRequest, afterStart, beforeEnd, afterEnd, positiveControlValid = positivesValid,
                    positiveSamples = positives.AsSpan(0, positiveCount).ToArray().Select(p => new {
                        rawBytes = p.Sample.LegacyDelta, callbackBytes = p.Sample.A3 - p.Sample.A2,
                        fullHostBytes = p.Sample.FullStepAllocatedBytes, complete = p.Sample.BoundaryComplete && p.Sample.StepCompleted }),
                    rawOriginalReadPrepareBytes = raw, readAdmissionBytes = admission, fleetPrepareBytes = callback,
                    rawFullHostAllocatedBytes = fullHost, regionCallingThreadAllocatedBytes = regionCallingThreadBytes,
                    nonzeroSamples = nonzero, negativeSamples = negative, incompleteSamples = incomplete, threadChanges, invalidQpc,
                    failure = failure?.GetType().FullName + (failure is null ? null : ": " + failure.Message),
                    endFailure = endFailure?.GetType().FullName + (endFailure is null ? null : ": " + endFailure.Message),
                    raw = new { file = name, bytes = new FileInfo(path).Length,
                        sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) } });
                GC.KeepAlive(positiveReferences);
                if (timedOut) break;
            }
            if (timedOut) break;
        }
        bool complete = !timedOut && reports.Count == Scenarios.Length * Modes.Length;
        string json = JsonSerializer.Serialize(new {
            schema = "wp18-allocation-nogc-control-v1", diagnostic = true, complete, allControlsValid = complete && allValid,
            timedOut, cooperativeDeadlineSeconds = 80, regionBudgetBytes = RegionBudgetBytes,
            disallowFullBlockingGcAtRegionStart = true, processWideBudget = true,
            environment = new { runtime = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(), serverGc = GCSettings.IsServerGC,
                stopwatchFrequency = Stopwatch.Frequency,
                binarySha256 = Hash(Assembly.GetExecutingAssembly().Location),
                voxelsBinarySha256 = Hash(typeof(Groundwork.Voxels.LooseBodyFleet).Assembly.Location) }, reports,
            sequence = "Each case:256 ordinary Advance warmups; one exact AdvanceAllocationDiagnostic warmup (excluded from measured samples); one positive-route warmup; PostGC case only: blocking fullGC, pending finalizers, blocking fullGC; region start; measured Sample0; first retained positive probe; Sample1..1023; last retained positive probe; region end in finally. No Prepare between completed fullGC pair and measured Sample0.",
            interpretation = "Allocation-only control, no automatic zero-allocation approval. Original AdvanceAllocationDiagnostic A0..A5 and fullHost counters retained without subtraction. Start/end/GC/budget/positive-control failure invalidates control; raw rows remain. Positive byte[40] expected64B only for this x64 fixture, never a universal size claim.",
            limitations = "No replacement for normal-GC samples, no performance claim, no production no-GC setting, no exact R=5976 attribution. Fixed256MiB budget is not tuned. Collection requests and pre-region full-GC are outside measured brackets. JSON/CSV/summary allocation occurs after region end attempt. Cooperative80s deadline is not preemptive; use an external deadline. Failed EndNoGCRegion may indicate budget/GC interference and never counts as success."
        }, Options);
        File.WriteAllText(full, json); Console.WriteLine(json);
        if (!complete || !allValid) Environment.ExitCode = 2;
    }

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static void WriteRows(string path, ReadOnlySpan<AllocationSample> rows, ReadOnlySpan<AllocationControlRow> positives)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        using var writer = new StreamWriter(gzip);
        writer.WriteLine("tick,A0,A1,A2,A3,A4,A5,legacyPrepareAllocatedBytes,beforeReadBytes,readAdmissionBytes,fleetPrepareBytes,readCompletionBytes,elapsedConversionBytes,fullStepAllocatedBytes,physicsPrepareNanoseconds,qpcBefore,qpcAfter,gc0Before,gc1Before,gc2Before,gc0After,gc1After,gc2After,managedThreadBefore,managedThreadAfter,osThreadBefore,osThreadAfter,logicalSweeps,executedSweeps,cachedHolds,held,boundaryComplete,stepCompleted,kind");
        int positive = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            WriteRow(writer, rows[i], "Prepare");
            if ((i == 0 || i == Samples - 1) && positive < positives.Length)
                WriteRow(writer, positives[positive++].Sample, "RetainedByteArrayAfterPrepare");
        }
        // A probe that failed before a corresponding completed sample is retained too.
        while (positive < positives.Length) WriteRow(writer, positives[positive++].Sample, "RetainedByteArrayPartial");
    }

    private static void WriteRow(StreamWriter writer, in AllocationSample r, string kind) =>
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{r.Tick},{r.A0},{r.A1},{r.A2},{r.A3},{r.A4},{r.A5},{r.LegacyDelta},{r.A1-r.A0},{r.A2-r.A1},{r.A3-r.A2},{r.A4-r.A3},{r.A5-r.A4},{r.FullStepAllocatedBytes},{r.PrepareNanoseconds:R},{r.QpcBefore},{r.QpcAfter},{r.Gc0Before},{r.Gc1Before},{r.Gc2Before},{r.Gc0After},{r.Gc1After},{r.Gc2After},{r.ManagedThreadBefore},{r.ManagedThreadAfter},{r.OsThreadBefore},{r.OsThreadAfter},{r.Statistics.Sweeps},{r.Statistics.ExecutedSweeps},{r.Statistics.CachedHolds},{r.Statistics.HeldBodies},{r.BoundaryComplete},{r.StepCompleted},{kind}"));
}

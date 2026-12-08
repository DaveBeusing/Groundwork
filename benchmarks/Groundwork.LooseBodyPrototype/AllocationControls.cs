using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal enum AllocationControlArm { Noop, MatchedSpin, RetainedByteArray, Prepare }

internal struct AllocationControlRow
{
    internal AllocationSample Sample;
    internal AllocationControlArm Arm;
    internal bool RequestPhase, CollectionRequested, ProposalPrepared, ProposalCanceled;
}

/// <summary>Diagnostic controls only; original allocation and performance gates remain unchanged.</summary>
internal static class AllocationControls
{
    private const int WarmupRounds = 64, Rounds = 256, ArmCount = 4;
    private static readonly string[] Scenarios = ["mixed-lod-plane", "mixed-lod-slope-wall"];
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static bool Expired(long start) => Stopwatch.GetElapsedTime(start) >= TimeSpan.FromSeconds(80);

    internal static void Run(string output, bool captureRuntimeContext = false)
    {
        string full = Path.GetFullPath(output), directory = Path.GetDirectoryName(full)!;
        if (File.Exists(full)) throw new IOException("Fresh control output required.");
        Directory.CreateDirectory(directory);
        foreach (string scenario in Scenarios)
            if (File.Exists(Path.Combine(directory, scenario + "-controls-allocation-stages.csv.gz")))
                throw new IOException("Fresh control CSV output required.");
        long start = Stopwatch.GetTimestamp();
        var reports = new List<object>(Scenarios.Length);
        bool timedOut = false, complete = true;
        foreach (string scenario in Scenarios)
        {
            if (Expired(start)) { timedOut = true; break; }
            var rows = new AllocationControlRow[2 * Rounds * ArmCount];
            // Every positive-control object remains rooted until all scenario measurements finish.
            var retained = new byte[]?[rows.Length];
            var warmRetained = new byte[]?[WarmupRounds * ArmCount];
            using var host = new FleetHost(scenario);
            string? locator=null;
            if(captureRuntimeContext)
            {
                if(!RuntimeAllocationContext.TryCreate(out var probe,out var reason))
                {
                    reports.Add(new { scenario, complete=false, contextLocatorFailure=reason });
                    complete=false;
                    break;
                }
                host.AllocationContextProbe=probe;
                locator=probe!.LocatorReport;
            }
            int warmed = 0, count = 0;
            string? error = null;
            try
            {
                for (; warmed < WarmupRounds && !Expired(start); warmed++)
                    for (int arm = 0; arm < ArmCount; arm++)
                    {
                        host.Advance(); // Core lifecycle/publication always outside the control bracket.
                        var warm = default(AllocationControlRow);
                        host.ObserveAllocationControl((AllocationControlArm)arm, ref warm,
                            out warmRetained[warmed * ArmCount + arm]);
                    }
                for (int phase = 0; phase < 2 && !Expired(start); phase++)
                    for (int round = 0; round < Rounds && !Expired(start); round++)
                        for (int arm = 0; arm < ArmCount && !Expired(start); arm++)
                        {
                            host.Advance();
                            ref var row = ref rows[count];
                            row.RequestPhase = phase == 1;
                            // Request outside A0..A5; neither completion nor BGC overlap is assumed.
                            row.CollectionRequested = phase == 1 && round % 32 == 0;
                            if (row.CollectionRequested)
                                GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
                            host.ObserveAllocationControl((AllocationControlArm)arm, ref row, out retained[count]);
                            count++;
                        }
            }
            catch (Exception exception)
            {
                error = exception.GetType().FullName + ": " + exception.Message;
                if (count < rows.Length) count++; // Retain the partial failure row too.
            }
            timedOut |= Expired(start);
            string name = scenario + "-controls-allocation-stages.csv.gz";
            string path = Path.Combine(directory, name);
            WriteRows(path, rows.AsSpan(0, count));
            var arms = new List<object>(2 * ArmCount);
            int incomplete = 0;
            foreach (ref readonly var row in rows.AsSpan(0, count))
                if (!row.Sample.BoundaryComplete || !row.Sample.StepCompleted) incomplete++;
            for (int phase = 0; phase < 2; phase++)
                for (int arm = 0; arm < ArmCount; arm++)
                {
                    int n = 0, positive = 0, negative = 0, requested = 0;
                    long raw = 0, callback = 0, minimum = long.MaxValue, maximum = long.MinValue;
                    foreach (ref readonly var row in rows.AsSpan(0, count))
                    {
                        if (row.RequestPhase != (phase == 1) || (int)row.Arm != arm || !row.Sample.BoundaryComplete) continue;
                        long delta = row.Sample.LegacyDelta, body = row.Sample.A3 - row.Sample.A2;
                        n++; raw += delta; callback += body;
                        minimum = Math.Min(minimum, body); maximum = Math.Max(maximum, body);
                        if (delta > 0) positive++; if (delta < 0) negative++;
                        if (row.CollectionRequested) requested++;
                    }
                    arms.Add(new { requestPhase = phase == 1, arm = ((AllocationControlArm)arm).ToString(), count = n,
                        rawBytes = raw, callbackBytes = callback, positiveRows = positive, negativeRows = negative,
                        requestedCollections = requested, observedCallbackMinimum = n == 0 ? (long?)null : minimum,
                        observedCallbackMaximum = n == 0 ? (long?)null : maximum });
                }
            bool done = warmed == WarmupRounds && count == rows.Length && error is null && incomplete == 0;
            complete &= done;
            reports.Add(new { scenario, captureRuntimeContext, locator, warmupRounds = warmed, measuredRows = count, complete = done, error,
                incompleteRows = incomplete, arms, raw = new { file = name,
                    sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) } });
            GC.KeepAlive(retained); GC.KeepAlive(warmRetained);
            if (timedOut || error is not null) break;
        }
        bool allComplete = complete && !timedOut && reports.Count == Scenarios.Length;
        var report = new { schema = "wp18-allocation-controls-v1", diagnostic = true, complete = allComplete,
            timedOut, cooperativeDeadlineSeconds = 80, warmupRounds = WarmupRounds, roundsPerPhasePerArm = Rounds,
            environment = new { runtime = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                serverGc = System.Runtime.GCSettings.IsServerGC, stopwatchFrequency = Stopwatch.Frequency,
                binarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location))),
                voxelsBinarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(VolumePhysicsRead).Assembly.Location))) },
            captureRuntimeContext,
            contextLimits = "Native snapshots are outside A0..A5 and never subtract bytes. Context invalidation shape does not alone exclude objects consumed before invalidation; external GC-bound snapshot validation remains required.",
            reports, positiveControl = "new byte[40], retained through measurement. Typical x64 object size is64B; observed raw callback deltas are reported, never assumed or forced.",
            measurement = "Same A0..A5 ReadPhysicsTick bracket; callback noop, approximately1ms SpinWait, retained byte[40], or real Fleet.Prepare. Cancel occurs after A5. Advance and explicit GC requests occur outside all control counters. No proposal is adopted by a control.",
            limitations = "No counter subtraction/clamping. Collection requests do not guarantee background collection or exact overlap; verify actual trace timestamps. Counter and event absence are not zero-allocation proof. No timing qualification or gate replacement. Deadline cooperative between calls; constructor/Advance/GC can overrun, use an external deadline." };
        string json = JsonSerializer.Serialize(report, Options);
        File.WriteAllText(full, json); Console.WriteLine(json);
        if (!allComplete) Environment.ExitCode = 2;
    }

    private static void WriteRows(string path, ReadOnlySpan<AllocationControlRow> rows)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        using var writer = new StreamWriter(gzip);
        writer.WriteLine("tick,A0,A1,A2,A3,A4,A5,legacyPrepareAllocatedBytes,beforeReadBytes,readAdmissionBytes,fleetPrepareBytes,readCompletionBytes,elapsedConversionBytes,physicsPrepareNanoseconds,qpcBefore,qpcAfter,gc0Before,gc1Before,gc2Before,gc0After,gc1After,gc2After,managedThreadBefore,managedThreadAfter,osThreadBefore,osThreadAfter,boundaryComplete,stepCompleted,arm,requestPhase,collectionRequested,proposalPrepared,proposalCanceled," + RuntimeAllocationContext.CsvHeader);
        foreach (ref readonly var control in rows)
        {
            ref readonly var r = ref control.Sample;
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.Tick},{r.A0},{r.A1},{r.A2},{r.A3},{r.A4},{r.A5},{r.LegacyDelta},{r.A1-r.A0},{r.A2-r.A1},{r.A3-r.A2},{r.A4-r.A3},{r.A5-r.A4},{r.PrepareNanoseconds:R},{r.QpcBefore},{r.QpcAfter},{r.Gc0Before},{r.Gc1Before},{r.Gc2Before},{r.Gc0After},{r.Gc1After},{r.Gc2After},{r.ManagedThreadBefore},{r.ManagedThreadAfter},{r.OsThreadBefore},{r.OsThreadAfter},{r.BoundaryComplete},{r.StepCompleted},{control.Arm},{control.RequestPhase},{control.CollectionRequested},{control.ProposalPrepared},{control.ProposalCanceled},") + RuntimeAllocationContext.CsvValues(r.NativeContextEnabled,r.NativeBefore,r.NativeAfter));
        }
    }
}

internal sealed partial class FleetHost
{
    internal RuntimeAllocationContext? AllocationContextProbe { get; set; }
    private struct AllocationControlScratch
    {
        internal LooseBodyFleet Fleet;
        internal AllocationControlArm Arm;
        internal LooseBodyFleetProposal Proposal;
        internal long A2, A3;
        internal byte[]? Retained;
        internal bool Invoked, Prepared;
    }

    internal void ObserveAllocationControl(AllocationControlArm arm, ref AllocationControlRow control, out byte[]? retained)
    {
        ref var row = ref control.Sample;
        control.Arm = arm; retained = null;
        row.Tick = tick;
        row.ManagedThreadBefore = Environment.CurrentManagedThreadId; row.OsThreadBefore = AllocationDiagnostic.OsThreadId();
        row.Gc0Before = GC.CollectionCount(0); row.Gc1Before = GC.CollectionCount(1); row.Gc2Before = GC.CollectionCount(2);
        var scratch = new AllocationControlScratch { Fleet = Fleet, Arm = arm };
        row.QpcBefore = Stopwatch.GetTimestamp();
        row.NativeContextEnabled=AllocationContextProbe is not null;
        if(AllocationContextProbe is { } beforeProbe) row.NativeBefore=beforeProbe.Read();
        row.A0 = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var stamp = World.Publication.Committed.Read().Stamp;
        row.A1 = GC.GetAllocatedBytesForCurrentThread();
        var read = Terrain.ReadPhysicsTick(stamp, ref scratch,
            static (scoped VolumePhysicsRead terrain, ref AllocationControlScratch state) =>
            {
                state.A2 = GC.GetAllocatedBytesForCurrentThread();
                switch (state.Arm)
                {
                    case AllocationControlArm.MatchedSpin:
                        long started = Stopwatch.GetTimestamp();
                        while (Stopwatch.GetTimestamp() - started < Stopwatch.Frequency / 1000) Thread.SpinWait(32);
                        break;
                    case AllocationControlArm.RetainedByteArray: state.Retained = new byte[40]; break;
                    case AllocationControlArm.Prepare: state.Prepared = state.Fleet.Prepare(terrain, out state.Proposal); break;
                }
                state.A3 = GC.GetAllocatedBytesForCurrentThread();
                state.Invoked = true;
            });
        row.A4 = GC.GetAllocatedBytesForCurrentThread();
        double elapsed = Stopwatch.GetElapsedTime(start).TotalNanoseconds;
        row.A5 = GC.GetAllocatedBytesForCurrentThread();
        if(AllocationContextProbe is { } afterProbe) row.NativeAfter=afterProbe.Read();
        row.A2 = scratch.A2; row.A3 = scratch.A3; row.PrepareNanoseconds = elapsed;
        row.BoundaryComplete = scratch.Invoked;
        row.QpcAfter = Stopwatch.GetTimestamp();
        row.Gc0After = GC.CollectionCount(0); row.Gc1After = GC.CollectionCount(1); row.Gc2After = GC.CollectionCount(2);
        row.ManagedThreadAfter = Environment.CurrentManagedThreadId; row.OsThreadAfter = AllocationDiagnostic.OsThreadId();
        retained = scratch.Retained;
        control.ProposalPrepared = scratch.Prepared;
        // Never promote/carry a provisional cache or state into the following Advance.
        if (scratch.Proposal.IsValid) control.ProposalCanceled = Fleet.Cancel(scratch.Proposal);
        Check(read == VolumePhysicsReadStatus.Completed && scratch.Invoked, "Control terrain read");
        Check(arm != AllocationControlArm.Prepare || scratch.Prepared && control.ProposalCanceled, "Control proposal cancellation");
        row.StepCompleted = true;
    }
}

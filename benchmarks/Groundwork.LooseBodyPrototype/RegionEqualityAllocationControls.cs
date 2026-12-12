using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

/// <summary>Fresh-process actual private Contains controls; diagnostic only, never a WP18 gate substitute.</summary>
internal static class RegionEqualityAllocationControls
{
    private delegate bool ContainsCall(VolumePhysicsMeshRegion region, VolumePhysicsMeshRegion[] others, int count);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IncludeFields = true };

    internal struct Row
    {
        public long Before, After, AllocatedBytes;
        public bool Result;
        public int ManagedThreadBefore, ManagedThreadAfter;
        public uint OsThreadBefore, OsThreadAfter;
        public int Gc0Before, Gc1Before, Gc2Before, Gc0After, Gc1After, Gc2After;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void NoOp() { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] RetainedPositive() => new byte[64];

    private static void Before(ref Row row)
    {
        row.ManagedThreadBefore = Environment.CurrentManagedThreadId;
        row.OsThreadBefore = AllocationDiagnostic.OsThreadId();
        row.Gc0Before = GC.CollectionCount(0); row.Gc1Before = GC.CollectionCount(1); row.Gc2Before = GC.CollectionCount(2);
        row.Before = GC.GetAllocatedBytesForCurrentThread();
    }

    private static void After(ref Row row)
    {
        row.After = GC.GetAllocatedBytesForCurrentThread();
        row.AllocatedBytes = row.After - row.Before;
        row.ManagedThreadAfter = Environment.CurrentManagedThreadId;
        row.OsThreadAfter = AllocationDiagnostic.OsThreadId();
        row.Gc0After = GC.CollectionCount(0); row.Gc1After = GC.CollectionCount(1); row.Gc2After = GC.CollectionCount(2);
    }

    internal static int Run(string scenario, string output)
    {
        if (scenario is not ("equal" or "origin-miss" or "fingerprint-miss"))
            throw new ArgumentException("Case must be equal, origin-miss or fingerprint-miss.", nameof(scenario));
        string full = Path.GetFullPath(output);
        if (File.Exists(full)) throw new IOException("Fresh region control output required.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // Resolve once, without invoking Contains or any record equality before the first measurement.
        var method = typeof(LooseBodyFleet).GetMethod("Contains", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(LooseBodyFleet).FullName, "Contains");
        var contains = method.CreateDelegate<ContainsCall>();
        var target = new VolumePhysicsMeshRegion(new(long.MinValue, 42, long.MaxValue), 255,
            new(-1.25, 0, 7), new(9, 10.5, 11), 123, new(ulong.MaxValue, 2, 1UL << 63, 4));
        var candidate = target;
        if (scenario == "origin-miss") candidate = candidate with { Origin = new(long.MinValue + 1, 42, long.MaxValue) };
        if (scenario == "fingerprint-miss") candidate = candidate with { Fingerprint = new(ulong.MaxValue, 2, 1UL << 63, 5) };
        VolumePhysicsMeshRegion[] regions = [candidate];
        var calls = new Row[2];
        var noOps = new Row[2];
        Row positive = default;

        // Counter/no-op controls do not touch any region/coordinate/vector/fingerprint equality implementation.
        for (int i = 0; i < noOps.Length; i++)
        {
            Before(ref noOps[i]);
            NoOp();
            After(ref noOps[i]);
        }
        for (int i = 0; i < calls.Length; i++)
        {
            Before(ref calls[i]);
            calls[i].Result = contains(target, regions, regions.Length);
            After(ref calls[i]);
        }
        Before(ref positive);
        byte[] retained = RetainedPositive();
        After(ref positive);

        bool expected = scenario == "equal";
        bool passed = positive.AllocatedBytes >= 64 && SameThread(positive);
        foreach (var row in noOps) passed &= row.AllocatedBytes == 0 && SameThread(row);
        foreach (var row in calls) passed &= row.AllocatedBytes == 0 && row.Result == expected && SameThread(row);
        var report = new
        {
            schema = "wp18-region-equality-allocation-controls-v1", diagnostic = true, normalGc = true,
            status = passed ? "PASSED" : "CHANGES REQUIRED", complete = true, scenario, expected,
            environment = new
            {
                processId = Environment.ProcessId,
                runtime = RuntimeInformation.FrameworkDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                serverGc = System.Runtime.GCSettings.IsServerGC,
                binarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location))),
                voxelsBinarySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(VolumePhysicsRead).Assembly.Location)))
            },
            noOps, calls, positive,
            measurement = "Two consecutive calls through a precreated reflection delegate to actual private LooseBodyFleet.Contains. No record, field or equality comparer warmup precedes either measured call. Each Before/After raw counter and delta is retained without subtraction, clipping or adjustment. Thread and GC metadata lie outside each counter bracket. Both actual product calls and both no-op controls require exactly0; retained no-inline byte[64] requires at least64 bytes.",
            ordering = "One scenario per new process: two no-op controls, first Contains, second Contains, retained positive control. CI starts equal, origin-miss and fingerprint-miss in separate dotnet processes, followed by the unchanged separately fresh-process original Wake command.",
            fullWp18Qualification = "BLOCKED",
            limitations = "Actual cold Contains evidence for this runtime/binary and these three inputs only. No unique attribution of the historical CI176 wake allocation, no timing, workload, package or runtime gate approval. No forced collection, NoGC, EventPipe, dependencies or counter adjustments. Parent must enforce its absolute timeout."
        };
        using (var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write)) JsonSerializer.Serialize(stream, report, Options);
        GC.KeepAlive(retained); GC.KeepAlive(regions); GC.KeepAlive(contains);
        Console.WriteLine($"Region equality {scenario}: {(passed ? "PASSED" : "CHANGES REQUIRED")}; {full}");
        return passed ? 0 : 2;
    }

    private static bool SameThread(Row row) => row.ManagedThreadBefore == row.ManagedThreadAfter && row.OsThreadBefore == row.OsThreadAfter;
}

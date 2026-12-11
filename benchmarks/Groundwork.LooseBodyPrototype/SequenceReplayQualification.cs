using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// Separate exposed-state determinism evidence. Never called by the normal qualification loop.
internal static class SequenceReplayQualification
{
    private const int WarmupTicks = 256, MeasuredTicks = 10_000, TotalInputs = WarmupTicks + MeasuredTicks, DigestBytes = 32;
    private const int EncodedBytesPerTick = 44 + 142 * LooseBodyFleet.Capacity;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IncludeFields = true };

    internal static int Run(string output)
    {
        string path = Path.GetFullPath(output), directory = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path);
        Directory.CreateDirectory(directory);
        RequireFresh(path);
        string[] scenarios = ["mixed-lod-plane", "mixed-lod-slope-wall"];
        foreach (string scenario in scenarios)
        {
            RequireFresh(PrefixPath(directory, stem, scenario, "live-record"));
            RequireFresh(PrefixPath(directory, stem, scenario, "input-playback"));
            RequireFresh(InputPath(directory, stem, scenario));
        }
        using var reportFile = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var pairs = new SequencePair[scenarios.Length];
        for (int i = 0; i < pairs.Length; i++) pairs[i] = new(scenarios[i]);
        foreach (var pair in pairs)
        {
            Execute(pair.Live, pair.Log, true, null, deadline.Token);
            // No second process/world budget is opened until actual settlement of the first owner.
            if (!pair.Live.OwnerReleaseVerified || !pair.Live.CompleteSequence || deadline.IsCancellationRequested) break;
            Execute(pair.Playback, pair.Log, false, pair.Live.Prefixes, deadline.Token);
            if (!pair.Playback.OwnerReleaseVerified) break;
            try
            {
                FleetHost.Check(pair.Log.Count == TotalInputs && pair.Live.AttemptedInputs == TotalInputs &&
                    pair.Playback.AttemptedInputs == TotalInputs, "Both arms consumed the complete actual input log");
                FleetHost.Check(pair.Live.ActualWorld.Value != 0 && pair.Playback.ActualWorld.Value != 0 &&
                    pair.Live.ActualWorld != pair.Playback.ActualWorld && pair.Live.InitialCollisionIdentity != Guid.Empty &&
                    pair.Playback.InitialCollisionIdentity != Guid.Empty && pair.Live.InitialCollisionIdentity != pair.Playback.InitialCollisionIdentity,
                    "Sequential fresh hosts retain different real worlds and collision nonces");
                for (int i = 0; i < pair.Log.Count; i++)
                    FleetHost.Check(pair.Live.Rows[i].Input == pair.Log.Entries[i] && pair.Playback.Rows[i].Input == pair.Log.Entries[i],
                        "Playback must consume exactly the actual recorded input values");
                pair.DeclaredInputsMatch = true;
            }
            catch (Exception failure) { pair.ComparisonFailure = failure.ToString(); }
            if (!pair.Playback.CompleteSequence || deadline.IsCancellationRequested) break;
        }
        // Preserve complete prefix/input bytes and all observed rows even for partial/failed arms.
        foreach (var pair in pairs)
        {
            PreservePrefixes(directory, stem, pair.Live);
            PreservePrefixes(directory, stem, pair.Playback);
            try { pair.InputArtifact = WriteInputs(InputPath(directory, stem, pair.Scenario), pair.Log); }
            catch (Exception failure) { pair.InputArtifactFailure = failure.ToString(); }
        }
        bool casesComplete = pairs.All(p => p.DeclaredInputsMatch && p.Live.CompleteSequence && p.Playback.CompleteSequence &&
            p.Live.OwnerReleaseVerified && p.Playback.OwnerReleaseVerified && p.Live.WorkloadViolationCount == 0 &&
            p.Playback.WorkloadViolationCount == 0 && p.Playback.MismatchedPrefixes == 0 && p.Playback.ComparedPrefixes == MeasuredTicks &&
            p.Live.PrefixArtifact is not null && p.Playback.PrefixArtifact is not null && p.InputArtifact is not null &&
            p.Live.ArtifactFailure is null && p.Playback.ArtifactFailure is null && p.InputArtifactFailure is null && p.ComparisonFailure is null);
        var assembly = Assembly.GetExecutingAssembly();
        var evidence = new
        {
            diagnosticOnly = true, scope = "Complete exposed adopted body values and published statistics only, through the existing canonical encoder",
            hashSchema = FleetVerificationHash.Schema, warmupTicks = WarmupTicks, measuredTicksPerArm = MeasuredTicks,
            expectedInputsPerArm = TotalInputs, expectedPrefixesPerArm = MeasuredTicks, digestBytes = DigestBytes,
            canonicalBytesPerTickAt1152Bodies = EncodedBytesPerTick,
            canonicalMeasuredBytesPerCompleteArmExcludingSchema = (long)EncodedBytesPerTick * MeasuredTicks,
            environment = new
            {
                utc = DateTimeOffset.UtcNow, runtime = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(), os = RuntimeInformation.OSDescription,
                processId = Environment.ProcessId, stopwatchFrequency = Stopwatch.Frequency,
                binarySha256 = HashFile(assembly.Location), voxelsBinarySha256 = HashFile(typeof(LooseBodyFleet).Assembly.Location),
                coreBinarySha256 = HashFile(typeof(WorldId).Assembly.Location),
                informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            },
            protocol = "Both unchanged fixtures use sequential fresh FleetHost instances and the same original constructor. Live records each constant ordinary Step before execution, including256 declared warmups. Playback consumes only that actual log, never a repeated policy or restored output state. The first owner must actually release before the next host is opened. Measured ticks append the existing FleetVerificationHash encoding using zero-based measured ordinals and retain every cumulative32-byte SHA-256 prefix without resetting the hash.",
            hashBoundary = "AppendTick, GetCurrentHash and comparisons run AFTER each ordinary Advance calling-thread counter and stopwatch. Hashing changes subsequent runtime conditions, so NONE of these elapsed values or raw deltas qualify normal timing or warmed heap behavior. The original qualification loop and its counter boundaries are unchanged.",
            identityScope = "Actual per-arm WorldIds, collision GUIDs, source/committed stamps, terrain/view identity and binary hashes remain separately retained and validated. No WorldId, GUID, revision or body state is rewritten. The EXISTING exposed-state hash does not encode Core identities or full internal caches/cursors/index state; this mode makes no broader identity/internal-state determinism claim.",
            inputEncoding = "Input artifact: UTF-8 wp18-sequence-step-input-v1 plus NUL, then each actual input as6bytes: LEInt32 ordinal, byte phase(1warmup/2measured), byte kind(1ordinaryStep). Row Input retains the same value independently per arm.",
            prefixEncoding = "Raw concatenated32-byte SHA-256 running-prefix values. Zero-based measured ordinal i is at byte32*i. Only actual completed prefixes are written; unused preallocated tails are omitted. Both artifact hashes/lengths and the first mismatch are retained.",
            rawCounterRule = "Every attempted input row retains raw full Advance and original Prepare values, including nonzero/negative observations and partial rows. No subtraction, clamping, GC forcing, profiler or NoGC mode is used. Raw sums/counts are descriptive instrumented observations only.",
            boundedObservationMemory = "Four fixed320000-byte prefix buffers; four fixed10256-row observation arrays; two fixed10256-entry input logs. This diagnostic history and report I/O are not production feature-memory qualification.",
            fixedObservationArrayPayloadBytes = 4L * DigestBytes * MeasuredTicks +
                4L * TotalInputs * System.Runtime.CompilerServices.Unsafe.SizeOf<SequenceRow>() +
                2L * TotalInputs * System.Runtime.CompilerServices.Unsafe.SizeOf<SequenceInput>(),
            warmupHashScope = "All256 warmup inputs and raw statistics/provenance rows are retained and replayed; full body-state prefixes cover only the following10000 measured ticks.",
            runtimeGates = "All Runtime/default/qualification gates remain unchanged.",
            notCovered = "No real WYU input/frame/renderer or installed qualification, actual edits/FirstEdit, lifecycle matrix, protected/integrated CPU-frame limits, full internal-cache/Core-state sequence hash, normal timing/heap gate or overall WP18 qualification.",
            deadlineRule = "180-second cooperative construction/Advance/hash/comparison deadline. Cleanup and bounded evidence preservation are always attempted. Synchronous constructor, Advance and report I/O require a separately parent-owned220-second hard timeout with complete cleanup reserve. Missing/partial/time-expired evidence cannot pass.",
            pairs,
        };
        // Emit the large raw evidence before the final cooperative-deadline verdict.
        using var writer = new Utf8JsonWriter(reportFile, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("schema", "wp18-exposed-sequence-replay-v1");
        writer.WritePropertyName("evidence"); JsonSerializer.Serialize(writer, evidence, Options); writer.Flush();
        bool timedOut = deadline.IsCancellationRequested;
        bool complete = casesComplete && !timedOut;
        writer.WriteBoolean("timedOut", timedOut);
        writer.WriteString("sequenceDeterminismStatus", complete ? "PASSED" : "BLOCKED_OR_CHANGES_REQUIRED");
        writer.WriteString("fullWp18Qualification", "BLOCKED_REMAINING_GATES");
        writer.WriteString("finishedUtc", DateTimeOffset.UtcNow);
        writer.WriteEndObject(); writer.Flush();
        Console.WriteLine(path);
        return complete && !deadline.IsCancellationRequested ? 0 : 2;
    }

    private static void Execute(SequenceArm report, SequenceInputLog log, bool recordInputs, byte[]? expectedPrefixes, CancellationToken token)
    {
        FleetHost? host = null;
        try
        {
            token.ThrowIfCancellationRequested(); report.ConstructorAttempted = true;
            host = new FleetHost(report.Scenario); report.HostConstructed = true;
            report.ActualWorld = host.World.Publication.Committed.Read().Stamp.World;
            report.InitialFleetPublication = host.Fleet.Publication.Stamp;
            var initialRoot = (VolumeWorldRoot)host.World.Publication.Committed.Read().Root;
            report.InitialTerrain = initialRoot.Terrain; report.InitialCollisionIdentity = initialRoot.Generation.CollisionIdentity;
            report.ConstructorSleepingBootstrapTicks = host.BootstrapTicks; report.QuietSleepersVerified = host.QuietSleepersVerified;
            FleetHost.Check(report.ActualWorld.Value != 0 && report.InitialCollisionIdentity != Guid.Empty && report.QuietSleepersVerified,
                "Sequence begins at actual owner-bound terrain and validated sleeping population");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            FleetHost.Check(hash.HashLengthInBytes == DigestBytes, "Sequence requires a32-byte SHA-256 digest");
            FleetVerificationHash.Begin(hash);
            int inputs = recordInputs ? TotalInputs : log.Count;
            if (!recordInputs) FleetHost.Check(inputs == TotalInputs && expectedPrefixes is { Length: DigestBytes * MeasuredTicks }, "Playback requires complete actual input log and first-arm prefix buffer");
            for (int ordinal = 0; ordinal < inputs; ordinal++)
            {
                token.ThrowIfCancellationRequested();
                SequenceInput input;
                if (recordInputs)
                {
                    input = new(ordinal, ordinal < WarmupTicks ? SequencePhase.Warmup : SequencePhase.Measured, SequenceInputKind.Step);
                    log.Add(input); // Actual attempted input exists before execution, including a failed last input.
                }
                else input = log.Entries[ordinal]; // No second policy and no output-state restoration.
                ref var row = ref report.Rows[report.AttemptedInputs++]; row.Input = input;
                FleetHost.Check(input.Ordinal == ordinal && input.Kind == SequenceInputKind.Step &&
                    input.Phase == (ordinal < WarmupTicks ? SequencePhase.Warmup : SequencePhase.Measured), "Exact declared ordinary input order/measurement phase");
                row.Attempt = host.World.Publication.Committed.Read().Stamp;
                ulong previousSequence = host.Fleet.Publication.Sequence;
                LooseBodyFleetStatistics stats = default;
                long allocated = GC.GetAllocatedBytesForCurrentThread(); row.QpcBefore = Stopwatch.GetTimestamp();
                try { stats = host.Advance(); row.AdvanceCompleted = true; report.CompletedInputs++; }
                finally
                {
                    row.QpcAfter = Stopwatch.GetTimestamp(); row.RawAdvanceBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    row.AdvanceNanoseconds = Stopwatch.GetElapsedTime(row.QpcBefore, row.QpcAfter).TotalNanoseconds;
                    row.AdvanceCounterComplete = true;
                }
                // All observations and hashing below are outside both original and outer Advance brackets.
                row.OriginalPrepareBytes = host.PrepareAllocatedBytes; row.OriginalPrepareNanoseconds = host.PrepareNanoseconds;
                row.Statistics = stats; row.SuccessfulActiveStateChanges = host.SuccessfulActiveStateChanges;
                row.SuccessfulActiveUnchanged = host.SuccessfulActiveUnchanged; row.NewActiveAdoptions = host.NewActiveAdoptions;
                row.Publication = host.Fleet.Publication.Stamp; row.PublicationSequence = host.Fleet.Publication.Sequence;
                row.WorldAfter = host.World.Publication.Committed.Read().Stamp;
                var actualRoot = (VolumeWorldRoot)host.World.Publication.Committed.Read().Root;
                row.Terrain = actualRoot.Terrain; row.CollisionIdentity = actualRoot.Generation.CollisionIdentity;
                FleetHost.Check(row.Attempt.World == report.ActualWorld && row.Publication.World == report.ActualWorld && row.WorldAfter.World == report.ActualWorld &&
                    row.PublicationSequence == previousSequence + 1 && row.Publication.Tick == row.Attempt.Tick &&
                    row.WorldAfter.Kind == BarrierKind.BeginTick && row.WorldAfter.Tick == row.Attempt.Tick + 1 &&
                    row.Terrain == report.InitialTerrain && row.CollisionIdentity == report.InitialCollisionIdentity,
                    "Actual owner/publication/terrain binding changed during constant-input sequence");
                row.WorkloadConditionsMet = stats.Bodies == LooseBodyFleet.Capacity && stats.Active == 128 && stats.Sleeping == 1024 &&
                    stats.Sweeps is >= 128 and <= 256 && stats.HeldBodies == 0 && stats.CachedHolds == 0 && stats.WakeDebt == 0 && stats.WakeRechecks == 0 &&
                    (input.Phase == SequencePhase.Warmup || row.SuccessfulActiveStateChanges == 128 && row.SuccessfulActiveUnchanged == 0 && row.NewActiveAdoptions == 0);
                if (!row.WorkloadConditionsMet) { report.WorkloadViolationCount++; report.FirstWorkloadViolationOrdinal ??= ordinal; }
                if (input.Phase == SequencePhase.Warmup) { report.CompletedWarmups++; continue; }
                int measured = report.CompletedMeasured;
                var destination = report.Prefixes.AsSpan(measured * DigestBytes, DigestBytes);
                FleetVerificationHash.AppendTick(hash, measured, stats, host.Snapshot);
                FleetHost.Check(hash.GetCurrentHash(destination) == DigestBytes, "Complete nonresetting current hash prefix");
                row.PrefixRecorded = true; report.CompletedMeasured++;
                if (expectedPrefixes is not null)
                {
                    report.ComparedPrefixes++;
                    if (!destination.SequenceEqual(expectedPrefixes.AsSpan(measured * DigestBytes, DigestBytes)))
                    { report.MismatchedPrefixes++; report.FirstMismatchMeasuredOrdinal ??= measured; }
                }
            }
            token.ThrowIfCancellationRequested();
        }
        catch (Exception failure) { report.Failure = failure.ToString(); }
        finally
        {
            if (host is not null)
            {
                report.FinalFleetPublication = host.Fleet.Publication.Stamp;
                try { host.Dispose(); report.CoreRuntimeReleaseVerified = true; }
                catch (Exception failure) { report.ReleaseFailure = failure.ToString(); }
                try
                {
                    var final = host.Terrain.Statistics;
                    report.FinalTerrain = SequenceTerrainRelease.From(final);
                    report.TerrainReleaseVerified = final.Stopped && final.Generations == 0 && final.Readers == 0 && final.Used == default;
                }
                catch (Exception failure) { report.ReleaseFailure = report.ReleaseFailure is null ? failure.ToString() : report.ReleaseFailure + "\nAdditional cleanup observation: " + failure; }
                report.OwnerReleaseVerified = report.CoreRuntimeReleaseVerified && report.TerrainReleaseVerified && report.ReleaseFailure is null;
            }
        }
    }

    private static void PreservePrefixes(string directory, string stem, SequenceArm report)
    {
        string path = PrefixPath(directory, stem, report.Scenario, report.Role);
        try
        {
            int bytes = checked(report.CompletedMeasured * DigestBytes);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(report.Prefixes.AsSpan(0, bytes));
            FleetHost.Check(new FileInfo(path).Length == bytes, "Exact prefix artifact byte count");
            report.PrefixArtifact = new(Path.GetFileName(path), bytes, HashFile(path), report.CompletedMeasured,
                "Raw32-byte cumulative SHA-256 prefixes in zero-based measured-tick order; unused tail omitted");
        }
        catch (Exception failure) { report.ArtifactFailure = failure.ToString(); }
    }

    private static SequenceArtifact WriteInputs(string path, SequenceInputLog log)
    {
        ReadOnlySpan<byte> header = "wp18-sequence-step-input-v1\0"u8;
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(header);
            Span<byte> bytes = stackalloc byte[6];
            for (int i = 0; i < log.Count; i++)
            {
                var input = log.Entries[i]; BinaryPrimitives.WriteInt32LittleEndian(bytes, input.Ordinal);
                bytes[4] = (byte)input.Phase; bytes[5] = (byte)input.Kind; file.Write(bytes);
            }
        }
        long length = new FileInfo(path).Length;
        FleetHost.Check(length == header.Length + (long)log.Count * 6, "Exact recorded input artifact length");
        return new(Path.GetFileName(path), length, HashFile(path), log.Count, "UTF-8 schema/NUL then actual6-byte little-endian records");
    }

    private static string PrefixPath(string directory, string stem, string scenario, string role) => Path.Combine(directory, stem + "." + scenario + "." + role + ".prefixes.bin");
    private static string InputPath(string directory, string stem, string scenario) => Path.Combine(directory, stem + "." + scenario + ".inputs.bin");
    private static void RequireFresh(string path) { if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Fresh sequence output required: " + path); }
    private static string HashFile(string path) { using var file = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(file)); }

    private enum SequencePhase : byte { Warmup = 1, Measured }
    private enum SequenceInputKind : byte { Step = 1 }
    private readonly record struct SequenceInput(int Ordinal, SequencePhase Phase, SequenceInputKind Kind);
    private readonly record struct SequenceArtifact(string File, long Bytes, string Sha256, int Records, string Encoding);
    private readonly record struct SequenceMismatch(int MeasuredOrdinal, string ExpectedPrefix, string ActualPrefix);
    private sealed class SequenceInputLog
    {
        internal readonly SequenceInput[] Entries = new SequenceInput[TotalInputs];
        internal int Count;
        internal void Add(SequenceInput input) { FleetHost.Check(Count < Entries.Length && input.Ordinal == Count, "Bounded actual input log"); Entries[Count++] = input; }
    }
    private struct SequenceRow
    {
        public SequenceInput Input;
        public bool AdvanceCompleted, AdvanceCounterComplete, PrefixRecorded, WorkloadConditionsMet;
        public long QpcBefore, QpcAfter, RawAdvanceBytes;
        public long? OriginalPrepareBytes;
        public double AdvanceNanoseconds;
        public double? OriginalPrepareNanoseconds;
        public LooseBodyFleetStatistics Statistics;
        public int SuccessfulActiveStateChanges, SuccessfulActiveUnchanged, NewActiveAdoptions;
        public BarrierStamp Attempt, Publication, WorldAfter;
        public ulong PublicationSequence;
        public VolumePublicationInfo Terrain;
        public Guid CollisionIdentity;
    }
    private sealed class SequencePair(string scenario)
    {
        internal readonly SequenceInputLog Log = new();
        public string Scenario { get; } = scenario;
        public SequenceArm Live { get; } = new(scenario, "live-record");
        public SequenceArm Playback { get; } = new(scenario, "input-playback");
        public int RecordedInputs => Log.Count;
        public SequenceMismatch? FirstMismatch => Playback.FirstMismatchMeasuredOrdinal is { } ordinal ?
            new(ordinal, Convert.ToHexStringLower(Live.Prefixes.AsSpan(ordinal * DigestBytes, DigestBytes)),
                Convert.ToHexStringLower(Playback.Prefixes.AsSpan(ordinal * DigestBytes, DigestBytes))) : null;
        public bool DeclaredInputsMatch { get; set; }
        public string? ComparisonFailure { get; set; }
        public SequenceArtifact? InputArtifact { get; set; }
        public string? InputArtifactFailure { get; set; }
    }
    private sealed class SequenceArm(string scenario, string role)
    {
        internal readonly byte[] Prefixes = new byte[DigestBytes * MeasuredTicks];
        internal readonly SequenceRow[] Rows = new SequenceRow[TotalInputs];
        public string Scenario { get; } = scenario;
        public string Role { get; } = role;
        public bool ConstructorAttempted, HostConstructed, QuietSleepersVerified, CoreRuntimeReleaseVerified, TerrainReleaseVerified, OwnerReleaseVerified;
        public int ConstructorSleepingBootstrapTicks, AttemptedInputs, CompletedInputs, CompletedWarmups, CompletedMeasured;
        public int WorkloadViolationCount, ComparedPrefixes, MismatchedPrefixes;
        public int? FirstWorkloadViolationOrdinal, FirstMismatchMeasuredOrdinal;
        public WorldId ActualWorld;
        public Guid InitialCollisionIdentity;
        public VolumePublicationInfo InitialTerrain;
        public BarrierStamp InitialFleetPublication, FinalFleetPublication;
        public string? Failure, ReleaseFailure, ArtifactFailure;
        public SequenceArtifact? PrefixArtifact;
        public SequenceTerrainRelease? FinalTerrain;
        public ArraySegment<SequenceRow> ObservedRows => new(Rows, 0, AttemptedInputs);
        public bool CompleteSequence => HostConstructed && CompletedInputs == TotalInputs && CompletedWarmups == WarmupTicks && CompletedMeasured == MeasuredTicks && Failure is null;
        public long? RawMeasuredAdvanceByteTotal => SumRaw(false);
        public long? RawMeasuredPrepareByteTotal => SumRaw(true);
        public int NonzeroMeasuredAdvanceRows => CountRaw(false, false);
        public int NegativeMeasuredAdvanceRows => CountRaw(false, true);
        public int NonzeroMeasuredPrepareRows => CountRaw(true, false);
        public int NegativeMeasuredPrepareRows => CountRaw(true, true);
        public int ObservedMeasuredRows => CompletedInputs > WarmupTicks ? CompletedInputs - WarmupTicks : 0;
        public int MissingMeasuredAdvanceCounters => CountMissing(false);
        public int MissingMeasuredPrepareCounters => CountMissing(true);
        private long? SumRaw(bool prepare)
        {
            long total = 0; int observed = 0;
            for (int i = 0; i < AttemptedInputs; i++)
            {
                ref readonly var row = ref Rows[i]; if (row.Input.Phase != SequencePhase.Measured) continue;
                long? value = prepare ? row.OriginalPrepareBytes : row.AdvanceCounterComplete ? row.RawAdvanceBytes : null;
                if (value is not { } actual) return null;
                total = checked(total + actual); observed++;
            }
            return observed == 0 ? null : total;
        }
        private int CountMissing(bool prepare)
        {
            int count = 0;
            for (int i = 0; i < AttemptedInputs; i++)
            {
                ref readonly var row = ref Rows[i]; if (row.Input.Phase != SequencePhase.Measured) continue;
                if (prepare ? !row.OriginalPrepareBytes.HasValue : !row.AdvanceCounterComplete) count++;
            }
            return count;
        }
        private int CountRaw(bool prepare, bool negative)
        {
            int count = 0;
            for (int i = 0; i < AttemptedInputs; i++)
            {
                ref readonly var row = ref Rows[i]; if (row.Input.Phase != SequencePhase.Measured) continue;
                long? value = prepare ? row.OriginalPrepareBytes : row.AdvanceCounterComplete ? row.RawAdvanceBytes : null;
                if (value is { } actual && (negative ? actual < 0 : actual != 0)) count++;
            }
            return count;
        }
    }
    private readonly record struct SequenceTerrainRelease(int Generations, int Readers, bool Stopped, long CpuBytes, long NativeBytes,
        long UploadBytes, long RetirementBytes, int DensityJobs, int MeshJobs, int QueueSlots, int LeaseSlots, int RetirementSlots)
    {
        internal static SequenceTerrainRelease From(VolumeStreamingStatistics value) => new(value.Generations, value.Readers, value.Stopped,
            value.Used.CpuBytes, value.Used.NativeBytes, value.Used.UploadBytes, value.Used.RetirementBytes,
            value.Used.DensityJobs, value.Used.MeshJobs, value.Used.QueueSlots, value.Used.LeaseSlots, value.Used.RetirementSlots);
    }
}
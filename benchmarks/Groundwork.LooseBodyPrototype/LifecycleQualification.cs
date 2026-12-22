using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// Isolated portable lifecycle evidence. It does not qualify installed or whole-frame behavior.
internal static class LifecycleQualification
{
    internal const int MaximumInputs = 64, BootstrapSteps = 2, MaximumRows = MaximumInputs + BootstrapSteps;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IncludeFields = true };

    internal static int Run(string output)
    {
        string path = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        RequireFresh(path);
        string stem = Path.GetFileNameWithoutExtension(path);
        string directory = Path.GetDirectoryName(path)!;
        string[] scenarios = ["mixed-lod-plane", "mixed-lod-slope-wall"];
        var pairs = new LifecyclePairReport[scenarios.Length];
        for (int i = 0; i < pairs.Length; i++)
        {
            pairs[i] = new(scenarios[i]);
            RequireFresh(SidecarPath(directory, stem, scenarios[i], "live-record"));
            RequireFresh(SidecarPath(directory, stem, scenarios[i], "input-playback"));
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        for (int i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];
            Execute(pair.Live, pair.Log, recordInputs: true, deadline.Token);
            if (pair.Live.FunctionalCaseStatus == "PASSED" && pair.Live.OwnerReleaseVerified && !deadline.IsCancellationRequested)
            {
                Execute(pair.Playback, pair.Log, recordInputs: false, deadline.Token);
                if (pair.Playback.FunctionalCaseStatus == "PASSED" && pair.Playback.OwnerReleaseVerified)
                {
                    try { ComparePair(pair); pair.ExactInputReplayStatus = "PASSED"; }
                    catch (Exception failure) { pair.PairFailure = failure.ToString(); pair.ExactInputReplayStatus = "CHANGES REQUIRED"; }
                }
            }
            pair.Inputs = pair.Log.Entries.AsSpan(0, pair.Log.Count).ToArray();
            pair.InputSha256 = HashInputs(pair.Inputs);
            // Write retained complete states even for a failed or partial arm. No token check drops evidence.
            PreserveStates(directory, stem, pair.Live);
            PreserveStates(directory, stem, pair.Playback);
            if (deadline.IsCancellationRequested) break;
        }
        bool timedOut = deadline.IsCancellationRequested;
        bool functional = !timedOut && pairs.All(p => p.ExactInputReplayStatus == "PASSED" &&
            p.Live.StateArtifactRoundTripStatus == "PASSED" && p.Playback.StateArtifactRoundTripStatus == "PASSED");
        bool rawZero = pairs.All(p => p.Live.RawWarmedAdvanceCounterStatus == "PASSED" && p.Playback.RawWarmedAdvanceCounterStatus == "PASSED");
        var report = new
        {
            schema = "wp18-portable-lifecycle-input-replay-v1", diagnosticOnly = true,
            portableLifecycleFunctionStatus = functional ? "PASSED" : "BLOCKED_OR_CHANGES_REQUIRED",
            portableDiagnosticStatus = functional && rawZero ? "PASSED" : "BLOCKED_OR_CHANGES_REQUIRED",
            originalWarmedAdvanceCounterStatus = rawZero ? "PASSED" : "BLOCKED_OR_CHANGES_REQUIRED",
            fullWp18Qualification = "BLOCKED_INCOMPLETE_WP18_MATRIX", timedOut,
            environment = new
            {
                utc = DateTimeOffset.UtcNow, runtime = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(), os = RuntimeInformation.OSDescription,
                stopwatchFrequency = Stopwatch.Frequency, binarySha256 = HashFile(Assembly.GetExecutingAssembly().Location),
                voxelsBinarySha256 = HashFile(typeof(LooseBodyFleet).Assembly.Location), queryLimits = VolumeQueryLimits.Default,
            },
            protocol = "Per terrain: same existing FleetHost and Core/terrain authority; two explicitly retained bootstrap steps, then 32 accepted steps, four host-paused Core ticks, one Prepare/Cancel, two coverage-held Core ticks, actual coverage-restoration Movement publication, and actual frame rebase/Movement publication. Maximum64 recorded commands. The first arm emits and records host inputs as it progresses; playback consumes exactly that log and never reruns the policy or installs output snapshots.",
            pairs,
            identityRule = "Raw identities are never rewritten. Each fresh arm retains its actual nonzero process-unique WorldId and validates all recorded Core/Fleet/prepared-proposal and journal stamps against that world. Cross-arm stamp comparison applies exactly one explicit bijection from the live WorldId to its different playback WorldId; Tick, Kind, Epoch and Revision remain exact. Collision-generation GUIDs are also fresh by design: actual values remain retained/nonempty/changed on replacement and only their cross-arm equality is excluded. Body IDs/state/settings/wake/status, terrain generation/revision/plan and complete view/frame identities remain exact. Unexpected Movement/Edit/OreConflict journal payloads are refused by this narrow protocol, never implicitly normalized.",
            counterRule = "Each command keeps its raw full-command calling-thread counter and QPC interval; accepted steps additionally retain the unchanged original Advance read/Prepare counter. Snapshot/hash/journal checking and report emission occur after those brackets. Nonzero/negative counters remain failures for their stated zero gate, never subtracted or filtered. Terrain-build commands intentionally include construction allocations and are not warmed physics-step samples.",
            observationMemory = "Fixed typed arrays are reported separately. Each complete snapshot array is written to a fresh gzip JSON sidecar, decoded after writing and bit-compared against every retained slot. The temporary decoded array is capped by the self-produced fixed snapshot slot count. This diagnostic history is not production feature data and supplies no complete8MiB feature-data peak qualification.",
            sourceLoopQueryAttribution = "Paused ticks perform no ReadPhysicsTick/Fleet.Prepare; coverage-held reads must refuse before invoking their callback. Last-committed Statistics are retained as such, never relabelled as newly executed zero-query work.",
            timingQualification = "NOT APPLICABLE: bounded functional observations, not the five>=10000-tick timing campaign.",
            wyuLivePlayback = "BLOCKED: this portable host/controller replay is not the package-backed WYU game loop, renderer, installed UI or live player input capture.",
            integratedCpuFrame = "BLOCKED: no actual WYU whole-frame paired +1ms p95/+2ms p99 comparison.",
            protectedMovementFirstEditPerformance = "BLOCKED: two planned portable Movement rebuilds prove this fixture's restoration path only. No competing scheduler load, protected FirstEdit latency or R09 claim.",
            runtimeGates = "#226/#214 and all Runtime/default/qualification gates unchanged.",
            timeoutRule = "80-second cooperative construction/action/compare deadline; cleanup and raw-state preservation are always attempted. An external parent-owned hard process timeout is mandatory because constructors, meshing, Advance and report I/O are synchronous.",
        };
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(file, report, Options);
        Console.WriteLine(path);
        return functional && rawZero ? 0 : 2;
    }

    private static void Execute(LifecycleCaseReport report, LifecycleInputLog log, bool recordInputs, CancellationToken token)
    {
        FleetHost? host = null;
        try
        {
            token.ThrowIfCancellationRequested();
            host = new FleetHost(report.Scenario);
            FleetHost activeHost = host;
            activeHost.InitializeLifecycle(report, token);
            if (recordInputs)
            {
                void Emit(LifecycleInputKind kind, PlanetVector position = default)
                {
                    token.ThrowIfCancellationRequested();
                    var input = new LifecycleInput(log.Count, kind, position);
                    log.Add(input); // Record an attempted input before execution, including a failed last command.
                    activeHost.ApplyLifecycle(input, report, token);
                }
                // This policy executes only in the first arm. Progress is based on actual accepted steps.
                while (report.AcceptedSteps < 8) Emit(LifecycleInputKind.Step);
                for (int i = 0; i < 4; i++) Emit(LifecycleInputKind.PausedFrame);
                while (report.AcceptedSteps < 16) Emit(LifecycleInputKind.Step);
                Emit(LifecycleInputKind.PrepareAndCancel);
                Emit(LifecycleInputKind.LoseCoverage);
                for (int i = 0; i < 2; i++) Emit(LifecycleInputKind.CoverageHeldFrame);
                Emit(LifecycleInputKind.RestoreCoverage);
                while (report.AcceptedSteps < 24) Emit(LifecycleInputKind.Step);
                Emit(LifecycleInputKind.Rebase, new(1000, 0, 0));
                while (report.AcceptedSteps < 32) Emit(LifecycleInputKind.Step);
            }
            else
            {
                FleetHost.Check(log.Count is > 0 and <= MaximumInputs, "Playback requires the actual bounded recorded input log");
                for (int i = 0; i < log.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    FleetHost.Check(log.Entries[i].Ordinal == i, "Playback input order");
                    activeHost.ApplyLifecycle(log.Entries[i], report, token);
                }
            }
            token.ThrowIfCancellationRequested();
            FleetHost.ValidateLifecycle(report);
            report.FunctionalCaseStatus = "PASSED";
        }
        catch (Exception failure) { report.Failure = failure.ToString(); report.FunctionalCaseStatus = "BLOCKED_OR_CHANGES_REQUIRED"; }
        finally
        {
            if (host is not null)
            {
                try { host.ReleaseLifecycle(report); }
                catch (Exception failure) { report.ReleaseFailure = failure.ToString(); report.OwnerReleaseVerified = false; }
            }
        }
    }

    private static void ComparePair(LifecyclePairReport pair)
    {
        var a = pair.Live; var b = pair.Playback;
        FleetHost.Check(a.JournalComplete && b.JournalComplete && !a.JournalInvalid && !b.JournalInvalid &&
            a.JournalCount > 0 && b.JournalCount > 0, "Replay requires valid complete final journals after Stop/Drain cleanup");
        ValidateWorldIdentity(a); ValidateWorldIdentity(b); // Includes events appended during actual cleanup.
        FleetHost.Check(a.ActualWorld.Value != 0 && b.ActualWorld.Value != 0 && a.ActualWorld != b.ActualWorld,
            "Fresh lifecycle arms require different actual process-unique WorldIds");
        pair.WorldMapping = new(a.ActualWorld, b.ActualWorld);
        FleetHost.Check(a.UsedRows == b.UsedRows && a.CompletedCommands == b.CompletedCommands && a.UsedRows == 44, "Replay row count");
        for (int i = 0; i < a.UsedRows; i++)
        {
            ref readonly var x = ref a.Rows[i]; ref readonly var y = ref b.Rows[i];
            FleetHost.Check(x.Completed && y.Completed && x.Input.Ordinal == y.Input.Ordinal && x.Input.Kind == y.Input.Kind &&
                SameVector(x.Input.RebasePosition, y.Input.RebasePosition), "Replay exact recorded command bits");
            FleetHost.Check(SameMappedStamp(x.WorldBefore, y.WorldBefore, a.ActualWorld, b.ActualWorld) &&
                SameMappedStamp(x.WorldAfter, y.WorldAfter, a.ActualWorld, b.ActualWorld) &&
                x.FleetSequenceBefore == y.FleetSequenceBefore && x.FleetSequenceAfter == y.FleetSequenceAfter &&
                SameMappedStamp(x.FleetStampBefore, y.FleetStampBefore, a.ActualWorld, b.ActualWorld) &&
                SameMappedStamp(x.FleetStampAfter, y.FleetStampAfter, a.ActualWorld, b.ActualWorld), "Replay exact Core/Fleet publication identity under the explicit world bijection");
            FleetHost.Check(SameTerrain(x.TerrainBefore, y.TerrainBefore) && SameTerrain(x.TerrainAfter, y.TerrainAfter) &&
                SameView(x.ViewBefore, y.ViewBefore) && SameView(x.ViewAfter, y.ViewAfter), "Replay exact terrain/view/frame identity without revision normalization");
            FleetHost.Check(x.CollisionBefore != Guid.Empty && x.CollisionAfter != Guid.Empty && y.CollisionBefore != Guid.Empty && y.CollisionAfter != Guid.Empty,
                "Each replay arm retains real collision nonces");
            FleetHost.Check(x.Statistics == y.Statistics && x.ReadStatus == y.ReadStatus && x.ReadCallbackEntered == y.ReadCallbackEntered &&
                x.PreparedProposalSequence == y.PreparedProposalSequence &&
                SameMappedStamp(x.PreparedProposalStamp, y.PreparedProposalStamp, a.ActualWorld, b.ActualWorld, allowDefault: true) &&
                x.MovementHeldBefore == y.MovementHeldBefore && x.MovementHeldAfter == y.MovementHeldAfter &&
                x.CurrentFrameBefore == y.CurrentFrameBefore && x.CurrentFrameAfter == y.CurrentFrameAfter && x.BodyCount == y.BodyCount,
                "Replay complete statuses and counts");
            FleetHost.Check(x.BodyCount == LooseBodyFleet.Capacity, "Replay complete full workload snapshot");
            for (int body = 0; body < x.BodyCount; body++)
                FleetHost.Check(FleetHost.WakeSameSnapshotBits(a.Snapshots[x.SnapshotOffset + body], b.Snapshots[y.SnapshotOffset + body]),
                    "Playback changed an exact full body state/settings/revision/wake/status");
        }
        FleetHost.Check(a.JournalCount == b.JournalCount && a.ExpectedMovementCount == b.ExpectedMovementCount, "Replay journal counts");
        for (int i = 0; i < a.JournalCount; i++)
            FleetHost.Check(SameMappedJournal(a.Journal[i], b.Journal[i], a.ActualWorld, b.ActualWorld),
                "Replay complete logical journal equality under only the explicit stamp world bijection");
        // No event timing is enabled. If it is later enabled, timestamps need an explicit separate comparison rule.
    }

    internal static void ValidateWorldIdentity(LifecycleCaseReport report)
    {
        var world = report.ActualWorld;
        FleetHost.Check(world.Value != 0, "Lifecycle retains its actual allocated WorldId");
        for (int i = 0; i < report.UsedRows; i++)
        {
            ref readonly var row = ref report.Rows[i];
            FleetHost.Check(row.WorldBefore.World == world && row.WorldAfter.World == world &&
                row.FleetStampBefore.World == world && row.FleetStampAfter.World == world,
                "Every retained Core/Fleet stamp belongs to its actual arm world");
            FleetHost.Check(row.PreparedProposalSequence == 0 ? row.PreparedProposalStamp == default : row.PreparedProposalStamp.World == world,
                "Prepared proposal identity is either the exact absent default or its actual arm world");
        }
        for (int i = 0; i < report.JournalCount; i++)
        {
            ref readonly var value = ref report.Journal[i];
            FleetHost.Check(value.Stamp is not { } stamp || stamp.World == world, "Every actual journal stamp belongs to its arm world");
            FleetHost.Check(value.Movement is null && value.Edit is null && value.OreInventoryConflict is null,
                "Unexpected nested movement/edit/inventory evidence is outside this lifecycle protocol");
        }
        report.WorldIdentityStatus = "PASSED";
    }

    private static bool SameMappedStamp(BarrierStamp a, BarrierStamp b, WorldId liveWorld, WorldId playbackWorld, bool allowDefault = false) =>
        allowDefault && a == default && b == default ||
        a.World == liveWorld && b.World == playbackWorld && a.Tick == b.Tick && a.Kind == b.Kind && a.Epoch == b.Epoch && a.Revision == b.Revision;

    private static bool SameMappedJournal(VolumeStreamingEvent a, VolumeStreamingEvent b, WorldId liveWorld, WorldId playbackWorld) =>
        a.Sequence == b.Sequence && a.Kind == b.Kind && a.Generation == b.Generation &&
        a.Stamp.HasValue == b.Stamp.HasValue &&
        (!a.Stamp.HasValue || SameMappedStamp(a.Stamp.Value, b.Stamp!.Value, liveWorld, playbackWorld)) &&
        SameView(a.View, b.View) && a.TerrainRevision == b.TerrainRevision && a.Frame == b.Frame &&
        a.Movement is null && b.Movement is null && a.Edit is null && b.Edit is null &&
        a.EditStatus == b.EditStatus && a.OreInventoryConflict is null && b.OreInventoryConflict is null && a.MonotonicTimestamp == b.MonotonicTimestamp;
    internal static bool SameView(VolumeViewIdentity a, VolumeViewIdentity b) => a.RendererEpoch == b.RendererEpoch && a.View == b.View &&
        a.Frame.Revision == b.Frame.Revision && SameVector(a.Frame.Origin, b.Frame.Origin);
    internal static bool SameTerrain(VolumePublicationInfo a, VolumePublicationInfo b) => a.Generation == b.Generation &&
        a.TerrainRevision == b.TerrainRevision && SameView(a.View, b.View) && a.Minimum == b.Minimum && a.Width == b.Width &&
        string.Equals(a.PlanIdentity, b.PlanIdentity, StringComparison.Ordinal);
    private static bool SameVector(PlanetVector a, PlanetVector b) => BitConverter.DoubleToInt64Bits(a.X) == BitConverter.DoubleToInt64Bits(b.X) &&
        BitConverter.DoubleToInt64Bits(a.Y) == BitConverter.DoubleToInt64Bits(b.Y) && BitConverter.DoubleToInt64Bits(a.Z) == BitConverter.DoubleToInt64Bits(b.Z);
    private static void RequireFresh(string path) { if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Fresh lifecycle output required: " + path); }
    private static string SidecarPath(string directory, string stem, string scenario, string role) => Path.Combine(directory, stem + "." + scenario + "." + role + ".states.json.gz");
    private static string HashFile(string path) { using var file = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(file)); }
    private static string HashInputs(ReadOnlySpan<LifecycleInput> inputs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); hash.AppendData("wp18-lifecycle-input-v1\0"u8);
        Span<byte> bytes = stackalloc byte[29];
        foreach (var input in inputs)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes, input.Ordinal); bytes[4] = (byte)input.Kind;
            BinaryPrimitives.WriteInt64LittleEndian(bytes[5..], BitConverter.DoubleToInt64Bits(input.RebasePosition.X));
            BinaryPrimitives.WriteInt64LittleEndian(bytes[13..], BitConverter.DoubleToInt64Bits(input.RebasePosition.Y));
            BinaryPrimitives.WriteInt64LittleEndian(bytes[21..], BitConverter.DoubleToInt64Bits(input.RebasePosition.Z)); hash.AppendData(bytes);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    private static void PreserveStates(string directory, string stem, LifecycleCaseReport report)
    {
        try { WriteStates(directory, stem, report); }
        catch (Exception failure)
        {
            report.StateArtifactFailure = failure.ToString();
            report.StateArtifactRoundTripStatus = "CHANGES REQUIRED";
        }
    }
    private static void WriteStates(string directory, string stem, LifecycleCaseReport report)
    {
        string path = SidecarPath(directory, stem, report.Scenario, report.Role);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            JsonSerializer.Serialize(gzip, new ArraySegment<LooseBodySnapshot>(report.Snapshots, 0, report.RetainedSnapshotSlots), Options);
        report.StateArtifact = new(Path.GetFileName(path), new FileInfo(path).Length, HashFile(path), report.RetainedSnapshotSlots,
            "Array of complete LooseBodySnapshot values. Row SnapshotOffset/BodyCount select actual bodies; unused capacity slots retain default values. Every decoded slot is bit-compared with its original retained value.");
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var decoded = new GZipStream(source, CompressionMode.Decompress);
        var restored = JsonSerializer.Deserialize<LooseBodySnapshot[]>(decoded, Options) ??
            throw new InvalidOperationException("Lifecycle snapshot sidecar decoded null");
        FleetHost.Check(report.RetainedSnapshotSlots is >= 0 and <= MaximumRows * LooseBodyFleet.Capacity &&
            restored.Length == report.RetainedSnapshotSlots, "Lifecycle snapshot sidecar exact bounded slot count");
        for (int i = 0; i < restored.Length; i++)
            FleetHost.Check(FleetHost.WakeSameSnapshotBits(report.Snapshots[i], restored[i]),
                "Lifecycle snapshot JSON roundtrip changed actual scalar bits or identity");
        report.StateArtifactRoundTripStatus = "PASSED";
    }
}

internal enum LifecycleInputKind : byte { Step = 1, PausedFrame, PrepareAndCancel, LoseCoverage, CoverageHeldFrame, RestoreCoverage, Rebase }
internal readonly record struct LifecycleInput(int Ordinal, LifecycleInputKind Kind, PlanetVector RebasePosition);
internal sealed class LifecycleInputLog
{
    internal readonly LifecycleInput[] Entries = new LifecycleInput[LifecycleQualification.MaximumInputs];
    internal int Count;
    internal void Add(LifecycleInput input) { FleetHost.Check(Count < Entries.Length && input.Ordinal == Count, "Bounded ordered lifecycle input log"); Entries[Count++] = input; }
}
internal sealed class LifecyclePairReport(string scenario)
{
    internal readonly LifecycleInputLog Log = new();
    public string Scenario { get; } = scenario;
    public LifecycleWorldMapping? WorldMapping { get; set; }
    public LifecycleInput[] Inputs { get; set; } = [];
    public string InputSha256 { get; set; } = "";
    public string ExactInputReplayStatus { get; set; } = "BLOCKED";
    public string? PairFailure { get; set; }
    public LifecycleCaseReport Live { get; } = new(scenario, "live-record");
    public LifecycleCaseReport Playback { get; } = new(scenario, "input-playback");
}
internal readonly record struct LifecycleWorldMapping(WorldId LiveWorld, WorldId PlaybackWorld);
internal readonly record struct LifecycleStateArtifact(string File, long Bytes, string Sha256, int SnapshotSlots, string Encoding);
internal struct LifecycleRow
{
    public LifecycleInput Input;
    public bool Bootstrap, Completed, RawCounterComplete, SnapshotCaptured, ReadCallbackEntered;
    public string? Failure, PrepareCounterOrigin;
    public BarrierStamp WorldBefore, WorldAfter, FleetStampBefore, FleetStampAfter;
    public ulong FleetSequenceBefore, FleetSequenceAfter, PreparedProposalSequence;
    public BarrierStamp PreparedProposalStamp;
    public VolumePublicationInfo TerrainBefore, TerrainAfter;
    public VolumeViewIdentity ViewBefore, ViewAfter;
    public Guid CollisionBefore, CollisionAfter;
    public bool MovementHeldBefore, MovementHeldAfter, CurrentFrameBefore, CurrentFrameAfter;
    public VolumePhysicsReadStatus? ReadStatus;
    public LooseBodyFleetStatistics Statistics;
    public long QpcBefore, QpcAfter, RawCommandCallingThreadBytes;
    public long? RawReadPrepareBytes;
    public double FullCommandNanoseconds;
    public double? ReadPrepareNanoseconds;
    public int SnapshotOffset, BodyCount;
}
internal sealed class LifecycleCaseReport(string scenario, string role)
{
    internal readonly LifecycleRow[] Rows = new LifecycleRow[LifecycleQualification.MaximumRows];
    internal readonly LooseBodySnapshot[] Snapshots = new LooseBodySnapshot[LifecycleQualification.MaximumRows * LooseBodyFleet.Capacity];
    internal readonly VolumeStreamingEvent[] Journal = new VolumeStreamingEvent[128];
    internal readonly ulong[] ExpectedMovements = new ulong[2];
    internal int UsedRows, JournalCount, ExpectedMovementCount, RetainedSnapshotSlots;
    internal bool JournalInvalid;
    internal ulong FirstJournalSequence, LastJournalSequence;
    public string Scenario { get; } = scenario;
    public string Role { get; } = role;
    public WorldId ActualWorld { get; set; }
    public string WorldIdentityStatus { get; set; } = "BLOCKED";
    public string FunctionalCaseStatus { get; set; } = "BLOCKED";
    public string? Failure { get; set; }
    public string? ReleaseFailure { get; set; }
    public bool OwnerReleaseVerified { get; set; }
    public ShutdownSettlement? RuntimeSettlement { get; set; }
    [JsonIgnore] public VolumeStreamingStatistics? FinalTerrainStatistics { get; set; }
    public LifecycleTerrainStatistics? FinalTerrain => FinalTerrainStatistics is { } value ? LifecycleTerrainStatistics.From(value) : null;
    public string PublicationProfile { get; set; } = "";
    public long CorePublicationBackingBytes { get; set; }
    public int BootstrapAcceptedSteps { get; set; }
    public int AcceptedSteps { get; set; }
    public int CompletedCommands { get; set; }
    public int PausedFrames { get; set; }
    public int CoverageHeldFrames { get; set; }
    public int CanceledProposals { get; set; }
    public int CoverageLosses { get; set; }
    public int CoverageRestorations { get; set; }
    public int ActualRebases { get; set; }
    public bool JournalComplete { get; set; }
    public string JournalScope { get; } = "Starts after existing FleetHost terrain bootstrap and covers two retained fixture steps, every logged command and cleanup. It does not claim capture of constructor events already drained before attachment.";
    public ArraySegment<LifecycleRow> ObservedRows => new(Rows, 0, UsedRows);
    public ArraySegment<VolumeStreamingEvent> ObservedJournal => new(Journal, 0, JournalCount);
    public LifecycleStateArtifact? StateArtifact { get; set; }
    public string StateArtifactRoundTripStatus { get; set; } = "BLOCKED";
    public string? StateArtifactFailure { get; set; }
    public long FixedObservationArrayBytes => 32L + (long)Rows.Length * Unsafe.SizeOf<LifecycleRow>() +
        32L + (long)Snapshots.Length * Unsafe.SizeOf<LooseBodySnapshot>() +
        32L + (long)Journal.Length * Unsafe.SizeOf<VolumeStreamingEvent>() + 32L + (long)ExpectedMovements.Length * sizeof(ulong);
    public string RawWarmedAdvanceCounterStatus
    {
        get
        {
            int count = 0;
            for (int i = 0; i < UsedRows; i++)
            {
                ref readonly var row = ref Rows[i];
                if (row.Bootstrap || row.Input.Kind != LifecycleInputKind.Step) continue;
                count++;
                if (!row.Completed || !row.RawCounterComplete || row.RawCommandCallingThreadBytes != 0 || row.RawReadPrepareBytes != 0)
                    return "CHANGES REQUIRED";
            }
            return count == 32 ? "PASSED" : "BLOCKED";
        }
    }
}

// Resource DTOs deliberately omit VolumeResources.Retained, which is recursively typed.
internal readonly record struct LifecycleResourceDimensions(long CpuBytes, long NativeBytes, long UploadBytes,
    long RetirementBytes, int DensityJobs, int MeshJobs, int QueueSlots, int LeaseSlots, int RetirementSlots)
{
    internal static LifecycleResourceDimensions From(VolumeResources value) => new(value.CpuBytes, value.NativeBytes,
        value.UploadBytes, value.RetirementBytes, value.DensityJobs, value.MeshJobs, value.QueueSlots, value.LeaseSlots, value.RetirementSlots);
}
internal readonly record struct LifecycleTerrainStatistics(LifecycleResourceDimensions Used, LifecycleResourceDimensions Peak,
    int Generations, int Readers, bool MovementHeld, bool Stopped)
{
    internal static LifecycleTerrainStatistics From(VolumeStreamingStatistics value) => new(LifecycleResourceDimensions.From(value.Used),
        LifecycleResourceDimensions.From(value.Peak), value.Generations, value.Readers, value.MovementHeld, value.Stopped);
}
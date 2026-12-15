#if WP18_COLLISION_WORK_DIAGNOSTIC
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// Only compiled into explicitly marked diagnostic assemblies, never called by the normal campaign.
internal static class CollisionWorkDiagnostic
{
    private const int WarmupTicks=256, MeasuredTicks=10000, TotalTicks=WarmupTicks+MeasuredTicks;
    private static readonly JsonSerializerOptions Options=new() { IncludeFields=true, WriteIndented=true,
        NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    internal static int Run(string output)
    {
        string path=Path.GetFullPath(output), directory=Path.GetDirectoryName(path)!, stem=Path.GetFileNameWithoutExtension(path);
        Directory.CreateDirectory(directory);
        string[] scenarios=["mixed-lod-plane","mixed-lod-slope-wall"];
        var arms=scenarios.Select(s=>new WorkArm(s,Path.Combine(directory,stem+"."+s+".rows.json.gz"))).ToArray();
        RequireFresh(path); foreach(var arm in arms) RequireFresh(arm.RowPath);
        using var reportFile=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(180));
        foreach(var arm in arms)
        {
            Execute(arm,deadline.Token);
            PreserveRows(arm);
            // No simultaneous independent process budgets and no second host after failed settlement.
            if(!arm.OwnerReleased || deadline.IsCancellationRequested) break;
        }
        var assembly=Assembly.GetExecutingAssembly();
        var provenance=new List<object>(); string? provenanceFailure=null;
        try
        {
            foreach(var value in new[]{assembly,typeof(LooseBodyFleet).Assembly,typeof(WorldId).Assembly})
                provenance.Add(new { kind="assembly",path=value.Location,sha256=Hash(value.Location),
                    informationalVersion=value.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                    diagnosticMarker=value.GetCustomAttributes<AssemblyMetadataAttribute>().Where(x=>x.Key=="WP18_COLLISION_WORK_DIAGNOSTIC").Select(x=>x.Value).ToArray() });
            string root=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!,"../.."));
            foreach(string relative in new[]{"src/Groundwork.Voxels/VolumeCollisionWorkCounters.cs","src/Groundwork.Voxels/LooseBodyFleet.cs","src/Groundwork.Voxels/LooseBodyFleetFailedSteps.cs",
                "src/Groundwork.Voxels/LooseSpherePhysics.cs","src/Groundwork.Voxels/VolumePhysicsRead.cs","src/Groundwork.Voxels/VolumeCollision.cs",
                "src/Groundwork.Voxels/VolumeCollisionCoherentCache.cs","benchmarks/Groundwork.LooseBodyPrototype/FleetHost.cs",
                "benchmarks/Groundwork.LooseBodyPrototype/CollisionWorkDiagnostic.cs","eng/Wp18.CollisionWork.props"})
            { string source=Path.Combine(root,relative); provenance.Add(new { kind="source-at-observation",path=source,sha256=Hash(source) }); }
        }
        catch(Exception failure) { provenanceFailure=failure.ToString(); }
        bool casesComplete=provenanceFailure is null && arms.All(a=>a.Complete);
        using var writer=new Utf8JsonWriter(reportFile,new JsonWriterOptions { Indented=true });
        writer.WriteStartObject(); writer.WriteString("schema","wp18-actual-collision-work-v2");
        writer.WritePropertyName("evidence");
        JsonSerializer.Serialize(writer,new
        {
            diagnosticOnly=true, runtimeGates="UNCHANGED", fullWp18Qualification="BLOCKED_REMAINING_GATES",
            utc=DateTimeOffset.UtcNow,processId=Environment.ProcessId,runtime=RuntimeInformation.FrameworkDescription,
            os=RuntimeInformation.OSDescription,architecture=RuntimeInformation.ProcessArchitecture.ToString(),stopwatchFrequency=Stopwatch.Frequency,
            warmupTicks=WarmupTicks,measuredTicks=MeasuredTicks,provenance,provenanceFailure,
            inputRule="Each row declares one constant original ordinary Step before execution. Both original FleetHost constructors, geometry, settings, Core adoption and original Advance are unchanged. No outputs are fed back, no secondary simulation or replay is invoked by this collector.",
            counterBoundary="Caller-owned scalar counters reset before outer QPC/GC bracket. Exactly one Advance is bracketed. Snapshot/validation/reporting occur afterwards. Original Prepare counters are retained without normalization, including nonzero or negative values; this instrumented run qualifies neither timing nor heap.",
            scope="Actual StepBody after failed-step memo shortcut; actual sphere sweeps; ordinary Sweep advancement iterations/mesh visits/SegmentTriangle calls/separating-proof attempts and successes; real coherent-cache branches; admitted logical skip ordinals. Certificate-internal geometry operations, Ray, HoldTrace diagnostic replays and constructor/bootstrap work are NOT counted.",
            stageRule="Exclusive raw QPC wall-time partitions under one outer Advance scope, including clock/observer overhead; never subtracted or treated as CPU time. SphereResponse excludes nested queries; BodyLoopOther includes memo/cache setup and body adoption. QueryUnsplit covers 127 bodies; only slot1024+(ordinal&127), generation1, samples query setup, certificates, scan residual and exact-candidate blocks. Candidate blocks include plane checks/proofs/nearest aggregation. Scan residual includes traversal, advancement and other query work; it is not pure broadphase. OuterResidualQpc retains outer-bracket work outside the root ledger. All refusal/exception paths dispose value scopes. Residual/balance failures fail diagnostic completeness.",
            overheadRule="One raw empty timestamp pair per reset outside measured brackets; StageEntries reports nesting overhead opportunities. No overhead subtraction or normal timing claim. Compare with a separately built ordinary control in a coordinated window before interpreting costs. Chunk process CPU and elapsed deltas flag possible descheduling but cannot attribute individual ticks or exclude competing processes.",
            skipRule="Gap/leaf/mask/hierarchy/triangle-bounds ordinals are capped to the remaining unchanged logical budget. Per-triangle plane rejects already consumed one ordinal. Leaf/hierarchy combined OR predicates are deliberately not split into plane versus bounds causes. Skip totals are not total TriangleTests or all physical geometry work.",
            cacheRule="CacheAttempts enters TryCoherentLeafRanges; fast hits are the actual identity/radius/speed/envelope hit branch. RefreshAttempts counts misses reaching collection admission, including low-budget rejection; RefreshSuccesses counts atomic cache publication; Fallbacks counts false returns. CoherentGateNotAttempted counts queries reaching the cache gate whose original eligibility predicate is false; earlier invalid/coverage/density returns are excluded.",
            fixtureSlotRule="Both fixed original fixtures use generation1 active slots1024..1151. Two scalar64-bit masks, ActualStepBodies==128, no duplicate/other/missing slots and actual SphereSweepCalls==published ExecutedSweeps are required per measured tick. This is diagnostic validation of this fixture, not a general Fleet authority.",
            boundedMemory="Two fixed10256-row arrays plus one caller-owned scalar counter per arm. Diagnostic retention/report I/O is outside production8MiB qualification. Each row is serialized only after actual owner cleanup to a fresh gzip JSON sidecar; failed/partial rows retain errors and raw counters.",
            deadline="180-second cooperative deadline across constructor/steps and reporting, parent must enforce220-second hard timeout including cleanup. No EventPipe, NoGC, forced collection or profiler. Partial/no-completion/timeout cannot pass.",
            finalHashRule="Existing FleetVerificationHash canonical exposed body values and published statistics, one final state only after the actual Advance brackets. Not a10000-prefix determinism claim or internal-cache/Core-state hash.",
            provenanceRule="Source-at-observation hashes and assembly SHA/informational versions are separate raw facts. Parent must bind their frozen snapshot; this collector does not infer a source/binary match from paths.",
            notCovered="No real WYU/frame/edit/installed qualification, protected CPU-frame timing, normal timing/heap, production8MiB or overall qualification. Runtime and qualification gates remain unchanged.",
            arms
        },Options);
        // Large rows and all evidence are flushed before the final cooperative-deadline verdict.
        writer.Flush();
        bool timedOut=deadline.IsCancellationRequested;
        bool complete=casesComplete && !timedOut;
        writer.WriteBoolean("timedOut",timedOut);
        writer.WriteString("status",complete?"PASSED_DIAGNOSTIC_ONLY":"BLOCKED_OR_CHANGES_REQUIRED");
        writer.WriteString("finishedUtc",DateTimeOffset.UtcNow);
        writer.WriteEndObject(); writer.Flush();
        Console.WriteLine(path);
        return complete && !deadline.IsCancellationRequested?0:2;
    }

    private static void Execute(WorkArm arm,CancellationToken token)
    {
        FleetHost? host=null;
        var counters=new VolumeCollisionWorkCounters();
        using var process=Process.GetCurrentProcess();
        try
        {
            token.ThrowIfCancellationRequested(); arm.ConstructorAttempted=true;
            host=new FleetHost(arm.Scenario); arm.HostConstructed=true;
            host.Fleet.CollisionWork=counters;
            arm.World=host.World.Publication.Committed.Read().Stamp.World; arm.InitialPublication=host.World.Publication.Committed.Read().Stamp;
            var initialRoot=(VolumeWorldRoot)host.World.Publication.Committed.Read().Root;
            arm.Terrain=initialRoot.Terrain; arm.CollisionIdentity=initialRoot.Generation.CollisionIdentity;
            arm.BootstrapTicks=host.BootstrapTicks; arm.QuietSleepersVerified=host.QuietSleepersVerified;
            arm.Geometry=host.GeometryEvidence; arm.Contact=host.ContactEvidence;
            FleetHost.Check(arm.World.Value!=0 && arm.CollisionIdentity!=Guid.Empty && arm.QuietSleepersVerified,"Actual original owner/terrain/bootstrap");
            arm.ChunkCpuBeforeTicks=process.TotalProcessorTime.Ticks;
            arm.ChunkQpcBefore=Stopwatch.GetTimestamp();
            for(int ordinal=0;ordinal<TotalTicks;ordinal++)
            {
                token.ThrowIfCancellationRequested();
                ref var row=ref arm.Rows[arm.AttemptedTicks++];
                row.Ordinal=ordinal; row.Warmup=ordinal<WarmupTicks; row.Input="ordinary-step";
                row.Before=host.World.Publication.Committed.Read().Stamp;
                ulong previousSequence=host.Fleet.Publication.Sequence;
                counters.Reset(ordinal); // Outside both the original Prepare and outer Advance brackets.
                long before=GC.GetAllocatedBytesForCurrentThread(); row.QpcBefore=Stopwatch.GetTimestamp();
                try
                {
                    using (counters.Enter(VolumeCollisionStage.Advance)) row.Statistics=host.Advance();
                    row.Completed=true; arm.CompletedTicks++;
                }
                finally
                {
                    row.QpcAfter=Stopwatch.GetTimestamp(); row.RawFullBytes=GC.GetAllocatedBytesForCurrentThread()-before;
                    row.CounterComplete=true; row.Work=counters.Values;
                    row.OuterResidualQpc=row.QpcAfter-row.QpcBefore-row.Work.Stages.RootQpc;
                }
                row.RawPrepareBytes=host.PrepareAllocatedBytes; row.RawPrepareNanoseconds=host.PrepareNanoseconds;
                row.Publication=host.Fleet.Publication.Stamp; row.After=host.World.Publication.Committed.Read().Stamp;
                row.PublicationSequence=host.Fleet.Publication.Sequence;
                row.SuccessfulActiveStateChanges=host.SuccessfulActiveStateChanges;
                row.SuccessfulActiveUnchanged=host.SuccessfulActiveUnchanged; row.NewActiveAdoptions=host.NewActiveAdoptions;
                var root=(VolumeWorldRoot)host.World.Publication.Committed.Read().Root;
                FleetHost.Check(row.Before.World==arm.World && row.Publication.World==arm.World && row.After.World==arm.World &&
                    row.Publication.Tick==row.Before.Tick && row.PublicationSequence==previousSequence+1 && row.After.Tick==row.Before.Tick+1 &&
                    root.Terrain==arm.Terrain && root.Generation.CollisionIdentity==arm.CollisionIdentity,"Actual owner and publication progression");
                var s=row.Statistics; var w=row.Work;
                row.StageLedgerValid=row.OuterResidualQpc>=0 && w.Stages.Balanced && w.Stages.RootScopes==1 && w.Stages.SampleBodyCalls==1 &&
                    w.Stages.SelectedSlot==1024+(ordinal&127);
                row.WorkloadValid=row.StageLedgerValid && s.Bodies==1152 && s.Active==128 && s.Sleeping==1024 && s.HeldBodies==0 && s.CachedHolds==0 &&
                    s.WakeDebt==0 && s.WakeRechecks==0 && s.ExecutedSweeps is >=128 and <=256 &&
                    s.Sweeps==s.ExecutedSweeps && w.ActualStepBodies==128 && w.OtherBodyCalls==0 && w.DuplicateBodyCalls==0 &&
                    w.ActiveSlotsLow==ulong.MaxValue && w.ActiveSlotsHigh==ulong.MaxValue &&
                    w.SphereSweepCalls==s.ExecutedSweeps && w.SweepEntries==w.SphereSweepCalls &&
                    w.CacheAttempts==w.CacheFastHits+w.CacheRefreshSuccesses+w.CacheFallbacks &&
                    (row.Warmup || row.SuccessfulActiveStateChanges==128 && row.SuccessfulActiveUnchanged==0 && row.NewActiveAdoptions==0);
                if(!row.WorkloadValid) { arm.WorkloadViolations++; arm.FirstViolationOrdinal??=ordinal; }
            }
            token.ThrowIfCancellationRequested();
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            FleetVerificationHash.Begin(hash); FleetVerificationHash.AppendTick(hash,MeasuredTicks-1,host.Fleet.Statistics,host.Snapshot);
            arm.FinalExposedStateHash=Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch(Exception failure) { arm.Failure=failure.ToString(); }
        finally
        {
            if(arm.ChunkQpcBefore!=0)
            {
                arm.ChunkQpcAfter=Stopwatch.GetTimestamp();
                try { arm.ChunkCpuAfterTicks=process.TotalProcessorTime.Ticks; }
                catch(Exception observation) { arm.CpuObservationFailure=observation.ToString(); }
            }
            if(host is not null)
            {
                host.Fleet.CollisionWork=null;
                try { host.Dispose(); arm.CoreRuntimeReleased=true; }
                catch(Exception failure) { arm.ReleaseFailure=failure.ToString(); }
                try
                {
                    var final=host.Terrain.Statistics; arm.FinalTerrain=TerrainRelease.From(final);
                    arm.TerrainReleased=final.Stopped && final.Generations==0 && final.Readers==0 && final.Used==default;
                }
                catch(Exception failure) { arm.ReleaseFailure=(arm.ReleaseFailure is null?"":arm.ReleaseFailure+"\n")+failure; }
                arm.OwnerReleased=arm.CoreRuntimeReleased && arm.TerrainReleased && arm.ReleaseFailure is null;
            }
        }
    }

    private static void PreserveRows(WorkArm arm)
    {
        try
        {
            using(var file=new FileStream(arm.RowPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var gzip=new GZipStream(file,CompressionLevel.Fastest))
                JsonSerializer.Serialize(gzip,new ArraySegment<WorkRow>(arm.Rows,0,arm.AttemptedTicks),Options);
            arm.RowArtifact=new(Path.GetFileName(arm.RowPath),new FileInfo(arm.RowPath).Length,Hash(arm.RowPath),arm.AttemptedTicks);
        }
        catch(Exception failure) { arm.ArtifactFailure=failure.ToString(); }
    }
    private static string SourcePath([CallerFilePath] string path="") => path;
    private static void RequireFresh(string path) { if(File.Exists(path)||Directory.Exists(path)) throw new IOException("Fresh output required: "+path); }
    private static string Hash(string path) { using var file=File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(file)); }
    private readonly record struct Artifact(string File,long Bytes,string Sha256,int Rows);
    private struct WorkRow
    {
        public int Ordinal; public bool Warmup,Completed,CounterComplete,WorkloadValid,StageLedgerValid;
        public string? Input;
        public long QpcBefore,QpcAfter,RawFullBytes,OuterResidualQpc;
        public long? RawPrepareBytes; public double? RawPrepareNanoseconds;
        public BarrierStamp Before,Publication,After; public ulong PublicationSequence;
        public LooseBodyFleetStatistics Statistics;
        public VolumeCollisionWorkSnapshot Work;
        public int SuccessfulActiveStateChanges,SuccessfulActiveUnchanged,NewActiveAdoptions;
    }
    private sealed class WorkArm(string scenario,string rowPath)
    {
        internal readonly WorkRow[] Rows=new WorkRow[TotalTicks];
        internal string RowPath { get; }=rowPath;
        public string Scenario { get; }=scenario;
        public bool ConstructorAttempted,HostConstructed,QuietSleepersVerified,CoreRuntimeReleased,TerrainReleased,OwnerReleased;
        public int BootstrapTicks,AttemptedTicks,CompletedTicks,WorkloadViolations;
        public long ChunkQpcBefore,ChunkQpcAfter,ChunkCpuBeforeTicks,ChunkCpuAfterTicks;
        public int? FirstViolationOrdinal;
        public WorldId World; public BarrierStamp InitialPublication;
        public VolumePublicationInfo Terrain; public Guid CollisionIdentity;
        public object? Geometry,Contact;
        public string? Failure,ReleaseFailure,ArtifactFailure,FinalExposedStateHash,CpuObservationFailure;
        public Artifact? RowArtifact; public TerrainRelease? FinalTerrain;
        public bool Complete=>HostConstructed && QuietSleepersVerified && CompletedTicks==TotalTicks && WorkloadViolations==0 &&
            CpuObservationFailure is null && FinalExposedStateHash is not null && OwnerReleased && RowArtifact is not null && Failure is null && ArtifactFailure is null;
    }
    private readonly record struct TerrainRelease(int Generations,int Readers,bool Stopped,long CpuBytes,long NativeBytes,long UploadBytes,
        long RetirementBytes,int DensityJobs,int MeshJobs,int QueueSlots,int LeaseSlots,int RetirementSlots)
    {
        internal static TerrainRelease From(VolumeStreamingStatistics s)=>new(s.Generations,s.Readers,s.Stopped,s.Used.CpuBytes,s.Used.NativeBytes,
            s.Used.UploadBytes,s.Used.RetirementBytes,s.Used.DensityJobs,s.Used.MeshJobs,s.Used.QueueSlots,s.Used.LeaseSlots,s.Used.RetirementSlots);
    }
}
#endif

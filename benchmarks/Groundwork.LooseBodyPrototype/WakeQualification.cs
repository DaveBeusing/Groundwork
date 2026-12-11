using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// A focused portable diagnostic. Exit0 means this focused matrix completed, never full WP18 approval.
internal static class WakeQualification
{
    private static readonly JsonSerializerOptions ReportOptions = new() { WriteIndented=true, IncludeFields=true };
    internal static int Run(string output)
    {
        string path=Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if(File.Exists(path) || Directory.Exists(path)) throw new IOException("Fresh wake diagnostic output required");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var full=new WakeCaseReport { Role="full128+896",TotalBodies=1024,DistantBodies=896 };
        var control=new WakeCaseReport { Role="affected-only query-count control, run AFTER full case",TotalBodies=128,DistantBodies=0 };
        string queryAttribution="BLOCKED";
        string? pairFailure=null;
        Execute(includeDistant:true,full,deadline.Token);
        if(full.FunctionalCaseStatus=="PASSED" && full.OwnerReleaseVerified)
        {
            // Deliberately second: this reference cannot prewarm the full case's first edited Prepare.
            Execute(includeDistant:false,control,deadline.Token);
            if(control.FunctionalCaseStatus=="PASSED" && control.OwnerReleaseVerified)
            {
                try
                {
                    CompareAffectedOnly(full,control);
                    queryAttribution="PASSED";
                }
                catch(Exception error) { pairFailure=error.ToString(); }
            }
        }
        bool rawZero=full.OriginalPrepareCounterStatus=="PASSED" && control.OriginalPrepareCounterStatus=="PASSED";
        bool timedOut=deadline.IsCancellationRequested;
        bool focusedComplete=!timedOut && queryAttribution=="PASSED" && rawZero && full.OwnerReleaseVerified && control.OwnerReleaseVerified;
        var report=new
        {
            schema="wp18-published-edit-wake-v1",diagnosticOnly=true,
#if WP18_COLLISION_WORK_DIAGNOSTIC
            allocationPhaseMarker="WP18_COLLISION_WORK_DIAGNOSTIC/raw-cumulative-first-wake-v1",
            normalTimingAndHeapQualification="NOT QUALIFIED: compile-only phase instrumentation; original raw counters and failures remain authoritative",
            allocationPhaseRule="Raw cumulative calling-thread allocation scalars only. Presence bit i follows PrepareEntry/BeforeMeshCopy/AfterMeshCopy/BeforeMetadataComparisons/AfterFirstContains/AfterSecondContains/AfterTouchWork/AfterTerrainStage/AfterStepBodies/AfterProposalIndex/PrepareReturn. Missing bits denote early-return phases. Completion flags require actual original end-counter reads; incomplete endpoints remain absent. Attempted ticks include a partial throwing Advance independently of CompletedTicks. No subtraction from original counters. Four preallocated value rows per arm; serialized after measurement.",
#endif
            focusedDiagnosticStatus=focusedComplete?"PASSED":"BLOCKED_OR_CHANGES_REQUIRED",
            fullWp18Qualification="BLOCKED_INCOMPLETE_WP18_MATRIX",
            utc=DateTimeOffset.UtcNow,
            environment=new
            {
                runtime=RuntimeInformation.FrameworkDescription,architecture=RuntimeInformation.ProcessArchitecture.ToString(),
                os=RuntimeInformation.OSDescription,stopwatchFrequency=Stopwatch.Frequency,
                binarySha256=Hash(Assembly.GetExecutingAssembly().Location),
                voxelsBinarySha256=Hash(typeof(LooseBodyFleet).Assembly.Location),
                queryLimits=VolumeQueryLimits.Default
            },
            fixture="Separate Q8 two-face world (v2); baseline plane/slope fixture unchanged; independent spheres, no body/body contacts",
            sourceIdentity=new { density="256*(z+abs(x+y)-48)",parameterEncoding="UTF-8 without BOM; exact canonicalParameters text",canonicalParameters=FleetHost.WakeParameters,parameterSha256=FleetHost.WakeParameterSha256 },
            timedOut,
            full,affectedOnlyControl=control,
            unaffectedQueryAttribution=queryAttribution,pairFailure,
            unaffectedQueryMethod="Same affected IDs/states/terrain geometry plus equal logical/executed sweep, held and wake-recheck counters against the affected-only arm. All896 distant states/debt remain bit-exact and asleep. This is a differential/source-loop attribution, not a new per-body hardware counter.",
            originalPrepareCounterStatus=rawZero?"PASSED":"BLOCKED_OR_CHANGES_REQUIRED",
            originalCounterRule="Every original Advance ReadPhysicsTick/Prepare counter is retained. Nonzero/negative rows are not subtracted, filtered, or relabelled; any nonzero keeps this focused diagnostic nonpassing.",
            noAdditionalTerrainRequests="Accepted selection/request identities, journal sequence/admissions and source density/material counters are retained per arm. Exactly one planned initial Movement plus one planned FirstEdit; no admissions or sampling during the four physics steps. Source-call counts alone are not asserted to be brick-request counts.",
            wakeTimingLimitNanoseconds=2_000_000,
            timingQualification="NOT APPLICABLE: four wake ticks per arm are focused observations, not the required five>=10000-tick qualified timing campaign; full-step/Prepare times remain raw diagnostic values.",
            memoryQualification="BLOCKED: fixed observation and Core publication backing are declared, but this diagnostic does not establish the complete incremental feature-data peak.",
            limitations="Portable correctness only. No native renderer readiness, package, installed WYU, integrated playback/frame, Runtime #226/#214 or default-activation qualification. Deadline is cooperative; use a parent-owned hard process timeout. Invalid coverage, unexpected changed-region footprints, stale edits, admission/journal gaps or failed adoption remain failed evidence. No manual sleep certification or wake injection."
        };
        using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            JsonSerializer.Serialize(file,report,ReportOptions);
        Console.WriteLine(path);
        return focusedComplete?0:2;
    }

    private static string Hash(string path)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Execute(bool includeDistant,WakeCaseReport report,CancellationToken token)
    {
        FleetHost? host=null;
        try
        {
            host=new FleetHost(new FleetHost.WakeFixtureTag(includeDistant),token);
            host.MeasureWakeQualification(report,token);
        }
        catch(Exception error)
        {
            report.FunctionalCaseStatus="BLOCKED_OR_CHANGES_REQUIRED";
            report.Failure=error.ToString();
        }
        finally
        {
            if(host is not null)
            {
                try { host.ReleaseWakeQualification(report); }
                catch(Exception error)
                {
                    report.OwnerReleaseVerified=false;
                    report.ReleaseFailure=error.ToString();
                }
            }
        }
    }

    private static void CompareAffectedOnly(WakeCaseReport full,WakeCaseReport control)
    {
        FleetHost.Check(full.CompletedTicks==4 && control.CompletedTicks==4,"Both wake arms must actually complete four ticks");
        FleetHost.Check(full.InitialAffected.Length==128 && control.InitialAffected.Length==128,"Wake initial affected state count");
        for(int i=0;i<128;i++)
            FleetHost.Check(FleetHost.WakeSameSnapshotBits(full.InitialAffected[i],control.InitialAffected[i]),
                "Affected-only arm did not begin with the exact same actual affected state");
        FleetHost.Check(full.BeforeRegions.Length==8 && full.AfterRegions.Length==8 && control.BeforeRegions.Length==8 && control.AfterRegions.Length==8,
            "Wake paired geometry metadata count");
        for(int i=0;i<8;i++)
        {
            FleetHost.Check(full.BeforeRegions[i]==control.BeforeRegions[i] && full.AfterRegions[i]==control.AfterRegions[i],
                "Affected-only arm used different actual geometry");
        }
        for(int tick=0;tick<4;tick++)
        {
            var actual=full.Rows[tick].Statistics; var reference=control.Rows[tick].Statistics;
            FleetHost.Check(actual.Sweeps==reference.Sweeps && actual.ExecutedSweeps==reference.ExecutedSweeps &&
                actual.CachedHolds==reference.CachedHolds && actual.WakeRechecks==reference.WakeRechecks &&
                actual.HeldBodies==reference.HeldBodies,"Distant population added queries/rechecks/holds");
            for(int i=0;i<128;i++)
                FleetHost.Check(FleetHost.WakeSameSnapshotBits(full.AffectedAfterEachTick[tick*128+i],control.AffectedAfterEachTick[tick*128+i]),
                    "Distant population changed actual affected state sequence");
        }
    }
}

internal readonly record struct WakeTickObservation(int Tick,BarrierStamp Attempt,BarrierStamp Commit,
    VolumePublicationInfo Terrain,LooseBodyFleetStatistics Statistics,int NewlyActiveAffected,int CumulativeActiveAffected,
    int DistantUnchanged,long RawPrepareAllocatedBytes,double OriginalReadPrepareNanoseconds,double FullAdvanceNanoseconds,
    long RawCallingThreadAllocatedBytes,long SourceDensityCalls,long SourceMaterialCalls,int AdmittedGenerations);

internal sealed class WakeCaseReport
{
    public string Role { get; set; }="";
    public string FunctionalCaseStatus { get; set; }="BLOCKED";
    public string OriginalPrepareCounterStatus { get; set; }="BLOCKED";
    public string? Failure { get; set; }
    public string? ReleaseFailure { get; set; }
    public bool OwnerReleaseVerified { get; set; }
    public bool QuietBaselineVerified { get; set; }
    public int TotalBodies { get; set; }
    public int DistantBodies { get; set; }
    public int BootstrapTicks { get; set; }
    public string PublicationProfile { get; set; }="";
    public long CorePublicationBackingBytes { get; set; }
    public int CompletedTicks { get; set; }
    public long ObservationBackingBytes { get; set; }
    public ulong InitialGeneration { get; set; }
    public ulong EditGeneration { get; set; }
    public int InitialRequests { get; set; }
    public int EditRequests { get; set; }
    public VolumeBrushIntent Brush { get; set; }
    public BarrierStamp EditCommit { get; set; }
#if WP18_COLLISION_WORK_DIAGNOSTIC
    public LooseBodyWakeAllocationSnapshot[] AllocationPhaseRows { get; set; }=[];
    public int AllocationPhaseAttemptedTicks { get; set; }
#endif
    public WakeTickObservation[] Rows { get; set; }=[];
    public LooseBodySnapshot[] InitialAffected { get; set; }=[];
    public LooseBodySnapshot[] AffectedAfterEachTick { get; set; }=[];
    public VolumeMeshRequest[] Requests { get; set; }=[];
    public VolumePhysicsMeshRegion[] BeforeRegions { get; set; }=[];
    public VolumePhysicsMeshRegion[] AfterRegions { get; set; }=[];
    public int[] ChangedRegionIndices { get; set; }=[];
    public int ActualAffectedFootprints { get; set; }
    public int ActualDistantFootprints { get; set; }
    public long SourceDensityCallsBeforePhysics { get; set; }
    public long SourceMaterialCallsBeforePhysics { get; set; }
    public long SourceDensityCallsAfterPhysics { get; set; }
    public long SourceMaterialCallsAfterPhysics { get; set; }
    public long SourceDensityCallsDuringPhysics { get; set; }
    public long SourceMaterialCallsDuringPhysics { get; set; }
    public int AdmittedGenerations { get; set; }
    public ulong[] AdmittedIds { get; set; }=[];
    public long[] EventCounts { get; set; }=[];
    public bool EventSequenceComplete { get; set; }
    public long OriginalPrepareBytes { get; set; }
    public int NonzeroPrepareRows=>Rows.Take(CompletedTicks).Count(r=>r.RawPrepareAllocatedBytes!=0);
    public int PositivePrepareRows=>Rows.Take(CompletedTicks).Count(r=>r.RawPrepareAllocatedBytes>0);
    public int NegativePrepareRows=>Rows.Take(CompletedTicks).Count(r=>r.RawPrepareAllocatedBytes<0);
    public double? MaximumObservedFullAdvanceNanoseconds=>CompletedTicks==0?null:Rows.Take(CompletedTicks).Max(r=>r.FullAdvanceNanoseconds);
}

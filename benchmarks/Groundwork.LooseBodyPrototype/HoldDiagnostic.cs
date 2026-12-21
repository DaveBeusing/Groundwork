using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal sealed partial class FleetHost
{
    private static readonly JsonSerializerOptions HoldReportOptions = new()
    { WriteIndented=true, IncludeFields=true, NumberHandling=JsonNumberHandling.AllowNamedFloatingPointLiterals };

    internal static void RunHoldDiagnostic(string output) => Environment.ExitCode = CaptureHoldDiagnostic(output, 1024);
    internal static int RunHoldDiagnosticLong(string output) => CaptureHoldDiagnostic(output, 10_000);
    internal static int RunReferenceMeshHoldProof(string output) => CaptureHoldDiagnostic(output, 128, referenceMesh: true);
    internal static int RunReferenceExactSecondProof(string output)
    {
        var invalid = default(VolumePhysicsRead).SweepImpactDiagnostic(default, default, VolumeQueryLimits.Default,
            0, out bool uncertain);
        Check(uncertain && invalid.Status == VolumeQueryStatus.Invalid, "Missing borrowed generation must fail closed");
        return CaptureHoldDiagnostic(output, 128, referenceMesh: true, compareExactSecond: true);
    }

    private struct HoldDiagnosticRow
    {
        public int Observation;
        public bool Completed, FrozenAfter;
        public BarrierStamp Attempt, Publication;
        public LooseBodyFleetStatistics Statistics;
        public long QpcBefore, QpcAfter, RawAdvanceCallingThreadBytes;
        public long? OriginalPrepareBytes;
        public double AdvanceNanoseconds;
        public double? OriginalPrepareNanoseconds;
    }

    private static int CaptureHoldDiagnostic(string output, int maximumTicks, bool referenceMesh = false,
        bool compareExactSecond = false)
    {
        string path=Path.GetFullPath(output);
        if(File.Exists(path) || Directory.Exists(path)) throw new IOException("Fresh hold diagnostic output required");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        // All modes use the same all-body collector/replays. Backing is allocated outside borrowed reads.
        var trace=new LooseBodyHoldTrace { CompareExactSecond=compareExactSecond };
        var rows=new HoldDiagnosticRow[maximumTicks];
        FleetHost? host=null;
        int attempted=0, advanced=0;
        bool released=false;
        VolumeStreamingStatistics? finalTerrain=null;
        object? geometry=null;
        string? failure=null, releaseFailure=null;
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            host=new FleetHost("mixed-lod-slope-wall", referenceMesh: referenceMesh);
            geometry=host.GeometryEvidence;
            Check(host.Fleet.HoldTrace is null && trace.TargetSlot==-1,"Exclusive original all-body hold capture");
            host.Fleet.HoldTrace=trace;
            while(advanced<maximumTicks && !trace.Frozen)
            {
                deadline.Token.ThrowIfCancellationRequested();
                ref var row=ref rows[attempted++];
                row.Observation=attempted; row.Attempt=host.World.Publication.Committed.Read().Stamp;
                trace.Tick=host.tick;
                long allocated=GC.GetAllocatedBytesForCurrentThread(); row.QpcBefore=Stopwatch.GetTimestamp();
                try
                {
                    row.Statistics=host.Advance();
                    row.OriginalPrepareBytes=host.PrepareAllocatedBytes; row.OriginalPrepareNanoseconds=host.PrepareNanoseconds;
                    row.Publication=host.Fleet.Publication.Stamp; row.Completed=true; advanced++;
                }
                finally
                {
                    row.QpcAfter=Stopwatch.GetTimestamp();
                    row.RawAdvanceCallingThreadBytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
                    row.AdvanceNanoseconds=Stopwatch.GetElapsedTime(row.QpcBefore,row.QpcAfter).TotalNanoseconds;
                    row.FrozenAfter=trace.Frozen;
                }
            }
        }
        catch(Exception error) { failure=error.ToString(); }
        finally
        {
            if(host is not null)
            {
                host.Fleet.HoldTrace=null;
                try
                {
                    host.Dispose(); // The existing Dispose requires actual Core/runtime Released settlement.
                    finalTerrain=host.Terrain.Statistics;
                    released=finalTerrain.Value.Stopped && finalTerrain.Value.Generations==0 &&
                        finalTerrain.Value.Readers==0 && finalTerrain.Value.Used==default;
                }
                catch(Exception error) { releaseFailure=error.ToString(); }
            }
        }
        bool timedOut=deadline.IsCancellationRequested;
        bool found=trace.Frozen && trace.Result.Status is VolumeQueryStatus.InitialOverlap or
            VolumeQueryStatus.CoverageUnavailable or VolumeQueryStatus.BudgetExceeded or VolumeQueryStatus.Invalid;
        bool acceleratedEqual=found && SameHoldReplay(trace,trace.AcceleratedReplay);
        bool exhaustiveEqual=found && SameHoldReplay(trace,trace.ExhaustiveReplay);
        bool exactComparisonValid = !compareExactSecond || trace.ExactSecondComparison is { } comparison &&
            trace.SweepCount == 2 && comparison.Body == trace.Sweeps[1].Body &&
            comparison.Displacement == trace.Sweeps[1].Displacement && comparison.Limits == trace.Limits &&
            comparison.Margin == 0 && comparison.Stamp == trace.Stamp && comparison.Terrain == trace.Terrain &&
            comparison.CollisionIdentity == trace.CollisionIdentity && comparison.Result.Terrain == trace.Terrain &&
            comparison.Result.TriangleTests >= 0 && comparison.Result.TriangleTests <= trace.Limits.TriangleTests;
        bool complete=found && acceleratedEqual && exhaustiveEqual && !trace.Overflow &&
            trace.AcceleratedReplay is { Overflow:false } && trace.ExhaustiveReplay is { Overflow:false } &&
            advanced>0 && rows[advanced-1].Completed && rows[advanced-1].FrozenAfter &&
            trace.Stamp==rows[advanced-1].Attempt && released && failure is null && releaseFailure is null && !timedOut &&
            exactComparisonValid;
        bool certainClear = trace.ExactSecondComparison is { Uncertain: false, Result.Status: VolumeQueryStatus.Clear };
        var report=new
        {
            schema="wp18-first-executed-hold-v2", diagnosticOnly=true, referenceMesh,
            diagnosticCaptureStatus=complete?"PASSED":"UNAVAILABLE_OR_BLOCKED",
            scenario="mixed-lod-slope-wall", maximumTicks, attemptedTicks=attempted, advancedTicks=advanced,
            cooperativeDeadlineSeconds=80, parentHardTimeoutSecondsRequired=100, timedOut, failure, releaseFailure,
            found, actualCacheMiss=found, allBodySelection=trace.TargetSlot==-1,
            original=trace.Frozen?ExportHoldTrace(trace):null,
            acceleratedReplay=trace.Frozen && trace.AcceleratedReplay is { } accelerated?ExportHoldTrace(accelerated):null,
            exhaustiveReplay=trace.Frozen && trace.ExhaustiveReplay is { } exhaustive?ExportHoldTrace(exhaustive):null,
            acceleratedEqual, exhaustiveEqual, geometry,
            exactSecondComparison = compareExactSecond ? trace.ExactSecondComparison : null,
            exactSecondComparisonValid = exactComparisonValid,
            exactSecondComparisonDecision = !compareExactSecond ? "NOT_REQUESTED" :
                !complete ? "UNAVAILABLE_OR_BLOCKED" : certainClear ? "FEASIBILITY_ONLY_NOT_ADOPTION" : "NO_GO_NO_RECOVERY_EXPERIMENT",
            exactSecondComparisonScope = "One additional diagnostic query on the captured second-sweep input, same borrowed generation, explicit margin zero. Original and replay records remain unchanged. This overhead is not a two-query product step or timing/allocation qualification. Only certain Clear permits considering a separately reviewed hypothesis; all other outcomes stop recovery investigation.",
            chronologicalRows=new ArraySegment<HoldDiagnosticRow>(rows,0,attempted), ownerReleaseVerified=released,
            finalTerrain=finalTerrain is { } final?new
            {
                final.Generations, final.Readers, final.MovementHeld, final.Stopped,
                used=new { final.Used.CpuBytes,final.Used.NativeBytes,final.Used.UploadBytes,final.Used.RetirementBytes,
                    final.Used.DensityJobs,final.Used.MeshJobs,final.Used.QueueSlots,final.Used.LeaseSlots,final.Used.RetirementSlots }
            }:null,
            replayComparisonRule="Actual original/accelerated/exhaustive traces remain unmodified. Result and input states/settings compare by scalar bits; body/collision/stamp/terrain/limits identities and tick must match. Trace execution counts and iterations remain separately visible rather than normalized.",
            limitations="Diagnostic capture only, no timing/allocation or WP18 qualification. All modes reuse the original all-body capture and replays within the same borrowed read, with unchanged physics and query limits. Reference mesh is an explicitly separate 32/32 fixture recorded in geometry, not an archived legacy comparator. Memoized holds never freeze capture. Missing hold, timeout, exception, overflow, replay mismatch or unverified cleanup cannot pass. All attempted tick rows and raw deltas remain retained; diagnostic capture/replay overhead is included. Constructor failure before host assignment cannot claim owner release. The80s cooperative limit includes cleanup; synchronous construction/Advance/reporting still require a parent-owned100s hard timeout and full cleanup reserve. A killed or partial report is not a pass. Existing reports are never overwritten."
        };
        JsonSerializer.Serialize(file,report,HoldReportOptions);
        Console.WriteLine(path);
        return complete?0:2;
    }

    private static bool SameHoldReplay(LooseBodyHoldTrace original,LooseBodyHoldTrace? replay)
    {
        if(replay is null) return false;
        var originalKey=new LooseBodyFailedStepKey(original.CollisionIdentity,original.Body,original.Input,original.Settings,original.Limits);
        var replayKey=new LooseBodyFailedStepKey(replay.CollisionIdentity,replay.Body,replay.Input,replay.Settings,replay.Limits);
        return originalKey.Matches(replayKey) && original.Tick==replay.Tick && original.Stamp==replay.Stamp &&
            original.Terrain==replay.Terrain && BitConverter.DoubleToInt64Bits(original.CellSizeMeters)==BitConverter.DoubleToInt64Bits(replay.CellSizeMeters) &&
            original.Result.Status==replay.Result.Status && original.Result.Sweeps==replay.Result.Sweeps &&
            LooseBodyFailedStepKey.SameState(original.Result.State,replay.Result.State);
    }

    private static object ExportHoldTrace(LooseBodyHoldTrace t) => new
    {
        t.Tick,t.Body,t.CollisionIdentity,t.Stamp,t.Terrain,t.Input,t.Settings,t.Limits,t.Result,
        t.CellSizeMeters,skinLatticeUnits=1e-4,
        inputBits=new
        {
            position=Bits(t.Input.Position),velocity=Bits(t.Input.Velocity),angularVelocity=Bits(t.Input.AngularVelocity),
            settings=new[] { BitConverter.DoubleToInt64Bits(t.Settings.Radius),BitConverter.DoubleToInt64Bits(t.Settings.Friction),BitConverter.DoubleToInt64Bits(t.Settings.Restitution) },
            orientation=new[] { BitConverter.SingleToInt32Bits(t.Input.Orientation.X),BitConverter.SingleToInt32Bits(t.Input.Orientation.Y),
                BitConverter.SingleToInt32Bits(t.Input.Orientation.Z),BitConverter.SingleToInt32Bits(t.Input.Orientation.W) }
        },
        t.Overflow,separatedRejections=t.SeparatedRejections.AsSpan(0,t.SweepCount).ToArray(),sweeps=t.Sweeps.AsSpan(0,t.SweepCount).ToArray(),iterations=t.Iterations.AsSpan(0,t.IterationCount).ToArray()
    };
    private static long[] Bits(PlanetVector v) => [BitConverter.DoubleToInt64Bits(v.X),BitConverter.DoubleToInt64Bits(v.Y),BitConverter.DoubleToInt64Bits(v.Z)];
}

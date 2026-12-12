using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal static class IncompleteContactDiagnostic
{
    internal static int Run(string output) => FleetHost.RunIncompleteContactDiagnostic(output);
}

internal sealed partial class FleetHost
{
    private const int IncompleteMaximumTicks = 10_000;
    private const double IncompleteEnergyGainTrigger = 1e-6;
    private readonly record struct IncompleteContactTrigger(int Observation, LooseBodyId Body,
        BarrierStamp Attempt, BarrierStamp FleetPublication, BarrierStamp PostStepBegin,
        LooseBodySnapshot Before, LooseBodySnapshot After, double EnergyBefore, double EnergyAfter, double EnergyGain);
    private struct IncompleteContactRow
    {
        public int Observation, EligibleBodies, MatchingBodies;
        public bool Completed;
        public BarrierStamp Attempt, Publication;
        public LooseBodyFleetStatistics Statistics;
        public long QpcBefore, QpcAfter, RawAdvanceCallingThreadBytes;
        public long? OriginalPrepareBytes;
        public double AdvanceNanoseconds;
        public double? OriginalPrepareNanoseconds;
    }

    internal static int RunIncompleteContactDiagnostic(string output)
    {
        string path = Path.GetFullPath(output);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Fresh incomplete-contact output required");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        // All diagnostic backing is created outside borrowed reads. No per-tick snapshot allocation.
        var beforeBySlot = new LooseBodySnapshot[LooseBodyFleet.Capacity];
        var rows = new IncompleteContactRow[IncompleteMaximumTicks];
        var trace = new LooseBodyHoldTrace();
        FleetHost? host = null;
        IncompleteContactTrigger? trigger = null;
        int attempted = 0, completed = 0;
        bool nextAttempted = false, nextCompleted = false, captureMatched = false, released = false;
        BarrierStamp? nextAttempt = null, nextPublication = null;
        long? nextAdvanceBytes = null, nextPrepareBytes = null;
        double? nextAdvanceNanoseconds = null, nextPrepareNanoseconds = null;
        VolumeStreamingStatistics? finalTerrain = null;
        string? failure = null, releaseFailure = null, unavailable = null;
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            host = new FleetHost("mixed-lod-slope-wall");
            for (int observation = 0; observation < IncompleteMaximumTicks; observation++)
            {
                deadline.Token.ThrowIfCancellationRequested();
                Array.Clear(beforeBySlot);
                foreach (var body in host.Snapshot)
                    if (body.Id.Generation != 0)
                    {
                        Check((uint)body.Id.Slot < LooseBodyFleet.Capacity, "Incomplete-contact before snapshot slot");
                        beforeBySlot[body.Id.Slot] = body;
                    }
                ref var row = ref rows[attempted++];
                row.Observation = observation + 1;
                row.Attempt = host.World.Publication.Committed.Read().Stamp;
                long allocated = GC.GetAllocatedBytesForCurrentThread(); row.QpcBefore = Stopwatch.GetTimestamp();
                try
                {
                    row.Statistics = host.Advance();
                    row.OriginalPrepareBytes = host.PrepareAllocatedBytes; row.OriginalPrepareNanoseconds = host.PrepareNanoseconds;
                }
                finally
                {
                    row.QpcAfter = Stopwatch.GetTimestamp();
                    row.RawAdvanceCallingThreadBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    row.AdvanceNanoseconds = Stopwatch.GetElapsedTime(row.QpcBefore, row.QpcAfter).TotalNanoseconds;
                }
                row.Publication = host.Fleet.Publication.Stamp; row.Completed = true; completed++;
                foreach (var body in host.Snapshot)
                {
                    if (body.Id.Generation == 0 || body.State.Sleeping ||
                        body.LastStatus is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) continue;
                    var previous = beforeBySlot[body.Id.Slot];
                    if (previous.Id != body.Id || previous.State.Sleeping ||
                        previous.LastStatus is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) continue;
                    row.EligibleBodies++;
                    if (body.LastStatus != VolumeQueryStatus.Contact || !IncompleteSamePosition(previous.State.Position, body.State.Position)) continue;
                    double beforeEnergy = IncompleteSpecificEnergy(previous.State.Velocity);
                    double afterEnergy = IncompleteSpecificEnergy(body.State.Velocity);
                    Check(double.IsFinite(beforeEnergy) && double.IsFinite(afterEnergy), "Incomplete-contact energy must be finite");
                    double gain = afterEnergy - beforeEnergy;
                    if (!(gain > IncompleteEnergyGainTrigger)) continue;
                    row.MatchingBodies++;
                    // Earliest actual completed tick, then the first actual snapshot order.
                    trigger ??= new(observation + 1, body.Id, row.Attempt, row.Publication,
                        host.World.Publication.Committed.Read().Stamp, previous, body, beforeEnergy, afterEnergy, gain);
                }
                if (trigger is not null) break;
            }
            if (trigger is not { } found) unavailable = "No qualifying committed Contact step found within10000 ordinary ticks";
            else if (deadline.IsCancellationRequested) unavailable = "Trigger retained, but cooperative deadline elapsed before the next ordinary step";
            else
            {
                var nextStamp = host.World.Publication.Committed.Read().Stamp; nextAttempt = nextStamp;
                Check(nextStamp == found.PostStepBegin, "Next trace starts at the actual BeginTick after the trigger publication");
                trace.TargetSlot = found.Body.Slot; trace.Tick = host.tick;
                Check(host.Fleet.HoldTrace is null, "Incomplete-contact diagnostic exclusively owns its trace hook");
                host.Fleet.HoldTrace = trace; nextAttempted = true;
                long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
                try
                {
                    host.Advance(); nextCompleted = true;
                    nextPrepareBytes = host.PrepareAllocatedBytes; nextPrepareNanoseconds = host.PrepareNanoseconds;
                }
                finally
                {
                    nextAdvanceBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    nextAdvanceNanoseconds = Stopwatch.GetElapsedTime(start).TotalNanoseconds;
                    host.Fleet.HoldTrace = null;
                }
                nextPublication = host.Fleet.Publication.Stamp;
                Check(trace.Body == found.Body && trace.Stamp == nextStamp && trace.SweepCount > 0,
                    "Next-step trace must contain actual matching body/stamp and a nonempty sweep capture");
                Check(LooseBodyFailedStepKey.SameState(trace.Input, found.After.State) && trace.Settings == found.After.Settings,
                    "Next-step trace input must be the actual committed state after the trigger, not its preceding input");
                captureMatched = true;
            }
        }
        catch (Exception error) { failure = error.ToString(); }
        finally
        {
            if (host is not null)
            {
                host.Fleet.HoldTrace = null;
                try
                {
                    host.Dispose(); finalTerrain = host.Terrain.Statistics;
                    released = finalTerrain.Value.Generations == 0 && finalTerrain.Value.Readers == 0 && finalTerrain.Value.Used.CpuBytes == 0;
                }
                catch (Exception error) { releaseFailure = error.ToString(); }
            }
        }
        bool timedOut = deadline.IsCancellationRequested;
        bool complete = trigger is not null && nextCompleted && captureMatched && !trace.Overflow && released &&
            failure is null && releaseFailure is null && !timedOut;
        static string Hash(string file) { using var stream = File.OpenRead(file); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
        var report = new
        {
            schema = "wp18-first-incomplete-contact-candidate-v1", diagnosticOnly = true,
            diagnosticCaptureStatus = complete ? "PASSED" : "UNAVAILABLE_OR_BLOCKED", maximumTicks = IncompleteMaximumTicks,
            attemptedTicks = attempted, completedTicks = completed, timedOut, failure, unavailable, releaseFailure,
            triggerRule = "Earliest completed ordinary tick, first matching snapshot-order active stable ID. Both previous/current states must be active and have successful Clear/Contact status; the current result must be Contact, all three position components must have identical binary64 bits, and translational specific kinetic energy gain must exceed1e-6J/kg. Additions/new generations, sleepers and held/failed statuses cannot trigger.",
            energyDefinition = "Translational specific kinetic energy =0.5*(vx*vx+vy*vy+vz*vz), in J/kg. Threshold is solely a diagnostic trigger, not a product acceptance gate. Full angular/orientation/state/settings remain in the trigger and next-step trace.",
            triggerEnergyGainThreshold = IncompleteEnergyGainTrigger,
            environment = new
            {
                utc = DateTimeOffset.UtcNow, runtime = RuntimeInformation.FrameworkDescription,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(), os = RuntimeInformation.OSDescription,
                stopwatchFrequency = Stopwatch.Frequency, binarySha256 = Hash(Assembly.GetExecutingAssembly().Location),
                voxelsBinarySha256 = Hash(typeof(LooseBodyFleet).Assembly.Location), queryLimits = VolumeQueryLimits.Default,
            },
            scenario = "mixed-lod-slope-wall", startingPoint = "Immediately after the unchanged existing FleetHost constructor; no additional warmup or input changes",
            trigger,
            nextStep = new
            {
                scope = "One NEXT ordinary Advance after the detected trigger; never a trace of the trigger step itself",
                nextAttempted, nextCompleted, captureMatched, attempt = nextAttempt, publication = nextPublication,
                rawAdvanceCallingThreadBytes = nextAdvanceBytes, originalPrepareBytes = nextPrepareBytes,
                advanceNanoseconds = nextAdvanceNanoseconds, originalPrepareNanoseconds = nextPrepareNanoseconds,
                trace.Tick, trace.Body, trace.CollisionIdentity, trace.Stamp, trace.Terrain, trace.Input, trace.Settings, trace.Limits, trace.Result,
                trace.CellSizeMeters, trace.Frozen, trace.Overflow,
                sweeps = trace.Sweeps.AsSpan(0, trace.SweepCount).ToArray(),
                iterations = trace.Iterations.AsSpan(0, trace.IterationCount).ToArray(),
            },
            chronologicalRows = new ArraySegment<IncompleteContactRow>(rows, 0, attempted),
            ownerReleaseVerified = released,
            // Project raw scalar dimensions only. VolumeResources.Retained returns the
            // same resource type recursively and must never be serialized as a DTO.
            finalTerrain = finalTerrain is { } final ? new
            {
                final.Generations, final.Readers, final.MovementHeld,
                used = new
                {
                    final.Used.CpuBytes, final.Used.NativeBytes, final.Used.UploadBytes, final.Used.RetirementBytes,
                    final.Used.DensityJobs, final.Used.MeshJobs, final.Used.QueueSlots, final.Used.LeaseSlots, final.Used.RetirementSlots,
                },
            } : null,
            limitations = "Bounded diagnostic selection only, not a corrected solver, timing/allocation qualification, full campaign, or Runtime gate. Original qualification reports/rows and all simulation inputs remain unchanged. No absence-of-defect inference if unavailable. Constructor failure before host assignment cannot be claimed as verified cleanup. The80s cooperative limit includes cleanup, but synchronous construction/Advance/reporting still require a parent-owned hard process timeout. Partial rows, trigger, capture errors and cleanup failures are retained; named floating-point literals use the existing HoldReportOptions.",
        };
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(file, report, HoldReportOptions);
        Console.WriteLine(path);
        return complete ? 0 : 2;
    }

    private static double IncompleteSpecificEnergy(PlanetVector v) => .5 * (v.X * v.X + v.Y * v.Y + v.Z * v.Z);
    private static bool IncompleteSamePosition(PlanetVector a, PlanetVector b) =>
        BitConverter.DoubleToInt64Bits(a.X) == BitConverter.DoubleToInt64Bits(b.X) &&
        BitConverter.DoubleToInt64Bits(a.Y) == BitConverter.DoubleToInt64Bits(b.Y) &&
        BitConverter.DoubleToInt64Bits(a.Z) == BitConverter.DoubleToInt64Bits(b.Z);
}

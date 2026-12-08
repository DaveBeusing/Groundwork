using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// Offline evidence only: never supplies admission, lifetime or collision authority.
internal static class MemoryOverlapDiagnostic
{
    private static readonly JsonSerializerOptions ReportOptions = new() { WriteIndented = true, IncludeFields = true };
    internal const long Ceiling = 8 * 1024 * 1024;
    internal const long StackAllowance = 128 * 1024;
    internal static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    internal sealed record GenerationEvidence(string Role, ulong Generation, long ArrayBytes,
        long CollisionBuildAllocatedBytes, long AddedGenerationAndArtifactFieldsBytes, object[] ArrayTypes);
    internal sealed class Result
    {
        public string Scenario { get; set; } = "";
        public string Status { get; set; } = "BLOCKED";
        public List<object> Attempts { get; } = [];
        public List<string> Errors { get; } = [];
        public List<GenerationEvidence> Generations { get; } = [];
        public List<object> Events { get; } = [];
        [JsonIgnore]
        public VolumeStreamingStatistics Before { get; set; }
        [JsonIgnore]
        public VolumeStreamingStatistics Overlap { get; set; }
        [JsonIgnore]
        public VolumeStreamingStatistics Released { get; set; }
        public object BeforeSummary => new { Before.Generations, Before.Readers, usedCpuBytes=Before.Used.CpuBytes, peakCpuBytes=Before.Peak.CpuBytes };
        public object OverlapSummary => new { Overlap.Generations, Overlap.Readers, usedCpuBytes=Overlap.Used.CpuBytes, peakCpuBytes=Overlap.Peak.CpuBytes };
        public object ReleasedSummary => new { Released.Generations, Released.Readers, usedCpuBytes=Released.Used.CpuBytes, peakCpuBytes=Released.Peak.CpuBytes };
        public long DistinctArrayBytes { get; set; }
        public long ManagedConstructionUpperBoundBytes { get; set; }
        public bool SixDistinctRealGenerations { get; set; }
        public bool ManagedBoundWithinCeiling { get; set; }
        public bool ReleaseVerified { get; set; }
        public long BuildThreadAllocatedBytes { get; set; }
        public long ProcessPrivateBefore { get; set; }
        public long ProcessPrivateAfter { get; set; }
        public long ProcessLifetimePeakWorkingSet { get; set; }
    }

    public static int Run(string output)
    {
        var path = Path.GetFullPath(output);
        Directory.CreateDirectory(path);
        if (File.Exists(Path.Combine(path, "memory-overlap.json")))
            throw new IOException("Fresh memory-overlap output directory required.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var results = new List<Result>();
        foreach (var scenario in new[] { "mixed-lod-plane", "mixed-lod-slope-wall" })
        {
            if (deadline.IsCancellationRequested) break;
            FleetHost? host = null;
            Result result;
            try
            {
                host = new FleetHost(scenario);
                result = host.MeasureMemoryOverlap(scenario, deadline.Token);
            }
            catch (Exception ex)
            {
                result = new() { Scenario = scenario };
                result.Errors.Add(ex.ToString());
            }
            finally { host?.Dispose(); }
            results.Add(result);
        }
        var report = new
        {
            schema = "loose-body-real-owner-memory-overlap-v1", utc = DateTimeOffset.UtcNow,
            results, ceilingBytes = Ceiling, fleetFixedStorageBytes = LooseBodyFleet.FixedStorageBytes,
            constructionAndTerminalQueryStackAllowanceBytes = StackAllowance,
            stackAllowanceBasis = "Sequential builders: fingerprint stack buffer 2528 bytes + 32-byte digest; balanced hierarchy recursion is logarithmic in admitted triangle count. 128 KiB covers these bounded frames and sequential terminal query value locals; no per-triangle heap scratch is used by terminal traversal.",
            interpretation = "Collision arrays are deduplicated by actual object identity across six live owner generations. Cumulative raw thread allocation around collision builders is an upper bound on managed construction payload, not a process/private-memory delta. Reservations include common terrain and remain separate. Build allocation is outside the physics counter. The managed bound takes the greater of cumulative raw construction bytes and the conservative array census per generation, adds56 bytes of new artifact/generation fields, fixed fleet storage, both caller snapshot buffers and declared stack allowance.",
            fullIncrementalCpuPeakStatus = "BLOCKED",
            remainingPeakGap = "Native IncrementalHash provider context and runtime/JIT/GC memory are not attributed by the managed builder counter. Process memory includes common terrain and diagnostic machinery; its delta is not a physics peak proof. No <=8 MiB total CPU-peak qualification is asserted.",
            status = "BLOCKED"
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(report, ReportOptions);
        File.WriteAllBytes(Path.Combine(path, "memory-overlap.json"), json);
        File.WriteAllText(Path.Combine(path, "memory-overlap.sha256"), Convert.ToHexStringLower(SHA256.HashData(json)) + "  memory-overlap.json\n");
        return 2; // The total native+managed CPU peak remains explicitly unqualified.
    }

    internal static VolumeGeneration Generation(object leaseOrWork) =>
        (VolumeGeneration)(leaseOrWork.GetType().GetField("_generation", Flags)?.GetValue(leaseOrWork)
            ?? throw new InvalidOperationException("Diagnostic generation binding unavailable."));

    internal static GenerationEvidence Census(string role, VolumeGeneration generation, HashSet<Array> all)
    {
        var artifacts = generation.Artifacts ?? throw new InvalidOperationException("Live generation has no artifacts.");
        var local = new HashSet<Array>(ReferenceEqualityComparer.Instance);
        foreach (var property in typeof(VolumeArtifacts).GetProperties(Flags).Where(p => p.Name.StartsWith("Collision", StringComparison.Ordinal) && p.PropertyType.IsArray))
            Visit((Array)property.GetValue(artifacts)!);
        var types = local.GroupBy(a => a.GetType().FullName ?? a.GetType().Name)
            .Select(g => (object)new { type = g.Key, instances = g.Count(), bytes = g.Sum(Bytes) }).ToArray();
        return new(role, generation.Id, local.Sum(Bytes), artifacts.CollisionBuildAllocatedBytes, 56, types);
        void Visit(Array array)
        {
            if (!local.Add(array)) return;
            all.Add(array);
            if (array.GetType().GetElementType()!.IsArray)
                foreach (var child in array) if (child is Array nested) Visit(nested);
        }
    }

    internal static long Bytes(Array array)
    {
        var element = array.GetType().GetElementType()!;
        int size = element.IsArray ? IntPtr.Size : (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(element).Invoke(null, null)!;
        return checked(32L + ((checked((long)array.Length * size) + 7) & ~7L));
    }
}

internal sealed partial class FleetHost
{
    internal MemoryOverlapDiagnostic.Result MeasureMemoryOverlap(string scenario, CancellationToken cancellation)
    {
        var result = new MemoryOverlapDiagnostic.Result { Scenario = scenario, Before = Terrain.Statistics };
        var jobs = new List<VolumeStreamingWork>();
        VolumeFrameRegistration? oldFrame = null;
        var arrays = new HashSet<Array>(ReferenceEqualityComparer.Instance);
        using var process = Process.GetCurrentProcess(); process.Refresh();
        result.ProcessPrivateBefore = process.PrivateMemorySize64;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            oldFrame = frame ?? throw new InvalidOperationException("Existing retained old frame unavailable.");
            var oldGeneration = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Generation;
            Check(ReferenceEquals(oldFrame.Generation, oldGeneration), "Existing frame must retain the old published generation");
            frame = null; // Transfer existing registration ownership locally; no CPU borrow crosses a barrier.
            var selection = VolumeStreamingSelection.Select(Descriptor, new(0,0,32), new(-1,0,0));
            var unit = new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(selection,10_000_000),100,20,100,1,1,1,selection.Requests.Length,1);
            var source = new Source(scenario);
            Terrain.ChangeView(Terrain.View.Frame, Terrain.View.RendererEpoch);
            Check(Terrain.ConfirmMask(Terrain.View), "Overlap mask");
            ulong revision = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain.TerrainRevision;
            var admission = Terrain.TryStage(VolumeWorkClass.Movement,selection,revision,revision+1,10_000_000,unit,source,out var replacement);
            result.Attempts.Add(new { role="replacement", admission });
            Check(admission == VolumeAdmission.Accepted && replacement is not null,"Overlap replacement admission");
            using (replacement)
            {
                Check(replacement!.Execute(cancellation), "Overlap replacement execute");
                // FleetHost construction already opened this BeginTick. Close its CommitResults
                // directly; another BeginTick here is an invalid Core barrier transition.
                var cut = Seal(tick,BarrierKind.CommitResults);
                var prepared = Terrain.TryPreparePublication(replacement.Generation,cut,[]) ?? throw new InvalidOperationException("Overlap publication prepare");
                var outcome = World.Publication.Finalization.TryFinalize(prepared);
                Check(outcome.Status == BarrierStatus.Committed,"Overlap publication commit");
                Observer(outcome.Stamp!.Value);
                frame = Terrain.TryRegisterFrame(replacement.Generation,Terrain.View,2) ?? throw new InvalidOperationException("Overlap current frame");
            }
            Check(Terrain.AcknowledgeFrame(frame),"Overlap frame acknowledgement"); Begin();
            var currentGeneration = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Generation;
            Check(!oldFrame.Disposed && ReferenceEquals(oldFrame.Generation, oldGeneration), "Old frame must remain live during census");
            result.Generations.Add(MemoryOverlapDiagnostic.Census("retained-old",oldGeneration,arrays));
            result.Generations.Add(MemoryOverlapDiagnostic.Census("current",currentGeneration,arrays));
            revision = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain.TerrainRevision;
            foreach (var kind in new[] { VolumeWorkClass.Movement,VolumeWorkClass.FirstEdit,VolumeWorkClass.Recovery,VolumeWorkClass.Speculative })
            {
                cancellation.ThrowIfCancellationRequested();
                admission = Terrain.TryStage(kind,selection,revision,revision+1,10_000_000,unit,source,out var work);
                result.Attempts.Add(new { role=kind.ToString(), admission });
                Check(admission == VolumeAdmission.Accepted && work is not null,"Overlap " + kind + " admission");
                jobs.Add(work!);
                Check(work!.Execute(cancellation),"Overlap " + kind + " execute");
                result.Generations.Add(MemoryOverlapDiagnostic.Census("staged-"+kind,MemoryOverlapDiagnostic.Generation(work),arrays));
            }
            result.Overlap = Terrain.Statistics;
            result.DistinctArrayBytes = arrays.Sum(MemoryOverlapDiagnostic.Bytes);
            result.SixDistinctRealGenerations = result.Generations.Count == 6 && result.Generations.Select(g=>g.Generation).Distinct().Count()==6 && result.Overlap.Generations==6;
            Check(result.SixDistinctRealGenerations,"All six real generations must coexist");
            Check(result.Generations.All(g=>g.CollisionBuildAllocatedBytes>=0),"Negative raw construction counter cannot establish an upper bound");
            result.ManagedConstructionUpperBoundBytes = checked(result.Generations.Sum(g=>Math.Max(g.CollisionBuildAllocatedBytes,g.ArrayBytes)+g.AddedGenerationAndArtifactFieldsBytes)+LooseBodyFleet.FixedStorageBytes+
                2L*(32L+(long)Snapshot.Length*Unsafe.SizeOf<LooseBodySnapshot>())+MemoryOverlapDiagnostic.StackAllowance);
            result.ManagedBoundWithinCeiling = result.ManagedConstructionUpperBoundBytes <= MemoryOverlapDiagnostic.Ceiling;
        }
        catch (Exception ex) { result.Errors.Add(ex.ToString()); }
        finally
        {
            result.BuildThreadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread()-allocated;
            if(result.Overlap.Generations==0) result.Overlap=Terrain.Statistics;
            foreach(var job in jobs) job.Dispose();
            frame?.Dispose(); frame=null;
            oldFrame?.Dispose();
            Terrain.Stop();
            result.Released=Terrain.Statistics;
            result.ReleaseVerified=result.Released.Generations==0&&result.Released.Readers==0&&result.Released.Used.CpuBytes==0;
            if(!result.ReleaseVerified) result.Errors.Add("Same-owner generation/reader/resource release did not settle to zero.");
            while(Terrain.TryReadEvent(out var e)) result.Events.Add(new { eventType=e.GetType().FullName, text=e.ToString() });
            process.Refresh(); result.ProcessPrivateAfter=process.PrivateMemorySize64;
            result.ProcessLifetimePeakWorkingSet=process.PeakWorkingSet64;
        }
        return result;
    }
}



using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime;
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
    internal const long MeshPayloadBytes = 10_000_000;
    internal const long NoGcControlBudgetBytes = 512L * 1024 * 1024;
    internal readonly record struct GcObservation(int Gen0,int Gen1,int Gen2,GCLatencyMode LatencyMode)
    {
        internal static GcObservation Read() => new(GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2),GCSettings.LatencyMode);
        internal bool SameCounts(in GcObservation other) => Gen0==other.Gen0 && Gen1==other.Gen1 && Gen2==other.Gen2;
    }
    internal sealed class NoGcMemoryControl
    {
        public long RequestedProcessWideBudgetBytes { get; set; } = NoGcControlBudgetBytes;
        public bool FullGcPairCompleted { get; set; }
        public bool RegionStarted { get; set; }
        public bool RegionEnded { get; set; }
        public GcObservation BeforeStart { get; set; }
        public GcObservation AfterStart { get; set; }
        public GcObservation BeforeEnd { get; set; }
        public GcObservation AfterEnd { get; set; }
        public int ManagedThreadBefore { get; set; }
        public int ManagedThreadAfter { get; set; }
        public long RegionCallingThreadBytes { get; set; }
        public long PositiveBeforeBytes { get; set; }
        public long PositiveAfterBytes { get; set; }
        public bool ControlValid { get; set; }
        public string? Failure { get; set; }
        public string? EndFailure { get; set; }
    }
    internal static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    internal sealed record GenerationEvidence(string Role, ulong Generation, long ArrayBytes,
        long CollisionBuildAllocatedBytes, long AddedGenerationAndArtifactFieldsBytes, object[] ArrayTypes);
    // The two legacy maps keep their history. The 32/32 reference map adds the contract geometry, and the
    // layered surfaces fill the admitted mesh payload almost completely.
    private static readonly (string Scenario, bool ReferenceMesh)[] Fixtures =
    [
        ("mixed-lod-plane", false), ("mixed-lod-slope-wall", false),
        ("mixed-lod-plane", true), ("mixed-lod-slope-wall", true), (FleetReferenceMesh.LayeredScenario, true)
    ];
    internal sealed class Result
    {
        public string Scenario { get; set; } = "";
        public bool ReferenceMesh { get; set; }
        public int TrianglesPerGeneration { get; set; }
        public double AdmittedMeshPayloadFraction { get; set; }
        public string Status => ManagedBoundWithinCeiling ? "PASSED" : Errors.Count > 0 ? "CHANGES REQUIRED" : "BLOCKED";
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
        public long CorePublicationBackingBytes { get; set; }
        public bool SixDistinctRealGenerations { get; set; }
        // The raw value above is only a candidate until a complete no-GC control validates
        // its construction counters. Default normal-GC observation never asserts this bound.
        public bool ManagedConstructionCounterBoundValid { get; set; }
        public bool ManagedCandidateWithinCeiling { get; set; }
        public bool ManagedBoundWithinCeiling => ManagedConstructionCounterBoundValid && ManagedCandidateWithinCeiling;
        public string ManagedConstructionBoundStatus => !ManagedConstructionCounterBoundValid ? "BLOCKED" : ManagedCandidateWithinCeiling ? "PASSED" : "CHANGES REQUIRED";
        public NoGcMemoryControl? NoGcControl { get; set; }
        public bool ReleaseVerified { get; set; }
        public long BuildThreadAllocatedBytes { get; set; }
        public long ProcessPrivateBefore { get; set; }
        public long ProcessPrivateAfter { get; set; }
        public long ProcessLifetimePeakWorkingSet { get; set; }
    }

    public static int Run(string output,bool controlledNoGc=false)
    {
        var path = Path.GetFullPath(output);
        Directory.CreateDirectory(path);
        if (File.Exists(Path.Combine(path, "memory-overlap.json")))
            throw new IOException("Fresh memory-overlap output directory required.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var results = new List<Result>();
        foreach (var (scenario, reference) in Fixtures)
        {
            if (deadline.IsCancellationRequested) break;
            results.Add(controlledNoGc ? MeasureNoGcScenario(scenario,reference,deadline.Token) : MeasureNormalScenario(scenario,reference,deadline.Token));
        }
        bool complete = results.Count==Fixtures.Length && !deadline.IsCancellationRequested;
        bool peakQualified = complete && controlledNoGc && results.All(static result => result.ManagedBoundWithinCeiling);
        var report = new
        {
            schema = "loose-body-real-owner-memory-overlap-v3", utc = DateTimeOffset.UtcNow,
            controlledNoGc, controlProcessWideBudgetBytes=controlledNoGc?NoGcControlBudgetBytes:0,
            complete, timedOut=deadline.IsCancellationRequested,
            results, ceilingBytes = Ceiling, fleetFixedStorageBytes = LooseBodyFleet.FixedStorageBytes,
            constructionAndTerminalQueryStackAllowanceBytes = StackAllowance,
            collisionFingerprintStorage = new { profile="bounded-managed-sha256-v1", stateBytes=Unsafe.SizeOf<ManagedSha256>(), inlineBlockBytes=64, compressionScheduleStackBytes=256, meshEncodingStackBytes=2528, immutableConstantsBytes=64*sizeof(uint), nativeProviderBytes=0 },
            stackAllowanceBasis = "Sequential builders: fingerprint stack buffer 2528 bytes + 32-byte digest; balanced hierarchy recursion is logarithmic in admitted triangle count. 128 KiB covers these bounded frames and sequential terminal query value locals; no per-triangle heap scratch is used by terminal traversal.",
            interpretation = "Collision arrays are deduplicated by actual object identity across six live owner generations. Raw builder counters remain unadjusted. In default normal-GC mode their cumulative value is only an unqualified construction-bound candidate: runtime bookkeeping may affect those counters. Only a complete valid no-GC control can qualify the managed candidate as a bound. The candidate takes the greater of cumulative raw construction bytes and the conservative array census per generation, adds56 bytes of new artifact/generation fields, fixed fleet storage, charged Core participant backing, the 256-byte immutable SHA constants, both caller snapshot buffers and declared stack allowance. Reservations include common terrain and remain separate. Build allocation is outside the warmed physics counter.",
            featureMemoryScope = "Additional feature-owned bodies, indexes, queues and scratch, including actual old/current/staged generation overlap. Common terrain, diagnostic process pages, JIT code and GC segment capacity are not newly invented feature-memory gates; process-private deltas do not attribute this feature peak.",
            controlSequence = "Explicit control only: warm the retained-positive route; blocking fullGC/finalizers/blocking fullGC; request fixed512MiB process-wide NoGCRegion with disallowFullBlockingGC; retained64B probe; entire FleetHost construction including the old generation; real six-generation owner overlap and release; retained64B probe; EndNoGCRegion in finally. Start/end/budget/count/latency/thread/positive/deadline failure invalidates the managed counter bound. No counter is subtracted; no production GC setting or timing qualification is changed. Normal-GC evidence remains separate.",
            fullIncrementalCpuPeakStatus = peakQualified ? "PASSED" : "BLOCKED",
            remainingPeakGap = peakQualified ? "No remaining feature-data peak gap for these five six-generation fixtures. This does not qualify timing, wake, protected work, integrated frames or consumer runtime." : "Collision fingerprinting now has fixed managed state and stack scratch with no native provider. Default-mode construction counters remain unqualified; complete valid controlled construction, six distinct real generations, release and <=8MiB evidence are still required. Common runtime/JIT/GC pages are not reclassified as feature-owned memory.",
            status = peakQualified ? "PASSED" : "BLOCKED"
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(report, ReportOptions);
        File.WriteAllBytes(Path.Combine(path, "memory-overlap.json"), json);
        File.WriteAllText(Path.Combine(path, "memory-overlap.sha256"), Convert.ToHexStringLower(SHA256.HashData(json)) + "  memory-overlap.json\n");
        return peakQualified ? 0 : 2;
    }

    private static Result MeasureNormalScenario(string scenario,bool reference,CancellationToken cancellation)
    {
        FleetHost? host=null;
        try
        {
            host=new FleetHost(scenario,referenceMesh:reference);
            return host.MeasureMemoryOverlap(scenario,cancellation);
        }
        catch(Exception ex)
        {
            var failed=new Result { Scenario=scenario,ReferenceMesh=reference };
            failed.Errors.Add(ex.ToString());
            return failed;
        }
        finally { host?.Dispose(); }
    }

    private static Result MeasureNoGcScenario(string scenario,bool reference,CancellationToken cancellation)
    {
        var result=new Result { Scenario=scenario,ReferenceMesh=reference };
        var control=new NoGcMemoryControl();
        FleetHost? host=null;
        byte[]? positiveBefore=null,positiveAfter=null;
        Exception? failure=null,endFailure=null;
        long counterBefore=0;
        try
        {
            // Warm this exact retained-positive route before completing the full-GC pair.
            _=RetainedPositive(out var warmPositive); GC.KeepAlive(warmPositive);
            cancellation.ThrowIfCancellationRequested();
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,blocking:true,compacting:false);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,blocking:true,compacting:false);
            control.FullGcPairCompleted=true;
            cancellation.ThrowIfCancellationRequested();
            control.BeforeStart=GcObservation.Read();
            control.RegionStarted=GC.TryStartNoGCRegion(NoGcControlBudgetBytes,disallowFullBlockingGC:true);
            if(!control.RegionStarted) throw new InvalidOperationException("Fixed memory no-GC control budget could not be admitted.");
            control.AfterStart=GcObservation.Read();
            control.ManagedThreadBefore=Environment.CurrentManagedThreadId;
            counterBefore=GC.GetAllocatedBytesForCurrentThread();
            control.PositiveBeforeBytes=RetainedPositive(out positiveBefore);
            // Old-generation construction MUST be inside the same validated region.
            host=new FleetHost(scenario,referenceMesh:reference);
            result=host.MeasureMemoryOverlap(scenario,cancellation);
            host.Dispose(); host=null;
            control.PositiveAfterBytes=RetainedPositive(out positiveAfter);
        }
        catch(Exception ex) { failure=ex; }
        finally
        {
            try { host?.Dispose(); }
            catch(Exception ex) { failure??=ex; }
            finally
            {
                if(control.RegionStarted)
                {
                    control.ManagedThreadAfter=Environment.CurrentManagedThreadId;
                    control.RegionCallingThreadBytes=GC.GetAllocatedBytesForCurrentThread()-counterBefore;
                    control.BeforeEnd=GcObservation.Read();
                    try { GC.EndNoGCRegion(); control.RegionEnded=true; }
                    catch(Exception ex) { endFailure=ex; }
                }
                control.AfterEnd=GcObservation.Read();
                // Both positives remain rooted through the complete region and End attempt.
                GC.KeepAlive(positiveBefore); GC.KeepAlive(positiveAfter);
            }
        }
        // Formatting starts only after the control has ended or its End failure is retained.
        control.Failure=failure?.ToString(); control.EndFailure=endFailure?.ToString();
        if(failure is not null) result.Errors.Add(control.Failure!);
        if(endFailure is not null) result.Errors.Add(control.EndFailure!);
        control.ControlValid=control.FullGcPairCompleted && control.RegionStarted && control.RegionEnded &&
            control.AfterStart.LatencyMode==GCLatencyMode.NoGCRegion && control.BeforeEnd.LatencyMode==GCLatencyMode.NoGCRegion &&
            // TryStart may collect before successful entry; all construction counters start
            // after AfterStart. Preserve startup observations, validate the actual region.
            control.AfterEnd.LatencyMode!=GCLatencyMode.NoGCRegion && control.AfterStart.SameCounts(control.BeforeEnd) &&
            control.ManagedThreadBefore==control.ManagedThreadAfter && control.PositiveBeforeBytes==64 && control.PositiveAfterBytes==64 &&
            control.RegionCallingThreadBytes>=0 && control.RegionCallingThreadBytes<=NoGcControlBudgetBytes &&
            failure is null && endFailure is null && !cancellation.IsCancellationRequested;
        result.NoGcControl=control;
        result.ManagedConstructionCounterBoundValid=control.ControlValid && result.Errors.Count==0 &&
            result.SixDistinctRealGenerations && result.ReleaseVerified;
        return result;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long RetainedPositive(out byte[] retained)
    {
        long before=GC.GetAllocatedBytesForCurrentThread();
        retained=new byte[40];
        return GC.GetAllocatedBytesForCurrentThread()-before;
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
        var result = new MemoryOverlapDiagnostic.Result { Scenario = scenario, ReferenceMesh = _referenceMesh, Before = Terrain.Statistics, CorePublicationBackingBytes = PublicationBackingBytes };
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
            if (_referenceMesh) selection = FleetReferenceMesh.Select(selection);
            var unit = new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(selection,MemoryOverlapDiagnostic.MeshPayloadBytes),100,20,100,1,1,1,selection.Requests.Length,1);
            var source = new Source(scenario);
            Terrain.ChangeView(Terrain.View.Frame, Terrain.View.RendererEpoch);
            Check(Terrain.ConfirmMask(Terrain.View), "Overlap mask");
            ulong revision = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain.TerrainRevision;
            var admission = Terrain.TryStage(VolumeWorkClass.Movement,selection,revision,revision+1,MemoryOverlapDiagnostic.MeshPayloadBytes,unit,source,out var replacement);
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
            result.TrianglesPerGeneration = currentGeneration.Artifacts!.Meshes.Sum(mesh => mesh.Triangles.Length);
            result.AdmittedMeshPayloadFraction = (double)result.TrianglesPerGeneration * PlanetVolumeMesher.TrianglePayloadBytes / MemoryOverlapDiagnostic.MeshPayloadBytes;
            revision = ((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain.TerrainRevision;
            foreach (var kind in new[] { VolumeWorkClass.Movement,VolumeWorkClass.FirstEdit,VolumeWorkClass.Recovery,VolumeWorkClass.Speculative })
            {
                cancellation.ThrowIfCancellationRequested();
                admission = Terrain.TryStage(kind,selection,revision,revision+1,MemoryOverlapDiagnostic.MeshPayloadBytes,unit,source,out var work);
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
            result.ManagedConstructionUpperBoundBytes = checked(result.Generations.Sum(g=>Math.Max(g.CollisionBuildAllocatedBytes,g.ArrayBytes)+g.AddedGenerationAndArtifactFieldsBytes)+LooseBodyFleet.FixedStorageBytes+PublicationBackingBytes+64L*sizeof(uint)+
                2L*(32L+(long)Snapshot.Length*Unsafe.SizeOf<LooseBodySnapshot>())+MemoryOverlapDiagnostic.StackAllowance);
            result.ManagedCandidateWithinCeiling = result.ManagedConstructionUpperBoundBytes <= MemoryOverlapDiagnostic.Ceiling;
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



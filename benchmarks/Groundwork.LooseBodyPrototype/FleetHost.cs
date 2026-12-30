using System.Collections.Immutable;
using System.Numerics;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal sealed partial class FleetHost : IDisposable
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),42,1,1,1,new string('a',64),128);
    private static readonly System.Text.Json.JsonSerializerOptions HashOptions = new() { IncludeFields=true };
    private readonly Clock clock = new();
    private readonly RuntimeSafetyAuthority runtime;
    private VolumeFrameRegistration? frame;
    private ulong tick;
    private readonly ObserverRoot observerRoot;
    private readonly bool valuePublication;
    private readonly bool _referenceMesh;
    private readonly LooseBodySnapshot[] previous = new LooseBodySnapshot[LooseBodyFleet.Capacity];
    public int[] StatusCounts { get; } = new int[6];
    public int[] ActiveStatusCounts { get; } = new int[6];
    public object GeometryEvidence { get; }
    public object ContactEvidence { get; }
    public object MemoryEvidence { get; }
    public long IncrementalCpuWorstCaseBytes { get; }
    public object ActualMemoryEvidence { get; }
    public long ActualStableIncrementalCpuBytes { get; }
    public WorldSafetyPorts World { get; }
    public string PublicationProfile => valuePublication ? "core-participant-values-v1" : "legacy-immutable-root-control";
    public long PublicationBackingBytes { get; }
    public VolumeStreamingCoordinator Terrain { get; }
    public LooseBodyFleet Fleet { get; }
    public double PrepareNanoseconds { get; private set; }
    public long PrepareAllocatedBytes { get; private set; }
    public int SuccessfulActiveStateChanges { get; private set; }
    public int SuccessfulActiveUnchanged { get; private set; }
    public int NewActiveAdoptions { get; private set; }
    public LooseBodySnapshot[] Snapshot { get; } = new LooseBodySnapshot[LooseBodyFleet.Capacity];

    /// <summary>Process-wide choice of the contact path, set once before any host exists.
    /// GROUNDWORK_WP18_PROJECTED_CONTACT=0 selects the original path. Batch comparisons always use it.</summary>
    public static bool ProjectedContact { get; set; } = true;

    public FleetHost(string scenario, bool enableCoherentCache = true, bool enableValuePublication = true, bool enableBatchExperiment = false, bool batchAllocationPositiveControl = false, bool batchTailOnlyPositiveControl = false, TerrainDependencyObserver? terrainDependencyObserver = null, bool referenceMesh = false, bool originalContact = false, bool bodyContacts = false)
    {
        if(enableBatchExperiment && (!enableValuePublication || Thread.CurrentThread.IsThreadPoolThread))
            throw new InvalidOperationException("Batch experiment requires value publication and a non-ThreadPool owner");
        Fleet = bodyContacts ? LooseBodyFleet.CreateWithBodyContacts() : new LooseBodyFleet(true, enableCoherentCache, ProjectedContact && enableCoherentCache && !enableBatchExperiment && !originalContact);
        valuePublication = enableValuePublication;
        _referenceMesh = referenceMesh;
        bool levelGround = scenario != "mixed-lod-slope-wall";
        var quota = new ResourceQuota(1,16,new JobQuota(8,4,16,16,4,8,16,65536,65536,65536),
            new DiagnosticQuota(1,16384,12,32768,4,4,64,1024));
        if (valuePublication)
        {
            var shape = new PublicationQuota(1, LooseBodyFleet.PublicationPayloadBytes, quota.Jobs.ReceiptRecords, 0);
            quota = quota with { Publication = shape with { BackingBytes = PublicationStorageLayout.RequiredBackingBytes(shape, quota.Jobs) } };
        }
        PublicationBackingBytes = quota.Publication.BackingBytes;
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(1,quota));
        var reservation=budget.TryReserveRuntime(quota) ?? throw new InvalidOperationException("Runtime reservation");
        runtime=RuntimeSafetyAuthority.Create(clock,new RuntimeTimingLimits(TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(2)),reservation);
        Check(runtime.TryAllocateWorldId(out var id),"World ID");
        World=runtime.OpenWorld(id,quota with { OutstandingOperations=enableBatchExperiment?16:8,Diagnostics=quota.Diagnostics with { EmergencyRecords=9,EmergencyBytes=28672 } },
            new ContinuePolicy(),new ActorRoot(id,default),new ScopePolicy());
        try
        {
        if(enableBatchExperiment)
            _batchRegistration=World.Publication.Execution.TryRegisterSynchronousReadBatch(new(0xfffffff0),new(0xfffffff1))
                ?? throw new InvalidOperationException("Core refused opt-in batch composition");
        observerRoot = new ObserverRoot(id);
        var source=new Source(scenario);
        var selection=VolumeStreamingSelection.Select(Descriptor,new(0,0,32),new(-1,0,0));
        if(referenceMesh) selection=FleetReferenceMesh.Select(selection);
        var unit=new VolumeResources(VolumeStreamingCoordinator.RequiredCpuBytes(selection,10_000_000),100,20,100,1,1,1,selection.Requests.Length,1);
        // Frozen RequiredCpuBytes formula from baseline482c3bc; public payload types reproduce it exactly.
        long commonBaseline=(long)selection.Requests.Length*(PlanetBrickStore.BrickPayloadBytes+
            System.Runtime.CompilerServices.Unsafe.SizeOf<VolumeMeshRequest>()+System.Runtime.CompilerServices.Unsafe.SizeOf<VolumeMeshInput>())+
            (long)selection.MeshCount*(sizeof(int)+IntPtr.Size)+10_000_000;
        long metadataPerGeneration=unit.CpuBytes-commonBaseline;
        // This fixture admits two baseline generation credits plus four work-class credits.
        IncrementalCpuWorstCaseBytes=6*metadataPerGeneration+LooseBodyFleet.FixedStorageBytes+(bodyContacts?LooseBodyFleet.BodyContactStorageBytes:0)+PublicationBackingBytes;
        MemoryEvidence=new { baselineSource="482c3bc",meshAdmissionBytes=10_000_000,commonBaselinePerGenerationBytes=commonBaseline,
            admittedAccelerationPerGenerationBytes=metadataPerGeneration,
            currentAndRetainedOldAccelerationBytes=2*metadataPerGeneration,
            allSixFixtureGenerationCreditAccelerationBytes=6*metadataPerGeneration,
            publicationProfile=PublicationProfile,corePublicationBackingBytes=PublicationBackingBytes,
            fleetAndIndexFixedStorageBytes=LooseBodyFleet.FixedStorageBytes,incrementalWorstCaseBytes=IncrementalCpuWorstCaseBytes,
            ceilingBytes=8*1024*1024,status=IncrementalCpuWorstCaseBytes<=8*1024*1024?"PASSED":"NO-GO" };
        var baseline=unit.Retained+unit.Retained;
        baseline=baseline with { LeaseSlots=baseline.LeaseSlots+16 };
        Terrain=new(World,Descriptor,new(baseline+unit+unit+unit+unit,baseline,unit,unit,unit,unit,16,16,1024));
        if (valuePublication) Check(Fleet.TryBindPublicationValues(Terrain), "Fleet participant initialization");
        Check(Terrain.ConfirmMask(Terrain.View),"Mask");
        Check(Terrain.TryStage(VolumeWorkClass.Movement,selection,0,1,10_000_000,unit,terrainDependencyObserver is null ? source : terrainDependencyObserver,out var work)==VolumeAdmission.Accepted,"Stage");
        using(work)
        {
            Check(work!.Execute(),"Terrain work");
            Empty(++tick,BarrierKind.BeginTick);
            var cut=Seal(tick,BarrierKind.CommitResults);
            var prep=Terrain.TryPreparePublication(work.Generation,cut,[]) ?? throw new InvalidOperationException("Terrain prepare");
            var outcome=World.Publication.Finalization.TryFinalize(prep);
            Check(outcome.Status==BarrierStatus.Committed,"Terrain commit"); Observer(outcome.Stamp!.Value);
            frame=Terrain.TryRegisterFrame(work.Generation,Terrain.View,1) ?? throw new InvalidOperationException("Frame");
        }
        Check(Terrain.AcknowledgeFrame(frame),"Acknowledge"); Begin();
        using(var lease=Terrain.TryRead())
        {
            Check(lease is not null,"Geometry lease");
            var meshes=lease!.Meshes.ToArray();
            // Diagnostic reflection only, inside this retained lease; no backing escapes into runtime state.
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic;
            var retained=typeof(VolumeStreamingLease).GetField("_generation",flags)!.GetValue(lease)!;
            var artifacts=retained.GetType().GetProperty("Artifacts",flags)!.GetValue(retained)!;
            var cacheArrays=artifacts.GetType().GetProperties(flags).Where(p=>p.Name.StartsWith("Collision",StringComparison.Ordinal)&&p.PropertyType.IsArray).ToArray();
            long cacheBytes=16+cacheArrays.Sum(p=>ArrayBytes((Array)p.GetValue(artifacts)!));
            ActualStableIncrementalCpuBytes=cacheBytes+LooseBodyFleet.FixedStorageBytes+(bodyContacts?LooseBodyFleet.BodyContactStorageBytes:0)+PublicationBackingBytes;
            ActualMemoryEvidence=new { generationAccelerationArraysWithConservativeHeadersBytes=cacheBytes,
                publicationProfile=PublicationProfile,corePublicationBackingBytes=PublicationBackingBytes,
                fleetAndIndexFixedStorageBytes=LooseBodyFleet.FixedStorageBytes,
                stableCurrentGenerationIncrementalBytes=ActualStableIncrementalCpuBytes,
                sameGeometryOldAndNewIncrementalBytes=2*cacheBytes+LooseBodyFleet.FixedStorageBytes+PublicationBackingBytes,
                ceilingBytes=8*1024*1024,stableStatus=ActualStableIncrementalCpuBytes<=8*1024*1024?"PASSED":"NO-GO",
                interpretation="Observed retained acceleration arrays + fixed fleet/index allowance. Excludes fixture scratch, common terrain, temporary construction and other generations; not a publication transient peak proof." };
            GeometryEvidence=new { fixture=FleetReferenceMesh.Evidence(selection,meshes,scenario,referenceMesh),meshCount=meshes.Length,triangles=meshes.Sum(m=>m.Triangles.Length),
                transitionTriangles=meshes.Sum(m=>m.Triangles.ToArray().Count(t=>t.IsTransition)),
                sha256=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    meshes.Select(m=>new {m.Origin,m.LodMask,triangles=m.Triangles.ToArray()}),HashOptions))) };
            double seamX=referenceMesh?0:32;
            var start=new PlanetVector(seamX,0,levelGround?36:40);
            var probe=lease.Sweep(new(start,start,.25),new(0,0,-8));
            Check(probe.Status==VolumeQueryStatus.Contact,"Finite surface contact probe");
            var rayHits=new VolumeRayHit[256];
            FleetReferenceMesh.TransitionProbe? transitionWitness=referenceMesh ? FleetReferenceMesh.FirstTransitionProbe(meshes) : null;
            var transitionRay=transitionWitness is { } witness
                ? lease.Raycast(witness.Start,witness.End,rayHits)
                : lease.Raycast(start,new(seamX,0,start.Z-8),rayHits);
            bool actualTransition=transitionRay.Status==VolumeQueryStatus.Contact&&rayHits.AsSpan(0,transitionRay.Count).ToArray().Any(h=>h.IsTransition);
            // Reference uses the recorded geometric witness; legacy keeps its original plane-only assertion.
            if(levelGround || referenceMesh) Check(actualTransition,"Actual transition geometry crossing");
            VolumeSweepResult wall=default;
            if(!levelGround)
            {
                wall=lease.Sweep(new(new(44,0,45),new(44,0,45),.25),new(8,0,0));
                Check(wall.Status==VolumeQueryStatus.Contact,"Finite wall no tunneling probe");
            }
            ContactEvidence=new { surfaceSweep=probe,actualTransition,transitionRay,transitionWitness,wall };
        }
        if (bodyContacts) return; // Its bodies need separate places, so BodyContactDiagnostic adds them.
        // Requested sleep is untrusted: validate and settle the entire sleeping population first.
        double nx=levelGround?0:-1/Math.Sqrt(65), nz=levelGround?1:8/Math.Sqrt(65);
        double distance=levelGround?32:256/Math.Sqrt(65);
        var support=new PlanetVector(nx*(distance+.2502),0,nz*(distance+.2502));
        for(int i=0;i<LooseBodyFleet.MaximumSleeping;i++)
            Check(Fleet.TryQueueAdd(new(support,Quaternion.Identity,default,default,30),new(.25,1,0),out _),"Sleeping admission");
        do
        {
            Advance(enforceWorkload:false); BootstrapTicks++;
            Check(BootstrapTicks<=1024,"Bounded sleeping bootstrap did not settle");
        } while(Fleet.Statistics.Active!=0||Fleet.Statistics.Sleeping!=1024||Fleet.Statistics.WakeDebt!=0);
        Console.Error.WriteLine($"Validated sleeping bootstrap scenario={scenario} ticks={BootstrapTicks} sleeping={Fleet.Statistics.Sleeping} active={Fleet.Statistics.Active} debt={Fleet.Statistics.WakeDebt}");
        var quiet=Advance(enforceWorkload:false);
        Check(quiet.Sweeps==0&&quiet.WakeRechecks==0&&quiet.WakeDebt==0&&quiet.Active==0&&quiet.Sleeping==1024,"Unaffected validated sleepers must query nothing");
        QuietSleepersVerified=true;
        for(int i=0;i<LooseBodyFleet.MaximumActive;i++)
        {
            double x=(i%16-7.5)*.4, y=(i/16-3.5)*.4;
            // Persistent spin with friction zero keeps every measured body active after landing.
            Check(Fleet.TryQueueAdd(new(new(x,y,34),Quaternion.Identity,default,new(0,0,1)),new(.25,0,0),out _),"Active add");
        }
        if(enableBatchExperiment) StartBatchExperiment(batchAllocationPositiveControl,batchTailOnlyPositiveControl);
        }
        catch(Exception original)
        {
            try
            {
                StopBatchExperiment(); frame?.Dispose(); Terrain?.Stop();
                var failedDeadline=runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
                clock.Advance(TimeSpan.FromSeconds(2)); _=failedDeadline.IsExpired(clock);
                Check(runtime.SettleStop()==ShutdownSettlement.Released,"Failed constructor owner settlement");
            }
            catch(Exception cleanup) { throw new AggregateException("Fleet construction failed with unverified cleanup",original,cleanup); }
            throw;
        }
    }
    public int BootstrapTicks { get; private set; }
    public bool QuietSleepersVerified { get; }

    public LooseBodyFleetStatistics Advance(bool enforceWorkload=true)
    {
        Array.Copy(Snapshot,previous,Snapshot.Length);
        var scratch=(Fleet,Proposal:default(LooseBodyFleetProposal));
        long before=GC.GetAllocatedBytesForCurrentThread(); long start=System.Diagnostics.Stopwatch.GetTimestamp();
#if WP18_COLLISION_WORK_DIAGNOSTIC
        if (Fleet.WakeAllocationTrace is { } startingWakeAllocationTrace)
        {
            startingWakeAllocationTrace.Values.RawPrepareBefore = before;
            startingWakeAllocationTrace.Values.RawPrepareCounterStarted = true;
        }
#endif
        var read=_batchBridge is null
            ? Terrain.ReadPhysicsTick(World.Publication.Committed.Read().Stamp,ref scratch,
                static(scoped VolumePhysicsRead terrain,ref (LooseBodyFleet Fleet,LooseBodyFleetProposal Proposal) state)=>
                { Check(state.Fleet.Prepare(terrain,out state.Proposal),"Fleet prepare"); })
            : PrepareBatchTick(ref scratch);
        PrepareNanoseconds=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalNanoseconds;
#if WP18_COLLISION_WORK_DIAGNOSTIC
        long after = GC.GetAllocatedBytesForCurrentThread();
        PrepareAllocatedBytes=after-before;
        if (Fleet.WakeAllocationTrace is { } wakeAllocationTrace)
        {
            wakeAllocationTrace.Values.RawPrepareAfter = after;
            wakeAllocationTrace.Values.RawPrepareCounterComplete = true;
        }
#else
        PrepareAllocatedBytes=GC.GetAllocatedBytesForCurrentThread()-before;
#endif
        Check(read==VolumePhysicsReadStatus.Completed,"Terrain read");
#if WP18_COLLISION_WORK_DIAGNOSTIC
        using (Fleet.CollisionWork?.Enter(VolumeCollisionStage.Commit) ?? default)
#endif
        CommitFleet(scratch.Proposal);
#if WP18_COLLISION_WORK_DIAGNOSTIC
        using var stageVerification = Fleet.CollisionWork?.Enter(VolumeCollisionStage.HostVerification) ?? default;
#endif
        Check(Fleet.CopySnapshot(Fleet.Publication,Snapshot,out int count),"Snapshot");
        var stats=Fleet.Statistics;
        if(enforceWorkload) Check(count==1152&&stats.Active==128&&stats.Sleeping==1024&&stats.Sweeps is >=128 and <=256,"Sustained active/query workload");
        Array.Clear(StatusCounts);
        Array.Clear(ActiveStatusCounts);
        SuccessfulActiveStateChanges=SuccessfulActiveUnchanged=NewActiveAdoptions=0;
        for(int i=0;i<count;i++)
        {
            var body=Snapshot[i]; StatusCounts[(int)body.LastStatus]++;
            if(!body.State.Sleeping)
            {
                ActiveStatusCounts[(int)body.LastStatus]++;
                if(body.LastStatus is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)
                {
                    if(previous[i].Id!=body.Id) NewActiveAdoptions++;
                    else if(body.State!=previous[i].State) SuccessfulActiveStateChanges++;
                    else SuccessfulActiveUnchanged++;
                }
            }
            if(body.LastStatus is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact) && previous[i].Id==body.Id)
                Check(body.State==previous[i].State,"Failed query must retain exact body state");
        }
        return stats;
    }
    private void Begin()
    {
        Empty(++tick,BarrierKind.BeginTick); _=Terrain.BeginTick(World.Publication.Committed.Read().Stamp); Drain();
    }
    private ValueCandidateSet SealValues(ulong at, BarrierKind kind)
    {
        var request = new BarrierRequest(World.Publication.Committed.Read().Stamp, at, kind);
        var drain = World.Publication.Borrow.CloseAndDrainAsync(request, World.CreateBorrowedDrainDeadline());
        if (!drain.IsCompletedSuccessfully) throw new InvalidOperationException("Value borrow drain must complete synchronously");
        Check(drain.Result == BorrowDrainStatus.Drained, "Value borrow drain");
        Check(World.Publication.ValueCandidates!.SealCandidates(request, out var candidates) == ValueCandidateSealStatus.Sealed, "Value seal");
        return candidates;
    }

    // Both ordinary and instrumented ticks use this exact publication/adoption path. No timing counter moves here.
    private void CommitFleet(LooseBodyFleetProposal proposal)
    {
        BarrierOutcome outcome;
        var current = (VolumeWorldRoot)World.Publication.Committed.Read().Root;
        if (valuePublication)
        {
            var candidates = SealValues(tick, BarrierKind.CommitResults);
            Check(Fleet.TryStagePublication(candidates, proposal), "Fleet value stage");
            Check(World.Publication.ValuePreparation!.TryPrepare(candidates, current,
                World.State.Read().PendingFaultGeneration, [], default, out var prepared) == ValuePreparationStatus.Prepared, "Fleet value prepare");
            outcome = World.Publication.ValueFinalization!.TryFinalize(prepared);
        }
        else
        {
            var next = current.WithState(new ActorRoot(current.World, proposal));
            var candidates = Seal(tick, BarrierKind.CommitResults);
            var permit = World.Publication.RootChanges.TryReserve(candidates, next) ?? throw new InvalidOperationException("Root permit");
            var prepared = World.Publication.Preparation.TryPrepare(new(candidates, next, World.State.Read().PendingFaultGeneration, [], permit)).Publication;
            Check(prepared is not null, "Prepare publication");
            outcome = World.Publication.Finalization.TryFinalize(prepared!);
        }
        Check(outcome.Status == BarrierStatus.Committed, "Fleet commit");
        Check(Fleet.TryAdopt(proposal, Terrain, outcome), "Fleet adopt");
        Observer(outcome.Stamp!.Value); Drain(); Begin();
    }

    private CandidateSet Seal(ulong at, BarrierKind kind)
    {
        var request = new BarrierRequest(World.Publication.Committed.Read().Stamp, at, kind);
        var drain = World.Publication.Borrow.CloseAndDrainAsync(request, World.CreateBorrowedDrainDeadline());
        if (!drain.IsCompletedSuccessfully) throw new InvalidOperationException("Borrow drain must complete synchronously");
        Check(drain.Result == BorrowDrainStatus.Drained, "Borrow drain");
        var result = World.Publication.Candidates.SealCandidates(request);
        return result.Candidates ?? throw new InvalidOperationException("Seal failed.");
    }

    private void Empty(ulong at, BarrierKind kind)
    {
        if (valuePublication)
        {
            var candidates = SealValues(at, kind);
            Check(World.Publication.ValuePreparation!.TryPrepare(candidates, World.Publication.Committed.Read().Root,
                World.State.Read().PendingFaultGeneration, [], default, out var publication) == ValuePreparationStatus.Prepared, "Value empty preparation");
            Check(World.Publication.ValueFinalization!.TryFinalize(publication).Status == BarrierStatus.Unchanged, "Value empty publication");
            return;
        }
        var cut = Seal(at, kind);
        var prepared = World.Publication.Preparation.TryPrepare(new BarrierPublicationDraft(cut,
            World.Publication.Committed.Read().Root, World.State.Read().PendingFaultGeneration, []));
        Check(prepared.Publication is not null, "Empty preparation");
        var result = World.Publication.Finalization.TryFinalize(prepared.Publication!);
        Check(result.Status == BarrierStatus.Unchanged, "Empty publication");
    }

    private void Observer(BarrierStamp stamp) => Check(World.Publication.Observer.TryPublish(new(stamp,
        World.State.Read().PendingFaultGeneration, observerRoot)) == ObserverPublication.Published, "Observer");
    private void Drain()
    {
        while (Terrain.TryReadEvent(out var e))
        {
            ObserveWakeTerrainEvent(in e);
            ObserveLifecycleTerrainEvent(in e);
        }
    }
    internal static void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    public void Dispose()
    {
        StopBatchExperiment();
        frame?.Dispose(); Terrain.Stop();
        var deadline = runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        clock.Advance(TimeSpan.FromSeconds(2)); _ = deadline.IsExpired(clock);
        Check(runtime.SettleStop()==ShutdownSettlement.Released, "Fleet runtime and Core custody must release");
    }

    private static long ArrayBytes(Array array)
    {
        var element=array.GetType().GetElementType()!;
        if(element.IsArray)
        {
            long bytes=32L+(long)array.Length*IntPtr.Size;
            foreach(var child in array) bytes+=ArrayBytes((Array)child!);
            return bytes;
        }
        var sizeMethod=typeof(System.Runtime.CompilerServices.Unsafe).GetMethod("SizeOf",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public)!;
        int size=(int)sizeMethod.MakeGenericMethod(element).Invoke(null,null)!;
        return 32L+(long)array.Length*size;
    }

    private sealed record ActorRoot(WorldId World,LooseBodyFleetProposal FleetProposal) : ILooseBodyFleetWorldState;
    private readonly record struct Source(string Scenario) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => FleetHost.Descriptor;
        public long SampleDensity(LatticeCoordinate p) => Scenario switch
        {
            "mixed-lod-plane" => p.Z-32,
            FleetReferenceMesh.LayeredScenario => Layers(p.Z-32),
            _ => Math.Min(8*(p.Z-32)-p.X,48-p.X)
        };
        // Level ground at Z=32 and four more surfaces below it, 14 cells apart, fill most of the admitted mesh payload.
        private static long Layers(long height)
        {
            if (height > -7) return height;
            long layer = (7-height)/14, offset = height+14*layer;
            return layer%2 == 0 ? offset : -offset;
        }
        public ushort SampleMaterial(LatticeCoordinate p)=>1;
    }
    private sealed record ObserverRoot(WorldId World) : IWorldObserverState;
    private sealed class Clock : TimeProvider
    {
        private long time = TimeSpan.TicksPerSecond;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => time;
        internal void Advance(TimeSpan span) => time += span.Ticks;
    }
    private sealed class ContinuePolicy : IBarrierSupervisorPolicy
    {
        public ValueTask<SupervisorAction> DecideAsync(BarrierReviewRequest request, IFaultEvidenceReader evidence,
            CancellationToken cancellationToken) => ValueTask.FromResult(SupervisorAction.ContinueAtSafeBarrier);
    }
    private sealed record Scope(ImmutableArray<ResourceKey> ReadScopes, ImmutableArray<ResourceKey> CommandScopes) : IAdmittedJobScope;
    private sealed class ScopePolicy : IJobScopePolicy
    {
        public JobScopeAdmission ValidateAdmission(JobSubmission submission, in CommittedWorldView world) =>
            new(JobScopeStatus.Authorized, new Scope(submission.ReadScopes, submission.CommandScopes));
        public bool CanDispatch(IAdmittedJobScope scope, in CommittedWorldView world) => true;
        public JobScopeOverlap EvaluateOverlap(IAdmittedJobScope a, IAdmittedJobScope b, in CommittedWorldView world) => JobScopeOverlap.Independent;
    }
}

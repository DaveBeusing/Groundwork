using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// Isolated real-edit wake diagnostic. Qualification requires execution and independent review.
internal sealed partial class FleetHost
{
    internal readonly record struct WakeFixtureTag(bool IncludeDistant);
    private const int WakeAffectedCount = 128;
    private const int WakeDistantCount = 896;
    private const int WakeOverlayLimit = 4096;
    private const long WakeMeshLimit = 10_000_000;
    private const double WakeRadius = .25;
    private const double WakeSeedSeparation = .0002;
    internal const string WakeParameters = "wp18-wake-two-face-v2|density=256*(z+abs(x+y)-48)|material=1|seed=42|radiusMeters=128|cellSizeMeters=1|affected=128|distant=896|sphereRadiusMeters=0.25|seedSeparationMeters=0.0002|friction=1|restitution=0|removeMin=-20,-20,12|removeMax=-12,-12,20|selectionCamera=0,0,32|selectionForward=-1,0,0";
    private static class WakeDescriptorHolder
    {
        static WakeDescriptorHolder() { } // No beforefieldinit initialization on normal FleetHost construction.
        internal static readonly PlanetDescriptor Value = new(
            new Guid("8d681955-860c-45dd-8adb-0d5fb6a118c0"),
            new Guid("e9b71d06-f843-43a8-88ca-ae9802f8bd20"),
            42, 1, 1, 1, "80ebc7aa9c86827b8fb94b7774b6d6717dd9da243746676064123302a4d33dc6", 128);
    }
    private static PlanetDescriptor WakeDescriptor=>WakeDescriptorHolder.Value;
    internal static string WakeParameterSha256=>WakeDescriptor.ParameterSha256;
    private WakeCapture? _wakeCapture;

    // This is a separate constructor. The original plane/slope constructor and seeding remain unchanged.
    internal FleetHost(WakeFixtureTag fixture, CancellationToken cancellationToken)
    {
        Fleet = new LooseBodyFleet();
        valuePublication = true;
        var source = new WakeSource();
        var selection = VolumeStreamingSelection.Select(WakeDescriptor, new(0,0,32), new(-1,0,0));
        var capture = _wakeCapture = new WakeCapture(source, selection, fixture.IncludeDistant);
        var quota = new ResourceQuota(1,16,new JobQuota(8,4,16,16,4,8,16,65536,65536,65536),
            new DiagnosticQuota(1,16384,12,32768,4,4,64,1024));
        var shape = new PublicationQuota(1, LooseBodyFleet.PublicationPayloadBytes, quota.Jobs.ReceiptRecords, 0);
        quota = quota with { Publication = shape with { BackingBytes = PublicationStorageLayout.RequiredBackingBytes(shape, quota.Jobs) } };
        PublicationBackingBytes = quota.Publication.BackingBytes;
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(1,quota));
        ProcessRuntimeReservation? reservation = null;
        RuntimeSafetyAuthority? createdRuntime = null;
        VolumeStreamingCoordinator? createdTerrain = null;
        try
        {
            reservation = budget.TryReserveRuntime(quota) ?? throw new InvalidOperationException("Wake runtime reservation");
            runtime = createdRuntime = RuntimeSafetyAuthority.Create(clock,
                new RuntimeTimingLimits(TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(2)),reservation);
            Check(runtime.TryAllocateWorldId(out var id),"Wake world ID");
            World = runtime.OpenWorld(id,
                quota with { OutstandingOperations=8, Diagnostics=quota.Diagnostics with { EmergencyRecords=9,EmergencyBytes=28672 } },
                new ContinuePolicy(),new ActorRoot(id,default),new ScopePolicy());
            observerRoot = new ObserverRoot(id);

            // Same six generation-credit arrangement, now accounting for existing editable-world backing.
            long cpu = checked(VolumeStreamingCoordinator.RequiredCpuBytes(selection,WakeMeshLimit) +
                64L*WakeOverlayLimit + (long)selection.Requests.Length*Unsafe.SizeOf<VolumeMeshRequest>());
            var unit = capture.Unit = new VolumeResources(cpu,100,20,100,1,1,1,selection.Requests.Length,1);
            var baseline = unit.Retained+unit.Retained;
            baseline = baseline with { LeaseSlots=baseline.LeaseSlots+16 };
            Terrain = createdTerrain = new VolumeStreamingCoordinator(World,source,
                new(baseline+unit+unit+unit+unit,baseline,unit,unit,unit,unit,16,16,1024),WakeOverlayLimit);
            Check(Fleet.TryBindPublicationValues(Terrain), "Wake Fleet participant initialization before first BeginTick");
            Check(cpu >= Terrain.RequiredEditableCpuBytes(selection,WakeMeshLimit),"Wake editable backing must be reserved");

            // Force any accidental use through the baseline report to remain unqualified.
            IncrementalCpuWorstCaseBytes = ActualStableIncrementalCpuBytes = long.MaxValue;
            GeometryEvidence = new { fixture="wp18-wake-two-face-v2",parameterSha256=WakeDescriptor.ParameterSha256,
                selection.Minimum,selection.Width,requests=selection.Requests.Length,selection.MeshCount };
            ContactEvidence = new { scope="Separate actual-settling/edit/wake fixture; no inter-body contacts" };
            MemoryEvidence = new { fullIncrementalPeakStatus="BLOCKED", observationBackingBytes=capture.BackingBytes,
                publicationProfile=PublicationProfile, corePublicationBackingBytes=PublicationBackingBytes,
                interpretation="Bounded diagnostic storage only; not a complete incremental feature-data peak proof." };
            ActualMemoryEvidence = MemoryEvidence;
            Check(selection.Minimum==new LatticeBrick(-2,-2,-1) && selection.Width==4 &&
                selection.Requests.Length==64 && selection.MeshCount==8,"Wake selection shape changed");
            RequireWakeFineBrick(selection,new(-1,-1,0));
            RequireWakeFineBrick(selection,new(0,0,0));
            Check(Terrain.ConfirmMask(Terrain.View),"Wake initial mask");
            Check(Terrain.TryStage(VolumeWorkClass.Movement,selection,0,1,WakeMeshLimit,unit,source,out var work)==VolumeAdmission.Accepted &&
                work is not null,"Wake initial terrain admission");
            using(work)
            {
                capture.InitialGeneration=work!.Generation;
                Check(work.Execute(cancellationToken),"Wake initial terrain build");
                Empty(++tick,BarrierKind.BeginTick);
                var cut=Seal(tick,BarrierKind.CommitResults);
                var prepared=Terrain.TryPreparePublication(work.Generation,cut,[]) ?? throw new InvalidOperationException("Wake initial terrain prepare");
                var outcome=World.Publication.Finalization.TryFinalize(prepared);
                Check(outcome.Status==BarrierStatus.Committed,"Wake initial Core publication");
                Observer(outcome.Stamp!.Value);
                frame=Terrain.TryRegisterFrame(work.Generation,Terrain.View,1) ?? throw new InvalidOperationException("Wake initial frame");
            }
            Check(Terrain.AcknowledgeFrame(frame),"Wake initial frame acknowledgement");
            Begin();
            for(int index=0;index<capture.TotalBodies;index++)
            {
                bool affected=index<WakeAffectedCount;
                var p=WakeSeed(affected);
                Check(Fleet.TryQueueAdd(new(p,Quaternion.Identity,default,default,LooseSpherePhysics.TicksToSleep),
                    new(WakeRadius,1,0),out var body),"Wake requested sleeper admission");
                capture.Ids[index]=body;
                capture.ExpectedBySlot[body.Slot]=body;
                if(affected) capture.AffectedOrdinal[body.Slot]=index;
            }
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                Advance(enforceWorkload:false);
                BootstrapTicks++;
                Check(BootstrapTicks<=1024,"Wake sleepers did not actually settle within the existing bound");
            } while(Fleet.Statistics.Active!=0 || Fleet.Statistics.Sleeping!=capture.TotalBodies || Fleet.Statistics.WakeDebt!=0);
            long density=source.DensityCalls, material=source.MaterialCalls;
            var quiet=Advance(enforceWorkload:false);
            Check(quiet.Bodies==capture.TotalBodies && quiet.Active==0 && quiet.Sleeping==capture.TotalBodies &&
                quiet.WakeDebt==0 && quiet.Sweeps==0 && quiet.WakeRechecks==0,"Wake quiet baseline must query nothing");
            Check(density==source.DensityCalls && material==source.MaterialCalls,"Quiet physics generated terrain samples");
            QuietSleepersVerified=true;
            Check(Fleet.CopySnapshot(Fleet.Publication,Snapshot,out int count) && count==capture.TotalBodies,"Wake baseline snapshot");
            foreach(var body in Snapshot.AsSpan(0,count))
            {
                Check(body.Id.Slot is >=0 and <LooseBodyFleet.Capacity && capture.ExpectedBySlot[body.Id.Slot]==body.Id &&
                    capture.BeforeBySlot[body.Id.Slot].Id.Generation==0,
                    "Wake baseline IDs must be unique");
                Check(body.State.Sleeping && !body.WakePending && body.LastStatus is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact,
                    "Requested sleep is not proof; every baseline body must actually validate and settle");
                bool affected=capture.AffectedOrdinal[body.Id.Slot]>=0;
                RequireWakeBodyInFineBrick(body,affected?new(-1,-1,0):new(0,0,0));
                Check(Terrain.HasAdmittedCoverage(body.State.Position),"Wake baseline coverage");
                capture.BeforeBySlot[body.Id.Slot]=body;
            }
            CaptureWakeMetadata(capture.BeforeRegions,out capture.BeforeRegionCount);
            Check(capture.BeforeRegionCount==8,"Wake baseline metadata count");
            // No region equality/Contains/fingerprint comparison here: first-edit comparer initialization stays observable.
            CheckWakeAdmissionLedger(expectedAdmissions:1);
        }
        catch(Exception setupFailure)
        {
            // A throwing constructor never reaches Execute's host variable. Clean only owners actually acquired,
            // including failures before Terrain/World/nonnullable host fields have been initialized.
            List<Exception> cleanupFailures = [];
            void Cleanup(Action release)
            {
                try { release(); }
                catch(Exception error) { cleanupFailures.Add(error); }
            }
            Cleanup(() => frame?.Dispose());
            Cleanup(() => createdTerrain?.Stop());
            Cleanup(() =>
            {
                if(createdRuntime is not { } owner) return;
                var deadline = owner.StopControl.RequestStop(HostStopReason.ExternalCancellation);
                clock.Advance(TimeSpan.FromSeconds(2));
                _ = deadline.IsExpired(clock);
                Check(owner.SettleStop()==ShutdownSettlement.Released,"Wake failed-constructor runtime release");
            });
            Cleanup(() => reservation?.Dispose());
            if(cleanupFailures.Count!=0)
            {
                cleanupFailures.Insert(0,setupFailure);
                throw new AggregateException("Wake setup and cleanup both failed",cleanupFailures);
            }
            throw;
        }
    }

    private static PlanetVector WakeSeed(bool affected)
    {
        double component=16+(WakeRadius+WakeSeedSeparation)/Math.Sqrt(3);
        return new(affected?-component:component,affected?-component:component,component);
    }

    private static void RequireWakeFineBrick(VolumeStreamingSelection selection,LatticeBrick brick)
    {
        int found=0;
        foreach(var request in selection.Requests)
            if(request.Brick==brick) { Check(request.Stride==1,"Wake support brick must already be fine"); found++; }
        Check(found==1,"Wake support brick is absent or duplicated");
    }

    private static void RequireWakeBodyInFineBrick(LooseBodySnapshot body,LatticeBrick brick)
    {
        var o=brick.Vertex(0,0,0); var p=body.State.Position; double r=body.Settings.Radius;
        Check(p.X-r>o.X && p.X+r<o.X+32 && p.Y-r>o.Y && p.Y+r<o.Y+32 && p.Z-r>o.Z && p.Z+r<o.Z+32,
            "Actual settled capsule escaped its proved fine support brick");
    }

    private struct WakeMetadataScratch
    {
        internal VolumePhysicsMeshRegion[] Destination;
        internal VolumePhysicsMeshRegionsResult Result;
    }

    private void CaptureWakeMetadata(VolumePhysicsMeshRegion[] destination,out int count)
    {
        var scratch=new WakeMetadataScratch { Destination=destination };
        var status=Terrain.ReadPhysicsTick(World.Publication.Committed.Read().Stamp,ref scratch,
            static(scoped VolumePhysicsRead read,ref WakeMetadataScratch s)=>s.Result=read.CopyMeshRegions(s.Destination));
        Check(status==VolumePhysicsReadStatus.Completed && scratch.Result.Status==VolumeQueryStatus.Clear,"Wake coherent metadata read");
        count=scratch.Result.Count;
    }

    // Required optional sink from the existing Drain loop. Null on normal plane/slope hosts; no delegate or global observer.
    private void ObserveWakeTerrainEvent(in VolumeStreamingEvent e)
    {
        var capture=_wakeCapture;
        if(capture is null) return;
        if(e.Sequence!=capture.LastEventSequence+1) capture.EventLedgerInvalid=true;
        capture.LastEventSequence=e.Sequence;
        int kind=(int)e.Kind;
        if(unchecked((uint)kind)>=(uint)capture.EventCounts.Length) { capture.EventLedgerInvalid=true; return; }
        capture.EventCounts[kind]++;
        if(e.Kind==VolumeEventKind.Admitted)
        {
            if(capture.AdmittedCount>=capture.AdmittedIds.Length) capture.EventLedgerInvalid=true;
            else capture.AdmittedIds[capture.AdmittedCount++]=e.Generation;
        }
    }

    private void CheckWakeAdmissionLedger(int expectedAdmissions)
    {
        var c=_wakeCapture!;
        Check(!c.EventLedgerInvalid && c.AdmittedCount==expectedAdmissions,"Wake admission journal missing, truncated or additional admission observed");
        Check(c.AdmittedIds[0]==c.InitialGeneration,"Wake initial admission identity");
        if(expectedAdmissions==2) Check(c.AdmittedIds[1]==c.EditGeneration,"Wake edit admission identity");
        Check(c.EventCounts[(int)VolumeEventKind.Backpressure]==0,"Wake fixture unexpectedly hit terrain backpressure");
    }

    internal void MeasureWakeQualification(WakeCaseReport report,CancellationToken cancellationToken)
    {
        var c=_wakeCapture ?? throw new InvalidOperationException("Separate wake fixture required");
        report.Role=c.IncludeDistant?"full128+896":"affected-only query-count control, run after full case";
        report.TotalBodies=c.TotalBodies; report.DistantBodies=c.TotalBodies-WakeAffectedCount;
        report.PublicationProfile=PublicationProfile; report.CorePublicationBackingBytes=PublicationBackingBytes;
        report.BootstrapTicks=BootstrapTicks; report.QuietBaselineVerified=QuietSleepersVerified;
        report.Rows=c.Rows; report.AffectedAfterEachTick=c.AffectedAfterTicks;
        report.ObservationBackingBytes=c.BackingBytes;
        report.Requests=c.Requests;
        report.InitialGeneration=c.InitialGeneration;
        report.InitialRequests=64;
        var before=World.Publication.Committed.Read().Stamp;
        Check(before.Kind==BarrierKind.BeginTick && Fleet.Statistics.Active==0 && Fleet.Statistics.Sleeping==c.TotalBodies,
            "Wake measurement must start with active capacity free in the existing open BeginTick");
        ulong revision=((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain.TerrainRevision;
        var brush=new VolumeBrushIntent(before.Tick,1,revision,new(-20,-20,12),new(-12,-12,20),VolumeBrushOperation.Remove);
        report.Brush=brush;
        Check(VolumeStreamingCoordinator.TryGetEditDependencies(brush,out var dependency) &&
            dependency.Minimum==new LatticeBrick(-1,-1,0) && dependency.Maximum==new LatticeBrick(-1,-1,0),"Wake edit dependency shape");
        Check(Terrain.SealEditTick(before.Tick,WakeDescriptor,[brush])==VolumeAdmission.Accepted,"Wake real edit sealing");
        frame?.Dispose(); frame=null;
        Terrain.ChangeView(Terrain.View.Frame,Terrain.View.RendererEpoch);
        Check(Terrain.ConfirmMask(Terrain.View),"Wake held-view mask");
        Check(Terrain.TryStageEdit(brush.Tick,brush.Id,c.Selection,WakeMeshLimit,c.Unit,out var edit)==VolumeAdmission.Accepted && edit is not null,
            "Wake real FirstEdit admission");
        using(edit)
        {
            c.EditGeneration=edit!.Generation;
            cancellationToken.ThrowIfCancellationRequested();
            Check(edit.Execute(cancellationToken),"Wake edit private build");
            // Real edits cannot commit at their readiness/mask tick. Close current BeginTick
            // unchanged, then use the existing Begin path and a later actual Core cut.
            Empty(tick,BarrierKind.CommitResults);
            Observer(World.Publication.Committed.Read().Stamp);
            Begin();
            var cut=Seal(tick,BarrierKind.CommitResults);
            var prepared=Terrain.TryPreparePublication(edit.Generation,cut,[]) ?? throw new InvalidOperationException("Wake edit cutoff/publication preparation");
            var outcome=World.Publication.Finalization.TryFinalize(prepared);
            Check(outcome.Status==BarrierStatus.Committed,"Wake edit Core publication");
            Observer(outcome.Stamp!.Value);
            var committedBrush=((VolumeWorldRoot)World.Publication.Committed.Read().Root).CommittedEdit;
            Check(committedBrush.HasValue && WakeSameBrush(committedBrush.Value,brush),"Wake actual committed edit receipt");
            report.EditCommit=outcome.Stamp.Value;
            frame=Terrain.TryRegisterFrame(edit.Generation,Terrain.View,2) ?? throw new InvalidOperationException("Wake edited frame");
        }
        Check(Terrain.TryReadEdit(brush.Tick,brush.Id,out var editStatus,out var editStamp) && editStatus==VolumeEditStatus.Committed &&
            editStamp==report.EditCommit,"Wake edit outcome must belong to the actual Core commit");
        Check(Terrain.AcknowledgeFrame(frame),"Wake edited frame acknowledgement");
        Begin();
        CaptureWakeMetadata(c.AfterRegions,out c.AfterRegionCount);
        Check(c.AfterRegionCount==8,"Wake edited metadata count");
        // Metadata is copied only. Its record equality is deliberately postponed until AFTER all four measured ticks.
        CheckWakeAdmissionLedger(expectedAdmissions:2);
        report.EditGeneration=c.EditGeneration;
        report.EditRequests=64;
        long density=c.Source.DensityCalls, material=c.Source.MaterialCalls;
        report.SourceDensityCallsBeforePhysics=density;
        report.SourceMaterialCallsBeforePhysics=material;
#if WP18_COLLISION_WORK_DIAGNOSTIC
        // Attach after bootstrap/edit, without warming first edited Prepare or record equality.
        var allocationTrace = new LooseBodyWakeAllocationTrace();
        var allocationRows = new LooseBodyWakeAllocationSnapshot[4];
        Fleet.WakeAllocationTrace = allocationTrace;
        report.AllocationPhaseRows = allocationRows;
#endif
        int previousActive=0;
        for(int row=0;row<4;row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attempt=World.Publication.Committed.Read().Stamp;
            var terrain=((VolumeWorldRoot)World.Publication.Committed.Read().Root).Terrain;
            Check(attempt.Kind==BarrierKind.BeginTick && terrain.Generation==c.EditGeneration && terrain.TerrainRevision==revision+1,
                "Wake tick must use the exact edited current publication");
            Check(!Terrain.Statistics.MovementHeld && frame is not null && Terrain.IsCurrentFrame(frame),"Wake valid coverage/frame required");
            ulong previousSequence=Fleet.Publication.Sequence;
#if WP18_COLLISION_WORK_DIAGNOSTIC
            allocationTrace.Reset(); // Outside both original GC/QPC brackets.
#endif
            long fullBefore=GC.GetAllocatedBytesForCurrentThread();
            long start=Stopwatch.GetTimestamp();
#if WP18_COLLISION_WORK_DIAGNOSTIC
            LooseBodyFleetStatistics stats;
            double fullNs;
            long fullBytes;
            try
            {
                stats=Advance(enforceWorkload:false);
                fullNs=Stopwatch.GetElapsedTime(start).TotalNanoseconds;
                fullBytes=GC.GetAllocatedBytesForCurrentThread()-fullBefore;
                allocationTrace.Values.AdvanceAfter = fullBefore + fullBytes;
                allocationTrace.Values.AdvanceCounterComplete = true;
            }
            finally
            {
                // Preserve reached marks even when Advance throws. No replacement end-counter read:
                // incomplete raw endpoints stay absent and the original exception propagates unchanged.
                allocationRows[row] = allocationTrace.Values;
                allocationRows[row].AdvanceBefore = fullBefore;
                report.AllocationPhaseAttemptedTicks = row + 1;
            }
#else
            var stats=Advance(enforceWorkload:false);
            double fullNs=Stopwatch.GetElapsedTime(start).TotalNanoseconds;
            long fullBytes=GC.GetAllocatedBytesForCurrentThread()-fullBefore;
#endif
            c.Rows[row]=new(row+1,attempt,Fleet.Publication.Stamp,terrain,stats,0,0,0,
                PrepareAllocatedBytes,PrepareNanoseconds,fullNs,fullBytes,c.Source.DensityCalls,c.Source.MaterialCalls,c.AdmittedCount);
            report.CompletedTicks=row+1; // Preserve this raw row even if a subsequent assertion fails.
#if WP18_COLLISION_WORK_DIAGNOSTIC
            ValidateWakeAllocationMarks(allocationRows[row], PrepareAllocatedBytes);
#endif
            int expectedActive=(row+1)*32;
            Check(Fleet.Publication.Sequence==previousSequence+1 && Fleet.Publication.Stamp.Tick==attempt.Tick &&
                Fleet.Publication.Stamp.Kind==BarrierKind.CommitResults,"Wake accepted Core adoption identity");
            Check(stats.Bodies==c.TotalBodies && stats.Active==expectedActive && stats.Sleeping==c.TotalBodies-expectedActive &&
                stats.WakeDebt==WakeAffectedCount-expectedActive && stats.WakeRechecks==32,"Wake32 eligible bodies per tick with available capacity");
            Check(stats.HeldBodies==0 && stats.CachedHolds==0,"Wake must not credit held/cached failures as progress");
            Check(stats.Sweeps>=previousActive+32 && stats.Sweeps<=2*(previousActive+32),"Wake per-body logical sweep ceiling");
            int newlyActive=0, cumulative=0, distantUnchanged=0;
            foreach(var body in Snapshot.AsSpan(0,c.TotalBodies))
            {
                int slot=body.Id.Slot;
                Check(slot is >=0 and <LooseBodyFleet.Capacity && body.Id==c.BeforeBySlot[slot].Id,"Wake stable body identity");
                int ordinal=c.AffectedOrdinal[slot];
                if(ordinal>=0)
                {
                    bool active=!body.State.Sleeping;
                    if(active && !c.WasActive[slot]) { newlyActive++; c.WasActive[slot]=true; }
                    Check(active || !c.WasActive[slot],"Woken bodies cannot be counted again after resleeping");
                    if(active)
                    {
                        cumulative++;
                        var prior=row==0?c.BeforeBySlot[slot]:c.AffectedAfterTicks[(row-1)*WakeAffectedCount+ordinal];
                        Check(!LooseBodyFailedStepKey.SameState(body.State,prior.State),"Successful active wake must adopt an actual state change");
                    }
                    Check(body.RequiredTerrainRevision==revision+1 && body.WakePending==!active,"Wake revision-bound debt");
                    Check(!active || body.LastStatus is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact,"Wake requires actual successful query");
                    c.AffectedAfterTicks[row*WakeAffectedCount+ordinal]=body;
                }
                else
                {
                    Check(WakeSameSnapshotBits(body,c.BeforeBySlot[slot]) && body.State.Sleeping && !body.WakePending,
                        "Distant sleeper state/debt changed");
                    distantUnchanged++;
                }
            }
            Check(newlyActive==32 && cumulative==expectedActive && distantUnchanged==report.DistantBodies,"Wake observed affected/distant identities");
            Check(c.Source.DensityCalls==density && c.Source.MaterialCalls==material,"Physics induced terrain sampling");
            CheckWakeAdmissionLedger(expectedAdmissions:2);
            c.Rows[row]=c.Rows[row] with { NewlyActiveAffected=newlyActive,CumulativeActiveAffected=cumulative,DistantUnchanged=distantUnchanged };
            previousActive=stats.Active;
        }
#if WP18_COLLISION_WORK_DIAGNOSTIC
        Fleet.WakeAllocationTrace = null;
#endif
        report.InitialAffected=new LooseBodySnapshot[WakeAffectedCount];
        for(int i=0;i<WakeAffectedCount;i++) report.InitialAffected[i]=c.BeforeBySlot[c.Ids[i].Slot];
        VerifyWakeChangedRegionsAfterMeasurement(c,report);
        report.SourceDensityCallsAfterPhysics=c.Source.DensityCalls;
        report.SourceMaterialCallsAfterPhysics=c.Source.MaterialCalls;
        report.SourceDensityCallsDuringPhysics=c.Source.DensityCalls-density;
        report.SourceMaterialCallsDuringPhysics=c.Source.MaterialCalls-material;
        report.AdmittedGenerations=c.AdmittedCount;
        report.AdmittedIds=c.AdmittedIds.ToArray();
        report.EventCounts=c.EventCounts.ToArray();
        report.EventSequenceComplete=!c.EventLedgerInvalid;
        report.OriginalPrepareBytes=c.Rows.Sum(r=>r.RawPrepareAllocatedBytes);
        report.FunctionalCaseStatus="PASSED";
        report.OriginalPrepareCounterStatus=c.Rows.All(r=>r.RawPrepareAllocatedBytes==0)?"PASSED":"CHANGES REQUIRED";
    }

#if WP18_COLLISION_WORK_DIAGNOSTIC
    private static void ValidateWakeAllocationMarks(LooseBodyWakeAllocationSnapshot row, long rawPrepareDelta)
    {
        Check(row.RawPrepareCounterStarted && row.RawPrepareCounterComplete && row.AdvanceCounterComplete,
            "Wake successful row requires completed original counters");
        const uint mandatory = (1U << 0) | (1U << 1) | (1U << 2) | (1U << 3) |
            (1U << 7) | (1U << 8) | (1U << 9) | (1U << 10);
        Check((row.Presence & mandatory) == mandatory && (row.Presence >> 11) == 0, "Wake allocation mark presence");
        uint comparisons = row.Presence & ((1U << 4) | (1U << 5));
        Check(comparisons == 0 || comparisons == ((1U << 4) | (1U << 5)), "Wake contains mark pair");
        Check(comparisons == 0 || (row.Presence & (1U << 6)) != 0, "Wake changed-terrain touch mark");
        Check(row.RawPrepareAfter - row.RawPrepareBefore == rawPrepareDelta, "Wake original Prepare delta preserved");
        long previous = row.AdvanceBefore;
        Ordered(row.RawPrepareBefore);
        Ordered(row.PrepareEntry); Ordered(row.BeforeMeshCopy); Ordered(row.AfterMeshCopy);
        Ordered(row.BeforeMetadataComparisons);
        if ((row.Presence & (1U << 4)) != 0) Ordered(row.AfterFirstContains);
        if ((row.Presence & (1U << 5)) != 0) Ordered(row.AfterSecondContains);
        if ((row.Presence & (1U << 6)) != 0) Ordered(row.AfterTouchWork);
        Ordered(row.AfterTerrainStage); Ordered(row.AfterStepBodies); Ordered(row.AfterProposalIndex);
        Ordered(row.PrepareReturn); Ordered(row.RawPrepareAfter); Ordered(row.AdvanceAfter);
        void Ordered(long raw)
        {
            Check(raw >= previous, "Wake raw allocation counter ordering (no subtraction/correction)");
            previous = raw;
        }
    }

#endif
    private static void VerifyWakeChangedRegionsAfterMeasurement(WakeCapture c,WakeCaseReport report)
    {
        // First record equality on these diagnostic copies occurs here, after the measured first-edit path.
        Check(c.BeforeRegionCount==8 && c.AfterRegionCount==8,"Wake actual metadata coverage");
        Check(c.BeforeRegions[0].Origin==new LatticeCoordinate(-64,-64,-32) && c.AfterRegions[0].Origin==c.BeforeRegions[0].Origin,
            "Wake predicted mesh0 canonical origin");
        Check(c.BeforeRegions[0]!=c.AfterRegions[0],"Real brush did not alter predicted geometry");
        for(int i=1;i<8;i++) Check(c.BeforeRegions[i]==c.AfterRegions[i],"Unexpected changed mesh region; do not silently exclude it");
        int affected=0,distant=0;
        foreach(var before in c.BeforeBySlot)
        {
            if(before.Id.Generation==0) continue;
            bool overlaps=WakeFootprintOverlaps(before,c.BeforeRegions[0]) || WakeFootprintOverlaps(before,c.AfterRegions[0]);
            if(c.AffectedOrdinal[before.Id.Slot]>=0) { Check(overlaps,"Affected body outside actual changed-region union"); affected++; }
            else { Check(!overlaps,"Distant body intersects actual changed-region union"); distant++; }
        }
        Check(affected==WakeAffectedCount && distant==c.TotalBodies-WakeAffectedCount,"Wake changed-region population");
        report.ChangedRegionIndices=[0];
        report.BeforeRegions=c.BeforeRegions.AsSpan(0,8).ToArray();
        report.AfterRegions=c.AfterRegions.AsSpan(0,8).ToArray();
        report.ActualAffectedFootprints=affected;
        report.ActualDistantFootprints=distant;
    }

    private static bool WakeSameBrush(VolumeBrushIntent a,VolumeBrushIntent b) =>
        a.Tick==b.Tick && a.Id==b.Id && a.ExpectedRevision==b.ExpectedRevision && a.Operation==b.Operation && a.Material==b.Material &&
        a.Minimum.X==b.Minimum.X && a.Minimum.Y==b.Minimum.Y && a.Minimum.Z==b.Minimum.Z &&
        a.Maximum.X==b.Maximum.X && a.Maximum.Y==b.Maximum.Y && a.Maximum.Z==b.Maximum.Z;

    private static bool WakeFootprintOverlaps(LooseBodySnapshot body,VolumePhysicsMeshRegion region)
    {
        double halo=body.Settings.Radius+2*WakeDescriptor.CellSizeMeters;
        var p=body.State.Position;
        return p.X+halo>=region.Minimum.X && p.X-halo<=region.Maximum.X &&
            p.Y+halo>=region.Minimum.Y && p.Y-halo<=region.Maximum.Y &&
            p.Z+halo>=region.Minimum.Z && p.Z-halo<=region.Maximum.Z;
    }

    internal static bool WakeSameSnapshotBits(LooseBodySnapshot a,LooseBodySnapshot b) =>
        a.Id==b.Id && LooseBodyFailedStepKey.SameState(a.State,b.State) &&
        BitConverter.DoubleToInt64Bits(a.Settings.Radius)==BitConverter.DoubleToInt64Bits(b.Settings.Radius) &&
        BitConverter.DoubleToInt64Bits(a.Settings.Friction)==BitConverter.DoubleToInt64Bits(b.Settings.Friction) &&
        BitConverter.DoubleToInt64Bits(a.Settings.Restitution)==BitConverter.DoubleToInt64Bits(b.Settings.Restitution) &&
        a.RequiredTerrainRevision==b.RequiredTerrainRevision && a.WakePending==b.WakePending && a.LastStatus==b.LastStatus;

    internal void ReleaseWakeQualification(WakeCaseReport report)
    {
        try
        {
            frame?.Dispose(); frame=null;
            Terrain.Stop();
            var released=Terrain.Statistics;
            report.OwnerReleaseVerified=released.Generations==0 && released.Readers==0 && released.Used.CpuBytes==0;
        }
        finally { Dispose(); }
    }

    private sealed class WakeSource : IPlanetBrickSource
    {
        private long _densityCalls,_materialCalls;
        public PlanetDescriptor Descriptor=>WakeDescriptor;
        public long DensityCalls=>Interlocked.Read(ref _densityCalls);
        public long MaterialCalls=>Interlocked.Read(ref _materialCalls);
        public long SampleDensity(LatticeCoordinate p)
        {
            Interlocked.Increment(ref _densityCalls);
            // Match the existing edit contract: +/-128 is half a cell in Q8 density units.
            // Positive scaling preserves the original two-face zero surface and its baseline edge weights.
            // The unscaled v1 fixture instead juxtaposed a 128-unit edit with a one-unit-per-cell field.
            return checked((p.Z+Math.Abs(checked(p.X+p.Y))-48)*PlanetDensityField.UnitsPerCell);
        }
        public ushort SampleMaterial(LatticeCoordinate p) { Interlocked.Increment(ref _materialCalls); return 1; }
    }

    private sealed class WakeCapture
    {
        internal readonly WakeSource Source;
        internal readonly VolumeStreamingSelection Selection;
        internal readonly bool IncludeDistant;
        internal int TotalBodies=>WakeAffectedCount+(IncludeDistant?WakeDistantCount:0);
        internal VolumeResources Unit;
        internal readonly LooseBodyId[] Ids=new LooseBodyId[WakeAffectedCount+WakeDistantCount];
        internal readonly LooseBodyId[] ExpectedBySlot=new LooseBodyId[LooseBodyFleet.Capacity];
        internal readonly int[] AffectedOrdinal=new int[LooseBodyFleet.Capacity];
        internal readonly bool[] WasActive=new bool[LooseBodyFleet.Capacity];
        internal readonly LooseBodySnapshot[] BeforeBySlot=new LooseBodySnapshot[LooseBodyFleet.Capacity];
        internal readonly LooseBodySnapshot[] AffectedAfterTicks=new LooseBodySnapshot[4*WakeAffectedCount];
        internal readonly VolumePhysicsMeshRegion[] BeforeRegions=new VolumePhysicsMeshRegion[VolumePhysicsRead.MaximumMeshRegions];
        internal readonly VolumePhysicsMeshRegion[] AfterRegions=new VolumePhysicsMeshRegion[VolumePhysicsRead.MaximumMeshRegions];
        internal readonly WakeTickObservation[] Rows=new WakeTickObservation[4];
        internal readonly ulong[] AdmittedIds=new ulong[2];
        internal readonly long[] EventCounts=new long[(int)VolumeEventKind.CheckpointCaptured+1];
        internal readonly VolumeMeshRequest[] Requests;
        internal int BeforeRegionCount,AfterRegionCount,AdmittedCount;
        internal ulong InitialGeneration,EditGeneration,LastEventSequence;
        internal bool EventLedgerInvalid;
        // Capture/source object allowance plus owned array payload/headers. Shared terrain selection/descriptor,
        // existing host Snapshot/previous buffers and post-measurement report copies remain separate.
        internal long BackingBytes=>512+ArrayStorage(Ids)+ArrayStorage(ExpectedBySlot)+ArrayStorage(AffectedOrdinal)+ArrayStorage(WasActive)+ArrayStorage(BeforeBySlot)+
            ArrayStorage(AffectedAfterTicks)+ArrayStorage(BeforeRegions)+ArrayStorage(AfterRegions)+ArrayStorage(Rows)+
            ArrayStorage(AdmittedIds)+ArrayStorage(EventCounts)+ArrayStorage(Requests);
        private static long ArrayStorage<T>(T[] a) where T:struct => checked(32L+(((long)a.Length*Unsafe.SizeOf<T>()+7)&~7L));
        internal WakeCapture(WakeSource source,VolumeStreamingSelection selection,bool includeDistant)
        {
            Source=source; Selection=selection; IncludeDistant=includeDistant;
            Requests=selection.Requests.ToArray();
            Array.Fill(AffectedOrdinal,-1);
        }
    }
}

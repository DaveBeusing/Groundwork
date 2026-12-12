using Groundwork.Core;
using Groundwork.Jobs;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal sealed partial class FleetHost
{
    private SynchronousReadBatchRegistration? _batchRegistration;
    private JobScheduler? _batchScheduler;
    private BatchBridge? _batchBridge;
    private bool _batchStopped;
    // Instance-local private proof injection; no production caller can supply a release witness.
    private bool _proofThrowAfterRealOuterReturn;
    private ProofOuterReleaseWitness _proofOuterReleaseWitness;
    private readonly record struct ProofOuterReleaseWitness(BatchBridge? Bridge,ulong Generation,
        BarrierStamp Stamp,LooseBodyFleetProposal Proposal);
    internal bool UsesActualBatch => _batchBridge is not null;
    internal SynchronousLaneObservation BatchLaneObservation(int lane) =>
        (_batchBridge ?? throw new InvalidOperationException("Serial host has no resident lanes")).Batch.ReadLaneObservation(lane);
    internal long LastBatchDispatchJoinTicks => _batchBridge?.LastDispatchJoinTicks ?? 0;
    internal long BatchDispatches => _batchBridge?.Dispatches ?? 0;

    private void StartBatchExperiment(bool allocationPositiveControl,bool tailOnly)
    {
        var adapter=Fleet.CreateBatchAdapter(Terrain);
        var bridge=new BatchBridge(adapter,allocationPositiveControl,tailOnly);
        var registration=_batchRegistration ?? throw new InvalidOperationException("Missing early Core registration");
        _batchScheduler=JobScheduler.CreateWithSynchronousBatch(World.Publication.Committed.Read().Stamp.World,
            new(8,4),World.Publication.Execution,new NoBatchInputs(),World.Ownership,World.Reporter,clock,
            new Dictionary<JobHandlerId,JobHandler>(),null,registration,bridge,out var batch);
        bridge.Batch=batch;
        _batchBridge=bridge; // Preserve ownership even if partial startup must remain retained.
        _batchRegistration=null; // Custody transferred to the trusted Jobs factory.
        if(allocationPositiveControl) Check(batch.TryEnableAllocationPositiveControl(),"Batch tail positive control initialization");
        var opened=World.Publication.Phases.TryOpen(World.Publication.Committed.Read().Stamp,TickPhase.Gameplay);
        Check(opened.Status==JobPhaseOpenStatus.Opened && opened.Phase is not null,"Authenticated resident bootstrap phase");
        try { Check(batch.TryStart(opened.Phase!,World.CreateBorrowedDrainDeadline())==SynchronousBatchStartStatus.Started,"Both resident loops ready"); }
        finally { World.Publication.Phases.Close(opened.Phase!); }
    }

    private VolumePhysicsReadStatus PrepareBatchTick(ref (LooseBodyFleet Fleet,LooseBodyFleetProposal Proposal) result)
    {
        var bridge=_batchBridge!;
        bridge.Deadline=World.CreateBorrowedDrainDeadline();
        bridge.PrepareSucceeded=false;
        var state=new BatchOwnerReadState { Fleet=Fleet,Bridge=bridge };
        var status=VolumePhysicsReadStatus.StaleTick;
        bool outerReadReturned=false,keep=false;
        var settled=SynchronousBatchStatus.Invalid;
        Exception? cleanupFailure=null;
        try
        {
            status=ReadOuterBatchWithPrivateProofWrapper(ref state);
            outerReadReturned=true;
            bridge.PrepareSucceeded=status==VolumePhysicsReadStatus.Completed && state.Prepared && state.Failure is null;
        }
        catch(Exception infrastructureFailure)
        {
            // No established outer-read release: keep the handle, pin and Fleet backing fence.
            bridge.Adapter.RetainIncompleteOuterRead();
            try { bridge.Batch.RequestAbort(bridge.Cleanup); }
            catch(Exception abortFailure)
            { throw new AggregateException("OuterReadInfrastructureIncomplete: abort also failed",infrastructureFailure,abortFailure); }
            throw new InvalidOperationException("OuterReadInfrastructureIncomplete: custody retained",infrastructureFailure);
        }
        finally
        {
            if(outerReadReturned)
            {
                try
                {
                    settled=bridge.Batch.CompleteAfterOuterRead(ref bridge.Cleanup,bridge.PrepareSucceeded);
                    keep=bridge.PrepareSucceeded && settled==SynchronousBatchStatus.Succeeded;
                    if(settled!=SynchronousBatchStatus.Incomplete)
                    {
                        Check(bridge.Adapter.ReleaseAfterOuterRead(),"Batch adapter producers released");
                        if(!keep && state.Proposal.IsValid) Fleet.Cancel(state.Proposal);
                    }
                }
                catch(Exception failure) { cleanupFailure=failure; keep=false; }
            }
        }
        // Report only after the finally; never replace the original preparation cause.
        if(cleanupFailure is not null)
        {
            var original=state.Failure ?? bridge.Adapter.Failure;
            if(original is not null) throw new AggregateException("Batch preparation and cleanup failed",original,cleanupFailure);
            throw new InvalidOperationException("Batch cleanup failed: custody not asserted released",cleanupFailure);
        }
        if(!keep) throw new InvalidOperationException($"Batch preparation failed ({settled}); no serial fallback credited",state.Failure ?? bridge.Adapter.Failure);
        result.Proposal=state.Proposal;
        return status;
    }

    private struct BatchOwnerReadState
    {
        internal LooseBodyFleet Fleet;
        internal BatchBridge Bridge;
        internal LooseBodyFleetProposal Proposal;
        internal bool Prepared;
        internal Exception? Failure;
    }
    private VolumePhysicsReadStatus ReadOuterBatchWithPrivateProofWrapper(ref BatchOwnerReadState state)
    {
        var status=Terrain.ReadPhysicsTick(World.Publication.Committed.Read().Stamp,ref state,
            static(scoped VolumePhysicsRead terrain,ref BatchOwnerReadState local)=>
            {
                try
                {
                    local.Prepared=local.Fleet.PrepareBatch(terrain,local.Bridge.Adapter,local.Bridge,out local.Proposal);
                    if(local.Bridge.ProofCallbackFailure is { } failure) throw failure;
                }
                catch(Exception failure) { local.Failure=failure; local.Prepared=false; }
            });
        if(_proofThrowAfterRealOuterReturn)
        {
            Check(state.Bridge.Cleanup.IsValid,"Private proof requires a real admitted batch");
            // Actual method returned AFTER its real finally. Only this private proof wrapper
            // records that fact, then deliberately hides it from ordinary orchestration.
            _proofOuterReleaseWitness=new(state.Bridge,state.Bridge.Cleanup.Generation,
                World.Publication.Committed.Read().Stamp,state.Proposal);
            throw new InvalidOperationException("Private proof: deliberate post-return wrapper fault");
        }
        return status;
    }

    internal sealed record OuterReadFailureProof(bool DeliberatePostReturnFault,bool FaultObserved,
        bool RealReturnWitness,bool PinRetentionObserved,bool SerialRefused,bool CompositionRefused,
        bool NoAdoption,bool CleanupProved,bool Passed);

    internal OuterReadFailureProof ProveOuterReadFailureGuard(bool deliberatePostReturnFault)
    {
        var bridge=_batchBridge ?? throw new InvalidOperationException("Real opt-in batch host required");
        var beforePublication=Fleet.Publication; var beforeStatistics=Fleet.Statistics;
        var before=new LooseBodySnapshot[LooseBodyFleet.Capacity]; var after=new LooseBodySnapshot[LooseBodyFleet.Capacity];
        Check(Fleet.CopySnapshot(beforePublication,before,out int beforeCount),"Proof before snapshot");
        _proofThrowAfterRealOuterReturn=deliberatePostReturnFault;
        if(!deliberatePostReturnFault) bridge.ProofCallbackFailure=new InvalidOperationException("Private scoped callback fault");
        bool fault=false,pin=false,serialRefused=false,compositionRefused=false,cleanupProved=false;
        try { Advance(); }
        catch(InvalidOperationException) { fault=true; }
        Check(fault,"Expected injected outer preparation failure");
        bool noAdoption=Fleet.Publication==beforePublication && Fleet.Statistics==beforeStatistics &&
            Fleet.CopySnapshot(Fleet.Publication,after,out int afterCount) && beforeCount==afterCount &&
            before.AsSpan(0,beforeCount).SequenceEqual(after.AsSpan(0,afterCount));
        Check(noAdoption,"Neither injected fault may adopt bodies or statistics");
        var stamp=World.Publication.Committed.Read().Stamp;
        var request=new BarrierRequest(stamp,stamp.Tick,BarrierKind.CommitResults);
        var drain=World.Publication.Borrow.CloseAndDrainAsync(request,World.CreateBorrowedDrainDeadline());
        if(!drain.IsCompletedSuccessfully) throw new InvalidOperationException("Value drain proof must be synchronous");
        var drainResult=drain.Result;
        if(deliberatePostReturnFault)
        {
            Check(bridge.Cleanup.IsValid && bridge.Adapter.HasCustody,"Unproved outer return must retain pin and Fleet backing");
            pin=drainResult==BorrowDrainStatus.AllocatingFallbackRequired;
            Check(pin,"Existing Core drain must observe the still-live pin");
            var serial=(Fleet,Prepared:true);
            Check(Terrain.ReadPhysicsTick(stamp,ref serial,
                static(scoped VolumePhysicsRead read,ref (LooseBodyFleet Fleet,bool Prepared) local)=>
                { local.Prepared=local.Fleet.Prepare(read,out _); })==VolumePhysicsReadStatus.Completed,"Serial refusal read");
            serialRefused=!serial.Prepared;
            try { Fleet.CreateBatchAdapter(Terrain); }
            catch(InvalidOperationException) { compositionRefused=true; }
            Check(serialRefused && compositionRefused,"Held Fleet backing cannot be reused or duplicated");
            var witness=_proofOuterReleaseWitness;
            Check(ReferenceEquals(witness.Bridge,bridge) && witness.Generation!=0 &&
                witness.Generation==bridge.Cleanup.Generation && witness.Stamp==stamp,
                "Only the private actual-return witness can clean this deliberate wrapper fault");
            Check(!witness.Proposal.IsValid || !Fleet.Cancel(witness.Proposal),"Custody blocks pending-token reset too");
            // This cleanup is EXCLUSIVELY for the private wrapper's witnessed real return.
            // A genuinely unproved acquisition/release failure never creates this witness.
            var settled=bridge.Batch.CompleteAfterOuterRead(ref bridge.Cleanup,false);
            Check(settled!=SynchronousBatchStatus.Incomplete && settled!=SynchronousBatchStatus.Invalid &&
                !bridge.Cleanup.IsValid,"Witnessed proof cleanup must actually release Core custody");
            Check(bridge.Adapter.ReleaseAfterOuterRead(),"Witnessed proof producers joined");
            if(witness.Proposal.IsValid) Check(Fleet.Cancel(witness.Proposal),"Discard witnessed provisional proposal");
            _proofOuterReleaseWitness=default; _proofThrowAfterRealOuterReturn=false;
            var releasedDrain=World.Publication.Borrow.CloseAndDrainAsync(request,World.CreateBorrowedDrainDeadline());
            cleanupProved=releasedDrain.IsCompletedSuccessfully && releasedDrain.Result==BorrowDrainStatus.Drained && !bridge.Adapter.HasCustody;
        }
        else
        {
            cleanupProved=drainResult==BorrowDrainStatus.Drained && !bridge.Cleanup.IsValid && !bridge.Adapter.HasCustody;
        }
        Check(cleanupProved,"Real drain and adapter state must confirm final release");
        return new(deliberatePostReturnFault,fault,deliberatePostReturnFault,pin,serialRefused,
            compositionRefused,noAdoption,cleanupProved,true);
    }

    internal void StopBatchExperiment()
    {
        if(_batchStopped) return;
        var bridge=_batchBridge;
        if(bridge is not null)
        {
            var deadline=World.CreateBorrowedDrainDeadline();
            bridge.Batch.StopAsync(deadline).AsTask().GetAwaiter().GetResult();
            _batchScheduler!.StopAsync(deadline).AsTask().GetAwaiter().GetResult();
            while(!bridge.Batch.TryDispose())
            {
                if(deadline.GetRemainingForSettlement(clock)==TimeSpan.Zero)
                    throw new InvalidOperationException("Resident settlement is incomplete; custody retained");
                Thread.Yield();
            }
            _batchStopped=true;
        }
        else if(_batchRegistration is not null)
        { Check(_batchRegistration.TryDispose(),"Unbound batch registration release"); _batchStopped=true; }
    }

    private sealed class NoBatchInputs : IJobInputSource
    {
        public JobInputCapture TryCapture(in JobInputRequest request)=>new(JobInputCaptureStatus.InvalidPermit,null);
    }
    private sealed class BatchBridge : ISynchronousJobBatchSource,ILooseBodyBatchDispatcher
    {
        private readonly LaneCancellation[] _cancellations=[new(),new()];
        private readonly bool _positive,_sourcePositive,_tailOnly;
        internal readonly LooseBodyFleet.BatchAdapter Adapter;
        internal SynchronousJobBatch Batch=null!;
        internal RuntimeDeadline Deadline;
        internal SynchronousBatchCompletion Cleanup;
        internal bool PrepareSucceeded;
        internal Exception? ProofCallbackFailure;
        internal long LastDispatchJoinTicks,Dispatches;
        internal BatchBridge(LooseBodyFleet.BatchAdapter adapter,bool positive,bool tailOnly) { Adapter=adapter; _positive=positive; _sourcePositive=positive && !tailOnly; _tailOnly=tailOnly; }
        public bool Execute(BarrierStamp stamp,Guid collisionIdentity,int count)
        {
            if(_positive && !_tailOnly) GC.KeepAlive(new byte[64]);
            long before=System.Diagnostics.Stopwatch.GetTimestamp();
            var status=Batch.TryExecute(new(stamp,collisionIdentity),count,Deadline,ref Cleanup);
            if(_positive && _tailOnly) GC.KeepAlive(new byte[64]);
            LastDispatchJoinTicks=System.Diagnostics.Stopwatch.GetTimestamp()-before;
            if(status==SynchronousBatchStatus.Succeeded) Dispatches++;
            return status==SynchronousBatchStatus.Succeeded;
        }
        public SynchronousLaneOutcome ExecuteLane(in SynchronousLaneRequest request,ISynchronousBatchCancellation cancellation)
        {
            if((uint)request.Lane>=2) return SynchronousLaneOutcome.Failed;
            var local=_cancellations[request.Lane]; local.Cancellation=cancellation;
            if(_sourcePositive) GC.KeepAlive(new byte[64]);
            var outcome=Adapter.ExecuteLane(request.Generation,request.Stamp,request.CollisionIdentity,
                request.Lane,request.FirstDescriptor,request.Count,local.Observe);
            local.Cancellation=null;
            if(outcome==LooseBodyBatchLaneOutcome.Failed && Adapter.LaneFailure(request.Lane) is { } failure)
                return SynchronousLaneOutcome.ReleasedFailure(failure);
            return outcome switch
            {
                LooseBodyBatchLaneOutcome.Succeeded=>SynchronousLaneOutcome.Succeeded,
                LooseBodyBatchLaneOutcome.Cancelled=>SynchronousLaneOutcome.Cancelled,
                LooseBodyBatchLaneOutcome.Failed=>SynchronousLaneOutcome.Failed,
                _=>SynchronousLaneOutcome.Incomplete,
            };
        }
        private sealed class LaneCancellation
        {
            internal ISynchronousBatchCancellation? Cancellation;
            internal readonly Func<bool> Observe;
            internal LaneCancellation()=>Observe=Read;
            private bool Read()=>Cancellation is null || Cancellation.IsCancellationRequested;
        }
    }
}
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
        var state=(Fleet,Bridge:bridge,Proposal:default(LooseBodyFleetProposal),Prepared:false);
        var status=VolumePhysicsReadStatus.StaleTick;
        Exception? originalFailure=null;
        try
        {
            status=Terrain.ReadPhysicsTick(World.Publication.Committed.Read().Stamp,ref state,
                static(scoped VolumePhysicsRead terrain,ref (LooseBodyFleet Fleet,BatchBridge Bridge,LooseBodyFleetProposal Proposal,bool Prepared) local)=>
                { local.Prepared=local.Fleet.PrepareBatch(terrain,local.Bridge.Adapter,local.Bridge,out local.Proposal); });
            bridge.PrepareSucceeded=status==VolumePhysicsReadStatus.Completed && state.Prepared;
        }
        catch(Exception error) { originalFailure=error; }
        finally
        {
            // This finally runs only AFTER the outer C02 method has returned through its reader release.
            var settled=bridge.Batch.CompleteAfterOuterRead(ref bridge.Cleanup,bridge.PrepareSucceeded);
            bool keep=bridge.PrepareSucceeded && settled==SynchronousBatchStatus.Succeeded;
            if(!keep && state.Proposal.IsValid) Fleet.Cancel(state.Proposal);
            if(settled!=SynchronousBatchStatus.Incomplete) Check(bridge.Adapter.ReleaseAfterOuterRead(),"Batch adapter producers released");
            if(!keep) throw new InvalidOperationException($"Batch preparation failed ({settled}); no serial fallback credited",originalFailure ?? bridge.Adapter.Failure);
        }
        result.Proposal=state.Proposal;
        return status;
    }

    internal void StopBatchExperiment()
    {
        if(_batchStopped) return;
        var bridge=_batchBridge;
        if(bridge is not null)
        {
            var deadline=World.CreateBorrowedDrainDeadline();
            bridge.Batch.StopAsync(deadline).GetAwaiter().GetResult();
            _batchScheduler!.StopAsync(deadline).GetAwaiter().GetResult();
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
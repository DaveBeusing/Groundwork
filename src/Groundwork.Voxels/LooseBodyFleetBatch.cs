using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Groundwork.Core;

namespace Groundwork.Voxels;

internal interface ILooseBodyBatchDispatcher
{
    bool Execute(BarrierStamp stamp,Guid collisionIdentity,int count);
}
internal enum LooseBodyBatchLaneOutcome { Succeeded=1, Cancelled, Failed, Incomplete }

public sealed partial class LooseBodyFleet
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct BatchBodyInput
    {
        internal LooseBodyId Id;
        internal LooseSphereState State;
        internal LooseSphereSettings Settings;
        internal VolumeQueryLimits Limits;
        internal int Slot,Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct BatchBodyOutput
    {
        internal LooseBodyId Id;
        internal LooseSphereStep Step;
        internal int Slot,CachedHolds,ExecutedSweeps,Complete;
    }

    internal BatchAdapter CreateBatchAdapter(VolumeStreamingCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        lock(_gate)
        {
            if(_pending.IsValid || BatchCustodyHeld || _batchAdapter is not null)
                throw new InvalidOperationException("Only one opt-in adapter may own this Fleet profile");
            if(_projectedContact)
                throw new InvalidOperationException("Projected contact is serial-only; the frozen batch profile keeps the original contact");
            if(Unsafe.SizeOf<BatchBodyInput>()!=152 || Unsafe.SizeOf<BatchBodyOutput>()!=136)
                throw new PlatformNotSupportedException("Frozen batch layouts do not match this runtime");
            return _batchAdapter=new(coordinator,_enableFailedStepCache,_enableCoherentCache,_failedSteps,_proposalFailedSteps,_proposalFailedStepTouched,
                _collisionCaches,_proposalCollisionCaches,_proposalCollisionCacheTouched);
        }
    }

    // Trusted Voxels adapter only: Jobs receives its role-bounded bridge, never these references.
    // These are the existing detached proposal arrays, not another cache or committed authority.
    internal sealed class BatchAdapter
    {
        private readonly VolumeStreamingCoordinator _coordinator;
        private readonly bool _failedCache,_coherentCache;
        private readonly FailedStepMemo[] _committedMemos,_memos;
        private readonly VolumeCollisionCoherentCache[] _committedCaches,_caches;
        private readonly bool[] _memoTouched,_touched;
        private readonly BatchBodyInput[] _inputs=new BatchBodyInput[MaximumActive];
        private readonly BatchBodyOutput[] _outputs=new BatchBodyOutput[MaximumActive];
        private readonly LaneState[] _lanes;
        private BarrierStamp _stamp;
        private VolumePublicationInfo _terrain;
        private Guid _nonce;
        private int _frozen;
        private long _generation;
        internal int Count { get; private set; }
        internal bool HasCustody => Volatile.Read(ref _frozen)!=0;
        // Called only by trusted orchestration after an unproved outer C02 failure.
        // This also fences failures before callback entry; no release is manufactured.
        internal void RetainIncompleteOuterRead()=>Interlocked.Exchange(ref _frozen,1);
        internal Exception? Failure => _lanes[0].Failure ?? _lanes[1].Failure;
        internal Exception? LaneFailure(int lane)=>_lanes[lane].Failure;
        internal const long ArrayBackingBytes=19_488+17_440;

        internal BatchAdapter(VolumeStreamingCoordinator coordinator,bool failedCache,bool coherentCache,
            FailedStepMemo[] committedMemos,FailedStepMemo[] memos,bool[] memoTouched,VolumeCollisionCoherentCache[] committedCaches,
            VolumeCollisionCoherentCache[] caches,bool[] touched)
        {
            _coordinator=coordinator; _failedCache=failedCache; _coherentCache=coherentCache;
            _committedMemos=committedMemos; _memos=memos; _memoTouched=memoTouched; _committedCaches=committedCaches; _caches=caches; _touched=touched;
            _lanes=[new(this),new(this)];
        }
        internal bool BelongsTo(FailedStepMemo[] memos,VolumeCollisionCoherentCache[] caches)
            => ReferenceEquals(memos,_memos) && ReferenceEquals(caches,_caches);
        internal bool Begin(scoped VolumePhysicsRead terrain)
        {
            if(Interlocked.CompareExchange(ref _frozen,1,0)!=0) return false;
            _stamp=terrain.Stamp; _terrain=terrain.Terrain; _nonce=terrain.CollisionIdentity;
            Count=0; _generation=0; Array.Clear(_outputs);
            foreach(var lane in _lanes) lane.Reset();
            return _nonce!=Guid.Empty;
        }
        internal bool Add(LooseBodyId id,LooseSphereState state,LooseSphereSettings settings,VolumeQueryLimits limits,int slot)
        {
            if(Count==MaximumActive || id.Generation==0 || id.Slot!=slot || (uint)slot>=Capacity ||
                Count>0 && _inputs[Count-1].Slot>=slot) return false;
            _inputs[Count++]=new() { Id=id,State=state,Settings=settings,Limits=limits,Slot=slot,
                Flags=(_failedCache?1:0)|(_coherentCache?2:0) };
            return true;
        }
        internal LooseBodyBatchLaneOutcome ExecuteLane(ulong generation,BarrierStamp stamp,Guid nonce,
            int lane,int first,int count,Func<bool> cancellation)
        {
            if((uint)lane>=2 || generation==0 || Volatile.Read(ref _frozen)!=1 || stamp!=_stamp || nonce!=_nonce ||
                first!=lane*64 || count!=Math.Min(64,Math.Max(0,Count-first))) return LooseBodyBatchLaneOutcome.Failed;
            long bits=unchecked((long)generation);
            long previous=Interlocked.CompareExchange(ref _generation,bits,0);
            if(previous!=0 && previous!=bits) return LooseBodyBatchLaneOutcome.Failed;
            var state=_lanes[lane];
            if(Interlocked.CompareExchange(ref state.Executing,1,0)!=0) return LooseBodyBatchLaneOutcome.Failed;
            if(generation<=state.LastGeneration)
            { Volatile.Write(ref state.Executing,0); return LooseBodyBatchLaneOutcome.Failed; }
            state.LastGeneration=generation; state.First=first; state.Count=count; state.Cancellation=cancellation;
            try
            {
                // Kernel exceptions are retained INSIDE the callback, allowing the C02 finally to run.
                state.ReadStatus=_coordinator.ReadPhysicsTick(stamp,ref state,
                    static(scoped VolumePhysicsRead read,ref LaneState local)=>local.Run(read));
                state.ReadReleased=true;
                if(state.ReadStatus!=VolumePhysicsReadStatus.Completed) state.Outcome=LooseBodyBatchLaneOutcome.Failed;
                return state.Outcome;
            }
            catch(Exception error)
            {
                state.Failure=error; state.Outcome=LooseBodyBatchLaneOutcome.Incomplete;
                return state.Outcome; // Never manufacture release evidence after infrastructure failure.
            }
            finally { if(state.ReadReleased) Volatile.Write(ref state.Executing,0); }
        }
        internal bool Validate()
        {
            if(Volatile.Read(ref _generation)==0) return false;
            foreach(var lane in _lanes)
                if(!lane.ReadReleased || lane.Executing!=0 || lane.Outcome!=LooseBodyBatchLaneOutcome.Succeeded ||
                    unchecked((long)lane.LastGeneration)!=_generation) return false;
            for(int i=0;i<Count;i++)
                if(_outputs[i].Complete!=1 || _outputs[i].Id!=_inputs[i].Id || _outputs[i].Slot!=_inputs[i].Slot) return false;
            return true;
        }
        internal BatchBodyOutput Output(int descriptor)=>_outputs[descriptor];
        // Caller invokes only after Jobs has joined and released the outer-read cleanup pin.
        internal bool ReleaseAfterOuterRead()
        {
            foreach(var lane in _lanes) if(Volatile.Read(ref lane.Executing)!=0) return false;
            Volatile.Write(ref _frozen,0); return true;
        }
        private sealed class LaneState(BatchAdapter owner)
        {
            internal ulong LastGeneration;
            internal int First,Count,Executing;
            internal bool ReadReleased;
            internal Func<bool>? Cancellation;
            internal Exception? Failure;
            internal VolumePhysicsReadStatus ReadStatus;
            internal LooseBodyBatchLaneOutcome Outcome;
            internal void Reset()
            { First=Count=0; ReadReleased=false; Cancellation=null; Failure=null; ReadStatus=default; Outcome=default; }
            internal void Run(scoped VolumePhysicsRead read)
            {
                try
                {
                    if(read.Stamp!=owner._stamp || read.Terrain!=owner._terrain || read.CollisionIdentity!=owner._nonce)
                    { Outcome=LooseBodyBatchLaneOutcome.Failed; return; }
                    for(int i=First;i<First+Count;i++)
                    {
                        if(Cancellation is null || Cancellation()) { Outcome=LooseBodyBatchLaneOutcome.Cancelled; return; }
                        ref readonly var input=ref owner._inputs[i];
                        int cached=0,executed=0;
                        var result=StepBodyKernel(input.Slot,input.Id,read,input.State,input.Settings,input.Limits,
                            owner._failedCache,owner._coherentCache,false,owner._committedMemos,owner._memos,owner._memoTouched,owner._committedCaches,
                            owner._caches,owner._touched,null,ref cached,ref executed,default
#if WP18_COLLISION_WORK_DIAGNOSTIC
                            , null
#endif
                        );
                        owner._outputs[i]=new() { Id=input.Id,Step=result,Slot=input.Slot,
                            CachedHolds=cached,ExecutedSweeps=executed,Complete=1 };
                    }
                    Outcome=Cancellation is null || Cancellation()?LooseBodyBatchLaneOutcome.Cancelled:LooseBodyBatchLaneOutcome.Succeeded;
                }
                catch(Exception error) { Failure=error; Outcome=LooseBodyBatchLaneOutcome.Failed; }
            }
        }
    }
}
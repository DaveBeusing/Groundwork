#if WP18_COLLISION_WORK_DIAGNOSTIC
namespace Groundwork.Voxels;

// Compile-only raw scalar observations; never a correction to original allocation counters.
internal struct LooseBodyWakeAllocationSnapshot
{
    public uint Presence;
    public bool RawPrepareCounterStarted, RawPrepareCounterComplete, AdvanceCounterComplete;
    public long AdvanceBefore, AdvanceAfter, RawPrepareBefore, RawPrepareAfter;
    public long PrepareEntry, BeforeMeshCopy, AfterMeshCopy, BeforeMetadataComparisons, AfterFirstContains, AfterSecondContains, AfterTouchWork, AfterTerrainStage, AfterStepBodies, AfterProposalIndex, PrepareReturn;
}

internal enum LooseBodyWakeAllocationMark { PrepareEntry, BeforeMeshCopy, AfterMeshCopy, BeforeMetadataComparisons, AfterFirstContains, AfterSecondContains, AfterTouchWork, AfterTerrainStage, AfterStepBodies, AfterProposalIndex, PrepareReturn }

internal sealed class LooseBodyWakeAllocationTrace
{
    internal LooseBodyWakeAllocationSnapshot Values;
    internal void Reset() => Values = default;
    internal void Mark(LooseBodyWakeAllocationMark mark)
    {
        long raw = GC.GetAllocatedBytesForCurrentThread();
        Values.Presence |= 1U << (int)mark;
        switch (mark)
        {
            case LooseBodyWakeAllocationMark.PrepareEntry: Values.PrepareEntry = raw; break;
            case LooseBodyWakeAllocationMark.BeforeMeshCopy: Values.BeforeMeshCopy = raw; break;
            case LooseBodyWakeAllocationMark.AfterMeshCopy: Values.AfterMeshCopy = raw; break;
            case LooseBodyWakeAllocationMark.BeforeMetadataComparisons: Values.BeforeMetadataComparisons = raw; break;
            case LooseBodyWakeAllocationMark.AfterFirstContains: Values.AfterFirstContains = raw; break;
            case LooseBodyWakeAllocationMark.AfterSecondContains: Values.AfterSecondContains = raw; break;
            case LooseBodyWakeAllocationMark.AfterTouchWork: Values.AfterTouchWork = raw; break;
            case LooseBodyWakeAllocationMark.AfterTerrainStage: Values.AfterTerrainStage = raw; break;
            case LooseBodyWakeAllocationMark.AfterStepBodies: Values.AfterStepBodies = raw; break;
            case LooseBodyWakeAllocationMark.AfterProposalIndex: Values.AfterProposalIndex = raw; break;
            case LooseBodyWakeAllocationMark.PrepareReturn: Values.PrepareReturn = raw; break;
        }
    }
}

public sealed partial class LooseBodyFleet
{
    internal LooseBodyWakeAllocationTrace? WakeAllocationTrace { get; set; }
}
#endif

namespace Groundwork.Rendering.Passes;

/// <summary>Caller permissions for pure declaration validation, not hardware support or runtime activation.</summary>
[Flags]
public enum RenderPlanCapabilities
{
    None = 0,
    UnorderedAccess = 1,
    ComputeDispatch = 2,
    IndexedIndirect = 4
}

public readonly record struct RenderDispatchExtent(uint X, uint Y, uint Z);

/// <summary>A bounded direct dispatch. Groups must exactly round WorkItems up by ThreadsPerGroup.</summary>
/// <remarks>The producer must guard excess invocations on each axis. Validation cannot inspect shaders,
/// prove write coverage, validate algorithms, or qualify execution. UAV access declarations may also be
/// used without Dispatch (for example by a graphics producer); their Coverage remains a producer obligation,
/// and absence of Dispatch provides no thread-coverage validation.</remarks>
public readonly record struct RenderComputeDispatch(
    RenderDispatchExtent Groups, RenderDispatchExtent ThreadsPerGroup, RenderDispatchExtent WorkItems);

/// <summary>Consumption of indexed draw arguments: five 32-bit fields per command, stride at least 20 bytes.</summary>
/// <remarks>Offsets and stride are four-byte aligned. The reserved argument envelope is MaxCommandCount
/// times Stride, including final padding. Optional count is one uint; runtime must clamp it to
/// MaxCommandCount. Whole-buffer inputs declare initialization and ordering; validation does not inspect bytes.</remarks>
public readonly record struct RenderIndexedIndirectDraw(
    RenderResourceId Arguments, ulong ArgumentOffset, uint Stride, uint MaxCommandCount,
    RenderResourceId? CountBuffer = null, ulong CountOffset = 0);

/// <summary>Ordered overlapping access involving UAV writes; the owner must realize appropriate UAV
/// synchronization or a state transition before AfterPass. This is not a recorded native barrier.</summary>
public readonly record struct RenderUavOrderingRequirement(
    RenderPassId BeforePass, RenderPassId AfterPass, RenderResourceId Resource);

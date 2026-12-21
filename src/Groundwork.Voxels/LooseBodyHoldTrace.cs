using Groundwork.Core;
using System.Runtime.CompilerServices;
[assembly: InternalsVisibleTo("Groundwork.LooseBodyPrototype")]
namespace Groundwork.Voxels;
internal struct HoldSweepTrace
{
    public VolumeCapsule Body;
    public PlanetVector Displacement;
    public double RemainingSeconds;
    public VolumeSweepResult Result;
    public string? ReturnReason;
    public int ProposalCount, Dropped;
    public bool Truncated;
}
internal struct HoldIterationTrace
{
    public int Sweep, Iteration, TriangleTests, Mesh, Triangle, TieCount, TransitionTieMesh, TransitionTieTriangle;
    public PlanetVector CurrentA, CurrentB, Normal, TriangleA, TriangleB, TriangleC;
    public bool NearestTransition;
    public double Fraction, Speed, Nearest, Advance, NextFraction;
    public string? ReturnReason;
}
internal struct HoldSeparatedRejection
{
    public bool Captured, HasEndpoints, HasThreshold, HasTriangle, HasProposal, HasNorm, HasBounds, HasMinimum;
    public string? Reason;
    public int Sweep, Mesh, Triangle, TriangleTests, TriangleBudget;
    public Guid CollisionIdentity;
    public VolumePublicationInfo Terrain;
    public double Fraction, Radius, Skin, Threshold, NormLow, NormHigh, MinimumLower;
    public PlanetVector OriginalA, OriginalB, MotionA, MotionB, Current, Last, TriangleA, TriangleB, TriangleC, Proposal;
    public double FirstA, FirstB, FirstC, LastA, LastB, LastC;
    public bool FirstAFinite, FirstBFinite, FirstCFinite, LastAFinite, LastBFinite, LastCFinite;
}
internal readonly record struct HoldExactSecondComparison(VolumeCapsule Body, PlanetVector Displacement,
    VolumeQueryLimits Limits, double Margin, VolumeSweepResult Result, bool Uncertain,
    BarrierStamp Stamp, VolumePublicationInfo Terrain, Guid CollisionIdentity);

/// <summary>Diagnostic value copies only. Allocated before borrowing; never retains terrain backing.</summary>
internal sealed class LooseBodyHoldTrace
{
    internal LooseBodyHoldTrace(bool replayBuffers = true)
    {
        if(replayBuffers) { AcceleratedReplay=new(false); ExhaustiveReplay=new(false); }
    }
    internal readonly LooseBodyHoldTrace? AcceleratedReplay, ExhaustiveReplay;
    internal readonly HoldSeparatedRejection[] SeparatedRejections = new HoldSeparatedRejection[2];
    internal readonly HoldSweepTrace[] Sweeps = new HoldSweepTrace[2];
    internal readonly HoldIterationTrace[] Iterations = new HoldIterationTrace[512];
    internal int SweepCount, IterationCount;
    // Diagnostic selector only; -1 retains the original all-body capture behavior.
    internal int TargetSlot=-1;
    internal bool Frozen, Overflow;
    internal bool CompareExactSecond;
    internal HoldExactSecondComparison? ExactSecondComparison;
    internal ulong Tick;
    internal double CellSizeMeters;
    internal LooseBodyId Body;
    internal Guid CollisionIdentity;
    internal BarrierStamp Stamp;
    internal VolumePublicationInfo Terrain;
    internal LooseSphereState Input;
    internal LooseSphereSettings Settings;
    internal VolumeQueryLimits Limits;
    internal LooseSphereStep Result;
    internal void Begin(LooseBodyId body, scoped VolumePhysicsRead terrain, LooseSphereState input,
        LooseSphereSettings settings, VolumeQueryLimits limits)
    {
        SweepCount=IterationCount=0; Overflow=false; ExactSecondComparison=null;
        Body=body; CollisionIdentity=terrain.CollisionIdentity; Stamp=terrain.Stamp; Terrain=terrain.Terrain;
        Input=input; Settings=settings; Limits=limits; CellSizeMeters=terrain.CellSizeMeters;
        Array.Clear(Sweeps); Array.Clear(Iterations); Array.Clear(SeparatedRejections);
    }
    internal void RecordSeparatedRejection(int sweep, in HoldSeparatedRejection value)
    {
        if ((uint)sweep >= (uint)SeparatedRejections.Length) { Overflow=true; return; }
        if (!SeparatedRejections[sweep].Captured) SeparatedRejections[sweep]=value;
    }
    internal void Iteration(HoldIterationTrace value)
    {
        if(IterationCount<Iterations.Length) Iterations[IterationCount++]=value; else Overflow=true;
    }
}

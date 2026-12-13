namespace Groundwork.Voxels;

// Caller-owned value transcripts; neither transcript grants movement/publication authority.
internal enum WalkingStageRole { Validation, InitialSupport, Horizontal, DestinationSupport, Fall, Clearance }
internal readonly record struct WalkingStageResult(VolumeQueryStatus? Status,double Fraction,PlanetVector Normal,
    int TriangleTests,bool IsTransition)
{
    internal static WalkingStageResult From(VolumeSweepResult result)=>
        new(result.Status,result.Fraction,result.Normal,result.TriangleTests,result.IsTransition);
}
internal readonly record struct WalkingStageObservation(WalkingStageRole Role,bool Reached,bool InputsAvailable,
    bool TerrainQueryInvoked,bool ExplicitEndpoints,VolumeCapsule Body,PlanetVector Displacement,PlanetVector EndA,PlanetVector EndB,
    VolumeQueryLimits Limits,WalkingStageResult Terrain,WalkingStageResult Combined,bool StaticInvoked,
    int RemainingBefore,int RemainingAfter,bool DebitApplied);

internal enum WalkingScanOutcome { Unavailable, Terminal, WouldAdvance }
internal enum WalkingScanTerminal
{
    None, InvalidInput, CoverageUnavailable, DensityInitialOverlap, TriangleBudget,
    MeshInitialOverlap, ContactDistance, ZeroSpeedOrNoCandidate, AdvanceBeyondEnd, AdvanceTolerance
}
internal readonly record struct WalkingScanObservation(WalkingScanOutcome Outcome,bool ScanOccurred,
    bool ScanCompleted,VolumeQueryStatus? TerminalStatus,WalkingScanTerminal Terminal,double Fraction,
    PlanetVector CurrentA,PlanetVector CurrentB,double Speed,double Nearest,PlanetVector Normal,
    int Mesh,int Triangle,int TieCount,int TieMesh,int TieTriangle,bool IsTransition,int TriangleTests,
    double Advance,double NextFraction);

internal static partial class VolumeCollision
{
    // DEFAULT, nonpoint original-affine scan only. A WouldAdvance observation is not a sweep result.
    internal static WalkingScanObservation ObserveWalkingNoPolicyIteration(VolumeGeneration generation,
        VolumeCapsule body,PlanetVector displacement,VolumeQueryLimits limits,double fraction,
        PlanetVector? endA=null,PlanetVector? endB=null)
    {
        if(!double.IsFinite(fraction)||fraction<0||fraction>1||body.A==body.B)
            return new(WalkingScanOutcome.Terminal,false,false,VolumeQueryStatus.Invalid,
                WalkingScanTerminal.InvalidInput,fraction,default,default,0,0,default,-1,-1,0,-1,-1,false,0,double.NaN,double.NaN);
        Span<WalkingScanObservation> output=stackalloc WalkingScanObservation[1];
        var manifold=default(VolumeCollisionContactManifold);
        _=SweepCore(WalkingQueryPolicy.None,default,generation,body,displacement,limits,ref manifold,
            endA,endB,observeOne:true,initialFraction:fraction,scanOutput:output);
        return output[0];
    }

    private static VolumeSweepResult FinishWalkingScan(VolumeSweepResult result,string reason,
        LooseBodyHoldTrace? trace,int traceSweep,scoped Span<WalkingScanObservation> output,
        in WalkingScanObservation state)
    {
        if(trace is not null)
        {
            trace.Sweeps[traceSweep].ReturnReason=reason;
            if(trace.IterationCount>0&&trace.Iterations[trace.IterationCount-1].Sweep==traceSweep)
                trace.Iterations[trace.IterationCount-1].ReturnReason=reason;
        }
        if(output.Length==1)
        {
            var terminal=reason switch
            {
                "InvalidInput"=>WalkingScanTerminal.InvalidInput,
                "CoverageUnavailable"=>WalkingScanTerminal.CoverageUnavailable,
                "DensityInitialOverlap"=>WalkingScanTerminal.DensityInitialOverlap,
                "MeshInitialOverlap"=>WalkingScanTerminal.MeshInitialOverlap,
                "ContactDistance"=>WalkingScanTerminal.ContactDistance,
                "ZeroSpeedOrNoCandidate"=>WalkingScanTerminal.ZeroSpeedOrNoCandidate,
                "AdvanceBeyondEnd"=>WalkingScanTerminal.AdvanceBeyondEnd,
                "AdvanceTolerance"=>WalkingScanTerminal.AdvanceTolerance,
                _=>WalkingScanTerminal.TriangleBudget
            };
            output[0]=state with { Outcome=WalkingScanOutcome.Terminal,TerminalStatus=result.Status,
                Terminal=terminal,TriangleTests=result.TriangleTests };
        }
        return result;
    }
}

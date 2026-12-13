namespace Groundwork.Voxels;

internal enum WalkingPolicySkip
{
    NotReached, InitialPointAxis, NotFirstIteration, NoFollowingIteration,
    InvalidFractionOrAdvance, NoTargetImprovement, TriangleCountOverflow, NoProofCredit, Attempted
}

internal readonly record struct WalkingPolicyObservation(bool Requested,bool Attempted,bool Applied,
    WalkingPolicySkip SkipReason,double OriginalFraction,double OriginalAdvance,double OriginalNext,
    int ConsumedBefore,int ScanReserve,int ProofAllowance,int ProofCharged,int ConsumedAfter,
    double EffectiveNextFraction,WalkingWholeMotionCertificateResult? Certificate);

internal static partial class VolumeCollision
{
    // Query-local hint: produced and consumed under the same borrowed immutable generation.
    private readonly record struct WalkingFirstUncertifiedFeature(bool Available,int Mesh,int Triangle);

    private enum WalkingQueryPolicy { None, WholeMotionHorizontal, WholeMotionHorizontalBlocked }

    // Explicit internal opt-in only. Ordinary Sweep and every exhaustive caller remain None.
    internal static VolumeSweepResult SweepWalkingHorizontal(VolumeGeneration generation,VolumeCapsule body,
        PlanetVector displacement,VolumeQueryLimits limits,scoped Span<WalkingPolicyObservation> observation=default,
        PlanetVector? endA=null,PlanetVector? endB=null,LooseBodyHoldTrace? trace=null,int traceSweep=0)
    {
        if(!ResetWalkingObservation(observation))
            return new(VolumeQueryStatus.Invalid,0,default,generation.Info,0);
        var manifold=default(VolumeCollisionContactManifold);
        return SweepCore(WalkingQueryPolicy.WholeMotionHorizontal,observation,generation,body,displacement,limits,
            ref manifold,endA,endB,false,false,trace,traceSweep);
    }

    // Separate typed opt-in: no H2 decision is converted to a general Sweep Contact.
    internal static WalkingHorizontalQueryResult QueryWalkingHorizontalBlock(VolumeGeneration generation,
        VolumeCapsule body,PlanetVector displacement,VolumeQueryLimits limits,
        scoped Span<WalkingPolicyObservation> observation=default,PlanetVector? endA=null,PlanetVector? endB=null)
    {
        if(!ResetWalkingObservation(observation))
            return new(new(VolumeQueryStatus.Invalid,0,default,generation.Info,0),default);
        Span<WalkingHorizontalBlockDecision> blocked=stackalloc WalkingHorizontalBlockDecision[1];
        blocked[0]=default;
        var manifold=default(VolumeCollisionContactManifold);
        var ordinary=SweepCore(WalkingQueryPolicy.WholeMotionHorizontalBlocked,observation,generation,
            body,displacement,limits,ref manifold,endA,endB,blockOutput:blocked);
        return new(ordinary,blocked[0]);
    }

    private static bool ResetWalkingObservation(scoped Span<WalkingPolicyObservation> observation)
    {
        if(observation.Length>1)return false;
        if(observation.Length==1)observation[0]=new(true,false,false,WalkingPolicySkip.NotReached,
            0,0,0,0,0,0,0,0,0,null);
        return true;
    }

    private static bool TryWalkingWholeMotion(WalkingQueryPolicy policy,
        scoped Span<WalkingPolicyObservation> observation,VolumeGeneration generation,
        CollisionVector a,CollisionVector b,CollisionVector da,CollisionVector db,double radius,
        VolumeQueryLimits limits,bool exhaustive,bool pointInitialAxis,int iteration,double fraction,
        double advance,ref int tests,out double effectiveNext,out WalkingFirstUncertifiedFeature firstUncertified)
    {
        firstUncertified=default; // Explicitly unavailable for every skipped/successful proof.
        var originalNext=fraction+advance;
        effectiveNext=originalNext;
        if(policy is not (WalkingQueryPolicy.WholeMotionHorizontal or WalkingQueryPolicy.WholeMotionHorizontalBlocked))return false;
        var before=tests;var reserve=0;var allowance=0;
        var skip=exhaustive||pointInitialAxis?WalkingPolicySkip.InitialPointAxis:
            iteration!=0?WalkingPolicySkip.NotFirstIteration:
            limits.Iterations<2?WalkingPolicySkip.NoFollowingIteration:
            BitConverter.DoubleToInt64Bits(fraction)!=0||!double.IsFinite(advance)||!(advance>1e-12)
                ?WalkingPolicySkip.InvalidFractionOrAdvance:
            !double.IsFinite(originalNext)||!(originalNext<1)?WalkingPolicySkip.NoTargetImprovement:
            WalkingPolicySkip.Attempted;
        if(skip==WalkingPolicySkip.Attempted)
        {
            foreach(var mesh in generation.Artifacts!.Meshes)
            {
                if(mesh.Triangles.Length>int.MaxValue-reserve)
                {skip=WalkingPolicySkip.TriangleCountOverflow;break;}
                reserve+=mesh.Triangles.Length;
            }
        }
        if(skip==WalkingPolicySkip.Attempted)
        {
            if(tests<0||tests>limits.TriangleTests||reserve>limits.TriangleTests-tests)
                skip=WalkingPolicySkip.NoProofCredit;
            else
            {
                allowance=limits.TriangleTests-tests-reserve;
                if(allowance<=0)skip=WalkingPolicySkip.NoProofCredit;
            }
        }
        if(skip!=WalkingPolicySkip.Attempted)
        {
            // Later iterations must not overwrite the sole first-attempt transcript.
            if(observation.Length==1&&observation[0].SkipReason==WalkingPolicySkip.NotReached)
                observation[0]=new(true,false,false,skip,fraction,advance,originalNext,before,reserve,
                    allowance,0,tests,originalNext,null);
            return false;
        }
        var certificate=CertifyWalkingWholeMotion(generation,a,b,da,db,radius,allowance);
        System.Diagnostics.Debug.Assert(certificate.Charged>=0&&certificate.Charged<=allowance);
        tests=checked(tests+certificate.Charged); // Every refusal/unsupported/budget charge is retained.
        var applied=certificate.Status==WalkingCertificateStatus.Proven;
        if(applied)effectiveNext=1;
        else if(certificate.FirstFailMesh>=0&&certificate.FirstFailTriangle>=0)
            firstUncertified=new(true,certificate.FirstFailMesh,certificate.FirstFailTriangle);
        if(observation.Length==1)observation[0]=new(true,true,applied,WalkingPolicySkip.Attempted,
            fraction,advance,originalNext,before,reserve,allowance,certificate.Charged,tests,effectiveNext,certificate);
        return applied;
    }
}

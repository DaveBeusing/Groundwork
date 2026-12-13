namespace Groundwork.Voxels.Tests;

// Allocating TEST ONLY scheduler. Ordinary NONE/f0/f1 scans are trusted shared primitives;
// eligibility, reserves, proof scheduling and proof outcomes are independently interpreted.
internal static class WalkingWholeMotionPolicyReference
{
    internal sealed record Evaluation(VolumeSweepResult Result,WalkingPolicyObservation Policy,
        WalkingGenerationReference.Evaluation? Proof,WalkingScanObservation First,WalkingScanObservation Endpoint);

    internal static Evaluation Evaluate(VolumeGeneration generation,VolumeCapsule body,PlanetVector displacement,
        VolumeQueryLimits limits,PlanetVector? endA=null,PlanetVector? endB=null)
    {
        var empty=new WalkingPolicyObservation(true,false,false,WalkingPolicySkip.NotReached,0,0,0,0,0,0,0,0,0,null);
        var origin=generation.Selection.Minimum.Vertex(0,0,0);var cell=generation.Selection.Descriptor.CellSizeMeters;
        (double X,double Y,double Z) Local(PlanetVector p)=>(p.X/cell-origin.X,p.Y/cell-origin.Y,p.Z/cell-origin.Z);
        var point=Local(body.A)==Local(body.B);
        var first=default(WalkingScanObservation);
        double fraction=0,advance=double.NaN;var consumed=0;
        if(point)
        {
            var trace=new LooseBodyHoldTrace(false);
            _=VolumeCollision.Sweep(generation,body,displacement,limits,endA,endB,trace:trace);
            if(trace.IterationCount>0)
            {
                var scan=trace.Iterations[0];fraction=scan.Fraction;advance=scan.Advance;consumed=scan.TriangleTests;
            }
        }
        else
        {
            first=VolumeCollision.ObserveWalkingNoPolicyIteration(generation,body,displacement,limits,0,endA,endB);
            if(first.Outcome==WalkingScanOutcome.WouldAdvance)
            {fraction=first.Fraction;advance=first.Advance;consumed=first.TriangleTests;}
        }
        // Every old terminal/guard precedes the H1 seam, including finite-point terminals.
        if(!double.IsFinite(advance)||advance<=1e-12||fraction+advance>1)
            return new(VolumeCollision.Sweep(generation,body,displacement,limits,endA,endB),empty,null,first,default);
        var next=fraction+advance;var reserve=0;var allowance=0;
        var skip=point?WalkingPolicySkip.InitialPointAxis:
            limits.Iterations<2?WalkingPolicySkip.NoFollowingIteration:
            BitConverter.DoubleToInt64Bits(fraction)!=0||!double.IsFinite(advance)||!(advance>1e-12)
                ?WalkingPolicySkip.InvalidFractionOrAdvance:
            !double.IsFinite(next)||!(next<1)?WalkingPolicySkip.NoTargetImprovement:WalkingPolicySkip.Attempted;
        if(skip==WalkingPolicySkip.Attempted)
        {
            foreach(var mesh in generation.Artifacts!.Meshes)
            {
                var count=mesh.Triangles.Length;
                if(count>int.MaxValue-reserve){skip=WalkingPolicySkip.TriangleCountOverflow;break;}
                reserve+=count;
            }
        }
        if(skip==WalkingPolicySkip.Attempted)
        {
            var available=(long)limits.TriangleTests-consumed-reserve;
            if(consumed<0||consumed>limits.TriangleTests||available<=0)skip=WalkingPolicySkip.NoProofCredit;
            else allowance=(int)available;
        }
        if(skip!=WalkingPolicySkip.Attempted)
        {
            var observation=new WalkingPolicyObservation(true,false,false,skip,fraction,advance,next,
                consumed,reserve,allowance,0,consumed,next,null);
            return new(VolumeCollision.Sweep(generation,body,displacement,limits,endA,endB),observation,null,first,default);
        }
        var proof=WalkingGenerationReference.EvaluateWorld(generation,body,displacement,allowance,endA,endB);
        var certificate=Normalize(proof);
        var applied=certificate.Status==WalkingCertificateStatus.Proven;
        var decision=new WalkingPolicyObservation(true,true,applied,WalkingPolicySkip.Attempted,fraction,advance,next,
            consumed,reserve,allowance,certificate.Charged,checked(consumed+certificate.Charged),applied?1:next,certificate);
        if(!applied)
        {
            // Refusal does not refund work. Re-running NONE with the reduced ceiling leaves
            // precisely the same ordinary scan credit at every subsequent continuation.
            var ordinary=VolumeCollision.Sweep(generation,body,displacement,
                new(limits.TriangleTests-certificate.Charged,limits.Iterations),endA,endB);
            return new(ordinary with { TriangleTests=checked(ordinary.TriangleTests+certificate.Charged) },decision,proof,first,default);
        }
        var endpoint=VolumeCollision.ObserveWalkingNoPolicyIteration(generation,body,displacement,
            new(limits.TriangleTests-decision.ConsumedAfter,limits.Iterations),1,endA,endB);
        if(endpoint.Outcome!=WalkingScanOutcome.Terminal||endpoint.TerminalStatus!=VolumeQueryStatus.Clear)
            throw new AssertFailedException("Proven whole motion contradicted by actual original endpoint scan: "+endpoint);
        return new(new(VolumeQueryStatus.Clear,1,default,generation.Info,
            checked(decision.ConsumedAfter+endpoint.TriangleTests)),decision,proof,first,endpoint);
    }

    internal static void Compare(Evaluation expected,VolumeSweepResult result,WalkingPolicyObservation policy)
    {
        CompareResult(expected.Result,result);
        ComparePolicy(expected.Policy,policy);
    }

    internal static void CompareResult(VolumeSweepResult expected,VolumeSweepResult actual)
    {
        Assert.AreEqual(expected,actual);Bits(expected.Fraction,actual.Fraction);
        VectorBits(expected.Normal,actual.Normal);
    }
    internal static void ComparePolicy(WalkingPolicyObservation expected,WalkingPolicyObservation actual)
    {
        Assert.AreEqual(expected,actual);
        Bits(expected.OriginalFraction,actual.OriginalFraction);Bits(expected.OriginalAdvance,actual.OriginalAdvance);
        Bits(expected.OriginalNext,actual.OriginalNext);Bits(expected.EffectiveNextFraction,actual.EffectiveNextFraction);
    }
    internal static void CompareStage(WalkingStageResult expected,WalkingStageResult actual)
    {
        Assert.AreEqual(expected,actual);Bits(expected.Fraction,actual.Fraction);VectorBits(expected.Normal,actual.Normal);
    }
    private static void VectorBits(PlanetVector a,PlanetVector b){Bits(a.X,b.X);Bits(a.Y,b.Y);Bits(a.Z,b.Z);}
    private static void Bits(double a,double b)=>Assert.AreEqual(BitConverter.DoubleToInt64Bits(a),BitConverter.DoubleToInt64Bits(b));

    private static WalkingWholeMotionCertificateResult Normalize(WalkingGenerationReference.Evaluation proof)
    {
        var status=proof.Status switch
        {
            "AllTrianglesDefaultBoundPlaneOrTemporalComputedNoContactPrefixCertified"=>WalkingCertificateStatus.Proven,
            "Rejected"=>WalkingCertificateStatus.Refused,"Unsupported"=>WalkingCertificateStatus.Unsupported,
            "BudgetExceeded"=>WalkingCertificateStatus.BudgetExhausted,"Invalid"=>WalkingCertificateStatus.Invalid,
            _=>throw new AssertFailedException("Unmapped frozen status: "+proof.Status)
        };
        var reason=WalkingCertificateFailure.None;
        if(status!=WalkingCertificateStatus.Proven)
        {
            var raw=proof.Meshes.Count==0?proof.Prelude:proof.Meshes[^1].Raw;
            if(proof.Reason=="InvalidArtifacts")reason=WalkingCertificateFailure.InvalidArtifacts;
            else if(status==WalkingCertificateStatus.Invalid)reason=WalkingCertificateFailure.InvalidInput;
            else if(status==WalkingCertificateStatus.BudgetExhausted)reason=raw.Reason switch
            {
                "ScanOrdinalBudget"=>WalkingCertificateFailure.ScanBudget,"ProofA0Budget"=>WalkingCertificateFailure.CheckedBoundBudget,
                "ProofABudget"=>WalkingCertificateFailure.PlaneBudget,"ProofBBudget"=>WalkingCertificateFailure.SupportBudget,
                "TemporalGuardBudget"=>WalkingCertificateFailure.NumericBudget,
                _=>throw new AssertFailedException("Unmapped frozen budget: "+raw.Reason)
            };
            else if(raw.Reason=="UncertainPrefixMotion")reason=WalkingCertificateFailure.InputMotion;
            // Runtime deliberately collapses detailed B witnesses to Support; preserve Raw alongside it.
            else if(raw.OuterWitness is { KernelReturnedClear:false }||raw.Reason=="NonfiniteOuterProposal")
                reason=WalkingCertificateFailure.Support;
            else if(raw.Reason.StartsWith("EndpointASupportNotProven:",StringComparison.Ordinal)||
                raw.Reason.StartsWith("EndpointBSupportNotProven:",StringComparison.Ordinal))reason=WalkingCertificateFailure.EndpointSupport;
            else reason=raw.Reason switch
            {
                "RawSupportNotProven"=>WalkingCertificateFailure.Support,
                "NonpositiveOrNonfiniteOriginalSpeed"=>WalkingCertificateFailure.OriginalSpeed,
                "NonpointAxisNotUniformlySeparated"=>WalkingCertificateFailure.AxisNotUniformlySeparated,
                "CandidateInventoryOutsideFiveToNineteen"=>WalkingCertificateFailure.CandidateInventory,
                "NonpositiveOrUnboundedComputedSquaredNorm"=>WalkingCertificateFailure.ComputedSquaredNorm,
                "DistanceNotAboveOuterContact"=>WalkingCertificateFailure.ContactDistance,
                "AdvanceNotAboveMinimum"=>WalkingCertificateFailure.AdvanceTolerance,
                "UncertainTemporalPieceMotion"=>WalkingCertificateFailure.InputMotion,
                _=>Enum.TryParse<WalkingCertificateFailure>(raw.Reason,out var parsed)?parsed:
                    throw new AssertFailedException("Unmapped frozen reason: "+raw.Reason)
            };
        }
        return new(status,reason,proof.Charged,proof.ScanOrdinals,proof.CheckedBounds,proof.Planes,proof.Supports,
            proof.Numeric,proof.BoundCertified,proof.PlaneCertified,proof.ComputedCertified,proof.NumericAttempts,
            proof.PiecesChecked,proof.PiecesCompleted,proof.FirstFailMesh,proof.FirstFailTriangle);
    }
}

using System.Collections.Immutable;
using Groundwork.Core;

namespace Groundwork.Voxels;

/// <summary>Unforgeable, one-tick movement proposal. Only Core finalization changes the player root.</summary>
public sealed class VolumeMovementDraft
{
    internal VolumeMovementDraft(VolumeWorldRoot root, BarrierStamp stamp, VolumeMovementEvidence evidence)
    { Root = root; Stamp = stamp; Evidence = evidence; }
    internal VolumeWorldRoot Root { get; }
    internal BarrierStamp Stamp { get; }
    internal VolumeMovementEvidence Evidence { get; }
    public PlanetWalkResult Result => Evidence.Result;
    public VolumePublicationInfo Terrain => Root.Terrain;
}

public sealed partial class VolumeStreamingCoordinator
{
    /// <summary>
    /// Plans one 60 Hz step at a finalized BeginTick. A held/failed query never accrues input.
    /// The first call may establish a non-penetrating spawn; later calls must use the committed pose.
    /// </summary>
    public VolumeMovementDraft? TryPlanMovement(PlanetWalkState state, double forward, double right,
        out VolumeQueryStatus status, VolumeQueryLimits? limits = null) =>
        TryPlanMovement(state, forward, right, VolumeWalkingPolicy.None, out status, limits);

    /// <summary>Plans one step with an explicitly selected walking policy; no policy is enabled by default.</summary>
    public VolumeMovementDraft? TryPlanMovement(PlanetWalkState state, double forward, double right,
        VolumeWalkingPolicy policy, out VolumeQueryStatus status, VolumeQueryLimits? limits = null) =>
        PlanMovement(state, forward, right, null, null, policy, out status, limits);

    /// <summary>Combines the pinned terrain queries with an immutable host-owned static obstacle snapshot.</summary>
    /// <remarks>The callback takes the start and end capsules, including radial changes to their axes.
    /// It must use the obstacle state from the current committed root and return unit contact normals.
    /// It runs synchronously under the coordinator lock and must be bounded, side-effect-free, and non-reentrant.</remarks>
    public VolumeMovementDraft? TryPlanMovementWithStaticObstacles(PlanetWalkState state, double forward, double right,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult> sweepStatic, out VolumeQueryStatus status,
        VolumeQueryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(sweepStatic);
        return TryPlanMovementWithStaticObstacles(state, forward, right, sweepStatic, VolumeWalkingPolicy.None, out status, limits);
    }

    /// <summary>Combines pinned terrain and the static snapshot with an explicitly selected walking policy.</summary>
    /// <remarks>The callback has the same synchronous, bounded and non-reentrant contract as the legacy overload.</remarks>
    public VolumeMovementDraft? TryPlanMovementWithStaticObstacles(PlanetWalkState state, double forward, double right,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult> sweepStatic, VolumeWalkingPolicy policy,
        out VolumeQueryStatus status, VolumeQueryLimits? limits = null)
    {
        status = VolumeQueryStatus.Invalid;
        if (policy is not (VolumeWalkingPolicy.None or VolumeWalkingPolicy.CertifiedHorizontalBlock or VolumeWalkingPolicy.ExactSlide)) return null;
        ArgumentNullException.ThrowIfNull(sweepStatic);
        return PlanMovement(state, forward, right, null, sweepStatic, policy, out status, limits);
    }

    /// <summary>Plans one step through water, or another medium that carries the body.</summary>
    /// <remarks>The host sets the radial speed of this step in metres per second, and gravity does not act. Forward and right
    /// work as for walking. The horizontal motion slides along walls and slopes as with <see cref="VolumeWalkingPolicy.ExactSlide"/>.
    /// With a speed of zero or less the body rests on ground that it can walk on. The result carries the speed, so a later
    /// walking step falls or rises on from there. The callback has the contract of the walking overloads.</remarks>
    public VolumeMovementDraft? TryPlanMovementInWater(PlanetWalkState state, double forward, double right, double verticalSpeed,
        out VolumeQueryStatus status, Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic = null,
        VolumeQueryLimits? limits = null) =>
        PlanMovement(state, forward, right, null, sweepStatic, VolumeWalkingPolicy.ExactSlide, out status, limits, verticalSpeed);

    /// <summary>Plans one collision-checked tick on a host-defined V2 climbing route.</summary>
    /// <remarks>The host owns attachment to the route and must leave it at a supported position.</remarks>
    public VolumeMovementDraft? TryPlanCaveClimb(PlanetWalkState state, PlanetVector displacement,
        out VolumeQueryStatus status, VolumeQueryLimits? limits = null) =>
        PlanMovement(state, 0, 0, displacement, null, VolumeWalkingPolicy.None, out status, limits);

    private VolumeMovementDraft? PlanMovement(PlanetWalkState state, double forward, double right,
        PlanetVector? climb, Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic,
        VolumeWalkingPolicy policy, out VolumeQueryStatus status, VolumeQueryLimits? limits, double? verticalSpeed = null)
    {
        status = VolumeQueryStatus.Invalid;
        if (policy is not (VolumeWalkingPolicy.None or VolumeWalkingPolicy.CertifiedHorizontalBlock or VolumeWalkingPolicy.ExactSlide)) return null;
        lock (_gate)
        {
            Refresh();
            status = VolumeQueryStatus.CoverageUnavailable;
            var committed = _world.Publication.Committed.Read();
            if (_world.State.Read().Conditions != SafetyCondition.None ||
                _world.State.Read().PendingRequiredEvidenceRecords != 0 || _stopped || !_movementOpen || _active is not { } active ||
                committed.Root is not VolumeWorldRoot root || root.Owner != this || root.Generation != active ||
                active.View != _view || committed.Stamp.Kind != BarrierKind.BeginTick)
                return null;
            if (root.Player is { } player && player != state) { status = VolumeQueryStatus.Invalid; return null; }
            var queryLimits = limits ?? VolumeQueryLimits.Default;
            var result = climb is { } displacement
                ? VolumeWalker.Climb(active, state, displacement, queryLimits, out status)
                : verticalSpeed is { } speed
                    ? VolumeWalker.StepInWater(active, state, forward, right, speed, queryLimits, out status, sweepStatic)
                : policy == VolumeWalkingPolicy.CertifiedHorizontalBlock
                    ? PlanHorizontalBlockStep(active, state, forward, right, queryLimits, out status, sweepStatic)
                    : policy == VolumeWalkingPolicy.ExactSlide
                    ? VolumeWalker.StepWithExactSlide(active, state, forward, right, queryLimits, out status, sweepStatic)
                    : VolumeWalker.Step(active, state, forward, right, queryLimits, out status, sweepStatic);
            return status == VolumeQueryStatus.Clear || climb is null && policy == VolumeWalkingPolicy.None && status == VolumeQueryStatus.Contact
                ? new VolumeMovementDraft(root, committed.Stamp, new VolumeMovementEvidence(committed.Stamp, state, forward, right, result) { ClimbDisplacement = climb, VerticalSpeed = verticalSpeed }) : null;
        }
    }

    // Keep the opt-in decision storage out of the legacy and climb stack frames, including after JIT optimization.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static PlanetWalkResult PlanHorizontalBlockStep(VolumeGeneration generation, PlanetWalkState state,
        double forward, double right, VolumeQueryLimits limits, out VolumeQueryStatus status,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic)
    {
        Span<WalkingHorizontalBlockDecision> block = stackalloc WalkingHorizontalBlockDecision[1];
        return VolumeWalker.StepWithHorizontalBlockPolicy(generation, state, forward, right, limits,
            out status, block, sweepStatic: sweepStatic);
    }

    /// <summary>
    /// Revalidates the complete terrain/view/pose base and tick at CommitResults. The host supplies
    /// any ordinary gameplay state/dispositions here, so pose and gameplay publish in the same root.
    /// Stop or a new view revokes the permit through the existing publication authority.
    /// </summary>
    public PreparedBarrierPublication? TryPrepareMovement(VolumeMovementDraft draft, CandidateSet candidates,
        ImmutableArray<BatchDisposition> dispositions, IWorldStateRoot? composedState = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(candidates);
        lock (_gate)
        {
            Refresh();
            var current = _world.Publication.Committed.Read();
            if (_world.State.Read().Conditions != SafetyCondition.None ||
                _world.State.Read().PendingRequiredEvidenceRecords != 0 || _stopped || !_movementOpen || _prepared is not null ||
                !ReferenceEquals(current.Root, draft.Root) || draft.Root.Owner != this ||
                draft.Root.Generation != _active || draft.Terrain.View != _view ||
                candidates.Request.Kind != BarrierKind.CommitResults || candidates.Request.Tick != draft.Stamp.Tick ||
                candidates.Request.Entry != draft.Stamp)
                return null;
            var state = composedState ?? draft.Root.State;
            if (state.World != draft.Root.World) return null;
            var root = new VolumeWorldRoot(state, this, draft.Root.Generation, draft.Result.State);
            if (!HasJournalSpace()) return null;
            var permit = _world.Publication.RootChanges.TryReserve(candidates, root);
            if (permit is null) return null;
            Record(VolumeEventKind.MovementCommit, draft.Terrain.Generation, permit,
                terrainRevision: draft.Terrain.TerrainRevision, movement: draft.Evidence);
            var result = _world.Publication.Preparation.TryPrepare(new BarrierPublicationDraft(
                candidates, root, _world.State.Read().PendingFaultGeneration, dispositions, permit));
            if (result.Publication is not { } prepared) { permit.Revoke(); return null; }
            _movementPermit?.Revoke();
            _movementPermit = permit;
            return prepared;
        }
    }
    private RootChangePermit? _movementPermit;
}

internal static partial class VolumeWalker
{
    private const double Radius = PlanetSurfaceWalker.BodyRadius;
    private const double Height = PlanetSurfaceWalker.BodyHeight;
    private const double Dt = PlanetSurfaceWalker.StepSeconds;
    private const double Walkable = 0.7071067811865476;
    private const double SupportReach = 0.02;
    // A surface within about three degrees of radial is a wall. Anything that leans more still stops a fall.
    private const double Upright = 0.05;
    // A body that rises in water also follows an overhang, up to about 26 degrees from a level ceiling.
    private const double Ceiling = 0.9;
    private static CollisionVector Up(PlanetVector position)
    {
        var p = new CollisionVector(position); var length = p.Length;
        return p / length;
    }
    private static VolumeCapsule Body(PlanetWalkState state)
    {
        var up = Up(state.Position); var foot = new CollisionVector(state.Position);
        return new((foot + up * Radius).Planet, (foot + up * (Height - Radius)).Planet, Radius);
    }
    internal static VolumeSweepResult Validate(VolumeGeneration g, PlanetWalkState state, VolumeQueryLimits limits)
        =>ValidateCore(g,state,limits,out _);

    private static VolumeSweepResult ValidateCore(VolumeGeneration g,PlanetWalkState state,VolumeQueryLimits limits,
        out VolumeCapsule body)
    {
        body=default;
        if (!Valid(state)) return new(VolumeQueryStatus.Invalid, 0, default, g.Info, 0);
        body=Body(state);
        return VolumeCollision.Sweep(g,body,default,limits);
    }
    internal static bool ValidateRestore(VolumeGeneration generation, PlanetWalkState state, VolumeQueryLimits limits)
    {
        if (Validate(generation, state, limits).Status != VolumeQueryStatus.Clear)
            return false;

        // Movement looks this far down for support, so fine terrain must cover it. Whether there is
        // ground does not matter, since airborne saves are valid. A sweep would only add the risk of
        // running out of budget close to a surface and refusing a save that is safe to open.
        var body = Body(state);
        var a = VolumeCollision.Local(generation, body.A);
        var b = VolumeCollision.Local(generation, body.B);
        var cell = generation.Selection.Descriptor.CellSizeMeters;
        var down = Up(state.Position) * (-SupportReach / cell);
        var radius = body.Radius / cell;
        var padding = new CollisionVector(radius, radius, radius);
        return VolumeCollision.Covers(generation,
            VolumeCollision.Min(VolumeCollision.Min(a, b), VolumeCollision.Min(a + down, b + down)) - padding,
            VolumeCollision.Max(VolumeCollision.Max(a, b), VolumeCollision.Max(a + down, b + down)) + padding);
    }

    private static bool Valid(PlanetWalkState state) => new CollisionVector(state.Position).Finite &&
        new CollisionVector(state.Velocity).Finite && new CollisionVector(state.Heading).Finite &&
        Up(state.Position).Finite && new CollisionVector(state.Heading).Length > 0 &&
        double.IsFinite(new CollisionVector(state.Velocity).Length);

    internal static PlanetWalkResult Climb(VolumeGeneration g, PlanetWalkState state, PlanetVector displacement,
        VolumeQueryLimits limits, out VolumeQueryStatus status)
    {
        var held = new PlanetWalkResult(state, PlanetWalkStatus.Held, false);
        var delta = new CollisionVector(displacement);
        status = VolumeQueryStatus.Invalid;
        if (!Valid(state) || !limits.Valid || !delta.Finite || delta.Length is <= 0 or > 0.125 ||
            !PlanetGeologyField.UsesGeology(g.Selection.Descriptor.GeneratorVersion))
            return held;

        var next = state with { Position = (new CollisionVector(state.Position) + delta).Planet, Velocity = default };
        if (!Valid(next))
            return held;
        var destination = Body(next);
        var sweep = VolumeCollision.Sweep(g, Body(state), displacement, limits, destination.A, destination.B);
        status = sweep.Status;
        if (status != VolumeQueryStatus.Clear)
            return held;

        return new(next, PlanetWalkStatus.Moved, false);
    }

    internal static PlanetWalkResult Step(VolumeGeneration g, PlanetWalkState state, double forward, double right,
        VolumeQueryLimits limits, out VolumeQueryStatus status,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic = null)
        =>StepCore(false,default,default,g,state,forward,right,limits,out status,sweepStatic);

    internal static PlanetWalkResult StepWithWholeMotionPolicy(VolumeGeneration g,PlanetWalkState state,
        double forward,double right,VolumeQueryLimits limits,out VolumeQueryStatus status,
        scoped Span<WalkingPolicyObservation> observation=default,
        Func<VolumeCapsule,VolumeCapsule,VolumeSweepResult>? sweepStatic=null)
        =>StepCore(true,observation,default,g,state,forward,right,limits,out status,sweepStatic);

    internal static PlanetWalkResult StepWithWholeMotionPolicyObserved(VolumeGeneration g,PlanetWalkState state,
        double forward,double right,VolumeQueryLimits limits,out VolumeQueryStatus status,
        scoped Span<WalkingStageObservation> stages,scoped Span<WalkingPolicyObservation> observation=default,
        Func<VolumeCapsule,VolumeCapsule,VolumeSweepResult>? sweepStatic=null)
        =>StepCore(true,observation,stages,g,state,forward,right,limits,out status,sweepStatic);

    internal static PlanetWalkResult StepWithHorizontalBlockPolicy(VolumeGeneration g,PlanetWalkState state,
        double forward,double right,VolumeQueryLimits limits,out VolumeQueryStatus status,
        scoped Span<WalkingHorizontalBlockDecision> block,scoped Span<WalkingPolicyObservation> observation=default,
        scoped Span<WalkingStageObservation> stages=default,
        Func<VolumeCapsule,VolumeCapsule,VolumeSweepResult>? sweepStatic=null)
        =>StepCore(true,observation,stages,g,state,forward,right,limits,out status,sweepStatic,true,block);

    /// <summary>Plans one step whose horizontal stage uses exact time of impact and collide-and-slide.</summary>
    internal static PlanetWalkResult StepWithExactSlide(VolumeGeneration g,PlanetWalkState state,
        double forward,double right,VolumeQueryLimits limits,out VolumeQueryStatus status,
        Func<VolumeCapsule,VolumeCapsule,VolumeSweepResult>? sweepStatic=null)
        =>StepCore(false,default,default,g,state,forward,right,limits,out status,sweepStatic,exactSlide:true);

    /// <summary>The fastest rise or fall in water. One step then stays below one metre.</summary>
    internal const double MaximumWaterSpeed = 60;

    /// <summary>Plans one exact step with a radial speed from the host instead of gravity.</summary>
    internal static PlanetWalkResult StepInWater(VolumeGeneration g, PlanetWalkState state, double forward, double right,
        double verticalSpeed, VolumeQueryLimits limits, out VolumeQueryStatus status,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic = null)
    {
        if (Math.Abs(verticalSpeed) <= MaximumWaterSpeed)
            return StepCore(false, default, default, g, state, forward, right, limits, out status, sweepStatic,
                exactSlide: true, verticalSpeed: verticalSpeed);
        status = VolumeQueryStatus.Invalid;
        return new(state, PlanetWalkStatus.Held, false);
    }

    private static PlanetWalkResult StepCore(bool wholeMotionPolicy,scoped Span<WalkingPolicyObservation> observation,
        scoped Span<WalkingStageObservation> stages,
        VolumeGeneration g,PlanetWalkState state,double forward,double right,VolumeQueryLimits limits,
        out VolumeQueryStatus status,Func<VolumeCapsule,VolumeCapsule,VolumeSweepResult>? sweepStatic,
        bool horizontalBlockPolicy=false,scoped Span<WalkingHorizontalBlockDecision> block=default,
        bool exactSlide=false,double? verticalSpeed=null)
    {
        var held = new PlanetWalkResult(state, PlanetWalkStatus.Held, false);
        status = VolumeQueryStatus.Invalid;
        if(stages.Length==6)
            for(var i=0;i<6;i++)stages[i]=default(WalkingStageObservation) with { Role=(WalkingStageRole)i };
        if(block.Length==1)block[0]=default;
        if(observation.Length>1 || stages.Length is not (0 or 6) ||
            (horizontalBlockPolicy ? block.Length!=1 : block.Length!=0))return held;
        if(observation.Length==1)observation[0]=new(wholeMotionPolicy,false,false,WalkingPolicySkip.NotReached,
            0,0,0,0,0,0,0,0,0,null);
        if (!limits.Valid || !Valid(state) || !double.IsFinite(forward) || !double.IsFinite(right) ||
            Math.Abs(forward) > 1 || Math.Abs(right) > 1) return held;
        var up = Up(state.Position); var heading = new CollisionVector(state.Heading);
        heading -= up * CollisionVector.Dot(heading, up);
        if (heading.Length < 1e-9) return held;
        heading /= heading.Length;
        var remaining = limits.TriangleTests;
        var valid = ValidateCore(g,state,limits,out var validationBody);
        var terrainValidation=valid;
        var staticValidation=sweepStatic is not null && valid.Status==VolumeQueryStatus.Clear;
        if (staticValidation)
            valid = CombineStatic(valid, Body(state), Body(state), sweepStatic!);
        status = valid.Status;
        if(stages.Length==6)stages[0]=new(WalkingStageRole.Validation,true,true,true,false,validationBody,default,
            validationBody.A,validationBody.B,limits,WalkingStageResult.From(terrainValidation),WalkingStageResult.From(valid),
            staticValidation,remaining,status==VolumeQueryStatus.Clear?remaining-valid.TriangleTests:remaining,
            status==VolumeQueryStatus.Clear);
        if (status != VolumeQueryStatus.Clear) return held;
        remaining -= valid.TriangleTests;
        VolumeSweepResult Query(PlanetWalkState pose,PlanetVector delta,WalkingStageRole role,
            scoped Span<WalkingStageObservation> queryStages,bool walkingHorizontal=false,
            scoped Span<WalkingPolicyObservation> horizontalObservation=default,
            scoped Span<WalkingHorizontalBlockDecision> horizontalBlock=default)
        {
            var before=remaining;
            if(queryStages.Length==6)queryStages[(int)role]=new(role,true,false,false,false,default,delta,default,default,
                default,default,default,false,before,before,false);
            if (remaining <= 0)
            {
                var exhausted=new VolumeSweepResult(VolumeQueryStatus.BudgetExceeded,0,default,g.Info,0);
                RecordStageGuard(queryStages,role,exhausted);
                return exhausted;
            }
            var target = pose with { Position = (new CollisionVector(pose.Position) + new CollisionVector(delta)).Planet };
            if (!Valid(target) || CollisionVector.Dot(Up(pose.Position), Up(target.Position)) <= 0)
            {
                var invalid=new VolumeSweepResult(VolumeQueryStatus.Invalid,0,default,g.Info,0);
                RecordStageGuard(queryStages,role,invalid);
                return invalid;
            }
            var targetBody = Body(target);
            var source = Body(pose);
            VolumeSweepResult result;
            if(horizontalBlock.Length==1)
            {
                var horizontalResult=VolumeCollision.QueryWalkingHorizontalBlock(g,source,delta,
                    new VolumeQueryLimits(remaining,limits.Iterations),horizontalObservation,targetBody.A,targetBody.B);
                result=horizontalResult.Ordinary;
                horizontalBlock[0]=horizontalResult.Block;
            }
            else result = walkingHorizontal
                ? VolumeCollision.SweepWalkingHorizontal(g,source,delta,new VolumeQueryLimits(remaining,limits.Iterations),
                    horizontalObservation,targetBody.A,targetBody.B)
                : VolumeCollision.Sweep(g,source,delta,new VolumeQueryLimits(remaining,limits.Iterations),
                    targetBody.A,targetBody.B);
            remaining -= result.TriangleTests;
            var h2Blocked=horizontalBlock.Length==1 && horizontalBlock[0].Blocked;
            var combined=result;
            if(h2Blocked && sweepStatic is not null)
            {
                // H2 grants zero travel, but cannot suppress static refusal of the original action.
                var extra=sweepStatic(source,targetBody);
                var n=new CollisionVector(extra.Normal);
                var staticAccepted=extra.Status==VolumeQueryStatus.Clear || extra.Status==VolumeQueryStatus.Contact &&
                    double.IsFinite(extra.Fraction) && extra.Fraction is >=0 and <=1 && n.Finite && Math.Abs(n.Length-1)<=1e-5;
                if(!staticAccepted)
                {
                    horizontalBlock[0]=horizontalBlock[0] with { Blocked=false,Reason=WalkingHorizontalBlockReason.StaticRefused };
                    combined=result with { Status=extra.Status==VolumeQueryStatus.Contact?VolumeQueryStatus.Invalid:extra.Status };
                }
            }
            else if(sweepStatic is not null)combined=CombineStatic(result,source,targetBody,sweepStatic);
            if(queryStages.Length==6)queryStages[(int)role]=new(role,true,true,true,true,source,delta,targetBody.A,targetBody.B,
                new(before,limits.Iterations),WalkingStageResult.From(result),WalkingStageResult.From(combined),
                sweepStatic is not null && (h2Blocked || result.Status is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact),
                before,remaining,true);
            return combined;
        }
        VolumeSweepResult Support(PlanetWalkState pose,WalkingStageRole role,scoped Span<WalkingStageObservation> queryStages)
        {
            if(!exactSlide)return Query(pose,(up * -SupportReach).Planet,role,queryStages);
            // Exact support probes take one ordinal pass instead of many conservative iterations.
            var probe=up * -SupportReach;
            var below=pose with { Position=(new CollisionVector(pose.Position)+probe).Planet };
            if(remaining<=0)return new(VolumeQueryStatus.BudgetExceeded,0,default,g.Info,0);
            if(!Valid(below))return new(VolumeQueryStatus.Invalid,0,default,g.Info,0);
            var result=ExactQuery(g,pose,below,probe,limits,ref remaining,sweepStatic);
            // A wall that the body touches can stop the probe before it reaches the ground, because the wall is
            // rarely exactly radial. Guide the probe along such walls and ask again.
            Span<CollisionVector> walls=stackalloc CollisionVector[GuidePasses];
            for(var pass=0;pass<GuidePasses && result.Status==VolumeQueryStatus.Contact;pass++)
            {
                var normal=new CollisionVector(result.Normal);
                if(CollisionVector.Dot(normal,up)>=Walkable)break;
                probe=SlideAlong(probe,normal,walls[..pass]);
                walls[pass]=normal;
                if(probe.Length<=1e-12)break;
                if(remaining<=0)return new(VolumeQueryStatus.BudgetExceeded,0,default,g.Info,0);
                below=pose with { Position=(new CollisionVector(pose.Position)+probe).Planet };
                result=ExactQuery(g,pose,below,probe,limits,ref remaining,sweepStatic);
            }
            return result;
        }
        var support = Support(state,WalkingStageRole.InitialSupport,stages);
        status = support.Status;
        if (status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) return held;
        var grounded = status == VolumeQueryStatus.Contact && CollisionVector.Dot(new CollisionVector(support.Normal), up) >= Walkable;
        var input = Math.Sqrt(forward * forward + right * right);
        var tangent = (heading * forward + CollisionVector.Cross(heading, up) * right) * (PlanetSurfaceWalker.WalkSpeed / Math.Max(1, input));
        if (grounded)
        {
            var normal = new CollisionVector(support.Normal);
            tangent -= normal * CollisionVector.Dot(tangent, normal);
        }
        var travel = tangent * Dt;
        if (grounded)
        {
            var normal = new CollisionVector(support.Normal);
            var destinationUp = Up((new CollisionVector(state.Position) + travel).Planet);
            // Transport the lower cap along its current support plane while radial up changes.
            // This correction is included in the finite sweep, never applied as an unchecked snap.
            var capShift = CollisionVector.Dot((destinationUp - up) * Radius, normal);
            travel += up * Math.Max(0, -capShift / CollisionVector.Dot(up, normal));
        }
        if (exactSlide)
        {
            // Each pass sweeps the exact remaining motion; contact stops short and slides along the
            // contact plane. Unproved geometry fails closed through the conservative sweep.
            // A swimmer slides along a wall at the same depth. Else pushing against an overhang would press the body down.
            var moved = SlideHorizontal(g, state, travel, grounded ? new CollisionVector(support.Normal) : verticalSpeed is null ? default : up,
                limits, ref remaining, sweepStatic, out status, out var contacted);
            if (status != VolumeQueryStatus.Clear) return held;
            if (contacted)
            {
                travel = moved;
                tangent = (moved - up * CollisionVector.Dot(moved, up)) / Dt;
            }
        }
        else
        {
        var horizontal = Query(state,travel.Planet,WalkingStageRole.Horizontal,stages,wholeMotionPolicy,observation,
            horizontalBlockPolicy?block:default);
        status = horizontal.Status;
        var horizontalActionBlocked=horizontalBlockPolicy && block[0].Blocked;
        if (!horizontalActionBlocked && status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) return held;
        // Walls stop this action. No accumulated displacement, hidden snap or penetration recovery.
        var lateralBlocked = horizontalActionBlocked || status == VolumeQueryStatus.Contact;
        if (lateralBlocked) { travel = default; tangent = default; }
        }
        var next = state with { Position = (new CollisionVector(state.Position) + travel).Planet };
        // Ground support must be checked at the destination as well: a ledge begins falling.
        support = Support(next,WalkingStageRole.DestinationSupport,stages);
        status = support.Status;
        if (status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) return held;
        grounded = status == VolumeQueryStatus.Contact && CollisionVector.Dot(new CollisionVector(support.Normal), up) >= Walkable;
        var radial = CollisionVector.Dot(new CollisionVector(state.Velocity), up);
        var vertical = verticalSpeed is { } speed ? grounded && speed <= 0 ? 0 : speed
            : grounded && radial <= 0 ? 0 : radial - PlanetSurfaceWalker.GravityStrength * Dt;
        VolumeSweepResult fall;
        CollisionVector? beside = null;
        if (exactSlide)
        {
            // Landing stops outside radius plus skin, so the unchanged final clearance can pass.
            var drop = up * (vertical * Dt);
            var landing = next with { Position = (new CollisionVector(next.Position) + drop).Planet };
            fall = remaining <= 0 ? new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, 0)
                : !Valid(landing) || CollisionVector.Dot(Up(next.Position), Up(landing.Position)) <= 0
                    ? new(VolumeQueryStatus.Invalid, 0, default, g.Info, 0)
                    : ExactQuery(g, next, landing, drop, limits, ref remaining, sweepStatic);
            // A wall that leans back a little stops a fall right beside it, and the body would hang there. Fall along it.
            // In water the same contact would hold a rising body under water.
            var rises = verticalSpeed > 0;
            var steepest = rises ? Ceiling : Upright;
            Span<CollisionVector> walls = stackalloc CollisionVector[GuidePasses];
            for (var pass = 0; pass < GuidePasses && (vertical < 0 || rises) && fall.Status == VolumeQueryStatus.Contact; pass++)
            {
                var normal = new CollisionVector(fall.Normal);
                if (Math.Abs(CollisionVector.Dot(normal, up)) >= steepest) break;
                next = next with { Position = (new CollisionVector(next.Position) + drop * fall.Fraction).Planet };
                drop = SlideAlong(drop * (1 - fall.Fraction), normal, walls[..pass]);
                walls[pass] = normal;
                beside = drop;
                landing = next with { Position = (new CollisionVector(next.Position) + drop).Planet };
                fall = remaining <= 0 ? new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, 0)
                    : ExactQuery(g, next, landing, drop, limits, ref remaining, sweepStatic);
            }
        }
        else fall = Query(next, (up * (vertical * Dt)).Planet,WalkingStageRole.Fall,stages);
        status = fall.Status;
        if (status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)) return held;
        var fraction = fall.Status == VolumeQueryStatus.Contact ? fall.Fraction : 1;
        next = next with { Position = (new CollisionVector(next.Position) + (beside * fraction ?? up * (vertical * Dt * fraction))).Planet };
        if (fall.Status == VolumeQueryStatus.Contact)
        {
            grounded = vertical < 0 && CollisionVector.Dot(new CollisionVector(fall.Normal), up) >= Walkable;
            vertical = 0;
        }
        // A partial contact interpolates endpoints along the sweep. Verify the capsule
        // reconstructed from the published radial pose as well, under the same work budget.
        var clearance = Query(next, default,WalkingStageRole.Clearance,stages);
        status = clearance.Status;
        if (status != VolumeQueryStatus.Clear) return held;
        var nextUp = Up(next.Position);
        heading -= nextUp * CollisionVector.Dot(heading, nextUp);
        if (heading.Length < 1e-9) { status = VolumeQueryStatus.Invalid; return held; }
        next = next with { Heading = (heading / heading.Length).Planet, Velocity = (tangent + up * vertical).Planet };
        status = VolumeQueryStatus.Clear;
        return new(next, next.Position == state.Position ? PlanetWalkStatus.Held : PlanetWalkStatus.Moved, grounded);
    }

    internal const int SlidePasses = 4;
    // Two walls can meet in a corner. More contacts than that end the probe or the fall.
    private const int GuidePasses = 2;
    // Stop this far outside radius plus skin, so the unchanged final clearance stays decisive.
    internal const double SlideMargin = 1e-4;
    // Rise per metre of motion that frees a body from a surface it already moves along, under ten micrometres a pass.
    private const double SlideLift = 1e-4;

    private static CollisionVector SlideHorizontal(VolumeGeneration g, PlanetWalkState state, CollisionVector travel,
        CollisionVector ground, VolumeQueryLimits limits, ref int remaining, Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic,
        out VolumeQueryStatus status, out bool contacted)
    {
        contacted = false;
        status = VolumeQueryStatus.Clear;
        var start = new CollisionVector(state.Position);
        var position = start;
        var rest = travel;
        Span<CollisionVector> walls = stackalloc CollisionVector[SlidePasses];
        var count = 0;
        for (var pass = 0; pass < SlidePasses && rest.Length > 1e-12; pass++)
        {
            if (remaining <= 0) { status = VolumeQueryStatus.BudgetExceeded; return default; }
            var pose = state with { Position = position.Planet };
            var target = state with { Position = (position + rest).Planet };
            if (!Valid(target) || CollisionVector.Dot(Up(pose.Position), Up(target.Position)) <= 0)
            { status = VolumeQueryStatus.Invalid; return default; }
            var result = ExactQuery(g, pose, target, rest, limits, ref remaining, sweepStatic);
            status = result.Status;
            if (status == VolumeQueryStatus.Clear) { position += rest; break; }
            if (status != VolumeQueryStatus.Contact) return default;
            contacted = true;
            status = VolumeQueryStatus.Clear;
            position += rest * result.Fraction;
            rest *= 1 - result.Fraction;
            var normal = new CollisionVector(result.Normal);
            var steep = CollisionVector.Dot(normal, Up(position.Planet)) < Walkable;
            var parallel = CollisionVector.Dot(rest, normal) >= -1e-9 * rest.Length;
            if (steep && ground.Length > 0 && !parallel)
            {
                // Slide where the wall meets the ground. Removing only the motion into the wall would keep the climb
                // of the original direction and lift the body off the ground, or press it into a falling slope.
                var line = CollisionVector.Cross(normal, ground);
                if (line.Length < 1e-6) break;
                line /= line.Length;
                rest = line * CollisionVector.Dot(rest, line);
                var blocked = false;
                foreach (var wall in walls[..count]) blocked |= CollisionVector.Dot(rest, wall) < -1e-9 * rest.Length;
                if (blocked) break;
            }
            else
            {
                if (!steep) ground = normal;
                rest = SlideAlong(rest, normal, walls[..count]);
                // The body turns a little with the radial axis, and a sweep rounds. Either can report a surface that
                // the body only moves along, on every pass.
                if (parallel) rest += normal * (rest.Length * SlideLift);
            }
            if (steep) walls[count++] = normal;
        }
        return position - start;
    }

    // Removes the motion into the new contact. When the rest then leads back into an earlier contact, as between a
    // wall and sloped ground, the only common way is the line where both planes meet.
    internal static CollisionVector SlideAlong(CollisionVector rest, CollisionVector normal, ReadOnlySpan<CollisionVector> planes)
    {
        var into = CollisionVector.Dot(rest, normal);
        if (into >= 0) return rest;
        var slide = rest - normal * into;
        var limit = -1e-9 * rest.Length;
        foreach (var plane in planes)
        {
            if (CollisionVector.Dot(slide, plane) >= limit) continue;
            var line = CollisionVector.Cross(normal, plane);
            if (line.Length < 1e-6) return default;
            line /= line.Length;
            slide = line * CollisionVector.Dot(rest, line);
            foreach (var other in planes)
                if (CollisionVector.Dot(slide, other) < limit) return default;
            break;
        }
        return slide;
    }

    // One exact pass; an undecidable triangle falls back to the conservative sweep under the same allowance.
    private static VolumeSweepResult ExactQuery(VolumeGeneration g, PlanetWalkState pose, PlanetWalkState target,
        CollisionVector delta, VolumeQueryLimits limits, ref int remaining,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic)
    {
        var source = Body(pose);
        var end = Body(target);
        var result = VolumeCollision.SweepImpact(g, source, delta.Planet, new VolumeQueryLimits(remaining, limits.Iterations),
            SlideMargin, out var uncertain, end.A, end.B);
        remaining -= result.TriangleTests;
        if (uncertain)
        {
            if (remaining <= 0) return new(VolumeQueryStatus.BudgetExceeded, 0, default, g.Info, 0);
            result = VolumeCollision.Sweep(g, source, delta.Planet, new VolumeQueryLimits(remaining, limits.Iterations), end.A, end.B);
            remaining -= result.TriangleTests;
        }
        return sweepStatic is null ? result : CombineStatic(result, source, end, sweepStatic);
    }

    private static void RecordStageGuard(scoped Span<WalkingStageObservation> stages,WalkingStageRole role,
        VolumeSweepResult result)
    {
        if(stages.Length==6)stages[(int)role]=stages[(int)role] with
            { Terrain=WalkingStageResult.From(result),Combined=WalkingStageResult.From(result) };
    }

    private static VolumeSweepResult CombineStatic(VolumeSweepResult terrain, VolumeCapsule start, VolumeCapsule end,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult> sweepStatic)
    {
        if (terrain.Status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact))
            return terrain;
        var extra = sweepStatic(start, end);
        if (extra.Status == VolumeQueryStatus.Contact)
        {
            var normal = new CollisionVector(extra.Normal);
            if (!double.IsFinite(extra.Fraction) || extra.Fraction is < 0 or > 1 ||
                !normal.Finite || Math.Abs(normal.Length - 1) > 1e-5)
                return terrain with { Status = VolumeQueryStatus.Invalid };
        }
        if (extra.Status == VolumeQueryStatus.Clear || terrain.Status == VolumeQueryStatus.Contact &&
            extra.Status == VolumeQueryStatus.Contact && terrain.Fraction <= extra.Fraction)
            return terrain;
        return terrain with { Status = extra.Status, Fraction = extra.Fraction, Normal = extra.Normal };
    }
}

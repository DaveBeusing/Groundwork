using System.Numerics;

namespace Groundwork.Voxels;

public readonly record struct LooseSphereState(PlanetVector Position, Quaternion Orientation,
    PlanetVector Velocity, PlanetVector AngularVelocity, int RestTicks = 0)
{
    public bool Sleeping => RestTicks == LooseSpherePhysics.TicksToSleep;
}

public readonly record struct LooseSphereSettings(double Radius, double Friction, double Restitution);

public readonly record struct LooseSphereStep(LooseSphereState State, VolumeQueryStatus Status, int Sweeps);

/// <summary>Portable proposal for one fixed sphere step. Terrain and the caller's committed state stay immutable.</summary>
public static class LooseSpherePhysics
{
    public const double StepSeconds = 1d / 60;
    public const int TicksToSleep = 30;
    internal const double RestSpeed = 0.05;
    internal const double BounceThreshold = 0.35;
    private const double GroundResistance = 8;
    private const double MaximumLiftRadii = 0.5;

    public static LooseSphereStep Step(scoped VolumePhysicsRead terrain, LooseSphereState state,
        LooseSphereSettings settings, VolumeQueryLimits? limits = null)
        => Step(terrain, state, settings, limits, null);

    internal static LooseSphereStep Step(scoped VolumePhysicsRead terrain, LooseSphereState state,
        LooseSphereSettings settings, VolumeQueryLimits? limits, LooseBodyHoldTrace? trace, bool exhaustive = false, scoped Span<VolumeCollisionCoherentCache> coherentCache = default, bool projectedContact = false,
        scoped Span<LooseSphereTerrainContacts> terrainContacts = default
#if WP18_COLLISION_WORK_DIAGNOSTIC
        , VolumeCollisionWorkCounters? work = null
#endif
)
    {
#if WP18_COLLISION_WORK_DIAGNOSTIC
        using var stageResponse = work?.Enter(VolumeCollisionStage.SphereResponse) ?? default;
#endif
        var queryLimits = limits ?? VolumeQueryLimits.Default;
        var position = new CollisionVector(state.Position);
        var velocity = new CollisionVector(state.Velocity);
        var spin = new CollisionVector(state.AngularVelocity);
        var radius = position.Length;
        if (!queryLimits.Valid || !double.IsFinite(radius) || radius <= 0 ||
            !double.IsFinite(velocity.Length) || !double.IsFinite(spin.Length) || spin.Length > float.MaxValue ||
            !float.IsFinite(state.Orientation.LengthSquared()) || Math.Abs(state.Orientation.LengthSquared() - 1) > 1e-5 ||
            !double.IsFinite(settings.Radius) || settings.Radius <= 0 || settings.Radius > 32 * terrain.CellSizeMeters ||
            !(settings.Friction >= 0 && settings.Friction <= 1 && settings.Restitution >= 0 && settings.Restitution <= 1) ||
            state.RestTicks is < 0 or > TicksToSleep)
            return new(state, VolumeQueryStatus.Invalid, 0);
        if (state.Sleeping)
            return new(state, VolumeQueryStatus.Clear, 0);

        var up = position / radius;
        velocity -= up * (PlanetSurfaceWalker.GravityStrength * StepSeconds);
        var remaining = StepSeconds;
        var supported = false;
        var supportNormal = default(CollisionVector);
        var status = VolumeQueryStatus.Clear;
        var sweeps = 0;
        Span<VolumeContactProposal> contactStorage=stackalloc VolumeContactProposal[VolumeCollisionContactManifold.Capacity];
        var manifold=new VolumeCollisionContactManifold(contactStorage);
        var firstStart=position;
        while (sweeps < 2 && remaining > 0)
        {
            var delta = velocity * remaining;
            var body = new VolumeCapsule(position.Planet, position.Planet, settings.Radius);
            if(trace is not null) { trace.SweepCount=sweeps+1; trace.Sweeps[sweeps]=new() { Body=body, Displacement=delta.Planet, RemainingSeconds=remaining }; }
#if WP18_COLLISION_WORK_DIAGNOSTIC
            if(work is not null) work.Values.SphereSweepCalls++;
#endif
            var hit = sweeps==0
                ? terrain.SweepDiagnostic(body,delta.Planet,queryLimits,ref manifold,trace,sweeps,exhaustive,coherentCache,projectedContact
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , work: work
#endif
)
                : terrain.SweepDiagnostic(body,delta.Planet,queryLimits,trace,sweeps,exhaustive,coherentCache,projectedContact,
                    densityClear: position==firstStart
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , work: work
#endif
);
            if(trace is not null)
            {
                trace.Sweeps[sweeps].Result=hit;
                if(sweeps==0)
                {
                    trace.Sweeps[sweeps].ProposalCount=manifold.Available?manifold.Count:0;
                    trace.Sweeps[sweeps].Dropped=manifold.Dropped;
                    trace.Sweeps[sweeps].Truncated=manifold.Truncated;
                }
            }
            sweeps++;
            if (hit.Status == VolumeQueryStatus.Clear)
            {
                position += delta;
                remaining=0; // The ordinary Clear query authorized the entire remaining displacement.
                break;
            }
            if (hit.Status == VolumeQueryStatus.InitialOverlap && sweeps == 1)
                return RecoverOverlap(terrain, state, settings, queryLimits, hit, position, velocity, up, trace,
                    exhaustive, coherentCache, projectedContact, terrainContacts
#if WP18_COLLISION_WORK_DIAGNOSTIC
                    , work
#endif
);
            if (hit.Status != VolumeQueryStatus.Contact)
                return new(state, hit.Status, sweeps);

            status = VolumeQueryStatus.Contact;
            position += delta * hit.Fraction;
            remaining *= 1 - hit.Fraction;
            var normal = new CollisionVector(hit.Normal);
            ApplyContactResponse(ref velocity,ref spin,normal,up,settings,ref supported,ref supportNormal);
            if(!terrainContacts.IsEmpty) terrainContacts[0].Add(normal);
            if(sweeps==1 && manifold.Matches(terrain.CollisionIdentity,terrain.Terrain,body,delta.Planet,queryLimits,hit.Fraction))
            {
                for(int i=0;i<manifold.Count;i++)
                {
                    var secondary=manifold.Get(i).Normal;
                    if(VolumeCollisionContactManifold.SameDirection(normal,secondary)) continue;
                    ApplyContactResponse(ref velocity,ref spin,secondary,up,settings,ref supported,ref supportNormal);
                    if(!terrainContacts.IsEmpty) terrainContacts[0].Add(secondary);
                }
            }
            // Proposals never authorize motion. Only the next ordinary sweep may do so.
            // Exactly zero rounded displacement needs no geometry query or epsilon permission.
            var residual=velocity*remaining;
            if(residual.X==0 && residual.Y==0 && residual.Z==0) { remaining=0; break; }
            // Projected contact: the second ordinary sweep authorized motion only up to its contact.
            // Drop the rest of this step, as continuous solvers do at a time of impact, instead of
            // holding the whole proposal. A failed (non-Contact) sweep still holds as before.
            if(projectedContact && sweeps==2) { remaining=0; break; }
        }

        if(!double.IsFinite(velocity.Length) || !double.IsFinite(spin.Length)) return new(state,VolumeQueryStatus.Invalid,sweeps);
        if(remaining>0) return new(state,VolumeQueryStatus.BudgetExceeded,sweeps);

        if (!terrainContacts.IsEmpty) terrainContacts[0].Supported = supported;
        if (supported)
        {
            // Slip friction cannot dissipate pure rolling or spin about the contact normal.
            // Apply ground resistance once per step while preserving normal velocity.
            var decay = GroundDecay(settings.Friction);
            var normalVelocity = supportNormal * CollisionVector.Dot(velocity, supportNormal);
            velocity = normalVelocity + (velocity - normalVelocity) * decay;
            spin *= decay;
        }

        var speed = spin.Length;
        if (!double.IsFinite(velocity.Length) || !double.IsFinite(speed) || speed > float.MaxValue)
            return new(state, VolumeQueryStatus.Invalid, sweeps);
        var rest = supported && velocity.Length <= RestSpeed && speed <= RestSpeed ? state.RestTicks + 1 : 0;
        var orientation = state.Orientation;
        if (speed > 0)
        {
            var axis = spin / speed;
            var rotation = Quaternion.CreateFromAxisAngle(new Vector3((float)axis.X, (float)axis.Y, (float)axis.Z),
                (float)(speed * StepSeconds));
            orientation = Quaternion.Normalize(rotation * orientation);
        }
        if (rest == TicksToSleep)
        {
            velocity = default;
            spin = default;
        }
        return new(new(position.Planet, orientation, velocity.Planet, spin.Planet, rest), status, sweeps);
    }

    internal static double GroundDecay(double friction) => Math.Exp(-GroundResistance * friction * StepSeconds);

    // New terrain, such as another level of detail, can rise slightly into a resting sphere. Use the step's second
    // sweep to set it down again from a slightly higher pose, or hold it unchanged if that sweep fails. The sweep
    // rejects a lifted pose that touches the surface. As the lift stays below the radius, the lifted sphere contains
    // the whole path from the original center, so an accepted lift cannot have crossed a surface.
    private static LooseSphereStep RecoverOverlap(scoped VolumePhysicsRead terrain, LooseSphereState state,
        LooseSphereSettings settings, VolumeQueryLimits limits, VolumeSweepResult overlap, CollisionVector position,
        CollisionVector velocity, CollisionVector up, LooseBodyHoldTrace? trace, bool exhaustive,
        scoped Span<VolumeCollisionCoherentCache> coherentCache, bool projectedContact,
        scoped Span<LooseSphereTerrainContacts> terrainContacts
#if WP18_COLLISION_WORK_DIAGNOSTIC
        , VolumeCollisionWorkCounters? work
#endif
)
    {
        // Without a mesh normal the center itself is inside solid terrain. Such a body is buried, not resting.
        if (overlap.Normal == default) return new(state, VolumeQueryStatus.InitialOverlap, 1);
        var lift = up * (settings.Radius * MaximumLiftRadii);
        var lifted = position + lift;
        var descent = lift * -1;
        var body = new VolumeCapsule(lifted.Planet, lifted.Planet, settings.Radius);
        if (trace is not null)
        {
            trace.SweepCount = 2;
            trace.Sweeps[1] = new() { Body = body, Displacement = descent.Planet };
        }
#if WP18_COLLISION_WORK_DIAGNOSTIC
        if (work is not null) work.Values.SphereSweepCalls++;
#endif
        var hit = terrain.SweepDiagnostic(body, descent.Planet, limits, trace, 1, exhaustive, coherentCache, projectedContact
#if WP18_COLLISION_WORK_DIAGNOSTIC
            , work: work
#endif
);
        if (trace is not null) trace.Sweeps[1].Result = hit;
        if (hit.Status != VolumeQueryStatus.Contact) return new(state, VolumeQueryStatus.InitialOverlap, 2);
        // The correction adds no speed. The next tick continues with ordinary motion.
        var normal = new CollisionVector(hit.Normal);
        if (!terrainContacts.IsEmpty) terrainContacts[0].Add(normal);
        velocity -= normal * Math.Min(0, CollisionVector.Dot(velocity, normal));
        return new(state with
        {
            Position = (lifted + descent * hit.Fraction).Planet, Velocity = velocity.Planet, RestTicks = 0
        }, VolumeQueryStatus.Contact, 2);
    }

    // The existing unit-mass impulse/friction projector, shared by primary and bounded
    // original secondary proposals. Each normal rechecks inward velocity after prior impulses.
    private static void ApplyContactResponse(ref CollisionVector velocity,ref CollisionVector spin,CollisionVector normal,
        CollisionVector up,LooseSphereSettings settings,ref bool supported,ref CollisionVector supportNormal)
    {
        var inward=CollisionVector.Dot(velocity,normal);
        if(!supported && CollisionVector.Dot(normal,up)>=0.7 && inward<0 && -inward<=BounceThreshold)
        { supported=true; supportNormal=normal; }
        if(inward>=0) return;
        var restitution=-inward>BounceThreshold?settings.Restitution:0;
        var normalImpulse=-(1+restitution)*inward;
        velocity+=normal*normalImpulse;
        var arm=normal*-settings.Radius;
        var slip=velocity+CollisionVector.Cross(spin,arm);
        var tangent=slip-normal*CollisionVector.Dot(slip,normal);
        var slipSpeed=tangent.Length;
        if(slipSpeed>0)
        {
            var impulse=tangent/slipSpeed*-Math.Min(slipSpeed/3.5,settings.Friction*normalImpulse);
            velocity+=impulse;
            spin+=CollisionVector.Cross(normal*-1,impulse)*(2.5/settings.Radius);
        }
    }
}

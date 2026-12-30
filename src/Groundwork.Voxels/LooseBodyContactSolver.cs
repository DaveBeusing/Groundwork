using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

/// <summary>Terrain normals that one sphere step met, at most two. They only predict the next pair solve.</summary>
internal struct LooseSphereTerrainContacts
{
    // Single precision is enough for a prediction and halves the storage of every body slot.
    private Vector3 _first, _second;
    internal int Count;
    internal bool Supported;

    internal readonly CollisionVector First => new(_first.X, _first.Y, _first.Z);
    internal readonly CollisionVector Second => new(_second.X, _second.Y, _second.Z);

    internal void Add(CollisionVector normal)
    {
        var value = new Vector3((float)normal.X, (float)normal.Y, (float)normal.Z);
        if (Count == 0) { _first = value; Count = 1; }
        else if (Vector3.Dot(_first, value) < 0.999f) { _second = value; Count = 2; }
    }
}

/// <summary>Bounded sphere-sphere contacts for one 60 Hz step. It proposes velocities only. The ordinary terrain
/// sweeps remain the only authority for motion.</summary>
internal sealed class LooseBodyContactSolver
{
    internal const int MaximumContacts = 960, MaximumPasses = 6;
    private const int Iterations = 12, RelaxIterations = 4;
    private const double Step = LooseSpherePhysics.StepSeconds;
    // Fractions of the summed radii. Touching bodies keep a slight overlap, so a resting contact does not flicker.
    private const double SlopRadii = 0.005, TouchRadii = 0.01, MarginRadii = 0.05, WakeOverlapRadii = 0.02;
    private const double RecoveryRate = 0.2 / Step, MaximumRecoverySpeed = 1;
    private const double ConvergedSpeed = 1e-7;

    internal struct Body
    {
        internal int Slot, RestTicks;
        internal bool Fixed, Touched, Supported;
        internal double Radius, InverseMass, Friction, Restitution, Reach, Margin;
        internal CollisionVector Position, StartVelocity, LastVelocity, StartSpin, Gravity, Velocity, Spin, Biased;
        internal LooseSphereTerrainContacts Terrain;
        internal double TerrainImpulse0, TerrainImpulse1;
        internal CollisionVector TerrainFriction0, TerrainFriction1;
    }
    private struct Contact
    {
        internal int A, B, SlotB; // B is negative for a sleeping body, which has no velocity.
        internal bool Latched;
        internal double RadiusB, InverseMassB, Friction, Restitution, Gap, Bounce, Approach, NormalImpulse;
        internal CollisionVector Offset, Normal, FrictionImpulse;
    }

    private readonly Body[] _bodies = new Body[LooseBodyFleet.MaximumActive];
    private readonly Contact[] _contacts = new Contact[MaximumContacts];
    private int _contactCount, _keptContacts;
    internal int BodyCount { get; private set; }
    internal int LatchedContacts { get; private set; }
    internal int Dropped { get; private set; }

    internal static long FixedStorageBytes => 1024L + LooseBodyFleet.MaximumActive * (long)Unsafe.SizeOf<Body>() +
        MaximumContacts * (long)Unsafe.SizeOf<Contact>();

    internal ref Body this[int index] => ref _bodies[index];

    internal void Begin() => BodyCount = _contactCount = Dropped = 0;

    internal void Add(int slot, in LooseSphereState state, in LooseSphereSettings settings, bool isFixed,
        in LooseSphereTerrainContacts terrain)
    {
        var position = new CollisionVector(state.Position);
        var gravity = position / position.Length * -(PlanetSurfaceWalker.GravityStrength * Step);
        var velocity = isFixed ? default : new CollisionVector(state.Velocity) + gravity;
        var radius = settings.Radius;
        _bodies[BodyCount++] = new()
        {
            Slot = slot, RestTicks = state.RestTicks, Fixed = isFixed, Radius = radius,
            InverseMass = isFixed ? 0 : 1 / (radius * radius * radius), Friction = settings.Friction,
            Restitution = settings.Restitution, Margin = MarginRadii * radius,
            Reach = velocity.Length * Step + MarginRadii * radius,
            Position = position, StartVelocity = velocity, LastVelocity = velocity, StartSpin = isFixed ? default : new(state.AngularVelocity),
            Gravity = gravity, Terrain = terrain
        };
    }

    // Each pass starts again from the original velocities. It keeps the pairs of the passes before it and adds those
    // that only the solved velocities bring together, so an impulse travels through several bodies in one step.
    internal void BeginPass()
    {
        LatchedContacts = Dropped = 0;
        for (int i = 0; i < _contactCount; i++)
        {
            ref var contact = ref _contacts[i];
            contact.Latched = false;
            contact.Gap = contact.Bounce = contact.Approach = contact.NormalImpulse = 0;
            contact.Normal = contact.FrictionImpulse = default;
        }
        _keptContacts = _contactCount;
        for (int i = 0; i < BodyCount; i++)
        {
            ref var body = ref _bodies[i];
            body.Velocity = body.StartVelocity; body.Spin = body.StartSpin;
            body.TerrainImpulse0 = body.TerrainImpulse1 = 0;
            body.TerrainFriction0 = body.TerrainFriction1 = default;
            body.Touched = body.Supported = false;
        }
        for (int a = 0; a < BodyCount; a++)
        {
            ref readonly var first = ref _bodies[a];
            for (int b = a + 1; b < BodyCount; b++)
            {
                ref readonly var second = ref _bodies[b];
                var offset = second.Position - first.Position;
                double reach = first.Radius + second.Radius + first.Reach + second.Reach;
                if (Math.Abs(offset.X) > reach || CollisionVector.Dot(offset, offset) > reach * reach ||
                    !Near(offset, first, second.LastVelocity, second.Radius + second.Margin)) continue;
                Append(a, b, second.Slot, offset, second.Radius, second.InverseMass, second.Friction, second.Restitution);
            }
        }
    }

    internal void AddSleeper(int a, int slot, CollisionVector position, in LooseSphereSettings settings)
    {
        ref readonly var first = ref _bodies[a];
        var offset = position - first.Position;
        if (Near(offset, first, default, settings.Radius))
            Append(a, -1, slot, offset, settings.Radius, 0, settings.Friction, settings.Restitution);
    }

    // Whether the pair comes close in this step, with the velocities that the previous pass solved.
    private static bool Near(CollisionVector offset, in Body a, CollisionVector velocityB, double extentB)
    {
        double limit = a.Radius + a.Margin + extentB;
        var relative = velocityB - a.LastVelocity;
        double speed = CollisionVector.Dot(relative, relative);
        double time = speed > 0 ? Math.Clamp(-CollisionVector.Dot(offset, relative) / speed, 0, Step) : 0;
        var at = offset + relative * time;
        return CollisionVector.Dot(at, at) <= limit * limit;
    }

    private void Append(int a, int b, int slotB, CollisionVector offset, double radiusB, double inverseMassB,
        double friction, double restitution)
    {
        ref readonly var first = ref _bodies[a];
        if (first.InverseMass + inverseMassB == 0) return;
        for (int i = 0; i < _keptContacts; i++) if (_contacts[i].A == a && _contacts[i].SlotB == slotB) return;
        if (_contactCount == MaximumContacts) { Dropped++; return; }
        _contacts[_contactCount++] = new()
        {
            A = a, B = b, SlotB = slotB, Offset = offset, RadiusB = radiusB, InverseMassB = inverseMassB,
            Friction = Math.Sqrt(first.Friction * friction), Restitution = Math.Max(first.Restitution, restitution)
        };
    }

    /// <summary>Solves the pass. Returns false when a body moves so differently that its contacts must be collected again.</summary>
    internal bool Solve()
    {
        if (_contactCount == 0) return true;
        Iterate(Iterations, recover: true);
        for (int i = 0; i < BodyCount; i++) _bodies[i].Biased = _bodies[i].Velocity;
        // The recovery speed separates overlapping bodies in this step only and must not become momentum.
        Iterate(RelaxIterations, recover: false);
        Span<double> lift = stackalloc double[LooseBodyFleet.MaximumActive];
        lift.Clear();
        for (int i = 0; i < _contactCount; i++)
        {
            ref readonly var contact = ref _contacts[i];
            if (!contact.Latched) continue;
            LatchedContacts++;
            ref var a = ref _bodies[contact.A];
            var impulse = contact.Normal * contact.NormalImpulse + contact.FrictionImpulse;
            a.Touched = true;
            lift[contact.A] += CollisionVector.Dot(impulse, a.Gravity) * a.InverseMass;
            if (contact.B < 0) continue;
            ref var b = ref _bodies[contact.B];
            b.Touched = true;
            lift[contact.B] -= CollisionVector.Dot(impulse, b.Gravity) * b.InverseMass;
        }
        bool covered = true;
        for (int i = 0; i < BodyCount; i++)
        {
            ref var body = ref _bodies[i];
            // Other bodies carry this one when their normal and friction impulses return at least half of this step's gravity.
            body.Supported = lift[i] >= 0.5 * CollisionVector.Dot(body.Gravity, body.Gravity);
            if ((body.Biased - body.LastVelocity).Length * Step <= body.Margin) continue;
            body.LastVelocity = body.Biased;
            body.Reach = body.Biased.Length * Step + body.Margin;
            covered = false;
        }
        return covered;
    }

    private void Iterate(int count, bool recover)
    {
        for (int iteration = 0; iteration < count; iteration++)
        {
            double change = 0;
            for (int i = 0; i < _contactCount; i++) change = Math.Max(change, SolveContact(ref _contacts[i], recover));
            for (int i = 0; i < BodyCount; i++)
            {
                ref var body = ref _bodies[i];
                if (body.Terrain.Count == 0 || body.Fixed) continue;
                change = Math.Max(change, SolveTerrain(ref body, body.Terrain.First, ref body.TerrainImpulse0, ref body.TerrainFriction0));
                if (body.Terrain.Count == 2)
                    change = Math.Max(change, SolveTerrain(ref body, body.Terrain.Second, ref body.TerrainImpulse1, ref body.TerrainFriction1));
            }
            if (change <= ConvergedSpeed) return;
        }
    }

    private double SolveContact(ref Contact contact, bool recover)
    {
        ref var a = ref _bodies[contact.A];
        var velocityB = contact.B < 0 ? default : _bodies[contact.B].Velocity;
        var relative = velocityB - a.Velocity;
        double radii = a.Radius + contact.RadiusB;
        if (!contact.Latched)
        {
            // The normal is the one at the time of impact, so spheres that pass each other are not stopped.
            if (!Meets(contact.Offset, relative, radii, a.Gravity, out contact.Normal)) return 0;
            contact.Latched = true;
            contact.Gap = CollisionVector.Dot(contact.Offset, contact.Normal) - radii;
            double approach = -CollisionVector.Dot(relative, contact.Normal);
            contact.Approach = approach;
            if (approach > LooseSpherePhysics.BounceThreshold) contact.Bounce = contact.Restitution * approach;
        }
        var normal = contact.Normal;
        double target;
        if (contact.Gap >= 0) target = contact.Bounce > 0 ? contact.Bounce : -contact.Gap / Step;
        else
        {
            double depth = -contact.Gap - SlopRadii * radii;
            target = recover && depth > 0 ? Math.Min(depth * RecoveryRate, MaximumRecoverySpeed) : 0;
            target = Math.Max(target, contact.Bounce);
        }
        double inverseMass = a.InverseMass + contact.InverseMassB;
        double speed = CollisionVector.Dot(relative, normal);
        contact.Approach = Math.Max(contact.Approach, -speed);
        double impulse = Math.Max(0, contact.NormalImpulse + (target - speed) / inverseMass);
        double added = impulse - contact.NormalImpulse;
        contact.NormalImpulse = impulse;
        a.Velocity -= normal * (added * a.InverseMass);
        if (contact.B >= 0) _bodies[contact.B].Velocity += normal * (added * contact.InverseMassB);
        double change = Math.Abs(added) * inverseMass;
        double limit = contact.Friction * impulse;
        if (limit == 0 && contact.FrictionImpulse == default) return change;

        // Tangential slip at the contact point. A solid sphere answers an impulse there with 3.5 times 1/mass.
        velocityB = contact.B < 0 ? default : _bodies[contact.B].Velocity;
        var surfaceSpin = a.Spin * a.Radius;
        if (contact.B >= 0) surfaceSpin += _bodies[contact.B].Spin * contact.RadiusB;
        var slip = velocityB - a.Velocity - CollisionVector.Cross(surfaceSpin, normal);
        slip -= normal * CollisionVector.Dot(slip, normal);
        var friction = Limit(contact.FrictionImpulse - slip / (3.5 * inverseMass), limit);
        var push = friction - contact.FrictionImpulse;
        contact.FrictionImpulse = friction;
        var turn = CollisionVector.Cross(normal, push) * -2.5;
        a.Velocity -= push * a.InverseMass;
        a.Spin += turn * (a.InverseMass / a.Radius);
        if (contact.B >= 0)
        {
            ref var b = ref _bodies[contact.B];
            b.Velocity += push * b.InverseMass;
            b.Spin += turn * (b.InverseMass / b.Radius);
        }
        return Math.Max(change, push.Length * inverseMass);
    }

    // Predicts the ground reaction, so a body that lies on the terrain can carry others. Units are speeds.
    private static double SolveTerrain(ref Body body, CollisionVector normal, ref double impulse, ref CollisionVector friction)
    {
        double next = Math.Max(0, impulse - CollisionVector.Dot(body.Velocity, normal));
        double added = next - impulse;
        impulse = next;
        body.Velocity += normal * added;
        double limit = body.Friction * next;
        if (limit == 0 && friction == default) return Math.Abs(added);
        var slip = body.Velocity - CollisionVector.Cross(body.Spin * body.Radius, normal);
        slip -= normal * CollisionVector.Dot(slip, normal);
        var total = Limit(friction - slip / 3.5, limit);
        var push = total - friction;
        friction = total;
        body.Velocity += push;
        body.Spin += CollisionVector.Cross(normal, push) * (-2.5 / body.Radius);
        return Math.Max(Math.Abs(added), push.Length);
    }

    private static CollisionVector Limit(CollisionVector value, double limit)
    {
        double length = value.Length;
        return length <= limit ? value : value * (limit / length);
    }

    private static bool Meets(CollisionVector offset, CollisionVector relative, double radii, CollisionVector gravity,
        out CollisionVector normal)
    {
        double squared = CollisionVector.Dot(offset, offset), closing = CollisionVector.Dot(offset, relative);
        double outside = squared - radii * radii;
        normal = default;
        if (outside <= 0)
        {
            double distance = Math.Sqrt(squared);
            // Coincident centers have no direction. Planet up is the same for every replay.
            normal = distance > 1e-9 * radii ? offset / distance : gravity / -gravity.Length;
            return closing < 0 || radii - distance > SlopRadii * radii;
        }
        if (closing >= 0) return false;
        double speed = CollisionVector.Dot(relative, relative);
        double root = closing * closing - speed * outside;
        if (root < 0) return false;
        double time = outside / (-closing + Math.Sqrt(root));
        if (time > Step) return false;
        var at = offset + relative * time;
        normal = at / at.Length;
        return true;
    }

    /// <summary>Finds the next sleeper that was hit harder than a resting contact presses, or that overlaps an active body.</summary>
    internal int NextHitSleeper(ref int cursor)
    {
        while (cursor < _contactCount)
        {
            ref readonly var contact = ref _contacts[cursor++];
            if (contact.B < 0 && contact.Latched && (contact.Approach > LooseSpherePhysics.BounceThreshold ||
                contact.Gap < -WakeOverlapRadii * (_bodies[contact.A].Radius + contact.RadiusB))) return contact.SlotB;
        }
        return -1;
    }

    /// <summary>Finds the next pair in which a sleeper touched an active body before this step.</summary>
    internal bool NextTouchingSleeper(ref int cursor, out int active, out int sleeper)
    {
        while (cursor < _contactCount)
        {
            ref readonly var contact = ref _contacts[cursor++];
            if (contact.B >= 0 || !Touching(contact.Offset, _bodies[contact.A].Radius + contact.RadiusB)) continue;
            active = _bodies[contact.A].Slot; sleeper = contact.SlotB;
            return true;
        }
        active = sleeper = -1;
        return false;
    }

    internal static bool Touching(CollisionVector offset, double radii)
    {
        double reach = radii * (1 + TouchRadii);
        return CollisionVector.Dot(offset, offset) <= reach * reach;
    }

    /// <summary>The state whose ordinary step realizes the solved velocity. That step adds gravity itself. Where the
    /// terrain carries the body, only the body's own weight presses on it, so a loaded body does not bounce.</summary>
    internal static LooseSphereState Input(in Body body, in LooseSphereState state)
    {
        var velocity = body.Biased - body.Gravity;
        if (body.TerrainImpulse0 > 0)
            velocity += body.Terrain.First * Math.Min(0, CollisionVector.Dot(body.Gravity, body.Terrain.First));
        if (body.TerrainImpulse1 > 0)
            velocity += body.Terrain.Second * Math.Min(0, CollisionVector.Dot(body.Gravity, body.Terrain.Second));
        return state with { Velocity = velocity.Planet, AngularVelocity = body.Spin.Planet };
    }

    /// <summary>The velocity that one step's gravity cancels exactly.</summary>
    internal static PlanetVector GravityCompensation(PlanetVector position)
    {
        var p = new CollisionVector(position);
        return (p / p.Length * (PlanetSurfaceWalker.GravityStrength * Step)).Planet;
    }

    /// <summary>Removes the recovery speed and lets a body rest on other bodies.</summary>
    internal static LooseSphereState Output(in Body body, in LooseSphereState result, in LooseSphereTerrainContacts terrain,
        double friction)
    {
        if (result.Sleeping) return result;
        var velocity = new CollisionVector(result.Velocity) - (body.Biased - body.Velocity);
        if (terrain.Count > 0) velocity -= terrain.First * Math.Min(0, CollisionVector.Dot(velocity, terrain.First));
        if (terrain.Count > 1) velocity -= terrain.Second * Math.Min(0, CollisionVector.Dot(velocity, terrain.Second));
        var spin = new CollisionVector(result.AngularVelocity);
        int rest = result.RestTicks;
        if (body.Supported && !terrain.Supported)
        {
            spin *= LooseSpherePhysics.GroundDecay(friction);
            rest = velocity.Length <= LooseSpherePhysics.RestSpeed && spin.Length <= LooseSpherePhysics.RestSpeed ? body.RestTicks + 1 : 0;
            if (rest == LooseSpherePhysics.TicksToSleep) velocity = spin = default;
        }
        return result with { Velocity = velocity.Planet, AngularVelocity = spin.Planet, RestTicks = rest };
    }
}

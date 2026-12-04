using Groundwork.Core;
using Groundwork.Voxels;
using static Groundwork.Physics.Bepu.SolverMath;

namespace Groundwork.Physics.Bepu;

/// <summary>Single-owner 60 Hz proposals. The host must serialize terrain and publication through CommitResults.
/// No BEPU state is authoritative. A failed/rejected publication is retried from the caller's unchanged snapshot.</summary>
public sealed class SolverAdapter : IDisposable
{
    public const int MaximumBodies = 16;
    public const int MaximumChildren = 64;
    public const int MaximumConstraints = 16;
    public const int MaximumTerrainTriangles = 4096;
    public const int MaximumScannedTriangles = 131072;
    public const int MaximumContacts = 1024;
    public const int MaximumManifolds = 256;
    public const double MaximumLinearSpeed = 10;
    public const double MaximumAngularSpeed = 10;
    public const double MaximumBodyRadius = 8;
    public const double MaximumIslandRadius = 16;
    public const double MaximumTriangleCoordinate = 128;
    public const double MaximumMassRatio = 1000;
    private readonly object identity = new();
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private readonly BepuSolverKernel kernel;
    private readonly long maximumRetainedPoolBytes;
    private readonly SolverBody[] bodies = new SolverBody[MaximumBodies];
    private readonly AggregateBodyState[] inputs = new AggregateBodyState[MaximumBodies];
    private readonly AggregateBodyState[] outputs = new AggregateBodyState[MaximumBodies];
    private readonly AggregateWrench[] forces = new AggregateWrench[MaximumBodies];
    private readonly SolverBallSocket[] joints = new SolverBallSocket[MaximumConstraints];
    private readonly VolumePhysicsTriangle[] triangles = new VolumePhysicsTriangle[MaximumTerrainTriangles];
    private readonly SolverContact[] contacts = new SolverContact[MaximumContacts];
    private readonly double[] radii = new double[MaximumBodies];
    private SolverProposal last;
    private ulong serial;
    private bool disposed;
    private bool capacityFault;
    private long poolHighWaterBytes;

    /// <summary>Optional caller retention ceiling, checked after construction and each solve.
    /// This is not a hard transient allocation quota. Exceeding it faults/disposes this working context.</summary>
    public SolverAdapter(long maximumRetainedPoolBytes = long.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRetainedPoolBytes);
        this.maximumRetainedPoolBytes = maximumRetainedPoolBytes;
        kernel = new();
        poolHighWaterBytes = kernel.PoolCapacityBytes;
        if (kernel.PoolCapacityBytes > maximumRetainedPoolBytes)
        {
            kernel.Dispose();
            throw new ArgumentOutOfRangeException(nameof(maximumRetainedPoolBytes), "Ceiling is below initial solver capacity.");
        }
    }

    public long PoolCapacityBytes { get { RequireOwner(); return kernel.PoolCapacityBytes; } }
    public long PoolHighWaterBytes { get { RequireOwner(); return poolHighWaterBytes; } }

    /// <summary>Build a provisional tick from one admitted borrowed terrain read. Inputs may be permuted as pairs.
    /// A pause or failure never advances the accepted body tick or mutates any supplied state.</summary>
    public SolverProposal Propose(scoped VolumePhysicsRead read, ReadOnlySpan<SolverBody> definitions,
        ReadOnlySpan<AggregateBodyState> states, ReadOnlySpan<AggregateWrench> wrenches,
        PlanetVector gravity, ReadOnlySpan<SolverBallSocket> constraints = default, bool paused = false)
    {
        RequireOwner();
        last = default; // Invalidate every prior ticket, including on an invalid next request.
        if (disposed || capacityFault) return Finish(SolverStatus.Disposed);
        if (serial == ulong.MaxValue) return Finish(SolverStatus.CapacityExceeded);
        serial++;
        if (definitions.Length > MaximumBodies || constraints.Length > MaximumConstraints)
            return Finish(SolverStatus.CapacityExceeded);
        if (definitions.IsEmpty || definitions.Length != states.Length ||
            (!wrenches.IsEmpty && wrenches.Length != states.Length) || !IsFinite(gravity) || Length(gravity) > 100)
            return Finish(SolverStatus.InvalidInput);
        int count = definitions.Length, children = 0;
        double minimumMass = double.MaxValue, maximumMass = 0;
        for (int i = 0; i < count; i++)
        {
            var body = definitions[i]; var state = states[i]; var wrench = wrenches.IsEmpty ? default : wrenches[i];
            if (body.Definition is null || !AggregateDynamics.IsValid(body.Definition, state) ||
                state.Tick == ulong.MaxValue || body.Shape is not (SolverShapeKind.AggregateBoxes or SolverShapeKind.Sphere) ||
                !IsFinite(wrench.Force) || !IsFinite(wrench.Torque) || Length(wrench.Force) > AggregateDynamics.MaximumForce ||
                Length(wrench.Torque) > AggregateDynamics.MaximumTorque)
                return Finish(SolverStatus.InvalidInput);
            var properties = body.Definition.MassProperties;
            if (properties.Mass < 0.1 || properties.Mass > 10000 || Length(properties.LocalCenterOfMass) > 8)
                return Finish(SolverStatus.InvalidInput);
            minimumMass = Math.Min(minimumMass, properties.Mass); maximumMass = Math.Max(maximumMass, properties.Mass);
            children += body.Definition.Elements.Length;
            if (children > MaximumChildren) return Finish(SolverStatus.CapacityExceeded);
            double radius = body.Shape == SolverShapeKind.Sphere ? body.SphereRadius : 0;
            if (body.Shape == SolverShapeKind.Sphere && (!double.IsFinite(radius) || radius < 0.05 || radius > MaximumBodyRadius))
                return Finish(SolverStatus.InvalidInput);
            foreach (var element in body.Definition.Elements)
            {
                if (element.Size.X < 0.1 || element.Size.Y < 0.1 || element.Size.Z < 0.1)
                    return Finish(SolverStatus.InvalidInput);
                if (body.Shape == SolverShapeKind.AggregateBoxes)
                    radius = Math.Max(radius, Length(Subtract(element.LocalCenter, properties.LocalCenterOfMass)) + Length(element.Size) * 0.5);
            }
            if (radius > MaximumBodyRadius) return Finish(SolverStatus.InvalidInput);
            var velocity = AggregateDynamics.GetLinearVelocity(body.Definition, state);
            var spin = AggregateDynamics.GetAngularVelocity(body.Definition, state);
            _ = properties.Inertia.TryInverse(out var inverse);
            var predictedVelocity = Add(velocity, Scale(Add(Scale(wrench.Force, 1 / properties.Mass), gravity), AggregateDynamics.StepSeconds));
            var predictedMomentum = Add(state.AngularMomentum, Scale(wrench.Torque, AggregateDynamics.StepSeconds));
            var predictedSpin = Rotate(state.Orientation, inverse.Multiply(InverseRotate(state.Orientation, predictedMomentum)));
            if (Length(velocity) > MaximumLinearSpeed || Length(predictedVelocity) > MaximumLinearSpeed ||
                Length(spin) > MaximumAngularSpeed || Length(predictedSpin) > MaximumAngularSpeed ||
                radius * Math.Max(Length(spin), Length(predictedSpin)) * AggregateDynamics.StepSeconds > 0.025)
                return Finish(SolverStatus.InvalidInput);
            int slot = i;
            while (slot > 0 && bodies[slot - 1].Definition.Id > body.Definition.Id)
            {
                bodies[slot] = bodies[slot - 1]; inputs[slot] = inputs[slot - 1]; forces[slot] = forces[slot - 1]; radii[slot] = radii[slot - 1]; slot--;
            }
            bodies[slot] = body; inputs[slot] = state; forces[slot] = wrench; radii[slot] = radius;
        }
        if (maximumMass / minimumMass > MaximumMassRatio) return Finish(SolverStatus.InvalidInput);
        for (int i = 1; i < count; i++)
            if (inputs[i].BodyId == inputs[i - 1].BodyId || inputs[i].Tick != inputs[0].Tick)
                return Finish(SolverStatus.InvalidInput);
        for (int i = 0; i < constraints.Length; i++)
        {
            var joint = constraints[i];
            if (joint.Id == 0 || joint.BodyA == joint.BodyB || !Contains(joint.BodyA, count) || !Contains(joint.BodyB, count) ||
                !IsFinite(joint.LocalAnchorA) || !IsFinite(joint.LocalAnchorB) || Length(joint.LocalAnchorA) > 8 || Length(joint.LocalAnchorB) > 8)
                return Finish(SolverStatus.InvalidInput);
            int slot = i;
            while (slot > 0 && joints[slot - 1].Id > joint.Id) { joints[slot] = joints[slot - 1]; slot--; }
            joints[slot] = joint;
        }
        for (int i = 1; i < constraints.Length; i++) if (joints[i].Id == joints[i - 1].Id) return Finish(SolverStatus.InvalidInput);
        if (paused) return Finish(SolverStatus.Paused, read.Stamp, read.Terrain, count);
        var firstCenter = AggregateDynamics.GetCenterOfMass(bodies[0].Definition, inputs[0]);
        var origin = new PlanetVector(Snap(firstCenter.X), Snap(firstCenter.Y), Snap(firstCenter.Z));
        var low = new PlanetVector(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        var high = new PlanetVector(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
        for (int i = 0; i < count; i++)
        {
            var center = AggregateDynamics.GetCenterOfMass(bodies[i].Definition, inputs[i]);
            if (Length(Subtract(center, origin)) > MaximumIslandRadius) return Finish(SolverStatus.InvalidInput);
            // Radius covers every orientation; translation/recovery margin bounds the admitted single-substep path.
            double reach = radii[i] + (MaximumLinearSpeed + 2) * AggregateDynamics.StepSeconds + 0.05;
            low = Min(low, Subtract(center, new(reach, reach, reach)));
            high = Max(high, Add(center, new(reach, reach, reach)));
        }
        var geometry = read.CopyTriangles(low, high, triangles, MaximumScannedTriangles);
        if (geometry.Status != VolumeQueryStatus.Clear)
            return Finish(geometry.Status == VolumeQueryStatus.BudgetExceeded ? SolverStatus.CapacityExceeded :
                geometry.Status == VolumeQueryStatus.Invalid ? SolverStatus.InvalidInput : SolverStatus.CoverageUnavailable,
                read.Stamp, read.Terrain, count, scanned: geometry.ScannedTriangles, origin: origin);
        for (int i = 0; i < geometry.Count; i++)
            if (!VertexWithin(triangles[i].A, origin) || !VertexWithin(triangles[i].B, origin) || !VertexWithin(triangles[i].C, origin))
                return Finish(SolverStatus.InvalidInput, read.Stamp, read.Terrain, count, scanned: geometry.ScannedTriangles, origin: origin);
        // Existing authoritative density check rejects centres buried inside solid terrain. These are adapter-only queries.
        int sweeps = 0, scanned = geometry.ScannedTriangles;
        for (int i = 0; i < count; i++)
        {
            var center = AggregateDynamics.GetCenterOfMass(bodies[i].Definition, inputs[i]);
            int remaining = MaximumScannedTriangles - scanned;
            if (remaining <= 0)
                return Finish(SolverStatus.CapacityExceeded, read.Stamp, read.Terrain, count, scanned: scanned, sweeps: sweeps, origin: origin);
            var initial = read.Sweep(new(center, center, 0.001), default, new VolumeQueryLimits(remaining, 8)); sweeps++; scanned += initial.TriangleTests;
            if (initial.Status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact))
                return Finish(initial.Status == VolumeQueryStatus.BudgetExceeded ? SolverStatus.CapacityExceeded : SolverStatus.CoverageUnavailable,
                    read.Stamp, read.Terrain, count, scanned: scanned, sweeps: sweeps, origin: origin);
        }
        var status = kernel.Solve(bodies.AsSpan(0, count), inputs.AsSpan(0, count), forces.AsSpan(0, count), gravity,
            joints.AsSpan(0, constraints.Length), origin, triangles.AsSpan(0, geometry.Count), outputs, contacts, out int contactCount);
        poolHighWaterBytes = Math.Max(poolHighWaterBytes, kernel.PoolCapacityBytes);
        if (kernel.PoolCapacityBytes > maximumRetainedPoolBytes)
        {
            capacityFault = true; kernel.Dispose();
            return Finish(SolverStatus.CapacityExceeded, read.Stamp, read.Terrain, count,
                scanned: scanned, sweeps: sweeps, origin: origin);
        }
        if (status == SolverStatus.Ready)
        {
            for (int i = 0; i < count; i++)
            {
                var candidate = outputs[i];
                var oldCenter = AggregateDynamics.GetCenterOfMass(bodies[i].Definition, inputs[i]);
                if (!AggregateDynamics.IsValid(bodies[i].Definition, candidate) || candidate.BodyId != inputs[i].BodyId ||
                    candidate.Revision != inputs[i].Revision || candidate.Tick != inputs[i].Tick + 1)
                { status = SolverStatus.NumericalFailure; break; }
                double angularSpeed = Length(AggregateDynamics.GetAngularVelocity(bodies[i].Definition, candidate));
                if (Length(AggregateDynamics.GetLinearVelocity(bodies[i].Definition, candidate)) > MaximumLinearSpeed ||
                    angularSpeed > MaximumAngularSpeed ||
                    radii[i] * angularSpeed * AggregateDynamics.StepSeconds > 0.025 ||
                    Length(Subtract(AggregateDynamics.GetCenterOfMass(bodies[i].Definition, candidate), oldCenter)) >
                        (MaximumLinearSpeed + 2) * AggregateDynamics.StepSeconds + 0.05)
                { status = SolverStatus.NumericalFailure; break; }
            }
        }
        return Finish(status, read.Stamp, read.Terrain, count, status == SolverStatus.Ready ? contactCount : 0,
            scanned, sweeps, origin);
    }

    /// <summary>Consumes a single-use proposal ticket only after ReadPhysicsTick completed and a late terrain check succeeds.
    /// The single owner must keep view/edit/stop/publication serialized through Core commit; this is not a concurrent permit.</summary>
    public bool TryCopyProposal(SolverProposal proposal, VolumePhysicsReadStatus readOutcome,
        VolumeStreamingCoordinator coordinator, Span<AggregateBodyState> destination, Span<SolverContact> contactDestination)
    {
        RequireOwner(); ArgumentNullException.ThrowIfNull(coordinator);
        if (disposed || !ReferenceEquals(proposal.OwnerKey, identity) || proposal != last || proposal.Serial == 0 || proposal.Status != SolverStatus.Ready ||
            readOutcome != VolumePhysicsReadStatus.Completed || destination.Length < proposal.BodyCount ||
            contactDestination.Length < proposal.ContactCount || !coordinator.IsCurrentPhysicsTerrain(proposal.Stamp, proposal.Terrain))
        { last = default; return false; }
        outputs.AsSpan(0, proposal.BodyCount).CopyTo(destination);
        contacts.AsSpan(0, proposal.ContactCount).CopyTo(contactDestination);
        last = default; // Copy tickets are single-use, even if the host later rejects its Core publication.
        return true;
    }

    public void Dispose()
    {
        RequireOwner();
        if (disposed) return;
        disposed = true; last = default;
        Array.Clear(bodies); Array.Clear(triangles); kernel.Dispose();
    }

    private SolverProposal Finish(SolverStatus status, BarrierStamp stamp = default, VolumePublicationInfo terrain = default,
        int count = 0, int contactCount = 0, int scanned = 0, int sweeps = 0, PlanetVector origin = default) =>
        last = new(serial, status, stamp, terrain, count, contactCount, scanned, sweeps, kernel.PoolCapacityBytes, origin) { OwnerKey = identity };
    private bool Contains(ulong id, int count) { for (int i = 0; i < count; i++) if (inputs[i].BodyId == id) return true; return false; }
    private void RequireOwner() { if (Environment.CurrentManagedThreadId != ownerThread) throw new InvalidOperationException("SolverAdapter requires one serialized owner thread."); }
    private static double Snap(double x) => Math.Round(x / 8, MidpointRounding.ToEven) * 8;
    private static PlanetVector Min(PlanetVector a, PlanetVector b) => new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Min(a.Z,b.Z));
    private static PlanetVector Max(PlanetVector a, PlanetVector b) => new(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y),Math.Max(a.Z,b.Z));
    private static bool VertexWithin(PlanetVector v,PlanetVector origin) { var p=Subtract(v,origin);return IsFinite(p)&&Math.Abs(p.X)<=MaximumTriangleCoordinate&&Math.Abs(p.Y)<=MaximumTriangleCoordinate&&Math.Abs(p.Z)<=MaximumTriangleCoordinate; }
}

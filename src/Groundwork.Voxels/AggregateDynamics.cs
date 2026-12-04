namespace Groundwork.Voxels;

using static AggregateMath;

/// <summary>Canonical construction anchor and orientation; momenta are in planet axes.
/// AngularMomentum is intrinsic angular momentum about the current centre of mass.</summary>
public readonly record struct AggregateBodyState(ulong BodyId, ulong Revision, ulong Tick,
    PlanetVector Anchor, PlanetFlightOrientation Orientation, PlanetVector LinearMomentum, PlanetVector AngularMomentum);

/// <summary>World force in N and torque about the COM in N m, held constant for one tick.</summary>
public readonly record struct AggregateWrench(PlanetVector Force, PlanetVector Torque)
{
    public static AggregateWrench AtLocalPoint(AggregateDefinition definition, AggregateBodyState state,
        PlanetVector worldForce, PlanetVector localPoint)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!AggregateDynamics.IsValid(definition, state) || !IsFinite(worldForce) ||
            Length(worldForce) > AggregateDynamics.MaximumForce || !IsFinite(localPoint) ||
            Math.Max(Math.Abs(localPoint.X), Math.Max(Math.Abs(localPoint.Y), Math.Abs(localPoint.Z))) > 2048)
            throw new ArgumentOutOfRangeException(nameof(worldForce), "Invalid force, application point or body state.");
        return new(worldForce, Cross(Rotate(state.Orientation,
            Subtract(localPoint, definition.MassProperties.LocalCenterOfMass)), worldForce));
    }

    public static AggregateWrench operator +(AggregateWrench left, AggregateWrench right) =>
        new(Add(left.Force, right.Force), Add(left.Torque, right.Torque));
}

public readonly record struct AggregateStep(AggregateBodyState State, AggregateStatus Status);
public readonly record struct AggregateEdit(AggregateDefinition Definition, AggregateBodyState State, AggregateStatus Status);

/// <summary>Bounded collision-free 60 Hz proposals. The caller owns scheduling and atomic publication.</summary>
public static class AggregateDynamics
{
    public const double StepSeconds = 1d / 60;
    public const double MaximumCoordinate = 1e9;
    public const double MaximumLinearSpeed = 1000;
    public const double MaximumAngularSpeed = 20;
    public const double MaximumForce = 1e12;
    public const double MaximumTorque = 1e12;
    public const double MaximumGravity = 100;
    public const int AngularSubsteps = 4;
    public const int MaximumMidpointIterations = 16;
    private const double AngularResidualRadians = 1e-12;

    public static bool TryCreateState(AggregateDefinition definition, PlanetVector anchor,
        PlanetFlightOrientation orientation, PlanetVector centerOfMassVelocity, PlanetVector angularVelocity,
        out AggregateBodyState state)
    {
        ArgumentNullException.ThrowIfNull(definition);
        state = default;
        if (!definition.MassProperties.IsValid || !Within(anchor, MaximumCoordinate) || !orientation.IsUnit ||
            !IsFinite(centerOfMassVelocity) || Length(centerOfMassVelocity) > MaximumLinearSpeed ||
            !IsFinite(angularVelocity) || Length(angularVelocity) > MaximumAngularSpeed)
            return false;
        var properties = definition.MassProperties;
        var candidate = new AggregateBodyState(definition.Id, definition.Revision, 0, anchor, orientation,
            Scale(centerOfMassVelocity, properties.Mass),
            Rotate(orientation, properties.Inertia.Multiply(InverseRotate(orientation, angularVelocity))));
        if (!IsValid(definition, candidate)) return false;
        state = candidate;
        return true;
    }

    public static bool IsValid(AggregateDefinition definition, AggregateBodyState state)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var p = definition.MassProperties;
        return state.BodyId == definition.Id && state.BodyId != 0 && state.Revision == definition.Revision &&
            state.Revision != 0 && p.IsValid && Within(state.Anchor, MaximumCoordinate) && state.Orientation.IsUnit &&
            IsFinite(state.LinearMomentum) && IsFinite(state.AngularMomentum) &&
            Length(Scale(state.LinearMomentum, 1 / p.Mass)) <= MaximumLinearSpeed &&
            Within(Add(state.Anchor, Rotate(state.Orientation, p.LocalCenterOfMass)), MaximumCoordinate) &&
            p.Inertia.TryInverse(out var inverse) &&
            Length(AngularVelocity(state.Orientation, state.AngularMomentum, inverse)) <= MaximumAngularSpeed;
    }

    public static PlanetVector GetCenterOfMass(AggregateDefinition definition, AggregateBodyState state)
    {
        RequireState(definition, state);
        return Add(state.Anchor, Rotate(state.Orientation, definition.MassProperties.LocalCenterOfMass));
    }

    public static PlanetVector GetLinearVelocity(AggregateDefinition definition, AggregateBodyState state)
    {
        RequireState(definition, state);
        return Scale(state.LinearMomentum, 1 / definition.MassProperties.Mass);
    }

    public static PlanetVector GetAngularVelocity(AggregateDefinition definition, AggregateBodyState state)
    {
        RequireState(definition, state);
        _ = definition.MassProperties.Inertia.TryInverse(out var inverse);
        return AngularVelocity(state.Orientation, state.AngularMomentum, inverse);
    }

    public static AggregateStep Step(AggregateDefinition definition, AggregateBodyState state,
        AggregateWrench wrench, PlanetVector gravity, bool paused = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (state.BodyId != definition.Id || state.Revision != definition.Revision)
            return new(state, AggregateStatus.StaleRevision);
        if (!IsValid(definition, state) || !IsFinite(wrench.Force) || !IsFinite(wrench.Torque) ||
            !IsFinite(gravity)) return new(state, AggregateStatus.InvalidInput);
        if (Length(wrench.Force) > MaximumForce || Length(wrench.Torque) > MaximumTorque ||
            Length(gravity) > MaximumGravity) return new(state, AggregateStatus.LimitExceeded);
        if (paused) return new(state, AggregateStatus.Paused);
        if (state.Tick == ulong.MaxValue) return new(state, AggregateStatus.LimitExceeded);
        var p = definition.MassProperties;
        _ = p.Inertia.TryInverse(out var inverse);
        var force = Add(wrench.Force, Scale(gravity, p.Mass));
        var acceleration = Scale(force, 1 / p.Mass);
        var oldCenter = Add(state.Anchor, Rotate(state.Orientation, p.LocalCenterOfMass));
        var center = Add(oldCenter, Add(Scale(state.LinearMomentum, StepSeconds / p.Mass),
            Scale(acceleration, 0.5 * StepSeconds * StepSeconds)));
        var momentum = Add(state.LinearMomentum, Scale(force, StepSeconds));
        var angularMomentum = Add(state.AngularMomentum, Scale(wrench.Torque, StepSeconds));
        var orientation = state.Orientation;
        var h = StepSeconds / AngularSubsteps;
        for (int substep = 0; substep < AngularSubsteps; substep++)
        {
            var midpointMomentum = Add(state.AngularMomentum, Scale(wrench.Torque, (substep + 0.5) * h));
            var omega = AngularVelocity(orientation, midpointMomentum, inverse);
            bool converged = false;
            for (int iteration = 0; iteration < MaximumMidpointIterations; iteration++)
            {
                if (!IsFinite(omega) || Length(omega) > MaximumAngularSpeed)
                    return new(state, AggregateStatus.LimitExceeded);
                var middle = Normalize(Multiply(Rotation(Scale(omega, h * 0.5)), orientation));
                var next = AngularVelocity(middle, midpointMomentum, inverse);
                if (Length(Subtract(next, omega)) * h <= AngularResidualRadians)
                {
                    omega = next;
                    converged = true;
                    break;
                }
                omega = next;
            }
            if (!converged) return new(state, AggregateStatus.NumericalFailure);
            orientation = Normalize(Multiply(Rotation(Scale(omega, h)), orientation));
        }
        var candidate = state with
        {
            Tick = state.Tick + 1,
            Anchor = Subtract(center, Rotate(orientation, p.LocalCenterOfMass)),
            Orientation = orientation, LinearMomentum = momentum, AngularMomentum = angularMomentum
        };
        return IsValid(definition, candidate) ? new(candidate, AggregateStatus.Advanced) :
            new(state, AggregateStatus.LimitExceeded);
    }

    /// <summary>Closed parameter edit: retain anchor pose and total P/H about that anchor.
    /// No detached sections or incoming/outgoing material momentum are modeled.</summary>
    public static AggregateEdit Rebuild(AggregateDefinition definition, AggregateBodyState state,
        ReadOnlySpan<AggregateElement> elements, ReadOnlySpan<AggregateConnection> connections, ulong revision)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (state.BodyId != definition.Id || state.Revision != definition.Revision ||
            definition.Revision == ulong.MaxValue || revision != definition.Revision + 1)
            return new(definition, state, AggregateStatus.StaleRevision);
        if (!IsValid(definition, state) || elements.IsEmpty)
            return new(definition, state, AggregateStatus.InvalidInput);
        if (elements.Length > AggregateConstruction.MaximumElementsPerBody)
            return new(definition, state, AggregateStatus.CapacityExceeded);
        if (!AggregateConstruction.TryBuild(elements, connections, out var built, out var status))
            return new(definition, state, status);
        if (built.Length != 1) return new(definition, state, AggregateStatus.Disconnected);
        var next = built[0].WithIdentityAndRevision(definition.Id, revision);
        var offset = Rotate(state.Orientation, Subtract(definition.MassProperties.LocalCenterOfMass,
            next.MassProperties.LocalCenterOfMass));
        var candidate = state with { Revision = revision,
            AngularMomentum = Add(state.AngularMomentum, Cross(offset, state.LinearMomentum)) };
        return IsValid(next, candidate) ? new(next, candidate, AggregateStatus.Ready) :
            new(definition, state, AggregateStatus.LimitExceeded);
    }

    private static PlanetVector AngularVelocity(PlanetFlightOrientation orientation, PlanetVector momentum,
        AggregateTensor inverse) => Rotate(orientation, inverse.Multiply(InverseRotate(orientation, momentum)));

    private static bool Within(PlanetVector value, double maximum) => IsFinite(value) &&
        Math.Abs(value.X) <= maximum && Math.Abs(value.Y) <= maximum && Math.Abs(value.Z) <= maximum;

    private static void RequireState(AggregateDefinition definition, AggregateBodyState state)
    {
        if (!IsValid(definition, state)) throw new ArgumentOutOfRangeException(nameof(state), "Invalid aggregate state.");
    }
}

using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuUtilities;
using BepuUtilities.Memory;
using Groundwork.Voxels;

namespace Groundwork.Physics.Bepu;

using static SolverMath;

/// <summary>Private, single-threaded working solver. Every proposal begins with empty solver history.</summary>
internal sealed class BepuSolverKernel : IDisposable
{
    private const int MaximumBodies = 16;
    private const int MaximumContacts = 1024;
    private const int MaximumManifolds = 256;
    private const int MaximumChildTests = 131072;
    private const float StepSeconds = 1f / 60;
    private readonly BufferPool pool = new();
    private readonly Simulation simulation;
    private readonly BodyHandle[] handles = new BodyHandle[MaximumBodies];
    private readonly ulong[] identifiers = new ulong[MaximumBodies];
    private readonly Compound[] ownedCompounds = new Compound[MaximumBodies];
    private readonly SolverContact[] contactStorage = new SolverContact[MaximumContacts];
    private int compoundCount;
    private Mesh ownedMesh;
    private Buffer<Triangle> pendingTriangles;
    private bool ownsMesh;
    private bool disposed;
    private int bodyCount;
    private int contactCount;
    private int manifoldCount;
    private int childTests;
    private bool capacityExceeded;
    private bool invalidContact;
    private PlanetVector origin;

    internal BepuSolverKernel()
    {
        simulation = Simulation.Create(pool, new NarrowCallbacks(this), new PoseCallbacks(),
            new SolveDescription(8, 1), initialAllocationSizes: new SimulationAllocationSizes(
                MaximumBodies, 1, 1, 64, MaximumManifolds + 16, 64, 32));
        simulation.Deterministic = true;
    }

    internal long PoolCapacityBytes
    {
        get
        {
            if (disposed) return 0;
            long result = 0;
            for (int power = 0; power <= SpanHelper.MaximumSpanSizePower; power++)
                result += pool.GetCapacityForPower(power);
            return result;
        }
    }

    internal SolverStatus Solve(ReadOnlySpan<SolverBody> definitions, ReadOnlySpan<AggregateBodyState> states,
        ReadOnlySpan<AggregateWrench> wrenches, PlanetVector gravity, ReadOnlySpan<SolverBallSocket> constraints,
        PlanetVector physicsOrigin, ReadOnlySpan<VolumePhysicsTriangle> terrain, Span<AggregateBodyState> output,
        Span<SolverContact> contacts, out int count)
    {
        count = 0;
        if (disposed) return SolverStatus.Disposed;
        if (definitions.Length is < 1 or > MaximumBodies || states.Length != definitions.Length ||
            wrenches.Length != definitions.Length || output.Length < states.Length || contacts.Length < MaximumContacts ||
            constraints.Length > 16 || terrain.Length > 4096)
            return SolverStatus.InvalidInput;
        bodyCount = definitions.Length;
        origin = physicsOrigin;
        contactCount = manifoldCount = childTests = 0;
        capacityExceeded = invalidContact = false;
        SolverStatus status;
        try
        {
            status = SolveCore(definitions, states, wrenches, gravity, constraints, terrain, output);
            if (status == SolverStatus.Ready)
            {
                Array.Sort(contactStorage, 0, contactCount, ContactComparer.Instance);
                contactStorage.AsSpan(0, contactCount).CopyTo(contacts);
                count = contactCount;
            }
        }
        catch (ArgumentException)
        {
            status = SolverStatus.NumericalFailure;
        }
        finally
        {
            // Clear drops all registrations and hidden caches before owned shape storage is returned.
            ClearWorkingState();
        }
        if (status != SolverStatus.Ready)
        {
            output[..states.Length].Clear();
            contacts.Clear();
        }
        return status;
    }

    private SolverStatus SolveCore(ReadOnlySpan<SolverBody> definitions, ReadOnlySpan<AggregateBodyState> states,
        ReadOnlySpan<AggregateWrench> wrenches, PlanetVector gravity, ReadOnlySpan<SolverBallSocket> constraints,
        ReadOnlySpan<VolumePhysicsTriangle> terrain, Span<AggregateBodyState> output)
    {
        for (int i = 0; i < bodyCount; i++)
        {
            var definition = definitions[i].Definition;
            var properties = definition.MassProperties;
            var state = states[i];
            if (!TryConvertInertia(properties, out var inertia)) return SolverStatus.InvalidInput;
            var linear = Add(Scale(state.LinearMomentum, 1 / properties.Mass),
                Scale(Add(Scale(wrenches[i].Force, 1 / properties.Mass), gravity), AggregateDynamics.StepSeconds));
            var angularMomentum = Add(state.AngularMomentum, Scale(wrenches[i].Torque, AggregateDynamics.StepSeconds));
            _ = properties.Inertia.TryInverse(out var inverse);
            var angular = Rotate(state.Orientation, inverse.Multiply(InverseRotate(state.Orientation, angularMomentum)));
            var center = Add(state.Anchor, Rotate(state.Orientation, properties.LocalCenterOfMass));
            var pose = new RigidPose(ToFloat(Subtract(center, origin)), ToFloat(state.Orientation));
            var shape = AddBodyShape(definitions[i]);
            var description = BodyDescription.CreateDynamic(pose, new BodyVelocity(ToFloat(linear), ToFloat(angular)),
                inertia, new CollidableDescription(shape, 0.001f, 0.5f, ContinuousDetection.Continuous(1e-4f, 1e-4f)),
                new BodyActivityDescription(-1));
            handles[i] = simulation.Bodies.Add(description);
            identifiers[i] = definition.Id;
        }
        if (!terrain.IsEmpty)
        {
            pool.Take<Triangle>(terrain.Length, out pendingTriangles);
            var triangles = pendingTriangles;
            for (int i = 0; i < terrain.Length; i++)
            {
                if (!TryProjectTriangle(terrain[i], origin, out var projected))
                    return SolverStatus.InvalidInput;
                triangles[i] = projected;
            }
            ownedMesh = new Mesh(triangles, Vector3.One, pool);
            ownsMesh = true;
            pendingTriangles = default;
            var shape = simulation.Shapes.Add(ownedMesh);
            simulation.Statics.Add(new StaticDescription(Vector3.Zero, shape));
        }
        Span<BodyHandle> pair = stackalloc BodyHandle[2];
        foreach (var constraint in constraints)
        {
            int a = Find(constraint.BodyA), b = Find(constraint.BodyB);
            if (a < 0 || b < 0 || a == b) return SolverStatus.InvalidInput;
            pair[0] = handles[a]; pair[1] = handles[b];
            simulation.Solver.Add(pair, new BallSocket
            {
                LocalOffsetA = ToFloat(Subtract(constraint.LocalAnchorA, definitions[a].Definition.MassProperties.LocalCenterOfMass)),
                LocalOffsetB = ToFloat(Subtract(constraint.LocalAnchorB, definitions[b].Definition.MassProperties.LocalCenterOfMass)),
                SpringSettings = new SpringSettings(30, 1)
            });
        }
        simulation.Timestep(StepSeconds);
        if (capacityExceeded) return SolverStatus.CapacityExceeded;
        if (invalidContact) return SolverStatus.NumericalFailure;
        for (int i = 0; i < bodyCount; i++)
        {
            var body = simulation.Bodies.GetBodyReference(handles[i]);
            var q = Normalize(new PlanetFlightOrientation(body.Pose.Orientation.X, body.Pose.Orientation.Y,
                body.Pose.Orientation.Z, body.Pose.Orientation.W));
            var properties = definitions[i].Definition.MassProperties;
            var center = Add(origin, ToDouble(body.Pose.Position));
            var state = states[i] with
            {
                Tick = states[i].Tick + 1,
                Anchor = Subtract(center, Rotate(q, properties.LocalCenterOfMass)),
                Orientation = q,
                LinearMomentum = Scale(ToDouble(body.Velocity.Linear), properties.Mass),
                AngularMomentum = Rotate(q, properties.Inertia.Multiply(InverseRotate(q, ToDouble(body.Velocity.Angular))))
            };
            if (!AggregateDynamics.IsValid(definitions[i].Definition, state)) return SolverStatus.NumericalFailure;
            output[i] = state;
        }
        return SolverStatus.Ready;
    }

    /// <summary>Fails closed when local float projection loses a usable outward terrain face.</summary>
    internal static bool TryProjectTriangle(VolumePhysicsTriangle source, PlanetVector physicsOrigin, out Triangle projected)
    {
        projected = default;
        if (!IsFinite(source.A) || !IsFinite(source.B) || !IsFinite(source.C) || !IsFinite(physicsOrigin))
            return false;
        var a = ToFloat(Subtract(source.A, physicsOrigin));
        // Groundwork uses outward cross(B-A,C-A); BEPU's one-sided front uses cross(C-A,B-A).
        var b = ToFloat(Subtract(source.C, physicsOrigin));
        var c = ToFloat(Subtract(source.B, physicsOrigin));
        if (!FiniteFloat(a) || !FiniteFloat(b) || !FiniteFloat(c)) return false;
        var ab = b - a;
        var ca = a - c;
        var normal = Vector3.Cross(c - a, b - a);
        float abSquared = ab.LengthSquared(), caSquared = ca.LengthSquared(), normalLength = normal.Length();
        if (!float.IsFinite(abSquared) || !float.IsFinite(caSquared) || !float.IsFinite(normalLength))
            return false;
        // Use the pinned BEPU 2.4.0 narrow-phase admissibility test itself: normal length must
        // exceed 1e-6 * sqrt(max(edge lengths squared)). A nonzero projected area is insufficient.
        TriangleWide.ComputeNondegenerateTriangleMask(new Vector<float>(abSquared), new Vector<float>(caSquared),
            new Vector<float>(normalLength), out _, out var nondegenerate);
        if (nondegenerate[0] == 0) return false;
        var originalNormal = Cross(Subtract(source.B, source.A), Subtract(source.C, source.A));
        double windingDot = Dot(originalNormal, ToDouble(normal));
        if (!IsFinite(originalNormal) || !double.IsFinite(windingDot) || !(windingDot > 0))
            return false;
        projected = new Triangle(a, b, c);
        return true;
    }

    private static bool FiniteFloat(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private TypedIndex AddBodyShape(SolverBody body)
    {
        if (body.Shape == SolverShapeKind.Sphere)
            return simulation.Shapes.Add(new Sphere((float)body.SphereRadius));
        var elements = body.Definition.Elements;
        pool.Take<CompoundChild>(elements.Length, out var children);
        var compound = new Compound(children);
        ownedCompounds[compoundCount++] = compound;
        for (int i = 0; i < elements.Length; i++)
        {
            var element = elements[i];
            children[i] = new CompoundChild
            {
                ShapeIndex = simulation.Shapes.Add(new Box((float)element.Size.X, (float)element.Size.Y, (float)element.Size.Z)),
                LocalPose = new RigidPose(ToFloat(Subtract(element.LocalCenter, body.Definition.MassProperties.LocalCenterOfMass)), ToFloat(element.Orientation))
            };
        }
        return simulation.Shapes.Add(compound);
    }

    private static bool TryConvertInertia(AggregateMassProperties properties, out BodyInertia inertia)
    {
        inertia = default;
        if (!properties.Inertia.TryInverse(out var tensor)) return false;
        var f = new Symmetric3x3 { XX = (float)tensor.XX, YY = (float)tensor.YY, ZZ = (float)tensor.ZZ,
            YX = (float)tensor.XY, ZX = (float)tensor.XZ, ZY = (float)tensor.YZ };
        double scale = Math.Max(f.XX, Math.Max(f.YY, f.ZZ));
        if (!(scale > 0) || !double.IsFinite(scale)) return false;
        double a = f.XX / scale, b = f.YX / scale, c = f.ZX / scale;
        double d = f.YY / scale, e = f.ZY / scale, z = f.ZZ / scale;
        if (!(a > 1e-5)) return false;
        double l10 = b / Math.Sqrt(a), l20 = c / Math.Sqrt(a), p1 = d - l10 * l10;
        if (!(p1 > 1e-5)) return false;
        double l21 = (e - l20 * l10) / Math.Sqrt(p1);
        if (!(z - l20 * l20 - l21 * l21 > 1e-5)) return false;
        float inverseMass = (float)(1 / properties.Mass);
        if (!float.IsFinite(inverseMass) || inverseMass <= 0) return false;
        inertia = new BodyInertia { InverseMass = inverseMass, InverseInertiaTensor = f };
        return true;
    }

    private int Find(ulong id)
    {
        for (int i = 0; i < bodyCount; i++) if (identifiers[i] == id) return i;
        return -1;
    }

    private ulong Identifier(CollidableReference collidable)
    {
        if (collidable.Mobility == CollidableMobility.Static) return 0;
        for (int i = 0; i < bodyCount; i++) if (handles[i].Value == collidable.BodyHandle.Value) return identifiers[i];
        invalidContact = true;
        return 0;
    }

    private Vector3 Position(CollidableReference collidable) => collidable.Mobility == CollidableMobility.Static
        ? Vector3.Zero : simulation.Bodies.GetBodyReference(collidable.BodyHandle).Pose.Position;

    private bool Record<TManifold>(CollidablePair pair, ref TManifold manifold) where TManifold : unmanaged, IContactManifold<TManifold>
    {
        if (manifold.Count == 0) return true;
        if (++manifoldCount > MaximumManifolds || contactCount + manifold.Count > MaximumContacts)
        {
            capacityExceeded = true;
            return false;
        }
        ulong a = Identifier(pair.A), b = Identifier(pair.B);
        var positionA = Position(pair.A);
        for (int i = 0; i < manifold.Count; i++)
        {
            manifold.GetContact(i, out var offset, out var normal, out var depth, out _);
            var point = Add(origin, ToDouble(positionA + offset));
            var n = ToDouble(normal);
            if (!IsFinite(point) || !IsFinite(n) || !float.IsFinite(depth) || Math.Abs(Length(n) - 1) > 1e-3)
            {
                invalidContact = true;
                return false;
            }
            bool reverse = a > b;
            contactStorage[contactCount++] = new(reverse ? b : a, reverse ? a : b, point,
                reverse ? Scale(n, -1) : n, depth);
        }
        return true;
    }

    private bool AdmitTest()
    {
        if (++childTests <= MaximumChildTests) return !capacityExceeded;
        capacityExceeded = true;
        return false;
    }

    private void ClearWorkingState()
    {
        simulation.Clear();
        // BEPU 2.4.0 PairCache.Clear disposes worker caches but leaves Mapping entries behind.
        // A cold-start proposal must clear that public dictionary too, or the next contact
        // follows a stale constraint-cache pointer. No solver history may survive a proposal.
        simulation.NarrowPhase.PairCache.Mapping.Clear();
        if (ownsMesh) { ownedMesh.Dispose(pool); ownedMesh = default; ownsMesh = false; }
        if (pendingTriangles.Length > 0) pool.Return(ref pendingTriangles);
        for (int i = 0; i < compoundCount; i++) { ownedCompounds[i].Dispose(pool); ownedCompounds[i] = default; }
        compoundCount = 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        ClearWorkingState();
        simulation.Dispose();
        pool.Clear();
        disposed = true;
    }

    private static Vector3 ToFloat(PlanetVector v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static Quaternion ToFloat(PlanetFlightOrientation q) => Quaternion.Normalize(new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
    private static PlanetVector ToDouble(Vector3 v) => new(v.X, v.Y, v.Z);

    private struct NarrowCallbacks(BepuSolverKernel owner) : INarrowPhaseCallbacks
    {
        public void Initialize(Simulation simulation) { }
        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) => owner.AdmitTest();
        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => owner.AdmitTest();
        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold,
            out PairMaterialProperties pairMaterial) where TManifold : unmanaged, IContactManifold<TManifold>
        {
            pairMaterial = new(0.5f, 2, new SpringSettings(30, 1));
            return owner.Record(pair, ref manifold);
        }
        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;
        public void Dispose() { }
    }

    private struct PoseCallbacks : IPoseIntegratorCallbacks
    {
        public AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.ConserveMomentum;
        public bool AllowSubstepsForUnconstrainedBodies => false;
        public bool IntegrateVelocityForKinematics => false;
        public void Initialize(Simulation simulation) { }
        public void PrepareForIntegration(float dt) { }
        public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation,
            BodyInertiaWide localInertia, Vector<int> integrationMask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity) { }
    }

    private sealed class ContactComparer : IComparer<SolverContact>
    {
        internal static readonly ContactComparer Instance = new();
        public int Compare(SolverContact x, SolverContact y)
        {
            int result = x.BodyA.CompareTo(y.BodyA); if (result != 0) return result;
            result = x.BodyB.CompareTo(y.BodyB); if (result != 0) return result;
            result = Compare(x.Position, y.Position); if (result != 0) return result;
            result = Compare(x.Normal, y.Normal); return result != 0 ? result : x.Depth.CompareTo(y.Depth);
        }
        private static int Compare(PlanetVector x, PlanetVector y)
        {
            int result = x.X.CompareTo(y.X); if (result != 0) return result;
            result = x.Y.CompareTo(y.Y); return result != 0 ? result : x.Z.CompareTo(y.Z);
        }
    }
}

using Groundwork.Core;
using Groundwork.Voxels;

namespace Groundwork.Physics.Bepu;

public enum SolverShapeKind { AggregateBoxes, Sphere }
public enum SolverStatus { Ready, Paused, InvalidInput, CapacityExceeded, CoverageUnavailable, StaleTerrain, NumericalFailure, Disposed }

/// <summary>Collision proxy and authoritative aggregate mass model. Sphere does not replace the supplied inertia.</summary>
public readonly record struct SolverBody(AggregateDefinition Definition,
    SolverShapeKind Shape = SolverShapeKind.AggregateBoxes, double SphereRadius = 0.5);

/// <summary>Ball-socket anchors in construction-local metres, not COM-local coordinates.</summary>
public readonly record struct SolverBallSocket(ulong Id, ulong BodyA, ulong BodyB,
    PlanetVector LocalAnchorA, PlanetVector LocalAnchorB);

/// <summary>Canonical world contact. Normal points from BodyB towards BodyA; ID zero denotes terrain.</summary>
public readonly record struct SolverContact(ulong BodyA, ulong BodyB, PlanetVector Position,
    PlanetVector Normal, double Depth);

/// <summary>Provisional result, invalidated by any TryCopyProposal, Propose or Dispose call.</summary>
public readonly record struct SolverProposal(ulong Serial, SolverStatus Status, BarrierStamp Stamp,
    VolumePublicationInfo Terrain, int BodyCount, int ContactCount, int ScannedTriangles,
    int TerrainSweeps, long PoolCapacityBytes, PlanetVector Origin)
{
    internal object? OwnerKey { get; init; }
}

namespace Groundwork.Voxels;

/// <summary>One complete authoritative terrain triangle in canonical double metre coordinates.</summary>
public readonly record struct VolumePhysicsTriangle(PlanetVector A, PlanetVector B, PlanetVector C, bool IsTransition);

/// <summary>Clear means a complete bounded geometry copy, including when Count is zero.
/// Failure always returns Count zero; any written output prefix has been cleared.</summary>
public readonly record struct VolumePhysicsGeometryResult(VolumeQueryStatus Status, int Count,
    VolumePublicationInfo Terrain, int ScannedTriangles);

public readonly ref partial struct VolumePhysicsRead
{
    public const int MaximumCopiedTriangles = 4096;
    public const int MaximumScannedTriangles = 131072;

    /// <summary>Copies full intersecting triangles only after verifying fine coverage of the entire AABB.
    /// No new lease or terrain work is acquired. Results remain provisional until ReadPhysicsTick completes.</summary>
    public VolumePhysicsGeometryResult CopyTriangles(PlanetVector minimum, PlanetVector maximum,
        Span<VolumePhysicsTriangle> destination, int maximumScannedTriangles = MaximumScannedTriangles)
    {
        if (_generation is not { } generation || !Finite(minimum) || !Finite(maximum) ||
            minimum.X > maximum.X || minimum.Y > maximum.Y || minimum.Z > maximum.Z ||
            destination.Length > MaximumCopiedTriangles || maximumScannedTriangles is <= 0 or > MaximumScannedTriangles)
            return new(VolumeQueryStatus.Invalid, 0, Terrain, 0);

        var low = VolumeCollision.Local(generation, minimum);
        var high = VolumeCollision.Local(generation, maximum);
        if (!VolumeCollision.Covers(generation, low, high, requireFine: true))
            return new(VolumeQueryStatus.CoverageUnavailable, 0, generation.Info, 0);

        int count = 0, scanned = 0;
        double cell = generation.Selection.Descriptor.CellSizeMeters;
        foreach (var mesh in generation.Artifacts!.Meshes)
        {
            foreach (var triangle in mesh.Triangles)
            {
                if (scanned == maximumScannedTriangles)
                {
                    destination[..count].Clear();
                    return new(VolumeQueryStatus.BudgetExceeded, 0, generation.Info, scanned);
                }
                scanned++;
                var a = Canonical(mesh, triangle.A.Position, cell);
                var b = Canonical(mesh, triangle.B.Position, cell);
                var c = Canonical(mesh, triangle.C.Position, cell);
                if (!Finite(a) || !Finite(b) || !Finite(c) || !Nondegenerate(a, b, c))
                {
                    destination[..count].Clear();
                    return new(VolumeQueryStatus.Invalid, 0, generation.Info, scanned);
                }
                if (!Intersects(minimum, maximum, a, b, c)) continue;
                if (count == destination.Length)
                {
                    destination[..count].Clear();
                    return new(VolumeQueryStatus.BudgetExceeded, 0, generation.Info, scanned);
                }
                destination[count++] = new(a, b, c, triangle.IsTransition);
            }
        }
        return new(VolumeQueryStatus.Clear, count, generation.Info, scanned);
    }

    private static PlanetVector Canonical(PlanetVolumeMesh mesh, System.Numerics.Vector3 position, double cell) =>
        new(mesh.Origin.X * cell + position.X * cell, mesh.Origin.Y * cell + position.Y * cell,
            mesh.Origin.Z * cell + position.Z * cell);

    private static bool Finite(PlanetVector value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);

    private static bool Nondegenerate(PlanetVector a, PlanetVector b, PlanetVector c)
    {
        var x = new CollisionVector(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        var y = new CollisionVector(c.X - a.X, c.Y - a.Y, c.Z - a.Z);
        var cross = CollisionVector.Cross(x, y);
        return cross.Finite && Math.Max(Math.Abs(cross.X), Math.Max(Math.Abs(cross.Y), Math.Abs(cross.Z))) > 0;
    }

    private static bool Intersects(PlanetVector low, PlanetVector high, PlanetVector a, PlanetVector b, PlanetVector c) =>
        Math.Min(a.X, Math.Min(b.X, c.X)) <= high.X && Math.Max(a.X, Math.Max(b.X, c.X)) >= low.X &&
        Math.Min(a.Y, Math.Min(b.Y, c.Y)) <= high.Y && Math.Max(a.Y, Math.Max(b.Y, c.Y)) >= low.Y &&
        Math.Min(a.Z, Math.Min(b.Z, c.Z)) <= high.Z && Math.Max(a.Z, Math.Max(b.Z, c.Z)) >= low.Z;
}

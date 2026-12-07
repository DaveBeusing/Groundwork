using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

/// <summary>Detached SHA-256 value of exact ordered mesh attributes. Equality does not depend on frame identity.</summary>
public readonly record struct VolumePhysicsMeshFingerprint(ulong A, ulong B, ulong C, ulong D);

/// <summary>Generation-owned immutable canonical geometry bounds and content identity. Contains no mesh references.</summary>
public readonly record struct VolumePhysicsMeshRegion(LatticeCoordinate Origin, byte LodMask,
    PlanetVector Minimum, PlanetVector Maximum, int TriangleCount, VolumePhysicsMeshFingerprint Fingerprint);

public readonly record struct VolumePhysicsMeshRegionsResult(VolumeQueryStatus Status, int Count, VolumePublicationInfo Terrain);

public readonly ref partial struct VolumePhysicsRead
{
    public const int MaximumMeshRegions = 64;
    internal Guid CollisionIdentity => _generation?.CollisionIdentity ?? Guid.Empty;

    internal VolumeSweepResult SweepExhaustive(VolumeCapsule capsule, PlanetVector displacement, VolumeQueryLimits limits) =>
        _generation is { } generation ? VolumeCollision.Sweep(generation, capsule, displacement, limits, exhaustive: true) : default;

    internal VolumeSweepResult SweepEndpointOracle(VolumeCapsule capsule, PlanetVector endA, PlanetVector endB,
        VolumeQueryLimits limits, bool exhaustive) => _generation is { } generation
            ? VolumeCollision.Sweep(generation,capsule,default,limits,endA,endB,exhaustive:exhaustive) : default;

    /// <summary>Copies detached generation metadata. Discard provisional results unless the borrowed read completes.</summary>
    public VolumePhysicsMeshRegionsResult CopyMeshRegions(Span<VolumePhysicsMeshRegion> destination)
    {
        if (_generation is not { } generation || destination.Length > MaximumMeshRegions)
            return new(VolumeQueryStatus.Invalid, 0, Terrain);
        var regions = generation.Artifacts!.CollisionMetadata;
        if (destination.Length < regions.Length)
            return new(VolumeQueryStatus.BudgetExceeded, 0, Terrain);
        foreach (var region in regions)
            if (!region.Valid) return new(VolumeQueryStatus.Invalid, 0, Terrain);
        for (int i = 0; i < regions.Length; i++) destination[i] = regions[i].Region;
        return new(VolumeQueryStatus.Clear, regions.Length, Terrain);
    }
}

internal readonly record struct VolumeCollisionMeshMetadata(VolumePhysicsMeshRegion Region, bool Valid)
{
    // Managed array header/alignment allowance is charged once as well as each value payload.
    internal static long RequiredBytes(int count, long meshBytes) => checked(144L + (long)count * (Unsafe.SizeOf<VolumeCollisionMeshMetadata>() + 3 * IntPtr.Size + 96) +
        (meshBytes / PlanetVolumeMesher.TrianglePayloadBytes) * Unsafe.SizeOf<VolumeCollisionTriangleBounds>() +
        (meshBytes / PlanetVolumeMesher.TrianglePayloadBytes / VolumeCollisionBlock.Length + count) * (Unsafe.SizeOf<VolumeCollisionBlock>() + 2 * Unsafe.SizeOf<VolumeCollisionRange>()));

    internal static VolumeCollisionMeshMetadata[] Build(PlanetVolumeMesh[] meshes)
    {
        if (meshes.Length > VolumePhysicsRead.MaximumMeshRegions) throw new InvalidOperationException("Mesh metadata capacity exceeded.");
        var result = new VolumeCollisionMeshMetadata[meshes.Length];
        Span<byte> digest = stackalloc byte[32];
        for (int i = 0; i < meshes.Length; i++)
        {
            var mesh = meshes[i]; double cell = mesh.Descriptor.CellSizeMeters;
            var minimum = new PlanetVector(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
            var maximum = new PlanetVector(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
            bool valid = true;
            foreach (var triangle in mesh.Triangles)
            {
                var a = Position(triangle.A.Position); var b = Position(triangle.B.Position); var c = Position(triangle.C.Position);
                var cross = CollisionVector.Cross(new(b.X-a.X,b.Y-a.Y,b.Z-a.Z), new(c.X-a.X,c.Y-a.Y,c.Z-a.Z));
                valid &= Finite(a) && Finite(b) && Finite(c) && cross.Finite &&
                    Math.Max(Math.Abs(cross.X), Math.Max(Math.Abs(cross.Y), Math.Abs(cross.Z))) > 0;
                Include(a); Include(b); Include(c);
            }
            if (mesh.Triangles.Length == 0) minimum = maximum = Position(default);
            var fingerprint = VolumeMeshWorkFingerprint.Capture(mesh, 0, default);
            Convert.FromHexString(fingerprint.GeometrySha256, digest, out _, out _);
            result[i] = new(new(mesh.Origin, mesh.LodMask, minimum, maximum, mesh.Triangles.Length,
                new(BinaryPrimitives.ReadUInt64LittleEndian(digest), BinaryPrimitives.ReadUInt64LittleEndian(digest[8..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(digest[16..]), BinaryPrimitives.ReadUInt64LittleEndian(digest[24..]))), valid);
            PlanetVector Position(System.Numerics.Vector3 p) => new(mesh.Origin.X*cell+p.X*cell, mesh.Origin.Y*cell+p.Y*cell, mesh.Origin.Z*cell+p.Z*cell);
            void Include(PlanetVector p)
            {
                minimum = new(Math.Min(minimum.X,p.X),Math.Min(minimum.Y,p.Y),Math.Min(minimum.Z,p.Z));
                maximum = new(Math.Max(maximum.X,p.X),Math.Max(maximum.Y,p.Y),Math.Max(maximum.Z,p.Z));
            }
        }
        return result;
    }
    private static bool Finite(PlanetVector p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
}

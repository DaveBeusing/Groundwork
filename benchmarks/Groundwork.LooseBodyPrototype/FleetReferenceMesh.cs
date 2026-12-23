using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

/// <summary>Frozen mesh topology only; this does not qualify the fleet's complete route or memory envelope.</summary>
internal static class FleetReferenceMesh
{
    /// <summary>Five stacked level surfaces, for the memory diagnostic only.</summary>
    public const string LayeredScenario = "mixed-lod-layers";

    public static VolumeStreamingSelection Select(VolumeStreamingSelection window)
    {
        FleetHost.Check(window.Width == 4 && window.Requests.Length == 64, "Reference mesh requires a complete four-brick window");
        var strides = new int[64];
        for (int index = 0; index < strides.Length; index++)
        {
            var brick = window.Requests[index].Brick;
            strides[index] = brick.X - window.Minimum.X < 2 ? 1 : 2;
        }
        return window.WithMeshStrides(strides);
    }

    public readonly record struct TransitionProbe(int MeshIndex, int TriangleIndex,
        PlanetVector Centroid, PlanetVector UnitNormal, PlanetVector Start, PlanetVector End,
        double OffsetMeters, string SelectionRecipe);

    public static TransitionProbe FirstTransitionProbe(PlanetVolumeMesh[] meshes)
    {
        // Stable publication group/triangle order; select once, never search by query outcome.
        for (int meshIndex = 0; meshIndex < meshes.Length; meshIndex++)
        {
            var mesh = meshes[meshIndex];
            for (int triangleIndex = 0; triangleIndex < mesh.Triangles.Length; triangleIndex++)
            {
                var triangle = mesh.Triangles[triangleIndex];
                if (!triangle.IsTransition) continue;
                var a = Position(mesh, triangle.A.Position);
                var b = Position(mesh, triangle.B.Position);
                var c = Position(mesh, triangle.C.Position);
                double ux=b.X-a.X, uy=b.Y-a.Y, uz=b.Z-a.Z;
                double vx=c.X-a.X, vy=c.Y-a.Y, vz=c.Z-a.Z;
                double nx=uy*vz-uz*vy, ny=uz*vx-ux*vz, nz=ux*vy-uy*vx;
                double length=Math.Sqrt(nx*nx+ny*ny+nz*nz);
                if (!double.IsFinite(length) || length == 0) continue;
                var normal=new PlanetVector(nx/length,ny/length,nz/length);
                var centroid=new PlanetVector((a.X+b.X+c.X)/3,(a.Y+b.Y+c.Y)/3,(a.Z+b.Z+c.Z)/3);
                double offset=mesh.Descriptor.CellSizeMeters/8;
                var start=new PlanetVector(centroid.X+normal.X*offset,centroid.Y+normal.Y*offset,centroid.Z+normal.Z*offset);
                var end=new PlanetVector(centroid.X-normal.X*offset,centroid.Y-normal.Y*offset,centroid.Z-normal.Z*offset);
                return new(meshIndex,triangleIndex,centroid,normal,start,end,offset,
                    "first finite nonzero-area transition triangle in publication group/triangle order; centroid +/- unit geometric normal * cellSize/8");
            }
        }
        throw new InvalidOperationException("Reference mesh has no nondegenerate transition witness");

        static PlanetVector Position(PlanetVolumeMesh mesh, System.Numerics.Vector3 point)
        {
            double cell=mesh.Descriptor.CellSizeMeters;
            return new(mesh.Origin.X*cell+point.X*cell,mesh.Origin.Y*cell+point.Y*cell,mesh.Origin.Z*cell+point.Z*cell);
        }
    }

    public static object Evidence(VolumeStreamingSelection selection, PlanetVolumeMesh[] meshes, string scenario, bool reference)
    {
        var requests = selection.Requests.ToArray();
        var map = requests.Select(request => new { request.Brick, request.Stride }).ToArray();
        var groups = meshes.Select((mesh, index) => new
        {
            index, mesh.Origin, mesh.LodMask,
            regularTriangles = mesh.Triangles.ToArray().Count(triangle => !triangle.IsTransition),
            transitionTriangles = mesh.Triangles.ToArray().Count(triangle => triangle.IsTransition)
        }).ToArray();
        int fine = requests.Count(request => request.Stride == 1);
        int coarse = requests.Count(request => request.Stride == 2);
        bool correctMap = requests.All(request => request.Stride == (request.Brick.X - selection.Minimum.X < 2 ? 1 : 2));
        if (reference)
        {
            FleetHost.Check(selection.Width == 4 && requests.Length == 64 && requests.Select(request => request.Brick).Distinct().Count() == 64,
                "Reference mesh complete unique canonical window");
            FleetHost.Check(fine == 32 && coarse == 32 && correctMap, "Reference mesh fixed first-two-X-column LOD map");
            FleetHost.Check(meshes.Length == 8 && meshes.Select(mesh => mesh.Origin).Distinct().Count() == 8,
                "Reference mesh eight distinct groups");
            FleetHost.Check(groups.Sum(group => group.regularTriangles + group.transitionTriangles) >= 4096,
                "Reference mesh minimum collision triangle count");
            FleetHost.Check(groups.Sum(group => group.transitionTriangles) > 0, "Reference mesh actual transition geometry");
        }
        return new
        {
            id = reference ? "wp18-reference-mesh-x-columns-v1" : "wp18-legacy-diagnostic-eight-fine-v1",
            referenceMeshChecks = reference ? "PASSED" : "NOT_APPLICABLE_LEGACY_MAP_NONCONFORMING",
            fullWp18Qualification = "BLOCKED",
            scope = "Mesh topology only. Existing vertical/spinning fleet paths do not establish the complete crossing, wake, coverage, playback, frame or admitted-peak matrix.",
            descriptor = selection.Descriptor, selection.Minimum, selection.Width, selection.Camera, selection.SupportCells,
            cellSizeMeters = 1, brickCellsPerAxis = 32, fine, coarse, firstTwoXColumnsFine = correctMap,
            generator = "FleetHost.Source", material = 1,
            densityRecipe = scenario switch { "mixed-lod-plane" => "z-32", LayeredScenario => "h=z-32 above h=-7, below it a triangle wave with zeros every 14 cells", _ => "min(8*(z-32)-x,48-x)" },
            lodMap = map, meshGroups = groups,
            bodyInputRecipe = "1024 validated sleepers: canonical support formula in FleetHost; 128 active: x=(i%16-7.5)*0.4,y=(i/16-3.5)*0.4,z=34; identity rotation, zero linear velocity, angular=(0,0,1), radius=0.25, friction=0, restitution=0",
            queryLimits = VolumeQueryLimits.Default,
            comparison = "Changed mesh requires new matched pairs; never compare this geometry or state hashes with archived legacy fixture hashes."
        };
    }
}

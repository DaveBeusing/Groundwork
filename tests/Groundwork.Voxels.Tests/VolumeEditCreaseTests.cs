using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeEditCreaseTests
{
    // Edits leave steps that are sharper than the density gradient. Its wider stencil then crosses the next wall.
    [TestMethod]
    [DataRow(VolumeBrushOperation.Add, 3)]
    [DataRow(VolumeBrushOperation.Add, 2)]
    [DataRow(VolumeBrushOperation.Remove, -1)]
    public void EditsOnV1TerrainStayBuildableWithClosedOutwardGeometry(VolumeBrushOperation operation, int lift)
    {
        const int units = PlanetDensityField.UnitsPerCell;
        var recipe = new PlanetLandformRecipe(1024, -24 * units, 32 * units, new(192, 24 * units), new(96, 12 * units),
            new(24, 2 * units), 48, 1, 2);
        var descriptor = new PlanetDescriptor(new Guid("9b0b8cfe-00e1-42e7-b651-709edf108998"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, PlanetDensityField.GeneratorVersion, 1, 1, recipe.ParameterSha256, 4096);
        var field = new PlanetDensityField(descriptor, recipe);
        var foot = new PlanetVector(16, Surface(field, 16, 16), 16);
        var selection = VolumeStreamingSelection.Select(descriptor, foot, new(1, 0, 0), supportCells: 8);
        var overlay = new VolumeEditOverlay(field);
        var random = new Random(7);
        for (var edit = 0UL; edit < 24; edit++)
        {
            int x = random.Next(6, 27), z = random.Next(6, 27);
            // Later edits aim at the changed surface, as a player does.
            var center = new LatticeCoordinate(x, Surface(overlay, x, z) + lift, z);
            overlay = overlay.Apply(new(edit + 1, 1, edit + 1, new(center.X - 1, center.Y - 1, center.Z - 1),
                new(center.X + 1, center.Y + 1, center.Z + 1), operation, operation == VolumeBrushOperation.Add ? (ushort)2 : (ushort)0),
                VolumeStreamingCoordinator.MaximumOverlaySamples, static () => { }, out _);
            Assert.IsNotNull(overlay);
        }

        var requests = overlay.Refine(selection, static () => { });
        var store = new PlanetBrickStore(overlay, (long)requests.Length * PlanetBrickStore.BrickPayloadBytes, requests.Length);
        foreach (var request in requests)
            Assert.IsTrue(store.TryGenerate(request.Brick));
        using var plan = VolumeMeshPlan.TryCreate(store, requests, 1, long.MaxValue, overlay.Digest);
        Assert.IsNotNull(plan);
        Assert.IsGreaterThan(0, Audit(plan), "The edits must reach a crease that the smoothed normals cannot describe.");
    }

    private static int Surface(IPlanetBrickSource source, int x, int z)
    {
        var y = 4200;
        while (source.SampleDensity(new LatticeCoordinate(x, y, z)) >= 0)
            y--;
        return y;
    }

    /// <summary>Checks winding and closed edges inside the window. Returns the number of flat crease triangles.</summary>
    internal static int Audit(VolumeMeshPlan plan)
    {
        var creases = 0;
        var edges = new Dictionary<(Vector3 A, Vector3 B), (int Count, int Balance)>();
        for (var z = 0; z < plan.Depth; z += 2)
        for (var y = 0; y < plan.Height; y += 2)
        for (var x = 0; x < plan.Width; x += 2)
        {
            var mesh = PlanetVolumeMesher.Build(plan, new(plan.Minimum.X + x, plan.Minimum.Y + y, plan.Minimum.Z + z), long.MaxValue);
            Assert.IsNotNull(mesh);
            var offset = new Vector3(x, y, z) * 32;
            foreach (var triangle in mesh.Triangles)
            {
                var face = Vector3.Cross(triangle.B.Position - triangle.A.Position, triangle.C.Position - triangle.A.Position);
                Assert.IsGreaterThan(0f, Vector3.Dot(face, triangle.A.Normal + triangle.B.Normal + triangle.C.Normal));
                if (triangle.A.Normal == triangle.B.Normal && triangle.B.Normal == triangle.C.Normal &&
                    triangle.A.Normal == Vector3.Normalize(face))
                    creases++;
                Add(triangle.A.Position + offset, triangle.B.Position + offset);
                Add(triangle.B.Position + offset, triangle.C.Position + offset);
                Add(triangle.C.Position + offset, triangle.A.Position + offset);
            }
        }
        var size = new Vector3(plan.Width, plan.Height, plan.Depth) * 32;
        foreach (var ((a, b), state) in edges)
        {
            var open = false;
            for (var axis = 0; axis < 3; axis++)
                open |= a[axis] == b[axis] && (a[axis] == 0 || a[axis] == size[axis]);
            if (!open)
                Assert.AreEqual((0, 0), (state.Count & 1, state.Balance), $"Open or misoriented edge {a} to {b}.");
        }
        return creases;

        void Add(Vector3 a, Vector3 b)
        {
            var forward = (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0;
            var edge = forward ? (a, b) : (b, a);
            var prior = edges.GetValueOrDefault(edge);
            edges[edge] = (prior.Count + 1, prior.Balance + (forward ? 1 : -1));
        }
    }
}

using System.Diagnostics;

namespace Groundwork.Voxels.Tests;

/// <summary>Rays that skip triangle ranges must answer exactly like a scan of every triangle.</summary>
[TestClass]
public sealed class VolumeCollisionRayBoundsTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void SkippingRangesMatchesTheFullScanAcrossCavesAndDetailSeams()
    {
        using var mesh = new CaveMesh();
        var random = new Random(114);
        int contacts = 0, multiple = 0, transitions = 0, exhausted = 0;
        for (var i = 0; i < 2400; i++)
        {
            var start = Point(random, i);
            var end = (i % 6) switch
            {
                0 => start with { X = Coordinate(random, i) },
                1 => start with { Y = Coordinate(random, i) },
                2 => start with { Z = Coordinate(random, i) },
                3 => start + (Point(random, i) - start) * 1e-3,
                _ => Point(random, i),
            };
            // Small buffers and budgets must stop at the same triangle.
            var capacity = i % 5 == 0 ? 1 : 32;
            var limits = i % 7 == 0 ? new VolumeQueryLimits(1 + random.Next(mesh.Triangles + 100), 64) : VolumeQueryLimits.Default;
            var result = Compare(mesh, start, end, capacity, limits, out var hits);
            if (result.Status == VolumeQueryStatus.Contact) contacts++;
            if (result.Status == VolumeQueryStatus.BudgetExceeded) exhausted++;
            if (result.Count > 1) multiple++;
            if (hits.Take(result.Count).Any(hit => hit.IsTransition)) transitions++;
        }
        Assert.IsGreaterThan(400, contacts);
        Assert.IsGreaterThan(100, multiple);
        Assert.IsGreaterThan(5, transitions);
        Assert.IsGreaterThan(100, exhausted);
    }

    [TestMethod]
    public void RaysThroughMeshVerticesAndEdgesMatchTheFullScan()
    {
        using var mesh = new CaveMesh();
        var random = new Random(44);
        var contacts = 0;
        for (var i = 0; i < 900; i++)
        {
            var target = mesh.Vertex(random);
            if (i % 2 == 0) target = (target + mesh.Vertex(random, repeat: true)) / 2;
            var direction = (i % 4) switch
            {
                0 => new CollisionVector(0, 0, 3),
                1 => new CollisionVector(3, 0, 0),
                _ => new CollisionVector(random.NextDouble() - .5, random.NextDouble() - .5, random.NextDouble() - .5) * 6,
            };
            // Every third ray ends exactly on the surface.
            var end = i % 3 == 0 ? target : target - direction;
            if (Compare(mesh, target + direction, end, 32, VolumeQueryLimits.Default, out _).Status == VolumeQueryStatus.Contact) contacts++;
        }
        Assert.IsGreaterThan(400, contacts);
    }

    [TestMethod]
    public void MissesOnlyBoundsBeyondTheMargin()
    {
        var block = new VolumeCollisionBlock(new(1, 1, 1), new(2, 2, 2));
        const double outside = VolumeCollisionRayBounds.Margin * 1.5, inside = VolumeCollisionRayBounds.Margin / 2;
        Assert.IsFalse(Misses(new(0, 1.5, 1.5), new(3, 0, 0)));
        Assert.IsTrue(Misses(new(0, 1.5, 1.5), new(.5, 0, 0)), "Ends before the bounds.");
        Assert.IsTrue(Misses(new(3, 1.5, 1.5), new(3, 0, 0)), "Points away.");
        Assert.IsTrue(Misses(new(0, 2 + outside, 1.5), new(3, 0, 0)));
        Assert.IsFalse(Misses(new(0, 2 + inside, 1.5), new(3, 0, 0)));
        Assert.IsTrue(Misses(new(0, 1.5, 1.5), new(3, 6, 0)), "Passes a corner.");
        // Zero and subnormal components, including a start exactly on an expanded plane.
        Assert.IsFalse(Misses(new(0, 2 + VolumeCollisionRayBounds.Margin, 1.5), new(3, 0, 0)));
        Assert.IsFalse(Misses(new(0, 2 + VolumeCollisionRayBounds.Margin, 1.5), new(3, double.Epsilon, -0.0)));
        Assert.IsFalse(Misses(new(1.5, 1.5, 1.5), new(double.Epsilon, 0, 0)), "Starts inside.");

        bool Misses(CollisionVector start, CollisionVector delta) => new VolumeCollisionRayBounds(start, delta).Misses(in block, default);
    }

    [TestMethod]
    public void WarmRaysDoNotAllocate()
    {
        using var mesh = new CaveMesh();
        var hits = new VolumeRayHit[32];
        var (start, end) = (mesh.World(new(40, 40, 90)), mesh.World(new(40, 40, 10)));
        for (var i = 0; i < 64; i++) _ = VolumeCollision.Ray(mesh.Generation, start, end, hits, VolumeQueryLimits.Default);
        // A ray that allocates does so in every batch. One-time runtime work can only touch single batches.
        var allocated = long.MaxValue;
        for (var batch = 0; batch < 4; batch++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 64; i++) _ = VolumeCollision.Ray(mesh.Generation, start, end, hits, VolumeQueryLimits.Default);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.AreEqual(0L, allocated);

        // Diagnostic only. Prop placement casts about a thousand of these rays for each published terrain.
        foreach (var exhaustive in new[] { true, false })
        {
            var started = Stopwatch.GetTimestamp();
            for (var i = 0; i < 200; i++)
                _ = VolumeCollision.RayCore(mesh.Generation, mesh.World(new(20 + i % 80, 20 + i / 4, 70)),
                    mesh.World(new(20 + i % 80, 20 + i / 4, 56)), hits, default, VolumeQueryLimits.Default, exhaustive);
            TestContext.WriteLine($"exhaustive={exhaustive}: {Stopwatch.GetElapsedTime(started).TotalMicroseconds / 200:F1} us per ray, {mesh.Triangles} triangles");
        }
    }

    private static VolumeRayResult Compare(CaveMesh mesh, CollisionVector from, CollisionVector to, int capacity,
        VolumeQueryLimits limits, out VolumeRayHit[] hits)
    {
        var (start, end) = (mesh.World(from), mesh.World(to));
        var expected = new VolumeRayHit[capacity]; hits = new VolumeRayHit[capacity];
        var expectedTriangles = new VolumeRayTriangleRef[capacity]; var triangles = new VolumeRayTriangleRef[capacity];
        var full = VolumeCollision.RayCore(mesh.Generation, start, end, expected, expectedTriangles, limits, exhaustive: true);
        var actual = VolumeCollision.RayCore(mesh.Generation, start, end, hits, triangles, limits);
        Assert.AreEqual(full, actual, $"{from} to {to}");
        CollectionAssert.AreEqual(expected, hits, $"{from} to {to}");
        CollectionAssert.AreEqual(expectedTriangles, triangles, $"{from} to {to}");
        return actual;
    }

    private static CollisionVector Point(Random random, int i) =>
        new(Coordinate(random, i), Coordinate(random, i), Coordinate(random, i));

    // Lattice, brick and window boundaries as well as arbitrary positions.
    private static double Coordinate(Random random, int i) =>
        i % 3 == 0 ? random.Next(0, 129) : i % 11 == 0 ? 32 * random.Next(0, 5) : random.NextDouble() * 128;

    private sealed class CaveMesh : IDisposable
    {
        private readonly VolumeArtifacts _artifacts;
        private CollisionVector _last;
        internal VolumeGeneration Generation { get; }
        internal int Triangles { get; }

        internal CaveMesh()
        {
            var source = new Caves();
            var window = VolumeStreamingSelection.Select(source.Descriptor, new(0, 0, 32), new(-1, 0, 0));
            var selection = window.WithMeshStrides([.. window.Requests.ToArray().Select(request => request.Brick.X - window.Minimum.X < 2 ? 1 : 2)]);
            var store = new PlanetBrickStore(source, 64L * PlanetBrickStore.BrickPayloadBytes, 64);
            foreach (var request in selection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
            Assert.IsNotNull(plan);
            var meshes = new PlanetVolumeMesh[8];
            for (var group = 0; group < 8; group++)
                meshes[group] = PlanetVolumeMesher.Build(plan, new(selection.Minimum.X + 2 * (group & 1), selection.Minimum.Y + (group & 2),
                    selection.Minimum.Z + (group >> 2) * 2), long.MaxValue)!;
            _artifacts = new(store, plan, meshes);
            Generation = new(1, VolumeWorkClass.Movement, selection, 0, 1, default, 10_000_000, default, source) { Artifacts = _artifacts };
            Triangles = meshes.Sum(mesh => mesh.Triangles.Length);
            Assert.IsTrue(meshes.Any(mesh => mesh.Triangles.ToArray().Any(triangle => triangle.IsTransition)));
        }

        internal PlanetVector World(CollisionVector local)
        {
            var origin = Generation.Selection.Minimum.Vertex(0, 0, 0);
            return new(origin.X + local.X, origin.Y + local.Y, origin.Z + local.Z);
        }

        // Plan-local position of a random triangle corner. A repeat returns the next corner of the same triangle.
        internal CollisionVector Vertex(Random random, bool repeat = false)
        {
            if (repeat) return _last;
            PlanetVolumeMesh mesh;
            do mesh = _artifacts.Meshes[random.Next(8)]; while (mesh.Triangles.Length == 0);
            var triangle = mesh.Triangles[random.Next(mesh.Triangles.Length)];
            var origin = Generation.Selection.Minimum.Vertex(0, 0, 0);
            _last = Local(triangle.B.Position);
            return Local(triangle.A.Position);
            CollisionVector Local(System.Numerics.Vector3 p) => new(mesh.Origin.X - origin.X + p.X,
                mesh.Origin.Y - origin.Y + p.Y, mesh.Origin.Z - origin.Z + p.Z);
        }

        public void Dispose() => _artifacts.Dispose();
    }

    // Uneven ground above a gallery of caves.
    private sealed class Caves : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor { get; } = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
        public long SampleDensity(LatticeCoordinate point)
        {
            var ground = point.Z - 32 - 3 * Math.Sin(point.X * .11) * Math.Cos(point.Y * .09) - point.X * .03;
            double x = point.X, y = 24 * Math.Sin(point.Y * Math.PI / 32) / Math.PI, z = point.Z - 10 - 2 * Math.Sin(point.X * .08);
            var cave = 7 - Math.Sqrt(y * y + z * z + 1) + Math.Sin(x * .1);
            return (long)(256 * Math.Max(ground, cave));
        }
        public ushort SampleMaterial(LatticeCoordinate cell) => (ushort)(1 + (cell.Z & 1));
    }
}

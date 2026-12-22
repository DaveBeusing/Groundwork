namespace Groundwork.Voxels.Tests;

/// <summary>Sphere sweeps on the WP18 reference mesh: a slope that crosses the 2:1 seam at x = 0 and ends at a wall.</summary>
[TestClass]
public sealed class VolumeCollisionReferenceMeshTests
{
    private const double Radius = .25, Skin = 1e-4;
    private static readonly CollisionVector SlopeNormal = new CollisionVector(-1, 0, 8) / Math.Sqrt(65);

    /// <summary>A moving sphere keeps touching the triangle below while it meets the next one at a shallow angle. That must
    /// neither exhaust the sweep nor stop it early. C02 is the unaccelerated sweep of the same mesh.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SpheresCrossTheSeamAndReachTheWallLikeC02(bool uneven)
    {
        using var mesh = new ReferenceMesh(uneven);
        var random = new Random(116);
        int crossings = 0, walls = 0, contacts = 0, exhausted = 0;
        var caches = new VolumeCollisionCoherentCache[1];
        for (int body = 0; body < 12; body++)
        {
            bool toWall = body % 6 == 5, eastward = toWall || body % 2 == 0;
            double x = toWall ? 46 : eastward ? -1.5 + random.NextDouble() : .5 + random.NextDouble();
            var center = new CollisionVector(x, -20 + body * 3.4 + random.NextDouble(), 32 + x / 8) +
                SlopeNormal * (Radius + (uneven ? .5 : .1));
            var velocity = new CollisionVector(eastward ? 3 : -3, random.NextDouble() - .5, 0);
            for (int tick = 0; tick < 50; tick++)
            {
                velocity += new CollisionVector(0, 0, -PlanetSurfaceWalker.GravityStrength * LooseSpherePhysics.StepSeconds);
                double remaining = LooseSpherePhysics.StepSeconds;
                bool west = center.X < 0;
                for (int sweep = 0; sweep < 2; sweep++)
                {
                    var motion = velocity * remaining;
                    var hit = Sweep(mesh, center, motion, caches);
                    Assert.IsTrue(hit.Status is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact, $"{hit.Status} at {center} along {motion}");
                    mesh.RequireFree(center, motion * hit.Fraction);
                    var c02 = VolumeCollision.Sweep(mesh.Generation, new(center.Planet, center.Planet, Radius), motion.Planet,
                        VolumeQueryLimits.Default, exhaustive: true);
                    // C02 has no projected bound, so it can run out of steps where the other sweep does not.
                    if (c02.Status == VolumeQueryStatus.BudgetExceeded) exhausted++;
                    else
                    {
                        Assert.AreEqual(c02.Status, hit.Status, $"C02 at {center} along {motion}");
                        // Both stop within the contact skin. A grazing path can enter it earlier than it reaches its middle.
                        if (hit.Status == VolumeQueryStatus.Contact)
                        {
                            Assert.IsLessThanOrEqualTo(Radius + Skin + 1e-9, mesh.Clearance(center + motion * c02.Fraction));
                            Assert.IsLessThanOrEqualTo(Radius + Skin + 1e-9, mesh.Clearance(center + motion * hit.Fraction));
                        }
                    }
                    center += motion * hit.Fraction;
                    remaining *= 1 - hit.Fraction;
                    if (hit.Status != VolumeQueryStatus.Contact) break;
                    contacts++;
                    var normal = new CollisionVector(hit.Normal);
                    if (normal.X < -.9) walls++;
                    velocity -= normal * Math.Min(0, CollisionVector.Dot(velocity, normal));
                }
                if (west != center.X < 0) crossings++;
            }
        }
        Assert.IsGreaterThanOrEqualTo(6, crossings);
        Assert.IsGreaterThan(0, walls);
        Assert.IsGreaterThan(200, contacts);
        Assert.AreEqual(uneven, exhausted > 0, $"C02 ran out of steps {exhausted} times.");
    }

    /// <summary>A sphere that falls onto the seam touches triangles of both levels of detail at once.</summary>
    [TestMethod]
    public void SeamTiesMatchC02()
    {
        using var mesh = new ReferenceMesh(uneven: false);
        int transitions = 0;
        for (int i = 0; i < 64; i++)
        {
            // Lattice corners, edge midpoints and faces of the seam plane and of both of its sides.
            var foot = new CollisionVector((i % 4 - 1) * .5, i / 4 * .5 - 4, 0);
            var center = new CollisionVector(foot.X, foot.Y, 32 + foot.X / 8) + SlopeNormal * (Radius + .1);
            var motion = SlopeNormal * -.2;
            var hit = Sweep(mesh, center, motion, new VolumeCollisionCoherentCache[1]);
            var c02 = VolumeCollision.Sweep(mesh.Generation, new(center.Planet, center.Planet, Radius), motion.Planet,
                VolumeQueryLimits.Default, exhaustive: true);
            Assert.AreEqual(VolumeQueryStatus.Contact, c02.Status);
            Assert.AreEqual(c02.Status, hit.Status);
            Assert.AreEqual(c02.Fraction, hit.Fraction, 1e-3);
            Assert.AreEqual(c02.IsTransition, hit.IsTransition);
            Assert.IsGreaterThan(1 - 1e-6, CollisionVector.Dot(new(c02.Normal), new(hit.Normal)));
            if (hit.IsTransition) transitions++;
        }
        Assert.IsGreaterThan(0, transitions);
    }

    /// <summary>Too few triangle tests are a failure of their own, never a contact or free motion.</summary>
    [TestMethod]
    public void ExhaustedTriangleBudgetFailsLikeC02()
    {
        using var mesh = new ReferenceMesh(uneven: false);
        var center = new CollisionVector(0, 0, 32) + SlopeNormal * (Radius + .01);
        var limits = new VolumeQueryLimits(1000, 64);
        var hit = Sweep(mesh, center, SlopeNormal * -.05, new VolumeCollisionCoherentCache[1], limits);
        var c02 = VolumeCollision.Sweep(mesh.Generation, new(center.Planet, center.Planet, Radius), (SlopeNormal * -.05).Planet, limits, exhaustive: true);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, hit.Status);
        Assert.AreEqual(c02.Status, hit.Status);
        Assert.AreEqual(0, hit.Fraction);
        Assert.IsLessThanOrEqualTo(limits.TriangleTests, hit.TriangleTests);
    }

    private static VolumeSweepResult Sweep(ReferenceMesh mesh, CollisionVector center, CollisionVector motion,
        VolumeCollisionCoherentCache[] caches, VolumeQueryLimits? limits = null)
    {
        var manifold = default(VolumeCollisionContactManifold);
        return VolumeCollision.Sweep(mesh.Generation, new(center.Planet, center.Planet, Radius), motion.Planet,
            limits ?? VolumeQueryLimits.Default, ref manifold, coherentCache: caches, projectedContact: true);
    }

    /// <summary>The benchmark's reference recipe: detailed bricks in the first two X columns, coarse bricks in the others.</summary>
    private sealed class ReferenceMesh : IDisposable
    {
        private readonly VolumeArtifacts artifacts;
        private readonly (CollisionVector A, CollisionVector B, CollisionVector C, CollisionVector Low, CollisionVector High)[] triangles;
        internal VolumeGeneration Generation { get; }
        internal ReferenceMesh(bool uneven)
        {
            var source = new SlopeAndWall(uneven);
            var window = VolumeStreamingSelection.Select(source.Descriptor, new(0, 0, 32), new(-1, 0, 0));
            var selection = window.WithMeshStrides([.. window.Requests.ToArray().Select(request => request.Brick.X - window.Minimum.X < 2 ? 1 : 2)]);
            var store = new PlanetBrickStore(source, 64L * PlanetBrickStore.BrickPayloadBytes, 64);
            foreach (var request in selection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
            Assert.IsNotNull(plan);
            var meshes = new List<PlanetVolumeMesh>();
            for (int group = 0; group < 8; group++)
                meshes.Add(PlanetVolumeMesher.Build(plan, new(selection.Minimum.X + 2 * (group & 1), selection.Minimum.Y + (group & 2),
                    selection.Minimum.Z + (group >> 2) * 2), long.MaxValue)!);
            artifacts = new(store, plan, [.. meshes]);
            Generation = new(1, VolumeWorkClass.Movement, selection, 0, 1, default, 10_000_000, default, source) { Artifacts = artifacts };
            Assert.IsTrue(meshes.Any(mesh => mesh.Triangles.ToArray().Any(triangle => triangle.IsTransition)));
            triangles = [.. meshes.SelectMany(mesh => mesh.Triangles.ToArray().Select(triangle =>
            {
                var (a, b, c) = (Vertex(triangle.A, mesh), Vertex(triangle.B, mesh), Vertex(triangle.C, mesh));
                return (a, b, c, new CollisionVector(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)), 0),
                    new CollisionVector(Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y)), 0));
            }))];
            Assert.IsGreaterThanOrEqualTo(4096, triangles.Length);
        }

        /// <summary>Checks the accepted path against every nearby triangle, without any sweep code.</summary>
        internal void RequireFree(CollisionVector center, CollisionVector motion)
        {
            for (int step = 0; step <= 8; step++)
            {
                var point = center + motion * (step / 8d);
                Assert.IsGreaterThanOrEqualTo(Radius - Skin - 1e-9, Clearance(point), $"Path from {center} along {motion}");
            }
        }
        /// <summary>Distance to the nearest triangle, or twice the radius when none is closer.</summary>
        internal double Clearance(CollisionVector point)
        {
            const double Reach = 2 * Radius;
            double nearest = Reach;
            foreach (ref readonly var triangle in triangles.AsSpan())
            {
                if (triangle.Low.X > point.X + Reach || triangle.High.X < point.X - Reach || triangle.Low.Y > point.Y + Reach || triangle.High.Y < point.Y - Reach) continue;
                VolumeCollision.CapsuleTriangleImpact(point, point, default, Radius, triangle.A, triangle.B, triangle.C, out _, out double distance);
                nearest = Math.Min(nearest, distance);
            }
            return nearest;
        }
        private static CollisionVector Vertex(VolumeVertex vertex, PlanetVolumeMesh mesh) => new(mesh.Origin.X + vertex.Position.X,
            mesh.Origin.Y + vertex.Position.Y, mesh.Origin.Z + vertex.Position.Z);
        public void Dispose() => artifacts.Dispose();
    }

    private sealed class SlopeAndWall(bool uneven) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor { get; } = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
        public long SampleDensity(LatticeCoordinate point) => Math.Min(256 * (point.Z - 32) - 32 * point.X + Bump(point), 256 * (48 - point.X));
        // Up to four centimeters, so neighbouring triangles meet at angles of a few degrees, as on the game's terrain.
        private long Bump(LatticeCoordinate point) => uneven ? Math.Abs(point.X * 7 + point.Y * 13) % 11 : 0;
        public ushort SampleMaterial(LatticeCoordinate cell) => 1;
    }
}

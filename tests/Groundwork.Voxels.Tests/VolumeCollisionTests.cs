using Groundwork.Core;
using Groundwork.Core.Tests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionTests
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
    private static readonly PlanetDescriptor CaveDescriptor = new(Descriptor.WorldId, Descriptor.PlanetId,
        Descriptor.Seed, PlanetGeologyField.GeneratorVersion, Descriptor.TerrainSchemaVersion,
        Descriptor.MaterialCatalogVersion, Descriptor.ParameterSha256, Descriptor.RadiusMeters);

    private static PlanetVector P(double x, double y, double z) => new(x, y, z);

    [TestMethod]
    public async Task MultiHitRaySeparatesCavityFloorAndCeilingAndRejectsPartialBuffers()
    {
        using var run = new Run(p => Math.Min(p.Z + 4, 4 - p.Z)); // Empty cavity between two solids.
        await run.Publish();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        var hits = new VolumeRayHit[8];
        var result = lease.Raycast(P(0, 0, -10), P(0, 0, 10), hits);
        Assert.AreEqual(VolumeQueryStatus.Contact, result.Status);
        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(6, hits[0].Distance, 2e-4); Assert.AreEqual(14, hits[1].Distance, 2e-4);
        Assert.IsGreaterThan(0, hits[0].Normal.Z); Assert.IsLessThan(0, hits[1].Normal.Z);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, lease.Raycast(P(0, 0, -10), P(0, 0, 10), new VolumeRayHit[1]).Status);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, lease.Raycast(P(0, 0, -10), P(0, 0, 10), hits, new(1, 1)).Status);
        Assert.AreEqual(VolumeQueryStatus.Invalid, lease.Raycast(default, default, hits).Status);
        Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, lease.Raycast(P(-1000, 0, 0), default, hits).Status);
    }

    [TestMethod]
    public void RayTriangleReferencesPreserveSortingCoincidentPayloadAndZeroAllocation()
    {
        using var fixture = new RayReferenceFixture();
        var hits = new VolumeRayHit[5]; var original = new VolumeRayHit[5];
        var refs = new VolumeRayTriangleRef[6]; Array.Fill(refs, new(-7, -8));
        var start = fixture.Point(2, 2, 0); var end = fixture.Point(2, 2, 30);
        var expected = VolumeCollision.Ray(fixture.Generation, start, end, original, VolumeQueryLimits.Default);
        var actual = VolumeCollision.RayWithTriangleRefs(fixture.Generation, start, end, hits, refs, VolumeQueryLimits.Default);
        Assert.AreEqual(expected, actual); Assert.AreEqual(3, actual.Count); Assert.AreEqual(4, actual.TriangleTests);
        CollectionAssert.AreEqual(original, hits);
        Assert.AreEqual(new VolumeRayTriangleRef(1, 1), refs[0]);
        Assert.AreEqual(new VolumeRayTriangleRef(0, 1), refs[1]);
        Assert.AreEqual(new VolumeRayTriangleRef(0, 0), refs[2]);
        Assert.AreEqual(new VolumeRayTriangleRef(-7, -8), refs[3]); Assert.AreEqual(new VolumeRayTriangleRef(-7, -8), refs[5]);
        Assert.AreEqual((ushort)2, hits[1].Material); Assert.IsTrue(hits[1].IsTransition);
        Assert.AreEqual(P(0, 0, 1), hits[1].Normal, "Coincident reversed transition must not replace the first face normal/material/reference.");
        for (var i = 0; i < actual.Count; i++)
        {
            var triangle = fixture.Generation.Artifacts!.Meshes[refs[i].MeshIndex].Triangles[refs[i].TriangleIndex];
            Assert.AreEqual(triangle.A.Material, hits[i].Material);
        }
        for (var i = 0; i < 32; i++) _ = VolumeCollision.RayWithTriangleRefs(fixture.Generation, start, end, hits, refs, VolumeQueryLimits.Default);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 32; i++) actual = VolumeCollision.RayWithTriangleRefs(fixture.Generation, start, end, hits, refs, VolumeQueryLimits.Default);
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before, "Caller-owned reference output must not allocate.");
        Assert.AreEqual(expected, actual);
        actual = VolumeCollision.RayWithTriangleRefs(fixture.Generation, end, start, hits, refs, VolumeQueryLimits.Default);
        Assert.AreEqual(VolumeCollision.Ray(fixture.Generation, end, start, original, VolumeQueryLimits.Default), actual);
        CollectionAssert.AreEqual(original, hits);
        Assert.AreEqual(new VolumeRayTriangleRef(0, 0), refs[0]); Assert.AreEqual(new VolumeRayTriangleRef(1, 1), refs[2]);
    }

    [TestMethod]
    public void RayTriangleReferencesKeepFailureBudgetsAndBufferBoundaries()
    {
        using var fixture = new RayReferenceFixture();
        var sentinel = new VolumeRayHit(-1, P(-1, -2, -3), default, 99);
        var hits = new VolumeRayHit[5]; var refs = new VolumeRayTriangleRef[5];
        Array.Fill(hits, sentinel); Array.Fill(refs, new(-7, -8));
        var start = fixture.Point(2, 2, 0); var end = fixture.Point(2, 2, 30);
        var invalid = VolumeCollision.RayWithTriangleRefs(fixture.Generation, start, end, hits, refs.AsSpan(0, 4), VolumeQueryLimits.Default);
        Assert.AreEqual(new VolumeRayResult(VolumeQueryStatus.Invalid, 0, fixture.Generation.Info, 0), invalid);
        Assert.IsTrue(hits.All(x => x == sentinel)); Assert.IsTrue(refs.All(x => x == new VolumeRayTriangleRef(-7, -8)));
        var aliased = System.Runtime.InteropServices.MemoryMarshal.Cast<VolumeRayHit, VolumeRayTriangleRef>(hits.AsSpan());
        Assert.AreEqual(invalid, VolumeCollision.RayWithTriangleRefs(fixture.Generation, start, end, hits, aliased, VolumeQueryLimits.Default));
        Assert.IsTrue(hits.All(x => x == sentinel), "Aliased output storage must be rejected before writes.");
        foreach (var budget in new[] { 1, 2, 3, 4 })
        foreach (var capacity in new[] { 0, 1, 2, 3, 5 })
        {
            var original = Enumerable.Repeat(sentinel, 5).ToArray(); Array.Fill(hits, sentinel); Array.Fill(refs, new(-7, -8));
            var limits = new VolumeQueryLimits(budget, 64);
            var expected = VolumeCollision.Ray(fixture.Generation, start, end, original.AsSpan(0, capacity), limits);
            var actual = VolumeCollision.RayWithTriangleRefs(fixture.Generation, start, end, hits.AsSpan(0, capacity), refs.AsSpan(0, capacity), limits);
            Assert.AreEqual(expected, actual); CollectionAssert.AreEqual(original, hits);
            for (var i = capacity; i < refs.Length; i++) Assert.AreEqual(new VolumeRayTriangleRef(-7, -8), refs[i]);
        }
        foreach (var (a, b) in new[] { (start, start), (P(double.NaN, 0, 0), end), (fixture.Point(-1, 2, 0), end) })
            Assert.AreEqual(VolumeCollision.Ray(fixture.Generation, a, b, hits, VolumeQueryLimits.Default),
                VolumeCollision.RayWithTriangleRefs(fixture.Generation, a, b, hits, refs, VolumeQueryLimits.Default));
    }

    [TestMethod]
    public async Task RayTriangleReferencesRemainBoundToRetainedPublication()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish();
        using var retained = run.Coordinator.TryRead(); Assert.IsNotNull(retained);
        var hits = new VolumeRayHit[8]; var refs = new VolumeRayTriangleRef[8]; var original = new VolumeRayHit[8];
        var a = P(0, 0, 0); var b = P(0, 0, 32);
        var old = retained.RaycastWithTriangleRefs(a, b, hits, refs);
        Assert.AreEqual(retained.Raycast(a, b, original), old); CollectionAssert.AreEqual(original, hits);
        Assert.AreEqual(retained.Info, old.Terrain); Assert.IsGreaterThan(0, old.Count);
        var selected = retained.Meshes[refs[0].MeshIndex].Triangles[refs[0].TriangleIndex];
        run.Coordinator.ChangeView(run.Coordinator.View.Frame, 1); Assert.IsTrue(run.Coordinator.ConfirmMask(run.Coordinator.View));
        await run.Publish(new Source(p => 4 * (p.Z - 16) - 1), 1, 2);
        using var current = run.Coordinator.TryRead(); Assert.IsNotNull(current);
        Assert.AreNotEqual(current.Info, old.Terrain);
        Assert.AreEqual(old, retained.RaycastWithTriangleRefs(a, b, hits, refs));
        Assert.AreEqual(selected, retained.Meshes[refs[0].MeshIndex].Triangles[refs[0].TriangleIndex]);
        var changed = current.RaycastWithTriangleRefs(a, b, hits, refs);
        Assert.AreEqual(current.Info, changed.Terrain); Assert.AreEqual(2UL, changed.Terrain.TerrainRevision);
        retained.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => retained.RaycastWithTriangleRefs(a, b, hits, refs));
    }

    // Same established immutable-generation fixture shape as the collision certificate controls.
    private sealed class RayReferenceFixture : IDisposable
    {
        private readonly VolumeArtifacts _artifacts;
        internal VolumeGeneration Generation { get; }
        internal RayReferenceFixture()
        {
            var source = new Source(_ => 1);
            var selection = VolumeStreamingSelection.Select(source.Descriptor, P(-1000, -1000, 32), P(-1, 0, 0));
            var store = new PlanetBrickStore(source, (long)selection.Requests.Length * PlanetBrickStore.BrickPayloadBytes, selection.Requests.Length);
            VolumeMeshPlan? plan = null;
            try
            {
                foreach (var request in selection.Requests) Assert.IsTrue(store.TryGenerate(request.Brick));
                plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue); Assert.IsNotNull(plan);
                var origin = selection.Minimum.Vertex(0, 0, 0);
                var transition = Triangle(10, 9) with { IsTransition = true };
                transition = transition with { A = transition.C, C = transition.A };
                var meshes = new[]
                {
                    new PlanetVolumeMesh(source.Descriptor, origin, 1, 0, plan.Identity, [Triangle(20, 1), Triangle(10, 2)]),
                    new PlanetVolumeMesh(source.Descriptor, new(origin.X + 32, origin.Y, origin.Z), 1, 0, plan.Identity,
                        [Rebase(transition), Rebase(Triangle(5, 3))])
                };
                _artifacts = new(store, plan, meshes);
                Generation = new(1, VolumeWorkClass.Movement, selection, 0, 1, default, 100000, default, source) { Artifacts = _artifacts };
            }
            catch
            {
                plan?.Dispose(); foreach (var request in selection.Requests) store.Evict(request.Brick); throw;
            }
        }
        private static VolumeTriangle Triangle(float z, ushort material) => new(
            new(new(0, 0, z), System.Numerics.Vector3.UnitZ, material),
            new(new(20, 0, z), System.Numerics.Vector3.UnitZ, material),
            new(new(0, 20, z), System.Numerics.Vector3.UnitZ, material));
        private static VolumeTriangle Rebase(VolumeTriangle t) => new(
            t.A with { Position = t.A.Position - new System.Numerics.Vector3(32, 0, 0) },
            t.B with { Position = t.B.Position - new System.Numerics.Vector3(32, 0, 0) },
            t.C with { Position = t.C.Position - new System.Numerics.Vector3(32, 0, 0) }) { IsTransition = t.IsTransition };
        internal PlanetVector Point(double x, double y, double z)
        {
            var origin = Generation.Selection.Minimum.Vertex(0, 0, 0); return P(origin.X + x, origin.Y + y, origin.Z + z);
        }
        public void Dispose() => _artifacts.Dispose();
    }

    [TestMethod]
    public async Task SweptCapsuleCannotTunnelThroughWallOrCeilingAndHandlesTangency()
    {
        using var run = new Run(p => Math.Min(4 - p.X, 4 - p.Z)); await run.Publish();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        var body = new VolumeCapsule(P(0, 0, 0), P(0, 0, 1), 0.25);
        var wall = lease.Sweep(body, P(40, 0, 0));
        Assert.AreEqual(VolumeQueryStatus.Contact, wall.Status);
        Assert.AreEqual(3.75 / 40, wall.Fraction, 2e-4); Assert.IsLessThan(0, wall.Normal.X);
        var ceiling = lease.Sweep(body, P(0, 0, 20));
        Assert.AreEqual(VolumeQueryStatus.Contact, ceiling.Status);
        Assert.AreEqual(2.75 / 20, ceiling.Fraction, 2e-4);
        Assert.AreEqual(VolumeQueryStatus.InitialOverlap, lease.Sweep(body with { A = P(4, 0, 0), B = P(4, 0, 1) }, default).Status);
        Assert.AreEqual(VolumeQueryStatus.Clear, lease.Sweep(body with { A = P(3.75, 0, 0), B = P(3.75, 0, 1) }, P(0, 1, 0)).Status);
        Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, lease.Sweep(body, P(1000, 0, 0)).Status);
        Assert.AreEqual(VolumeQueryStatus.Invalid, lease.Sweep(body with { Radius = double.NaN }, default).Status);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, lease.Sweep(body, P(1, 0, 0), new(1, 1)).Status);
    }

    [TestMethod]
    public async Task CapsuleInteriorAndSmallSolidCannotBeMissedByEndpointSampling()
    {
        using var run = new Run(p => (p.X - 2) * (p.X - 2) + p.Y * p.Y + (p.Z - 3) * (p.Z - 3) - 1); await run.Publish();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        var result = lease.Sweep(new VolumeCapsule(P(0, 0, 0), P(0, 0, 6), 0.25), P(10, 0, 0));
        Assert.AreEqual(VolumeQueryStatus.Contact, result.Status);
        Assert.IsTrue(result.Fraction > 0 && result.Fraction < 0.2);
        Assert.AreEqual(VolumeQueryStatus.InitialOverlap,
            lease.Sweep(new VolumeCapsule(P(2, 0, 0), P(2, 0, 6), 0.25), default).Status);
    }

    [TestMethod]
    public async Task PosePublishesOnlyAtCoreCommitAndStopOrViewChangeRevokesIt()
    {
        foreach (var stop in new[] { false, true })
        {
            using var run = new Run(p => p.Z - 16); await run.Publish();
            var state = new PlanetWalkState(P(0, 0, 16), P(1, 0, 0), default);
            Assert.IsNull(run.Coordinator.TryPlanMovement(state, 1, 0, out _));
            using var frame = await run.Open();
            var draft = run.Coordinator.TryPlanMovement(state, 1, 0, out var status);
            Assert.IsNotNull(draft, $"Movement status: {status}"); Assert.AreEqual(VolumeQueryStatus.Clear, status);
            Assert.IsNull(((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
            var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
            var prepared = run.Coordinator.TryPrepareMovement(draft, candidates, []);
            Assert.IsNotNull(prepared);
            if (stop) run.Coordinator.Stop();
            else run.Coordinator.ChangeView(PlanetLocalFrame.Create(default), 2);
            Assert.AreEqual(BarrierStatus.Unchanged, run.World.Publication.Finalization.TryFinalize(prepared).Status);
            Assert.IsNull(((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
        }
    }

    [TestMethod]
    public async Task CommittedPosePreventsTeleportAndOldTickDraftReuseAndKeepsRadialGravity()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 16), P(1, 0, 0), default);
        var draft = run.Coordinator.TryPlanMovement(state, 1, 0, out var status);
        Assert.IsNotNull(draft, $"Movement status: {status}"); Assert.AreEqual(VolumeQueryStatus.Clear, status);
        Assert.IsTrue(draft.Result.Grounded);
        Assert.AreEqual(PlanetSurfaceWalker.WalkSpeed / 60, draft.Result.State.Position.X, 1e-9);
        var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        var prepared = run.Coordinator.TryPrepareMovement(draft, candidates, []); Assert.IsNotNull(prepared);
        Assert.AreEqual(BarrierStatus.Committed, run.World.Publication.Finalization.TryFinalize(prepared).Status);
        Assert.AreEqual(draft.Result.State, ((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
        CoreRuntimeFixture.PublishObserver(run.World, run.World.Publication.Committed.Read().Stamp, (int)run.Tick);
        await run.Begin();
        Assert.IsNull(run.Coordinator.TryPlanMovement(state, 1, 0, out status)); Assert.AreEqual(VolumeQueryStatus.Invalid, status);
        var next = run.Coordinator.TryPlanMovement(draft.Result.State, 0, 0, out _); Assert.IsNotNull(next);
        candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        Assert.IsNull(run.Coordinator.TryPrepareMovement(draft, candidates, []));
        Assert.IsNotNull(run.Coordinator.TryPrepareMovement(next, candidates, []));
    }

    [TestMethod]
    public async Task StaticObstaclesCanSupportTheWalkerAndBlockWalking()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 20), P(1, 0, 0), default);
        var terrainOnly = run.Coordinator.TryPlanMovement(state, 1, 0, out var status);
        Assert.IsNotNull(terrainOnly);
        Assert.IsFalse(terrainOnly.Result.Grounded);
        Assert.IsGreaterThan(state.Position.X, terrainOnly.Result.State.Position.X);
        Assert.IsLessThan(state.Position.Z, terrainOnly.Result.State.Position.Z);

        var blocked = run.Coordinator.TryPlanMovementWithStaticObstacles(state, 1, 0,
            static (start, end) => end.A.X > start.A.X ? new(VolumeQueryStatus.Contact, 0.5, P(-1, 0, 0), default, 0)
                : end.A.Z < start.A.Z ? new(VolumeQueryStatus.Contact, 0, P(0, 0, 1), default, 0)
                : new(VolumeQueryStatus.Clear, 1, default, default, 0), out status);
        Assert.IsNotNull(blocked);
        Assert.AreEqual(VolumeQueryStatus.Clear, status);
        Assert.IsTrue(blocked.Result.Grounded);
        Assert.AreEqual(state.Position, blocked.Result.State.Position);
        Assert.IsNull(((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
    }

    [TestMethod]
    public async Task MalformedStaticObstacleContactHoldsWithoutPublishingMotion()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 20), P(1, 0, 0), default);
        var committed = run.World.Publication.Committed.Read().Root;
        foreach (var (fraction, normal) in new[]
            { (double.NaN, P(-1, 0, 0)), (0.5, default(PlanetVector)), (0.5, P(2, 0, 1)) })
        {
            Assert.IsNull(run.Coordinator.TryPlanMovementWithStaticObstacles(state, 1, 0,
                (start, end) => end.A.X > start.A.X ? new(VolumeQueryStatus.Contact, fraction, normal, default, 0)
                    : new(VolumeQueryStatus.Clear, 1, default, default, 0), out var status));
            Assert.AreEqual(VolumeQueryStatus.Invalid, status);
            Assert.AreSame(committed, run.World.Publication.Committed.Read().Root);
        }
    }

    [TestMethod]
    public async Task MissingCoverageInvalidInputAndExhaustionHoldWithoutAccumulatingMotion()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 20), P(1, 0, 0), default);
        Assert.IsNull(run.Coordinator.TryPlanMovement(state, 1, 0, out var status, new(1, 1)));
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, status);
        Assert.IsNull(run.Coordinator.TryPlanMovement(state, 2, 0, out status)); Assert.AreEqual(VolumeQueryStatus.Invalid, status);
        Assert.IsNull(run.Coordinator.TryPlanMovement(state with { Position = P(1000, 0, 20) }, 1, 0, out status));
        Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, status);
        var draft = run.Coordinator.TryPlanMovement(state, 1, 0, out status); Assert.IsNotNull(draft);
        Assert.AreEqual(4d / 60, draft.Result.State.Position.X, 1e-9);
        Assert.AreEqual(20 - 9.81 / 3600, draft.Result.State.Position.Z, 1e-9);
        Assert.IsFalse(draft.Result.Grounded);
    }

    [TestMethod]
    public async Task EveryCubeEdgeAndCornerHitsActualTransitionGeometryAcrossRevisionAndRebase()
    {
        static long Sample(LatticeCoordinate p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
        static PlanetVector Axis(int axis, double amount) => axis == 0 ? P(amount, 0, 0) : axis == 1 ? P(0, amount, 0) : P(0, 0, amount);
        static PlanetVector Add(PlanetVector a, PlanetVector b) => P(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        var points = new HashSet<LatticeCoordinate>();
        foreach (var (face, edge, _, _) in PlanetCoordinateTests.Seams)
        {
            var d = PlanetCoordinates.Direction(PlanetCoordinates.SampleEdge(new PlanetPatchKey(face, 0, 0, 0), edge, 8));
            var scale = 32 / Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z)));
            points.Add(new LatticeCoordinate((long)Math.Round(d.X * scale), (long)Math.Round(d.Y * scale), (long)Math.Round(d.Z * scale)));
        }
        for (var x = -1; x <= 1; x += 2) for (var y = -1; y <= 1; y += 2) for (var z = -1; z <= 1; z += 2)
            points.Add(new LatticeCoordinate(x * 32, y * 32, z * 32));
        Assert.HasCount(20, points);
        foreach (var point in points)
        {
            var seam = P(point.X, point.Y, point.Z);
            var axis = point.X != 0 ? 0 : 1;
            var normalAxis = (axis + 1) % 3;
            var normal = Axis(normalAxis, 1);
            var camera = Add(seam, Axis(axis, -Sample(point, axis)));
            var forward = Axis(axis, -Math.Sign(Sample(point, axis)));
            using var run = new Run(p => Sample(p, normalAxis) - Sample(point, normalAxis), camera, forward: forward);
            await run.Publish(); using var frame = await run.Open();
            using var retained = run.Coordinator.TryRead(); Assert.IsNotNull(retained);
            Assert.IsTrue(retained.Meshes.ToArray().Any(m => m.Triangles.ToArray().Any(t => t.IsTransition)));
            var start = Add(seam, Axis(normalAxis, 4)); var end = Add(seam, Axis(normalAxis, -4));
            var hits = new VolumeRayHit[8];
            var ray = retained.Raycast(start, end, hits);
            Assert.AreEqual(VolumeQueryStatus.Contact, ray.Status); Assert.AreEqual(1, ray.Count);
            Assert.IsTrue(hits[0].IsTransition, $"Ray must cross transition at {point}");
            Assert.AreEqual(4, hits[0].Distance, 2e-4);
            Assert.AreEqual(1, retained.Raycast(end, start, hits).Count);
            Assert.IsTrue(hits[0].IsTransition);
            var sphere = new VolumeCapsule(start, start, 0.25);
            var before = retained.Sweep(sphere, Axis(normalAxis, -8));
            Assert.AreEqual(VolumeQueryStatus.Contact, before.Status);
            Assert.IsTrue(before.IsTransition, $"Sphere must hit transition at {point}");
            Assert.AreEqual(3.75 / 8, before.Fraction, 2e-4);
            var body = sphere with { A = Add(start, Axis((normalAxis + 1) % 3, -0.3)), B = Add(start, Axis((normalAxis + 1) % 3, 0.3)) };
            Assert.AreEqual(VolumeQueryStatus.Contact, retained.Sweep(body, Axis(normalAxis, -8)).Status);
            run.Coordinator.ChangeView(run.Coordinator.View.Frame, 1);
            Assert.IsTrue(run.Coordinator.ConfirmMask(run.Coordinator.View));
            Assert.IsFalse(run.Coordinator.HasAdmittedCoverage(camera));
            await run.Publish(new Source(p => 4 * (Sample(p, normalAxis) - Sample(point, normalAxis)) - 1), 1, 2);
            Assert.IsFalse(run.Coordinator.HasAdmittedCoverage(camera));
            using var edited = run.Coordinator.TryRead(); Assert.IsNotNull(edited);
            var changed = edited.Raycast(start, end, hits);
            Assert.AreEqual(VolumeQueryStatus.Contact, changed.Status);
            Assert.AreEqual(2UL, changed.Terrain.TerrainRevision);
            Assert.AreEqual(3.75, hits[0].Distance, 2e-4);
            using var newFrame = await run.Open(); Assert.IsTrue(run.Coordinator.HasAdmittedCoverage(camera));
            var origin = PlanetLocalFrame.Create(camera);
            Assert.IsTrue(origin.TryRebase(Add(camera, Axis(axis, 24)), out origin));
            run.Coordinator.ChangeView(origin, 2);
            Assert.IsFalse(run.Coordinator.HasAdmittedCoverage(camera));
            Assert.AreEqual(before, retained.Sweep(sphere, Axis(normalAxis, -8)));
            Assert.AreEqual(1UL, retained.Info.TerrainRevision);
        }
    }

    [TestMethod]
    public async Task WalkableSlopeAndFastFallRespectTheWholeCapsule()
    {
        using (var slope = new Run(p => 4 * (p.Z - 16) - p.X))
        {
            await slope.Publish(); using var frame = await slope.Open();
            var foot = 16 + 0.25 * (Math.Sqrt(1.0625) - 1);
            var state = new PlanetWalkState(P(0, 0, foot), P(1, 0, 0), default);
            var step = slope.Coordinator.TryPlanMovement(state, 1, 0, out var status);
            Assert.IsNotNull(step, $"Slope: {status}");
            Assert.IsGreaterThan(0, step.Result.State.Position.X);
            Assert.IsGreaterThan(foot, step.Result.State.Position.Z);
            Assert.IsTrue(step.Result.Grounded);
        }
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var visible = await run.Open();
        var fall = new PlanetWalkState(P(0, 0, 40), P(1, 0, 0), P(0, 0, -1800));
        var result = run.Coordinator.TryPlanMovement(fall, 0, 0, out var fallStatus);
        Assert.IsNotNull(result, $"Fall: {fallStatus}");
        Assert.IsTrue(result.Result.Grounded);
        Assert.AreEqual(16, result.Result.State.Position.Z, 2e-4);
    }

    [TestMethod]
    public async Task UpwardMotionHitsCavityRoofInsteadOfChoosingAnotherRadialGround()
    {
        using var run = new Run(p => Math.Min(p.Z - 16, 20 - p.Z));
        await run.Publish(); using var visible = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 16.1), P(1, 0, 0), P(0, 0, 240));
        var result = run.Coordinator.TryPlanMovement(state, 0, 0, out var status);
        Assert.IsNotNull(result, $"Roof: {status}");
        Assert.AreEqual(18.3, result.Result.State.Position.Z, 2e-4);
        Assert.IsFalse(result.Result.Grounded);
        Assert.AreEqual(0, result.Result.State.Velocity.Z);
    }

    [TestMethod]
    public async Task ReplacementThatWouldEmbedThePlayerCannotChangeTheCommittedRoot()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 16), P(1, 0, 0), default);
        var movement = run.Coordinator.TryPlanMovement(state, 0, 0, out _); Assert.IsNotNull(movement);
        var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        var pose = run.Coordinator.TryPrepareMovement(movement, candidates, []); Assert.IsNotNull(pose);
        var outcome = run.World.Publication.Finalization.TryFinalize(pose);
        Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
        CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp!.Value, (int)run.Tick);
        var original = run.World.Publication.Committed.Read().Root;
        using var old = run.Coordinator.TryRead(); Assert.IsNotNull(old);
        run.Coordinator.ChangeView(run.Coordinator.View.Frame, 1);
        Assert.IsTrue(run.Coordinator.ConfirmMask(run.Coordinator.View));
        Assert.AreEqual(VolumeAdmission.Accepted, run.Coordinator.TryStage(VolumeWorkClass.FirstEdit,
            run.Selection, 1, 2, 10_000_000, run.Unit, new Source(p => p.Z - 18), out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            Assert.IsTrue(work.Execute()); await run.Begin();
            candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
            Assert.IsNull(run.Coordinator.TryPreparePublication(work.Generation, candidates, []));
            var unchanged = CoreRuntimeFixture.Prepare(run.World, candidates, []);
            Assert.AreEqual(BarrierStatus.Unchanged, run.World.Publication.Finalization.TryFinalize(unchanged).Status);
            Assert.AreSame(original, run.World.Publication.Committed.Read().Root);
            Assert.IsTrue(run.Coordinator.Statistics.MovementHeld);
            Assert.AreEqual(1UL, old.Info.TerrainRevision);
        }
        old.Dispose();
        Assert.Throws<ObjectDisposedException>(() => old.Sweep(new VolumeCapsule(default, default, 1), default));
    }

    [TestMethod]
    public async Task RelocationCommitsRemoteCoverageAndVerifiedPoseTogether()
    {
        using var run = new Run(p => p.Z - 128, center: P(0, 0, 128));
        var source = await CommitRelocationSourceAsync(run);
        var requested = P(80, 0, 128.4);
        var request = new VolumeRelocationRequest(source.Terrain, source.Player!.Value, requested);
        using (var oldCoverage = run.Coordinator.TryRead())
        {
            Assert.IsNotNull(oldCoverage);
            var hits = new VolumeRayHit[4];
            Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable,
                oldCoverage.Raycast(requested, P(80, 0, 127), hits).Status);
        }

        var (work, candidates) = await StageRelocationAsync(run, source, requested);
        using (work)
        {
            var prepared = run.Coordinator.TryPrepareRelocation(work.Generation, candidates, [], request,
                out var status, out var destination);
            Assert.AreEqual(VolumeRelocationStatus.Prepared, status);
            Assert.IsNotNull(prepared);
            Assert.IsTrue(destination.HasValue);
            // The radial lower cap is tilted against this fixture's flat Z plane.
            var upZ = requested.Z / Math.Sqrt(requested.X * requested.X + requested.Z * requested.Z);
            var supportedZ = 128 + PlanetSurfaceWalker.BodyRadius * (1 - upZ);
            Assert.AreEqual(supportedZ, destination.Value.Position.Z, 0.002);
            Assert.AreEqual(requested.X * destination.Value.Position.Z / requested.Z, destination.Value.Position.X, 1e-9);
            Assert.AreEqual(default, destination.Value.Velocity);
            Assert.AreSame(source, run.World.Publication.Committed.Read().Root);

            var outcome = run.World.Publication.Finalization.TryFinalize(prepared);
            Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
            CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp!.Value, (int)run.Tick);
            var moved = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
            Assert.AreEqual(destination, moved.Player);
            Assert.AreEqual(work.Generation, moved.Terrain.Generation);
            Assert.AreEqual(source.Terrain.TerrainRevision, moved.Terrain.TerrainRevision);
            Assert.AreSame(source.State, moved.State);
            Assert.IsTrue(run.Coordinator.Statistics.MovementHeld);

            using var frame = run.Coordinator.TryRegisterFrame(work.Generation, run.Coordinator.View, 2);
            Assert.IsNotNull(frame);
            Assert.IsTrue(run.Coordinator.AcknowledgeFrame(frame));
            await run.Begin();
            Assert.IsTrue(run.Coordinator.BeginTick(run.World.Publication.Committed.Read().Stamp));
            Assert.IsNull(run.Coordinator.TryPlanMovement(source.Player.Value, 0, 0, out var walkStatus));
            Assert.AreEqual(VolumeQueryStatus.Invalid, walkStatus);
            var walk = run.Coordinator.TryPlanMovement(destination.Value, 0, 0, out walkStatus);
            Assert.IsNotNull(walk, $"Destination was not walkable: {walkStatus}");
            Assert.IsTrue(walk.Result.Grounded);
        }
    }

    [TestMethod]
    public async Task RelocationReachesTheFarSideOfThePlanet()
    {
        // A block whose side face stands upright to the radius 8.3 km away, farther than a planet with a radius of 4 km is wide.
        using var run = new Run(p => Math.Max(Math.Abs(p.Z) - 128, Math.Abs(p.X) - 8_300), center: P(0, 0, 128));
        var source = await CommitRelocationSourceAsync(run);
        var requested = P(-8_300.4, 0, 0);
        var request = new VolumeRelocationRequest(source.Terrain, source.Player!.Value, requested);
        var (work, candidates) = await StageRelocationAsync(run, source, requested);
        using (work)
        {
            var prepared = run.Coordinator.TryPrepareRelocation(work.Generation, candidates, [], request,
                out var status, out var destination);
            Assert.AreEqual(VolumeRelocationStatus.Prepared, status);
            Assert.IsNotNull(prepared);
            Assert.AreEqual(-8_300, destination!.Value.Position.X, 0.002);
            // The old heading points along X, which is up at this place.
            Assert.AreEqual(P(0, 1, 0), destination.Value.Heading);
            Assert.AreEqual(BarrierStatus.Committed, run.World.Publication.Finalization.TryFinalize(prepared).Status);
            var moved = (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
            Assert.AreEqual(destination, moved.Player);
            Assert.AreEqual(source.Terrain.TerrainRevision, moved.Terrain.TerrainRevision);
        }
    }

    [TestMethod]
    public async Task RelocationSettlesAmongAsManyTrianglesAsACave()
    {
        // Layers below the floor give the window more triangles than a flat world has. Every sweep step is charged for all of them.
        static long Layered(LatticeCoordinate p)
        {
            if (p.X is >= -8 and <= 8 && p.Y is >= -8 and <= 8)
                return 4 * (p.Z - 128) + Math.Abs(p.X);
            var gap = Math.Abs(p.X) < 32 && Math.Abs(p.Y) < 32 && p.Z is > 72 and < 128 && (p.Z & 3) < 2;
            return gap ? 4 : 4 * (p.Z - 128);
        }

        using var run = new Run(Layered, center: P(0, 0, 128), meshBytes: 32_000_000);
        var source = await CommitRelocationSourceAsync(run);
        var requested = P(0.2, 0, 128.6);
        var (work, candidates) = await StageRelocationAsync(run, source, requested);
        using (work)
        {
            var prepared = run.Coordinator.TryPrepareRelocation(work.Generation, candidates, [],
                new VolumeRelocationRequest(source.Terrain, source.Player!.Value, requested), out var status, out var destination);
            Assert.AreEqual(VolumeRelocationStatus.Prepared, status);
            Assert.IsNotNull(prepared);
            Assert.IsTrue(destination.HasValue);
        }
    }

    [TestMethod]
    public async Task RelocationRejectsStaleSourceAndUnsafeDestinationsWithoutChangingCoverage()
    {
        using var run = new Run(p => p.Z - 128, center: P(0, 0, 128));
        var source = await CommitRelocationSourceAsync(run);
        var requested = P(4, 0, 128.4);
        var request = new VolumeRelocationRequest(source.Terrain, source.Player!.Value, requested);
        var (work, candidates) = await StageRelocationAsync(run, source, requested);
        using (work)
        {
            Reject(request with { SourceTerrain = source.Terrain with { Generation = 99 } }, VolumeRelocationStatus.StaleSource);
            Reject(request with { SourcePlayer = source.Player.Value with { Velocity = P(1, 0, 0) } }, VolumeRelocationStatus.StaleSource);
            Reject(request with { Destination = P(double.NaN, 0, 128) }, VolumeRelocationStatus.InvalidDestination);
            Reject(request with { Destination = P(16_385, 0, 128) }, VolumeRelocationStatus.InvalidDestination);
            Reject(request with { Destination = default }, VolumeRelocationStatus.InvalidDestination);
            Reject(request with { Destination = P(200, 0, 128) }, VolumeRelocationStatus.Unavailable);
            Reject(request with { Destination = P(4, 0, 127) }, VolumeRelocationStatus.Obstructed);
            Reject(request with { Destination = P(4, 0, 131) }, VolumeRelocationStatus.Unsupported);
            Reject(request, VolumeRelocationStatus.Obstructed,
                static (_, _) => new(VolumeQueryStatus.InitialOverlap, 0, default, default, 0));
            Reject(request, VolumeRelocationStatus.Unavailable,
                static (_, _) => new(VolumeQueryStatus.Contact, double.NaN, P(0, 0, 1), default, 0));

            var unchanged = CoreRuntimeFixture.Prepare(run.World, candidates, []);
            Assert.AreEqual(BarrierStatus.Unchanged, run.World.Publication.Finalization.TryFinalize(unchanged).Status);
            Assert.AreSame(source, run.World.Publication.Committed.Read().Root);
            Assert.IsTrue(run.Coordinator.Statistics.MovementHeld);
            using var retained = run.Coordinator.TryRead();
            Assert.IsNotNull(retained);
            Assert.AreEqual(source.Terrain, retained.Info);
        }

        void Reject(VolumeRelocationRequest attempt, VolumeRelocationStatus expected,
            Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweep = null)
        {
            Assert.IsNull(run.Coordinator.TryPrepareRelocation(work.Generation, candidates, [], attempt,
                out var status, out var destination, sweep));
            Assert.AreEqual(expected, status);
            Assert.IsNull(destination);
            Assert.AreSame(source, run.World.Publication.Committed.Read().Root);
        }
    }

    [TestMethod]
    public async Task RelocationCanSettleOnStaticSupportButNewViewRevokesThePreparedSwap()
    {
        using var run = new Run(p => p.Z - 128, center: P(0, 0, 128));
        var source = await CommitRelocationSourceAsync(run);
        var requested = P(0, 0, 130);
        var request = new VolumeRelocationRequest(source.Terrain, source.Player!.Value, requested);
        var (work, candidates) = await StageRelocationAsync(run, source, requested);
        using (work)
        {
            var prepared = run.Coordinator.TryPrepareRelocation(work.Generation, candidates, [], request,
                out var status, out var destination,
                static (start, end) => end.A.Z < start.A.Z
                    ? new(VolumeQueryStatus.Contact, 0.5, P(0, 0, 1), default, 0)
                    : new(VolumeQueryStatus.Clear, 1, default, default, 0));
            Assert.AreEqual(VolumeRelocationStatus.Prepared, status);
            Assert.IsNotNull(prepared);
            Assert.IsTrue(destination.HasValue);
            Assert.AreEqual(129.501, destination.Value.Position.Z, 1e-9);

            run.Coordinator.ChangeView(run.Coordinator.View.Frame, 2);
            Assert.AreEqual(BarrierStatus.Unchanged, run.World.Publication.Finalization.TryFinalize(prepared).Status);
            Assert.AreSame(source, run.World.Publication.Committed.Read().Root);
            using var retained = run.Coordinator.TryRead();
            Assert.IsNotNull(retained);
            Assert.AreEqual(source.Terrain, retained.Info);
        }
    }

    private static async Task<VolumeWorldRoot> CommitRelocationSourceAsync(Run run)
    {
        await run.Publish();
        using var frame = await run.Open();
        var initial = new PlanetWalkState(P(0, 0, 128), P(1, 0, 0), default);
        var draft = run.Coordinator.TryPlanMovement(initial, 0, 0, out var status);
        Assert.IsNotNull(draft, $"Initial support failed: {status}");
        var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        var prepared = run.Coordinator.TryPrepareMovement(draft, candidates, []);
        Assert.IsNotNull(prepared);
        var outcome = run.World.Publication.Finalization.TryFinalize(prepared);
        Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
        CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp!.Value, (int)run.Tick);
        return (VolumeWorldRoot)run.World.Publication.Committed.Read().Root;
    }

    private static async Task<(VolumeStreamingWork Work, CandidateSet Candidates)> StageRelocationAsync(
        Run run, VolumeWorldRoot source, PlanetVector center)
    {
        var current = run.Coordinator.View;
        Assert.IsTrue(current.Frame.TryRebase(center, out var frame));
        run.Coordinator.ChangeView(frame, current.RendererEpoch);
        Assert.IsTrue(run.Coordinator.ConfirmMask(run.Coordinator.View));
        var work = run.StageRelocation(center, source.Terrain.TerrainRevision);
        try
        {
            Assert.IsTrue(work.Execute());
            await run.Begin();
            return (work, await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults));
        }
        catch
        {
            work.Dispose();
            throw;
        }
    }

    [TestMethod]
    public async Task QuerySmokeReportsLatencyAndManagedAllocations()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        var sphere = new VolumeCapsule(P(0, 0, 20), P(0, 0, 20), 0.25);
        for (var i = 0; i < 16; i++) _ = lease.Sweep(sphere, P(0, 0, -8));
        var samples = new double[64];
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < samples.Length; i++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            var result = lease.Sweep(sphere, P(0, 0, -8));
            samples[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.Status != VolumeQueryStatus.Contact) Assert.Fail("Benchmark query failed.");
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Array.Sort(samples);
        Console.WriteLine($"C02 smoke: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}; " +
            $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; cores={Environment.ProcessorCount}; " +
            $"triangles={lease.Meshes.ToArray().Sum(m => m.Triangles.Length)}; n=64; " +
            $"p50={samples[31]:F4}ms p95={samples[60]:F4}ms p99={samples[63]:F4}ms; managedBytes={bytes}. " +
            "Single-thread portable query smoke, not Q01 production/hardware qualification.");
        Assert.AreEqual(0L, bytes, "Warmed query must not allocate managed memory.");
    }

    [TestMethod]
    public async Task FullSemanticJournalStopsMovementBeforeAnyPoseSwap()
    {
        using var run = new Run(p => p.Z - 16, journal: 7);
        await run.Publish(); using var frame = await run.Open();
        var draft = run.Coordinator.TryPlanMovement(new(P(0, 0, 16), P(1, 0, 0), default), 1, 0, out _);
        Assert.IsNotNull(draft);
        var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        Assert.IsNull(run.Coordinator.TryPrepareMovement(draft, candidates, []));
        Assert.IsTrue(run.Coordinator.Statistics.Stopped);
        Assert.IsNotNull(run.Coordinator.TerminalEvidence);
        var fallback = CoreRuntimeFixture.Prepare(run.World, candidates, []);
        Assert.AreEqual(BarrierStatus.Unchanged, run.World.Publication.Finalization.TryFinalize(fallback).Status);
        Assert.IsNull(((VolumeWorldRoot)run.World.Publication.Committed.Read().Root).Player);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MovementEvidenceKeepsSwapOrRevocationOutcomeBeforeHandoff(bool swapFirst)
    {
        using var run = new Run(p => p.Z - 16, journal: 8);
        await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 16), P(1, 0, 0), default);
        var draft = run.Coordinator.TryPlanMovement(state, 1, 0, out _); Assert.IsNotNull(draft);
        var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        var prepared = run.Coordinator.TryPrepareMovement(draft, candidates, []); Assert.IsNotNull(prepared);
        for (var i = 0; i < 7; i++) Assert.IsTrue(run.Coordinator.TryReadEvent(out _));
        Assert.IsFalse(run.Coordinator.TryReadEvent(out _), "Pending movement outcome cannot be handed off.");
        BarrierOutcome outcome;
        if (swapFirst) { outcome = run.World.Publication.Finalization.TryFinalize(prepared); run.Coordinator.Stop(); }
        else { run.Coordinator.Stop(); outcome = run.World.Publication.Finalization.TryFinalize(prepared); }
        Assert.AreEqual(swapFirst ? BarrierStatus.Committed : BarrierStatus.Unchanged, outcome.Status);
        Assert.IsTrue(run.Coordinator.TryReadEvent(out var record));
        Assert.AreEqual(swapFirst ? VolumeEventKind.MovementCommit : VolumeEventKind.MovementRejected, record.Kind);
        Assert.IsNotNull(record.Movement);
        Assert.AreEqual(state, record.Movement.Value.Before);
        Assert.AreEqual(draft.Result, record.Movement.Value.Result);
        Assert.AreEqual(swapFirst ? outcome.Stamp : null, record.Stamp);
    }

    [TestMethod]
    public async Task FailedPreparationCanRetryTheSameSealedBarrier()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var frame = await run.Open();
        var draft = run.Coordinator.TryPlanMovement(new(P(0, 0, 16), P(1, 0, 0), default), 1, 0, out _);
        Assert.IsNotNull(draft);
        var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        Assert.IsNull(run.Coordinator.TryPrepareMovement(draft, candidates, default));
        var prepared = run.Coordinator.TryPrepareMovement(draft, candidates, []); Assert.IsNotNull(prepared);
        Assert.AreEqual(BarrierStatus.Committed, run.World.Publication.Finalization.TryFinalize(prepared).Status);
        var records = new List<VolumeStreamingEvent>();
        while (run.Coordinator.TryReadEvent(out var record)) records.Add(record);
        Assert.AreEqual(1, records.Count(r => r.Kind == VolumeEventKind.MovementRejected));
        Assert.AreEqual(1, records.Count(r => r.Kind == VolumeEventKind.MovementCommit));
    }

    [TestMethod]
    public async Task SubUlpRadiusAtUpperCoverageFacesEdgesAndCornerReturnsAStatus()
    {
        using var run = new Run(_ => 1); await run.Publish();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        foreach (var point in new[] { P(64, 0, 20), P(64, 64, 20), P(64, 64, 64) })
            Assert.AreEqual(VolumeQueryStatus.Clear, lease.Sweep(new VolumeCapsule(point, point, 1e-16), default).Status);
    }

    [TestMethod]
    public async Task AirborneWallContactDoesNotSuppressGravityAcrossTicks()
    {
        using var run = new Run(p => 3 - 10 * p.X); await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 20), P(1, 0, 0), default);
        for (var i = 0; i < 8; i++)
        {
            var draft = run.Coordinator.TryPlanMovement(state, 1, 0, out var status);
            Assert.IsNotNull(draft, $"Wall gravity: {status}");
            Assert.IsLessThan(state.Position.Z, draft.Result.State.Position.Z);
            Assert.IsLessThan(0, draft.Result.State.Velocity.Z);
            Assert.AreEqual(state.Position.X, draft.Result.State.Position.X, 1e-10);
            var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
            var prepared = run.Coordinator.TryPrepareMovement(draft, candidates, []); Assert.IsNotNull(prepared);
            var outcome = run.World.Publication.Finalization.TryFinalize(prepared);
            Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
            CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp!.Value, (int)run.Tick);
            state = draft.Result.State;
            if (i < 7) await run.Begin();
        }
    }

    [TestMethod]
    public async Task SteepContactIsNotGroundAndOffAxisLandingRemainsNonPenetrating()
    {
        using (var steep = new Run(p => p.Z - 16 - 4 * p.X))
        {
            await steep.Publish(); using var frame = await steep.Open();
            var foot = 16 + 0.25 * (Math.Sqrt(17) - 1);
            var draft = steep.Coordinator.TryPlanMovement(new(P(0, 0, foot), P(1, 0, 0), default), 1, 0, out var status);
            Assert.IsNotNull(draft, $"Steep contact: {status}");
            Assert.IsFalse(draft.Result.Grounded);
            Assert.AreEqual(0, draft.Result.State.Position.X, 1e-10);
        }
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var visible = await run.Open();
        var falling = new PlanetWalkState(P(3, 0, 30), P(1, 0, 0), P(-120, 0, -1200));
        var result = run.Coordinator.TryPlanMovement(falling, 0, 0, out var fallStatus);
        Assert.IsNotNull(result, $"Off-axis landing: {fallStatus}");
        var position = result.Result.State.Position;
        var length = Math.Sqrt(position.X * position.X + position.Z * position.Z);
        var lowerCenter = position.Z + 0.25 * position.Z / length;
        Assert.IsGreaterThanOrEqualTo(16 - 1e-4, lowerCenter - 0.25);
    }

    [TestMethod]
    public async Task RejectedMovementEvidencePreservesDistinctAttemptTicks()
    {
        using var run = new Run(p => p.Z - 16); await run.Publish(); using var frame = await run.Open();
        var state = new PlanetWalkState(P(0, 0, 16), P(1, 0, 0), default);
        var attempts = new List<BarrierStamp>();
        for (var i = 0; i < 2; i++)
        {
            attempts.Add(run.World.Publication.Committed.Read().Stamp);
            var draft = run.Coordinator.TryPlanMovement(state, 1, 0, out _); Assert.IsNotNull(draft);
            var candidates = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
            Assert.IsNull(run.Coordinator.TryPrepareMovement(draft, candidates, default));
            var fallback = CoreRuntimeFixture.Prepare(run.World, candidates, []);
            var outcome = run.World.Publication.Finalization.TryFinalize(fallback);
            Assert.AreEqual(BarrierStatus.Unchanged, outcome.Status);
            CoreRuntimeFixture.PublishObserver(run.World, outcome.Stamp!.Value, (int)run.Tick);
            if (i == 0) await run.Begin();
        }
        var rejected = new List<VolumeStreamingEvent>();
        while (run.Coordinator.TryReadEvent(out var record))
            if (record.Kind == VolumeEventKind.MovementRejected) rejected.Add(record);
        Assert.HasCount(2, rejected);
        for (var i = 0; i < 2; i++)
        {
            Assert.IsNull(rejected[i].Stamp);
            Assert.AreEqual(attempts[i], rejected[i].Movement!.Value.AttemptStamp);
            Assert.AreEqual(state, rejected[i].Movement!.Value.Before);
        }
        Assert.AreNotEqual(attempts[0].Tick, attempts[1].Tick);
    }

    [TestMethod]
    public async Task CaveClimbPublishesOnlyBoundedClearSweeps()
    {
        var state = new PlanetWalkState(P(0, 0, 16.25), P(1, 0, 0), default);
        using var run = new Run(p => Math.Min(p.Z - 16, 18 - p.Z), state.Position, cave: true);
        await run.Publish();
        using var frame = await run.Open();

        Assert.IsNull(run.Coordinator.TryPlanCaveClimb(state, P(0, 0, 0.126), out var status));
        Assert.AreEqual(VolumeQueryStatus.Invalid, status);
        var blocked = run.Coordinator.TryPlanCaveClimb(state, P(0, 0, 0.1), out status);
        Assert.AreEqual(VolumeQueryStatus.Contact, status);
        Assert.IsNull(blocked);

        var delta = P(0.1, 0, 0);
        var climb = run.Coordinator.TryPlanCaveClimb(state, delta, out status);
        Assert.AreEqual(VolumeQueryStatus.Clear, status);
        Assert.IsNotNull(climb);
        Assert.AreEqual(state with { Position = P(0.1, 0, 16.25) }, climb.Result.State);
        var cut = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        var publication = run.Coordinator.TryPrepareMovement(climb, cut, []);
        Assert.IsNotNull(publication);
        Assert.AreEqual(BarrierStatus.Committed, run.World.Publication.Finalization.TryFinalize(publication).Status);
        while (run.Coordinator.TryReadEvent(out var entry))
            if (entry.Kind == VolumeEventKind.MovementCommit)
            {
                Assert.AreEqual(delta, entry.Movement!.Value.ClimbDisplacement);
                return;
            }
        Assert.Fail("Climb movement evidence was not recorded.");
    }

    [TestMethod]
    public async Task WaterMovementPublishesTheSpeedOfTheHost()
    {
        var state = new PlanetWalkState(P(0, 0, 16.4), P(1, 0, 0), default);
        using var run = new Run(p => Math.Min(p.Z - 16, 19 - p.Z), state.Position);
        await run.Publish();
        using var frame = await run.Open();

        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, 60.1, -60.1 })
        {
            Assert.IsNull(run.Coordinator.TryPlanMovementInWater(state, 0, 0, invalid, out var refused));
            Assert.AreEqual(VolumeQueryStatus.Invalid, refused);
        }
        // The roof stops the rise.
        var below = run.Coordinator.TryPlanMovementInWater(state, 0, 0, 60, out var status);
        Assert.AreEqual(VolumeQueryStatus.Clear, status);
        Assert.IsLessThan(17.35, below!.Result.State.Position.Z);
        Assert.AreEqual(0d, below.Result.State.Velocity.Z);

        var rise = run.Coordinator.TryPlanMovementInWater(state, 0, 0, 1.5, out status);
        Assert.AreEqual(VolumeQueryStatus.Clear, status);
        Assert.AreEqual(16.4 + 1.5 / 60, rise!.Result.State.Position.Z, 1e-9);
        var cut = await CoreRuntimeFixture.SealAsync(run.World, run.Tick, BarrierKind.CommitResults);
        var publication = run.Coordinator.TryPrepareMovement(rise, cut, []);
        Assert.IsNotNull(publication);
        Assert.AreEqual(BarrierStatus.Committed, run.World.Publication.Finalization.TryFinalize(publication).Status);
        while (run.Coordinator.TryReadEvent(out var entry))
            if (entry.Kind == VolumeEventKind.MovementCommit)
            {
                Assert.AreEqual(1.5, entry.Movement!.Value.VerticalSpeed);
                return;
            }
        Assert.Fail("Movement evidence was not recorded.");
    }

    /// <summary>The fleet's default projected contact with a reused leaf cache, from rolling speed to 20 m per tick.</summary>
    [TestMethod]
    public async Task FastSpheresNeverPassAThinWallWithProjectedContact()
    {
        const double Radius = .25, Wall = 3;
        using var run = new Run(p => Math.Abs(p.X - 4) - 1);
        await run.Publish(); using var frame = await run.Open();
        var random = new Random(18);
        int contacts = 0;
        foreach (double speed in new double[] { 3, 30, 300, 1200 })
            for (int shot = 0; shot < 60; shot++)
            {
                // Up to about 34 degrees off the wall's normal. The fastest shots end their first step behind the wall if nothing stops them.
                double Slant() => speed * Math.Tan((random.NextDouble() - .5) * 1.2);
                var start = P(random.NextDouble() * 2.5, (random.NextDouble() - .5) * 4, 20 + random.NextDouble());
                var data = (State: new LooseSphereState(start, System.Numerics.Quaternion.Identity, P(speed, Slant(), Slant()), default),
                    Output: default(LooseSphereStep), Cache: new VolumeCollisionCoherentCache[1]);
                for (int tick = 0; tick < 8; tick++)
                {
                    Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp, ref data,
                        static (scoped VolumePhysicsRead terrain, ref (LooseSphereState State, LooseSphereStep Output, VolumeCollisionCoherentCache[] Cache) body) =>
                            body.Output = LooseSpherePhysics.Step(terrain, body.State, new(Radius, .4, .2), null, null, coherentCache: body.Cache, projectedContact: true)));
                    Assert.IsLessThan(Wall - Radius, data.Output.State.Position.X, $"{speed} m/s, shot {shot}, tick {tick}");
                    if (data.Output.Status == VolumeQueryStatus.Contact) contacts++;
                    // Fast slanted shots can leave the published terrain. They stay where they are.
                    else if (data.Output.Status != VolumeQueryStatus.Clear)
                    {
                        Assert.AreEqual(VolumeQueryStatus.CoverageUnavailable, data.Output.Status);
                        Assert.AreEqual(data.State, data.Output.State);
                    }
                    data.State = data.Output.State;
                }
            }
        Assert.IsGreaterThan(120, contacts);
    }

    [TestMethod]
    public async Task LooseSphereReplayStopsAtThinWallWithoutAllocatingTickReads()
    {
        using var run = new Run(p => Math.Abs(p.X - 4) - 1);
        await run.Publish();
        var initial = new LooseSphereState(P(0, 0, 20), System.Numerics.Quaternion.Identity, P(1200, 0, 0), default);
        var state = initial;
        var first = new LooseSphereStep[4];
        var second = new LooseSphereStep[4];
        Assert.AreEqual(VolumePhysicsReadStatus.StaleTick, run.Coordinator.ReadPhysicsTick(
            run.World.Publication.Committed.Read().Stamp, ref state,
            static (scoped VolumePhysicsRead _, ref LooseSphereState _) => { }));
        using var frame = await run.Open();
        var scratch = (State: initial, Output: default(LooseSphereStep), Terrain: default(VolumePublicationInfo));
        VolumePhysicsReadAction<(LooseSphereState State, LooseSphereStep Output, VolumePublicationInfo Terrain)> step =
            static (scoped VolumePhysicsRead terrain, ref (LooseSphereState State, LooseSphereStep Output, VolumePublicationInfo Terrain) data) =>
            {
                data.Output = LooseSpherePhysics.Step(terrain, data.State, new(0.25, 0.4, 0.2));
                data.Terrain = terrain.Terrain;
            };
        var stamp = run.World.Publication.Committed.Read().Stamp;
        // Warm the closed generic and callback, then measure the whole synchronous read on each tick.
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(stamp, ref scratch, step));
        foreach (var output in new[] { first, second })
        {
            scratch.State = initial;
            for (var i = 0; i < output.Length; i++)
            {
                stamp = run.World.Publication.Committed.Read().Stamp;
                var start = GC.GetAllocatedBytesForCurrentThread();
                var status = run.Coordinator.ReadPhysicsTick(stamp, ref scratch, step);
                var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

                Assert.AreEqual(VolumePhysicsReadStatus.Completed, status);
                Assert.AreEqual(0L, allocated);
                Assert.IsTrue(run.Coordinator.IsCurrentPhysicsTerrain(stamp, scratch.Terrain));
                output[i] = scratch.Output;
                scratch.State = scratch.Output.State;
                var completed = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(run.World, run.Tick, BarrierKind.CommitResults);
                CoreRuntimeFixture.PublishObserver(run.World, completed, (int)run.Tick);
                Assert.IsFalse(run.Coordinator.IsCurrentPhysicsTerrain(stamp, scratch.Terrain));
                await run.Begin();
            }
        }

        CollectionAssert.AreEqual(first, second);
        Assert.AreEqual(VolumeQueryStatus.Contact, first[0].Status);
        Assert.AreEqual(2, first[0].Sweeps);
        Assert.IsGreaterThan(5, initial.Position.X + initial.Velocity.X * LooseSpherePhysics.StepSeconds);
        Assert.IsLessThan(2.75, first[0].State.Position.X);
        Assert.IsLessThan(0, first[0].State.Velocity.X);
        stamp = run.World.Publication.Committed.Read().Stamp;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(stamp, ref state,
            static (scoped VolumePhysicsRead terrain, ref LooseSphereState body) =>
            {
                var held = LooseSpherePhysics.Step(terrain, body, new(0.25, 0, 0), new(1, 1));
                Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, held.Status);
                Assert.AreEqual(body, held.State);
            }));
    }

    [TestMethod]
    [DataRow(0.4, true)]
    [DataRow(0.7, false)]
    public async Task LooseSphereOverlapRecoveryNeverEntersALowCeiling(double radius, bool recovers)
    {
        // The floor lies about one centimeter above z = 16 and the ceiling at z = 17.5.
        using var run = new Run(p => Math.Min((p.Z - 16) * 1000 - 5, 17500 - p.Z * 1000));
        await run.Publish();
        using var frame = await run.Open();
        var state = new LooseSphereState(P(0, 0, 16 + radius), System.Numerics.Quaternion.Identity, P(0.5, 0, 0), P(0, 1, 0), 7);
        var scratch = (State: state, Settings: new LooseSphereSettings(radius, 0.4, 0.2), Fast: default(LooseSphereStep), Exhaustive: default(LooseSphereStep));
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(
            run.World.Publication.Committed.Read().Stamp, ref scratch,
            static (scoped VolumePhysicsRead terrain, ref (LooseSphereState State, LooseSphereSettings Settings, LooseSphereStep Fast, LooseSphereStep Exhaustive) data) =>
            {
                data.Fast = LooseSpherePhysics.Step(terrain, data.State, data.Settings);
                data.Exhaustive = LooseSpherePhysics.Step(terrain, data.State, data.Settings, null, null, exhaustive: true);
            }));

        Assert.AreEqual(scratch.Exhaustive, scratch.Fast);
        Assert.AreEqual(2, scratch.Fast.Sweeps);
        if (!recovers)
        {
            Assert.AreEqual(new(state, VolumeQueryStatus.InitialOverlap, 2), scratch.Fast);
            return;
        }
        var recovered = scratch.Fast.State;
        Assert.AreEqual(VolumeQueryStatus.Contact, scratch.Fast.Status);
        Assert.AreEqual(16 + 5d / 505 + radius, recovered.Position.Z, 2e-4);
        Assert.AreEqual(state with { Position = recovered.Position, Velocity = recovered.Velocity, RestTicks = 0 }, recovered);
        Assert.AreEqual(0.5, recovered.Velocity.X, 1e-6);
        Assert.AreEqual(0, recovered.Velocity.Z, 1e-6);
    }

    [TestMethod]
    public async Task PhysicsReadReleasesReaderOnThrowAndRetainsGeometryDuringStop()
    {
        using var run = new Run(p => p.Z - 16);
        await run.Publish();
        using var frame = await run.Open();
        var stamp = run.World.Publication.Committed.Read().Stamp;
        var baseline = run.Coordinator.Statistics.Readers;
        var coordinator = run.Coordinator;
        Assert.ThrowsExactly<InvalidOperationException>(() => coordinator.ReadPhysicsTick(stamp, ref coordinator,
            static (scoped VolumePhysicsRead _, ref VolumeStreamingCoordinator _) => throw new InvalidOperationException()));
        Assert.AreEqual(baseline, coordinator.Statistics.Readers);

        var status = coordinator.ReadPhysicsTick(stamp, ref coordinator,
            static (scoped VolumePhysicsRead terrain, ref VolumeStreamingCoordinator owner) =>
            {
                owner.Stop();
                Assert.AreEqual(VolumeQueryStatus.Clear,
                    terrain.Sweep(new(P(0, 0, 20), P(0, 0, 20), 0.25), default, VolumeQueryLimits.Default).Status);
            });
        Assert.AreEqual(VolumePhysicsReadStatus.Stopped, status);
        Assert.AreEqual(baseline, coordinator.Statistics.Readers);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LooseSphereContactDampsRollingAndSpinUntilSleep(bool rolling)
    {
        using var run = new Run(p => p.Z - 16);
        await run.Publish();
        using var frame = await run.Open();
        var state = new LooseSphereState(P(0, 0, 16.25), System.Numerics.Quaternion.Identity,
            rolling ? P(0.1, 0, 0) : default, rolling ? P(0, 0.4, 0) : P(0, 0, 1));
        var result = default(LooseSphereStep);
        var scratch = (State: state, Output: result, Limits: VolumeQueryLimits.Default);
        VolumePhysicsReadAction<(LooseSphereState State, LooseSphereStep Output, VolumeQueryLimits Limits)> step =
            static (scoped VolumePhysicsRead terrain, ref (LooseSphereState State, LooseSphereStep Output, VolumeQueryLimits Limits) data) =>
                data.Output = LooseSpherePhysics.Step(terrain, data.State, new(0.25, 1, 0.2), data.Limits);

        for (var i = 0; i < 90 && !scratch.State.Sleeping; i++)
        {
            var stamp = run.World.Publication.Committed.Read().Stamp;
            Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(stamp, ref scratch, step));
            Assert.AreEqual(VolumeQueryStatus.Contact, scratch.Output.Status);
            if (i == 0)
            {
                Assert.IsFalse(scratch.Output.State.Sleeping);
                if (rolling)
                {
                    Assert.IsLessThan(state.Velocity.X, scratch.Output.State.Velocity.X);
                    Assert.IsLessThan(state.AngularVelocity.Y, scratch.Output.State.AngularVelocity.Y);
                }
                else
                    Assert.IsLessThan(state.AngularVelocity.Z, scratch.Output.State.AngularVelocity.Z);
            }
            scratch.State = scratch.Output.State;
            var completed = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(run.World, run.Tick, BarrierKind.CommitResults);
            CoreRuntimeFixture.PublishObserver(run.World, completed, (int)run.Tick);
            await run.Begin();
        }

        Assert.IsTrue(scratch.State.Sleeping);
        Assert.AreEqual(default, scratch.State.Velocity);
        Assert.AreEqual(default, scratch.State.AngularVelocity);
        scratch.Limits = new(1, 1);
        var asleepStamp = run.World.Publication.Committed.Read().Stamp;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(asleepStamp, ref scratch, step));
        Assert.AreEqual(VolumeQueryStatus.Clear, scratch.Output.Status);
        Assert.AreEqual(0, scratch.Output.Sweeps);
        Assert.AreEqual(scratch.State, scratch.Output.State);
    }

    [TestMethod]
    public async Task MixedLodCollisionDiagnosticBaseline()
    {
        using var run = new Run(p => p.Z - 32, P(0, 0, 32), forward: P(-1, 0, 0));
        await run.Publish(); using var frame = await run.Open();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        var body = new VolumeCapsule(P(32, 0, 36), P(32, 0, 36), .25);
        var samples = new double[64]; VolumeSweepResult result = default;
        for (int i = 0; i < 32; i++) result = lease.Sweep(body, P(0, 0, -8));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples.Length; i++)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            result = lease.Sweep(body, P(0, 0, -8));
            samples[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before; Array.Sort(samples);
        Console.WriteLine($"COLLISION sweep status={result.Status} fraction={result.Fraction:R} normal={result.Normal} transition={result.IsTransition} logical={result.TriangleTests} p50us={samples[32]:R} p95us={samples[60]:R} p99us={samples[63]:R} alloc={allocated} cpuBytes={run.Coordinator.Statistics.Used.CpuBytes}");
        Assert.AreEqual(VolumeQueryStatus.Contact, result.Status); Assert.IsTrue(result.IsTransition);
        var scratch = (Output: new VolumePhysicsTriangle[4096], Result: default(VolumePhysicsGeometryResult));
        VolumePhysicsReadAction<(VolumePhysicsTriangle[] Output, VolumePhysicsGeometryResult Result)> copy =
            static (scoped VolumePhysicsRead read, ref (VolumePhysicsTriangle[] Output, VolumePhysicsGeometryResult Result) state) =>
                state.Result = read.CopyTriangles(P(-2, -2, 31), P(2, 2, 33), state.Output);
        var stamp = run.World.Publication.Committed.Read().Stamp;
        for (int i = 0; i < 32; i++) run.Coordinator.ReadPhysicsTick(stamp, ref scratch, copy);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples.Length; i++)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            run.Coordinator.ReadPhysicsTick(stamp, ref scratch, copy);
            samples[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - before; Array.Sort(samples);
        Console.WriteLine($"COLLISION copy status={scratch.Result.Status} count={scratch.Result.Count} logical={scratch.Result.ScannedTriangles} p50us={samples[32]:R} p95us={samples[60]:R} p99us={samples[63]:R} alloc={allocated}");
    }

    [TestMethod]
    public async Task OrderedCollisionAccelerationExactlyMatchesExhaustiveAcrossLodEditAndBudgets()
    {
        using var run = new Run(p => p.Z - 32, P(0,0,32), forward: P(-1,0,0));
        await run.Publish(); using var frame = await run.Open();
        for (int revision = 0; revision < 2; revision++)
        {
            int unused = 0;
            Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp,
                ref unused, static (scoped VolumePhysicsRead read, ref int _) =>
                {
                    var regions = new VolumePhysicsMeshRegion[64];
                    var metadata = read.CopyMeshRegions(regions);
                    Assert.AreEqual(VolumeQueryStatus.Clear, metadata.Status); Assert.AreEqual(8, metadata.Count);
                    Assert.AreEqual(VolumeQueryStatus.BudgetExceeded, read.CopyMeshRegions([]).Status);
                    var output = new VolumePhysicsTriangle[4096]; var oracle = new VolumePhysicsTriangle[4096];
                    foreach (int budget in (ReadOnlySpan<int>)[1,31,32,33,1024,14719,14720,14721,44159,44160,2000000])
                    foreach (double x in (ReadOnlySpan<double>)[-32d,0d,31.9999,32d,32.0001])
                    foreach (double radius in (ReadOnlySpan<double>)[.1,.25,1d])
                    {
                        var body = new VolumeCapsule(P(x,0,36),P(x,0,36),radius);
                        var limits = new VolumeQueryLimits(budget,64);
                        foreach(var displacement in (ReadOnlySpan<PlanetVector>)[P(0,0,-8),P(0,0,0),P(0,0,8),P(.5,.2,-8)])
                        {
                            var actual = read.Sweep(body,displacement,limits);
                            Assert.AreEqual(read.SweepExhaustive(body,displacement,limits), actual, $"x={x} r={radius} budget={budget} displacement={displacement}");
                            var embedded=body with { A=P(x,0,31),B=P(x,0,31) };
                            Assert.AreEqual(read.SweepExhaustive(embedded,displacement,limits),read.Sweep(embedded,displacement,limits));
                        }
                        var low=P(x-1,-1,31); var high=P(x+1,1,33);
                        if (budget<=131072)
                        {
                            var copy=read.CopyTriangles(low,high,output,budget);
                            var exhaustive=read.CopyTrianglesCore(low,high,oracle,budget,true);
                            Assert.AreEqual(exhaustive,copy);
                            CollectionAssert.AreEqual(oracle[..exhaustive.Count],output[..copy.Count]);
                        }
                    }
                }));
            if(revision==0)
            {
                run.Coordinator.ChangeView(run.Coordinator.View.Frame,1);
                Assert.IsTrue(run.Coordinator.ConfirmMask(run.Coordinator.View));
                await run.Publish(new Source(p=>4*(p.Z-32)-1),1,2);
                using var updated=await run.Open();
            }
        }
    }

    [TestMethod]
    public async Task ZeroSpeedPruningRetainsExactContactOverlapAndBudgetSemantics()
    {
        using var run = new Run(p => p.Z - 32,P(0,0,32),forward:P(-1,0,0));
        await run.Publish(); using var frame = await run.Open();
        int unused = 0;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed,run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp,
            ref unused,static (scoped VolumePhysicsRead read,ref int _) =>
            {
                foreach(double x in (ReadOnlySpan<double>)[0,31.9999,32,32.0001])
                foreach(double radius in (ReadOnlySpan<double>)[.25,1])
                foreach(double gap in (ReadOnlySpan<double>)[-.00010001,-.0000999,0,.0000999,.0001,.00010001,.0002,2])
                foreach(int budget in (ReadOnlySpan<int>)[1,31,32,33,1024,14719,14720,14721,2000000])
                foreach(var displacement in (ReadOnlySpan<PlanetVector>)[default,P(.0001,0,0)])
                {
                    var p = P(x,0,32 + radius + gap);
                    var capsule = new VolumeCapsule(p,p,radius);
                    var limits = new VolumeQueryLimits(budget,64);
                    Assert.AreEqual(read.SweepExhaustive(capsule,displacement,limits),read.Sweep(capsule,displacement,limits),
                        $"x={x} r={radius} gap={gap} budget={budget} displacement={displacement}");
                }
            }));
    }

    [TestMethod]
    public async Task RemainingReachPruningMatchesExactAdvanceAndChangingEndpointCapsules()
    {
        using var run = new Run(p => p.Z - 32,P(0,0,32),forward:P(-1,0,0));
        await run.Publish(); using var frame = await run.Open();
        int unused = 0;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed,run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp,
            ref unused,static (scoped VolumePhysicsRead read,ref int _) =>
            {
                foreach(double x in (ReadOnlySpan<double>)[0,32])
                foreach(double travel in (ReadOnlySpan<double>)[.000001,.0001,.01,1,8])
                foreach(double boundary in (ReadOnlySpan<double>)[-.0000002,-.00000001,0,.00000001,.0000002])
                foreach(int iterations in (ReadOnlySpan<int>)[1,2,64])
                foreach(int budget in (ReadOnlySpan<int>)[31,32,33,14720,2000000])
                {
                    var a = P(x,0,32.2501 + travel + boundary);
                    var b = P(x,.5,a.Z);
                    var capsule = new VolumeCapsule(a,b,.25);
                    var limits = new VolumeQueryLimits(budget,iterations);
                    var d = P(0,0,-travel);
                    Assert.AreEqual(read.SweepExhaustive(capsule,d,limits),read.Sweep(capsule,d,limits),
                        $"x={x} travel={travel} boundary={boundary} budget={budget} iterations={iterations}");
                    var endA = P(a.X+.0001,a.Y-.0001,a.Z-travel);
                    var endB = P(b.X-.0001,b.Y+.0001,b.Z-travel);
                    Assert.AreEqual(read.SweepEndpointOracle(capsule,endA,endB,limits,true),
                        read.SweepEndpointOracle(capsule,endA,endB,limits,false),"Changing endpoint capsule");
                }
            }));
    }

    [TestMethod]
    public async Task EqualInitialEndpointsReuseSolidProbeWhileUnequalCapsulesRetainMidpointOverlap()
    {
        using var run = new Run(p => (p.Z-16)*(p.Z-16)-4,P(0,0,16));
        await run.Publish(); using var frame = await run.Open();
        int unused = 0;
        Assert.AreEqual(VolumePhysicsReadStatus.Completed,run.Coordinator.ReadPhysicsTick(run.World.Publication.Committed.Read().Stamp,
            ref unused,static (scoped VolumePhysicsRead read,ref int _) =>
            {
                foreach(double x in (ReadOnlySpan<double>)[-31.9999,0,31.9999,32,32.0001])
                foreach(double z in (ReadOnlySpan<double>)[12,14,16,18,20])
                foreach(double delta in (ReadOnlySpan<double>)[0,.0001])
                foreach(int budget in (ReadOnlySpan<int>)[1,33,2000000])
                {
                    var a = P(x,0,z); var b = P(x+delta,0,z);
                    var capsule = new VolumeCapsule(a,b,.25);
                    var limits = new VolumeQueryLimits(budget,64);
                    foreach(var movement in (ReadOnlySpan<PlanetVector>)[default,P(0,0,-8),P(.0001,0,.001)])
                        Assert.AreEqual(read.SweepExhaustive(capsule,movement,limits),read.Sweep(capsule,movement,limits));
                }
                var top = P(0,0,20); var bottom = P(0,0,12);
                var spanning = new VolumeCapsule(top,bottom,.25);
                // Both endpoints are void, but their midpoint is in the solid slab.
                Assert.AreEqual(VolumeQueryStatus.InitialOverlap,read.Sweep(spanning,default,VolumeQueryLimits.Default).Status);
                Assert.AreEqual(read.SweepExhaustive(spanning,default,VolumeQueryLimits.Default),read.Sweep(spanning,default,VolumeQueryLimits.Default));
            }));
    }

    // The surface is the plane x + y + z = 10. Density falls far faster below it than it rises above it.
    private static long UnevenPlane(LatticeCoordinate p)
    {
        var distance = (long)(p.X + p.Y + p.Z - 10);
        return distance < 0 ? distance * 20 : distance;
    }

    [TestMethod]
    public async Task MeshDecidesWhereUnevenDensityBulgesPastTheSurface()
    {
        using var run = new Run(UnevenPlane); await run.Publish(); using var frame = await run.Open();
        var counts = (Bulging: 0, Solid: 0);
        Assert.AreEqual(VolumePhysicsReadStatus.Completed, run.Coordinator.ReadPhysicsTick(
            run.World.Publication.Committed.Read().Stamp, ref counts,
            static (scoped VolumePhysicsRead read, ref (int Bulging, int Solid) counts) =>
            {
                const double radius = 0.25;
                var normal = 1 / Math.Sqrt(3);
                var random = new Random(329);
                for (var sample = 0; sample < 400; sample++)
                {
                    // Lowest axis point at a signed height over the plane, the axis along its normal.
                    var x = random.NextDouble() * 8 - 2; var y = random.NextDouble() * 8 - 2;
                    var height = random.NextDouble() * 1.2 - 0.6;
                    var z = 10 - x - y;
                    PlanetVector At(double distance) => P(x + distance * normal, y + distance * normal, z + distance * normal);
                    if (Math.Abs(height) < 0.001 || Math.Abs(height - radius) < 0.001) continue;
                    var body = new VolumeCapsule(At(height), At(height + 1.2), radius);
                    var rest = read.Sweep(body, default, VolumeQueryLimits.Default);
                    Assert.AreEqual(read.SweepExhaustive(body, default, VolumeQueryLimits.Default), rest);
                    var exact = read.SweepImpactDiagnostic(body, default, VolumeQueryLimits.Default, 0, out _);
                    if (height < radius)
                    {
                        Assert.AreEqual(VolumeQueryStatus.InitialOverlap, rest.Status, $"Height {height}");
                        Assert.AreEqual(VolumeQueryStatus.InitialOverlap, exact.Status, $"Height {height}");
                        counts.Solid++;
                        continue;
                    }
                    Assert.AreEqual(VolumeQueryStatus.Clear, rest.Status, $"Height {height}");
                    Assert.AreEqual(VolumeQueryStatus.Clear, exact.Status, $"Height {height}");
                    if (Trilinear(body.A, UnevenPlane) >= 0) continue;
                    counts.Bulging++;
                    // The body can leave, and it still lands on the mesh.
                    Assert.AreEqual(VolumeQueryStatus.Clear, read.Sweep(body, P(1, 1, 1), VolumeQueryLimits.Default).Status);
                    var down = read.Sweep(body, P(-normal, -normal, -normal), VolumeQueryLimits.Default);
                    Assert.AreEqual(VolumeQueryStatus.Contact, down.Status);
                    Assert.AreEqual(height - radius, down.Fraction, 2e-3);
                    // Without the budget for the proof the start stays rejected, within the limit.
                    var starved = read.Sweep(body, default, new(1, 64));
                    Assert.AreEqual(VolumeQueryStatus.InitialOverlap, starved.Status);
                    Assert.AreEqual(1, starved.TriangleTests);
                }
            }));
        Assert.IsGreaterThan(10, counts.Bulging);
        Assert.IsGreaterThan(100, counts.Solid);
    }

    [TestMethod]
    public async Task CoarseMeshCornersDecideInCoarseTerrain()
    {
        var vertex = VolumeStreamingSelection.Select(Descriptor, default, P(1, 0, 0)).Requests.ToArray()
            .First(request => request.Stride == 2).Brick.Vertex(8, 8, 8);
        var corner = P((double)vertex.X, (double)vertex.Y, (double)vertex.Z);

        // One open vertex that the coarse mesh does not know, in otherwise solid ground.
        var pocket = new LatticeCoordinate(vertex.X + 1, vertex.Y + 1, vertex.Z + 1);
        using (var solid = new Run(p => p == pocket ? 50 : -100))
        {
            await solid.Publish(); using var lease = solid.Coordinator.TryRead(); Assert.IsNotNull(lease);
            var inside = P(corner.X + 1.45, corner.Y + 1.45, corner.Z + 1.45);
            Assert.AreEqual(VolumeQueryStatus.InitialOverlap, lease.Sweep(new VolumeCapsule(inside, inside, 0.1), default).Status);
        }

        // The uneven plane again, now through a coarse cell: its bulge is open ground there too.
        var level = vertex.X + vertex.Y + vertex.Z;
        using var uneven = new Run(p =>
        {
            var distance = (long)(p.X + p.Y + p.Z - level);
            return distance < 0 ? distance * 20 : distance;
        });
        await uneven.Publish(); using var open = uneven.Coordinator.TryRead(); Assert.IsNotNull(open);
        foreach (var (height, expected) in new[] { (-0.3, VolumeQueryStatus.InitialOverlap), (0.3, VolumeQueryStatus.Clear) })
        {
            // Below and above the plane, both rejected by trilinear density.
            var offset = height / Math.Sqrt(3);
            var point = P(corner.X + 0.4 + offset, corner.Y + 0.4 + offset, corner.Z - 0.8 + offset);
            Assert.AreEqual(expected, open.Sweep(new VolumeCapsule(point, point, 0.25), default).Status, $"Height {height}");
        }
    }

    [TestMethod]
    public async Task SharedFacesOfCoarseBricksNeverOpenSolidGround()
    {
        var requests = VolumeStreamingSelection.Select(Descriptor, default, P(1, 0, 0)).Requests.ToArray();
        var fine = requests.First(request => request.Stride == 1 && requests.Any(other => other.Stride == 2 &&
            other.Brick == request.Brick with { X = request.Brick.X + 1 })).Brick;
        var face = fine.Vertex(32, 16, 16);

        // A tunnel through the shared face. Its densities differ widely between neighboring vertices.
        long Tunnel(LatticeCoordinate p)
        {
            var (x, y, z) = ((long)(p.X - face.X), (long)(p.Y - face.Y), (long)(p.Z - face.Z));
            var shape = 1.5 + Math.Sin(x * 0.35) * 0.4 - (y * y + z * z) / 100.0;
            var magnitude = Math.Abs(shape) * 1000 * (1 + ((x * 73856093 ^ y * 19349663 ^ z * 83492791) & 0xFFFF) / 65536.0);
            return shape >= 0 ? (long)magnitude + 1 : -(long)(magnitude * 60) - 1;
        }

        using var run = new Run(Tunnel); await run.Publish();
        using var lease = run.Coordinator.TryRead(); Assert.IsNotNull(lease);
        var random = new Random(329);
        var buried = 0;
        var hits = new VolumeRayHit[16];
        for (var sample = 0; sample < 60_000; sample++)
        {
            // A point in the fine cells beside the shared face.
            var point = P((double)face.X - random.NextDouble(), (double)face.Y + random.NextDouble() * 28 - 14,
                (double)face.Z + random.NextDouble() * 28 - 14);
            if (Trilinear(point, Tunnel) >= 0) continue;
            // Mesh normals point into the open, so a buried point sees the first surface from behind.
            var toAxis = P(point.X, (double)face.Y, (double)face.Z);
            var ray = lease.Raycast(point, toAxis, hits);
            if (ray.Status != VolumeQueryStatus.Contact) continue;
            var facing = hits[0].Normal.Y * (toAxis.Y - point.Y) + hits[0].Normal.Z * (toAxis.Z - point.Z);
            if (facing < 0.05 || hits[0].Distance < 0.02) continue;
            buried++;
            Assert.AreEqual(VolumeQueryStatus.InitialOverlap,
                lease.Sweep(new VolumeCapsule(point, point, 0.01), default).Status, $"Inside the mesh at {point}");
        }
        Assert.IsGreaterThan(10_000, buried);
    }

    private static double Trilinear(PlanetVector p, Func<LatticeCoordinate, long> density)
    {
        var (x, y, z) = (Math.Floor(p.X), Math.Floor(p.Y), Math.Floor(p.Z));
        var value = 0d;
        for (var corner = 0; corner < 8; corner++)
        {
            var (i, j, k) = (corner & 1, corner >> 1 & 1, corner >> 2);
            value += density(new((long)x + i, (long)y + j, (long)z + k)) * (i == 0 ? 1 - p.X + x : p.X - x) *
                (j == 0 ? 1 - p.Y + y : p.Y - y) * (k == 0 ? 1 - p.Z + z : p.Z - z);
        }
        return value;
    }

    private sealed class Source(Func<LatticeCoordinate, long> density, PlanetDescriptor? descriptor = null) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => descriptor ?? VolumeCollisionTests.Descriptor;
        public long SampleDensity(LatticeCoordinate p) => density(p);
        public ushort SampleMaterial(LatticeCoordinate p) => 1;
    }
    private sealed class Clock : CoreRuntimeFixture.TestClock { }
    private sealed class Run : IDisposable
    {
        public CoreRuntimeFixture Fixture { get; } = new(new Clock());
        public WorldSafetyPorts World { get; }
        public VolumeStreamingCoordinator Coordinator { get; }
        public ulong Tick { get; private set; }
        private readonly Source _source;
        private readonly VolumeStreamingSelection _selection;
        private readonly VolumeResources _unit;
        private readonly long _meshBytes;
        private ulong _generation;
        private ulong _frame;
        public VolumeStreamingSelection Selection => _selection;
        public VolumeResources Unit => _unit;
        public Run(Func<LatticeCoordinate, long> density, PlanetVector center = default, int journal = 1024, PlanetVector? forward = null, bool cave = false, long meshBytes = 10_000_000)
        {
            _meshBytes = meshBytes;
            World = Fixture.OpenWorld(); _source = new Source(density, cave ? CaveDescriptor : Descriptor);
            var heading = forward ?? P(1, 0, 0);
            _selection = cave
                ? VolumeStreamingSelection.SelectCave(_source.Descriptor, center, heading, new(center, center, 0.5), default)
                : VolumeStreamingSelection.Select(_source.Descriptor, center, heading);
            _unit = new(VolumeStreamingCoordinator.RequiredCpuBytes(_selection, meshBytes), 100, 20, 100, 1, 1, 1, 64, 1);
            var baseline = _unit.Retained + _unit.Retained; baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 16 };
            var limits = new VolumeStreamingLimits(baseline + _unit + _unit + _unit + _unit, baseline, _unit, _unit, _unit, _unit, 16, 16, journal);
            Coordinator = new(World, _source.Descriptor, limits);
            Assert.IsTrue(Coordinator.ConfirmMask(Coordinator.View));
        }
        public async Task Publish(Source? source = null, ulong sourceRevision = 0, ulong targetRevision = 1)
        {
            if (Tick != 0 && World.Publication.Committed.Read().Stamp.Kind == BarrierKind.BeginTick)
            {
                var completed = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, Tick, BarrierKind.CommitResults);
                CoreRuntimeFixture.PublishObserver(World, completed, (int)Tick);
            }
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, _selection, sourceRevision, targetRevision, _meshBytes, _unit, source ?? _source, out var work));
            Assert.IsNotNull(work);
            using (work)
            {
                Assert.IsTrue(work.Execute()); _generation = work.Generation;
                await Begin();
                var candidates = await CoreRuntimeFixture.SealAsync(World, Tick, BarrierKind.CommitResults);
                var prepared = Coordinator.TryPreparePublication(work.Generation, candidates, []); Assert.IsNotNull(prepared);
                var outcome = World.Publication.Finalization.TryFinalize(prepared); Assert.AreEqual(BarrierStatus.Committed, outcome.Status);
                CoreRuntimeFixture.PublishObserver(World, outcome.Stamp!.Value, (int)Tick);
            }
        }
        public VolumeStreamingWork StageRelocation(PlanetVector center, ulong revision)
        {
            var selection = VolumeStreamingSelection.Select(_source.Descriptor, center, P(1, 0, 0));
            Assert.AreEqual(VolumeAdmission.Accepted, Coordinator.TryStage(VolumeWorkClass.Movement, selection,
                revision, revision, _meshBytes, _unit, _source, out var work));
            Assert.IsNotNull(work);
            return work;
        }

        public async Task Begin() => await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(World, ++Tick, BarrierKind.BeginTick);
        public async Task<VolumeFrameRegistration> Open()
        {
            var frame = Coordinator.TryRegisterFrame(_generation, Coordinator.View, ++_frame); Assert.IsNotNull(frame);
            Assert.IsTrue(Coordinator.AcknowledgeFrame(frame)); await Begin();
            Assert.IsTrue(Coordinator.BeginTick(World.Publication.Committed.Read().Stamp)); return frame;
        }
        public void Dispose() { Coordinator.Stop(); Fixture.Dispose(); }
    }
}

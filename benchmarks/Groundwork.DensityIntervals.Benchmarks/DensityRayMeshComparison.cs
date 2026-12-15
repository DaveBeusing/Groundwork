using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;
using static DensityRayOracle;

// Normal public publication/query APIs only. No test-fixture linkage or collision replacement.
internal static class DensityRayMeshComparison
{
    private const long MeshBudget = 10_000_000;
    private const string KnownRepresentationRejection = "The field cannot produce outward triangles at this resolution.";
    private static readonly string[] Fixtures = ["plane", "cavity", "overhang", "edited-cavity"];
    private static readonly (Point A, Point B)[] Rays =
    [
        (new(8,8,31.5),new(8,8,.5)), (new(24,24,31.5),new(24,24,.5)),
        (new(15.5,8,31.5),new(15.5,8,.5)), (new(16.5,8,31.5),new(16.5,8,.5)),
        (new(.5,.5,.5),new(31.5,31.5,31.5)), (new(31.5,31.5,31.5),new(.5,.5,.5)),
        (new(.5,16,16),new(31.5,16,16)), (new(16,16,16),new(31.5,16,16))
    ];
    internal static int Run()
    {
        var clock = Stopwatch.StartNew(); string? oldIdentity = null; var rejectedRepresentations = 0;
        Console.WriteLine(JsonSerializer.Serialize(new { Schema = "portable-ray-mesh-v2", Scope = "Correctness/diagnostic CPU only; not fastest mesh/GPU/render qualification",
            Stopwatch.Frequency, Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            Source = typeof(DensityRayMeshComparison).Assembly.GetName().Version?.ToString(),
            Fixtures, Rays = Rays.Length,
            WindowBricks = 64, OracleBricks = 1, TriangleBudget = 2_000_000, MeshBudget,
            RayUnits = "Local cell units = metres because CellSizeMeters=1; common brick key0,0,0",
            EditSemantics = "Immutable fixture-specific carved replacement, not VolumeEditOverlay or gameplay edit propagation",
            Quality = "Oracle reported-point material/gradient versus collision vertex-A material/face normal and representative textured-majority prediction/raw published interpolated normal; not raster/packed/normal-map/shading equivalence" }));
        VerifyAppearancePrediction();
        VerifyStoreFailureCleanup();
        VerifyFailurePreservation();
        foreach (var name in Fixtures)
        {
            if (clock.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("Portable comparison admission stopped after three minutes.");
            var source = new Source(name); var allocated = GC.GetAllocatedBytesForCurrentThread(); var begin = Stopwatch.GetTimestamp();
            var host = CreateHost(source); var published = Stopwatch.GetTimestamp();
            if (host is null)
            {
                rejectedRepresentations++;
                oldIdentity = TraceRejectedRepresentation(source, oldIdentity);
                continue;
            }
            Exception? hostFailure = null;
            try
            {
            var store = new PlanetBrickStore(source, PlanetBrickStore.BrickPayloadBytes, 1);
            var key = new LatticeBrick(0, 0, 0);
            WithStore(store, key, brick =>
            {
            using (var terrain = host.Terrain.TryRead() ?? throw new InvalidOperationException("Missing public terrain lease."))
            {
                var identity = source.Descriptor.ParameterSha256 + ":0,0,0";
                var token = new Key(identity, terrain.Info.View.RendererEpoch, terrain.Info.TerrainRevision);
                var snapshot = new Snapshot(token, brick); var ready = Stopwatch.GetTimestamp();
                if (oldIdentity is not null)
                    Check(Trace(snapshot, token with { Identity = oldIdentity }, Rays[0].A, Rays[0].B).Status == Status.Stale, "old fixture identity rejected");
                Check(Trace(snapshot, token with { Revision = token.Revision + 1 }, Rays[0].A, Rays[0].B).Status == Status.Stale, "new revision must invalidate old proof");
                oldIdentity = identity;
                var hits = new VolumeRayHit[8]; var triangleRefs = new VolumeRayTriangleRef[8];
                for (var ray = 0; ray < Rays.Length; ray++)
                {
                    var a = Rays[ray].A; var b = Rays[ray].B;
                    var oracleBegin = Stopwatch.GetTimestamp(); var oracle = Trace(snapshot, token, a, b); var oracleEnd = Stopwatch.GetTimestamp();
                    var meshBegin = Stopwatch.GetTimestamp();
                    var mesh = terrain.RaycastWithTriangleRefs(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z), hits, triangleRefs, new VolumeQueryLimits(2_000_000, 128));
                    var meshEnd = Stopwatch.GetTimestamp();
                    Check(mesh.Status is not (VolumeQueryStatus.Invalid or VolumeQueryStatus.CoverageUnavailable or VolumeQueryStatus.BudgetExceeded), "public mesh query coverage/budget");
                    Check(mesh.Terrain == terrain.Info, "triangle references require the same retained publication");
                    RepresentativeAppearance? appearance = null;
                    if (mesh.Count > 0)
                    {
                        var reference = triangleRefs[0];
                        var selectedMesh = terrain.Meshes[reference.MeshIndex];
                        var triangle = selectedMesh.Triangles[reference.TriangleIndex]; // Direct indexing; no second search.
                        appearance = PredictAppearance(triangle, selectedMesh.Origin, selectedMesh.Descriptor.CellSizeMeters, hits[0].Position);
                    }
                    var both = oracle.Status == Status.Hit && mesh.Count > 0;
                    double? publishedNormalDot = both && appearance?.InterpolatedPublishedNormal is { } n
                        ? oracle.Normal.X * n.X + oracle.Normal.Y * n.Y + oracle.Normal.Z * n.Z : null;
                    double? distanceError = both ? Math.Abs(oracle.Distance - hits[0].Distance) : null;
                    double? normalDot = both ? oracle.Normal.X * hits[0].Normal.X + oracle.Normal.Y * hits[0].Normal.Y + oracle.Normal.Z * hits[0].Normal.Z : null;
                    if (name == "plane" && ray < 4)
                        Check(both && distanceError <= 2d / 65536 && normalDot > .999, "plane must agree within existing mesher quantization, with matching outward normal");
                    Console.WriteLine(JsonSerializer.Serialize(new { Fixture = name, Ray = ray, a, b, Snapshot = token, Publication = terrain.Info,
                        Oracle = oracle, OracleStatus = oracle.Status.ToString(), MeshStatus = mesh.Status.ToString(), MeshCount = mesh.Count, mesh.TriangleTests,
                        MeshHit = mesh.Count > 0 ? (VolumeRayHit?)hits[0] : null, DistanceError = distanceError, NormalDot = normalDot,
                        CollisionMaterialEqual = both ? (bool?)(oracle.Material == hits[0].Material) : null,
                        RepresentativeTriangle = mesh.Count > 0 ? (VolumeRayTriangleRef?)triangleRefs[0] : null,
                        RepresentativeAppearance = appearance, PublishedInterpolatedNormalDot = publishedNormalDot,
                        RepresentativeTexturedMajorityMaterialEqual = both ? (bool?)(oracle.Material == appearance!.TexturedMajorityMaterialPrediction) : null,
                        OracleTicks = oracleEnd - oracleBegin, MeshTicks = meshEnd - meshBegin,
                        Disposition = "NO-GO for adoption: representation differences and correctness/CPU costs only" }));
                }
                var statistics = host.Terrain.Statistics;
                Console.WriteLine(JsonSerializer.Serialize(new { Fixture = name, PublicWindowWidth = host.Width, PublicWindowBricks = host.Bricks,
                    PublicMeshCount = host.Meshes, PublicResources = new { Used = ResourceCounters(statistics.Used), Peak = ResourceCounters(statistics.Peak),
                        statistics.Generations, statistics.Readers, statistics.MovementHeld, statistics.Stopped }, Unit = ResourceCounters(host.Unit), OracleChargedBytes = store.ChargedPayloadBytes,
                    DerivedMetadataPayloadBytes = snapshot.Bounds.Nodes.Length * 16, PublishedBuildTicks = published - begin,
                    OracleSetupTicks = ready - published, AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated,
                    Stopwatch.Frequency, Scope = "Observed allocations are not physical peak; setup covers full public window separately from one-brick oracle" }));
            }
            });
            }
            catch (Exception failure) { hostFailure = failure; throw; }
            finally { CleanupPreserving(hostFailure, host.Dispose, "HostComparisonCleanup"); }
        }
        Console.WriteLine($"PASSED: bounded oracle/representation-disposition proof; rejected mesh fixtures={rejectedRepresentations}; equivalent mesh comparison={(rejectedRepresentations == 0 ? "completed for declared fixtures" : "INCOMPLETE")}; adoption NO-GO.");
        return 0;
    }
    private static Host? CreateHost(Source source)
    {
        try { return new Host(source); }
        catch (InvalidOperationException failure) when (source.Name == "edited-cavity" &&
            failure.Message == KnownRepresentationRejection && failure.Data.Count == 0)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Fixture = source.Name, MeshRepresentationRejected = true,
                NotCompared = true, Failure = failure.Message, Disposition = "NO-GO: existing mesh representation rejected; oracle-only evidence follows" }));
            return null;
        }
    }
    private static string TraceRejectedRepresentation(Source source, string? oldIdentity)
    {
        var store = new PlanetBrickStore(source, PlanetBrickStore.BrickPayloadBytes, 1);
        var identity = source.Descriptor.ParameterSha256 + ":0,0,0";
        WithStore(store, new(0, 0, 0), brick =>
        {
            var key = new Key(identity, 1, 2); // Local immutable edited fixture token; no mesh publication exists.
            var snapshot = new Snapshot(key, brick);
            if (oldIdentity is not null) Check(Trace(snapshot, key with { Identity = oldIdentity }, Rays[0].A, Rays[0].B).Status == Status.Stale, "rejected-mesh fixture old identity");
            Check(Trace(snapshot, key with { Revision = 1 }, Rays[0].A, Rays[0].B).Status == Status.Stale, "rejected-mesh fixture old revision");
            for (var ray = 0; ray < Rays.Length; ray++)
            {
                var begin = Stopwatch.GetTimestamp(); var result = Trace(snapshot, key, Rays[ray].A, Rays[ray].B); var ended = Stopwatch.GetTimestamp();
                Console.WriteLine(JsonSerializer.Serialize(new { Fixture = source.Name, Ray = ray, Snapshot = key, Oracle = result,
                    OracleStatus = result.Status.ToString(), OracleTicks = ended - begin, MeshRepresentationRejected = true, NotCompared = true,
                    Failure = KnownRepresentationRejection, CanonicalChargedBytes = store.ChargedPayloadBytes,
                    DerivedMetadataPayloadBytes = snapshot.Bounds.Nodes.Length * 16, Disposition = "NO-GO: oracle-only, no equivalent mesh/GPU result" }));
            }
        });
        return identity;
    }
    private sealed record RepresentativeAppearance(ushort TexturedMajorityMaterialPrediction,
        Point? InterpolatedPublishedNormal, double? PlaneResidualCellUnits, double? SimplexResidual,
        string NormalDisposition);

    private static RepresentativeAppearance PredictAppearance(VolumeTriangle triangle, LatticeCoordinate origin,
        double cellSize, PlanetVector hit)
    {
        var ma = triangle.A.Material; var mb = triangle.B.Material; var mc = triangle.C.Material;
        var material = ma == mb || ma == mc ? ma : mb == mc ? mb : Math.Min(ma, Math.Min(mb, mc));
        static Point Sub(Point a, Point b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        static double Length(Point p) => Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
        static Point From(System.Numerics.Vector3 p) => new(p.X, p.Y, p.Z);
        var a = From(triangle.A.Position); var b = From(triangle.B.Position); var c = From(triangle.C.Position);
        var p = new Point(hit.X / cellSize - origin.X, hit.Y / cellSize - origin.Y, hit.Z / cellSize - origin.Z);
        var e = Sub(b, a); var f = Sub(c, a); var q = Sub(p, a);
        var face = new Point(e.Y * f.Z - e.Z * f.Y, e.Z * f.X - e.X * f.Z, e.X * f.Y - e.Y * f.X);
        var axis = Math.Abs(face.X) >= Math.Abs(face.Y) && Math.Abs(face.X) >= Math.Abs(face.Z) ? 0
            : Math.Abs(face.Y) >= Math.Abs(face.Z) ? 1 : 2;
        // Largest-area projection avoids dividing by a near-edge-on projected triangle.
        static (double U, double V) Project(Point v, int axis) => axis switch { 0 => (v.Y, v.Z), 1 => (v.X, v.Z), _ => (v.X, v.Y) };
        static double Cross((double U, double V) a, (double U, double V) b) => a.U * b.V - a.V * b.U;
        var ep = Project(e, axis); var fp = Project(f, axis); var qp = Project(q, axis);
        var determinant = Cross(ep, fp);
        if (!double.IsFinite(determinant) || determinant == 0)
            return new(material, null, null, null, "Unresolved: degenerate/nonfinite projection");
        var v = Cross(qp, fp) / determinant; var w = Cross(ep, qp) / determinant; var u = 1 - v - w;
        var reconstructed = new Point(a.X + v * e.X + w * f.X, a.Y + v * e.Y + w * f.Y, a.Z + v * e.Z + w * f.Z);
        var residual = Length(Sub(p, reconstructed));
        var simplex = Math.Max(0, Math.Max(-u, Math.Max(-v, -w)));
        if (!double.IsFinite(residual) || !double.IsFinite(simplex))
            return new(material, null, null, null, "Unresolved: nonfinite barycentrics/residual");
        if (residual > 1e-8 * Math.Max(1, Math.Max(Length(e), Length(f))) || simplex > 1e-8)
            return new(material, null, residual, simplex, "Unresolved: plane/simplex residual exceeds declared bounds");
        var na = triangle.A.Normal; var nb = triangle.B.Normal; var nc = triangle.C.Normal;
        var normal = new Point(u * na.X + v * nb.X + w * nc.X, u * na.Y + v * nb.Y + w * nc.Y, u * na.Z + v * nb.Z + w * nc.Z);
        var length = Length(normal);
        return !double.IsFinite(length) || length == 0
            ? new(material, null, residual, simplex, "Unresolved: zero/nonfinite interpolated normal")
            : new(material, new(normal.X / length, normal.Y / length, normal.Z / length), residual, simplex,
                "Resolved within plane <=1e-8*max(1,edgeLength) cell units and simplex <=1e-8; raw published vertices only");
    }

    private static void VerifyAppearancePrediction()
    {
        for (var axis = 0; axis < 3; axis++)
        {
            System.Numerics.Vector3 Position(float u, float v) => axis switch { 0 => new(0, u, v), 1 => new(u, 0, v), _ => new(u, v, 0) };
            var triangle = new VolumeTriangle(new(Position(0, 0), System.Numerics.Vector3.UnitX, 9),
                new(Position(2, 0), System.Numerics.Vector3.UnitY, 2), new(Position(0, 2), System.Numerics.Vector3.UnitZ, 2));
            var point = Position(.5f, .5f);
            var prediction = PredictAppearance(triangle, new(-32, 0, 0), 2, new(2 * (point.X - 32), 2 * point.Y, 2 * point.Z));
            Check(prediction.TexturedMajorityMaterialPrediction == 2 && prediction.InterpolatedPublishedNormal is { } n &&
                Math.Abs(n.X - 2 / Math.Sqrt(6)) < 1e-12 && Math.Abs(n.Y - 1 / Math.Sqrt(6)) < 1e-12 &&
                prediction.PlaneResidualCellUnits == 0 && prediction.SimplexResidual == 0, "representative prediction projection/scale/rebase control");
        }
        var flat = new VolumeTriangle(new(new(0, 0, 0), System.Numerics.Vector3.UnitZ, 9),
            new(new(2, 0, 0), System.Numerics.Vector3.UnitZ, 5), new(new(0, 2, 0), System.Numerics.Vector3.UnitZ, 2));
        Check(PredictAppearance(flat, default, 1, new(.5, .5, 0)).TexturedMajorityMaterialPrediction == 2, "three-way material tie uses minimum ID");
        Check(PredictAppearance(flat, default, 1, new(.5, .5, .001)).InterpolatedPublishedNormal is null, "off-plane normal must remain unresolved");
        Check(PredictAppearance(flat, default, 1, new(3, 3, 0)).InterpolatedPublishedNormal is null, "outside-simplex normal must remain unresolved");
        Check(PredictAppearance(flat with { C = flat.B }, default, 1, default).InterpolatedPublishedNormal is null, "degenerate triangle normal must remain unresolved");
        Console.WriteLine("PASSED: representative material and barycentric residual controls; no raster-normal equivalence.");
    }

    private static void CleanupPreserving(Exception? primary, Action cleanup, string context)
    {
        try { cleanup(); }
        catch (Exception secondary) when (primary is not null)
        {
            try { primary.Data[context] = secondary; } catch (Exception) { }
            try { Console.Error.WriteLine(context + ": " + secondary); } catch (Exception) { }
        }
    }
    private static void VerifyFailurePreservation()
    {
        var primary = new InvalidOperationException("Injected primary failure.");
        var secondary = new InvalidOperationException("Expected injected secondary cleanup failure."); var settled = false; var observed = false;
        Action secondaryCleanup = () => { settled = true; throw secondary; };
        try
        {
            try { throw primary; }
            finally { CleanupPreserving(primary, secondaryCleanup, "FailurePreservationControl"); }
        }
        catch (InvalidOperationException failure) when (ReferenceEquals(failure, primary)) { observed = true; }
        Check(observed && settled && ReferenceEquals(primary.Data["FailurePreservationControl"], secondary), "primary/secondary failure preservation");
        Console.WriteLine("PASSED: expected injected cleanup failure retained without replacing primary; settlement attempted.");
    }
    private sealed record ResourceDto(long CpuBytes, long NativeBytes, long UploadBytes, long RetirementBytes,
        int DensityJobs, int MeshJobs, int QueueSlots, int LeaseSlots, int RetirementSlots);
    private static ResourceDto ResourceCounters(VolumeResources value) => new(value.CpuBytes, value.NativeBytes,
        value.UploadBytes, value.RetirementBytes, value.DensityJobs, value.MeshJobs, value.QueueSlots, value.LeaseSlots, value.RetirementSlots);
    private static void WithStore(PlanetBrickStore store, LatticeBrick key, Action<PlanetBrickStore.BrickLease> action)
    {
        Exception? primary = null;
        try
        {
            Check(store.TryGenerate(key), "oracle canonical brick");
            using var brick = store.TryAcquire(key) ?? throw new InvalidOperationException("Missing oracle brick.");
            action(brick);
        }
        catch (Exception failure) { primary = failure; throw; }
        finally
        {
            CleanupPreserving(primary, () => { store.Evict(key); Check(store.ChargedPayloadBytes == 0, "oracle store/lease cleanup"); }, "RayComparisonStoreCleanupFailure");
        }
    }
    private static void VerifyStoreFailureCleanup()
    {
        var store = new PlanetBrickStore(new Source("plane"), PlanetBrickStore.BrickPayloadBytes, 1);
        var expected = new InvalidOperationException("Injected comparison failure after canonical generation."); var observed = false;
        try
        {
            WithStore(store, new(0, 0, 0), _ =>
            {
                Check(store.ChargedPayloadBytes > 0, "failure control must own a generated payload");
                throw expected;
            });
        }
        catch (InvalidOperationException failure) when (ReferenceEquals(failure, expected)) { observed = true; }
        Check(observed && store.ChargedPayloadBytes == 0, "comparison failure must preserve its exception and settle the store");
        Console.WriteLine("PASSED: injected post-generation failure preserved; oracle lease/store charge returned to zero.");
    }
    private static void Check(bool success, string message) { if (!success) throw new InvalidOperationException(message); }
    private sealed class Source(string name) : IPlanetBrickSource
    {
        internal string Name => name;
        public PlanetDescriptor Descriptor { get; } = new(new("00112233-4455-6677-8899-aabbccddeeff"),
            new("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("ray-mesh-v1:" + name))).ToLowerInvariant(), 128);
        public long SampleDensity(LatticeCoordinate p)
        {
            var radius = (p.X - 16) * (p.X - 16) + (p.Y - 16) * (p.Y - 16) + (p.Z - 16) * (p.Z - 16);
            return name switch
            {
                "plane" => p.Z - 16,
                "cavity" => Math.Max(p.Z - 24, 36 - radius),
                "overhang" => Math.Min(p.Z - 8, Math.Max(p.Z - 24, p.X - 16)),
                "edited-cavity" => Math.Max(p.Z - 24, 49 - radius),
                _ => throw new InvalidOperationException("Unknown immutable fixture.")
            };
        }
        public ushort SampleMaterial(LatticeCoordinate p) => p.X < 16 ? (ushort)1 : (ushort)2;
    }

    // Minimal normal Core host copied in shape from the public FleetHost lifecycle.
    // It owns its runtime; the oracle never publishes into or changes this authority.
    private sealed class Host : IDisposable
    {
        private readonly Clock _clock = new();
        private readonly RuntimeSafetyAuthority _runtime;
        private readonly WorldSafetyPorts _world;
        private VolumeFrameRegistration? _frame;
        private readonly ObserverRoot _observer;
        internal VolumeStreamingCoordinator Terrain { get; } = null!;
        internal VolumeResources Unit { get; }
        internal int Width { get; }
        internal int Bricks { get; }
        internal int Meshes { get; }
        internal Host(IPlanetBrickSource source)
        {
            var quota = new ResourceQuota(1, 16, new JobQuota(8, 4, 16, 16, 4, 8, 16, 65536, 65536, 65536),
                new DiagnosticQuota(1, 16384, 12, 32768, 4, 4, 64, 1024));
            var budget = new ProcessResourceBudget(new ProcessResourceLimits(1, quota));
            var reservation = budget.TryReserveRuntime(quota) ?? throw new InvalidOperationException("Core runtime reservation rejected.");
            _runtime = RuntimeSafetyAuthority.Create(_clock, new RuntimeTimingLimits(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)), reservation);
            try
            {
            Check(_runtime.TryAllocateWorldId(out var id), "Core world identity");
            _world = _runtime.OpenWorld(id, quota with { OutstandingOperations = 8, Diagnostics = quota.Diagnostics with { EmergencyRecords = 9, EmergencyBytes = 28672 } },
                new ContinuePolicy(), new Root(id), new ScopePolicy());
            _observer = new(id);
            var selection = VolumeStreamingSelection.Select(source.Descriptor, new(16, 16, 16), new(1, 0, 0), width: 4);
            Width = selection.Width; Bricks = selection.Requests.Length; Meshes = selection.MeshCount;
            Check(Width == 4 && Bricks == 64, "bounded public four-cube window");
            Unit = new(VolumeStreamingCoordinator.RequiredCpuBytes(selection, MeshBudget), 100, 20, 100, 1, 1, 1, Bricks, 1);
            var baseline = Unit.Retained + Unit.Retained; baseline = baseline with { LeaseSlots = baseline.LeaseSlots + 16 };
            Check((baseline + Unit + Unit + Unit + Unit).CpuBytes <= 512L * 1024 * 1024, "bounded public CPU reservation");
            Terrain = new(_world, source.Descriptor, new(baseline + Unit + Unit + Unit + Unit, baseline, Unit, Unit, Unit, Unit, 16, 16, 1024));
                Check(Terrain.ConfirmMask(Terrain.View), "public mask");
                Check(Terrain.TryStage(VolumeWorkClass.Movement, selection, 0, 1, MeshBudget, Unit, source, out var work) == VolumeAdmission.Accepted, "public stage");
                using (work)
                {
                    Check(work is not null && work.Execute(), "public build");
                    Empty(1, BarrierKind.BeginTick);
                    var cut = Seal(1, BarrierKind.CommitResults);
                    var prepared = Terrain.TryPreparePublication(work!.Generation, cut, []) ?? throw new InvalidOperationException("Public preparation rejected.");
                    var result = _world.Publication.Finalization.TryFinalize(prepared); Check(result.Status == BarrierStatus.Committed, "public commit"); Observer(result.Stamp!.Value);
                    _frame = Terrain.TryRegisterFrame(work.Generation, Terrain.View, 1) ?? throw new InvalidOperationException("Public frame rejected.");
                }
                Check(Terrain.AcknowledgeFrame(_frame), "public acknowledgment"); Empty(2, BarrierKind.BeginTick);
                Check(Terrain.BeginTick(_world.Publication.Committed.Read().Stamp), "public terrain adoption");
            }
            catch (Exception primary) { CleanupPreserving(primary, Dispose, "HostConstructionCleanup"); throw; }
        }
        private CandidateSet Seal(ulong tick, BarrierKind kind)
        {
            var request = new BarrierRequest(_world.Publication.Committed.Read().Stamp, tick, kind);
            var drain = _world.Publication.Borrow.CloseAndDrainAsync(request, _world.CreateBorrowedDrainDeadline());
            Check(drain.IsCompletedSuccessfully && drain.Result == BorrowDrainStatus.Drained, "public borrow drain");
            return _world.Publication.Candidates.SealCandidates(request).Candidates ?? throw new InvalidOperationException("Public candidate seal rejected.");
        }
        private void Empty(ulong tick, BarrierKind kind)
        {
            var draft = new BarrierPublicationDraft(Seal(tick, kind), _world.Publication.Committed.Read().Root, _world.State.Read().PendingFaultGeneration, []);
            var prepared = _world.Publication.Preparation.TryPrepare(draft).Publication ?? throw new InvalidOperationException("Public empty preparation rejected.");
            var result = _world.Publication.Finalization.TryFinalize(prepared); Check(result.Status == BarrierStatus.Unchanged, "public empty finalize");
        }
        private void Observer(BarrierStamp stamp) => Check(_world.Publication.Observer.TryPublish(new(stamp, _world.State.Read().PendingFaultGeneration, _observer)) == ObserverPublication.Published, "public observer");
        public void Dispose()
        {
            Exception? primary = null;
            try
            {
                _frame?.Dispose();
                if (Terrain is not null)
                {
                    Terrain.Stop();
                    Check(Terrain.Statistics.Readers == 0 && Terrain.Statistics.Generations == 0 && Terrain.Statistics.Used == default, "public terrain cleanup");
                }
            }
            catch (Exception failure) { primary = failure; throw; }
            finally
            {
                CleanupPreserving(primary, () =>
                {
                    var deadline = _runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation); _clock.Advance(); _ = deadline.IsExpired(_clock);
                    Check(_runtime.SettleStop() == ShutdownSettlement.Released, "public runtime cleanup");
                }, "HostRuntimeSettlement");
            }
        }
    }
    private sealed record Root(WorldId World) : IWorldStateRoot;
    private sealed record ObserverRoot(WorldId World) : IWorldObserverState;
    private sealed class Clock : TimeProvider
    {
        private long _time = TimeSpan.TicksPerSecond;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _time;
        internal void Advance() => _time += 2 * TimeSpan.TicksPerSecond;
    }
    private sealed class ContinuePolicy : IBarrierSupervisorPolicy
    {
        public ValueTask<SupervisorAction> DecideAsync(BarrierReviewRequest request, IFaultEvidenceReader evidence, CancellationToken cancellationToken) => ValueTask.FromResult(SupervisorAction.ContinueAtSafeBarrier);
    }
    private sealed record Scope(ImmutableArray<ResourceKey> ReadScopes, ImmutableArray<ResourceKey> CommandScopes) : IAdmittedJobScope;
    private sealed class ScopePolicy : IJobScopePolicy
    {
        public JobScopeAdmission ValidateAdmission(JobSubmission submission, in CommittedWorldView world) => new(JobScopeStatus.Authorized, new Scope(submission.ReadScopes, submission.CommandScopes));
        public bool CanDispatch(IAdmittedJobScope scope, in CommittedWorldView world) => true;
        public JobScopeOverlap EvaluateOverlap(IAdmittedJobScope a, IAdmittedJobScope b, in CommittedWorldView world) => JobScopeOverlap.Independent;
    }
}

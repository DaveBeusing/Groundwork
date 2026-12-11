using System.Reflection;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeOpticalFineCoverageTests
{
    [TestMethod]
    public void UsesPreparedFineRectangleIncludingPromotedInterior()
    {
        using var fixture = new Window(4, (x, y, z) =>
            (x == 0 && y == 0 && z == 0) || (x == 2 && y == 2 && z == 2) ? 1 : 2);
        using var plan = fixture.Create();
        Assert.AreEqual(2, fixture.Requests[1 + 4 * (1 + 4)].Stride);
        var coverage = Read(plan);
        AssertBounds(coverage, new(1, 1, 1), new(95, 95, 95));
        Assert.AreEqual(plan.Identity, Property<string>(coverage, "PlanIdentity"));
        Assert.AreEqual(plan.TerrainRevision, Property<ulong>(coverage, "TerrainRevision"));
        Assert.AreEqual(plan.Descriptor, Property<PlanetDescriptor>(coverage, "Descriptor"));
    }

    [TestMethod]
    public void InsetsActualFineCoarseTransitionByOneCanonicalCell()
    {
        using var fixture = new Window(2, (x, _, _) => x == 0 ? 1 : 2, plane: true);
        using var plan = fixture.Create();
        var mesh = PlanetVolumeMesher.Build(plan, plan.Minimum, long.MaxValue);
        Assert.IsNotNull(mesh);
        Assert.IsTrue(mesh.Triangles.ToArray().Any(triangle => triangle.IsTransition));
        AssertBounds(Read(plan), new(1, 1, 1), new(31, 63, 63));
    }

    [TestMethod]
    public void CoarseOnlyPlanDoesNotAttestFineCoverage()
    {
        using var fixture = new Window(2, (_, _, _) => 2);
        using var plan = fixture.Create();
        Assert.IsNull(TryRead(plan));
    }

    [TestMethod]
    public void MatchesExactLivePlanWithoutExtendingLeaseCustody()
    {
        using var fixture = new Window(2, (_, _, _) => 1);
        using var plan = fixture.Create();
        using var other = fixture.Create();
        Assert.AreEqual(plan.Identity, other.Identity);
        var charged = fixture.Store.ChargedPayloadBytes;
        var coverage = Read(plan);
        Assert.IsTrue(Matches(coverage, plan));
        Assert.IsFalse(Matches(coverage, other));
        Assert.AreEqual(charged, fixture.Store.ChargedPayloadBytes);
        fixture.Evict();
        other.Dispose();
        Assert.AreEqual(charged, fixture.Store.ChargedPayloadBytes);
        plan.Dispose();
        Assert.AreEqual(0L, fixture.Store.ChargedPayloadBytes);
        Assert.IsNull(TryRead(plan));
        Assert.IsFalse(Matches(coverage, plan));
    }

    [TestMethod]
    public void RejectsCoarseHoleEvenIfPreparedPlanInvariantIsCorrupted()
    {
        using var fixture = new Window(4, (_, _, _) => 1);
        using var plan = fixture.Create();
        var inputs = (VolumeMeshInput[])typeof(VolumeMeshPlan)
            .GetField("_inputs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plan)!;
        var index = 1 + 4 * (1 + 4);
        var original = inputs[index];
        try
        {
            inputs[index] = original with { Stride = 2 };
            Assert.IsNull(TryRead(plan));
        }
        finally
        {
            inputs[index] = original;
        }
        Assert.IsNotNull(TryRead(plan));
    }

    [TestMethod]
    public void RejectsOverflowWithoutChangingPlanCustody()
    {
        using var fixture = new Window(2, (_, _, _) => 1);
        using var plan = fixture.Create();
        // Validated requests cannot reach this state; exercise the defensive arithmetic boundary.
        var minimum = typeof(VolumeMeshPlan).GetField("<Minimum>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = plan.Minimum;
        var charged = fixture.Store.ChargedPayloadBytes;
        try
        {
            minimum.SetValue(plan, new LatticeBrick(long.MaxValue, 0, 0));
            Assert.IsNull(TryRead(plan));
            Assert.AreEqual(charged, fixture.Store.ChargedPayloadBytes);
        }
        finally
        {
            minimum.SetValue(plan, original);
        }
        Assert.IsNotNull(TryRead(plan));
    }

    private static object Read(VolumeMeshPlan plan)
    {
        var result = TryRead(plan);
        Assert.IsNotNull(result);
        return result;
    }

    private static object? TryRead(VolumeMeshPlan plan)
    {
        object?[] arguments = [null];
        var success = (bool)typeof(VolumeMeshPlan).GetMethod("TryGetOpticalFineCoverage",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(plan, arguments)!;
        return success ? arguments[0] : null;
    }

    private static T Property<T>(object coverage, string name) =>
        (T)coverage.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(coverage)!;

    private static bool Matches(object coverage, VolumeMeshPlan plan) =>
        (bool)coverage.GetType().GetMethod("Matches", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(coverage, [plan])!;

    private static void AssertBounds(object coverage, LatticeCoordinate minimum, LatticeCoordinate maximum)
    {
        Assert.AreEqual(minimum, Property<LatticeCoordinate>(coverage, "Minimum"));
        Assert.AreEqual(maximum, Property<LatticeCoordinate>(coverage, "Maximum"));
    }

    private sealed class Window : IDisposable
    {
        internal Window(int edge, Func<int, int, int, int> stride, bool plane = false)
        {
            var descriptor = new PlanetDescriptor(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
                new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
            var count = edge * edge * edge;
            Store = new PlanetBrickStore(new Source(descriptor, plane),
                count * (long)PlanetBrickStore.BrickPayloadBytes, count * 2);
            var requests = new List<VolumeMeshRequest>();
            for (var z = 0; z < edge; z++)
            for (var y = 0; y < edge; y++)
            for (var x = 0; x < edge; x++)
            {
                var key = new LatticeBrick(x, y, z);
                Assert.IsTrue(Store.TryGenerate(key));
                requests.Add(new(key, stride(x, y, z)));
            }
            Requests = requests.ToArray();
        }

        internal PlanetBrickStore Store { get; }
        internal VolumeMeshRequest[] Requests { get; }
        internal VolumeMeshPlan Create()
        {
            var plan = VolumeMeshPlan.TryCreate(Store, Requests, 7, long.MaxValue);
            Assert.IsNotNull(plan);
            return plan;
        }
        internal void Evict()
        {
            foreach (var request in Requests)
                Store.Evict(request.Brick);
        }
        public void Dispose() => Evict();
    }

    private sealed record Source(PlanetDescriptor Descriptor, bool Plane) : IPlanetBrickSource
    {
        public long SampleDensity(LatticeCoordinate vertex) => Plane ? vertex.Y - 47 : 1;
        public ushort SampleMaterial(LatticeCoordinate cell) => 7;
    }
}

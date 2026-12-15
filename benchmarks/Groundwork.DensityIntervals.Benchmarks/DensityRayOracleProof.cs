using Groundwork.Voxels;
using static DensityRayOracle;

internal static class DensityRayOracleProof
{
    private static readonly Key Identity = new("portable-ray-fixture-v1", 1, 1);
    private static Snapshot Fixture(Func<int, int, int, long> density) => new(Identity, density, (_, _, _) => 7);
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    internal static int Verify()
    {
        foreach (var value in new[] { double.MaxValue, -double.MaxValue, double.Epsilon, -double.Epsilon,
            BitConverter.Int64BitsToDouble(0x0010000000000000), -BitConverter.Int64BitsToDouble(0x0010000000000000),
            1d, -1d, 32d, -32d, 0d, BitConverter.Int64BitsToDouble(long.MinValue) })
        {
            var actual = Q.From(value).Double;
            Require(double.IsFinite(actual) && actual == value, "Exact finite binary64 rational failed conversion.");
            if (value == 0) Require(BitConverter.DoubleToInt64Bits(actual) == 0, "Rational signed zeros must canonicalize consistently.");
        }
        var plane = Fixture((x, _, _) => x - 16);
        var hit = Trace(plane, Identity, new(.5, .5, .5), new(31.5, .5, .5));
        Require(hit.Status == Status.Hit && Math.Abs(hit.Distance - 15.5) <= hit.ErrorBound + 1e-10 && hit.StartedInside,
            "Inside start must locate the exit with bounded depth error.");
        Require(hit.Normal.X > .999999 && hit.Material == 7, "Plane gradient/material incorrect.");
        var reverse = Trace(plane, Identity, new(31.5, .5, .5), new(.5, .5, .5));
        Require(reverse.Status == Status.Hit && !reverse.StartedInside && Math.Abs(reverse.Position.X - 16) < 1e-8,
            "Outside-to-solid reverse ray lost the same surface.");
        var tied = Trace(plane, Identity, new(.5, .5, .5), new(31.5, 31.5, 31.5));
        Require(tied.Status == Status.Hit && Math.Abs(tied.Position.X - 16) < 1e-8, "Exact DDA corner ties lost a hit.");
        var thin = Fixture((x, _, _) => x == 16 ? -1 : 1_000_000_000);
        var narrow = Trace(thin, Identity, new(15.25, .5, .5), new(16.75, .5, .5));
        Require(narrow.Status == Status.Hit && narrow.Position.X < 16 && Math.Abs(narrow.Position.X - 16) < 1e-8,
            "Thin feature was stepped over.");
        var tangent = Fixture((x, y, z) => (2 * x - 31L) * (2 * y - 31L) + z - 1);
        var grazing = Trace(tangent, Identity, new(15.25, 15.25, 1), new(15.75, 15.75, 1));
        Require(grazing.Status == Status.Hit && Math.Abs(grazing.Position.X - 15.5) < 1e-8 && grazing.Normal.Z > .999999,
            "Same-sign endpoints must not lose a tangency.");
        var coincident = Trace(plane, Identity, new(16, 1, 1), new(16, 2, 1));
        Require(coincident.Status == Status.Uncertain, "A zero-face continuum cannot be certified clear.");
        Require(Trace(Fixture((_, _, _) => 0), Identity, new(.5, .5, .5), new(1.5, .5, .5)).Status == Status.Uncertain,
            "Nonnegative regular-cell bound does not certify absence of a zero locus.");
        Require(Trace(Fixture((_, _, _) => 1), Identity, new(.5, .5, .5), new(31.5, .5, .5)).Status == Status.Clear,
            "Strict positive volume must be clear.");
        Require(Trace(Fixture((_, _, _) => -1), Identity, new(.5, .5, .5), new(31.5, .5, .5)).Status == Status.Inside,
            "Ending inside cannot report ordinary clear.");
        Require(Trace(null, Identity, default, new(1, 1, 1)).Status == Status.Missing, "Missing snapshot must fail closed.");
        Require(Trace(plane, Identity with { Revision = 2 }, default, new(1, 1, 1)).Status == Status.Stale, "Revision mismatch admitted.");
        Require(Trace(plane, Identity with { Epoch = 2 }, default, new(1, 1, 1)).Status == Status.Stale, "Epoch mismatch admitted.");
        Require(Trace(plane, Identity, new(-1, 0, 0), new(1, 1, 1)).Status == Status.Missing, "Out-of-coverage ray cannot return clear.");
        Require(Trace(plane, Identity, default, default).Status == Status.Invalid, "Zero segment admitted.");
        Require(Trace(plane, Identity, new(double.NaN, 0, 0), new(1, 1, 1)).Status == Status.Invalid, "Nonfinite ray admitted.");
        Require(Trace(plane, Identity, new(.5, .5, .5), new(31.5, .5, .5), cellBudget: 1).Status == Status.BudgetExceeded,
            "Cell exhaustion became a false miss.");
        Require(Trace(thin, Identity, new(15.25, .5, .5), new(16.75, .5, .5), workBudget: 1).Status == Status.BudgetExceeded,
            "Root work exhaustion became a false miss.");
        var source = DensityIntervalBenchmark.Fixtures()[0];
        var store = new PlanetBrickStore(source.Source, PlanetBrickStore.BrickPayloadBytes, 1);
        Require(store.TryGenerate(source.Minimum), "Canonical lease fixture rejected.");
        var lease = store.TryAcquire(source.Minimum) ?? throw new InvalidOperationException("Missing canonical lease.");
        var snapshot = new Snapshot(Identity, lease); lease.Dispose();
        Require(Trace(snapshot, Identity, new(.5, .5, .5), new(1.5, .5, .5)).Status == Status.Disposed,
            "Disposed borrowed lease could use cached metadata.");
        store.Evict(source.Minimum); Require(store.ChargedPayloadBytes == 0, "Canonical fixture retained payload.");
        Console.WriteLine("PASSED: portable exact-rational trilinear/DDA oracle controls; no native, mesh-equivalence or performance qualification.");
        return 0;
    }
}

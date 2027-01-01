using System.Diagnostics;
using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class GroundHorizonTests
{
    public TestContext TestContext { get; set; } = null!;

    // Eight places with 1,250 pairs of an eye and a box each. Half of the eyes and boxes lie in or beside dug tunnels.
    [TestMethod]
    [DataRow(1, false)]
    [DataRow(7, false)]
    [DataRow(42, false)]
    [DataRow(99, false)]
    [DataRow(3, true)]
    [DataRow(7, true)]
    [DataRow(42, true)]
    [DataRow(99, true)]
    public void AHiddenBoxIsBehindGroundForEveryExactRay(int seed, bool mountains)
    {
        var random = new Random(seed);
        var field = GroundHorizonScene.Field((ulong)seed, mountains);
        var place = Ground(field, Direction(field, random, mountains));
        var tunnels = Enumerable.Range(0, 24).Select(_ =>
        {
            PlanetVector from = Near(place, 50), to = Near(from, 30);
            return (from, to, 1.5 + 3 * random.NextDouble());
        }).ToArray();
        var scene = new GroundHorizonScene(new GroundHorizonScene.Dug(field, tunnels), field, place);
        var horizon = new GroundHorizon();
        int pairs = 0, hidden = 0, rays = 0;
        while (pairs < 1250)
        {
            var eye = new PropPoint(100 * random.NextDouble() - 50, 100 * random.NextDouble() - 50, 0);
            if (pairs % 100 < 50)
            {
                var (from, to, _) = tunnels[random.Next(tunnels.Length)];
                var part = random.NextDouble();
                eye = Local(scene, new(from.X + (to.X - from.X) * part, from.Y + (to.Y - from.Y) * part, from.Z + (to.Z - from.Z) * part));
            }
            else
            {
                eye = eye with { Z = scene.Top(eye.X, eye.Y)!.Value + 0.3 + 12 * random.NextDouble() * random.NextDouble() };
            }
            horizon.Begin(scene.Cover, scene.Canonical(eye));
            if (horizon.Frame is null)
                continue;
            for (var box = 0; box < 25; box++, pairs++)
            {
                var distance = 5 + 480 * random.NextDouble() * random.NextDouble();
                var (sine, cosine) = Math.SinCos(random.NextDouble() * Math.Tau);
                double x = eye.X + cosine * distance, y = eye.Y + sine * distance;
                if (scene.Top(x, y) is not { } ground)
                    continue;
                var size = 1 + 15 * random.NextDouble();
                var middle = new PropPoint(x - eye.X, y - eye.Y, ground - eye.Z + (random.NextDouble() - 0.3) * size);
                var half = new Vector3((float)size, (float)(size * (0.2 + random.NextDouble())), (float)(size * random.NextDouble()));
                if (box % 5 == 0)
                {
                    // Something that stands in a tunnel.
                    middle = Local(scene, tunnels[random.Next(tunnels.Length)].to).RelativeTo(eye);
                    half = new((float)(0.5 + random.NextDouble()));
                }
                var center = new Vector3((float)middle.X, (float)middle.Y, (float)middle.Z);
                if (!horizon.Hides(center - half, center + half))
                    continue;
                hidden++;
                for (var ray = 0; ray < 40; ray++)
                {
                    // All corners first, then places inside.
                    var part = ray < 8 ? new Vector3((ray & 1) * 2 - 1, (ray & 2) - 1, (ray & 4) / 2 - 1)
                        : new(2 * random.NextSingle() - 1, 2 * random.NextSingle() - 1, 2 * random.NextSingle() - 1);
                    var target = center + half * part;
                    var at = new PropPoint(eye.X + target.X, eye.Y + target.Y, eye.Z + target.Z);
                    // Outside the window only the sheet is drawn, and a ray to roots under it can end before the surface.
                    if (!scene.IsInWindow(at) && !(scene.Top(at.X, at.Y) is { } top && at.Z > top))
                        continue;
                    rays++;
                    Assert.IsTrue(scene.IsBlocked(eye, at), $"seed {seed}: {at} is visible from {eye}.");
                }
            }
        }
        TestContext.WriteLine($"HORIZON seed {seed}: {pairs} pairs, {hidden} hidden, {rays} rays");
        Assert.IsGreaterThan(100, hidden);
        Assert.IsGreaterThan(1000, rays);

        PlanetVector Near(PlanetVector around, double reach) => new(around.X + (2 * random.NextDouble() - 1) * reach,
            around.Y + (2 * random.NextDouble() - 1) * reach, around.Z + (2 * random.NextDouble() - 1) * reach);
    }

    [TestMethod]
    public void AnEditThatOpensTheViewShowsThePlantsWithTheSameMesh()
    {
        var field = GroundHorizonScene.Field(42, false);
        var covers = new GroundCoverBuilder(static work => work());
        var (place, target, scene) = FindHidden(field, covers);
        var eye = new PropPoint(place.X, place.Y, place.Z);
        var local = Local(scene, target);
        var box = (Minimum: Vector(local.RelativeTo(Local(scene, place))) - new Vector3(1), Maximum: Vector(local.RelativeTo(Local(scene, place))) + new Vector3(1));
        var horizon = new GroundHorizon();
        horizon.Begin(scene.Cover, eye);
        Assert.IsTrue(horizon.Hides(box.Minimum, box.Maximum));

        // A tunnel along the line of sight. The pack of the edit keeps the sheet and most near triangles.
        var dug = new GroundHorizonScene(new GroundHorizonScene.Dug(field, (place, target, 4)), field, place, scene.Pack, covers);
        Assert.IsGreaterThan(0, dug.Pack.SharedTriangles + dug.Pack.CopiedTriangles);
        Assert.IsFalse(dug.IsBlocked(Local(dug, place), local));
        horizon.Begin(dug.Cover, eye);
        Assert.IsFalse(horizon.Hides(box.Minimum, box.Maximum));

        // Reused tiles are the tiles of a full build.
        var full = new GroundHorizonScene(new GroundHorizonScene.Dug(field, (place, target, 4)), field, place);
        for (var level = 0; level < GroundCover.Levels; level++)
            Assert.IsTrue(dug.Cover.Heights(level).SequenceEqual(full.Cover.Heights(level)));
    }

    [TestMethod]
    public void CoversAreBuiltOneAtATimeAndNobodyWaits()
    {
        var started = new List<Action>();
        var builder = new GroundCoverBuilder(started.Add);
        var ridge = GroundHorizonScene.Ridge(default).Cover;
        var before = new List<GroundCover?>();
        GroundCoverSource Source(Func<GroundCover> create) => new(builder, previous =>
        {
            before.Add(previous);
            return create();
        });
        GroundCoverSource first = Source(() => ridge), second = Source(() => throw new ArgumentException("ground")), third = Source(() => ridge);

        Assert.IsNull(first.Read());
        Assert.IsNull(first.Read());
        Assert.IsNull(second.Read());
        Assert.HasCount(1, started);
        started[0]();
        Assert.AreSame(ridge, first.Read());
        Assert.HasCount(1, started, "A finished cover starts nothing.");

        // A ground without a cover hides nothing, is not tried again and does not stop the next one.
        Assert.IsNull(second.Read());
        started[1]();
        Assert.IsNull(second.Read());
        Assert.IsTrue(second.IsSettled);
        Assert.HasCount(2, started);
        Assert.IsNull(third.Read());
        started[2]();
        Assert.AreSame(ridge, third.Read());
        Assert.IsTrue(before.SequenceEqual([null, ridge, ridge]));
    }

    [TestMethod]
    public void ACoverIsBuiltOnAnotherThread()
    {
        var caller = Environment.CurrentManagedThreadId;
        var ridge = GroundHorizonScene.Ridge(default).Cover;
        using var release = new ManualResetEventSlim();
        var builder = 0;
        var source = new GroundCoverSource(new(), _ =>
        {
            builder = Environment.CurrentManagedThreadId;
            release.Wait(TimeSpan.FromSeconds(30));
            return ridge;
        });
        Assert.IsNull(source.Read());
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => source.IsSettled, TimeSpan.FromSeconds(30)));
        Assert.AreSame(ridge, source.Read());
        Assert.AreNotEqual(caller, builder);
    }

    [TestMethod]
    public void OpenTilesAndEyesOutsideTheWindowHideNothing()
    {
        // A ridge 48 m away, closed and with a gap of one triangle per row.
        var closed = Wall(false);
        var open = Wall(true);
        var horizon = new GroundHorizon();
        var eye = new PropPoint(0, 1000, 0);
        Vector3 minimum = new(-6, 90, -2), maximum = new(6, 100, 10);
        horizon.Begin(closed, eye);
        Assert.IsNotNull(horizon.Frame);
        Assert.IsTrue(horizon.Hides(minimum, maximum));
        Assert.IsFalse(horizon.Hides(minimum, maximum with { Z = 200 }), "Above the wall.");
        Assert.IsFalse(horizon.Hides(new(-6, 20, -2), new(6, 30, 10)), "Before the wall.");
        Assert.IsFalse(horizon.Hides(new(-100, -100, -2), new(100, 100, 10)), "Around the eye.");
        horizon.Begin(open, eye);
        Assert.IsFalse(horizon.Hides(minimum, maximum), "Through the hole.");
        horizon.Begin(closed, eye with { Y = 1201 });
        Assert.IsNull(horizon.Frame);
        Assert.IsFalse(horizon.Hides(minimum, maximum));
        horizon.Begin(null, eye);
        Assert.IsFalse(horizon.Hides(minimum, maximum));

        static GroundCover Wall(bool hole) => GroundHorizonScene.Ridge(new(0, 1000, 0), hole).Cover;
    }

    [TestMethod]
    public void TheHorizonOfAViewTakesLittleTimeAndNoMemory()
    {
        var field = GroundHorizonScene.Field(42, true);
        var scene = new GroundHorizonScene(field, field, Ground(field, Direction(field, new(42), true)));
        var horizon = new GroundHorizon();
        var eye = scene.Canonical(new(0, 0, scene.Top(0, 0)!.Value + 1.8));
        var times = new double[2000];
        var allocated = 0L;
        for (var round = -2000; round < times.Length; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            horizon.Begin(scene.Cover, eye);
            // A quarter of the circle in 20 rows of 7 cells.
            for (var row = 1; row <= 20; row++)
                for (var column = -3; column <= 3; column++)
                    horizon.Hides(new(20 * row, 5.5f * row * column, -5), new(20 * row + 20, 5.5f * row * (column + 1), 15));
            if (round < 0) continue;
            times[round] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Array.Sort(times);
        TestContext.WriteLine($"HORIZON {horizon.FollowedBlocks} blocks, p50 {times[1000]:F1} us, p99 {times[1980]:F1} us, cover {scene.Cover.Bytes} bytes");
        Assert.AreEqual(0, allocated);
    }

    private static (PlanetVector Eye, PlanetVector Target, GroundHorizonScene Scene) FindHidden(PlanetDensityField field, GroundCoverBuilder covers)
    {
        var random = new Random(5);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var ground = Ground(field, Direction(field, random, false));
            var place = Scale(ground, 1 + 1.8 / Length(ground));
            var scene = new GroundHorizonScene(field, field, place, covers: covers);
            var horizon = new GroundHorizon();
            horizon.Begin(scene.Cover, new(place.X, place.Y, place.Z));
            for (var turn = 0; turn < 32; turn++)
            {
                var (sine, cosine) = Math.SinCos(turn * Math.Tau / 32);
                double x = 45 * cosine, y = 45 * sine;
                var middle = new Vector3((float)x, (float)y, (float)scene.Top(x, y)!.Value + 1);
                if (!horizon.Hides(middle - new Vector3(1), middle + new Vector3(1)))
                    continue;
                var target = scene.Canonical(new(middle.X, middle.Y, middle.Z));
                return (place, new(target.X, target.Y, target.Z), scene);
            }
        }
        throw new AssertFailedException("No place has a hidden neighbor.");
    }

    // A place with ground that rises or falls nearby.
    private static PlanetVector Direction(PlanetDensityField field, Random random, bool mountains)
    {
        PlanetVector best = default;
        var most = double.NegativeInfinity;
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var direction = new PlanetVector(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5);
            var height = Length(Ground(field, direction)) - field.Descriptor.RadiusMeters;
            var beside = Length(Ground(field, new(direction.X + 0.01, direction.Y - 0.01, direction.Z + 0.01))) - field.Descriptor.RadiusMeters;
            var rise = Math.Abs(height - beside) + (mountains && height < 10 ? -1000 : 0);
            if (rise > most)
                (best, most) = (direction, rise);
        }
        return best;
    }

    private static PlanetVector Ground(PlanetDensityField field, PlanetVector direction)
    {
        var point = Scale(direction, field.Descriptor.RadiusMeters / Length(direction));
        for (var step = 0; step < 4; step++)
            point = Scale(direction, (field.Descriptor.RadiusMeters + field.SampleLandform(field.Descriptor.SampleAt(point).Vertex).Elevation /
                (double)PlanetDensityField.UnitsPerCell) / Length(direction));
        return point;
    }

    private static PropPoint Local(GroundHorizonScene scene, PlanetVector place)
    {
        var local = scene.Cover.Frame.Project(new PropPoint(place.X, place.Y, place.Z).RelativeTo(scene.Cover.Origin));
        return new(local.X, local.Y, local.Z);
    }

    private static Vector3 Vector(PropPoint point) => new((float)point.X, (float)point.Y, (float)point.Z);
    private static PlanetVector Scale(PlanetVector a, double scale) => new(a.X * scale, a.Y * scale, a.Z * scale);
    private static double Length(PlanetVector a) => Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);
}

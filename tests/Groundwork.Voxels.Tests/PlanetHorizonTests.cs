using System.Numerics;
using static Groundwork.Voxels.Tests.PlanetLandscapeTests;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetHorizonTests
{
    private const double Range = 1000;
    // Inside the margin that a flight has above the middle of its window.
    private const int EyeHeight = 100;
    private const int Budget = 90_000;
    private static readonly PlanetDensityField Ground = Field(42, PlanetLandscapeMassifTests.Massifs);

    // Low places on land and one on a mountain.
    private static IEnumerable<(LatticeCoordinate Place, VolumeStreamingSelection Window)> Windows(int count)
    {
        var random = new Random(634);
        for (var found = 0; found < count;)
        {
            var direction = Direction(random);
            var sample = Ground.SampleLandscape(At(direction, Radius));
            if (found == 0 ? sample.Mountain < 150 : sample.Height is < 4 or > 40)
                continue;
            found++;
            var place = At(direction, Radius + Ground.SampleDistantElevation(At(direction, Radius)) + 2);
            yield return (place, Window(place));
        }
    }

    private static VolumeStreamingSelection Window(LatticeCoordinate place)
    {
        var length = Math.Sqrt((double)place.X * place.X + (double)place.Y * place.Y);
        return VolumeStreamingSelection.Select(Ground.Descriptor, new(place.X, place.Y, place.Z), new(place.Y / length, -place.X / length, 0));
    }

    [TestMethod]
    public void GroundBeyondTheSheetIsWhereItBelongsAndHasNoHoles()
    {
        var horizon = new PlanetHorizon(Ground, hasSea: true);
        int seen = 0, far = 0;
        foreach (var (place, window) in Windows(10))
        {
            var mesh = PlanetDistantTerrain.Build(horizon, window, Range, 0, Budget).Mesh;
            Vector3 up = Vector3.Normalize(new(place.X, place.Y, place.Z)), east = Vector3.Normalize(Vector3.Cross(up, new(.3f, .5f, .8f))), north = Vector3.Cross(up, east);
            var eye = new Vector3(place.X - mesh.Origin.X, place.Y - mesh.Origin.Y, place.Z - mesh.Origin.Z) + EyeHeight * up;
            var random = new Random(1);
            for (var look = 0; look < 500; look++)
            {
                var (sine, cosine) = MathF.SinCos(random.NextSingle() * MathF.Tau);
                var ray = Vector3.Normalize(east * cosine + north * sine + up * (random.NextSingle() * .25f - .1f));
                if (March(place, up, ray) is not { } distance || distance < Range * 1.1)
                    continue;
                var hit = Hit(mesh, eye, ray);
                seen++;
                // A ray that grazes a ridge may pass it in one of the two.
                if (!(Math.Abs(hit - distance) < .1 * distance))
                    far++;
                Assert.IsLessThan(float.PositiveInfinity, March(place, up, ray, .015f) is null ? 0 : hit, $"Hole from {place} along {ray} at {distance}.");
            }
        }
        Console.WriteLine($"{seen} rays meet the ground beyond the sheet, {far} of them elsewhere");
        Assert.IsGreaterThan(100, seen);
        Assert.IsLessThan(seen / 10, far);

        // Distance to the field itself. Where a slightly raised ray also meets it, the ground fills the view and is no mere edge of a ridge.
        static double? March(LatticeCoordinate place, Vector3 up, Vector3 ray, float turn = 0)
        {
            ray = Vector3.Normalize(ray + turn * up);
            for (var distance = 10d; distance < 7000; distance += 4 + distance / 400)
            {
                double x = place.X + EyeHeight * up.X + ray.X * distance, y = place.Y + EyeHeight * up.Y + ray.Y * distance, z = place.Z + EyeHeight * up.Z + ray.Z * distance;
                var length = Math.Sqrt(x * x + y * y + z * z);
                var height = Ground.SampleDistantElevation(At((x, y, z), Radius));
                if (length - Radius < Math.Max(0, height))
                    return height > 2 ? distance : null;
            }
            return null;
        }
    }

    private static float Hit(PlanetVolumeMesh mesh, Vector3 eye, Vector3 ray)
    {
        var nearest = float.PositiveInfinity;
        foreach (ref readonly var triangle in mesh.Triangles)
        {
            var (a, b) = (triangle.B.Position - triangle.A.Position, triangle.C.Position - triangle.A.Position);
            var p = Vector3.Cross(ray, b);
            var size = Vector3.Dot(a, p);
            // Only the front shows.
            if (size <= 1e-9f)
                continue;
            var t = eye - triangle.A.Position;
            var u = Vector3.Dot(t, p);
            var q = Vector3.Cross(t, a);
            var v = Vector3.Dot(ray, q);
            if (u < 0 || v < 0 || u + v > size)
                continue;
            var distance = Vector3.Dot(b, q) / size;
            if (distance > 0 && distance < nearest)
                nearest = distance;
        }
        return nearest;
    }

    // What a player sees while walking: from one window to the next the same place of the ground must stay where it is on the screen.
    [TestMethod]
    public void FarGroundMovesSmoothlyFromWindowToWindow()
    {
        const int Steps = 24, Places = 1500;
        var shifts = new List<double>();
        var turns = new List<double>();
        foreach (var (start, _) in Windows(3))
        {
            var horizon = new PlanetHorizon(Ground, hasSea: true);
            var random = new Random(7);
            var up = Vector3.Normalize(new(start.X, start.Y, start.Z));
            var directions = new Vector3[Places];
            for (var index = 0; index < Places; index++)
            {
                var (sine, cosine) = MathF.SinCos(random.NextSingle() * MathF.Tau);
                var east = Vector3.Normalize(Vector3.Cross(up, new(.3f, .5f, .8f)));
                directions[index] = Vector3.Normalize(up * (float)Radius + (east * cosine + Vector3.Cross(up, east) * sine) * (1900 + 3000 * random.NextSingle()));
            }
            (double Height, Vector3 Normal)[]? last = null;
            for (var step = 0; step < Steps; step++)
            {
                var place = start with { X = start.X + step * 32 };
                var whole = PlanetDistantTerrain.Build(horizon, Window(place), Range, 0, 120_000);
                var seen = Heights(whole.Mesh, whole.SheetTriangles, directions);
                for (var index = 0; last is not null && index < Places; index++)
                    // The sea covers the rest. Ground behind the curve of the planet is missing, and comes before it shows.
                    if (!double.IsNaN(seen[index].Height + last[index].Height) && Math.Max(seen[index].Height, last[index].Height) > 0)
                    {
                        var far = (directions[index] * (float)Radius - new Vector3(place.X, place.Y, place.Z)).Length();
                        // Pixels of a view of 60 degrees with 1,080 lines.
                        shifts.Add(Math.Abs(Math.Max(seen[index].Height, 0) - Math.Max(last[index].Height, 0)) / far * 935);
                        turns.Add(Math.Acos(Math.Clamp(Vector3.Dot(seen[index].Normal, last[index].Normal), -1, 1)) * 180 / Math.PI);
                    }
                last = seen;
            }
        }
        shifts.Sort();
        turns.Sort();
        Console.WriteLine($"{shifts.Count} pairs, shift in pixels: p99 {shifts[shifts.Count * 99 / 100]:F2}, p99.9 {shifts[shifts.Count * 999 / 1000]:F2}, most {shifts[^1]:F2}, " +
            $"over one pixel {shifts.Count(static shift => shift > 1) * 100d / shifts.Count:F2} %; normals in degrees: p99 {turns[turns.Count * 99 / 100]:F1}, p99.9 {turns[turns.Count * 999 / 1000]:F1}");
        // Sudden changes of detail gave 0.16 %, 1.5 pixels and 12 degrees.
        Assert.IsGreaterThan(20_000, shifts.Count);
        Assert.IsLessThan(shifts.Count * .0005, shifts.Count(static shift => shift > 1));
        Assert.IsLessThan(.6, shifts[shifts.Count * 999 / 1000]);
        Assert.IsLessThan(2, shifts[^1]);
        Assert.IsLessThan(5, turns[turns.Count * 999 / 1000]);
    }

    // The ground on lines from the centre of the planet.
    private static (double Height, Vector3 Normal)[] Heights(PlanetVolumeMesh mesh, int first, Vector3[] directions)
    {
        const double Square = 50;
        var centre = new Vector3(-mesh.Origin.X, -mesh.Origin.Y, -mesh.Origin.Z);
        var buckets = new Dictionary<(int, int, int), List<int>>();
        var triangles = mesh.Triangles;
        for (var index = first; index < triangles.Length; index++)
        {
            Vector3 low = new(float.PositiveInfinity), high = -low;
            foreach (var position in (ReadOnlySpan<Vector3>)[triangles[index].A.Position, triangles[index].B.Position, triangles[index].C.Position])
            {
                var on = Vector3.Normalize(position - centre) * (float)Radius;
                (low, high) = (Vector3.Min(low, on), Vector3.Max(high, on));
            }
            for (var x = (int)Math.Floor(low.X / Square); x <= high.X / Square; x++)
            for (var y = (int)Math.Floor(low.Y / Square); y <= high.Y / Square; y++)
            for (var z = (int)Math.Floor(low.Z / Square); z <= high.Z / Square; z++)
            {
                if (!buckets.TryGetValue((x, y, z), out var bucket))
                    buckets.Add((x, y, z), bucket = []);
                bucket.Add(index);
            }
        }
        var result = new (double, Vector3)[directions.Length];
        for (var index = 0; index < directions.Length; index++)
        {
            var on = directions[index] * (float)Radius;
            var (highest, normal) = (double.NaN, Vector3.Zero);
            foreach (var triangle in buckets.GetValueOrDefault(((int)Math.Floor(on.X / Square), (int)Math.Floor(on.Y / Square), (int)Math.Floor(on.Z / Square))) ?? [])
            {
                ref readonly var corners = ref triangles[triangle];
                var (a, b) = (corners.B.Position - corners.A.Position, corners.C.Position - corners.A.Position);
                var p = Vector3.Cross(directions[index], b);
                var size = Vector3.Dot(a, p);
                if (size == 0)
                    continue;
                var t = centre - corners.A.Position;
                var q = Vector3.Cross(t, a);
                var (u, v) = (Vector3.Dot(t, p) / size, Vector3.Dot(directions[index], q) / size);
                if (u < -1e-3f || v < -1e-3f || u + v > 1.001f || Vector3.Dot(b, q) / size - Radius is var height && height <= highest)
                    continue;
                (highest, normal) = (height, Vector3.Normalize(corners.A.Normal * (1 - u - v) + corners.B.Normal * u + corners.C.Normal * v));
            }
            result[index] = (highest, normal);
        }
        return result;
    }

    // Where two patches meet, each edge of a triangle must run back along another one, to the last bit. Elsewhere the ground ends.
    [TestMethod]
    public void EdgesOfPatchesMatchExactly()
    {
        var horizon = new PlanetHorizon(Ground, hasSea: true);
        // The last three lie at edges and at a corner of the cube.
        var windows = Windows(6).Select(static pair => pair.Window).Concat(new[] { (1, 1, .2), (.3, -1, 1), (1d, 1d, 1d) }.Select(static point =>
        {
            var length = Math.Sqrt(point.Item1 * point.Item1 + point.Item2 * point.Item2 + point.Item3 * point.Item3);
            (double, double, double) direction = (point.Item1 / length, point.Item2 / length, point.Item3 / length);
            return Window(At(direction, Radius + Math.Max(0, Ground.SampleDistantElevation(At(direction, Radius))) + 2));
        }));
        int paired = 0, ends = 0;
        foreach (var window in windows)
        foreach (var budget in new[] { 30_000, 120_000 })
        {
            var whole = PlanetDistantTerrain.Build(horizon, window, Range, 0, budget);
            Assert.IsTrue(whole.ReachesHorizon);
            var edges = new HashSet<(Vector3 From, Vector3 To)>();
            foreach (ref readonly var triangle in whole.Mesh.Triangles[whole.SheetTriangles..])
                foreach (var edge in new[] { (triangle.A.Position, triangle.B.Position), (triangle.B.Position, triangle.C.Position), (triangle.C.Position, triangle.A.Position) })
                    Assert.IsTrue(edges.Add(edge), $"Two triangles on the same side of {edge}.");
            // Below the sheet the ground ends too, in no order.
            var centre = new Vector3(-whole.Mesh.Origin.X, -whole.Mesh.Origin.Y, -whole.Mesh.Origin.Z);
            var up = Vector3.Normalize(new(window.Camera.X, window.Camera.Y, window.Camera.Z));
            bool Below(Vector3 point) => Vector3.Cross(point - centre, up).Length() / Vector3.Dot(point - centre, up) * Radius < Range;
            var single = edges.Where(edge => !edges.Contains((edge.To, edge.From)) && !(Below(edge.From) && Below(edge.To))).ToArray();
            (paired, ends) = (paired + edges.Count - single.Length, ends + single.Length);
            // A gap has two sides, which run against each other and seen from above lie on each other.
            var above = Array.ConvertAll(single, edge => (From: Vector3.Normalize(edge.From - centre) * (float)Radius, To: Vector3.Normalize(edge.To - centre) * (float)Radius));
            for (var first = 0; first < above.Length; first++)
            for (var second = 0; second < above.Length; second++)
            {
                var (along, other, middle) = (above[first].To - above[first].From, above[second].To - above[second].From, (above[first].From + above[first].To) / 2);
                if (Vector3.Dot(along, other) > -.8f * along.Length() * other.Length())
                    continue;
                var nearest = above[second].From + other * Math.Clamp(Vector3.Dot(middle - above[second].From, other) / other.LengthSquared(), 0, 1);
                Assert.IsGreaterThan(.2f * along.Length(), Vector3.Distance(middle, nearest), $"Gap between {single[first]} and {single[second]}.");
            }
        }
        Console.WriteLine($"{paired} edges match, {ends} at the horizon and the sea");
        Assert.IsGreaterThan(1_000_000, paired);
    }

    [TestMethod]
    public void ResultDependsOnlyOnFieldAndWindow()
    {
        var windows = Windows(4).Select(static pair => pair.Window).ToArray();
        var used = new PlanetHorizon(Ground, hasSea: true);
        var results = new VolumeTriangle[windows.Length][];
        Parallel.For(0, windows.Length, i => results[i] = PlanetDistantTerrain.Build(used, windows[i], Range, 0, Budget).Mesh.Triangles.ToArray());
        for (var i = windows.Length - 1; i >= 0; i--)
            CollectionAssert.AreEqual(PlanetDistantTerrain.Build(new PlanetHorizon(Ground, hasSea: true), windows[i], Range, 0, Budget).Mesh.Triangles.ToArray(), results[i]);
    }

    [TestMethod]
    public void SheetStaysTheSameAndLimitsHold()
    {
        var window = Windows(2).Last().Window;
        var horizon = new PlanetHorizon(Ground, hasSea: true);
        var plain = PlanetDistantTerrain.Build(Ground, window, Range).Mesh.Triangles.ToArray();
        var previous = 0;
        foreach (var budget in new[] { 0, 30_000, Budget })
        {
            var whole = PlanetDistantTerrain.Build(horizon, window, Range, 0, budget);
            var triangles = whole.Mesh.Triangles;
            Assert.IsTrue(whole.Surrounds(Ground.Descriptor, window.Minimum, window.Width));
            CollectionAssert.AreEqual(plain, triangles[..plain.Length].ToArray());
            var beyond = triangles.Length - plain.Length;
            Assert.AreEqual(plain.Length, whole.SheetTriangles);
            Assert.IsLessThanOrEqualTo(budget, beyond);
            Assert.AreEqual(budget > 0, whole.ReachesHorizon);
            Assert.IsGreaterThan(previous, beyond + (budget == 0 ? 1 : 0));
            previous = beyond;
            // Too little for the whole view gives nothing, and the sheet says so.
            var least = PlanetDistantTerrain.Build(horizon, window, Range, 0, 1_000);
            Assert.IsFalse(least.ReachesHorizon);
            Assert.AreEqual(plain.Length, least.Mesh.Triangles.Length);
            var origin = whole.Mesh.Origin;
            foreach (ref readonly var triangle in triangles)
            {
                var (x, y, z) = (origin.X + (double)triangle.A.Position.X, origin.Y + (double)triangle.A.Position.Y, origin.Z + (double)triangle.A.Position.Z);
                Assert.IsTrue(x >= whole.MinimumMeters.X && y >= whole.MinimumMeters.Y && z >= whole.MinimumMeters.Z &&
                    x <= whole.MaximumMeters.X && y <= whole.MaximumMeters.Y && z <= whole.MaximumMeters.Z);
                Assert.IsLessThanOrEqualTo(whole.OuterRadiusMeters, Math.Sqrt(x * x + y * y + z * z));
            }
        }
    }

    [TestMethod]
    public void NextWindowReusesMostPatchesAndOldOnesGo()
    {
        var horizon = new PlanetHorizon(Ground, hasSea: true);
        var place = Windows(2).Last().Place;
        PlanetDistantTerrain.Build(horizon, Window(place), Range, 0, Budget);
        var first = horizon.PatchCount;
        PlanetDistantTerrain.Build(horizon, Window(place with { X = place.X + 32 }), Range, 0, Budget);
        Console.WriteLine($"{first} patches, {horizon.PatchCount - first} new after 32 cells");
        Assert.IsLessThan(first / 4, horizon.PatchCount - first);
        foreach (var (_, window) in Windows(12))
            PlanetDistantTerrain.Build(horizon, window, Range, 0, Budget);
        Assert.IsLessThanOrEqualTo(PlanetHorizon.MostPatches, horizon.PatchCount);
    }

    [TestMethod]
    public void OtherPlanetsWorkAndWrongUseIsRefused()
    {
        var window = Windows(1).First().Window;
        var horizon = new PlanetHorizon(Ground);
        Assert.ThrowsExactly<ArgumentNullException>(() => new PlanetHorizon(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => PlanetDistantTerrain.Build(null!, window, Range, 0, Budget));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetDistantTerrain.Build(horizon, window, Range, 0, -1));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetDistantTerrain.Build(new PlanetHorizon(Field(43)), window, Range, 0, Budget));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => PlanetDistantTerrain.Build(horizon, window, Range, 0, Budget, stop.Token));
        // Without a sea its bed is drawn as well.
        var dry = PlanetDistantTerrain.Build(horizon, window, Range, 0, 400_000).Mesh.Triangles.Length;
        Assert.IsGreaterThan(PlanetDistantTerrain.Build(Ground, window, Range).Mesh.Triangles.Length, dry);
    }
}

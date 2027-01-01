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

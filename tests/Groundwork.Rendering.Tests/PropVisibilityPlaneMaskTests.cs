using System.Diagnostics;
using System.Globalization;
using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class PropVisibilityPlaneMaskTests
{
    private static readonly PropPublication Publication = new(new Guid("0a3e1f4b-5d4c-4f4e-9a55-7f1f114c0114"), 1, 1, 1);
    private static readonly PropModel[] Models = [new(1, 3, 2, 300, 20, 30), new(2, 4, 6, 450, 40, 55)];
    private const int CellsPerAxis = 8, InstancesPerCell = 256, CellEdge = 128;

    // #114: per-instance plane tests are restricted to the planes a cell straddles. The selected
    // references must equal an independent all-plane oracle for every view, including cells that
    // touch the frustum, partially leave it, and lie fully inside or outside.
    [TestMethod]
    public void MaskedSelectionMatchesAnAllPlaneOracleAcrossViews()
    {
        var (owner, origins) = CreateField(out var placements);
        var visible = new VisibleProp[owner.Usage.ResidentInstances];
        var random = new Random(114);
        long selected = 0, cellsInside = 0, cellsStraddling = 0;
        for (var view = 0; view < 300; view++)
        {
            var eye = new PropPoint(random.NextDouble() * CellsPerAxis * CellEdge, random.NextDouble() * 40 - 20,
                random.NextDouble() * CellsPerAxis * CellEdge);
            var frustum = Frustum(random, view % 3 == 0 ? 1.4f : .7f);
            var count = owner.Select(eye, frustum, visible);
            var expected = new HashSet<PropInstanceId>();
            for (var cell = 0; cell < origins.Length; cell++)
            {
                var center = origins[cell].RelativeTo(eye);
                var cellRadius = 0d;
                foreach (var placement in placements[cell])
                    cellRadius = Math.Max(cellRadius, placement.Translation.Length() + (double)placement.Scale * Models[placement.ModelIndex].Radius);
                if (!AllPlanes(center, cellRadius, frustum))
                    continue;
                var inside = frustum.All(plane => plane.Normal.X * center.X + plane.Normal.Y * center.Y + plane.Normal.Z * center.Z + plane.Offset > cellRadius * 1.01);
                if (inside) cellsInside++; else cellsStraddling++;
                foreach (var placement in placements[cell])
                {
                    var model = Models[placement.ModelIndex];
                    var t = placement.Translation;
                    var position = new PropPoint(center.X + t.X, center.Y + t.Y, center.Z + t.Z);
                    if (position.X * position.X + position.Y * position.Y + position.Z * position.Z <= (double)model.Range * model.Range &&
                        AllPlanes(position, (double)placement.Scale * model.Radius, frustum))
                        expected.Add(new(42, 1, Key(cell), placement.Ordinal));
                }
            }
            Assert.HasCount(expected.Count, visible.AsSpan(0, count).ToArray(), $"view {view}");
            for (var i = 0; i < count; i++)
                Assert.Contains(visible[i].Id, expected, $"view {view}");
            selected += count;
        }
        Assert.IsGreaterThan(0L, cellsInside);
        Assert.IsGreaterThan(0L, cellsStraddling);
        Assert.IsGreaterThan(10_000L, selected);
    }

    [TestMethod]
    public void SelectionTimingIsReportedForTheDenseField()
    {
        var (owner, _) = CreateField(out _);
        var visible = new VisibleProp[owner.Usage.ResidentInstances];
        var random = new Random(1140);
        var eyes = new PropPoint[64];
        var frusta = new PropFrustumPlane[64][];
        for (var i = 0; i < eyes.Length; i++)
        {
            eyes[i] = new(random.NextDouble() * CellsPerAxis * CellEdge, 2, random.NextDouble() * CellsPerAxis * CellEdge);
            frusta[i] = Frustum(random, 1.2f);
        }
        for (var i = 0; i < 64; i++) _ = owner.Select(eyes[i % 64], frusta[i % 64], visible);
        var samples = new double[640];
        for (var i = 0; i < samples.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            _ = owner.Select(eyes[i % 64], frusta[i % 64], visible);
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }
        Array.Sort(samples);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{owner.Usage.ResidentInstances} resident instances: select p50 {samples[319]:F1} us, p95 {samples[607]:F1} us, p99 {samples[633]:F1} us"));
        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = owner.Select(eyes[0], frusta[0], visible);
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static (PropCellAdmission Owner, PropPoint[] Origins) CreateField(out PropPlacement[][] placements)
    {
        var count = CellsPerAxis * CellsPerAxis;
        var owner = new PropCellAdmission(new(count, count, count * InstancesPerCell, count * InstancesPerCell, 8), 42, 1, Models);
        var keys = Enumerable.Range(0, count).Select(Key).ToArray();
        owner.Publish(Publication, keys);
        var origins = new PropPoint[count];
        placements = new PropPlacement[count][];
        var random = new Random(4114);
        for (var cell = 0; cell < count; cell++)
        {
            origins[cell] = new((cell % CellsPerAxis + .5) * CellEdge, 0, (cell / CellsPerAxis + .5) * CellEdge);
            var items = new PropPlacement[InstancesPerCell];
            for (var i = 0; i < items.Length; i++)
                items[i] = new((uint)i + 1, i % Models.Length,
                    new((float)(random.NextDouble() - .5) * CellEdge, (float)(random.NextDouble() * 6 - 3), (float)(random.NextDouble() - .5) * CellEdge),
                    Quaternion.Identity, .5f + (float)random.NextDouble(), 0xffffffff);
            placements[cell] = items;
            Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(keys[cell], InstancesPerCell, out var request));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, origins[cell], items));
            Span<PropInstanceData> upload = new PropInstanceData[InstancesPerCell];
            Assert.AreEqual(PropCellResult.Accepted, owner.CopyStaged(request, upload, out _, out _));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        }
        return (owner, origins);
    }

    private static PropCellKey Key(int cell) => new(cell % CellsPerAxis, 0, cell / CellsPerAxis);

    private static bool AllPlanes(PropPoint point, double radius, PropFrustumPlane[] frustum)
    {
        foreach (var plane in frustum)
            if (point.X * plane.Normal.X + point.Y * plane.Normal.Y + point.Z * plane.Normal.Z + plane.Offset < -radius * 1.0001)
                return false;
        return true;
    }

    // Same plane extraction as the native renderer: camera-relative view times perspective lens.
    private static PropFrustumPlane[] Frustum(Random random, float fieldOfView)
    {
        var yaw = random.NextDouble() * Math.PI * 2;
        var pitch = random.NextDouble() * .6 - .3;
        var forward = new Vector3((float)(Math.Cos(pitch) * Math.Sin(yaw)), (float)Math.Sin(pitch), (float)(Math.Cos(pitch) * Math.Cos(yaw)));
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, forward, Vector3.UnitY);
        var matrix = view * Matrix4x4.CreatePerspectiveFieldOfView(fieldOfView, 16f / 9, .1f, 2000);
        var x = new Vector4(matrix.M11, matrix.M21, matrix.M31, matrix.M41);
        var y = new Vector4(matrix.M12, matrix.M22, matrix.M32, matrix.M42);
        var z = new Vector4(matrix.M13, matrix.M23, matrix.M33, matrix.M43);
        var w = new Vector4(matrix.M14, matrix.M24, matrix.M34, matrix.M44);
        return [Plane(w + x), Plane(w - x), Plane(w + y), Plane(w - y), Plane(z), Plane(w - z)];

        static PropFrustumPlane Plane(Vector4 c)
        {
            var normal = new Vector3(c.X, c.Y, c.Z);
            var length = normal.Length();
            return new(normal / length, c.W / length);
        }
    }
}
